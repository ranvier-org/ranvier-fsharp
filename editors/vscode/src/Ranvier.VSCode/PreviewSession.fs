/// The open preview: the component it shows and its project's host. While it lasts, a save of an F# file of its
/// project asks the server for the props file again (`saved`), and a failure of the generated file is asked for once
/// more, then reported as the generator's bug. The host's messages go to the panel (PreviewPanel).
module Ranvier.VSCode.PreviewSession

open System.Collections.Generic
open Fable.Core
open Fable.Core.JsInterop
open Vscode
open Ranvier.VSCode.PreviewMessages

module PP = Rfs.PreviewProtocol
module W = Ranvier.View.Preview.Protocol

/// What the panel says when the generated props file still fails after it was made again. The server generates from
/// its view of the files, unsaved changes included, so the file can be ahead of what is on disk.
[<Literal>]
let GeneratorBug =
    "the generated props file does not compile, either because a file of the project has unsaved changes or because of a bug in Ranvier for F#"

/// What the panel says when a source was saved while a host that misses such a save started
[<Literal>]
let SavedEarly = "saved while the preview started: restart the preview to see it"

/// What the panel says when a source was saved during the harness's last build, which did not run again: the compiler
/// may have read the source before the save, and then no host shows it
[<Literal>]
let SavedInBuild = "saved while the preview built: restart the preview if the window does not show it"

/// What a failure of the generated file has led to
type internal Retry =
    /// Nothing asked yet
    | Clear
    /// The props file was asked for once more
    | Asked
    /// The generator's bug was shown: nothing more is asked until a status says `applied`
    | Reported

type internal Session =
    { /// The component's file, the URI the server is asked with
      Uri: string
      Key: string
      Label: string
      Project: PP.Project
      /// The workspace folder: the harness lives under it, and CSS stylesheet entries are relative to it
      Root: Uri
      /// The version of the host's Hmr
      mutable Hmr: string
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
      /// The panel was shown the host's output in the last 200 ms
      mutable Shown: bool
      /// Output came since, and is due in the panel when the 200 ms end
      mutable Due: bool
      /// The panel's last resize, sent again whenever the host is ready
      mutable Size: W.Frame option
      /// The host sent a `fault` since its last status: the exception of a failure that follows it
      mutable HostFault: bool
      /// A `ready` came with no knobs of the open key since the host started, and no status has come since
      mutable Unopened: bool
      /// What the host's `hello` said it shows on: "panel" or "window" (an old host's silence), null before the `hello`
      mutable Surface: string
      mutable Closed: bool }

let mutable private read: unit -> Settings.Settings = Settings.read
let mutable private extension: Uri option = None
let mutable private session: Session option = None
/// The target the panel's picker chose: it wins over the setting, which is not written, until the setting changes. Null
/// until the picker is used.
let mutable private chosenTarget: string = null
/// The project file of each file saved during a preview, as the server answered; null for none
let private projects = Dictionary<string, JS.Promise<string>>()

let settings () : Settings.Settings = read ()

let private parse (text: string) : obj =
    emitJsExpr text "(() => { try { return JSON.parse($0); } catch (e) { return null; } })()"

/// A message to the host, as a JSON frame
let json (message: obj) : W.Frame = W.Json(emitJsExpr message "JSON.stringify($0)")

let internal current () : Session option = session

/// Where the preview renders: the picker's choice, else the setting
let target () : string =
    if isNull chosenTarget then (settings ()).PreviewTarget else chosenTarget

/// Readies `host` for its next `start`: it paints for the panel when the target is `panel` and the Hmr `hmr` takes
/// `-panel`; an older Hmr gets nothing new, and its host opens a window
let prepare (host: PreviewHost.PreviewHost) (hmr: string) : unit =
    host.WantsPanel <- target () = "panel"
    host.Panel <- host.WantsPanel && PreviewHarness.panelHost hmr

/// The props file of the component `key` in the harness `folder`
let propsFileOf (folder: Uri) (key: string) : string =
    Node.join [| folder.fsPath; "props"; key + ".fs" |]

/// The host versions table shipped with the extension (media/preview-hosts.json), or an empty one
let hostTable () : JS.Promise<obj> =
    match extension with
    | None -> Promise.lift (createObj [])
    | Some ext ->
        emitJsExpr
            (Exports.workspace.fs, Uri.joinPath (ext, [| "media"; "preview-hosts.json" |]))
            """Promise.resolve($0.readFile($1)).then(
                b => { try { return JSON.parse(new TextDecoder().decode(b)); } catch (e) { return {}; } },
                () => ({}))"""

/// Sends `message` to the open preview's host; false when no preview is open
let toHost (message: obj) : bool =
    match session with
    | Some s ->
        s.Host.send (json message)
        true
    | None -> false

