/// Ground truth for the static may graph: every edge a real run creates under Ranvier.Traced is one of its edges, or is
/// marked unknown as Join's contract allows.
module Rfs.Reactive.Tests.SoundnessTests

open System
open System.Collections.Generic
open System.Diagnostics
open System.IO
open Expecto
open Rfs.Reactive

let private fixturesRoot = Path.GetDirectoryName Fixture.dir
let private repoRoot = Path.GetDirectoryName(Path.GetDirectoryName fixturesRoot)

/// The traced runner and the Reactive fixture it links, without obj and bin, side by side in a temp root of their own.
let private copyFixtures () : string =
    let root = Path.Combine(Path.GetTempPath(), "rfs-traced-" + Guid.NewGuid().ToString("N").Substring(0, 8))
    File.Copy(Path.Combine(repoRoot, "global.json"), Path.Combine(Directory.CreateDirectory(root).FullName, "global.json"))

    for name in [ "Reactive"; "ReactiveTraced" ] do
        let target = Directory.CreateDirectory(Path.Combine(root, name)).FullName

        for f in Directory.GetFiles(Path.Combine(fixturesRoot, name)) do
            File.Copy(f, Path.Combine(target, Path.GetFileName f))

    root

/// The runner's stdout. Debug: in Release the F# optimiser inlines small functions, and a node's stack-frame site moves
/// to its caller's line.
let private runTraced (root: string) : string =
    let project = Path.Combine(root, "ReactiveTraced")
    let psi = ProcessStartInfo("dotnet", $"run --project \"{project}\" -c Debug --disable-build-servers")
    psi.WorkingDirectory <- root
    psi.UseShellExecute <- false
    psi.CreateNoWindow <- true
    psi.RedirectStandardOutput <- true
    psi.RedirectStandardError <- true
    // The test process has located MSBuild for Rfs.Checker; the child finds its own.
    for name in [ "MSBUILD_EXE_PATH"; "MSBuildExtensionsPath"; "MSBuildSDKsPath"; "DOTNET_HOST_PATH" ] do
        psi.Environment.Remove name |> ignore

    psi.Environment["DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER"] <- "1"
    psi.Environment["MSBUILDDISABLENODEREUSE"] <- "1"
    use p = Process.Start psi
    let out = p.StandardOutput.ReadToEndAsync()
    let err = p.StandardError.ReadToEndAsync()

    if not (p.WaitForExit(TimeSpan.FromMinutes 5.0)) then
        p.Kill true
        failtestf "the traced runner did not exit within 5 minutes:\n%s%s" out.Result err.Result

    if p.ExitCode <> 0 then
        failtestf "the traced runner failed (%d):\n%s%s" p.ExitCode out.Result err.Result

    out.Result

/// A trace site "File.fs:line" as (file name, line); None for a site the trace could not capture ("?").
let private parseSite (site: string) : (string * int) option =
    match site.LastIndexOf ':' with
    | i when i > 0 ->
        match Int32.TryParse(site.AsSpan(i + 1)) with
        | true, line -> Some(site.Substring(0, i), line)
        | _ -> None
    | _ -> None

/// The traced runner's output lines. One run serves every test here.
let private tracedLines: Lazy<string[]> =
    lazy
        (let root = copyFixtures ()

         try
             (runTraced root).Split('\n', StringSplitOptions.RemoveEmptyEntries ||| StringSplitOptions.TrimEntries)
         finally
             try
                 Directory.Delete(root, true)
             with _ ->
                 ())

/// The static node a trace site denotes.
type private Resolved =
    /// A static node starts on the trace line.
    | Exact of Site
    /// The trace line starts a declaration span (a `let x =` whose create call is on a later line), and one static
    /// node in that span is not claimed by a trace line of its own.
    | Spanned of Site
    | NoNode

/// How a traced edge is in the static graph.
type private Coverage =
    | InReaders
    | SpanMapped
    /// Not in Readers: its source escapes or has unknown readers, or it has no static source and its reader reads unknown.
    | FlagCovered
    /// Between the parts of one createEditable, which the static graph models as one node.
    | EditableInternal
    | Missing

