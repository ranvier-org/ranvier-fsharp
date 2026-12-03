module Ranvier.FSharp.Build.Measurements

open System
open System.Diagnostics
open System.IO
open System.Text.Json
open System.Text.Json.Nodes
open System.Threading
open System.Threading.Tasks
open Ranvier.Build

let private join (a: string) (b: string) = Path.Combine(a, b)

let private executable name =
    if OperatingSystem.IsWindows() then name + ".exe" else name

let private mkdir path =
    Directory.CreateDirectory(path) |> ignore

let private invoke root program args (output: string -> unit) (ct: CancellationToken) =
    let info =
        ProcessStartInfo(
            program,
            WorkingDirectory = root,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        )

    for arg in args do
        info.ArgumentList.Add arg

    use child = new Process(StartInfo = info)
    let gate = obj ()

    let handle (event: DataReceivedEventArgs) =
        if not (isNull event.Data) then
            lock gate (fun () -> output event.Data)

    child.OutputDataReceived.Add handle
    child.ErrorDataReceived.Add handle
    ct.ThrowIfCancellationRequested()
    child.Start() |> ignore

    use registration =
        ct.Register(fun () ->
            try
                if not child.HasExited then
                    child.Kill(true)
            with :? InvalidOperationException ->
                ())

    child.BeginOutputReadLine()
    child.BeginErrorReadLine()
    child.WaitForExit()
    ct.ThrowIfCancellationRequested()
    child.ExitCode

type private Scenario =
    {
        Name: string
        Path: string
        Size: int
        Kind: string
        Edits: int
        Requests: int
        Opens: int
    }

let private scenarios root =
    Directory.GetFiles(join root "scenarios", "*.json")
    |> Array.map (fun file ->
        use doc = JsonDocument.Parse(File.ReadAllText file)
        let json = doc.RootElement
        let str (k: string) = json.GetProperty(k).GetString()
        let mutable edits, requests, opens = 0, 0, 0

        for step in json.GetProperty("steps").EnumerateArray() do
            let property = step.EnumerateObject() |> Seq.head

            match property.Name with
            | "edit" ->
                match property.Value.TryGetProperty("repeat") with
                | true, n when n.GetInt32() > 0 -> edits <- edits + n.GetInt32()
                | _ -> edits <- edits + 1
            | "hover"
            | "completion"
            | "definition"
            | "references" -> requests <- requests + 1
            | _ -> opens <- opens + 1

        {
            Name = str "name"
            Path = file
            Kind = str "kind"
            Size = Array.findIndex ((=) (str "corpus")) [| "small"; "mid"; "large"; "huge" |]
            Edits = edits
            Requests = requests
            Opens = opens
        })
    |> Array.sortBy (fun s -> s.Size, s.Name)

let private cost s engine =
    let cold = [| 8.; 8.; 12.; 40. |][s.Size]
    let edit = [| 2.9; 2.9; 3.5; 26. |][s.Size]
    let req = [| 0.5; 0.5; 0.5; 2. |][s.Size]

    let c, e, r =
        match engine with
        | "fsac-core-bg" -> cold * 1.3, (if s.Size = 3 then 30. else edit), req
        | "fsac-core-tc" -> cold * 2.5, [| 7.6; 6.5; 8.9; 60. |][s.Size], [| 0.7; 21.; 14.; 40. |][s.Size]
        | _ -> cold, edit, req

    10.
    + c
    + float s.Edits * e
    + float s.Requests * r
    + float s.Opens * [| 1.; 1.; 2.; 8. |][s.Size]

let private referencesReport final dirs =
    let rows =
        ResizeArray<string>(
            [|
                "# First references request against the rest (I5)"
                ""
                "Latency in milliseconds for the first request and the remaining requests."
                ""
                "| run | first | p50 of the other 9 | worst of the other 9 |"
                "|---|---:|---:|---:|"
            |]
        )

    for dir in dirs do
        for path in Directory.GetFiles(dir, "*-references.json") |> Array.sort do
            use doc = JsonDocument.Parse(File.ReadAllText path)

            let times =
                [|
                    for step in doc.RootElement.GetProperty("steps").EnumerateArray() do
                        if step.GetProperty("step").GetString().StartsWith("references ") then
                            yield step.GetProperty("latencyMs").GetDouble()
                |]

            if times.Length > 1 then
                let rest = times[1..] |> Array.sort

                rows.Add(
                    $"| {Path.GetFileName(dir)}/{Path.GetFileName(path)} | {times[0]:N0} | {rest[(rest.Length - 1) / 2]:N0} | {Array.last rest:N0} |"
                )

    File.WriteAllLines(join final "references-first.md", rows)

