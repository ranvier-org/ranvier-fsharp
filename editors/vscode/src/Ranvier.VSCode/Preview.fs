/// The preview of Ranvier.View components, behind the lens and the commands. `show` asks the server for the component's
/// props file (ranvier.preview.generate), writes the harness and the file (PreviewHarness), then starts the project's
/// host (PreviewHost), or opens the component in the host that runs. The open preview is a session: while it lasts, a
/// save of an F# file of its project asks for the props file again, and a failure of the generated file is asked for
/// once more, then reported as the generator's bug.
/// <remarks>
/// The panel is a stub until PreviewPanel: a webview that names the component, to which the session posts the panel's
/// messages (PreviewMessages.ToPanel). Closing it ends the session and stops the host.
/// </remarks>
module Ranvier.VSCode.Preview

open System.Collections.Generic
open Fable.Core
open Fable.Core.JsInterop
open Vscode
open Ranvier.VSCode.PreviewMessages

module PP = Rfs.PreviewProtocol
module W = Ranvier.View.Preview.Protocol

/// What the panel says when the generated props file still fails after it was made again
[<Literal>]
let GeneratorBug = "the generated props file does not compile; this is a bug in Ranvier for F#"

/// What a failure of the generated file has led to
type private Retry =
    /// Nothing asked yet
    | Clear
    /// The props file was asked for once more
    | Asked
    /// The generator's bug was shown: nothing more is asked until a status says `applied`
    | Reported

type private Session =
    { /// The component's file, the URI the server is asked with
      Uri: string
      Key: string
      Label: string
      Project: PP.Project
      /// The workspace folder: the harness lives under it, and CSS stylesheet entries are relative to it
      Root: Uri
      /// The harness folder
      Folder: Uri
      Host: PreviewHost.PreviewHost
      Subscriptions: ResizeArray<System.IDisposable>
      /// The hash of the props file the session wrote last
      mutable Hash: string
      /// A generate request is in flight
      mutable Busy: bool
      /// A save asked for the props file while a request was in flight, or before the host was ready
      mutable Again: bool
      /// The next request writes its answer whatever its hash: the retry of a failed props file, which can differ on
      /// disk from what the session wrote (a user may have edited it from a diagnostic)
      mutable Force: bool
      mutable Retry: Retry
      /// The last failure the retry rule acted on: its `ms` and diagnostics
      mutable Acted: string
      mutable Closed: bool }

let mutable private settings: unit -> Settings.Settings = Settings.read
let mutable private extension: Uri option = None
let mutable private session: Session option = None
let mutable private panel: WebviewPanel option = None
/// The project file of each file saved during a preview, as the server answered; null for none
let private projects = Dictionary<string, JS.Promise<string>>()

let private parse (text: string) : obj =
    emitJsExpr text "(() => { try { return JSON.parse($0); } catch (e) { return null; } })()"

let private json (message: obj) : W.Frame = W.Json(emitJsExpr message "JSON.stringify($0)")

let private isCurrent (s: Session) =
    match session with
    | Some current -> obj.ReferenceEquals(current, s)
    | None -> false

/// A path as two paths are compared: full, with forward slashes, and in lower case on Windows
let private pathKey (path: string) : string =
    let full = (Node.fullPath path).Replace('\\', '/')
    if Node.isWindows then full.ToLowerInvariant() else full

let private propsFileOf (folder: Uri) (key: string) : string =
    Node.join [| folder.fsPath; "props"; key + ".fs" |]

/// The setting's stylesheets as the server takes them: a CSS file (ending `.css`) as a full path against the workspace
/// folder, an F# name as written, without the double backticks of a quoted identifier
let stylesheetsFor (root: string) (entries: string[]) : string[] =
    entries
    |> Array.map (fun entry ->
        let e = (string entry).Trim()

        if e.ToLowerInvariant().EndsWith ".css" then
            Node.resolveFrom root e
        else
            e.Replace("``", ""))

/// The workspace folder holding the file, else the first one
let private rootOf (uri: string) : Uri option =
    let holding: obj = emitJsExpr (Exports.workspace, Uri.parse uri) "$0.getWorkspaceFolder($1)"

    let folder: obj =
        if isNull holding then
            emitJsExpr Exports.workspace "($0.workspaceFolders || [])[0]"
        else
            holding

    if isNull folder then None else Some(unbox<Uri> folder?uri)