[<Tests>]
let tests =
    testList
        "Reactive.Soundness"
        [ testCase "the traced run covers Records"
          <| fun () ->
              // Field-routed edges are only checked if the traced run creates some: a Records edge has its source there.
              let fromRecords =
                  tracedLines.Value
                  |> Array.filter (fun l -> l.Contains " -> " && l.StartsWith "Records.fs:")

              Expect.isNonEmpty fromRecords "the traced run has an edge whose source is in Records.fs"

          testCase "every traced edge is in the static may graph"
          <| fun () ->
              let lines = tracedLines.Value

              let nodes =
                  lines
                  |> Array.choose (fun l ->
                      match l.Split ' ' with
                      | [| "node"; site; kind |] -> Some(site, kind)
                      | _ -> None)

              let edges = lines |> Array.filter (fun l -> l.Contains " -> ")
              // The scenarios traced 40 edges when this floor was set: a runner that stops tracing some fails here
              Expect.isGreaterThanOrEqual edges.Length 40 "the traced runner prints the edges its runs create"
              let projectGraph, _ = Fixture.load ()
              let graph = Join.build (Fixture.fragments ())
              let traced = nodes |> Array.choose (fst >> parseSite) |> HashSet
              let spans = Dictionary<string, (int * int)[]>()

              let spansOf (file: string) =
                  match spans.TryGetValue file with
                  | true, s -> s
                  | _ ->
                      let path = Fixture.path file

                      let s =
                          if File.Exists path then projectGraph.DeclarationLines(path, File.ReadAllText path) else [||]

                      spans[file] <- s
                      s

              let resolve (file: string, line: int) : Resolved =
                  let onFile = graph.Nodes.Keys |> Seq.filter (fun s -> Path.GetFileName s.File = file) |> List.ofSeq

                  match onFile |> List.filter (fun s -> s.Line = line) with
                  | [ s ] -> Exact s
                  | _ :: _ :: _ as found -> failtestf "ambiguous trace site %s:%d: static nodes %A" file line found
                  | [] ->
                      match spansOf file |> Array.tryFind (fun (first, _) -> first = line) with
                      | None -> NoNode
                      | Some(first, last) ->
                          // An exact line match takes precedence: a static node whose own line is traced is that line's.
                          match
                              onFile
                              |> List.filter (fun s -> s.Line >= first && s.Line <= last && not (traced.Contains(file, s.Line)))
                          with
                          | [] -> NoNode
                          | [ s ] -> Spanned s
                          | found ->
                              failtestf "ambiguous trace site %s:%d: the declaration span %d-%d holds %A" file line first last found

              let flagged (s: Site) =
                  let info = graph.Nodes[s]
                  info.Escapes || info.UnknownReaders

              let reads (s: Site) (r: Site) =
                  match graph.Readers.TryGetValue s with
                  | true, readers -> readers |> List.exists (fun (c, _) -> c = r)
                  | _ -> false

              // The kinds one createEditable's runtime nodes have: its seed memo, its edit signal and its value memo.
              let editableParts = [ "Memo"; "Memo"; "Signal" ]

              let oneEditable (site: string) =
                  nodes |> Array.filter (fun (s, _) -> s = site) |> Array.map snd |> Array.sort |> List.ofArray = editableParts

              let coverage (edge: string) : Coverage =
                  match edge.Split " -> " with
                  | [| sourceSite; readerSite |] ->
                      let at site =
                          match parseSite site with
                          | Some fileLine -> resolve fileLine
                          | None -> NoNode

                      match at sourceSite, at readerSite with
                      | (Exact s | Spanned s as source), (Exact r | Spanned r as reader) ->
                          if reads s r then
                              match source, reader with
                              | Exact _, Exact _ -> InReaders
                              | _ -> SpanMapped
                          elif
                              sourceSite = readerSite
                              && graph.Nodes[s].Kind = NodeKind.Editable
                              && not graph.Nodes[s].Many
                              && oneEditable sourceSite
                          then
                              EditableInternal
                          elif flagged s then
                              FlagCovered
                          else
                              Missing
                      | (Exact s | Spanned s), NoNode -> if flagged s then FlagCovered else Missing
                      | NoNode, (Exact r | Spanned r) -> if graph.Nodes[r].ReadsUnknown then FlagCovered else Missing
                      | NoNode, NoNode -> Missing
                  | _ -> Missing

              let byCoverage = edges |> Array.groupBy coverage |> dict

              let section (c: Coverage) =
                  match byCoverage.TryGetValue c with
                  | true, found -> found
                  | _ -> [||]

              let report (shown: Coverage list) =
                  [ for c in shown ->
                        let found = section c
                        $"%A{c} (%d{found.Length}):\n  " + String.Join("\n  ", found) ]
                  |> String.concat "\n"

              // The edges that pass without being in Readers stay visible on a passing run.
              printfn
                  "%d traced edges: %d in Readers, %d span-mapped\n%s"
                  edges.Length
                  (section InReaders).Length
                  (section SpanMapped).Length
                  (report [ FlagCovered; EditableInternal ])

              Expect.isEmpty
                  (section Missing)
                  $"each traced edge missing from the static may graph is a soundness bug in Extract or Join:\n%s{report [ Missing; InReaders; SpanMapped; FlagCovered; EditableInternal ]}" ]
