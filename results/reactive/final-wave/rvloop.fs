/// Throwaway (final wave, I2): an App.fs body-edit loop on a scratchpad copy of AstroShowcase, against the branch's
/// Release ranvierautocomplete, with the Ranvier analysis on or off. Per edit: didChange -> first publish of that version
/// (compiler diagnostics), then a hover right after it. Per run: the server's allocation (EventPipe GCAllocationTick),
/// gen-2 GCs, peak working set and CPU time over the measured edits. Edits stay in the client: nothing is saved.
///   rvloop <on|off> <copy> <out.csv> <run> [edits] [pauseMs]
module Program

open System
open System.Collections.Concurrent
open System.Diagnostics
open System.IO
open System.Text.Json.Nodes
open System.Threading.Tasks
open Rfs.Lsp
open Rfs.Harness

let wt = @"C:\wk\ranvier-release\ranvier-fsharp\.claude\worktrees\feat+ranvier-reactive-graph"
let exe = Path.Combine(wt, @"src\Ranvier.AutoComplete\bin\Release\net10.0\ranvierautocomplete.exe")
let clock = Stopwatch.StartNew()
let say (s: string) = eprintfn "[%7.1f s] %s" clock.Elapsed.TotalSeconds s
let msBetween (a: int64) (b: int64) = float (b - a) * 1000.0 / float Stopwatch.Frequency