/// The host versions table shipped with the extension (media/preview-hosts.json), or an empty one
let private hostTable () : JS.Promise<obj> =
    match extension with
    | None -> Promise.lift (createObj [])
    | Some ext ->
        emitJsExpr
            (Exports.workspace.fs, Uri.joinPath (ext, [| "media"; "preview-hosts.json" |]))
            """Promise.resolve($0.readFile($1)).then(
                b => { try { return JSON.parse(new TextDecoder().decode(b)); } catch (e) { return {}; } },
                () => ({}))"""

let private componentsOf (list: PP.ListAnswer) : PP.Component[] =
    if isNull list.components then [||] else list.components

/// What a component that needs captured props lacks, as the information message says it
let private needsText (c: PP.Component) : string =
    let missing = if isNull c.missing then [||] else c.missing

    let entries =
        [ for m in missing -> (if System.String.IsNullOrEmpty m.path then m.typeName else m.path) + ": " + m.reason ]

    if entries.IsEmpty then
        $"{c.label} needs captured props: its props cannot be generated."
    else
        $"{c.label} needs captured props, since these cannot be generated: " + String.concat "; " entries

// The panel stub

let private escapeHtml (text: string) : string =
    text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;")

let private stubHtml (label: string) : string =
    $"""<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline';">
<title>Preview</title>
</head>
<body style="font-family: var(--vscode-font-family); color: var(--vscode-foreground); padding: 1em;">
<p>{escapeHtml label} renders in its own window.</p>
</body>
</html>"""

let private post (message: ToPanel) : unit =
    match panel with
    | Some p -> p.webview.postMessage (box message) |> ignore
    | None -> ()

/// Opens the panel on `label`, or shows it renamed; `onClosed` runs when the user closes it
let private openPanel (label: string) (onClosed: unit -> unit) : unit =
    let title = $"Preview · {label}"

    match panel with
    | Some p ->
        p.title <- title
        p.webview.html <- stubHtml label
        p.reveal (ViewColumn.Beside, true)
    | None ->
        let p =
            Exports.window.createWebviewPanel.Invoke(
                "ranvier.preview",
                title,
                U2.Case2(CreateWebviewPanel.ShowOptions.Create(ViewColumn.Beside, true)),
                Some(CreateWebviewPanel.Options.Create(retainContextWhenHidden = false, enableScripts = false))
            )

        p.webview.html <- stubHtml label
        panel <- Some p

        Vs.onSignal p.onDidDispose (fun () ->
            panel <- None
            onClosed ())
        |> ignore

// The session

let private endSession (s: Session) : unit =
    s.Closed <- true

    for d in s.Subscriptions do
        d.Dispose()

    s.Subscriptions.Clear()

    if isCurrent s then
        session <- None

/// Asks the server for the session's props file, and writes it when its hash changed. One request at a time, and none
/// before the host is ready: a save meanwhile asks again once the request ends, or once the host says `ready`, so the
/// saves in between make one request and the latest answer is the file's.
let rec private regenerate (s: Session) : unit =
    if not s.Closed then
        if s.Busy || not s.Host.Ready then
            s.Again <- true
        else
            s.Busy <- true
            s.Again <- false
            let force = s.Force
            s.Force <- false
            let sheets = stylesheetsFor s.Root.fsPath (settings ()).PreviewStylesheets
            let notMade (why: string) = $"the props file of {s.Label} was not made again: {why}"

            Client.previewGenerate s.Uri s.Key sheets
            |> Promise.bind (fun answer ->
                match answer with
                | _ when s.Closed -> Promise.lift ()
                // writeProps compares with the text on disk, so a forced answer that is already there writes nothing
                | Ok(Some a) when not (isNull a.text) && (force || a.hash <> s.Hash) ->
                    PreviewHarness.writeProps s.Folder s.Key a.text
                    |> Promise.map (fun _ -> s.Hash <- a.hash)
                | Ok(Some a) when isNull a.text ->
                    let text = notMade a.reason
                    Client.log $"[preview] {text}"
                    post {| toPanel "fault" with message = text |}
                    Promise.lift ()
                | Ok(Some _) -> Promise.lift ()
                | Ok None ->
                    Client.log $"""[preview] {notMade ("no loaded project holds " + s.Uri)}"""
                    Promise.lift ()
                | Error reason ->
                    Client.log $"""[preview] {notMade ("ranvier.preview.generate failed: " + reason)}"""
                    Promise.lift ())
            |> Promise.catch (fun error -> Client.log $"[preview] the props file of {s.Key} was not written: {Node.errorText (box error)}")
            |> Promise.iter (fun () ->
                s.Busy <- false

                if s.Again then
                    regenerate s)