let private environment root ct =
    let capture program args =
        let lines = ResizeArray<string>()

        if invoke root program args lines.Add ct = 0 then
            String.concat "\n" lines
        else
            "unavailable"

    let revision name dir =
        let sha = capture "git" [ "-C"; dir; "rev-parse"; "--short"; "HEAD" ]
        let changes = capture "git" [ "-C"; dir; "status"; "--porcelain" ]
        let dirty = changes.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length
        $"{name}: {sha} (uncommitted files: {dirty})"

    let fork = Path.GetFullPath("../fickle-fsharp", root)

    let fcs =
        join fork "artifacts/bin/FSharp.Compiler.Service/Release/net10.0/FSharp.Compiler.Service.dll"

    use sdk = JsonDocument.Parse(File.ReadAllText(join root "global.json"))

    let hardware =
        if OperatingSystem.IsWindows() then
            capture
                "powershell.exe"
                [
                    "-NoProfile"
                    "-NonInteractive"
                    "-Command"
                    "$cpu=Get-CimInstance Win32_Processor | Select-Object -First 1; $mem=(Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory; '{0}, {1} cores / {2} threads, {3:N0} GiB' -f $cpu.Name,$cpu.NumberOfCores,$cpu.NumberOfLogicalProcessors,($mem / 1GB)"
                ]
        else
            let memory = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1073741824L
            $"{Environment.ProcessorCount} logical processors, {memory} GiB available"

    let busy =
        set
            [
                "dotnet"
                "testhost"
                "fsautocomplete"
                "MSBuild"
                "VBCSCompiler"
                "rfs-checkpoint"
                "rfs-harness"
                "ranvierautocomplete"
                "Rfs.Oracle"
            ]

    [|
        revision "ranvier-fsharp" root
        revision "fickle-fsharp" fork
        if File.Exists fcs then
            "FCS built: " + File.GetLastWriteTime(fcs).ToString("s")
        revision "FSAC baseline (expected 4c33a2a)" (Path.GetFullPath("../ranvier-fsharp-fsac", root))
        "SDK: "
        + capture "dotnet" [ "--version" ]
        + " (global.json: "
        + sdk.RootElement.GetProperty("sdk").GetProperty("version").GetString()
        + ")"
        $"machine: {Environment.MachineName}, {hardware}, {Environment.OSVersion}"
        "started: " + DateTime.Now.ToString("s")
        for p in Process.GetProcesses() do
            use p = p

            if busy.Contains p.ProcessName then
                $"WARNING: running at start: {p.ProcessName}#{p.Id}"
    |]

exception private MeasurementStopped of int * string

