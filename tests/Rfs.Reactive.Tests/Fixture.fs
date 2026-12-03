/// Loads tests/fixtures/Reactive through Rfs.Checker, once per run.
module Rfs.Reactive.Tests.Fixture

open System
open System.Collections.Generic
open System.Diagnostics
open System.IO
open FSharp.Compiler.Declarations
open Rfs.Checker
open Rfs.Projects
open Rfs.Reactive

let private repoRoot =
    let rec up (dir: DirectoryInfo) =
        if File.Exists(Path.Combine(dir.FullName, "RanvierFSharp.slnx")) then dir.FullName
        elif isNull dir.Parent then failwith "RanvierFSharp.slnx not found above the test binaries"
        else up dir.Parent

    up (DirectoryInfo AppContext.BaseDirectory)

/// The fixture project folder.
let dir = Path.Combine(repoRoot, "tests", "fixtures", "Reactive")

let private fsproj = Path.Combine(dir, "Reactive.fsproj")

/// A fixture needs a restore (project.assets.json) to load. Runs one when the file is missing, or older than the project
/// file: a checkout restored before its package references moved would otherwise load the old releases. A restore that
/// NuGet finds up to date leaves the file as it is, so its time is then set to now, and the next run does not restore again.
let private ensureRestoredAt (dir: string) (fsproj: string) =
    let assets = Path.Combine(dir, "obj", "project.assets.json")
    let stale () = File.GetLastWriteTimeUtc fsproj > File.GetLastWriteTimeUtc assets

    if not (File.Exists assets) || stale () then
        let psi = ProcessStartInfo("dotnet", $"restore \"{fsproj}\"")
        psi.UseShellExecute <- false
        psi.CreateNoWindow <- true
        psi.RedirectStandardOutput <- true
        psi.RedirectStandardError <- true
        use p = Process.Start psi
        let output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd()
        p.WaitForExit()

        if p.ExitCode <> 0 then
            failwithf "dotnet restore of the fixture %s failed (%d):\n%s" fsproj p.ExitCode output

        if File.Exists assets && stale () then
            File.SetLastWriteTimeUtc(assets, DateTime.UtcNow)

let private loadAt (dir: string) (fsproj: string) (hostName: string) =
    ensureRestoredAt dir fsproj
    let spec = (ProjectSpec.loadFor fsproj "net10.0").GetAwaiter().GetResult() |> ProjectSpec.sequential
    // The graph and host stay alive for the whole run.
    let host = GraphHost.Start hostName
    let graph = (ProjectGraph.Create(host, spec)).GetAwaiter().GetResult()
    graph, graph.AllFileResults().GetAwaiter().GetResult()

let private loaded = lazy (loadAt dir fsproj "reactive-fixture")

/// The fixture's graph and its file results, keyed by full path.
let load () : ProjectGraph * IReadOnlyDictionary<string, FileResult> = loaded.Force()

/// The full path of a fixture file.
let path (file: string) = Path.Combine(dir, file)

type private CheckCache =
    Collections.Concurrent.ConcurrentDictionary<string, Lazy<string * FSharp.Compiler.CodeAnalysis.FSharpCheckFileResults>>

let private checkIn
    (cache: CheckCache)
    (load: unit -> ProjectGraph * IReadOnlyDictionary<string, FileResult>)
    (file: string)
    : string * FSharp.Compiler.CodeAnalysis.FSharpCheckFileResults =
    cache
        .GetOrAdd(
            file,
            fun file ->
                lazy
                    (let _, results = load ()
                     let key = results.Keys |> Seq.find (fun k -> Path.GetFileName k = file)
                     key, results[key].CheckResultsNotKept)
        )
        .Force()

let private checkedFiles = CheckCache()

/// The results key and the check results (CheckResultsNotKept) of a fixture file, checked once per run: checking the
/// file again could change the typed trees another test is walking.
let checkResults (file: string) : string * FSharp.Compiler.CodeAnalysis.FSharpCheckFileResults =
    checkIn checkedFiles load file

