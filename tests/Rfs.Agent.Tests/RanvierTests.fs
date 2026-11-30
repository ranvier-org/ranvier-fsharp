module Rfs.Agent.Tests.RanvierTests

open System
open System.Diagnostics
open System.IO
open System.Text.RegularExpressions
open System.Threading
open Expecto
open Rfs.Agent
open Rfs.Harness
open Rfs.Agent.Tests.ReactiveWorkspace

let private deleteTemp (dir: string) =
    try
        if Directory.Exists dir then
            Directory.Delete(dir, true)
    with _ ->
        ()

let private check (engine: SemanticEngine) =
    task {
        match! engine.CheckAsync(None, None, "warning", true, CancellationToken.None) with
        | Error e -> return failtest $"check failed: {e}"
        | Ok txt -> return txt
    }

let private checkWith (engine: SemanticEngine) (file: string option) (severity: string) (downstream: bool) (ranvier: bool) : System.Threading.Tasks.Task<string> =
    task {
        match! engine.CheckAsync(file, None, severity, downstream, CancellationToken.None, ranvier) with
        | Error e -> return failtest $"check failed: {e}"
        | Ok txt -> return txt
    }

let private warningCount (text: string) =
    int (Regex.Match(text, @"(\d+) warnings").Groups[1].Value)

let private rvrRows (text: string) =
    Regex.Matches(text, @"^.* warning RVR\d+:", RegexOptions.Multiline).Count

let private noRvrNote (text: string) = not (text.Contains "ranvier:")

let private firstWalkNote (built: int) (total: int) =
    $"ranvier: the first analysis is under way ({built} of {total} projects built); hazards are not shown yet"

let private normalizeTime (text: string) = Regex.Replace(text, @"in \d+ms", "in <n>ms")

let private startEngine (root: string) : System.Threading.Tasks.Task<SemanticEngine> =
    task {
        Fixtures.build (Path.Combine(root, "ReactiveApp.fsproj"))
        let engine = new SemanticEngine(root, ranvier = RanvierMode.NoCache)
        do! engine.EnsureLoadedAsync()
        do! untilBuilt engine
        return engine
    }

