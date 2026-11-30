namespace Rfs.Agent

open System
open System.Diagnostics
open System.IO
open System.IO.Pipes
open System.Runtime.InteropServices
open System.Text
open System.Text.Json.Nodes
open System.Threading
open System.Threading.Tasks

module internal DaemonDispatch =

    let executeAsync (engine: SemanticEngine) (daemonPid: int) (req: JsonObject) (ct: CancellationToken) : Task<JsonObject> =
        task {
            let resp = JsonObject()
            let op = JsonUtil.str req "op" |> Option.defaultValue ""

            try
                match op with
                | "ping" ->
                    resp["ok"] <- JsonValue.Create true
                    resp["pid"] <- JsonValue.Create daemonPid
                    resp["text"] <- JsonValue.Create "pong"
                    return resp

                | "monitor" ->
                    resp["ok"] <- JsonValue.Create true
                    resp["data"] <- engine.MonitorJson daemonPid
                    return resp

                | "status" ->
                    let reload = JsonUtil.boolOpt req "reload" |> Option.defaultValue false
                    let asJson = JsonUtil.boolOpt req "json" |> Option.defaultValue false

                    if asJson then
                        let! statusObj = engine.StatusJson(reload, daemonPid)
                        resp["ok"] <- JsonValue.Create true
                        resp["text"] <- JsonValue.Create(statusObj.ToJsonString())
                        resp["data"] <- statusObj
                    else
                        let! txt = engine.StatusText(reload, daemonPid)
                        resp["ok"] <- JsonValue.Create true
                        resp["text"] <- JsonValue.Create txt

                    return resp

                | "check" ->
                    let fileOpt = JsonUtil.str req "file"
                    let projOpt = JsonUtil.str req "project"
                    let sev = JsonUtil.str req "severity" |> Option.defaultValue "warning"
                    let downstream = JsonUtil.boolOpt req "downstream" |> Option.defaultValue true
                    let ranvier = JsonUtil.boolOpt req "ranvier" |> Option.defaultValue true
                    let! res = engine.CheckDetailedAsync(fileOpt, projOpt, sev, downstream, ct, ranvier)

                    match res with
                    | Ok outcome ->
                        resp["ok"] <- JsonValue.Create true
                        resp["text"] <- JsonValue.Create outcome.Text
                        resp["errors"] <- JsonValue.Create outcome.Errors
                        resp["failedProjects"] <- JsonValue.Create outcome.FailedProjects
                    | Error msg ->
                        resp["ok"] <- JsonValue.Create false
                        resp["error"] <- JsonValue.Create msg

                    return resp

                | "ranvier" ->
                    let action = JsonUtil.str req "action"
                    let fileOpt = JsonUtil.str req "file"
                    let projOpt = JsonUtil.str req "project"
                    let nameOpt = JsonUtil.str req "name"
                    let maxN = JsonUtil.intOpt req "max" |> Option.defaultValue 200

                    let scope =
                        match fileOpt, projOpt with
                        | Some f, _ -> RanvierScope.File f
                        | None, Some p -> RanvierScope.Project p
                        | None, None -> RanvierScope.Workspace

                    let query: Result<RanvierQuery, string> =
                        match action with
                        | None -> Error "ranvier requires 'action': status, graph, at, find or hazards."
                        | Some "status" -> Ok RanvierQuery.Status
                        | Some "graph" -> Ok(RanvierQuery.Graph(scope, maxN))
                        | Some "at" ->
                            match fileOpt, JsonUtil.intOpt req "line" with
                            | Some f, Some line -> Ok(RanvierQuery.At(f, line, JsonUtil.intOpt req "column"))
                            | _ -> Error "ranvier at requires 'file' (string) and 'line' (1-based integer)."
                        | Some "find" ->
                            match nameOpt with
                            | Some n -> Ok(RanvierQuery.Find(n, scope))
                            | None -> Error "ranvier find requires 'name' (string)."
                        | Some "hazards" ->
                            let all = JsonUtil.boolOpt req "all" |> Option.defaultValue false
                            Ok(RanvierQuery.Hazards(scope, JsonUtil.str req "code", all))
                        | Some other -> Error $"Unknown ranvier action '%s{other}': use status, graph, at, find or hazards."

                    let! res =
                        match query with
                        | Ok q -> engine.RanvierAsync(q, ct)
                        | Error e -> Task.FromResult(Error e)

                    match res with
                    | Ok txt ->
                        resp["ok"] <- JsonValue.Create true
                        resp["text"] <- JsonValue.Create txt
                    | Error msg ->
                        resp["ok"] <- JsonValue.Create false
                        resp["error"] <- JsonValue.Create msg

                    return resp

                | "symbol" ->
                    match JsonUtil.str req "file", JsonUtil.intOpt req "line" with
                    | Some file, Some line ->
                        let colOpt = JsonUtil.intOpt req "column"
                        let symOpt = JsonUtil.str req "symbol"
                        let! res = engine.SymbolAsync(file, line, colOpt, symOpt, ct)

                        match res with
                        | Ok txt ->
                            resp["ok"] <- JsonValue.Create true
                            resp["text"] <- JsonValue.Create txt
                        | Error msg ->
                            resp["ok"] <- JsonValue.Create false
                            resp["error"] <- JsonValue.Create msg

                        return resp
                    | _ ->
                        resp["ok"] <- JsonValue.Create false
                        resp["error"] <- JsonValue.Create "symbol requires 'file' (string) and 'line' (1-based integer)."
                        return resp

                | "references" ->
                    match JsonUtil.str req "file", JsonUtil.intOpt req "line" with
                    | Some file, Some line ->
                        let colOpt = JsonUtil.intOpt req "column"
                        let symOpt = JsonUtil.str req "symbol"
                        let mode = JsonUtil.str req "mode" |> Option.defaultValue "all"
                        let maxRes = JsonUtil.intOpt req "maxResults" |> Option.defaultValue 100
                        let! res = engine.ReferencesAsync(file, line, colOpt, symOpt, mode, maxRes, ct)

                        match res with
                        | Ok txt ->
                            resp["ok"] <- JsonValue.Create true
                            resp["text"] <- JsonValue.Create txt
                        | Error msg ->
                            resp["ok"] <- JsonValue.Create false
                            resp["error"] <- JsonValue.Create msg

                        return resp
                    | _ ->
                        resp["ok"] <- JsonValue.Create false
                        resp["error"] <- JsonValue.Create "references requires 'file' (string) and 'line' (1-based integer)."
                        return resp

                | "search" ->
                    let queryOpt = JsonUtil.strRaw req "query"
                    let fileOpt = JsonUtil.str req "file"
                    let maxRes = JsonUtil.intOpt req "maxResults" |> Option.defaultValue 50
                    let! res = engine.SearchAsync(queryOpt, fileOpt, maxRes, ct)

                    match res with
                    | Ok txt ->
                        resp["ok"] <- JsonValue.Create true
                        resp["text"] <- JsonValue.Create txt
                    | Error msg ->
                        resp["ok"] <- JsonValue.Create false
                        resp["error"] <- JsonValue.Create msg

                    return resp

                | "rename" ->
                    match JsonUtil.str req "file", JsonUtil.intOpt req "line", JsonUtil.str req "newName" with
                    | Some file, Some line, Some newName ->
                        let colOpt = JsonUtil.intOpt req "column"
                        let symOpt = JsonUtil.str req "symbol"
                        let applyEdits = JsonUtil.boolOpt req "apply" |> Option.defaultValue true
                        let! res = engine.RenameAsync(file, line, newName, colOpt, symOpt, applyEdits, ct)

                        match res with
                        | Ok txt ->
                            resp["ok"] <- JsonValue.Create true
                            resp["text"] <- JsonValue.Create txt
                        | Error msg ->
                            resp["ok"] <- JsonValue.Create false
                            resp["error"] <- JsonValue.Create msg

                        return resp
                    | _ ->
                        resp["ok"] <- JsonValue.Create false
                        resp["error"] <- JsonValue.Create "rename requires 'file', 'line' (1-based integer), and 'newName'."
                        return resp

                | "fix" ->
                    match JsonUtil.str req "file", JsonUtil.intOpt req "line" with
                    | Some file, Some line ->
                        let colOpt = JsonUtil.intOpt req "column"
                        let symOpt = JsonUtil.str req "symbol"
                        let! res =
                            match JsonUtil.applySelector req with
                            | Ok applyOpt -> engine.FixAsync(file, line, colOpt, symOpt, applyOpt, ct)
                            | Error e -> Task.FromResult(Error e)

                        match res with
                        | Ok txt ->
                            resp["ok"] <- JsonValue.Create true
                            resp["text"] <- JsonValue.Create txt
                        | Error msg ->
                            resp["ok"] <- JsonValue.Create false
                            resp["error"] <- JsonValue.Create msg

                        return resp
                    | _ ->
                        resp["ok"] <- JsonValue.Create false
                        resp["error"] <- JsonValue.Create "fix requires 'file' and 'line' (1-based integer)."
                        return resp

                | "types" ->
                    match JsonUtil.str req "file", JsonUtil.lineRange req with
                    | _, Error msg ->
                        resp["ok"] <- JsonValue.Create false
                        resp["error"] <- JsonValue.Create msg
                        return resp
                    | Some file, Ok lines ->
                        let! res = engine.TypesAsync(file, lines, ct)

                        match res with
                        | Ok txt ->
                            resp["ok"] <- JsonValue.Create true
                            resp["text"] <- JsonValue.Create txt
                        | Error msg ->
                            resp["ok"] <- JsonValue.Create false
                            resp["error"] <- JsonValue.Create msg

                        return resp
                    | None, _ ->
                        resp["ok"] <- JsonValue.Create false
                        resp["error"] <- JsonValue.Create "types requires 'file' (string)."
                        return resp

                | "format" ->
                    match JsonUtil.str req "file", JsonUtil.lineRange req with
                    | _, Error msg ->
                        resp["ok"] <- JsonValue.Create false
                        resp["error"] <- JsonValue.Create msg
                        return resp
                    | Some file, Ok lines ->
                        let check = JsonUtil.boolOpt req "check" |> Option.defaultValue false
                        let! res = engine.FormatCoreAsync(file, lines, check, ct)

                        match res with
                        | Ok(txt, differs) ->
                            resp["ok"] <- JsonValue.Create true
                            resp["text"] <- JsonValue.Create txt
                            // The CLI's exit code reads the error count: a file that would change counts as one, so --check fails a script
                            if check && differs then
                                resp["errors"] <- JsonValue.Create 1
                        | Error msg ->
                            resp["ok"] <- JsonValue.Create false
                            resp["error"] <- JsonValue.Create msg

                        return resp
                    | None, _ ->
                        resp["ok"] <- JsonValue.Create false
                        resp["error"] <- JsonValue.Create "format requires 'file' (string)."
                        return resp

                | other ->
                    resp["ok"] <- JsonValue.Create false
                    resp["error"] <- JsonValue.Create $"Unknown daemon operation: '%s{other}'."
                    return resp
            with
            | :? OperationCanceledException ->
                resp["ok"] <- JsonValue.Create false
                resp["error"] <- JsonValue.Create "Operation canceled."
                return resp
            | ex ->
                resp["ok"] <- JsonValue.Create false
                resp["error"] <- JsonValue.Create $"Internal daemon error: %s{ex.Message}"
                return resp
        }