/// Writes an input request of the panel to the open preview's host, unchanged, and drops it when no host is connected
let input (message: obj) : unit =
    match session with
    | Some s -> s.Host.sendLive (json message)
    | None -> ()

/// Sizes the open preview's window, now and each time its host is ready: a restarted host opens at its default size. A
/// size the host has been sent already is not sent again: a panel that loads again posts Fit's size anew, and the host
/// would answer with a second full frame on top of the repaint.
let resize (width: int) (height: int) (scale: float) : unit =
    match session with
    | Some s ->
        let frame = json {| t = "resize"; width = width; height = height; scale = scale |}

        if s.Size <> Some frame then
            s.Size <- Some frame
            s.Host.send frame
    | None -> ()

let private isCurrent (s: Session) =
    match session with
    | Some current -> obj.ReferenceEquals(current, s)
    | None -> false

/// A path as two paths are compared: full, with forward slashes, and in lower case on Windows
let private pathKey (path: string) : string =
    let full = (Node.fullPath path).Replace('\\', '/')
    if Node.isWindows then full.ToLowerInvariant() else full

/// The setting's stylesheets as the server takes them: a CSS file (an entry ending `.css` that names a file, resolved
/// against the workspace folder) as its full path, and anything else as an F# name, as written without the double
/// backticks of a quoted identifier. `MyApp.Theme.css` with no such file is the value `css` of a module `MyApp.Theme`.
let private stylesheetsFor (root: string) (entries: string[]) : JS.Promise<string[]> =
    entries
    |> Array.map (fun entry ->
        let e = (string entry).Trim()
        let name = e.Replace("``", "")

        if e.ToLowerInvariant().EndsWith ".css" then
            let path = Node.resolveFrom root e
            PreviewHarness.isFile (Vs.uriOfFile path) |> Promise.map (fun found -> if found then path else name)
        else
            Promise.lift name)
    |> Promise.all

/// Asks the server for the props file of the component `key` of the file `uri`, with the setting's stylesheets, CSS
/// files resolved against the workspace folder `root`
let generate (uri: string) (key: string) (root: string) : JS.Promise<Result<PP.GenerateAnswer option, string>> =
    stylesheetsFor root (settings ()).PreviewStylesheets
    |> Promise.bind (fun sheets -> Client.previewGenerate uri key sheets)

/// Forgets the project of each file saved so far: a new preview asks again
let forgetProjects () : unit = projects.Clear()

