module Rfs.Agent.Tests.DaemonAndReaperTests

open System
open System.Diagnostics
open System.IO
open System.Runtime.InteropServices
open System.Text.Json.Nodes
open System.Threading.Tasks
open Expecto
open Rfs.Agent
open Rfs.Harness

module private TestWin32ErrorMode =
    [<DllImport("kernel32.dll")>]
    extern uint32 GetErrorMode()

    [<DllImport("kernel32.dll")>]
    extern uint32 SetErrorMode(uint32 uMode)

    let semFailCriticalErrors = 0x0001u
    let semNoGpFaultErrorBox = 0x0002u
    let requiredMask = semFailCriticalErrors ||| semNoGpFaultErrorBox

let private findRepoRoot () =
    let rec walk (dir: DirectoryInfo) =
        if isNull dir then
            failtest "Could not locate RanvierFSharp.slnx."
        elif File.Exists(Path.Combine(dir.FullName, "RanvierFSharp.slnx")) then
            dir.FullName
        else
            walk dir.Parent

    walk (DirectoryInfo AppContext.BaseDirectory)

let private copyMultiTemp () =
    let repoRoot = findRepoRoot ()
    let multiDir = Path.Combine(repoRoot, "tests", "fixtures", "Multi")
    let tempRoot = Path.Combine(Path.GetTempPath(), "rfs-agent-daemon-" + Guid.NewGuid().ToString("N").Substring(0, 8))
    Directory.CreateDirectory tempRoot |> ignore
    Directory.CreateDirectory(Path.Combine(tempRoot, ".git")) |> ignore

    File.Copy(Path.Combine(repoRoot, "global.json"), Path.Combine(tempRoot, "global.json"))

    for cfg in [ "Directory.Build.props"; "Directory.Packages.props" ] do
        File.Copy(Path.Combine(multiDir, cfg), Path.Combine(tempRoot, cfg))

    for sub in [ "Lib"; "App" ] do
        let srcDir = Path.Combine(multiDir, sub)
        let dstDir = Path.Combine(tempRoot, sub)
        Directory.CreateDirectory dstDir |> ignore

        for f in Directory.GetFiles srcDir do
            File.Copy(f, Path.Combine(dstDir, Path.GetFileName f))

    tempRoot

let private deleteDir (dir: string) =
    try
        if Directory.Exists dir then
            Directory.Delete(dir, true)
    with _ ->
        ()

let private runRfsCli (stateDir: string) (idleSecondsOpt: int option) (args: string list) : int * string * string * int64 =
    let rfsExe = Path.Combine(AppContext.BaseDirectory, if OperatingSystem.IsWindows() then "rfs.exe" else "rfs")

    let fileName, prefixArgs =
        if File.Exists rfsExe then
            rfsExe, []
        else
            "dotnet", [ typeof<DaemonLease>.Assembly.Location ]

    let psi = ProcessStartInfo fileName

    for a in prefixArgs @ args do
        psi.ArgumentList.Add a

    psi.UseShellExecute <- false
    psi.CreateNoWindow <- true
    psi.RedirectStandardInput <- true
    psi.RedirectStandardOutput <- true
    psi.RedirectStandardError <- true
    psi.Environment["RFS_STATE_DIR"] <- stateDir

    match idleSecondsOpt with
    | Some sec -> psi.Environment["RFS_IDLE_TIMEOUT_SECONDS"] <- string sec
    | None -> ()

    let sw = Stopwatch.StartNew()
    use proc = Process.Start psi
    Expect.isNotNull proc "started rfs process"
    proc.StandardInput.Close()
    let outTask = proc.StandardOutput.ReadToEndAsync()
    let errTask = proc.StandardError.ReadToEndAsync()
    let completed = Task.WhenAll(proc.WaitForExitAsync(), outTask, errTask).Wait(TimeSpan.FromSeconds 35.)
    sw.Stop()
    Expect.isTrue completed $"rfs command {String.Join(' ', args)} timed out holding stdout/stderr handles open"
    proc.ExitCode, outTask.Result.Trim(), errTask.Result.Trim(), sw.ElapsedMilliseconds