[<Tests>]
let tests =
    testSequenced (
        testList "Ranvier" [
            test "RanvierMode.parse reads off, nocache and anything else" {
                Expect.equal (RanvierMode.parse null) RanvierMode.On "null"
                Expect.equal (RanvierMode.parse "") RanvierMode.On "empty"
                Expect.equal (RanvierMode.parse "on") RanvierMode.On "on"
                Expect.equal (RanvierMode.parse " OFF ") RanvierMode.Off "off, trimmed, any case"
                Expect.equal (RanvierMode.parse "nocache") RanvierMode.NoCache "nocache"
                Expect.equal (RanvierMode.parse "bogus") RanvierMode.On "bogus"
                Expect.equal (RanvierMode.name RanvierMode.NoCache) "nocache" "name"
            }

            testTask "a project that references Ranvier gets a service" {
                let root = copyReactiveApp ()

                try
                    Fixtures.build (Path.Combine(root, "ReactiveApp.fsproj"))
                    let engine = new SemanticEngine(root, ranvier = RanvierMode.NoCache)

                    try
                        do! engine.EnsureLoadedAsync()
                        Expect.isSome engine.Ranvier "the service started"
                        Expect.equal engine.RanvierMode RanvierMode.NoCache "the mode"
                        do! untilBuilt engine
                        Expect.isFalse (Directory.Exists(Path.Combine(root, ".ionide"))) "nocache writes no cache"
                    finally
                        (engine :> IDisposable).Dispose()
                finally
                    deleteTemp root
            }

            testTask "a project without Ranvier gets no service and no .ionide folder" {
                let root = copyTiny ()

                try
                    Fixtures.build (Path.Combine(root, "Tiny.fsproj"))
                    let engine = new SemanticEngine(root, ranvier = RanvierMode.On)

                    try
                        do! engine.EnsureLoadedAsync()
                        let! _ = check engine
                        Expect.isNone engine.Ranvier "no service"
                        Expect.equal engine.FirstGraphs (struct (0, 0)) "no graphs"
                        Expect.isFalse (Directory.Exists(Path.Combine(root, ".ionide"))) "no .ionide folder"
                    finally
                        (engine :> IDisposable).Dispose()
                finally
                    deleteTemp root
            }

            testTask "off starts no service and writes no .ionide folder" {
                let root = copyReactiveApp ()

                try
                    Fixtures.build (Path.Combine(root, "ReactiveApp.fsproj"))
                    let engine = new SemanticEngine(root, ranvier = RanvierMode.Off)

                    try
                        do! engine.EnsureLoadedAsync()
                        let! _ = check engine
                        Expect.isNone engine.Ranvier "no service"
                        Expect.isFalse (Directory.Exists(Path.Combine(root, ".ionide"))) "no .ionide folder"
                    finally
                        (engine :> IDisposable).Dispose()
                finally
                    deleteTemp root
            }

            testTask "Dispose returns while the walks are held" {
                let root = copyReactiveApp ()
                let walks = new ManualResetEventSlim(false)

                try
                    Fixtures.build (Path.Combine(root, "ReactiveApp.fsproj"))
                    let engine = new SemanticEngine(root, ranvier = RanvierMode.NoCache)

                    try
                        engine.HoldWalks walks
                        do! engine.EnsureLoadedAsync()
                        Expect.isSome engine.Ranvier "the service started"
                        let sw = Stopwatch.StartNew()
                        (engine :> IDisposable).Dispose()
                        Expect.isLessThan sw.Elapsed.TotalSeconds 10. "Dispose returned within 10 s"
                    finally
                        walks.Set()
                finally
                    walks.Dispose()
                    deleteTemp root
            }

            testTask "check reports hazards as warnings that follow the file" {
                let root = copyReactiveApp ()

                try
                    let! engine = startEngine root

                    try
                        let hz = Path.Combine(root, "Hazards.fs")
                        let w2 = markerLine hz "@w2"
                        let dead = markerLine hz "@deadWrite"
                        let! t1 = checkWith engine (Some hz) "warning" false true
                        Expect.contains (hazardLines t1 "RVR002") w2 "RVR002 at the second write"
                        Expect.contains (hazardLines t1 "RVR003") dead "RVR003 at the dead write"
                        Expect.equal (warningCount t1) (Regex.Matches(t1, @"^\S.*:\d+:\d+ warning ", RegexOptions.Multiline).Count) "the count includes the hazard rows"
                        let rvr3 = (hazardLines t1 "RVR003").Length

                        let lines = File.ReadAllLines hz |> List.ofArray
                        File.WriteAllLines(hz, List.take 4 lines @ [ "" ] @ List.skip 4 lines)
                        let! t2 = checkWith engine (Some hz) "warning" false true
                        Expect.contains (hazardLines t2 "RVR002") (w2 + 1) "RVR002 moved down one line"
                        Expect.isFalse (List.contains w2 (hazardLines t2 "RVR002")) "RVR002 is not at the old line"

                        let dead2 = markerLine hz "@deadWrite"
                        File.WriteAllLines(hz, File.ReadAllLines hz |> Array.indexed |> Array.filter (fun (i, _) -> i + 1 <> dead2) |> Array.map snd)
                        let! t3 = checkWith engine (Some hz) "warning" false true
                        Expect.equal (hazardLines t3 "RVR003").Length (rvr3 - 1) "one RVR003 fewer"
                    finally
                        (engine :> IDisposable).Dispose()
                finally
                    deleteTemp root
            }

            testTask "a first check during the first analysis holds a note and no hazard" {
                let root = copyReactiveApp ()
                let walks = new ManualResetEventSlim(false)

                try
                    Fixtures.build (Path.Combine(root, "ReactiveApp.fsproj"))
                    let engine = new SemanticEngine(root, ranvier = RanvierMode.NoCache)

                    try
                        engine.HoldWalks walks
                        do! engine.EnsureLoadedAsync()
                        let sw = Stopwatch.StartNew()
                        let! t1 = checkWith engine None "warning" true true
                        Expect.isLessThan sw.Elapsed.TotalSeconds 10. "the check returned within 10 s"
                        Expect.stringContains t1 (firstWalkNote 0 1) "the first-walk note"
                        Expect.equal (rvrRows t1) 0 "no RVR row"
                        walks.Set()
                        do! untilBuilt engine
                        let! t2 = checkWith engine None "warning" true true
                        Expect.isNonEmpty (hazardLines t2 "RVR002") "RVR002 once the analysis is done"
                        Expect.isTrue (noRvrNote t2) "no note"
                    finally
                        walks.Set()
                        (engine :> IDisposable).Dispose()
                finally
                    walks.Dispose()
                    deleteTemp root
            }

            testTask "ranvier = false and the error severity show no hazard and no note" {
                let root = copyReactiveApp ()

                try
                    let! engine = startEngine root

                    try
                        let! on = checkWith engine None "warning" true true
                        let! off = checkWith engine None "warning" true false
                        let! errs = checkWith engine None "error" true true
                        Expect.equal (rvrRows off) 0 "no RVR row with ranvier = false"
                        Expect.isTrue (noRvrNote off) "no note with ranvier = false"
                        Expect.equal (rvrRows errs) 0 "no RVR row with error severity"
                        Expect.isTrue (noRvrNote errs) "no note with error severity"
                        Expect.isGreaterThan (rvrRows on) 0 "the default shows hazards"
                        Expect.equal (warningCount errs) (warningCount on) "the warning count includes the hazards"
                    finally
                        (engine :> IDisposable).Dispose()
                finally
                    deleteTemp root
            }

            testTask "a project with errors holds a note instead of its hazards" {
                let root = copyReactiveApp ()

                try
                    let! engine = startEngine root

                    try
                        File.AppendAllText(Path.Combine(root, "Program.fs"), "\nlet broken: int = \"x\"\n")
                        let! t = checkWith engine None "warning" true true
                        Expect.stringContains t "ranvier: ReactiveApp has errors; its hazards are shown once they are fixed" "the has-errors note"
                        Expect.equal (rvrRows t) 0 "no RVR row"
                    finally
                        (engine :> IDisposable).Dispose()
                finally
                    deleteTemp root
            }

            testTask "On and Off engines report the same text for a project without Ranvier" {
                let a = copyTiny ()
                let b = copyTiny ()

                try
                    Fixtures.build (Path.Combine(a, "Tiny.fsproj"))
                    Fixtures.build (Path.Combine(b, "Tiny.fsproj"))
                    let onE = new SemanticEngine(a, ranvier = RanvierMode.On)
                    let offE = new SemanticEngine(b, ranvier = RanvierMode.Off)

                    try
                        let! onT = checkWith onE None "warning" true true
                        let! offT = checkWith offE None "warning" true true
                        Expect.equal (normalizeTime onT) (normalizeTime offT) "same text"
                    finally
                        (onE :> IDisposable).Dispose()
                        (offE :> IDisposable).Dispose()
                finally
                    deleteTemp a
                    deleteTemp b
            }

            testTask "a check right after a reload holds a note or current hazards" {
                let root = copyReactiveApp ()

                try
                    let! (engine: SemanticEngine) = startEngine root

                    try
                        let hz = Path.Combine(root, "Hazards.fs")
                        let w2 = markerLine hz "@w2"
                        let sw = Stopwatch.StartNew()
                        let status: System.Threading.Tasks.Task<string> = engine.StatusText(true, 0)
                        let! _ = status
                        let! (t: string) = checkWith engine None "warning" true true
                        Expect.isLessThan sw.Elapsed.TotalSeconds 35. "within 35 s"

                        if not (t.Contains "ranvier: the first analysis") then
                            Expect.isNonEmpty (hazardLines t "RVR002") "RVR002 shown"
                            Expect.isTrue (hazardLines t "RVR002" |> List.forall ((=) w2)) "every RVR002 at the current line"
                    finally
                        (engine :> IDisposable).Dispose()
                finally
                    deleteTemp root
            }

            test "distinct keeps one of two hazards that differ only in the case of the path" {
                let h path =
                    { Path = path; Line = 3; Column = 5; Code = "RVR002"; Message = "m" }

                let kept = RanvierAgent.distinct [ h "C:\\X\\Hazards.fs"; h "c:\\x\\hazards.fs" ]
                Expect.equal kept.Length 1 "one"
                Expect.equal (RanvierAgent.distinct [ h "a.fs"; { h "a.fs" with Line = 4 } ]).Length 2 "different lines stay"
            }
        ]
    )
