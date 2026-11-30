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

let private ranvier (engine: SemanticEngine) (query: RanvierQuery) : System.Threading.Tasks.Task<string> =
    task {
        match! engine.RanvierAsync(query, CancellationToken.None) with
        | Error e -> return failtest $"ranvier failed: {e}"
        | Ok txt -> return txt
    }

let private lines (text: string) = text.Split '\n'

/// Completes when at least `built` projects have a graph; fails after 120 s
let private untilGraphs (engine: SemanticEngine) (built: int) : System.Threading.Tasks.Task =
    task {
        let deadline = DateTime.UtcNow.AddSeconds 120.
        let mutable fin = false

        while not fin do
            let struct (b, total) = engine.FirstGraphs

            if b >= built then
                fin <- true
            elif DateTime.UtcNow > deadline then
                failtest $"the analysis built %d{b} of %d{total} graphs within 120 s"
            else
                do! System.Threading.Tasks.Task.Delay 200
    }

/// A project in `root/Broken` that references Ranvier as ReactiveApp does, built while its only file is sound; the file
/// then gains a type error, so the analysis never gets a graph of it
let private addBrokenProject (root: string) : string =
    let dir = Path.Combine(root, "Broken")
    Directory.CreateDirectory dir |> ignore
    let project = Path.Combine(dir, "Broken.fsproj")
    let source = Path.Combine(dir, "Broken.fs")

    File.WriteAllLines(
        project,
        [ """<Project Sdk="Microsoft.NET.Sdk">"""
          "  <PropertyGroup>"
          "    <TargetFramework>net10.0</TargetFramework>"
          "  </PropertyGroup>"
          "  <ItemGroup>"
          """    <Compile Include="Broken.fs" />"""
          "  </ItemGroup>"
          "  <ItemGroup>"
          """    <PackageReference Include="Ranvier" Version="0.2.6" />"""
          "  </ItemGroup>"
          "</Project>" ]
    )

    File.WriteAllLines(source, [ "module Broken"; ""; "open Ranvier.Api"; ""; "let internal level = createSignal 0" ])
    Fixtures.build project
    File.AppendAllLines(source, [ "let internal broken: int = \"x\"" ])
    project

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

                        // Once the reloaded projects have their graphs, a check shows the current hazards
                        do! untilBuilt engine
                        let! (t2: string) = checkWith engine None "warning" true true
                        Expect.isFalse (t2.Contains "ranvier: the first analysis") "no first-walk note"

                        let inHazards =
                            [ for m in Regex.Matches(t2, @"^Hazards\.fs:(\d+):\d+ warning RVR002:", RegexOptions.Multiline) ->
                                  int m.Groups[1].Value ]

                        Expect.contains inHazards w2 $"RVR002 at @w2 after the reload:\n{t2}"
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

            testTask "ranvier answers: graph, at and find" {
                let root = copyReactiveApp ()

                try
                    let! engine = startEngine root

                    try
                        let hz = Path.Combine(root, "Hazards.fs")
                        let w2 = markerLine hz "@w2"
                        let settler = markerLine hz "@settler"
                        let! g = ranvier engine (RanvierQuery.Graph(RanvierScope.File hz, 200))
                        let gl = lines g
                        Expect.stringContains gl[0] "Hazards.fs" "the first line names the file"
                        let after = gl |> Array.skipWhile (fun l -> l.Trim() <> "violated:") |> Array.skip 1
                        Expect.isTrue (after |> Array.exists (fun l -> l.TrimStart().StartsWith($"{w2}:") && l.Contains "RVR002")) "RVR002 at @w2 under violated:"

                        let! a = ranvier engine (RanvierQuery.At(hz, w2, None))
                        let al = lines a
                        Expect.isTrue (al |> Array.exists (fun l -> l.Contains "set y" && l.Contains "-> effect at line 13")) "a set y line whose wakes hold the effect over x and y"
                        Expect.isTrue (al |> Array.exists (fun l -> l.Contains "RVR002 violated:")) "the RVR002 violated line"

                        let! s = ranvier engine (RanvierQuery.At(hz, settler, None))
                        Expect.isTrue (lines s |> Array.exists (fun l -> l.Contains "effect effect at line 10 ")) "the settler effect"
                        Expect.isTrue (lines s |> Array.exists (fun l -> l.Contains "set target")) "its write"

                        let! none = ranvier engine (RanvierQuery.At(hz, 3, None))
                        Expect.equal none "nothing of the Ranvier graph starts on Hazards.fs:3" "the none answer"

                        let! f = ranvier engine (RanvierQuery.Find("effect at line 13", RanvierScope.Workspace))
                        Expect.isTrue (lines f |> Array.exists (fun l -> l.Contains "effect effect at line 13 at-init <- x, y")) "the effect over x and y"

                        let! (sg: string) = ranvier engine (RanvierQuery.Find("loop", RanvierScope.Workspace))
                        Expect.isTrue (lines sg |> Array.exists (fun l -> l.Contains "signal loop")) "a signal by its label"

                        let! nof = ranvier engine (RanvierQuery.Find("nosuchname", RanvierScope.Workspace))
                        Expect.equal nof "no Ranvier node or field is named nosuchname" "no match"
                    finally
                        (engine :> IDisposable).Dispose()
                finally
                    deleteTemp root
            }

            testTask "ranvier hazards: violated, unknown with a reason, a code filter and proven" {
                let root = copyReactiveApp ()

                try
                    let! engine = startEngine root

                    try
                        let hz = Path.Combine(root, "Hazards.fs")
                        let w2 = markerLine hz "@w2"
                        let! t = ranvier engine (RanvierQuery.Hazards(RanvierScope.File hz, None, false))
                        let tl = lines t
                        Expect.isTrue (tl |> Array.exists (fun l -> l.TrimStart().StartsWith($"{w2}:") && l.Contains "RVR002")) "RVR002 at @w2"
                        let i = tl |> Array.findIndex (fun l -> l.Contains " unknown ")
                        Expect.isTrue (tl[i + 1].TrimStart().StartsWith "why:") "an unknown check is followed by its why"
                        Expect.isFalse (t.Contains " proven ") "no proven check by default"

                        let! only = ranvier engine (RanvierQuery.Hazards(RanvierScope.File hz, Some "RVR003", false))
                        let checks = lines only |> Array.filter (fun l -> Regex.IsMatch(l, @"^\s*\d+:\d+ RVR"))
                        Expect.isNonEmpty checks "RVR003 rows"
                        Expect.isTrue (checks |> Array.forall (fun l -> l.Contains "RVR003")) "every check line holds RVR003"

                        let! (all: string) = ranvier engine (RanvierQuery.Hazards(RanvierScope.File hz, None, true))
                        Expect.isTrue (all.Contains " proven ") "a proven check with all"
                    finally
                        (engine :> IDisposable).Dispose()
                finally
                    deleteTemp root
            }

            testTask "ranvier status lists the project once; unknown files and projects are errors" {
                let root = copyReactiveApp ()

                try
                    let! engine = startEngine root

                    try
                        let! s = ranvier engine RanvierQuery.Status
                        Expect.equal (Regex.Matches(s, "ReactiveApp: built").Count) 1 "ReactiveApp once"
                        let! r = engine.RanvierAsync(RanvierQuery.Graph(RanvierScope.File(Path.Combine(root, "Nope.fs")), 50), CancellationToken.None)
                        Expect.isTrue (Result.isError r) "an unknown file is an error"
                        let! r2 = engine.RanvierAsync(RanvierQuery.Graph(RanvierScope.Project "Nope", 50), CancellationToken.None)
                        Expect.isTrue (Result.isError r2) "an unknown project is an error"
                        let! p = ranvier engine (RanvierQuery.Graph(RanvierScope.Project "ReactiveApp", 50))
                        Expect.stringContains p "nodes" "the project graph"
                    finally
                        (engine :> IDisposable).Dispose()
                finally
                    deleteTemp root
            }

            testTask "StatusText and StatusJson carry the ranvier line and object" {
                let root = copyReactiveApp ()

                try
                    Fixtures.build (Path.Combine(root, "ReactiveApp.fsproj"))
                    let engine = new SemanticEngine(root, ranvier = RanvierMode.On)

                    try
                        do! engine.EnsureLoadedAsync()
                        do! untilBuilt engine
                        let! text = engine.StatusText(false, 0)
                        Expect.stringContains text "ranvier: on; 1 projects analysed (1 built)" "the status line"
                        Expect.isTrue (text.IndexOf "ranvier:" < text.IndexOf "incremental:") "before incremental"
                        let! (json: System.Text.Json.Nodes.JsonObject) = engine.StatusJson(false, 0)
                        let r = json["ranvier"].AsObject()
                        Expect.equal (r["mode"].GetValue<string>()) "on" "mode"
                        Expect.isTrue (r["analysed"].GetValue<bool>()) "analysed"
                        Expect.equal (r["projects"].AsArray().Count) 1 "one project"
                    finally
                        (engine :> IDisposable).Dispose()
                finally
                    deleteTemp root
            }

            testTask "off and a project without Ranvier answer without a service" {
                let root = copyReactiveApp ()
                let tiny = copyTiny ()

                try
                    Fixtures.build (Path.Combine(root, "ReactiveApp.fsproj"))
                    Fixtures.build (Path.Combine(tiny, "Tiny.fsproj"))
                    let off = new SemanticEngine(root, ranvier = RanvierMode.Off)
                    let none = new SemanticEngine(tiny, ranvier = RanvierMode.On)

                    try
                        let! a = ranvier off RanvierQuery.Status
                        Expect.equal a "ranvier: off (RFS_RANVIER=off); nothing to show" "off"
                        let! b = ranvier none RanvierQuery.Status
                        Expect.equal b "ranvier: no loaded project references Ranvier; nothing to show" "no service"
                        let! t = off.StatusText(false, 0)
                        Expect.stringContains t "ranvier: off (RFS_RANVIER=off)" "off line"
                        let! t2 = none.StatusText(false, 0)
                        Expect.stringContains t2 "ranvier: on; no loaded project references Ranvier" "no-service line"
                        let! (j: System.Text.Json.Nodes.JsonObject) = none.StatusJson(false, 0)
                        let ro = j["ranvier"].AsObject()
                        Expect.isFalse (ro["analysed"].GetValue<bool>()) "not analysed"
                    finally
                        (off :> IDisposable).Dispose()
                        (none :> IDisposable).Dispose()
                finally
                    deleteTemp root
                    deleteTemp tiny
            }

            testTask "a Status while the walks are held, a reload, then the hazards" {
                let root = copyReactiveApp ()
                let walks = new ManualResetEventSlim(false)

                try
                    Fixtures.build (Path.Combine(root, "ReactiveApp.fsproj"))
                    let engine = new SemanticEngine(root, ranvier = RanvierMode.NoCache)

                    try
                        engine.HoldWalks walks
                        do! engine.EnsureLoadedAsync()
                        let sw = Stopwatch.StartNew()
                        let! (j: System.Text.Json.Nodes.JsonObject) = engine.StatusJson(true, 0)
                        Expect.isLessThan sw.Elapsed.TotalSeconds 20. "StatusJson returned while the walks were held"
                        let ro = j["ranvier"].AsObject()
                        Expect.isTrue (ro["analysed"].GetValue<bool>()) "analysed"
                        walks.Set()
                        do! untilBuilt engine
                        let! t = check engine
                        Expect.isNonEmpty (hazardLines t "RVR002") "RVR002 shown"
                        let! s = ranvier engine RanvierQuery.Status
                        Expect.equal (Regex.Matches(s, "ReactiveApp: ").Count) 1 "ReactiveApp once"
                    finally
                        walks.Set()
                        (engine :> IDisposable).Dispose()
                finally
                    walks.Dispose()
                    deleteTemp root
            }

            testTask "an answer during the first walk starts with the may-be-behind note" {
                let root = copyReactiveApp ()
                let walks = new ManualResetEventSlim(false)

                try
                    Fixtures.build (Path.Combine(root, "ReactiveApp.fsproj"))
                    let engine = new SemanticEngine(root, ranvier = RanvierMode.NoCache)

                    try
                        engine.HoldWalks walks
                        do! engine.EnsureLoadedAsync()
                        let! t = ranvier engine RanvierQuery.Status
                        Expect.stringStarts t "ranvier: the graph may be behind (the first analysis is under way (0 of 1 projects built))" "the note"
                    finally
                        walks.Set()
                        (engine :> IDisposable).Dispose()
                finally
                    walks.Dispose()
                    deleteTemp root
            }

            testTask "the cache is written under .ionide/ranvier/rfs and a second engine reads it" {
                let root = copyReactiveApp ()

                try
                    Fixtures.build (Path.Combine(root, "ReactiveApp.fsproj"))
                    let cache = Path.Combine(root, ".ionide", "ranvier", "rfs")
                    let first = new SemanticEngine(root, ranvier = RanvierMode.On)

                    try
                        do! first.EnsureLoadedAsync()
                        do! untilBuilt first
                        let deadline = DateTime.UtcNow.AddSeconds 15.

                        let hasBin () =
                            Directory.Exists cache && Directory.GetFiles(cache, "*.bin", SearchOption.AllDirectories).Length > 0

                        while not (hasBin ()) && DateTime.UtcNow < deadline do
                            do! System.Threading.Tasks.Task.Delay 200

                        Expect.isTrue (hasBin ()) "a .bin under the cache folder within 15 s"
                        let ignoreFile = Path.Combine(cache, ".gitignore")
                        Expect.isTrue (File.Exists ignoreFile) "a .gitignore in the cache folder"
                        Expect.stringContains (File.ReadAllText ignoreFile) "*" "a .gitignore holding *"
                    finally
                        (first :> IDisposable).Dispose()

                    let second = new SemanticEngine(root, ranvier = RanvierMode.On)

                    try
                        do! second.EnsureLoadedAsync()
                        do! untilBuilt second
                        Expect.isGreaterThan second.Ranvier.Value.CacheHits 0 "the second engine read the cache"
                    finally
                        (second :> IDisposable).Dispose()
                finally
                    deleteTemp root
            }

            testTask "the ranvier daemon op: a bogus action, a missing argument and a status" {
                let root = copyReactiveApp ()

                try
                    let! engine = startEngine root

                    try
                        let run (json: string) =
                            task {
                                let req = System.Text.Json.Nodes.JsonNode.Parse(json).AsObject()
                                return! DaemonDispatch.executeAsync engine 0 req CancellationToken.None
                            }

                        let! (bogus: System.Text.Json.Nodes.JsonObject) = run """{"op":"ranvier","action":"bogus"}"""
                        Expect.isFalse (bogus["ok"].GetValue<bool>()) "bogus is not ok"
                        let! (missing: System.Text.Json.Nodes.JsonObject) = run """{"op":"ranvier"}"""
                        Expect.isFalse (missing["ok"].GetValue<bool>()) "no action is not ok"
                        Expect.stringContains (missing["error"].GetValue<string>()) "action" "names the action"
                        let! (noLine: System.Text.Json.Nodes.JsonObject) = run """{"op":"ranvier","action":"at","file":"Hazards.fs"}"""
                        Expect.isFalse (noLine["ok"].GetValue<bool>()) "at without a line is not ok"
                        Expect.stringContains (noLine["error"].GetValue<string>()) "line" "names the line"
                        let! (noName: System.Text.Json.Nodes.JsonObject) = run """{"op":"ranvier","action":"find"}"""
                        Expect.isFalse (noName["ok"].GetValue<bool>()) "find without a name is not ok"
                        let! (st: System.Text.Json.Nodes.JsonObject) = run """{"op":"ranvier","action":"status"}"""
                        Expect.isTrue (st["ok"].GetValue<bool>()) "status is ok"
                        Expect.stringContains (st["text"].GetValue<string>()) "ReactiveApp: built" "the text"
                        let! (hz: System.Text.Json.Nodes.JsonObject) = run """{"op":"ranvier","action":"hazards","file":"Hazards.fs","code":"RVR002"}"""
                        Expect.isTrue (hz["ok"].GetValue<bool>()) "hazards is ok"
                        Expect.stringContains (hz["text"].GetValue<string>()) "RVR002" "the text"
                    finally
                        (engine :> IDisposable).Dispose()
                finally
                    deleteTemp root
            }

            testTask "one-file answers take wakes, readers and writers from the file's whole project" {
                let root = copyReactiveApp ()

                try
                    // Program.fs writes Counter.count, declared in Counter.fs and read by the effect in Display.fs
                    let program = Path.Combine(root, "Program.fs")
                    let source = File.ReadAllLines program |> List.ofArray
                    let bump = source |> List.findIndex (fun l -> l.Contains "Counter.bump ()")

                    File.WriteAllLines(
                        program,
                        List.take (bump + 1) source @ [ "    Counter.count.Value <- 5 // @crossWrite" ] @ List.skip (bump + 1) source
                    )

                    let! engine = startEngine root

                    try
                        let cross = markerLine program "@crossWrite"
                        let display = markerLine (Path.Combine(root, "Display.fs")) "@display"
                        let wakesDisplay (l: string) = l.Contains " -> " && l.Substring(l.IndexOf " -> ").Contains $"@Display.fs:{display}"

                        let! a = ranvier engine (RanvierQuery.At(program, cross, None))
                        let write = lines a |> Array.tryFind (fun l -> l.StartsWith $"{cross}:" && l.Contains " set count")
                        Expect.isSome write $"the write to count at @crossWrite:\n{a}"
                        Expect.isTrue (wakesDisplay write.Value) $"its wakes hold the Display.fs effect:\n{a}"

                        let! g = ranvier engine (RanvierQuery.Graph(RanvierScope.File program, 200))
                        Expect.stringStarts g "Program.fs (ReactiveApp): " $"the header names the file:\n{g}"
                        Expect.isTrue (lines g |> Array.exists (fun l -> l.Contains " set count" && wakesDisplay l)) $"graph of the file: the wakes:\n{g}"
                        Expect.isFalse (g.Contains "signal count") $"graph of the file: no node of Counter.fs:\n{g}"

                        let! f = ranvier engine (RanvierQuery.Find("count", RanvierScope.File(Path.Combine(root, "Counter.fs"))))
                        let fl = lines f
                        Expect.isTrue (fl |> Array.exists (fun l -> l.Contains "read by:" && l.Contains $"@Display.fs:{display}")) $"find: read by the Display.fs effect:\n{f}"
                        Expect.isTrue (fl |> Array.exists (fun l -> l.Contains "set by:" && l.Contains $"Program.fs:{cross}:")) $"find: set by the write in Program.fs:\n{f}"
                    finally
                        (engine :> IDisposable).Dispose()
                finally
                    deleteTemp root
            }

            testTask "a project that never gets a graph hides no other project's hazards" {
                let root = copyReactiveApp ()

                try
                    let app = Path.Combine(root, "ReactiveApp.fsproj")
                    Fixtures.build app
                    let broken = addBrokenProject root
                    let engine = new SemanticEngine(root, explicitProjects = [ app; broken ], ranvier = RanvierMode.NoCache)

                    try
                        do! engine.EnsureLoadedAsync()
                        do! untilGraphs engine 1
                        let w2 = markerLine (Path.Combine(root, "Hazards.fs")) "@w2"

                        // The broken project's file may still be walked once ReactiveApp has its graph: a check then
                        // holds the first-walk note. Once nothing is left to walk, a check shows the hazards.
                        let deadline = DateTime.UtcNow.AddSeconds 60.
                        let! (first: string) = checkWith engine None "warning" true true
                        let mutable t: string = first

                        while t.Contains "ranvier: the first analysis" && DateTime.UtcNow < deadline do
                            do! System.Threading.Tasks.Task.Delay 500
                            let! next = checkWith engine None "warning" true true
                            t <- next

                        Expect.isFalse (t.Contains "ranvier: the first analysis") $"no first-walk note within 60 s:\n{t}"
                        Expect.contains (hazardLines t "RVR002") w2 $"ReactiveApp's RVR002 at @w2:\n{t}"
                        Expect.stringContains t "ranvier: Broken has errors; its hazards are shown once they are fixed" "the has-errors note"
                        Expect.equal engine.FirstGraphs (struct (1, 2)) "Broken has no graph"

                        let! (s: string) = ranvier engine RanvierQuery.Status
                        Expect.isFalse (s.StartsWith "ranvier: the graph may be behind") $"no may-be-behind note:\n{s}"
                    finally
                        (engine :> IDisposable).Dispose()
                finally
                    deleteTemp root
            }
        ]
    )