/// Runs f on a thread with the stack every caller of the extraction walk gives it.
let onLargeStack (f: unit -> 'T) : 'T =
    let mutable result = Unchecked.defaultof<'T>
    let mutable error: exn = null

    let t =
        Threading.Thread(
            (fun () ->
                try
                    result <- f ()
                with e ->
                    error <- e),
            GraphHost.StackSize
        )

    t.Start()
    t.Join()

    if not (isNull error) then
        raise (System.Exception("the walk failed", error))

    result

let private fragmentsIn
    (dir: string)
    (load: unit -> ProjectGraph * IReadOnlyDictionary<string, FileResult>)
    (checkResults: string -> string * FSharp.Compiler.CodeAnalysis.FSharpCheckFileResults)
    : Fragment list =
    let graph, results = load ()

    [ for key in results.Keys |> Seq.sort do
          // The fixture's own sources, not the SDK's generated files under obj.
          let folder = Path.GetDirectoryName(Path.GetFullPath key)

          if String.Equals(folder, Path.GetFullPath dir, StringComparison.OrdinalIgnoreCase) then
              let path, check = checkResults (Path.GetFileName key)

              match check.ImplementationFile with
              | Some impl ->
                  let spans = graph.DeclarationLines(path, File.ReadAllText path)

                  for start, leaves in Extract.units impl spans do
                      yield onLargeStack (fun () -> Extract.extract ApiModel.core path start leaves)
              | None -> failwithf "%s has no implementation file" key ]

let private allFragments = lazy (fragmentsIn dir load checkResults)

/// The fragment of every unit of every fixture source file, none skipped, extracted once per run.
let fragments () : Fragment list = allFragments.Force()

/// The Ranvier.View fixture project folder: tests/fixtures/ReactiveView.
let viewDir = Path.Combine(repoRoot, "tests", "fixtures", "ReactiveView")

let private viewFsproj = Path.Combine(viewDir, "ReactiveView.fsproj")

let private viewLoaded = lazy (loadAt viewDir viewFsproj "reactive-view-fixture")

/// The Ranvier.View fixture's graph and its file results, keyed by full path.
let loadView () : ProjectGraph * IReadOnlyDictionary<string, FileResult> = viewLoaded.Force()

/// The full path of a Ranvier.View fixture file.
let viewPath (file: string) = Path.Combine(viewDir, file)

let private viewCheckedFiles = CheckCache()

/// The results key and the check results of a Ranvier.View fixture file, checked once per run.
let viewCheckResults (file: string) : string * FSharp.Compiler.CodeAnalysis.FSharpCheckFileResults =
    checkIn viewCheckedFiles loadView file

let private allViewFragments = lazy (fragmentsIn viewDir loadView viewCheckResults)

/// The fragment of every unit of every Ranvier.View fixture source file, none skipped, extracted once per run.
let viewFragments () : Fragment list = allViewFragments.Force()

/// The Ranvier.View 0.9.0 fixture project folder: tests/fixtures/ReactiveView09.
let view09Dir = Path.Combine(repoRoot, "tests", "fixtures", "ReactiveView09")

let private view09Fsproj = Path.Combine(view09Dir, "ReactiveView09.fsproj")

let private view09Loaded = lazy (loadAt view09Dir view09Fsproj "reactive-view09-fixture")

/// The Ranvier.View 0.9.0 fixture's graph and its file results, keyed by full path.
let loadView09 () : ProjectGraph * IReadOnlyDictionary<string, FileResult> = view09Loaded.Force()

/// The full path of a Ranvier.View 0.9.0 fixture file.
let view09Path (file: string) = Path.Combine(view09Dir, file)

let private view09CheckedFiles = CheckCache()

/// The results key and the check results of a Ranvier.View 0.9.0 fixture file, checked once per run.
let view09CheckResults (file: string) : string * FSharp.Compiler.CodeAnalysis.FSharpCheckFileResults =
    checkIn view09CheckedFiles loadView09 file

let private allView09Fragments = lazy (fragmentsIn view09Dir loadView09 view09CheckResults)

/// The fragment of every unit of every Ranvier.View 0.9.0 fixture source file, none skipped, extracted once per run.
let view09Fragments () : Fragment list = allView09Fragments.Force()

/// The Ranvier 0.2.7 fixture project folder: tests/fixtures/Reactive027.
let reactive027Dir = Path.Combine(repoRoot, "tests", "fixtures", "Reactive027")

let private reactive027Fsproj = Path.Combine(reactive027Dir, "Reactive027.fsproj")

let private reactive027Loaded = lazy (loadAt reactive027Dir reactive027Fsproj "reactive-027-fixture")

/// The Ranvier 0.2.7 fixture's graph and its file results, keyed by full path.
let loadReactive027 () : ProjectGraph * IReadOnlyDictionary<string, FileResult> = reactive027Loaded.Force()

let private reactive027CheckedFiles = CheckCache()

/// The results key and the check results of a Ranvier 0.2.7 fixture file, checked once per run.
let reactive027CheckResults (file: string) : string * FSharp.Compiler.CodeAnalysis.FSharpCheckFileResults =
    checkIn reactive027CheckedFiles loadReactive027 file

let private allReactive027Fragments =
    lazy (fragmentsIn reactive027Dir loadReactive027 reactive027CheckResults)

/// The fragment of every unit of every Ranvier 0.2.7 fixture source file, none skipped, extracted once per run.
let reactive027Fragments () : Fragment list = allReactive027Fragments.Force()

/// The 1-based line of a file of the given fixture folder that ends with "// @marker".
let private lineIn (dir: string) (file: string) (marker: string) : int =
    let suffix = "// @" + marker

    let hits =
        File.ReadAllLines(Path.Combine(dir, file))
        |> Array.indexed
        |> Array.filter (fun (_, l) -> l.TrimEnd().EndsWith(suffix, StringComparison.Ordinal))

    match hits with
    | [| i, _ |] -> i + 1
    | _ -> failwithf "marker @%s in %s matched %d lines" marker file hits.Length

/// The 1-based line that ends with "// @marker".
let line (file: string) (marker: string) : int = lineIn dir file marker

/// (file name, line) of a marker, for comparing with a Site.
let at (file: string) (marker: string) : string * int = file, line file marker

/// The 1-based line of a Ranvier.View fixture file that ends with "// @marker".
let viewLine (file: string) (marker: string) : int = lineIn viewDir file marker

/// The 1-based line of a Ranvier.View 0.9.0 fixture file that ends with "// @marker".
let view09Line (file: string) (marker: string) : int = lineIn view09Dir file marker

/// The 1-based line of a Ranvier 0.2.7 fixture file that ends with "// @marker".
let reactive027Line (file: string) (marker: string) : int = lineIn reactive027Dir file marker
