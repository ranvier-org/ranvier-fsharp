/// The preview host of a project: the manager builds the harness PreviewHarness wrote, runs its `Preview.Host.dll` with
/// a pipe, and talks to it with the frames of Ranvier.View.Preview.Protocol (the Hmr README's "Preview mode" is the
/// contract). It keeps the knob values it sees, per component key, and restores them in the next host it starts.
module Ranvier.VSCode.PreviewHost

open System.Collections.Generic
open Fable.Core
open Fable.Core.JsInterop
open Vscode
open Ranvier.View.Preview.Protocol

module PP = Rfs.PreviewProtocol

/// Why a harness build failed when a running host holds the harness's files (Review Focus 2): another VS Code window's,
/// or one left from an earlier session that a crashed editor did not stop
[<Literal>]
let OtherWindow = "a preview of this project is already running (another window, or a host left from an earlier session)"

/// What to update when the host's protocol has another major version than this extension's copy; None when it matches
let versionProblem (protocol: string) : string option =
    let text = if isNull protocol then "" else protocol
    let dot = text.IndexOf '.'
    let head = if dot < 0 then text else text.Substring(0, dot)

    let major =
        match System.Int32.TryParse head with
        | true, value -> value
        | _ -> -1

    if major = Major then
        None
    elif major > Major then
        Some $"this extension is too old for the project's Ranvier.View (protocol {text}); update Ranvier for F#"
    else
        Some $"the project's Ranvier.View is too old for this extension (protocol {text})"

/// A build output line saying that a running process holds a harness file: MSB3027 or MSB3021 for a file locked by a
/// process or in use. Every error line of the harness's build ends with its project, Preview.Host.fsproj, so that name
/// says nothing: a copy that fails for another reason, such as a path past Windows' limit, is no lock.
let isLockedLine (line: string) : bool =
    (line.Contains "MSB3027" || line.Contains "MSB3021")
    && (line.Contains "locked by" || line.Contains "being used by another process")

[<Literal>]
let private RetryMs = 200

[<Literal>]
let private ConnectMs = 30000.

[<Literal>]
let private GraceMs = 2000

[<Literal>]
let private KeptLines = 50

/// The lines of standard error an exit with 2 gives as its reason
[<Literal>]
let private ReasonLines = 2

/// The restarts allowed in a row from hosts that exit with 3 before their `status ready`: one more is a crash loop,
/// failed rather than built and started again. A host that was ready and then asks for a restart is not counted.
[<Literal>]
let private MaxEarlyRestarts = 5

let private parse (text: string) : obj =
    emitJsExpr text "(() => { try { return JSON.parse($0); } catch (e) { return null; } })()"

let private stringify (value: obj) : string = emitJsExpr value "JSON.stringify($0)"

/// The `t` of a JSON frame, or null
let private kindOf (frame: Frame) : string =
    match frame with
    | Json text ->
        let message = parse text
        if isNull message then null else message?t
    | Binary _ -> null

/// Runs `command`, giving each line of its stdout and stderr to `onLine`, with true for a line of stderr, then its exit
/// code (-1 for a signal or a process that did not start) to `onEnd`, once. The end waits for the output to close, at
/// most 1 s after the exit: a process the child started can hold the output open.
let private runProcess (command: string) (args: string[]) (onLine: bool -> string -> unit) (onEnd: int -> unit) : Node.ChildProcess =
    let child = Node.spawn command args
    let mutable ended = false

    let reader (isError: bool) (stream: Node.Readable) =
        let mutable partial = ""
        stream.utf8 ()

        stream.onText (fun text ->
            let parts = (partial + text).Split '\n'
            partial <- parts[parts.Length - 1]

            for i in 0 .. parts.Length - 2 do
                onLine isError (parts[i].TrimEnd '\r'))

        fun () ->
            if partial <> "" then
                onLine isError (partial.TrimEnd '\r')
                partial <- ""

    let flushOut = reader false child.stdout
    let flushErr = reader true child.stderr
    let codeOf (code: obj) = if isNull code then -1 else unbox<int> code

    let finish (code: int) =
        if not ended then
            ended <- true
            flushOut ()
            flushErr ()
            onEnd code

    child.onError (fun error ->
        if not ended then
            onLine true $"{command}: {Node.errorText error}"
            finish -1)

    child.onClose (fun code -> finish (codeOf code))
    child.onExit (fun code -> JS.setTimeout (fun () -> finish (codeOf code)) 1000 |> ignore)
    child