let private withIsolatedStateDir (body: string -> Task) =
    let stateDir = Path.Combine(Path.GetTempPath(), "rfs-state-test-" + Guid.NewGuid().ToString("N").Substring(0, 8))
    Directory.CreateDirectory stateDir |> ignore
    let prev = Environment.GetEnvironmentVariable "RFS_STATE_DIR"
    Environment.SetEnvironmentVariable("RFS_STATE_DIR", stateDir)

    task {
        try
            do! body stateDir
        finally
            try
                runRfsCli stateDir None [ "daemon"; "kill"; "--all" ] |> ignore
            with _ ->
                ()

            Environment.SetEnvironmentVariable("RFS_STATE_DIR", prev)
            deleteDir stateDir
    }

let private waitProcessExit (pid: int) (timeoutMs: int) =
    let sw = Stopwatch.StartNew()
    let mutable exited = false

    while not exited && sw.ElapsedMilliseconds < int64 timeoutMs do
        try
            use p = Process.GetProcessById pid
            exited <- p.HasExited
        with _ ->
            exited <- true

        if not exited then
            Threading.Thread.Sleep 100

    exited

[<Tests>]
let tests =
    // Shares a group with MonitorTests: both point RFS_STATE_DIR at a temp folder for the whole test process.
    testSequencedGroup "rfs-state-dir" (
        testList "DaemonAndReaper" [
            testTask "daemon spawns detached without blocking stdio handles and warms subsequent calls" {
                let wsRoot = copyMultiTemp ()

                try
                    Fixtures.build (Path.Combine(wsRoot, "App", "App.fsproj"))

                    do!
                        withIsolatedStateDir (fun stateDir ->
                            task {
                                // 1. Cold call spawns background daemon; CLI must exit cleanly without handle hang.
                                let code1, out1, err1, _ = runRfsCli stateDir None [ "status"; "--workspace"; wsRoot; "--json" ]
                                Expect.equal code1 0 $"cold status failed: {err1}"
                                let j1 = JsonNode.Parse(out1).AsObject()
                                let pid1 = j1["daemonPid"].GetValue<int>()
                                Expect.isGreaterThan pid1 0 "valid daemon PID"

                                // 2. Warm call reuses same daemon PID
                                let code2, out2, err2, ms2 = runRfsCli stateDir None [ "status"; "--workspace"; wsRoot; "--json" ]
                                Expect.equal code2 0 $"warm status failed: {err2}"
                                let j2 = JsonNode.Parse(out2).AsObject()
                                let pid2 = j2["daemonPid"].GetValue<int>()
                                Expect.equal pid2 pid1 "warm call reuses running daemon PID"
                                Expect.isLessThan ms2 2000L $"warm CLI roundtrip was unexpectedly slow ({ms2}ms)"
                            })
                finally
                    deleteDir wsRoot
            }

            testTask "reaper cleans dead PIDs, preserves recycled unrelated PIDs, and auto-reaps binary mismatch" {
                let wsRoot = copyMultiTemp ()

                try
                    Fixtures.build (Path.Combine(wsRoot, "App", "App.fsproj"))

                    do!
                        withIsolatedStateDir (fun stateDir ->
                            task {
                                // A. Dead PID record cleanup
                                ProcessRegistry.ensureDirs ()

                                let deadPid, deadStart =
                                    let deadProcPsi =
                                        if OperatingSystem.IsWindows() then
                                            ProcessStartInfo("pwsh", "-NoProfile -Command \"Start-Sleep 30\"")
                                        else
                                            let psi = ProcessStartInfo("sleep")
                                            psi.ArgumentList.Add "30"
                                            psi

                                    deadProcPsi.CreateNoWindow <- true
                                    deadProcPsi.UseShellExecute <- false
                                    use deadProc = Process.Start deadProcPsi
                                    let pid = deadProc.Id
                                    let startTicks = deadProc.StartTime.ToUniversalTime().Ticks
                                    deadProc.Kill(true)
                                    deadProc.WaitForExit()
                                    pid, startTicks

                                Expect.isTrue (waitProcessExit deadPid 3000) "dead test process exited"
                                let wsId = WorkspaceRoot.workspaceId wsRoot
                                let pipeName = WorkspaceRoot.pipeName stateDir wsRoot

                                let deadRec: ProcessRecord =
                                    { Pid = deadPid
                                      Kind = "daemon"
                                      WorkspaceRoot = wsRoot
                                      WorkspaceId = wsId
                                      PipeName = pipeName
                                      ProcessStartUtcTicks = deadStart
                                      ParentPid = None
                                      ParentStartUtcTicks = None
                                      BinaryStamp = ProcessRegistry.currentBinaryStamp ()
                                      StartedUtcTicks = DateTime.UtcNow.Ticks
                                      LastActiveUtcTicks = DateTime.UtcNow.Ticks
                                      IdleTimeoutSeconds = 1800
                                      RecordPath = ProcessRegistry.procRecordPath deadPid }

                                let oDead = JsonObject()
                                oDead["pid"] <- JsonValue.Create deadRec.Pid
                                oDead["kind"] <- JsonValue.Create deadRec.Kind
                                oDead["workspaceRoot"] <- JsonValue.Create deadRec.WorkspaceRoot
                                oDead["workspaceId"] <- JsonValue.Create deadRec.WorkspaceId
                                oDead["pipeName"] <- JsonValue.Create deadRec.PipeName
                                oDead["processStartUtcTicks"] <- JsonValue.Create deadRec.ProcessStartUtcTicks
                                oDead["binaryStamp"] <- JsonValue.Create deadRec.BinaryStamp
                                oDead["lastActiveUtcTicks"] <- JsonValue.Create deadRec.LastActiveUtcTicks
                                ProcessRegistry.atomicWriteText deadRec.RecordPath (oDead.ToJsonString())

                                // B. Recycled/unrelated live PID safety check
                                let sleepPsi =
                                    if OperatingSystem.IsWindows() then
                                        ProcessStartInfo("pwsh", "-NoProfile -Command \"Start-Sleep 30\"")
                                    else
                                        let psi = ProcessStartInfo("sleep")
                                        psi.ArgumentList.Add "30"
                                        psi
                                sleepPsi.CreateNoWindow <- true
                                sleepPsi.UseShellExecute <- false
                                use bystander = Process.Start sleepPsi

                                try
                                    let oBystander = JsonObject()
                                    oBystander["pid"] <- JsonValue.Create bystander.Id
                                    oBystander["kind"] <- JsonValue.Create "daemon"
                                    oBystander["workspaceRoot"] <- JsonValue.Create wsRoot
                                    oBystander["workspaceId"] <- JsonValue.Create wsId
                                    oBystander["pipeName"] <- JsonValue.Create pipeName
                                    oBystander["processStartUtcTicks"] <- JsonValue.Create 0L
                                    oBystander["binaryStamp"] <- JsonValue.Create(ProcessRegistry.currentBinaryStamp ())
                                    oBystander["lastActiveUtcTicks"] <- JsonValue.Create DateTime.UtcNow.Ticks
                                    let bystanderRecPath = ProcessRegistry.procRecordPath bystander.Id
                                    ProcessRegistry.atomicWriteText bystanderRecPath (oBystander.ToJsonString())

                                    let! report = ProcessRegistry.reapStaleProcessesAsync false false (ProcessRegistry.currentBinaryStamp ()) false
                                    Expect.isFalse (File.Exists deadRec.RecordPath) "dead PID record cleaned"
                                    Expect.isFalse (File.Exists bystanderRecPath) "recycled PID record cleaned"
                                    Expect.isFalse bystander.HasExited "recycled unrelated process was NOT killed"

                                    let reasons = report.Actions |> List.map _.Reason
                                    Expect.contains reasons DeadLeaseCleaned "reported DeadLeaseCleaned"
                                    Expect.contains reasons RecycledPidCleaned "reported RecycledPidCleaned"
                                finally
                                    try
                                        if not bystander.HasExited then
                                            bystander.Kill(true)
                                            bystander.WaitForExit 2000 |> ignore
                                    with _ ->
                                        ()

                                // C. Real daemon binary-stamp mismatch auto-reap
                                let code1, out1, err1, _ = runRfsCli stateDir None [ "status"; "--workspace"; wsRoot; "--json" ]
                                Expect.equal code1 0 $"initial daemon start failed: {err1}"
                                let obj1 = JsonNode.Parse(out1).AsObject()
                                let pid1 = obj1["daemonPid"].GetValue<int>()

                                for dir in [ ProcessRegistry.daemonsDir (); ProcessRegistry.procsDir () ] do
                                    for file in Directory.GetFiles(dir, "*.json") do
                                        let node = JsonNode.Parse(File.ReadAllText file).AsObject()
                                        node["binaryStamp"] <- JsonValue.Create "stale-binary-stamp-v0"
                                        ProcessRegistry.atomicWriteText file (node.ToJsonString())

                                let code2, out2, err2, _ = runRfsCli stateDir None [ "status"; "--workspace"; wsRoot; "--json" ]
                                Expect.equal code2 0 $"status after binary mismatch failed: {err2}"
                                let obj2 = JsonNode.Parse(out2).AsObject()
                                let pid2 = obj2["daemonPid"].GetValue<int>()
                                Expect.notEqual pid2 pid1 "auto-reaper replaced stale binary daemon with fresh PID"
                                Expect.isTrue (waitProcessExit pid1 3000) "old binary-mismatched daemon was terminated"
                            })
                finally
                    deleteDir wsRoot
            }

            testTask "daemon exits automatically after short idle TTL" {
                let wsRoot = copyMultiTemp ()

                try
                    Fixtures.build (Path.Combine(wsRoot, "App", "App.fsproj"))

                    do!
                        withIsolatedStateDir (fun stateDir ->
                            task {
                                let code, outTxt, errTxt, _ = runRfsCli stateDir (Some 2) [ "status"; "--workspace"; wsRoot; "--json" ]
                                Expect.equal code 0 $"status with idle=2 failed: {errTxt}"
                                let obj = JsonNode.Parse(outTxt).AsObject()
                                let daemonPid = obj["daemonPid"].GetValue<int>()
                                Expect.isTrue (waitProcessExit daemonPid 7000) "daemon exited cleanly after 2s idle timeout"
                            })
                finally
                    deleteDir wsRoot
            }

            testTask "Win32Spawn.startDetached gives daemon a headless console inherited by child processes" {
                if not (OperatingSystem.IsWindows()) then
                    skiptest "Win32Spawn.startDetached is Windows-specific"

                let probeDir = Path.Combine(Path.GetTempPath(), "rfs-win32spawn-" + Guid.NewGuid().ToString("N").Substring(0, 8))
                Directory.CreateDirectory probeDir |> ignore

                try
                    let parentScript = Path.Combine(probeDir, "parent.ps1")
                    let childScript = Path.Combine(probeDir, "child.ps1")
                    let reportPath = Path.Combine(probeDir, "report.json")

                    let helperType =
                        """
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class ConsoleProbe {
    [DllImport("kernel32.dll")] public static extern uint GetConsoleProcessList(uint[] list, uint count);
    [DllImport("kernel32.dll")] public static extern IntPtr GetConsoleWindow();
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
    public static uint[] Pids() {
        var buf = new uint[64];
        uint n = GetConsoleProcessList(buf, (uint)buf.Length);
        var res = new uint[Math.Min(n, (uint)buf.Length)];
        Array.Copy(buf, res, res.Length);
        return res;
    }
    public static bool Visible() {
        var h = GetConsoleWindow();
        return h != IntPtr.Zero && IsWindowVisible(h);
    }
}
'@
"""

                    File.WriteAllText(
                        childScript,
                        helperType
                        + """
$obj = @{
    childPid = $PID
    consolePids = @([ConsoleProbe]::Pids())
    visible = [ConsoleProbe]::Visible()
}
$obj | ConvertTo-Json -Compress
"""
                    )

                    File.WriteAllText(
                        parentScript,
                        helperType
                        + $"""
$parentPids = @([ConsoleProbe]::Pids())
$parentVis = [ConsoleProbe]::Visible()
$psi = [System.Diagnostics.ProcessStartInfo]::new('pwsh')
$psi.ArgumentList.Add('-NoProfile')
$psi.ArgumentList.Add('-File')
$psi.ArgumentList.Add('{childScript.Replace("'", "''")}')
$psi.UseShellExecute = $false
$psi.CreateNoWindow = $false
$psi.RedirectStandardOutput = $true
$psi.RedirectStandardError = $true
$child = [System.Diagnostics.Process]::Start($psi)
$childOut = $child.StandardOutput.ReadToEnd().Trim()
$child.WaitForExit()
$childObj = $childOut | ConvertFrom-Json
$report = @{{
    parentPid = $PID
    parentConsolePids = $parentPids
    parentVisible = $parentVis
    childPid = $childObj.childPid
    childConsolePids = @($childObj.consolePids)
    childVisible = [bool]$childObj.visible
}}
$tmp = '{reportPath.Replace("'", "''")}.tmp'
[System.IO.File]::WriteAllText($tmp, ($report | ConvertTo-Json -Compress))
[System.IO.File]::Move($tmp, '{reportPath.Replace("'", "''")}', $true)
"""
                    )

                    Win32Spawn.startDetached "pwsh" [ "-NoProfile"; "-File"; parentScript ] probeDir

                    let sw = Stopwatch.StartNew()

                    while not (File.Exists reportPath) && sw.ElapsedMilliseconds < 20000L do
                        do! Task.Delay 100

                    Expect.isTrue (File.Exists reportPath) "detached parent wrote console probe report"
                    let j = JsonNode.Parse(File.ReadAllText reportPath).AsObject()
                    let parentPid = j["parentPid"].GetValue<int>()
                    let parentVis = j["parentVisible"].GetValue<bool>()
                    let childPid = j["childPid"].GetValue<int>()
                    let childVis = j["childVisible"].GetValue<bool>()

                    let parentPids =
                        [ for item in j["parentConsolePids"].AsArray() -> item.GetValue<int>() ]

                    let childPids =
                        [ for item in j["childConsolePids"].AsArray() -> item.GetValue<int>() ]

                    Expect.contains parentPids parentPid "detached process owns an attached headless console (not DETACHED_PROCESS)"
                    Expect.isFalse parentVis "detached process console has no visible window"
                    Expect.contains childPids parentPid "child started with CreateNoWindow=false inherited parent's console instead of spawning a new console"
                    Expect.contains childPids childPid "child is attached to that inherited console"
                    Expect.isFalse childVis "inherited child console has no visible window"
                finally
                    deleteDir probeDir
            }

            testTask "Cli.runAsync enables Win32 SEM_NOGPFAULTERRORBOX and SEM_FAILCRITICALERRORS" {
                if not (OperatingSystem.IsWindows()) then
                    skiptest "Win32 SetErrorMode is Windows-specific"

                let saved = TestWin32ErrorMode.GetErrorMode()

                try
                    TestWin32ErrorMode.SetErrorMode 0u |> ignore
                    let! code = Cli.runAsync [| "--version" |]
                    Expect.equal code 0 "--version succeeded"
                    let actual = TestWin32ErrorMode.GetErrorMode()
                    Expect.equal (actual &&& TestWin32ErrorMode.requiredMask) TestWin32ErrorMode.requiredMask "CLI startup suppresses Win32 WER and AeDebug modal crash dialogs"
                finally
                    TestWin32ErrorMode.SetErrorMode saved |> ignore
            }

            testTask "daemon status and daemon run handle unwritable stateDir without unhandled crash" {
                if OperatingSystem.IsWindows() then
                    TestWin32ErrorMode.SetErrorMode(TestWin32ErrorMode.GetErrorMode() ||| TestWin32ErrorMode.requiredMask) |> ignore

                let wsRoot = copyMultiTemp ()
                let blockedRoot = Path.Combine(Path.GetTempPath(), "rfs-blocked-state-" + Guid.NewGuid().ToString("N").Substring(0, 8))
                Directory.CreateDirectory blockedRoot |> ignore
                let blockedStateFile = Path.Combine(blockedRoot, "state-is-a-file")
                File.WriteAllText(blockedStateFile, "readonly-sentinel")

                try
                    let statusCode, statusOut, statusErr, _ = runRfsCli blockedStateFile None [ "daemon"; "status" ]
                    Expect.equal statusCode 0 $"daemon status should succeed on non-existent/unwritable stateDir, got stderr: {statusErr}"
                    Expect.stringContains statusOut "daemons (0):" "daemon status reports zero daemons"
                    Expect.stringContains statusOut "processes (0):" "daemon status reports zero processes"

                    let runCode, _, runErr, _ = runRfsCli blockedStateFile (Some 5) [ "daemon"; "run"; "--foreground"; "--workspace"; wsRoot ]
                    Expect.equal runCode 1 $"daemon run should exit 1 cleanly instead of crashing with {runCode} ({runErr})"
                    Expect.isFalse (runErr.Contains("Unhandled exception", StringComparison.OrdinalIgnoreCase)) $"daemon run leaked unhandled exception: {runErr}"
                    Expect.stringContains runErr "rfs error:" "daemon run prints structured rfs error"
                finally
                    deleteDir blockedRoot
                    deleteDir wsRoot
            }

            testTask "read-only stateDir reuses live daemon when running and fails fast without spawning when absent" {
                if OperatingSystem.IsWindows() then
                    TestWin32ErrorMode.SetErrorMode(TestWin32ErrorMode.GetErrorMode() ||| TestWin32ErrorMode.requiredMask) |> ignore

                let setDirWritable (dir: string) (writable: bool) =
                    if OperatingSystem.IsWindows() then
                        let principal = $"%s{Environment.UserDomainName}\\%s{Environment.UserName}"
                        let psi = ProcessStartInfo("icacls")
                        psi.ArgumentList.Add dir

                        if writable then
                            psi.ArgumentList.Add "/remove:d"
                            psi.ArgumentList.Add principal
                        else
                            psi.ArgumentList.Add "/deny"
                            psi.ArgumentList.Add $"{principal}:(OI)(CI)(WD,AD,DC)"

                        psi.UseShellExecute <- false
                        psi.CreateNoWindow <- true
                        psi.RedirectStandardOutput <- true
                        psi.RedirectStandardError <- true
                        use p = Process.Start psi
                        p.WaitForExit 5000 |> ignore
                    else
                        let mode =
                            if writable then
                                UnixFileMode.UserRead ||| UnixFileMode.UserWrite ||| UnixFileMode.UserExecute
                            else
                                UnixFileMode.UserRead ||| UnixFileMode.UserExecute

                        File.SetUnixFileMode(dir, mode)

                let isWriteBlocked (dir: string) =
                    let probe = Path.Combine(dir, ".write-probe")

                    try
                        File.WriteAllText(probe, "x")
                        File.Delete probe
                        false
                    with _ ->
                        true

                let wsRoot = copyMultiTemp ()

                try
                    Fixtures.build (Path.Combine(wsRoot, "App", "App.fsproj"))

                    do!
                        withIsolatedStateDir (fun stateDir ->
                            task {
                                let daemonsDir = Path.Combine(stateDir, "daemons")
                                let procsDir = Path.Combine(stateDir, "procs")
                                Directory.CreateDirectory daemonsDir |> ignore
                                Directory.CreateDirectory procsDir |> ignore

                                let lockAll writable =
                                    if writable then
                                        for d in [ stateDir; daemonsDir; procsDir ] do
                                            if Directory.Exists d then
                                                setDirWritable d true
                                    else
                                        for d in [ procsDir; daemonsDir; stateDir ] do
                                            if Directory.Exists d then
                                                setDirWritable d false

                                try
                                    // 1. No live daemon + read-only stateDir -> fail fast (<5s) with actionable message, no 30s hang.
                                    lockAll false

                                    if not (isWriteBlocked procsDir) then
                                        skiptest "Current user bypasses directory write restrictions (e.g. root with CAP_DAC_OVERRIDE)"

                                    let coldCode, _, coldErr, coldMs = runRfsCli stateDir None [ "status"; "--workspace"; wsRoot ]
                                    Expect.equal coldCode 1 "status without daemon on read-only stateDir returns exit code 1"
                                    Expect.isLessThan coldMs 5000L $"status on read-only stateDir should fail fast without 30s pipe timeout (took {coldMs}ms, stderr={coldErr})"
                                    Expect.stringContains coldErr "not writable" $"expected writable pre-flight message, got: {coldErr}"
                                    Expect.isFalse (coldErr.Contains("Unhandled exception", StringComparison.OrdinalIgnoreCase)) $"unexpected unhandled exception: {coldErr}"

                                    // 2. Pre-warmed live daemon + read-only stateDir -> client reuses running daemon cleanly.
                                    lockAll true
                                    let warmCode1, warmOut1, warmErr1, _ = runRfsCli stateDir None [ "status"; "--workspace"; wsRoot; "--json" ]
                                    Expect.equal warmCode1 0 $"warming daemon failed: {warmErr1}"
                                    let j1 = JsonNode.Parse(warmOut1).AsObject()
                                    let pid1 = j1["daemonPid"].GetValue<int>()

                                    lockAll false
                                    let warmCode2, warmOut2, warmErr2, _ = runRfsCli stateDir None [ "status"; "--workspace"; wsRoot; "--json" ]
                                    Expect.equal warmCode2 0 $"status against pre-warmed daemon with read-only stateDir failed: {warmErr2}"
                                    let j2 = JsonNode.Parse(warmOut2).AsObject()
                                    let pid2 = j2["daemonPid"].GetValue<int>()
                                    Expect.equal pid2 pid1 "read-only client reused existing live daemon"
                                finally
                                    lockAll true
                            })
                finally
                    deleteDir wsRoot
            }
        ]
    )