/// The props file a failure's diagnostics name, if any: a file of the harness's props folder
let private generatedFile (s: Session) (diagnostics: string[]) : string option =
    let folder = pathKey (Node.join [| s.Folder.fsPath; "props" |]) + "/"

    (if isNull diagnostics then [||] else diagnostics)
    |> Array.tryPick (fun entry ->
        match PreviewWire.diagnosticAt entry with
        | Some(file, _, _) when (pathKey file).StartsWith folder -> Some file
        | _ -> None)

/// The retry rule for a generated file that fails. A failure counts once: the host repeats its last status, `ms` and
/// diagnostics included, to carry a note or for a client that reconnects, and that repeat is not a new failure. While a
/// request for the props file is in flight or due, a failure is of the file that request replaces: it is recorded, so a
/// note that repeats it once the answer is written is known as a repeat, and the rule does not move.
let private onStatus (s: Session) (status: W.Status) : unit =
    match status.state with
    | "ready" ->
        if s.Again && not s.Busy then
            regenerate s
    | "applied" -> s.Retry <- Clear
    | "failed" ->
        match generatedFile s status.diagnostics with
        | None -> ()
        | Some file ->
            let failure = string status.ms + "\n" + String.concat "\n" status.diagnostics

            if failure <> s.Acted then
                s.Acted <- failure

                if not (s.Busy || s.Again) then
                    match s.Retry with
                    | Clear ->
                        s.Retry <- Asked
                        s.Force <- true
                        Client.log $"[preview] the generated props file failed, so it is asked for once more: {file}"
                        regenerate s
                    | Asked ->
                        s.Retry <- Reported
                        Client.log $"[preview] {GeneratorBug}: {file}"
                        post {| toPanel "fault" with message = $"{GeneratorBug}: {file}"; path = file |}
                    | Reported -> ()
    | _ -> ()

/// Passes the host's messages to the panel, and acts on its statuses
let private received (s: Session) (frame: W.Frame) : unit =
    match frame with
    | W.Json text ->
        let m = parse text

        if not (isNull m) then
            match string m?t with
            | "status" ->
                let status = unbox<W.Status> m

                post
                    {| toPanel "status" with
                        state = status.state
                        ms = status.ms
                        diagnostics = status.diagnostics
                        detail = status.detail |}

                onStatus s status
            | "knobs" ->
                post
                    {| toPanel "knobs" with
                        key = m?key
                        items = m?items
                        stylesheets = m?stylesheets |}
            | "knob" -> post {| toPanel "knob" with path = m?path; value = m?value |}
            | "log" -> post {| toPanel "log" with path = m?path; args = m?args; at = m?at |}
            | "fault" -> post {| toPanel "fault" with message = m?message |}
            | _ -> ()
    | W.Binary _ -> ()

let private hostChanged (s: Session) (state: string) : unit =
    post
        {| toPanel "host" with
            state = state
            output = s.Host.Output
            detail = s.Host.Reason |}

let private subscribe (s: Session) : unit =
    s.Subscriptions.Add(s.Host.onMessage |> Observable.subscribe (fun frame -> if isCurrent s then received s frame))
    s.Subscriptions.Add(s.Host.onState |> Observable.subscribe (fun state -> if isCurrent s then hostChanged s state))

/// The user closed the panel: the session ends, and its host stops
let private closed () : unit =
    match session with
    | Some s ->
        endSession s
        s.Host.stop () |> ignore
    | None -> ()

