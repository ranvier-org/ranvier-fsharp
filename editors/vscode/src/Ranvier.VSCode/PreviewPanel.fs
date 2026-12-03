/// The preview panel: one webview, of view type `ranvier.preview`, that shows the open preview (dist/preview.js): the
/// host's status, the component's knobs and its callback log. The session posts the panel's messages
/// (PreviewMessages.ToPanel) through `post`, which keeps what shows the current state.
/// <remarks>
/// A webview loads again each time it is shown, and a message posted before its script says `ready` is lost. So nothing
/// is posted until then, and each `ready` gets what was kept: the component, the host's state, the last status and the
/// last note on it, the knobs (with the values set since), the unresolved stylesheets, the last fault, the host's
/// cursor, then the log in one message. The log is kept as the view keeps it: identical calls in a row are one row with
/// a count, the last `limit` rows are kept, and no call is kept or posted while the view has it paused. A frame of
/// pixels is posted as it comes, to a webview that is ready, and kept nowhere: the host paints the next, and a webview
/// that loads asks for a repaint itself.
/// </remarks>
module Ranvier.VSCode.PreviewPanel

open Fable.Core
open Fable.Core.JsInterop
open Vscode
open Ranvier.VSCode.PreviewMessages

let viewType = "ranvier.preview"

/// The log rows kept when the component does not say
[<Literal>]
let private DefaultLimit = 500

type private State =
    { mutable Panel: WebviewPanel option
      /// The webview has said `ready` since it last loaded
      mutable Ready: bool
      mutable Extension: Uri option
      /// Runs what the webview asks of the preview
      mutable OnMessage: FromPanel -> unit
      mutable OnClosed: unit -> unit
      mutable Component: ToPanel option
      mutable Host: ToPanel option
      /// The last status that is not a note on the one before it, and the last note on it
      mutable Status: ToPanel option
      mutable Note: ToPanel option
      mutable Knobs: ToPanel option
      mutable Unresolved: ToPanel option
      mutable Fault: ToPanel option
      /// The CSS cursor of the host's last `cursor`, or null
      mutable Cursor: string
      Log: ResizeArray<LogEntry>
      mutable Paused: bool }

let private state =
    { Panel = None
      Ready = false
      Extension = None
      OnMessage = ignore
      OnClosed = ignore
      Component = None
      Host = None
      Status = None
      Note = None
      Knobs = None
      Unresolved = None
      Fault = None
      Cursor = null
      Log = ResizeArray()
      Paused = false }

let private nonce () : string =
    emitJsExpr () "Array.from({length: 32}, () => 'ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789'[Math.floor(Math.random() * 62)]).join('')"

let private html (webview: Webview) (extension: Uri) : string =
    let script = webview.asWebviewUri (Uri.joinPath (extension, [| "dist"; "preview.js" |]))
    let style = webview.asWebviewUri (Uri.joinPath (extension, [| "dist"; "preview.css" |]))
    let n = nonce ()
    let csp = $"default-src 'none'; img-src {webview.cspSource} data:; style-src {webview.cspSource} 'unsafe-inline'; font-src {webview.cspSource}; script-src 'nonce-{n}';"

    $"""<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta http-equiv="Content-Security-Policy" content="{csp}">
<meta name="viewport" content="width=device-width, initial-scale=1">
<link rel="stylesheet" href="{string style}">
<title>Preview</title>
</head>
<body>
<div id="app"></div>
<script nonce="{n}" src="{string script}"></script>
</body>
</html>"""

let private send (message: ToPanel) : unit =
    match state.Panel with
    | Some panel when state.Ready -> panel.webview.postMessage (box message) |> ignore
    | _ -> ()

/// Posts a message of the wire's own shape (a tag in `t`) to a webview that is ready
let private sendWire (message: obj) : unit =
    match state.Panel with
    | Some panel when state.Ready -> panel.webview.postMessage message |> ignore
    | _ -> ()

/// The knobs message with `value` for the knob at `path`
let private withValue (path: string) (value: string) (knobs: ToPanel) : ToPanel =
    if isNull knobs.items then
        knobs
    else
        {| knobs with items = knobs.items |> Array.map (fun k -> if k.path = path then {| k with value = value |} else k) |}

let private forget () =
    state.Component <- None
    state.Host <- None
    state.Status <- None
    state.Note <- None
    state.Knobs <- None
    state.Unresolved <- None
    state.Fault <- None
    state.Cursor <- null
    state.Log.Clear()
    state.Paused <- false

/// Adds a call to the log as the view does: onto the last row when it is the same call, else as a row of its own,
/// keeping the last `limit` rows
let private logged (message: ToPanel) : unit =
    let limit =
        match state.Component with
        | Some c when c.limit > 0 -> c.limit
        | _ -> DefaultLimit

    let args = if isNull message.args then [||] else message.args
    let last = state.Log.Count - 1

    if last >= 0 && state.Log[last].path = message.path && state.Log[last].args = args then
        state.Log[last] <- {| state.Log[last] with at = message.at; count = state.Log[last].count + 1 |}
    else
        state.Log.Add
            {| path = message.path
               args = args
               at = message.at
               count = 1 |}

        if state.Log.Count > limit then
            state.Log.RemoveRange(0, state.Log.Count - limit)

