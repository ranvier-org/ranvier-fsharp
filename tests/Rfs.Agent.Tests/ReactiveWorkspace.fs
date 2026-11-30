/// Helpers for the tests that run the Ranvier analysis in the daemon engine, on temporary copies of the fixtures
module Rfs.Agent.Tests.ReactiveWorkspace

open System
open System.IO
open System.Text.RegularExpressions
open System.Threading.Tasks
open Expecto
open Rfs.Agent

let private findRepoRoot () =
    let rec walk (dir: DirectoryInfo) =
        if isNull dir then
            failtest "Could not locate RanvierFSharp.slnx from AppContext.BaseDirectory."
        elif File.Exists(Path.Combine(dir.FullName, "RanvierFSharp.slnx")) then
            dir.FullName
        else
            walk dir.Parent

    walk (DirectoryInfo AppContext.BaseDirectory)

let rec private copyTree (src: string) (dst: string) =
    Directory.CreateDirectory dst |> ignore

    for f in Directory.GetFiles src do
        File.Copy(f, Path.Combine(dst, Path.GetFileName f))

    for d in Directory.GetDirectories src do
        let name = Path.GetFileName d

        if name <> "bin" && name <> "obj" then
            copyTree d (Path.Combine(dst, name))

/// A copy of a fixture without bin and obj, plus global.json of the repository and a .git folder
let private copyFixture (name: string) : string =
    let repoRoot = findRepoRoot ()
    let tempRoot = Path.Combine(Path.GetTempPath(), "rfs-agent-rv-" + Guid.NewGuid().ToString("N").Substring(0, 8))
    copyTree (Path.Combine(repoRoot, "tests", "fixtures", name)) tempRoot
    Directory.CreateDirectory(Path.Combine(tempRoot, ".git")) |> ignore
    File.Copy(Path.Combine(repoRoot, "global.json"), Path.Combine(tempRoot, "global.json"), true)
    tempRoot

let copyReactiveApp () : string = copyFixture "ReactiveApp"

let copyTiny () : string = copyFixture "Tiny"

/// The 1-based line that holds `// <marker>`
let markerLine (path: string) (marker: string) : int =
    let needle = "// " + marker
    let lines = File.ReadAllLines path

    match lines |> Array.tryFindIndex (fun l -> l.Contains(needle, StringComparison.Ordinal)) with
    | Some i -> i + 1
    | None -> failwithf "no line with %s in %s" needle path

/// The lines of every `warning <code>:` row of a check report
let hazardLines (text: string) (code: string) : int list =
    [ for m in Regex.Matches(text, @"^.*?:(\d+):\d+ warning " + Regex.Escape code + ":", RegexOptions.Multiline) ->
          int m.Groups[1].Value ]

/// Completes when every project that references Ranvier has a graph; fails after 120 s
let internal untilBuilt (engine: SemanticEngine) : Task =
    task {
        let deadline = DateTime.UtcNow.AddSeconds 120.
        let mutable fin = false

        while not fin do
            let struct (built, total) = engine.FirstGraphs

            if total > 0 && built = total then
                fin <- true
            elif DateTime.UtcNow > deadline then
                failtest $"the analysis built %d{built} of %d{total} graphs within 120 s"
            else
                do! Task.Delay 200
    }