/// Writes the harness and the props file of the component, then opens it: in the open preview's host when it is the
/// project's and runs (or is starting), else in a host started now. The session of another project ends, and its host
/// stops.
let private start (uri: string) (c: PP.Component) (project: PP.Project) : JS.Promise<unit> =
    promise {
        let s = settings ()

        match rootOf uri with
        | None -> Vs.warn "Open the project's folder first: the preview's files go under it, in .ionide/ranvier/preview."
        | Some root ->
            let! table = hostTable ()

            match PreviewHarness.hostVersions project s.PreviewHostVersion table with
            | Error message -> Vs.warn message
            | Ok versions ->
                match! Client.previewGenerate uri c.key (stylesheetsFor root.fsPath s.PreviewStylesheets) with
                | Error reason -> Vs.warn $"ranvier.preview.generate failed: {reason}"
                | Ok None -> Vs.info $"The F# language server did not make the props file of {c.label}."
                | Ok(Some answer) when isNull answer.text -> Vs.info $"The props file of {c.label} cannot be made: {answer.reason}"
                | Ok(Some answer) ->
                    for sheet in (if isNull answer.stylesheets then [||] else answer.stylesheets) do
                        Client.log $"[preview] the stylesheet {sheet.name} is not used: {sheet.reason}"

                    let! folder = PreviewHarness.write root project versions
                    let! _ = PreviewHarness.writeProps folder c.key answer.text
                    let host = PreviewHost.forProject project.path
                    let propsFile = propsFileOf folder c.key

                    // Only the host of the open preview takes an `open`: one left by a closed panel may be on its way out
                    let reuse =
                        match session with
                        | Some old ->
                            obj.ReferenceEquals(old.Host, host)
                            && (host.State = "running" || host.State = "starting" || host.State = "building")
                        | None -> false

                    match session with
                    | Some old ->
                        endSession old

                        if not (obj.ReferenceEquals(old.Host, host)) then
                            old.Host.stop () |> ignore
                    | None -> ()

                    let next =
                        { Uri = uri
                          Key = c.key
                          Label = c.label
                          Project = project
                          Root = root
                          Folder = folder
                          Host = host
                          Subscriptions = ResizeArray()
                          Hash = answer.hash
                          Busy = false
                          Again = false
                          Force = false
                          Retry = Clear
                          Acted = null
                          Closed = false }

                    session <- Some next
                    subscribe next
                    openPanel c.label closed

                    post
                        {| toPanel "component" with
                            key = c.key
                            label = c.label
                            target = s.PreviewTarget
                            missing = c.missing |}

                    if reuse then
                        host.send (json {| t = "open"; key = c.key; file = propsFile |})
                    else
                        do! host.start folder project c.key propsFile project.cssBindings
    }

/// Previews the component of the list, or says why it cannot be previewed
let private previewOf (uri: string) (list: PP.ListAnswer) (c: PP.Component) : JS.Promise<unit> =
    if c.reason = "generic" then
        Vs.info $"{c.label}: generic components are not previewable."
        Promise.lift ()
    elif not c.generatable then
        Vs.info (needsText c)
        Promise.lift ()
    else
        start uri c list.project

/// The file's components from the server, or None after saying why there are none
let private listOf (uri: string) (scope: string) : JS.Promise<PP.ListAnswer option> =
    Client.previewList uri scope
    |> Promise.map (fun answer ->
        match answer with
        | Ok(Some list) -> Some list
        | Ok None ->
            Vs.info "The F# language server has no project holding this file, so it has no component to preview."
            None
        | Error reason ->
            Vs.warn $"ranvier.preview.list failed: {reason}"
            None)

/// Previews the component `key` of the file `uri`
let show (uri: string) (key: string) : JS.Promise<unit> =
    promise {
        projects.Clear()

        match! listOf uri "file" with
        | None -> ()
        | Some list ->
            match componentsOf list |> Array.tryFind (fun c -> c.key = key) with
            | Some c -> do! previewOf uri list c
            | None -> Vs.info $"There is no previewable component {key} in this file."
    }

/// The component at the position: the last one declared at or above its line
let private atLine (components: PP.Component[]) (line: int) : PP.Component option =
    components
    |> Array.filter (fun c -> c.at.line <= line)
    |> Array.sortBy (fun c -> c.at.line, c.at.column)
    |> Array.tryLast