/// Keeps what a webview that loads needs of `message`. A component starts from nothing but the host's state and the
/// pause; a host that builds or starts makes the last status and fault stale, and an applied status the fault, unless it
/// is a note on the status before it.
let private remember (message: ToPanel) : unit =
    match message.tag with
    | "component" ->
        let host = state.Host
        let paused = state.Paused
        forget ()
        state.Host <- host
        state.Paused <- paused
        state.Component <- Some message
    | "host" ->
        state.Host <- Some message

        if message.state = "building" || message.state = "starting" then
            state.Status <- None
            state.Note <- None
            state.Fault <- None
            state.Cursor <- null
    | "status" ->
        match state.Status with
        // A note keeps the status it notes, and an applied note does not clear the fault
        | Some previous when isNote previous message -> state.Note <- Some message
        | _ ->
            state.Status <- Some message
            state.Note <- None

            if message.state = "applied" then
                state.Fault <- None
    | "knobs" ->
        match state.Component with
        | Some c when not (isNull message.key) && message.key <> c.key -> ()
        | _ -> state.Knobs <- Some message
    | "knob" -> state.Knobs <- state.Knobs |> Option.map (withValue message.path message.value)
    | "unresolved" -> state.Unresolved <- Some message
    | "fault" -> state.Fault <- Some message
    | "log" -> logged message
    | _ -> ()

/// Posts what was kept, in the order the webview builds on: the component first, the log last
let private replay () : unit =
    for kept in [ state.Component; state.Host; state.Status; state.Note; state.Knobs; state.Unresolved; state.Fault ] do
        match kept with
        | Some message -> send message
        | None -> ()

    if not (isNull state.Cursor) then
        sendWire {| t = "cursor"; cursor = state.Cursor |}

    send {| toPanel "logs" with entries = state.Log.ToArray(); paused = state.Paused |}

let private received (message: FromPanel) : unit =
    match message.tag with
    | "ready" ->
        state.Ready <- true
        replay ()
    | "clearLog" -> state.Log.Clear()
    | "pause" -> state.Paused <- true
    | "resume" -> state.Paused <- false
    | "set" when not (isNull message.path) && not (isNull message.value) ->
        state.Knobs <- state.Knobs |> Option.map (withValue message.path message.value)
        state.OnMessage message
    | _ -> state.OnMessage message

let private create (title: string) : WebviewPanel =
    let extension = state.Extension |> Option.defaultWith (fun () -> failwith "PreviewPanel.init was not called")

    let options =
        CreateWebviewPanel.Options.Create(
            retainContextWhenHidden = false,
            enableScripts = true,
            localResourceRoots = [| Uri.joinPath (extension, [| "dist" |]) |]
        )

    let panel =
        Exports.window.createWebviewPanel.Invoke(
            viewType,
            title,
            U2.Case2(CreateWebviewPanel.ShowOptions.Create(ViewColumn.Beside, true)),
            Some options
        )

    panel.webview.html <- html panel.webview extension

    let subscriptions = ResizeArray<Disposable>()
    subscriptions.Add(Vs.on panel.webview.onDidReceiveMessage (fun m -> received (unbox m)))

    // A hidden webview is unloaded: what comes meanwhile waits for the `ready` of the next load
    subscriptions.Add(
        Vs.on panel.onDidChangeViewState (fun _ ->
            if not panel.visible then
                state.Ready <- false)
    )

    subscriptions.Add(
        Vs.onSignal panel.onDidDispose (fun () ->
            state.Panel <- None
            state.Ready <- false
            forget ()

            for s in subscriptions do
                s.dispose () |> ignore

            state.OnClosed ())
    )

    panel

/// Keeps `message` for the webview, and posts it once the webview is ready; a call while the log is paused is dropped
let post (message: ToPanel) : unit =
    if not (message.tag = "log" && state.Paused) then
        remember message
        send message

/// Posts a frame of the host's pixels, the whole payload with its header, as `{ t: "pixels", data }`; nothing is kept
let postPixels (bytes: byte[]) : unit = sendWire {| t = "pixels"; data = bytes |}

/// Posts the host's CSS cursor as `{ t: "cursor", cursor }`, and keeps it for a webview that loads again
let postCursor (cursor: string) : unit =
    state.Cursor <- cursor
    sendWire {| t = "cursor"; cursor = cursor |}

/// Opens the panel on `label`, or shows it renamed. `onMessage` runs what the webview asks of the preview (all but
/// `ready`, `clearLog`, `pause` and `resume`), and `onClosed` runs when the user closes the panel.
let show (label: string) (onMessage: FromPanel -> unit) (onClosed: unit -> unit) : unit =
    let title = $"Preview · {label}"
    state.OnMessage <- onMessage
    state.OnClosed <- onClosed

    match state.Panel with
    | Some panel ->
        panel.title <- title
        panel.reveal (ViewColumn.Beside, true)
    | None ->
        state.Ready <- false
        state.Panel <- Some(create title)

let init (extension: Uri) : unit = state.Extension <- Some extension