/// Shows the panel the stylesheets of the setting that the answer says the generator could not resolve
let unresolved (answer: PP.GenerateAnswer) : unit =
    PreviewPanel.post {| toPanel "unresolved" with unresolved = (if isNull answer.stylesheets then [||] else answer.stylesheets) |}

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
            let notMade (why: string) = $"the props file of {s.Label} was not made again: {why}"

            generate s.Uri s.Key s.Root.fsPath
            |> Promise.bind (fun answer ->
                match answer with
                | _ when s.Closed -> Promise.lift ()
                | Ok(Some a) when not (isNull a.text) ->
                    unresolved a

                    // writeProps compares with the text on disk, so a forced answer that is already there writes nothing
                    if force || a.hash <> s.Hash then
                        PreviewHarness.writeProps s.Folder s.Key a.text
                        |> Promise.map (fun _ -> s.Hash <- a.hash)
                    else
                        Promise.lift ()
                | Ok(Some a) ->
                    let text = notMade a.reason
                    Client.log $"[preview] {text}"
                    PreviewPanel.post {| toPanel "fault" with message = text |}
                    Promise.lift ()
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

/// How long after a `ready` with no knobs of the open key the open counts as failed, when no status came meanwhile: Hmr
/// 0.3.0 sends the status of its `-open` right after its `ready`, and its knobs after that
[<Literal>]
let private OpenGraceMs = 2000

/// Hmr 0.2.0 reports a failed `-open` inside its `ready` alone, and sends nothing after it: a `ready` that came with no
/// knobs of the open key since the host started, followed by no status for OpenGraceMs, says the component did not open
let private checkOpened (s: Session) : unit =
    if not (s.Host.SentKnobs s.Key) then
        s.Unopened <- true

        JS.setTimeout
            (fun () ->
                if s.Unopened && isCurrent s && not s.Closed && not (s.Host.SentKnobs s.Key) then
                    s.Unopened <- false
                    let text = $"{s.Label} did not open; the ready status's detail and the Ranvier output say why"
                    Client.log $"[preview] {text}"
                    PreviewPanel.post {| toPanel "fault" with message = text |})
            OpenGraceMs
        |> ignore

/// The retry rule for a generated file that fails. A failure counts once: the host repeats its last status, `ms` and
/// diagnostics included, to carry a note or for a client that reconnects, and that repeat is not a new failure. While a
/// request for the props file is in flight or due, a failure is of the file that request replaces: it is recorded, so a
/// note that repeats it once the answer is written is known as a repeat, and the rule does not move.
/// <remarks>
/// A props file whose preview throws as it builds is no compile error, and a new file cannot fix it: the rule leaves it,
/// and the exception is the panel's fault, the host's own `fault` when one came with the failure.
/// </remarks>
let private onStatus (s: Session) (status: W.Status) : unit =
    if status.state <> "ready" then
        s.Unopened <- false

    match status.state with
    | "ready" ->
        match s.Size with
        | Some frame -> s.Host.send frame
        | None -> ()

        checkOpened s

        // Hmr 0.2.0 takes the sources as the build compiled them: a save during the last build or the warm-up is
        // missed until its declaration changes again. Hmr 0.3.0 reloads a save made after the project compiled, but
        // not one the compile of the last build may have missed.
        let saved =
            if s.Host.SavedBeforeReady && not (PreviewHarness.catchesEarlySaves s.Hmr) then Some SavedEarly
            elif s.Host.SavedInLastBuild then Some SavedInBuild
            else None

        match saved with
        | Some text ->
            Client.log $"[preview] {text}"
            PreviewPanel.post {| toPanel "fault" with message = text |}
        | None -> ()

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

                match status.diagnostics |> Array.tryFind (PreviewWire.isBuildThrow status.detail) with
                | Some thrown ->
                    let text = $"the preview of {s.Key} failed to build: {PreviewWire.messageOf thrown}"
                    Client.log $"[preview] {text}"

                    if not s.HostFault then
                        PreviewPanel.post {| toPanel "fault" with message = text; path = file |}
                | None when not (s.Busy || s.Again) ->
                    match s.Retry with
                    | Clear ->
                        s.Retry <- Asked
                        s.Force <- true
                        Client.log $"[preview] the generated props file failed, so it is asked for once more: {file}"
                        regenerate s
                    | Asked ->
                        s.Retry <- Reported
                        Client.log $"[preview] {GeneratorBug}: {file}"
                        PreviewPanel.post {| toPanel "fault" with message = $"{GeneratorBug}: {file}"; path = file |}
                    | Reported -> ()
                | None -> ()
    | _ -> ()

/// The panel's message for the host's `status`, with `detail` as its detail
let private statusOf (status: W.Status) (detail: string) : ToPanel =
    {| toPanel "status" with
        state = status.state
        ms = status.ms
        diagnostics = status.diagnostics
        detail = detail |}

/// A status's detail with the note that the preview opens in a window, as the host's own notes follow its detail
let private noWindowNote (hmr: string) (detail: string) : string =
    let note = $"the preview opens in a window because this host (Hmr {hmr}) predates panel frames"
    if System.String.IsNullOrEmpty detail then note else detail + "; " + note

/// Passes the host's messages to the panel, and acts on its statuses
let private received (s: Session) (frame: W.Frame) : unit =
    match frame with
    | W.Json text ->
        let m = parse text

        if not (isNull m) then
            match string m?t with
            | "status" ->
                let status = unbox<W.Status> m

                PreviewPanel.post (statusOf status status.detail)

                onStatus s status
                s.HostFault <- false

                // A host that predates panel frames opens a window: told once it is ready, as a note on its status
                if status.state = "ready" && s.Host.StartedInWindow then
                    PreviewPanel.post (statusOf status (noWindowNote s.Hmr status.detail))
            | "knobs" ->
                PreviewPanel.post
                    {| toPanel "knobs" with
                        key = m?key
                        items = m?items
                        stylesheets = m?stylesheets |}
            | "knob" -> PreviewPanel.post {| toPanel "knob" with path = m?path; value = m?value |}
            | "log" -> PreviewPanel.post {| toPanel "log" with path = m?path; args = m?args; at = m?at |}
            | "fault" ->
                s.HostFault <- true
                PreviewPanel.post {| toPanel "fault" with message = m?message |}
            | "hello" -> s.Surface <- (if isNull m?surface then "window" else string m?surface)
            | "cursor" when jsTypeof m?cursor = "string" -> PreviewPanel.postCursor (string m?cursor)
            | "clipboard" when jsTypeof m?text = "string" ->
                Exports.env.clipboard.writeText (string m?text)
                |> Vs.toPromise
                |> Promise.catch (fun error -> Client.log $"[preview] the clipboard was not written: {Node.errorText (box error)}")
                |> ignore
            | _ -> ()
    | W.Binary bytes -> PreviewPanel.postPixels bytes

let private hostChanged (s: Session) (state: string) : unit =
    PreviewPanel.post
        {| toPanel "host" with
            state = state
            output = s.Host.Output
            detail = s.Host.Reason
            surface = (if state = "running" then s.Surface else null) |}

/// The progress of a build or a start: the host's output, in the panel at once, then at most every 200 ms
let rec private progress (s: Session) : unit =
    if s.Shown then
        s.Due <- true
    elif isCurrent s && (s.Host.State = "building" || s.Host.State = "starting") then
        s.Shown <- true
        s.Due <- false
        hostChanged s s.Host.State

        JS.setTimeout
            (fun () ->
                s.Shown <- false

                if s.Due then
                    progress s)
            200
        |> ignore

/// The host's events, for the session's life: the host itself lives on, for the next session of its project
let private subscribe (s: Session) : unit =
    s.Subscriptions.Add(s.Host.onMessage |> Observable.subscribe (fun frame -> if isCurrent s then received s frame))
    s.Subscriptions.Add(s.Host.onState |> Observable.subscribe (fun state -> if isCurrent s then hostChanged s state))
    s.Subscriptions.Add(s.Host.onOutput |> Observable.subscribe (fun _ -> if isCurrent s then progress s))

/// Starts the session of the component `key` (`label`) of the file `uri`, on `host` of Hmr `hmr`, whose props file in
/// `folder` has `hash`. The open session ends, and its host stops when it is another one; the panel stays, so its size
/// carries over.
let internal start
    (uri: string)
    (key: string)
    (label: string)
    (project: PP.Project)
    (root: Uri)
    (folder: Uri)
    (host: PreviewHost.PreviewHost)
    (hash: string)
    (hmr: string)
    : Session =
    let size = session |> Option.bind (fun old -> old.Size)

    match session with
    | Some old ->
        endSession old

        if not (obj.ReferenceEquals(old.Host, host)) then
            old.Host.stop () |> ignore
    | None -> ()

    let next =
        { Uri = uri
          Key = key
          Label = label
          Project = project
          Root = root
          Hmr = hmr
          Folder = folder
          Host = host
          Subscriptions = ResizeArray()
          Hash = hash
          Busy = false
          Again = false
          Force = false
          Retry = Clear
          Acted = null
          Shown = false
          Due = false
          Size = size
          HostFault = false
          Unopened = false
          Surface = null
          Closed = false }

    session <- Some next
    subscribe next
    next

/// Writes the harness again and starts a new host on the open component, unless the session ends meanwhile: a props file
/// that is gone (the preview's folder deleted) is asked for and written first, since the host opens it as it starts.
/// Once that host is ready, the props file is asked for again, and written whatever its hash, and the window is sized
/// again.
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
                if versions.note <> "" then
                    Client.log $"[preview] {versions.note}"

                s.Hmr <- versions.hmr
                let! folder = PreviewHarness.write s.Root s.Project versions
                let! present = PreviewHarness.isFile (PreviewHarness.propsUri folder s.Key)

                if not present && not s.Closed then
                    match! generate s.Uri s.Key s.Root.fsPath with
                    | Ok(Some a) when not (isNull a.text) ->
                        let! _ = PreviewHarness.writeProps folder s.Key a.text
                        s.Hash <- a.hash
                    | _ -> Client.log $"[preview] the props file of {s.Label} is gone, and was not made again before the restart"

                // A host started for a closed session would run with no panel until VS Code closes
                if not s.Closed then
                    s.Again <- true
                    s.Force <- true
                    prepare s.Host s.Hmr
                    do! s.Host.start folder s.Project s.Key (propsFileOf folder s.Key) s.Project.cssBindings
        }

/// The panel's picker chose `chosen` ("panel" or "native"): the open preview's host starts again with it, and so does
/// each one after it, for the rest of this VS Code session, until the setting changes. The setting is not written. A
/// change of target drops the kept size: Fit's size is the panel area's, and a window opened at it would show "Size" in
/// the picker; the panel posts Fit again once a panel host runs.
let setTarget (chosen: string) : JS.Promise<unit> =
    if chosen <> target () then
        match session with
        | Some s -> s.Size <- None
        | None -> ()

    chosenTarget <- chosen
    restart ()

/// The setting `ranvier.preview.target` changed: it applies again, at the next host start, over the picker's choice
let targetSettingChanged () : unit = chosenTarget <- null

/// The user closed the panel: the session ends, and its host stops
let close () : unit =
    match session with
    | Some s ->
        endSession s
        s.Host.stop () |> ignore
    | None -> ()

/// After a save of an F# file: while a preview is open, a file of its project asks for the props file again
let saved (document: TextDocument) : unit =
    match session with
    | Some s when Vs.isFSharp document ->
        let uri = string document.uri
        // A save while the host builds or starts may be missed by it; any F# file, since a project it references counts
        s.Host.Saved()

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
    read <- current