module internal DaemonServer =

    let private acquireStartupMutex (workspaceId: string) : Mutex option =
        let name = $"Local\\rfs-daemon-start-%s{WorkspaceRoot.shortHash (ProcessRegistry.stateDir () + workspaceId) 16}"

        try
            let m = new Mutex(false, name)

            let acquired =
                try
                    m.WaitOne(TimeSpan.FromSeconds 15.)
                with
                | :? AbandonedMutexException -> true
                | _ -> false

            if acquired then
                Some m
            else
                m.Dispose()
                None
        with _ ->
            None

    let runAsync (workspaceRoot: string) (idleTimeoutSec: int) (detachStdio: bool) (externalCt: CancellationToken) : Task<int> =
        task {
            try
                let wsRoot = WorkspaceRoot.canonical workspaceRoot
                let wsId = WorkspaceRoot.workspaceId wsRoot
                let stateDir = ProcessRegistry.stateDir ()
                let pipeName = WorkspaceRoot.pipeName stateDir wsRoot

                ProcessRegistry.ensureDirs ()

                let logWriter =
                    if detachStdio then
                        try
                            Console.SetIn TextReader.Null
                            Console.SetOut TextWriter.Null
                            try Console.OpenStandardInput().Close() with _ -> ()
                            try Console.OpenStandardOutput().Close() with _ -> ()
                            try Console.OpenStandardError().Close() with _ -> ()
                        with _ ->
                            ()

                        try
                            let fs = new FileStream(ProcessRegistry.daemonLogPath wsId, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)
                            let sw = new StreamWriter(fs, AutoFlush = true)
                            Console.SetError(TextWriter.Synchronized sw)
                            Some(sw :> IDisposable)
                        with _ ->
                            Console.SetError TextWriter.Null
                            None
                    else
                        None

                use _logDispose =
                    { new IDisposable with
                        member _.Dispose() =
                            match logWriter with
                            | Some d -> d.Dispose()
                            | None -> () }

                // Ensure only one live daemon binds this (stateDir, workspaceRoot) pipe.
                let startupMutex = acquireStartupMutex wsId
                let mutable alreadyServing = false

                try
                    match ProcessRegistry.tryReadDaemonLease (ProcessRegistry.daemonLeasePath wsId) with
                    | Some existing when existing.Pid <> Environment.ProcessId && existing.BinaryStamp = ProcessRegistry.currentBinaryStamp () ->
                        let! alive = ProcessRegistry.pingPipeAsync existing.PipeName 1000
                        alreadyServing <- alive
                    | _ -> ()

                    if alreadyServing then
                        return 0
                    else
                        let mutable procRec = ProcessRegistry.registerSelf "daemon" wsRoot pipeName idleTimeoutSec
                        let lease = ProcessRegistry.writeDaemonLease procRec
                        let mutable lastActiveTicks = DateTime.UtcNow.Ticks
                        let mutable inFlightRequests = 0
                        let daemonPid = Environment.ProcessId

                        use cts = CancellationTokenSource.CreateLinkedTokenSource externalCt
                        use engine = new SemanticEngine(wsRoot)

                        // Warm load asynchronously so "ping" replies immediately while MSBuild/FCS loads.
                        let warmTask: Task = Task.Run(Func<Task>(fun () -> engine.EnsureLoadedAsync()))

                        let recHeartbeat (activeTicks: int64) =
                            procRec <- ProcessRegistry.touchProcessRecord procRec activeTicks

                        let handleClientAsync (pipe: NamedPipeServerStream) =
                            task {
                                use pipe = pipe

                                try
                                    let mutable openConn = true

                                    while openConn && not cts.IsCancellationRequested do
                                        let! msgOpt = PipeFraming.readAsync pipe cts.Token

                                        match msgOpt with
                                        | None -> openConn <- false
                                        | Some req ->
                                            // A monitor's probe is not use: counting it would keep a stale daemon alive.
                                            let passive =
                                                match JsonUtil.str req "op" with
                                                | Some "monitor" -> true
                                                | Some "ping" -> JsonUtil.boolOpt req "passive" = Some true
                                                | _ -> false

                                            if not passive then
                                                Volatile.Write(&lastActiveTicks, DateTime.UtcNow.Ticks)

                                            if JsonUtil.str req "op" = Some "shutdown" then
                                                let ack = JsonObject()
                                                ack["ok"] <- JsonValue.Create true
                                                ack["text"] <- JsonValue.Create $"Daemon %d{daemonPid} shutting down."
                                                do! PipeFraming.writeAsync pipe ack cts.Token
                                                cts.Cancel()
                                                openConn <- false
                                            elif passive then
                                                let! resp = DaemonDispatch.executeAsync engine daemonPid req cts.Token
                                                do! PipeFraming.writeAsync pipe resp cts.Token
                                            else
                                                Interlocked.Increment(&inFlightRequests) |> ignore

                                                try
                                                    let! resp = DaemonDispatch.executeAsync engine daemonPid req cts.Token
                                                    do! PipeFraming.writeAsync pipe resp cts.Token
                                                finally
                                                    Volatile.Write(&lastActiveTicks, DateTime.UtcNow.Ticks)
                                                    Interlocked.Decrement(&inFlightRequests) |> ignore
                                with _ ->
                                    ()
                            }

                        let watchdog =
                            Task.Run<unit>(fun () ->
                                task {
                                    let intervalMs = if idleTimeoutSec <= 5 then 500 else 15000
                                    use timer = new PeriodicTimer(TimeSpan.FromMilliseconds(float intervalMs))

                                    try
                                        while! timer.WaitForNextTickAsync cts.Token do
                                            if Volatile.Read &inFlightRequests > 0 then
                                                let nowTicks = DateTime.UtcNow.Ticks
                                                Volatile.Write(&lastActiveTicks, nowTicks)
                                                recHeartbeat nowTicks
                                            else
                                                let last = Volatile.Read &lastActiveTicks
                                                recHeartbeat last
                                                let idleSpan = TimeSpan.FromTicks(max 0L (DateTime.UtcNow.Ticks - last))

                                                if idleSpan > TimeSpan.FromSeconds(float idleTimeoutSec) then
                                                    cts.Cancel()
                                    with
                                    | :? OperationCanceledException -> ()
                                    | _ -> ()
                                })

                        // Release startup mutex after lease/record written? Actually keep accept ready FIRST!
                        let mutable releasedMutex = false

                        let releaseStartup () =
                            if not releasedMutex then
                                releasedMutex <- true

                                match startupMutex with
                                | Some m ->
                                    try m.ReleaseMutex() with _ -> ()
                                    m.Dispose()
                                | None -> ()

                        try
                            while not cts.IsCancellationRequested do
                                let server =
                                    new NamedPipeServerStream(
                                        pipeName,
                                        PipeDirection.InOut,
                                        NamedPipeServerStream.MaxAllowedServerInstances,
                                        PipeTransmissionMode.Byte,
                                        PipeOptions.Asynchronous
                                    )

                                // First listener created; waiting clients can now connect safely
                                releaseStartup ()

                                try
                                    do! server.WaitForConnectionAsync cts.Token
                                    // A connection alone is not use: requests count themselves, except passive ones.
                                    Task.Run<unit>(fun () -> handleClientAsync server) |> ignore
                                with
                                | :? OperationCanceledException ->
                                    server.Dispose()
                                | _ ->
                                    server.Dispose()
                                    if not cts.IsCancellationRequested then
                                        do! Task.Delay(50, cts.Token)
                        with :? OperationCanceledException ->
                            ()

                        releaseStartup ()

                        try
                            do! watchdog
                        with _ ->
                            ()

                        try
                            if not warmTask.IsCompleted then
                                warmTask.Wait(1000) |> ignore
                        with _ ->
                            ()

                        ProcessRegistry.tryDeleteIfOwned procRec (Some lease)
                        return 0
                finally
                    match startupMutex with
                    | Some m ->
                        try m.Dispose() with _ -> ()
                    | None -> ()
            with
            | :? OperationCanceledException ->
                return 0
            | ex ->
                try
                    Console.Error.WriteLine $"rfs error: %s{ex.Message}"
                with _ ->
                    ()

                return 1
        }