let private runFinal root dry rebuild small skipHuge timeout ct =
    let final = join root "results/server-final"
    let extra = join root "results/baseline-fsac-4c33a2a-extra"
    let baseline = join root "results/baseline-fsac-4c33a2a"
    let repeat = join final "repeat"
    let logs = join final "logs"

    let largeCore =
        set
            [
                "large-cold"
                "large-body"
                "large-signature"
                "large-requests"
                "large-references"
            ]

    let fsacModes = [ "fsac-core-bg"; "fsac-core-tc" ]

    let all =
        scenarios root
        |> Array.filter (fun s -> not small || s.Size < 2 || largeCore.Contains s.Name)

    let jobs =
        [|
            for s in all do
                if
                    (not small
                     || (s.Size < 2 && s.Name <> "mid-openmany-edits" && s.Name <> "mid-eof-then-insert"))
                    && not (File.Exists(join baseline ("fsac-core-bg." + s.Name + ".json")))
                then
                    for mode in fsacModes do
                        yield "step2", s, mode, extra
            for s in all do
                yield "step3", s, "ranvier", final
            for s in all do
                if
                    (if small then
                         List.contains s.Name [ "small-body"; "mid-body"; "large-body" ]
                     else
                         s.Kind = "body" && not (skipHuge && s.Size = 3))
                then
                    yield "repeat", s, "ranvier", repeat
        |]

    let elapsed = Stopwatch.StartNew()
    let env = environment root ct
    env |> Array.iter Console.WriteLine

    let estimates =
        jobs
        |> Array.map (fun (phase, s, engine, _) -> phase, s.Name, engine, cost s engine)

    let total = 600. + (estimates |> Array.sumBy (fun (_, _, _, sec) -> sec))

    for phase, rows in Array.groupBy (fun (phase, _, _, _) -> phase) estimates do
        let seconds = Array.sumBy (fun (_, _, _, sec) -> sec) rows
        Console.WriteLine $"{phase}: {rows.Length} runs, estimated {seconds / 3600.:N2} h"

    Console.WriteLine
        $"Estimated total including setup: {total / 3600.:N2} h (range {total * 0.8 / 3600.:N1} to {total * 1.5 / 3600.:N1} h)"

    for phase, name, engine, sec in
        estimates
        |> Array.sortByDescending (fun (_, _, _, sec) -> sec)
        |> Array.truncate 8 do
        Console.WriteLine $"  {phase} {engine} {name}: {sec / 60.:N0} min"

    if dry then
        for phase, s, engine, dir in jobs do
            Console.WriteLine $"{phase} {engine} {s.Name} -> {dir}"
    else
        let corpus = Path.GetFullPath("../ranvier-fsharp-corpus", root)

        if not (Directory.Exists corpus) then
            failwith ("Missing corpus: " + corpus)

        for dir in [ extra; final; repeat; logs ] do
            mkdir dir

        let log text =
            File.AppendAllText(join final "run.log", text + Environment.NewLine)

        let stop code reason =
            log ("# STOP: " + reason)
            raise (MeasurementStopped(code, reason))

        let marker = join final "environment.txt"

        if rebuild || not (File.Exists marker) then
            for project in [ "Rfs.Checkpoint"; "Rfs.Harness"; "Ranvier.AutoComplete" ] do
                if
                    invoke
                        root
                        "dotnet"
                        [
                            "build"
                            join root $"src/{project}/{project}.fsproj"
                            "-c"
                            "Release"
                            "--nologo"
                            "-v"
                            "q"
                        ]
                        Console.WriteLine
                        ct
                    <> 0
                then
                    stop 4 ("Build failed: " + project)

            File.WriteAllLines(marker, env)

        let bin = join root "src/Rfs.Checkpoint/bin/Release/net10.0"
        let harness = join bin (executable "rfs-harness")
        let checkpoint = join bin (executable "rfs-checkpoint")

        let server =
            join
                root
                ("src/Ranvier.AutoComplete/bin/Release/net10.0/"
                 + executable "ranvierautocomplete")

        for path in [ harness; checkpoint; server ] do
            if not (File.Exists path) then
                stop 4 ("Missing " + path)

        let servers = JsonNode.Parse(File.ReadAllText(join root "servers.json")).AsArray()

        for item in servers do
            if item["name"].GetValue<string>() = "ranvier" then
                item["command"] <- JsonValue.Create(server)
                item["args"] <- JsonArray()

        let config = join final "servers.final.json"
        File.WriteAllText(config, servers.ToJsonString())
        let suffix = [ "--corpus"; corpus; "--step-timeout-s"; string timeout ]

        let arguments (s: Scenario) dst engine =
            [
                "run"
                "--scenario"
                s.Path
                "--out"
                dst
                "--servers"
                config
                "--server"
                engine
            ]
            @ suffix

        let recorded program args name =
            use writer = new StreamWriter(join logs (name + ".log"))

            invoke
                root
                program
                args
                (fun line ->
                    Console.WriteLine(line: string)
                    writer.WriteLine(line))
                ct

        let probe = join final "probe"

        if not (File.Exists(join probe "ok")) then
            mkdir probe
            let large = Array.find (fun s -> s.Name = "large-cold") all

            if
                recorded
                    checkpoint
                    ([
                        "--engine"
                        "decl"
                        "--scenario"
                        large.Path
                        "--out"
                        join probe "checkpoint"
                     ]
                     @ suffix)
                    "probe-checkpoint"
                <> 0
            then
                stop 3 "Large checkpoint probe failed"

            let dst = join probe "server"

            if
                recorded harness (arguments large dst "ranvier") "probe-server" <> 0
                || not (File.Exists(join dst "ranvier.large-cold.json"))
            then
                stop 3 "Large server probe failed"

            File.WriteAllText(join probe "ok", "ok")

        let failed = ResizeArray<string>()

        for phase, s, engine, dir in jobs do
            let label = if phase = "repeat" then "ranvier (repeat)" else engine
            let target = join dir (engine + "." + s.Name + ".json")
            let start = DateTime.Now

            let status =
                if File.Exists target then
                    "skipped"
                else
                    let logName =
                        if phase = "repeat" then
                            "ranvier__repeat_."
                        else
                            engine + "."

                    let code = recorded harness (arguments s dir engine) (logName + s.Name)

                    if code <> 0 || not (File.Exists target) then
                        failed.Add($"{label} {s.Name} (exit {code})")

                    string code

            log (String.concat "\t" [ s.Name; label; start.ToString("s"); DateTime.Now.ToString("s"); status ])

        let cmp = join final "cmp"

        for engine in "ranvier" :: fsacModes do
            let dir = join cmp engine
            mkdir dir

            for stale in Directory.GetFiles(dir, "*.json") do
                File.Delete stale

            for src in
                (if engine = "ranvier" then
                     [ final ]
                 else
                     [ baseline; extra ]) do
                if Directory.Exists src then
                    for result in Directory.GetFiles(src, engine + ".*.json") do
                        File.Copy(result, join dir (Path.GetFileName result), true)

        for mode in fsacModes do
            if
                invoke
                    root
                    harness
                    [
                        "compare"
                        join cmp "ranvier"
                        join cmp mode
                        "--out"
                        join final ("compare-" + mode + ".md")
                    ]
                    Console.WriteLine
                    ct
                <> 0
            then
                failed.Add("compare " + mode)

        referencesReport final [ final; repeat; extra ]
        Console.WriteLine $"Elapsed {elapsed.Elapsed.TotalHours:N2} h"

        for failure in failed do
            log ("# FAILED: " + failure)

        if failed.Count > 0 then
            failwith (String.concat Environment.NewLine failed)