let waitFor (what: string) (timeoutS: float) (f: unit -> 'T option) : Task<'T> =
    task {
        let deadline = clock.Elapsed.TotalSeconds + timeoutS
        let mutable found = None

        while found.IsNone do
            match f () with
            | Some v -> found <- Some v
            | None ->
                if clock.Elapsed.TotalSeconds > deadline then
                    failwith $"timed out after %.0f{timeoutS} s waiting for %s{what}"

                do! Task.Delay 2

        return found.Value
    }

let uriOf (path: string) = Uri(LspClient.NormalizePath path).AbsoluteUri

let position (text: string) (offset: int) : Position =
    let before = text.Substring(0, offset)
    let line = before.Split('\n').Length - 1
    { Line = line; Character = offset - (before.LastIndexOf '\n' + 1) }

let nearestRank (p: float) (xs: float[]) =
    let s = Array.sort xs
    s[max 0 (int (ceil (p * float s.Length)) - 1)]

[<EntryPoint>]
let main argv =
    let mode, root, out, run, edits, pause =
        match argv with
        | [| m; r; o; n |] -> m, r, o, int n, 40, 200
        | [| m; r; o; n; e; p |] -> m, r, o, int n, int e, int p
        | _ -> failwith "usage: rvloop <on|off> <copy> <out.csv> <run> [edits] [pauseMs]"

    let on = mode = "on"

    (task {
        let app = Path.Combine(root, "App.fs")
        let original = File.ReadAllText app
        let options = if on then """{"AutomaticWorkspaceInit": true, "RanvierAnalysis": true}""" else """{"AutomaticWorkspaceInit": true}"""
        let! c = LspClient.Start(exe, [||], Map.empty, root)
        let pubs = ConcurrentQueue<int64 * string * int option>()
        let refreshes = ConcurrentQueue<int64>()
        c.Diagnostics |> Observable.subscribe (fun (_, f, v, _) -> pubs.Enqueue(Stopwatch.GetTimestamp(), f, v)) |> ignore

        c.AnswerWith(
            "workspace/codeLens/refresh",
            fun _ ->
                refreshes.Enqueue(Stopwatch.GetTimestamp())
                Task.FromResult<Result<JsonNode, JsonNode>>(Ok null)
        )

        let! _ = c.Initialize(Uri(root.TrimEnd('\\') + "\\").AbsoluteUri, JsonNode.Parse options)
        say $"run %d{run} %s{mode}: server pid %d{c.ProcessId}"

        let publishedAt (version: int) =
            let key = LspClient.NormalizePath app

            pubs.ToArray()
            |> Array.tryFind (fun (_, f, v) -> String.Equals(LspClient.NormalizePath f, key, StringComparison.OrdinalIgnoreCase) && v = Some version)
            |> Option.map (fun (t, _, _) -> t)

        do! c.DidOpen(app, original)
        let! _ = waitFor "App.fs version 0" 600. (fun () -> publishedAt 0)

        // Warm up: with the option on, the analysis of every file (first Ranvier lens, then no refresh for 8 s)
        if on then
            let lensParams = JsonNode.Parse $"""{{"textDocument":{{"uri":{JsonValue.Create(uriOf app).ToJsonString()}}}}}"""
            let mutable seen = false

            while not seen do
                let! r, _ = c.Request("textDocument/codeLens", lensParams.DeepClone(), TimeSpan.FromSeconds 120.)

                seen <-
                    match r with
                    | :? JsonArray as a -> a |> Seq.exists (fun l -> l["data"].["kind"].GetValue<string>().StartsWith "ranvier")
                    | _ -> false

                if not seen then
                    do! Task.Delay 200

            let mutable last = refreshes.Count
            let mutable since = Stopwatch.GetTimestamp()

            while msBetween since (Stopwatch.GetTimestamp()) < 8000. do
                do! Task.Delay 100

                if refreshes.Count <> last then
                    last <- refreshes.Count
                    since <- Stopwatch.GetTimestamp()
        else
            do! Task.Delay 15000

        say "warm"

        let hoverAt () =
            let text = c.Text app
            let i = text.IndexOf("yaw.Value <- toYaw", StringComparison.Ordinal)
            let p = position text i

            JsonNode.Parse
                $"""{{"textDocument":{{"uri":{JsonValue.Create(uriOf app).ToJsonString()}}},"position":{{"line":{p.Line},"character":{p.Character + 1}}}}}"""

        // The body edit: a literal in tick's pull, inside the unit that writes yaw, pitch and dist
        let mutable version = 0
        let mutable forward = true

        let edit () =
            task {
                let text = c.Text app
                let find, repl = if forward then "exp (-6.0 * dt)", "exp (-6.5 * dt)" else "exp (-6.5 * dt)", "exp (-6.0 * dt)"
                let i = text.IndexOf(find, StringComparison.Ordinal)

                if i < 0 || text.IndexOf(find, i + 1, StringComparison.Ordinal) >= 0 then
                    failwith $"%s{find} is not in App.fs once"

                forward <- not forward
                version <- version + 1
                let e: Edit = { Range = { Start = position text i; End = position text (i + find.Length) }; Text = repl }
                let t0 = Stopwatch.GetTimestamp()
                do! c.DidChange(app, version, e)
                let! tPub = waitFor $"App.fs version %d{version}" 120. (fun () -> publishedAt version)
                let! _, hover = c.Request("textDocument/hover", hoverAt (), TimeSpan.FromSeconds 60.)
                do! Task.Delay pause
                return msBetween t0 tPub, hover.TotalMilliseconds
            }

        for _ in 1..5 do
            let! _ = edit ()
            ()

        let proc = Process.GetProcessById c.ProcessId
        proc.Refresh()
        let cpu0 = proc.TotalProcessorTime
        let metrics = MetricsCollector.TryStart c.ProcessId
        let results = ResizeArray()

        for _ in 1..edits do
            let! r = edit ()
            results.Add r

        proc.Refresh()
        let cpu = (proc.TotalProcessorTime - cpu0).TotalMilliseconds
        let snapshot = metrics |> Option.map _.Stop()
        let publishes = results |> Seq.map fst |> Array.ofSeq
        let hovers = results |> Seq.map snd |> Array.ofSeq
        let fresh = not (File.Exists out)
        use w = new StreamWriter(out, true)

        if fresh then
            w.WriteLine "run,mode,kind,edit,ms"

        results |> Seq.iteri (fun i (p, h) ->
            w.WriteLine $"%d{run},%s{mode},publish,%d{i + 1},%.2f{p}"
            w.WriteLine $"%d{run},%s{mode},hover,%d{i + 1},%.2f{h}")

        let alloc, gen2, peak =
            match snapshot with
            | Some s -> s.AllocatedMb, s.Gen2, s.PeakWorkingSetMb
            | None -> nan, -1, nan

        w.WriteLine $"%d{run},%s{mode},allocMb,0,%.1f{alloc}"
        w.WriteLine $"%d{run},%s{mode},gen2,0,%d{gen2}"
        w.WriteLine $"%d{run},%s{mode},peakMb,0,%.1f{peak}"
        w.WriteLine $"%d{run},%s{mode},cpuMs,0,%.0f{cpu}"

        say (
            $"run %d{run} %s{mode}: %d{edits} edits; publish p50 %.1f{nearestRank 0.5 publishes} p95 %.1f{nearestRank 0.95 publishes} ms; "
            + $"hover p50 %.1f{nearestRank 0.5 hovers} p95 %.1f{nearestRank 0.95 hovers} ms; alloc %.1f{alloc} MB, gen2 %d{gen2}, peak %.1f{peak} MB, cpu %.0f{cpu} ms"
        )

        do! c.Shutdown()

        if File.ReadAllText app <> original then
            failwith "App.fs changed on disk"

        return 0
    })
        .GetAwaiter()
        .GetResult()
