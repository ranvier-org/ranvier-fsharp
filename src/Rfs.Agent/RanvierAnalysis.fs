namespace Rfs.Agent

open System
open System.Runtime.CompilerServices
open Rfs.Checker
open Rfs.Server

/// How the daemon treats the Ranvier analysis: read once from RFS_RANVIER when an engine is constructed
[<RequireQualifiedAccess>]
type internal RanvierMode =
    /// The analysis with its cache (the default)
    | On
    /// The analysis, with no cache read or written
    | NoCache
    /// No service: Rfs.Reactive is never loaded
    | Off

module internal RanvierMode =
    /// `off` and `nocache`, trimmed and in any case; anything else, null included, is On
    let parse (text: string) : RanvierMode =
        match (if isNull text then "" else text.Trim().ToLowerInvariant()) with
        | "off" -> RanvierMode.Off
        | "nocache" -> RanvierMode.NoCache
        | _ -> RanvierMode.On

    let fromEnvironment () : RanvierMode =
        parse (Environment.GetEnvironmentVariable "RFS_RANVIER")

    let name (mode: RanvierMode) : string =
        match mode with
        | RanvierMode.On -> "on"
        | RanvierMode.NoCache -> "nocache"
        | RanvierMode.Off -> "off"

/// One hazard row: a full path, with a 1-based line and column
type internal HazardLine =
    { Path: string
      Line: int
      Column: int
      Code: string
      Message: string }

/// The functions that name Rfs.Reactive types. Each is NoInlining and its signature names none, so a caller that holds
/// no service never loads the assembly.
module internal RanvierAgent =
    /// Constructs the service. It does not queue any file.
    [<MethodImpl(MethodImplOptions.NoInlining)>]
    let start
        (host: GraphHost)
        (workspace: Workspace)
        (documents: Documents)
        (onGraph: unit -> unit)
        (cacheDir: unit -> string option)
        (quietFor: TimeSpan)
        : ReactiveService =
        new ReactiveService(host, workspace, documents, (fun _ _ -> onGraph ()), cacheDir, quietFor)

    /// (built, total): the projects that reference Ranvier, and how many of them have a graph
    [<MethodImpl(MethodImplOptions.NoInlining)>]
    let firstGraphs (service: ReactiveService) (workspace: Workspace) : struct (int * int) =
        let mutable built = 0
        let mutable total = 0

        for graph in workspace.Projects do
            if RanvierReference.ofGraph graph then
                total <- total + 1

                if (service.GraphOf graph).IsSome then
                    built <- built + 1

        struct (built, total)

    /// The violated hazards of the project's graph, `[]` while it has none. The line and column are 1-based.
    [<MethodImpl(MethodImplOptions.NoInlining)>]
    let hazards (service: ReactiveService) (graph: ProjectGraph) : HazardLine list =
        match service.GraphOf graph with
        | ValueSome g ->
            [ for path, d in RanvierDiagnostics.ofGraph g ->
                  { Path = path
                    Line = d.Range.Start.Line + 1
                    Column = d.Range.Start.Character + 1
                    Code = d.Code
                    Message = d.Message } ]
        | ValueNone -> []

    /// One row for each full path (ignoring case), line, column and code
    let distinct (lines: HazardLine list) : HazardLine list =
        lines
        |> List.distinctBy (fun h -> IO.Path.GetFullPath(h.Path).ToUpperInvariant(), h.Line, h.Column, h.Code)

/// Where the analysis stands when `check` asks for the hazards
[<RequireQualifiedAccess>]
type internal AnalysisState =
    /// No job is queued or running, and every project has its first graph or has none left to wait for
    | Ready
    /// `built` of `total` projects have their first graph, and the service still has work
    | FirstWalk of built: int * total: int
    /// The wait for the jobs ended at the limit
    | StillRunning