let finalRun root =
    command "final-run" {
        description "Measure the compiler scenarios sequentially and resume existing result sets"

        let! dry = Opt.flag "--dry-run"
        and! rebuild = Opt.flag "--rebuild"
        and! sizes = Input.zip (Opt.flag "--small") (Opt.flag "--skip-huge-repeat")
        and! timeout = Opt.int "--step-timeout-s" |> Opt.def 300
        let small, skipHuge = sizes
        let! ctx = Command.context

        let code =
            try
                runFinal root dry rebuild small skipHuge timeout ctx.CancellationToken
                0
            with MeasurementStopped(code, reason) ->
                ctx.Err.WriteLine reason
                code

        return code
    }

let editLoop root =
    command "edit-loop" {
        description "Compare alternating reactive edit-loop modes using the scratchpad in S"

        stage "measure edit loop" {
            let! output = Arg.string "out.csv"
            and! edits = Arg.int "edits" |> Arg.def 40
            and! pause = Arg.int "pauseMs" |> Arg.def 200

            Proc.ofTask (fun ct ->
                task {
                    let scratch = Environment.GetEnvironmentVariable("S")

                    if String.IsNullOrWhiteSpace scratch then
                        failwith "Set S to the measurement scratchpad"

                    let path = Path.GetFullPath(output, root)
                    let bin = join scratch "fw/rvloop/bin/Release/net10.0"
                    let native = join bin (executable "rvloop")
                    let runner = if File.Exists native then native else join bin "rvloop.exe"

                    if not (File.Exists runner) then
                        failwith ("Missing edit-loop apphost: " + native)

                    File.Delete path
                    let failures = ResizeArray<string>()

                    for run in 1..6 do
                        let mode = if run % 2 = 1 then "on" else "off"
                        use timer = CancellationTokenSource.CreateLinkedTokenSource(ct)
                        timer.CancelAfter(TimeSpan.FromMinutes(10.))

                        try
                            let result =
                                invoke
                                    root
                                    runner
                                    [ mode; join scratch "astro"; path; string run; string edits; string pause ]
                                    (fun s ->
                                        if s.Contains("edits;") then
                                            Console.WriteLine(s: string))
                                    timer.Token

                            if result <> 0 then
                                failures.Add($"run {run}: exit {result}")
                        with :? OperationCanceledException when not ct.IsCancellationRequested ->
                            failures.Add($"run {run}: timed out")

                    if failures.Count > 0 then
                        failwith (String.concat Environment.NewLine failures)
                })
        }
    }