/// The preview host of one project. `start` builds the harness and runs the host, `send` writes a frame to it, `stop`
/// ends it. The state (`onState`) is `stopped`, `building`, `starting` (the host runs, before its `hello`), `running`
/// or `failed`, with `Reason` and the last 50 lines of `Output` saying why it stopped or failed.
/// <remarks>
/// The host's exit code decides what follows: 3 rebuilds and starts it again, 2 (the host cannot start or go on, as for
/// refused arguments or a failed warm-up) is `failed`, with the last lines of its standard error as the reason, and any
/// other code is `stopped`, 0 as the window closed. The sixth 3 in a row from hosts that never sent `status ready` is
/// `failed`. A frame sent before the host's `hello` waits for it, and an `open` waits for its `status ready`. Frames a
/// host did not get when it ended are dropped; the knob values reach the next host through `restore`.
/// </remarks>
[<AttachMembers>]
type PreviewHost(projectPath: string) =
    let messages = FSharp.Control.Event<Frame>()
    let states = FSharp.Control.Event<string>()
    let lines = FSharp.Control.Event<string>()
    // Knob values by component key, then by path: JSON text, as `set` and `restore` carry them
    let memory = Dictionary<string, Dictionary<string, string>>()
    // The keys whose `knobs` the running process has sent
    let knobsSent = HashSet<string>()
    let output = ResizeArray<string>()
    // The last lines of the running host's standard error: an exit with 2 gives its reason there
    let errors = ResizeArray<string>()
    let pending = ResizeArray<Frame>()
    let mutable state = "stopped"
    let mutable reason: string = null
    // One more for each process started: the callbacks of an earlier process compare and do nothing
    let mutable run = 0
    let mutable child: Node.ChildProcess option = None
    let mutable socket: Node.Socket option = None
    let mutable reader = FrameReader()
    let mutable greeted = false
    let mutable ready = false
    let mutable restoreDue = false
    let mutable stopping = false
    let mutable launch: (Uri * PP.Project * bool) option = None
    // The next host starts with `-panel`: it paints frames for the panel, with no window
    let mutable panel = false
    // The target the next host is asked for was `panel`, whether or not its Hmr takes `-panel`
    let mutable wantsPanel = false
    // What the running process was started with: `panel` and `wantsPanel` as they were then
    let mutable startedPanel = false
    let mutable startedWantsPanel = false
    let mutable openKey: string = null
    let mutable openFile: string = null
    // The key of the host's last `knobs`: the component whose knobs the panel shows
    let mutable shownKey: string = null
    // Exits with 3 in a row of hosts that never sent `status ready`
    let mutable earlyRestarts = 0
    // This process has sent `status ready`
    let mutable wasReady = false
    // The key of the `restore` this process got, until its `status ready`: until then a `knobs` of that key can predate
    // the restore, and does not replace the values restored. Also the key of an `open` with values remembered, until
    // the `applied` of that open sends them in a `restore`.
    let mutable restoring: string = null
    // The key of an `open` sent with values remembered, whose `restore` goes after the open's `applied`
    let mutable reopening: string = null
    // A source was saved while the harness built: the build may have compiled the text before the save
    let mutable savedInBuild = false
    // The harness was built again for a save during its build, since the host last became ready or `start` was called
    let mutable builtAgain = false
    // A source was saved after the build of the running host started and before its `status ready`, and not built since
    let mutable savedBeforeReady = false
    // A source was saved during the build of the running host, which did not run again for it
    let mutable savedInLastBuild = false
    // One more for each `start` and `stop`: a start that waited for the old process goes on only if none came after it
    let mutable calls = 0
    let mutable starting: (unit -> unit) list = []
    let mutable ending: (unit -> unit) list = []

    /// Runs a listener's call; a listener that throws is logged, and the host goes on
    let safely (f: unit -> unit) =
        try
            f ()
        with e ->
            Client.log $"[preview] a listener failed: {e.Message}"

    let setState (next: string) (why: string) =
        reason <- why
        Client.log (if isNull why then $"[preview] {next}" else $"[preview] {next}: {why}")

        if next <> state then
            state <- next
            safely (fun () -> states.Trigger next)

        if next <> "building" && next <> "starting" then
            let waiters = starting
            starting <- []

            for resolve in waiters do
                resolve ()

    let addLine (line: string) =
        output.Add line

        if output.Count > KeptLines then
            output.RemoveAt 0

        Client.log ("[preview] " + line)
        safely (fun () -> lines.Trigger line)

    let knobKey () = if isNull shownKey then openKey else shownKey

    let valuesOf (key: string) =
        match memory.TryGetValue key with
        | true, values -> values
        | _ ->
            let values = Dictionary<string, string>()
            memory[key] <- values
            values

    /// What the extension's own frames say: the open key, and the knob values the panel sets
    let note (frame: Frame) =
        match frame with
        | Json text ->
            let message = parse text

            if not (isNull message) then
                match string message?t with
                | "set" when not (isNull (knobKey ())) -> (valuesOf (knobKey ()))[string message?path] <- string message?value
                | "reset" when not (isNull (knobKey ())) -> memory.Remove(knobKey ()) |> ignore
                | "open" ->
                    openKey <- string message?key
                    openFile <- string message?file

                    // The open mounts the component from its defaults, and sends their knobs: the values remembered
                    // are kept from them, and restored once the open has applied
                    match memory.TryGetValue openKey with
                    | true, values when values.Count > 0 ->
                        reopening <- openKey
                        restoring <- openKey
                    | _ -> reopening <- null
                | _ -> ()
        | Binary _ -> ()

    /// What the host's frames say of the knobs: `knobs` gives every value of its key, `knob` one of the shown key's.
    /// A readonly knob's value is display text, never restored.
    let remember (message: obj) =
        match string message?t with
        | "knobs" ->
            let key = string message?key
            shownKey <- key
            knobsSent.Add key |> ignore
            let values = Dictionary<string, string>()

            for item in unbox<KnobInfo[]> message?items do
                if not item.readOnly && item.kind <> "readonly" then
                    values[item.path] <- item.value

            if key <> restoring then
                memory[key] <- values
        | "knob" when not (isNull shownKey) -> (valuesOf shownKey)[string message?path] <- string message?value
        | _ -> ()

    let write (frame: Frame) =
        match socket with
        | Some s -> s.write (Frame.encode frame)
        | None -> ()

    let flush () =
        let mutable go = true

        while go && greeted && pending.Count > 0 do
            let frame = pending[0]

            if not ready && kindOf frame = "open" then
                go <- false
            else
                pending.RemoveAt 0
                write frame

    let restoreFrame (key: string) : Frame option =
        match memory.TryGetValue key with
        | true, values when values.Count > 0 ->
            let entries = [| for KeyValue(path, value) in values -> {| path = path; value = value |} |]
            Some(Json(stringify {| t = "restore"; key = key; values = entries |}))
        | _ -> None

    let dropSocket () =
        match socket with
        | Some s ->
            socket <- None
            s.destroy ()
        | None -> ()
        greeted <- false
        ready <- false

    let finishStop () =
        stopping <- false

        if state <> "failed" then
            setState "stopped" null

        let waiters = ending
        ending <- []

        for resolve in waiters do
            resolve ()

    /// Ends the running process: `close` when the host is connected, then the kill of its tree after 2 s; at once
    /// without a connection
    let halt () =
        match child with
        | Some c ->
            stopping <- true

            if socket.IsSome then
                write (Json(stringify {| t = "close" |}))
                let gen = run
                JS.setTimeout (fun () -> if gen = run && child.IsSome then Node.killTree c) GraceMs |> ignore
            else
                Node.killTree c
        | None -> ()

    let fail (why: string) =
        setState "failed" why
        halt ()

    /// Ends the running process, if any; the promise ends with it
    let stopProcess () : JS.Promise<unit> =
        match child with
        | None -> Promise.lift ()
        | Some _ ->
            Promise.create (fun resolve _ ->
                ending <- ending @ [ resolve ]

                if not stopping then
                    halt ())

    let rec build () =
        match launch with
        | None -> ()
        | Some(folder, _, _) ->
            run <- run + 1
            let gen = run
            output.Clear()
            savedInBuild <- false
            savedBeforeReady <- false
            savedInLastBuild <- false
            setState "building" null
            let mutable locked = false

            let onLine _ line =
                if gen = run then
                    if isLockedLine line then
                        locked <- true

                    addLine line

            let args = [| "build"; Node.join [| folder.fsPath; "Preview.Host.fsproj" |]; "-c"; "Debug"; "-nologo" |]

            child <- Some(runProcess "dotnet" args onLine (fun code -> if gen = run then built code locked))

    and built (code: int) (locked: bool) =
        child <- None

        if stopping then
            pending.Clear()
            finishStop ()
        elif code = 0 && savedInBuild && not builtAgain then
            // The compiler may have read the source before the save, and the host takes what the build compiled as
            // applied: build once more. A save during that build is noted at `ready`.
            builtAgain <- true
            Client.log "[preview] a source was saved while the harness built, so it builds again"
            build ()
        elif code = 0 then
            savedBeforeReady <- savedInBuild
            savedInLastBuild <- savedInBuild
            startHost ()
        else
            pending.Clear()
            setState "failed" (if locked then OtherWindow else $"the preview harness did not build (dotnet build exited with {code})")

    and startHost () =
        match launch with
        | None -> ()
        | Some(folder, project, css) ->
            run <- run + 1
            let gen = run
            output.Clear()
            errors.Clear()
            knobsSent.Clear()
            reader <- FrameReader()
            greeted <- false
            ready <- false
            wasReady <- false
            restoreDue <- true
            startedPanel <- panel
            startedWantsPanel <- wantsPanel
            restoring <- null
            reopening <- null
            let name = "ranvier-preview-" + Node.randomHex 8

            let args =
                [| Node.join [| folder.fsPath; "bin"; "Debug"; project.targetFramework; "Preview.Host.dll" |]
                   "-project"
                   project.path
                   "-props"
                   Node.join [| folder.fsPath; "props" |]
                   "-open"
                   openKey
                   "-pipe"
                   name
                   if css then
                       "-css"
                   if panel then
                       "-panel" |]

            setState "starting" null
            let onLine isError (line: string) =
                if gen = run then
                    if isError && line.Trim() <> "" then
                        errors.Add line

                        if errors.Count > ReasonLines then
                            errors.RemoveAt 0

                    addLine line

            child <- Some(runProcess "dotnet" args onLine (fun code -> if gen = run then exited code))
            connect gen (Node.pipePath name) (Node.now ())

    /// Connects to the host's pipe, every 200 ms until it answers, for 30 s from `since`; again when the connection
    /// closes while the host runs
    and connect (gen: int) (path: string) (since: float) =
        if gen = run && child.IsSome && not stopping then
            let s = Node.connect path
            let mutable opened = false
            s.onError ignore

            s.onConnect (fun () ->
                if gen <> run || stopping then
                    s.destroy ()
                else
                    opened <- true
                    socket <- Some s
                    reader <- FrameReader()
                    greeted <- false
                    ready <- false)

            s.onData (fun chunk -> if gen = run && opened && not stopping then received chunk)

            s.onClose (fun () ->
                if gen = run then
                    if opened then
                        match socket with
                        | Some current when obj.ReferenceEquals(current, s) ->
                            socket <- None
                            greeted <- false
                            ready <- false
                            connect gen path (Node.now ())
                        | _ -> ()
                    elif Node.now () - since < ConnectMs then
                        JS.setTimeout (fun () -> connect gen path since) RetryMs |> ignore
                    elif child.IsSome && not stopping then
                        fail "the preview host did not open its pipe within 30 s")

    and received (chunk: byte[]) =
        let frames =
            try
                Ok(reader.Push(chunk, 0, chunk.Length))
            with e ->
                Error e.Message

        match frames with
        | Error message ->
            // The reader is unusable now, and a close would go down the broken connection: the kill comes at once
            dropSocket ()
            fail $"the preview host sent a frame this extension cannot read: {message}"
        | Ok frames ->
            let gen = run

            for frame in frames do
                if gen = run && state <> "failed" && not stopping then
                    try
                        handle frame
                    with e ->
                        Client.log $"[preview] a message of the host could not be read: {e.Message}"

    and handle (frame: Frame) =
        let message =
            match frame with
            | Json text -> parse text
            | Binary _ -> null

        let t: string = if isNull message then null else message?t

        match t with
        | "hello" ->
            safely (fun () -> messages.Trigger frame)

            match versionProblem (string message?protocol) with
            | Some problem -> fail problem
            | None ->
                greeted <- true
                setState "running" null

                if restoreDue then
                    restoreDue <- false

                    match restoreFrame openKey with
                    | Some restore ->
                        write restore
                        restoring <- openKey
                    | None -> ()

                flush ()
        | "status" ->
            if string message?state = "ready" then
                ready <- true
                wasReady <- true
                earlyRestarts <- 0
                restoring <- null
                builtAgain <- false

            safely (fun () -> messages.Trigger frame)

            // Its listeners have read them at this `ready`
            if string message?state = "ready" then
                savedBeforeReady <- false
                savedInLastBuild <- false

            // The `applied` of an open whose key has values remembered: they go to the host now, and the knobs that
            // answer them are remembered again
            let detail: string = if isNull message?detail then "" else string message?detail

            if string message?state = "applied" && detail.StartsWith "open:" && not (isNull reopening) && reopening = openKey then
                let key = reopening
                reopening <- null
                restoring <- null

                match restoreFrame key with
                | Some restore -> write restore
                | None -> ()

            flush ()
        | "knobs"
        | "knob" ->
            remember message
            safely (fun () -> messages.Trigger frame)
        | _ -> safely (fun () -> messages.Trigger frame)

    and exited (code: int) =
        child <- None
        dropSocket ()
        pending.Clear()

        if stopping then
            finishStop ()
        elif code = 3 then
            if not wasReady then
                earlyRestarts <- earlyRestarts + 1

            if earlyRestarts > MaxEarlyRestarts then
                setState "failed" $"the preview host asked for a restart {earlyRestarts} times before it was ready"
            else
                build ()
        elif code = 2 then
            // The host could not start or go on, and its standard error ends with the reason, or with the usage line
            // after it: 0.2.0 prints that line after every reason, 0.3.0 after a refused argument alone
            let why = if errors.Count = 0 then "; its output says why" else ": " + String.concat " | " errors
            setState "failed" $"the preview host could not start or go on (exit code 2){why}"
        elif code = 0 then
            setState "stopped" "the preview window was closed"
        else
            setState "stopped" $"the preview host exited with code {code}"

    member _.Project: string = projectPath

    /// The host's frames, `hello` first
    member _.onMessage: IEvent<Frame> = messages.Publish

    /// `stopped`, `building`, `starting`, `running` or `failed`
    member _.onState: IEvent<string> = states.Publish

    /// Each line the build and the host print, also written to the Ranvier output channel
    member _.onOutput: IEvent<string> = lines.Publish

    member _.State: string = state

    /// The next host to start gets `-panel`: set before `start`, and read when the host's process starts
    member _.Panel
        with get () = panel
        and set (value: bool) = panel <- value

    /// Why the host stopped or failed, or null
    member _.Reason: string = reason

    /// The last 50 lines of the build, or of the host once it started
    member _.Output: string[] = output.ToArray()

    /// The host has sent `status ready` on this connection
    member _.Ready: bool = ready

    /// The component the host opens, from `start` or the last `open` sent
    member _.Key: string = openKey

    /// The props file of `Key`, as `start` or the last `open` gave it
    member _.PropsFile: string = openFile

    /// The running process has sent `knobs` of the component `key`
    member _.SentKnobs(key: string) : bool = knobsSent.Contains key

    /// A source of the project, or of a project it references, was saved. During the harness build, the build runs
    /// once more when it ends; a save during that second build, and from then to the host's `status ready`, is
    /// recorded in `SavedBeforeReady`, and the save during the second build in `SavedInLastBuild` too.
    member _.Saved() : unit =
        match state with
        | "building" -> savedInBuild <- true
        | "starting"
        | "running" when not ready && not wasReady -> savedBeforeReady <- true
        | _ -> ()

    /// A source was saved after the build of the running host started, and before its first `status ready`: a host
    /// whose warm-up takes what the build compiled as applied (Hmr 0.2.0) misses that save
    member _.SavedBeforeReady: bool = savedBeforeReady

    /// A source was saved during the build of the running host, which did not run again for it, until the host's first
    /// `status ready`. The compiler may have read the source before the save, and then no host reloads it by itself:
    /// Hmr 0.3.0 compares each source with the checksum the build's PDB took as the compile ended, so the save looks
    /// applied.
    member _.SavedInLastBuild: bool = savedInLastBuild

    /// Builds the harness in `folder` and runs its host for `project`, opening `key` (whose props file, `propsFile`,
    /// is written already), with the project's CSS extracted when `css`. A running host is stopped first; a `start` or
    /// `stop` called while it ends wins, and this one then starts nothing. The promise ends once the host has said
    /// `hello`, or has failed or stopped, or once a later call has won.
    member _.start (folder: Uri) (project: PP.Project) (key: string) (propsFile: string) (css: bool) : JS.Promise<unit> =
        calls <- calls + 1
        let call = calls

        promise {
            do! stopProcess ()

            if call = calls then
                launch <- Some(folder, project, css)
                openKey <- key
                openFile <- propsFile
                shownKey <- null
                earlyRestarts <- 0
                builtAgain <- false
                pending.Clear()

                do!
                    Promise.create (fun resolve _ ->
                        starting <- starting @ [ resolve ]
                        build ())
        }

    /// Writes a frame to the host, once it has said `hello`; an `open`, and what follows it, once it is ready too
    member _.send(frame: Frame) : unit =
        note frame

        if child.IsSome && not stopping then
            pending.Add frame
            flush ()

    /// The next host was asked for the panel target, whatever its Hmr could do: set with `Panel`, before `start`
    member _.WantsPanel
        with get () = wantsPanel
        and set (value: bool) = wantsPanel <- value

    /// The last host started was asked for the panel target but has no `-panel`: it opens a window
    member _.StartedInWindow: bool = startedWantsPanel && not startedPanel

    /// Writes a frame to the connected host at once, and drops it when none is: the input of a surface that shows what
    /// the host sees is of no use later
    member _.sendLive(frame: Frame) : unit =
        if greeted && child.IsSome && not stopping then
            write frame

    /// Sends `close`, and kills the host's process tree if it still runs 2 s later. The promise ends with the process.
    /// A `start` still waiting for the old process starts nothing.
    member _.stop() : JS.Promise<unit> =
        calls <- calls + 1
        stopProcess ()

let private hosts = Dictionary<string, PreviewHost>()

/// The host of the project file `projectPath`, made on first use and kept, with its knob values, for the session. The
/// file is told by its full path, and on Windows whatever its case.
let forProject (projectPath: string) : PreviewHost =
    let full = Node.fullPath projectPath
    let key = if Node.isWindows then full.ToLowerInvariant() else full

    match hosts.TryGetValue key with
    | true, host -> host
    | _ ->
        let host = PreviewHost projectPath
        hosts[key] <- host
        host

/// Stops every host, as the extension deactivates
let stopAll () : JS.Promise<unit> =
    hosts.Values |> Seq.map (fun host -> host.stop ()) |> Promise.all |> Promise.map ignore
