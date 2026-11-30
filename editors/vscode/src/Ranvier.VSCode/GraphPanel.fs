/// The reactive graph view: one webview panel, which draws the graph of a file, a project or the workspace. The host
/// fetches through the Store and posts the answer; the webview lays it out, draws it and asks back for details,
/// reveals and exports (Messages).
module Ranvier.VSCode.GraphPanel

open Fable.Core
open Fable.Core.JsInterop
open Vscode
open Ranvier.VSCode.Messages

module P = Rfs.GraphProtocol

let viewType = "ranvier.graph"

type private State =
    { mutable Panel: WebviewPanel option
      mutable Key: Store.Key option
      mutable Ready: bool
      /// The last answer posted, for a webview that mounts later and for exports
      mutable Graph: P.Graph option
      /// The view's saved graph (Saved), drawn while the server has not answered: None once it has
      mutable Saved: Saved.SavedView option
      /// The vertex to select once the graph is drawn
      mutable Select: string
      /// The key of the graph the webview was last given: another key is a new view, which it fits
      mutable Posted: Store.Key option
      mutable Settings: Settings.Settings
      mutable Extension: Uri option
      /// Runs a webview's export request
      mutable Export: string -> P.Graph -> unit }

let private state =
    { Panel = None
      Key = None
      Ready = false
      Graph = None
      Saved = None
      Select = null
      Posted = None
      Settings = Settings.read ()
      Extension = None
      Export = fun _ _ -> () }

let private nonce () : string =
    emitJsExpr () "Array.from({length: 32}, () => 'ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789'[Math.floor(Math.random() * 62)]).join('')"

let private html (webview: Webview) (extension: Uri) : string =
    let script = webview.asWebviewUri (Uri.joinPath (extension, [| "dist"; "webview.js" |]))
    let style = webview.asWebviewUri (Uri.joinPath (extension, [| "dist"; "webview.css" |]))
    let n = nonce ()
    let csp = $"default-src 'none'; img-src {webview.cspSource} data:; style-src {webview.cspSource} 'unsafe-inline'; font-src {webview.cspSource}; script-src 'nonce-{n}';"

    $"""<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta http-equiv="Content-Security-Policy" content="{csp}">
<meta name="viewport" content="width=device-width, initial-scale=1">
<link rel="stylesheet" href="{string style}">
<title>Reactive graph</title>
</head>
<body>
<div id="app"></div>
<script nonce="{n}" src="{string script}"></script>
</body>
</html>"""

let private post (message: ToView) : unit =
    match state.Panel with
    | Some panel when state.Ready -> panel.webview.postMessage (box message) |> ignore
    | _ -> ()

let private titleOf (key: Store.Key) : string =
    match key.Scope with
    | "workspace" -> "Reactive graph · workspace"
    | _ when key.Uri = "" -> "Reactive graph"
    | "project" -> $"Reactive graph · project of {Graph.fileName (Uri.parse key.Uri).fsPath}"
    | _ -> $"Reactive graph · {Graph.fileName (Uri.parse key.Uri).fsPath}"

let private postGraph (graph: P.Graph) =
    let fresh = state.Posted <> state.Key
    state.Posted <- state.Key

    post
        {| toView "graph" with
            graph = graph
            options = Settings.viewOptions state.Settings
            select = state.Select
            fit = fresh |}

    state.Select <- null

/// Posts the saved graph, marked with when it was saved
let private postSaved (saved: Saved.SavedView) =
    let fresh = state.Posted <> state.Key
    state.Posted <- state.Key

    post
        {| toView "graph" with
            graph = saved.graph
            options = Settings.viewOptions state.Settings
            fit = fresh
            saved = saved.savedAt |}

/// An answer from before the server built the view's graph, as while a project loads: no node, and a project it
/// covers unbuilt, or none yet
let private isPending (graph: P.Graph) =
    (isNull graph.nodes || graph.nodes.Length = 0)
    && (isNull graph.projects || graph.projects.Length = 0 || graph.projects |> Array.exists (fun p -> not p.built))

let mutable private watchingPending = false

/// After a pending answer: asks the status every 2 s, for at most 3 minutes, until the stamp moves, when the Store's
/// listeners refresh the view. A status that lists no project yet does not start the Store's own watch.
let rec private watchPending (remaining: int) =
    watchingPending <- remaining > 0

    if watchingPending then
        JS.setTimeout
            (fun () ->
                if state.Panel.IsSome then
                    Store.check ()
                    |> Promise.iter (fun moved -> if moved then watchingPending <- false else watchPending (remaining - 1))
                else
                    watchingPending <- false)
            2000
        |> ignore

let private offMessage =
    "The Ranvier analysis is off. Run \"Ranvier: Turn the Ranvier Analysis On or Off\" to turn it on."

let private missingMessage (reason: string) =
    $"The F# language server does not answer the Ranvier graph commands ({reason}). They need ranvierautocomplete 0.1.9 or later as Ionide's server (FSharp.fsac.netCoreDllPath)."