module internal Win32Spawn =

    [<Struct; StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)>]
    type STARTUPINFOW =
        val mutable cb: uint32
        val mutable lpReserved: IntPtr
        val mutable lpDesktop: IntPtr
        val mutable lpTitle: IntPtr
        val mutable dwX: uint32
        val mutable dwY: uint32
        val mutable dwXSize: uint32
        val mutable dwYSize: uint32
        val mutable dwXCountChars: uint32
        val mutable dwYCountChars: uint32
        val mutable dwFillAttribute: uint32
        val mutable dwFlags: uint32
        val mutable wShowWindow: uint16
        val mutable cbReserved2: uint16
        val mutable lpReserved2: IntPtr
        val mutable hStdInput: IntPtr
        val mutable hStdOutput: IntPtr
        val mutable hStdError: IntPtr

    [<Struct; StructLayout(LayoutKind.Sequential)>]
    type PROCESS_INFORMATION =
        val mutable hProcess: IntPtr
        val mutable hThread: IntPtr
        val mutable dwProcessId: uint32
        val mutable dwThreadId: uint32

    [<DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)>]
    extern bool private CreateProcessW(
        string lpApplicationName,
        IntPtr lpCommandLine,
        IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes,
        [<MarshalAs(UnmanagedType.Bool)>] bool bInheritHandles,
        uint32 dwCreationFlags,
        IntPtr lpEnvironment,
        string lpCurrentDirectory,
        STARTUPINFOW& lpStartupInfo,
        PROCESS_INFORMATION& lpProcessInformation
    )

    [<DllImport("kernel32.dll", SetLastError = true)>]
    extern bool private CloseHandle(IntPtr hObject)

    let private quoteWinArg (arg: string) =
        if String.IsNullOrEmpty arg then
            "\"\""
        else
            let sb = StringBuilder(arg.Length + 4)
            sb.Append '"' |> ignore
            let mutable bs = 0

            for ch in arg do
                if ch = '\\' then
                    bs <- bs + 1
                elif ch = '"' then
                    sb.Append('\\', bs * 2 + 1).Append '"' |> ignore
                    bs <- 0
                else
                    if bs > 0 then
                        sb.Append('\\', bs) |> ignore
                        bs <- 0

                    sb.Append ch |> ignore

            if bs > 0 then
                sb.Append('\\', bs * 2) |> ignore

            sb.Append '"' |> ignore
            sb.ToString()

    let startDetachedWithPid (fileName: string) (args: string list) (workingDirectory: string) : int =
        let cmdLine =
            fileName :: args
            |> List.map quoteWinArg
            |> String.concat " "

        let cmdPtr = Marshal.StringToHGlobalUni cmdLine

        try
            let mutable si = Unchecked.defaultof<STARTUPINFOW>
            si.cb <- uint32 (Marshal.SizeOf<STARTUPINFOW>())
            let mutable pi = Unchecked.defaultof<PROCESS_INFORMATION>
            // CREATE_NO_WINDOW (0x08000000) | CREATE_NEW_PROCESS_GROUP (0x00000200), bInheritHandles = false.
            // DETACHED_PROCESS (0x00000008) must NOT be set: it strips the console (causing CREATE_NO_WINDOW to be ignored)
            // so any child console process started without CreateNoWindow triggers Windows Terminal DelegationConsole popups.
            let flags = 0x08000200u

            let ok =
                CreateProcessW(
                    null,
                    cmdPtr,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    false,
                    flags,
                    IntPtr.Zero,
                    workingDirectory,
                    &si,
                    &pi
                )

            if not ok then
                let err = Marshal.GetLastWin32Error()
                invalidOp $"CreateProcessW failed starting detached daemon '%s{fileName}' (Win32 error %d{err})."

            if pi.hThread <> IntPtr.Zero then
                CloseHandle pi.hThread |> ignore

            if pi.hProcess <> IntPtr.Zero then
                CloseHandle pi.hProcess |> ignore

            int pi.dwProcessId
        finally
            Marshal.FreeHGlobal cmdPtr

    let startDetached (fileName: string) (args: string list) (workingDirectory: string) =
        startDetachedWithPid fileName args workingDirectory |> ignore