/// ranvier.preview.show: `[uri, key]` from the lens, else the component at the cursor of the active F# editor
let showCommand (args: obj[]) : JS.Promise<unit> =
    let isText (i: int) = args.Length > i && jsTypeof args[i] = "string"

    if isText 0 && isText 1 then
        show (string args[0]) (string args[1])
    else
        match Vs.activeFSharpEditor () with
        | None ->
            Vs.info "Put the cursor on a Ranvier.View component in an F# file first."
            Promise.lift ()
        | Some editor ->
            let uri = string editor.document.uri
            let line, _ = Vs.protocolPosition editor.selection.active
            projects.Clear()

            listOf uri "file"
            |> Promise.bind (fun list ->
                match list with
                | None -> Promise.lift ()
                | Some list ->
                    match atLine (componentsOf list) line with
                    | Some c -> previewOf uri list c
                    | None ->
                        Vs.info "There is no Ranvier.View component at or above the cursor."
                        Promise.lift ())

/// ranvier.preview.pick: a quick pick of the components of the active F# file's project
let pick () : JS.Promise<unit> =
    promise {
        match Vs.activeFSharpEditor () with
        | None -> Vs.info "Open an F# file of the project first: the list is of its project's components."
        | Some editor ->
            match! listOf (string editor.document.uri) "project" with
            | None -> ()
            | Some list ->
                let components = componentsOf list

                if components.Length = 0 then
                    Vs.info $"{list.project.name} has no Ranvier.View component."
                else
                    let items: obj[] =
                        [| for c in components ->
                               let note =
                                   if c.reason = "generic" then " · generic, not previewable"
                                   elif not c.generatable then " · needs captured props"
                                   else ""

                               box
                                   {| label = c.label
                                      description = c.key
                                      detail = $"{Graph.fileName c.at.file}:{c.at.line}{note}"
                                      key = c.key
                                      file = c.at.file |} |]

                    match! Pickers.show items $"Preview a component of {list.project.name}" with
                    | Some picked -> do! show (string (Vs.uriOfFile (string picked?file))) (string picked?key)
                    | None -> ()
    }

/// ranvier.preview.needsCapture: what the component `key` of the file lacks
let needsCapture (uri: string) (key: string) : JS.Promise<unit> =
    listOf uri "file"
    |> Promise.map (fun list ->
        match list |> Option.bind (fun l -> componentsOf l |> Array.tryFind (fun c -> c.key = key)) with
        | Some c -> Vs.info (needsText c)
        | None when list.IsSome -> Vs.info $"There is no Ranvier.View component {key} in this file."
        | None -> ())

/// ranvier.preview.restart: writes the harness again and starts a new host on the open component. Once that host is
/// ready, the props file is asked for again.
let restart () : JS.Promise<unit> =
    match session with
    | None ->
        Vs.info "No preview is open."
        Promise.lift ()
    | Some s ->
        promise {
            let! table = hostTable ()

            match PreviewHarness.hostVersions s.Project (settings ()).PreviewHostVersion table with
            | Error message -> Vs.warn message
            | Ok versions ->
                let! folder = PreviewHarness.write s.Root s.Project versions
                s.Again <- true
                do! s.Host.start folder s.Project s.Key (propsFileOf folder s.Key) s.Project.cssBindings
        }

/// ranvier.preview.resetState: the host sets every knob back to its generated value
let resetState () : JS.Promise<unit> =
    match session with
    | Some s -> s.Host.send (json {| t = "reset" |})
    | None -> Vs.info "No preview is open."

    Promise.lift ()

/// After a save of an F# file: while a preview is open, a file of its project asks for the props file again
let saved (document: TextDocument) : unit =
    match session with
    | Some s when Vs.isFSharp document ->
        let uri = string document.uri

        if uri = s.Uri then
            regenerate s
        else
            let project =
                match projects.TryGetValue uri with
                | true, known -> known
                | _ ->
                    let asking =
                        Client.previewList uri "file"
                        |> Promise.map (fun answer ->
                            match answer with
                            | Ok(Some list) when not (isNull (box list.project)) -> list.project.path
                            | _ ->
                                projects.Remove uri |> ignore
                                null)

                    projects[uri] <- asking
                    asking

            project
            |> Promise.iter (fun path ->
                if isCurrent s && not (isNull path) && pathKey path = pathKey s.Project.path then
                    regenerate s)
    | _ -> ()

let init (extensionUri: Uri) (current: unit -> Settings.Settings) : unit =
    extension <- Some extensionUri
    settings <- current