/// Fetches the graph for the panel's key and posts it. An answer for a key the panel has since left is dropped: a slow
/// request does not overwrite a later one's graph.
let private load () : JS.Promise<unit> =
    match state.Key with
    | None -> Promise.lift ()
    | Some key ->
        post {| toView "busy" with busy = true |}

        // A view with nothing drawn draws its saved graph while the server's answer is on its way
        if state.Graph.IsNone && state.Saved.IsNone && state.Settings.Cache then
            Saved.read key
            |> Promise.iter (fun saved ->
                match saved with
                | Some s when state.Key = Some key && state.Graph.IsNone ->
                    state.Saved <- Some s
                    postSaved s
                | _ -> ())

        Store.graph key
        |> Promise.map (fun answer ->
            if state.Key = Some key then
                post {| toView "busy" with busy = false |}

                match answer with
                | Ok(Some graph) when isPending graph ->
                    // Not the view's graph yet: a saved one stays drawn (or comes, when its read ends later), nothing
                    // is saved, and the view asks again once the stamp moves
                    if state.Saved.IsNone then
                        postGraph graph

                    if not watchingPending then
                        watchPending 90
                | Ok(Some graph) ->
                    state.Saved <- None
                    state.Graph <- Some graph
                    postGraph graph

                    if state.Settings.Cache then
                        Saved.write key graph
                | Ok None -> post {| toView "error" with message = offMessage |}
                | Error reason -> post {| toView "error" with message = missingMessage reason |})

let private onMessage (message: FromView) : unit =
    match message.tag with
    | "ready" ->
        state.Ready <- true
        // A webview that mounts (again) has drawn nothing yet
        state.Posted <- None

        match state.Graph with
        | Some graph -> postGraph graph
        | None ->
            match state.Saved with
            | Some saved -> postSaved saved
            | None -> ()

            load () |> ignore
    | "reveal" when not (isNull (box message.at)) -> Vs.reveal message.at |> ignore
    | "details" when not (isNull (box message.at)) ->
        Client.details message.kind message.at
        |> Promise.iter (fun answer ->
            let details =
                match answer with
                | Ok(Some d) -> d
                | _ -> Unchecked.defaultof<_>

            post {| toView "details" with id = message.id; details = details |})
    | "refresh" -> Store.check () |> Promise.iter (fun _ -> load () |> ignore)
    | "scope" when not (isNull message.scope) ->
        match state.Key with
        | Some key ->
            // A workspace view opened with no F# editor has no document: the file and project scopes take the active one
            let uri =
                if key.Uri <> "" || message.scope = "workspace" then
                    Some key.Uri
                else
                    Vs.activeFSharpEditor () |> Option.map (fun e -> string e.document.uri)

            match uri with
            | Some uri ->
                let next = { key with Scope = message.scope; Uri = uri }
                state.Key <- Some next
                state.Saved <- None

                match state.Panel with
                | Some panel -> panel.title <- titleOf next
                | None -> ()

                load () |> ignore
            | None -> Vs.info "Open an F# file first: the file and project scopes are of the active F# file."
        | None -> ()
    | "export" when not (isNull message.format) ->
        match state.Graph with
        | Some graph -> state.Export message.format graph
        | None -> Vs.info "There is no graph to export yet."
    | _ -> ()

let private create (settings: Settings.Settings) : WebviewPanel =
    let extension = state.Extension |> Option.defaultWith (fun () -> failwith "GraphPanel.init was not called")

    let options =
        CreateWebviewPanel.Options.Create(
            enableFindWidget = true,
            retainContextWhenHidden = settings.RetainContext,
            enableScripts = true,
            localResourceRoots = [| Uri.joinPath (extension, [| "dist" |]) |]
        )

    let panel =
        Exports.window.createWebviewPanel.Invoke(
            viewType,
            "Reactive graph",
            U2.Case2(CreateWebviewPanel.ShowOptions.Create(ViewColumn.Beside, true)),
            Some options
        )

    panel.iconPath <- Some(U2.Case1(Uri.joinPath (extension, [| "media"; "graph.svg" |])))
    panel.webview.html <- html panel.webview extension

    let subscriptions = ResizeArray<Disposable>()
    subscriptions.Add(Vs.on panel.webview.onDidReceiveMessage (fun m -> onMessage (unbox m)))

    subscriptions.Add(
        Vs.onSignal panel.onDidDispose (fun () ->
            state.Panel <- None
            state.Ready <- false
            state.Graph <- None
            state.Saved <- None
            state.Key <- None

            for s in subscriptions do
                s.dispose () |> ignore)
    )

    panel

/// Opens the graph view on `key` (or shows it, switching it to `key`), selecting `select` once drawn
let show (key: Store.Key) (select: string) : JS.Promise<unit> =
    state.Settings <- Settings.read ()
    state.Select <- select

    let changedKey = state.Key <> Some key
    state.Key <- Some key

    if changedKey then
        state.Saved <- None

    match state.Panel with
    | Some panel ->
        panel.title <- titleOf key
        panel.reveal (ViewColumn.Beside, true)

        if changedKey || isNull select then
            load ()
        else
            post {| toView "select" with select = select |}
            Promise.lift ()
    | None ->
        let panel = create state.Settings
        panel.title <- titleOf key
        state.Panel <- Some panel
        state.Ready <- false
        // Posted once the webview says it is ready
        load ()

let isOpen () = state.Panel.IsSome

let isVisible () =
    match state.Panel with
    | Some panel -> panel.visible
    | None -> false

let currentKey () = state.Key
let currentGraph () = state.Graph

/// Selects a vertex in an open view
let select (id: string) : unit =
    if not (isNull id) then
        post {| toView "select" with select = id |}

/// The graph changed on the server: an open view fetches again
let refresh () : unit =
    if state.Panel.IsSome then
        load () |> ignore

/// The settings changed: an open view draws again with them
let reconfigure (settings: Settings.Settings) : unit =
    state.Settings <- settings

    match state.Graph, state.Saved with
    | Some graph, _ -> postGraph graph
    | None, Some saved -> postSaved saved
    | None, None -> ()

let init (extension: Uri) (export: string -> P.Graph -> unit) : unit =
    state.Extension <- Some extension
    state.Export <- export