/// The .NET runtime a new daemon starts on. The daemon reads projects in process with the MSBuild of an SDK of its own
/// runtime's major version, so a workspace that builds with a newer SDK is readable only from a newer runtime.
module internal DaemonRuntime =

    let private majorOf (version: string) : int option =
        match Int32.TryParse(version.Trim().Split([| '.'; '-' |]).[0]) with
        | true, major -> Some major
        | _ -> None

    /// Environment variables to start the daemon with. Empty keeps the daemon on the runtime of this process. When the
    /// SDK of the workspace is of a newer major version and a runtime of that version or later is installed, the daemon
    /// is rolled forward to the newest installed runtime. A `DOTNET_ROLL_FORWARD` the user set is left to decide.
    let rollForward
        (currentMajor: int)
        (workspaceSdk: string option)
        (installedRuntimes: unit -> string list)
        (userSetting: string option)
        : (string * string) list =
        match userSetting, workspaceSdk |> Option.bind majorOf with
        | None, Some sdkMajor when sdkMajor > currentMajor ->
            match installedRuntimes () |> List.filter (fun v -> majorOf v |> Option.exists (fun m -> m >= sdkMajor)) with
            | [] -> []
            | usable ->
                [ "DOTNET_ROLL_FORWARD", "LatestMajor"
                  if usable |> List.forall (fun v -> v.Contains '-') then
                      "DOTNET_ROLL_FORWARD_TO_PRERELEASE", "1" ]
        | _ -> []

    let private dotnetOutput (arguments: string) (workingDirectory: string) : string option =
        try
            let psi = ProcessStartInfo("dotnet", arguments)
            psi.WorkingDirectory <- workingDirectory
            psi.UseShellExecute <- false
            psi.CreateNoWindow <- true
            psi.RedirectStandardOutput <- true
            psi.RedirectStandardError <- true
            use p = Process.Start psi
            let stdout = p.StandardOutput.ReadToEndAsync()
            let stderr = p.StandardError.ReadToEndAsync()

            if p.WaitForExit 15000 && p.ExitCode = 0 then
                stderr.Wait 2000 |> ignore
                Some stdout.Result
            else
                (try p.Kill true with _ -> ())
                None
        with _ ->
            None

    /// The SDK version `dotnet` selects in `workspaceRoot`, which honours a global.json there. None when it selects none.
    let workspaceSdk (workspaceRoot: string) : string option =
        dotnetOutput "--version" workspaceRoot
        |> Option.map (fun s -> s.Trim())
        |> Option.filter (fun s -> s <> "")

    /// The versions of the installed Microsoft.NETCore.App runtimes.
    let installedRuntimes () : string list =
        match dotnetOutput "--list-runtimes" (Path.GetTempPath()) with
        | None -> []
        | Some listing ->
            [ for line in listing.Split('\n', StringSplitOptions.RemoveEmptyEntries) do
                  match line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries) with
                  | parts when parts.Length >= 2 && parts[0] = "Microsoft.NETCore.App" -> parts[1]
                  | _ -> () ]

    /// The variables for a daemon of `workspaceRoot`, from this machine.
    let environmentFor (workspaceRoot: string) : (string * string) list =
        let userSetting =
            match Environment.GetEnvironmentVariable "DOTNET_ROLL_FORWARD" with
            | null -> None
            | value when String.IsNullOrWhiteSpace value -> None
            | value -> Some value

        rollForward Environment.Version.Major (workspaceSdk workspaceRoot) installedRuntimes userSetting

module internal DaemonClient =

    let private throttledAutoReapAsync (forceCheck: bool) =
        task {
            try
                let dir = ProcessRegistry.stateDir ()
                let stampPath = Path.Combine(dir, "last_reap.stamp")
                let now = DateTime.UtcNow

                let shouldRun =
                    if forceCheck then
                        true
                    else
                        try
                            if not (File.Exists stampPath) then
                                true
                            else
                                (now - File.GetLastWriteTimeUtc stampPath) > TimeSpan.FromSeconds 10.
                        with _ ->
                            true

                if shouldRun then
                    try
                        Directory.CreateDirectory dir |> ignore
                        File.WriteAllText(stampPath, now.Ticks.ToString())
                    with _ ->
                        ()

                    let! _ = ProcessRegistry.reapStaleProcessesAsync false false (ProcessRegistry.currentBinaryStamp ()) true
                    ()
            with _ ->
                ()
        }

    let private resolveDaemonCommand () : string * string list =
        let dllPath = typeof<SemanticEngine>.Assembly.Location
        let dllDir = Path.GetDirectoryName dllPath
        let exeName = if OperatingSystem.IsWindows() then "rfs.exe" else "rfs"
        let exePath = if String.IsNullOrEmpty dllDir then "" else Path.Combine(dllDir, exeName)
        let procPath = Environment.ProcessPath

        if not (String.IsNullOrEmpty procPath) && FileInfo(procPath).Name.StartsWith("rfs", StringComparison.OrdinalIgnoreCase) then
            procPath, [ "daemon"; "run" ]
        elif not (String.IsNullOrEmpty exePath) && File.Exists exePath then
            exePath, [ "daemon"; "run" ]
        elif not (String.IsNullOrEmpty procPath) && FileInfo(procPath).Name.StartsWith("dotnet", StringComparison.OrdinalIgnoreCase) then
            procPath, [ dllPath; "daemon"; "run" ]
        else
            "dotnet", [ dllPath; "daemon"; "run" ]

    let private startDetachedDaemon (workspaceRoot: string) (idleTimeoutSec: int) : int =
        let fileName, baseArgs = resolveDaemonCommand ()

        let allArgs =
            baseArgs
            @ [ "--workspace"; workspaceRoot; "--idle-timeout"; string idleTimeoutSec ]

        let runtimeEnvironment = DaemonRuntime.environmentFor workspaceRoot

        if OperatingSystem.IsWindows() then
            // CreateProcessW passes this process's environment on, so the variables are set here for the call only.
            let saved = runtimeEnvironment |> List.map (fun (name, _) -> name, Environment.GetEnvironmentVariable name)

            try
                for name, value in runtimeEnvironment do
                    Environment.SetEnvironmentVariable(name, value)

                Win32Spawn.startDetachedWithPid fileName allArgs workspaceRoot
            finally
                for name, value in saved do
                    Environment.SetEnvironmentVariable(name, value)
        else
            let psi = ProcessStartInfo(fileName)

            for a in allArgs do
                psi.ArgumentList.Add a

            for name, value in runtimeEnvironment do
                psi.Environment[name] <- value

            psi.WorkingDirectory <- workspaceRoot
            psi.UseShellExecute <- false
            psi.CreateNoWindow <- true
            psi.RedirectStandardInput <- true
            psi.RedirectStandardOutput <- true
            psi.RedirectStandardError <- true

            match Process.Start psi with
            | null -> invalidOp $"Failed to spawn daemon process '%s{fileName}'."
            | proc ->
                let pid = proc.Id
                try proc.StandardInput.Close() with _ -> ()
                try proc.StandardOutput.Close() with _ -> ()
                try proc.StandardError.Close() with _ -> ()
                proc.Dispose()
                pid

    let private hasProcessExited (pid: int) : bool =
        try
            use p = Process.GetProcessById pid
            p.HasExited
        with _ ->
            true

    let ensureDaemonPipeAsync (workspaceRoot: string) (ct: CancellationToken) : Task<string> =
        task {
            let wsRoot = WorkspaceRoot.canonical workspaceRoot
            let wsId = WorkspaceRoot.workspaceId wsRoot
            let stateDir = ProcessRegistry.stateDir ()
            let expectedPipe = WorkspaceRoot.pipeName stateDir wsRoot
            let currentStamp = ProcessRegistry.currentBinaryStamp ()

            let leaseOpt = ProcessRegistry.tryReadDaemonLease (ProcessRegistry.daemonLeasePath wsId)

            let binaryMismatched =
                match leaseOpt with
                | Some l -> l.BinaryStamp <> currentStamp
                | None -> false

            // Reap immediately on binary mismatch; otherwise throttle stale scan to once per 10s
            do! throttledAutoReapAsync binaryMismatched

            let activeLease =
                match ProcessRegistry.tryReadDaemonLease (ProcessRegistry.daemonLeasePath wsId) with
                | Some l when l.BinaryStamp = currentStamp -> Some l
                | _ -> None

            let! needSpawn =
                task {
                    match activeLease with
                    | None -> return true
                    | Some l ->
                        let! ok = ProcessRegistry.pingPipeAsync l.PipeName 1500

                        if ok then
                            return false
                        else
                            let! _ = ProcessRegistry.reapStaleProcessesAsync false false currentStamp true
                            return true
                }

            if not needSpawn then
                return activeLease.Value.PipeName
            else
                match ProcessRegistry.tryCheckStateDirWritable () with
                | Error reason ->
                    return
                        invalidOp
                            $"Cannot start rfs daemon because state directory '%s{stateDir}' is not writable (%s{reason}). Run outside a read-only sandbox, pre-start the daemon for '%s{wsRoot}', or set RFS_STATE_DIR to a writable directory."
                | Ok() ->
                    let spawnedPid = startDetachedDaemon wsRoot (ProcessRegistry.defaultIdleTimeoutSeconds ())

                    let resolveTargetPipe () =
                        match ProcessRegistry.tryReadDaemonLease (ProcessRegistry.daemonLeasePath wsId) with
                        | Some l when l.BinaryStamp = currentStamp -> l.PipeName
                        | _ -> expectedPipe

                    // Wait for daemon pipe listener to start accepting connections
                    let sw = Stopwatch.StartNew()
                    let mutable connected = false
                    let mutable targetPipe = resolveTargetPipe ()

                    while not connected && sw.Elapsed < TimeSpan.FromSeconds 15. do
                        ct.ThrowIfCancellationRequested()
                        targetPipe <- resolveTargetPipe ()

                        try
                            use probeCts = CancellationTokenSource.CreateLinkedTokenSource ct
                            probeCts.CancelAfter 800
                            use pipe = new NamedPipeClientStream(".", targetPipe, PipeDirection.InOut, PipeOptions.Asynchronous)
                            do! pipe.ConnectAsync probeCts.Token
                            connected <- true
                        with
                        | :? OperationCanceledException when not ct.IsCancellationRequested ->
                            if hasProcessExited spawnedPid then
                                match ProcessRegistry.tryReadDaemonLease (ProcessRegistry.daemonLeasePath wsId) with
                                | Some other when other.Pid <> spawnedPid && other.BinaryStamp = currentStamp ->
                                    do! Task.Delay(50, ct)
                                | _ ->
                                    invalidOp $"rfs daemon (pid %d{spawnedPid}) exited before opening pipe '%s{targetPipe}'."
                            else
                                do! Task.Delay(50, ct)
                        | _ when not ct.IsCancellationRequested ->
                            if hasProcessExited spawnedPid then
                                match ProcessRegistry.tryReadDaemonLease (ProcessRegistry.daemonLeasePath wsId) with
                                | Some other when other.Pid <> spawnedPid && other.BinaryStamp = currentStamp ->
                                    do! Task.Delay(50, ct)
                                | _ ->
                                    invalidOp $"rfs daemon (pid %d{spawnedPid}) exited before opening pipe '%s{targetPipe}'."
                            else
                                do! Task.Delay(50, ct)

                    if not connected then
                        invalidOp $"Timed out waiting for rfs daemon pipe '%s{targetPipe}'."

                    return targetPipe
        }

    let requestAsync (workspaceRoot: string) (req: JsonObject) (ct: CancellationToken) : Task<JsonObject> =
        task {
            let! pipeName = ensureDaemonPipeAsync workspaceRoot ct
            use client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous)
            use connectCts = CancellationTokenSource.CreateLinkedTokenSource ct
            connectCts.CancelAfter(TimeSpan.FromSeconds 15.)
            do! client.ConnectAsync connectCts.Token

            do! PipeFraming.writeAsync client req ct

            match! PipeFraming.readAsync client ct with
            | Some resp -> return resp
            | None -> return invalidOp "Daemon closed connection before sending response."
        }

    let shutdownWorkspaceAsync (workspaceRoot: string) : Task<bool> =
        task {
            let wsRoot = WorkspaceRoot.canonical workspaceRoot
            let wsId = WorkspaceRoot.workspaceId wsRoot

            match ProcessRegistry.tryReadDaemonLease (ProcessRegistry.daemonLeasePath wsId) with
            | None -> return false
            | Some lease ->
                try
                    use cts = new CancellationTokenSource 3000
                    use client = new NamedPipeClientStream(".", lease.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous)
                    do! client.ConnectAsync cts.Token
                    let req = JsonObject()
                    req["op"] <- JsonValue.Create "shutdown"
                    do! PipeFraming.writeAsync client req cts.Token
                    let! _ = PipeFraming.readAsync client cts.Token
                    return true
                with _ ->
                    return false
        }
