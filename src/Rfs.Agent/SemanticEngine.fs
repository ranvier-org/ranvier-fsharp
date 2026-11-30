namespace Rfs.Agent

open System
open System.Collections.Concurrent
open System.Collections.Generic
open System.Diagnostics
open System.IO
open System.Runtime.CompilerServices
open System.Text
open System.Text.Json.Nodes
open System.Threading
open System.Threading.Tasks
open FSharp.Compiler.Diagnostics
open FSharp.Compiler.Text
open Ionide.LanguageServerProtocol.Server
open Ionide.LanguageServerProtocol.Types
open Rfs.Checker
open Rfs.Lsp
open Rfs.Server

[<NoComparison; NoEquality>]
type internal FileDiskStamp =
    { WriteTicks: int64
      Length: int64
      ContentHash: int }

[<NoComparison; NoEquality>]
type internal FailedProject =
    { Project: string
      Reason: string }

[<Sealed>]
type internal SemanticEngine(workspaceRoot: string, ?explicitProjects: string list, ?ranvier: RanvierMode) =
    let startUtc = DateTime.UtcNow
    let host = GraphHost.Start $"rfs-%s{WorkspaceRoot.workspaceId workspaceRoot}"

    let dummyRequestSender =
        { new ClientRequestSender with
            member _.Send<'a> (_: string) (_: obj) : Ionide.LanguageServerProtocol.JsonRpc.AsyncLspResult<'a> =
                async.Return(Ok Unchecked.defaultof<'a>) }

    let client = new RanvierClient((fun _ _ -> async.Return(Ok())), dummyRequestSender)
    let workspace = new Workspace(host, client)
    let gate = new SemaphoreSlim(1, 1)
    let mode = defaultArg ranvier (RanvierMode.fromEnvironment ())
    let documents = Documents(host)
    let mutable service: ReactiveService option = None
    let mutable heldWalks: ManualResetEventSlim = null
    // Test seams: a formatter in place of Fantomas, how long a format may take, and a step that runs just before edits are written
    let mutable formatRunner: Formatting.FormattingRunner option = None
    let mutable formatTimeout = TimeSpan.FromSeconds 60.
    let mutable beforeWrite: unit -> unit = ignore
    // Any thread: bumped by each project load and each graph the analysis builds
    let mutable graphStamp = 0
    // How long no file has been offered before the analysis runs: short, as the daemon has no keystrokes to wait out
    let quietFor = TimeSpan.FromMilliseconds 100.

    do
        workspace.OnLoaded(fun graph ->
            Interlocked.Increment &graphStamp |> ignore

            match Volatile.Read &service with
            | Some s -> s.Loaded graph
            | None -> ()

            Task.CompletedTask)

    let diskStamps = ConcurrentDictionary<string, FileDiskStamp>(StringComparer.OrdinalIgnoreCase)
    let promotedByGraph = ConditionalWeakTable<ProjectGraph, ConcurrentDictionary<string, byte>>()

    let maxPromotedPerProject = 24
    let mutable loaded = false
    let mutable coldLoadMs = 0L
    let mutable failedProjects: FailedProject list = []
    let membership = WorkspaceFiles.Index()
    let mutable projectRoots: string list = []
    let mutable projectDirectories: string list = []

    let scanMembership () =
        membership.Scan(workspaceRoot, projectDirectories)

    let scope: References.Scope =
        { OwnersOf = fun p -> workspace.OwnersNow(Path.GetFullPath p)
          ReferencingProjects = workspace.ReferencingNow
          Projects = workspace.ProjectsNow
          FilesOf = workspace.FilesNow
          IsLoading = workspace.LoadingNow }

    let relPath (p: string) = WorkspaceRoot.relativePath workspaceRoot p

    let resolveInputPath (raw: string) : string =
        let trimmed = raw.Trim().Trim('"')

        if Path.IsPathRooted trimmed then
            Path.GetFullPath trimmed
        else
            let underWs = Path.GetFullPath(Path.Combine(workspaceRoot, trimmed))

            if File.Exists underWs || Directory.Exists underWs then
                underWs
            else
                let underCwd = Path.GetFullPath trimmed
                if File.Exists underCwd || Directory.Exists underCwd then underCwd else underWs

    let computeStamp (fullPath: string) (includeHash: bool) : FileDiskStamp option =
        try
            let fi = FileInfo fullPath

            if not fi.Exists then
                None
            else
                let hash =
                    if includeHash then
                        File.ReadAllText(fullPath).GetHashCode(StringComparison.Ordinal)
                    else
                        0

                Some
                    { WriteTicks = fi.LastWriteTimeUtc.Ticks
                      Length = fi.Length
                      ContentHash = hash }
        with _ ->
            None

    let snapshotAllTrackedFiles () =
        diskStamps.Clear()

        for g in workspace.Projects do
            match workspace.SpecOf g.Spec.ProjectFile with
            | Some spec ->
                computeStamp spec.ProjectFile true
                |> Option.iter (fun s -> diskStamps[Path.GetFullPath spec.ProjectFile] <- s)

                for f in spec.SourceFiles do
                    let fp = Path.GetFullPath f
                    computeStamp fp true |> Option.iter (fun s -> diskStamps[fp] <- s)
            | None -> ()

        for rootCfg in [ "Directory.Build.props"; "Directory.Build.targets"; "Directory.Packages.props"; "global.json" ] do
            let p = Path.Combine(workspaceRoot, rootCfg)

            if File.Exists p then
                computeStamp p true |> Option.iter (fun s -> diskStamps[Path.GetFullPath p] <- s)

    let discoverProjects () : string list =
        match explicitProjects with
        | Some ps when not ps.IsEmpty -> ps |> List.map resolveInputPath |> List.distinct
        | _ ->
            match Environment.GetEnvironmentVariable "RFS_PROJECTS" with
            | env when not (String.IsNullOrWhiteSpace env) ->
                env.Split([| ';'; ',' |], StringSplitOptions.RemoveEmptyEntries)
                |> Array.map resolveInputPath
                |> Array.distinct
                |> List.ofArray
            | _ ->
                let found =
                    WorkspacePeek.peek
                        workspaceRoot
                        4
                        WorkspaceFiles.exclusions

                WorkspacePeek.projectsOf found

    /// Starts the analysis once a project references Ranvier, and posts QueueAll (it runs on the graph thread) for every settled file of the analysed projects
    let ensureRanvier () =
        if mode <> RanvierMode.Off then
            if (Volatile.Read &service).IsNone && workspace.Projects |> List.exists RanvierReference.ofGraph then
                let cacheDir () =
                    if mode = RanvierMode.On then
                        Some(Path.Combine(workspaceRoot, ".ionide", "ranvier", "rfs"))
                    else
                        None

                let started =
                    RanvierAgent.start host workspace documents (fun () -> Interlocked.Increment &graphStamp |> ignore) cacheDir quietFor

                if not (isNull heldWalks) then
                    started.HoldWalks heldWalks

                Volatile.Write(&service, Some started)

            match Volatile.Read &service with
            | Some s -> host.Post(fun () -> s.QueueAll())
            | None -> ()

    let loadCoreAsync (forceReload: bool) =
        task {
            if forceReload || not loaded then
                let sw = Stopwatch.StartNew()
                let projects = discoverProjects ()
                projectRoots <- projects
                let! results = if forceReload then workspace.Reload projects else workspace.Load projects
                projectDirectories <-
                    results |> List.map (function Loaded p | Failed(p, _) -> Path.GetDirectoryName p) |> List.distinct
                scanMembership () |> ignore
                sw.Stop()

                failedProjects <-
                    results
                    |> List.choose (function
                        | LoadResult.Failed(p, reason) -> Some { Project = p; Reason = reason }
                        | LoadResult.Loaded _ -> None)

                snapshotAllTrackedFiles ()
                loaded <- true
                coldLoadMs <- sw.ElapsedMilliseconds
                ensureRanvier ()
        }

    let promoteIfEligible (fullPath: string) =
        if fullPath.EndsWith(".fs", StringComparison.OrdinalIgnoreCase) then
            for g in workspace.OwnersOf fullPath do
                let setForGraph = promotedByGraph.GetOrCreateValue g

                if setForGraph.Count < maxPromotedPerProject && setForGraph.TryAdd(fullPath, 0uy) then
                    g.Promote fullPath

    let syncDiskCoreAsync (focusFiles: string list) =
        task {
            if not loaded then
                do! loadCoreAsync false

            let focusSet = HashSet<string>(StringComparer.OrdinalIgnoreCase)

            for f in focusFiles do
                if not (String.IsNullOrWhiteSpace f) then
                    focusSet.Add(Path.GetFullPath f) |> ignore

            let changes = ResizeArray<string * FileChangeType>()
            let modifiedSources = ResizeArray<string>()
            let changedSources = ResizeArray<string>()
            let isSource (path: string) =
                path.EndsWith(".fs", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".fsi", StringComparison.OrdinalIgnoreCase)
            let added, removed, solutionChanged = scanMembership ()
            let isManifest path = WorkspaceFiles.isSolution path || WorkspaceFiles.isProject path
            let manifests = Seq.append added removed |> Seq.filter isManifest |> Seq.toList
            let reload =
                (solutionChanged || not manifests.IsEmpty) &&
                (discoverProjects () <> projectRoots || not failedProjects.IsEmpty ||
                 manifests |> List.exists (fun path -> List.contains path projectRoots || workspace.ProjectOf(path).IsSome))
            if reload then
                do! loadCoreAsync true
            else
                for path in added do
                    if not (isManifest path) then
                        changes.Add(path, FileChangeType.Created)
                        if isSource path then changedSources.Add path
                for path in removed do
                    if not (isManifest path) then changes.Add(path, FileChangeType.Deleted)

            for KeyValue(path, prev) in diskStamps.ToArray() do
                if not (File.Exists path) then
                    changes.Add(path, FileChangeType.Deleted)
                    diskStamps.TryRemove path |> ignore
                else
                    let isFocus = focusSet.Contains path

                    try
                        let fi = FileInfo path
                        let metaDiffers = fi.LastWriteTimeUtc.Ticks <> prev.WriteTicks || fi.Length <> prev.Length

                        if metaDiffers || isFocus then
                            let text = File.ReadAllText path
                            let h = text.GetHashCode(StringComparison.Ordinal)

                            if metaDiffers || h <> prev.ContentHash then
                                changes.Add(path, FileChangeType.Changed)
                                diskStamps[path] <- { WriteTicks = fi.LastWriteTimeUtc.Ticks; Length = fi.Length; ContentHash = h }

                                if isSource path then
                                    modifiedSources.Add path
                                    changedSources.Add path
                    with _ ->
                        ()

            // Newly created files passed as focus that weren't in diskStamps yet
            for f in focusSet do
                if not (diskStamps.ContainsKey f) && File.Exists f then
                    changes.Add(f, FileChangeType.Created)
                    computeStamp f true |> Option.iter (fun s -> diskStamps[f] <- s)

                    if f.EndsWith(".fs", StringComparison.OrdinalIgnoreCase) then
                        modifiedSources.Add f

                    if isSource f then changedSources.Add f

            if changes.Count > 0 then
                do! workspace.FilesChanged(List.ofSeq changes)

                // If a project reload occurred, refresh stamps for any newly added project files
                if changes |> Seq.exists (fun (p, kind) -> kind <> FileChangeType.Changed || WorkspaceFiles.isProject p || p.EndsWith(".props", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".targets", StringComparison.OrdinalIgnoreCase)) then
                    snapshotAllTrackedFiles ()

            for src in modifiedSources do
                promoteIfEligible src

            for f in focusSet do
                promoteIfEligible f

            if changedSources.Count > 0 then
                match Volatile.Read &service with
                | Some s -> s.Changed(changedSources |> Seq.distinct |> List.ofSeq)
                | None -> ()
        }

    let withLock (work: unit -> Task<'T>) : Task<'T> =
        task {
            do! gate.WaitAsync()

            try
                return! work ()
            finally
                gate.Release() |> ignore
        }

    let pickGraphFor (fullPath: string) : ProjectGraph option =
        match workspace.OwnersOf fullPath with
        | g :: _ -> Some g
        | [] -> None

    let readSourceLines (fullPath: string) (cache: Dictionary<string, string[]>) : string[] =
        match cache.TryGetValue fullPath with
        | true, lines -> lines
        | _ ->
            let lines =
                try
                    File.ReadAllLines fullPath
                with _ ->
                    [||]

            cache[fullPath] <- lines
            lines

    let snippetAt (cache: Dictionary<string, string[]>) (file: string) (line1Based: int) : string =
        let lines = readSourceLines (Path.GetFullPath file) cache

        if line1Based >= 1 && line1Based <= lines.Length then
            let s = lines[line1Based - 1].Trim()
            if s.Length > 140 then s.Substring(0, 137) + "..." else s
        else
            ""

    let retryOnMoved (ct: CancellationToken) (op: unit -> Task<References.Answer>) : Task<References.Answer> =
        task {
            let mutable attempt = 0
            let mutable answer = References.Answer.Moved

            while attempt < 3 && (match answer with References.Answer.Moved -> true | References.Answer.Found _ -> false) do
                let! next = op ()
                answer <- next

                if (match answer with References.Answer.Moved -> true | References.Answer.Found _ -> false) && attempt < 2 then
                    do! Task.Delay(50, ct)

                attempt <- attempt + 1

            return answer
        }

    let severityRank =
        function
        | FSharpDiagnosticSeverity.Error -> 0
        | FSharpDiagnosticSeverity.Warning -> 1
        | FSharpDiagnosticSeverity.Info -> 2
        | FSharpDiagnosticSeverity.Hidden -> 3

    let severityLabel =
        function
        | FSharpDiagnosticSeverity.Error -> "error"
        | FSharpDiagnosticSeverity.Warning -> "warning"
        | FSharpDiagnosticSeverity.Info -> "info"
        | FSharpDiagnosticSeverity.Hidden -> "hidden"

    let singleLineMessage (msg: string) =
        let normalized = msg.Replace("\u001d", " ").Replace("\r\n", " ").Replace('\n', ' ').Trim()
        let sb = StringBuilder(normalized.Length)
        let mutable prevSpace = false

        for ch in normalized do
            if ch = ' ' || ch = '\t' then
                if not prevSpace then
                    sb.Append ' ' |> ignore
                    prevSpace <- true
            else
                sb.Append ch |> ignore
                prevSpace <- false

        sb.ToString()

    let diagCode (d: FSharpDiagnostic) =
        if String.IsNullOrWhiteSpace d.ErrorNumberText then
            $"FS%04d{d.ErrorNumber}"
        else
            d.ErrorNumberText

    let lspSeverityOf (sev: string) =
        match sev.ToLowerInvariant() with
        | "error"
        | "errors" -> 0
        | "all" -> 3
        | _ -> 1 // error + warning

    let formatDiagnostics (diags: FSharpDiagnostic seq) (hazards: HazardLine list) (notes: string list) (maxSevRank: int) (checkedProjectsCount: int) (fileCount: int) (elapsedMs: int64) (declChecks: int64) (fileChecks: int64) : CheckOutcome =
        let filtered =
            diags
            |> Seq.distinctBy (fun d ->
                Path.GetFullPath d.FileName,
                d.StartLine,
                d.StartColumn,
                d.Severity,
                d.ErrorNumber,
                d.Message)
            |> Seq.sortBy (fun d -> severityRank d.Severity, relPath d.FileName, d.StartLine, d.StartColumn)
            |> Array.ofSeq

        let errors = filtered |> Array.filter (fun d -> d.Severity = FSharpDiagnosticSeverity.Error) |> Array.length
        let warnings = (filtered |> Array.filter (fun d -> d.Severity = FSharpDiagnosticSeverity.Warning) |> Array.length) + hazards.Length

        // One row per diagnostic: its sort key and its text. A hazard sorts with the warnings.
        let rows =
            [| for d in filtered ->
                   (severityRank d.Severity, relPath d.FileName, d.StartLine, d.StartColumn),
                   $"%s{relPath d.FileName}:%d{d.StartLine}:%d{d.StartColumn + 1} %s{severityLabel d.Severity} %s{diagCode d}: %s{singleLineMessage d.Message}"
               for h in hazards ->
                   (severityRank FSharpDiagnosticSeverity.Warning, relPath h.Path, h.Line, h.Column - 1),
                   $"%s{relPath h.Path}:%d{h.Line}:%d{h.Column} warning %s{h.Code}: %s{singleLineMessage h.Message}" |]
            |> Seq.sortBy fst
            |> Array.ofSeq

        let shown =
            rows
            |> Array.filter (fun ((rank, _, _, _), _) -> rank <= maxSevRank)

        let sb = StringBuilder()
        let maxShown = 120

        for i in 0 .. min (shown.Length - 1) (maxShown - 1) do
            sb.AppendLine(snd shown[i]) |> ignore

        if shown.Length > maxShown then
            sb.AppendLine($"... (+%d{shown.Length - maxShown} more diagnostics truncated)") |> ignore

        if maxSevRank >= 1 then
            for note in notes do
                sb.AppendLine note |> ignore

        if not failedProjects.IsEmpty then
            for fp in failedProjects do
                sb.AppendLine($"project-load-failed %s{relPath fp.Project}: %s{LoadFailure.summarize fp.Reason}") |> ignore

        sb.Append(CheckSummary.line errors warnings checkedProjectsCount fileCount elapsedMs declChecks fileChecks failedProjects.Length)
        |> ignore

        { Text = sb.ToString()
          Errors = errors
          Warnings = warnings
          CheckedProjects = checkedProjectsCount
          FailedProjects = failedProjects.Length }

    /// Whether the analysis has its first graphs and no job under way. Waits for the jobs at most 30 s, but not while a
    /// project has no graph and the service has work: that is the first walk. A project that still has no graph once the
    /// service has none (each of its files has an error, or it has no file) holds back no other.
    let awaitAnalysis (s: ReactiveService) (ct: CancellationToken) : Task<AnalysisState> =
        task {
            // The posts made before this (QueueAll, Changed) have offered their files or started their waits once it runs
            try
                do! host.Read ignore
            with _ ->
                ()

            let struct (built, total) = RanvierAgent.firstGraphs s workspace

            if built < total && s.Busy then
                return AnalysisState.FirstWalk(built, total)
            else
                use delayCts = CancellationTokenSource.CreateLinkedTokenSource ct
                let idle = s.Idle()
                let delay = Task.Delay(TimeSpan.FromSeconds 30., delayCts.Token)
                let! winner = Task.WhenAny(idle, delay)
                let ready = obj.ReferenceEquals(winner, idle) && idle.IsCompletedSuccessfully
                delayCts.Cancel()
                return (if ready then AnalysisState.Ready else AnalysisState.StillRunning)
        }

    /// The hazard rows and notes for the reported projects. `oneFile` limits the hazards to that file.
    let ranvierReport (reports: (ProjectGraph * FSharpDiagnostic[]) list) (oneFile: string option) (ct: CancellationToken) : Task<HazardLine list * string list> =
        task {
            match Volatile.Read &service with
            | Some s when reports |> List.exists (fun (g, _) -> RanvierReference.ofGraph g) ->
                match! awaitAnalysis s ct with
                | AnalysisState.FirstWalk(built, total) ->
                    return [], [ $"ranvier: the first analysis is under way (%d{built} of %d{total} projects built); hazards are not shown yet" ]
                | AnalysisState.StillRunning -> return [], [ "ranvier: the analysis is still running after 30 s; hazards are not shown" ]
                | AnalysisState.Ready ->
                    let analysed = reports |> List.filter (fun (g, _) -> RanvierReference.ofGraph g)
                    let hasErrors (diags: FSharpDiagnostic[]) = diags |> Array.exists (fun d -> d.Severity = FSharpDiagnosticSeverity.Error)

                    let hazards =
                        [ for g, diags in analysed do
                              if not (hasErrors diags) then
                                  yield! RanvierAgent.hazards s g ]

                    let hazards =
                        match oneFile with
                        | Some f -> hazards |> List.filter (fun h -> String.Equals(Path.GetFullPath h.Path, f, StringComparison.OrdinalIgnoreCase))
                        | None -> hazards

                    let notes =
                        [ for g, diags in analysed do
                              if hasErrors diags then
                                  yield $"ranvier: %s{Path.GetFileNameWithoutExtension g.Spec.ProjectFile} has errors; its hazards are shown once they are fixed" ]
                        |> List.distinct

                    return RanvierAgent.distinct hazards, notes
            | _ -> return [], []
        }

    let totals () =
        let graphs = workspace.Projects
        let mutable declChecked = 0L
        let mutable adopted = 0L
        let mutable fileChecked = 0L
        let mutable shifted = 0L
        let mutable totalFiles = 0

        for g in graphs do
            declChecked <- declChecked + g.CheckedCount
            adopted <- adopted + g.AdoptedChecks
            fileChecked <- fileChecked + g.FileLevelChecks
            shifted <- shifted + g.ShiftedRows
            totalFiles <- totalFiles + g.FilesOf.Length

        struct (graphs.Length, totalFiles, declChecked, adopted, fileChecked, shifted)

    let formatLocationLine (cache: Dictionary<string, string[]>) (label: string) (r: range) =
        let rp = relPath r.FileName
        let snip = snippetAt cache r.FileName r.StartLine

        if String.IsNullOrEmpty snip then
            $"%s{label}: %s{rp}:%d{r.StartLine}:%d{r.StartColumn + 1}"
        else
            $"%s{label}: %s{rp}:%d{r.StartLine}:%d{r.StartColumn + 1} | %s{snip}"

    let parseHoverMarkdown (md: string) : string * string option =
        let normalized = md.Replace("\r\n", "\n")
        let trimmed = normalized.Trim()

        if trimmed.StartsWith("```fsharp\n", StringComparison.Ordinal) then
            let closeIdx = trimmed.IndexOf("\n```", 10, StringComparison.Ordinal)

            if closeIdx >= 0 then
                let sigText = trimmed.Substring(10, closeIdx - 10).Trim()
                let rest = trimmed.Substring(closeIdx + 4).Trim()
                let doc = if String.IsNullOrWhiteSpace rest then None else Some(singleLineMessage rest)
                sigText, doc
            else
                trimmed, None
        else
            trimmed, None

    let emitDocSym (relFile: string) (qTrim: string) (cap: int) (sb: StringBuilder) =
        let mutable count = 0

        let rec loop (depth: int) (sym: DocumentSymbol) =
            if count < cap then
                let matches =
                    String.IsNullOrEmpty qTrim
                    || sym.Name.IndexOf(qTrim, StringComparison.OrdinalIgnoreCase) >= 0

                let childMatches =
                    match sym.Children with
                    | Some children -> children.Length > 0
                    | None -> false

                if matches then
                    let indent = String(' ', depth * 2)
                    let l1 = int sym.SelectionRange.Start.Line + 1
                    let c1 = int sym.SelectionRange.Start.Character + 1
                    let endL = int sym.Range.End.Line + 1
                    sb.AppendLine($"%s{indent}%A{sym.Kind} %s{sym.Name} (%s{relFile}:%d{l1}:%d{c1}-%d{endL})") |> ignore
                    count <- count + 1

                if matches || childMatches then
                    match sym.Children with
                    | Some children ->
                        for ch in children do
                            loop (depth + 1) ch
                    | None -> ()

        loop, (fun () -> count)

    /// Writes the edits to disk (keeping a UTF-8 BOM the file had), re-syncs the touched files and re-checks every project they affect.
    /// Returns the number of compiler errors after the check and the first ten of them as report lines.
    /// `expected` holds the text each listed file had when the edits were computed; when a file on disk differs, nothing is written and the
    /// result is an error (empty means no guard).
    let applyEditsToDisk (expected: Map<string, string>) (editsByFile: Map<string, TextEdit list>) : Task<Result<int * string list, string>> =
        task {
            beforeWrite ()

            let changedOnDisk =
                editsByFile
                |> Map.toList
                |> List.tryPick (fun (filePath, _) ->
                    expected
                    |> Map.toSeq
                    |> Seq.tryFind (fun (k, _) -> String.Equals(Path.GetFullPath k, Path.GetFullPath filePath, StringComparison.OrdinalIgnoreCase))
                    |> Option.bind (fun (_, text) -> if File.ReadAllText filePath <> text then Some filePath else None))

            match changedOnDisk with
            | Some filePath -> return Error $"%s{relPath filePath} changed on disk while rfs was working; run the command again"
            | None ->
                let touchedPaths = ResizeArray<string>()

                for KeyValue(filePath, edits) in editsByFile do
                    let sortedDesc =
                        edits
                        |> List.sortByDescending (fun e -> int e.Range.Start.Line, int e.Range.Start.Character)

                    let origText = File.ReadAllText filePath
                    let updated =
                        sortedDesc
                        |> List.fold
                            (fun acc e ->
                                let rfsEdit: Rfs.Lsp.Edit =
                                    { Range =
                                        { Start = { Line = int e.Range.Start.Line; Character = int e.Range.Start.Character }
                                          End = { Line = int e.Range.End.Line; Character = int e.Range.End.Character } }
                                      Text = e.NewText }

                                Document.apply acc rfsEdit)
                            origText

                    // Preserve BOM presence if original file had UTF-8 BOM; otherwise write UTF-8 without BOM
                    let rawBytes = File.ReadAllBytes filePath
                    let hasBom = rawBytes.Length >= 3 && rawBytes[0] = 0xEFuy && rawBytes[1] = 0xBBuy && rawBytes[2] = 0xBFuy
                    File.WriteAllText(filePath, updated, UTF8Encoding(hasBom))
                    touchedPaths.Add filePath

                do! syncDiskCoreAsync (List.ofSeq touchedPaths)
                let affectedGraphs =
                    touchedPaths
                    |> Seq.collect (fun p ->
                        match workspace.OwnersOf p with
                        | [] -> []
                        | owners -> owners @ (owners |> List.collect workspace.ReferencingProjects))
                    |> Seq.distinct
                    |> List.ofSeq

                let! dicts = Task.WhenAll(affectedGraphs |> List.map (fun tg -> tg.AllDiagnostics()))
                let errs =
                    dicts
                    |> Array.collect (fun d -> d.Values |> Array.concat)
                    |> Array.filter (fun d -> d.Severity = FSharpDiagnosticSeverity.Error)

                let lines =
                    errs
                    |> Array.truncate 10
                    |> Array.map (fun d -> $"%s{relPath d.FileName}:%d{d.StartLine}:%d{d.StartColumn + 1} error %s{diagCode d}: %s{singleLineMessage d.Message}")
                    |> List.ofArray

                return Ok(errs.Length, lines)
        }

    member _.WorkspaceRoot = workspaceRoot
    member _.RanvierMode: RanvierMode = mode
    member internal _.Ranvier: ReactiveService option = Volatile.Read &service
    member internal _.GraphStamp: int = Volatile.Read &graphStamp

    /// Replaces Fantomas in `format` (tests).
    member internal _.UseFormatRunner(runner: Formatting.FormattingRunner option) : unit = formatRunner <- runner

    /// Sets how long `format` waits for the formatter (tests).
    member internal _.SetFormatTimeout(timeout: TimeSpan) : unit = formatTimeout <- timeout

    /// Sets a step that runs after the edits are computed and before they are written (tests).
    member internal _.SetBeforeWrite(step: unit -> unit) : unit = beforeWrite <- step

    /// The gate the analysis's walks wait on: kept for a service that starts later
    member internal _.HoldWalks(walkGate: ManualResetEventSlim) : unit =
        heldWalks <- walkGate

        match Volatile.Read &service with
        | Some s -> s.HoldWalks walkGate
        | None -> ()

    member internal _.FirstGraphs: struct (int * int) =
        match Volatile.Read &service with
        | Some s -> RanvierAgent.firstGraphs s workspace
        | None -> struct (0, 0)
    member _.ColdLoadMs = coldLoadMs

    /// Counters for `rfs tui`, read without loading or rescanning the workspace. While a request holds the engine,
    /// only the process figures are returned and `busy` is true, so asking never queues work behind a check.
    member _.MonitorJson(daemonPid: int) : JsonObject =
        let o = JsonObject()
        use self = Process.GetCurrentProcess()
        o["daemonPid"] <- JsonValue.Create daemonPid
        o["workspaceRoot"] <- JsonValue.Create workspaceRoot
        o["uptimeSeconds"] <- JsonValue.Create(Math.Round((DateTime.UtcNow - startUtc).TotalSeconds, 1))
        o["workingSetMb"] <- JsonValue.Create(Math.Round(float self.WorkingSet64 / (1024.0 * 1024.0), 1))

        if gate.Wait 0 then
            try
                let struct (projCount, fileCount, _, _, _, _) = totals ()
                o["busy"] <- JsonValue.Create false
                o["loaded"] <- JsonValue.Create loaded
                o["coldLoadMs"] <- JsonValue.Create coldLoadMs
                o["loadedProjects"] <- JsonValue.Create projCount
                o["failedProjects"] <- JsonValue.Create failedProjects.Length
                o["sourceFiles"] <- JsonValue.Create fileCount
            finally
                gate.Release() |> ignore
        else
            o["busy"] <- JsonValue.Create true

        o

    member _.EnsureLoadedAsync() : Task =
        withLock (fun () -> loadCoreAsync false)

    member _.StatusJson(reloadFirst: bool, daemonPid: int) : Task<JsonObject> =
        withLock (fun () ->
            task {
                if reloadFirst then
                    do! loadCoreAsync true
                elif not loaded then
                    do! loadCoreAsync false
                else
                    do! syncDiskCoreAsync []

                let struct (projCount, fileCount, declChecked, adopted, fileChecked, shifted) = totals ()
                use self = Process.GetCurrentProcess()
                let workingSetMb = Math.Round(float self.WorkingSet64 / (1024.0 * 1024.0), 1)
                let uptimeSec = Math.Round((DateTime.UtcNow - startUtc).TotalSeconds, 1)

                let projNames = JsonArray()

                for g in workspace.Projects do
                    projNames.Add(JsonValue.Create(relPath g.Spec.ProjectFile))

                let failedArr = JsonArray()

                for fp in failedProjects do
                    let fo = JsonObject()
                    fo["project"] <- JsonValue.Create(relPath fp.Project)
                    fo["reason"] <- JsonValue.Create fp.Reason
                    failedArr.Add fo

                let promotedCount =
                    workspace.Projects
                    |> List.sumBy (fun g ->
                        match promotedByGraph.TryGetValue g with
                        | true, d -> d.Count
                        | _ -> 0)

                let o = JsonObject()
                o["workspaceRoot"] <- JsonValue.Create workspaceRoot
                o["workspaceId"] <- JsonValue.Create(WorkspaceRoot.workspaceId workspaceRoot)
                o["daemonPid"] <- JsonValue.Create daemonPid
                o["uptimeSeconds"] <- JsonValue.Create uptimeSec
                o["workingSetMb"] <- JsonValue.Create workingSetMb
                o["coldLoadMs"] <- JsonValue.Create coldLoadMs
                o["loadedProjects"] <- JsonValue.Create projCount
                o["projects"] <- projNames
                o["failedProjects"] <- failedArr
                o["sourceFiles"] <- JsonValue.Create fileCount
                o["promotedFiles"] <- JsonValue.Create promotedCount
                o["declCheckedCount"] <- JsonValue.Create declChecked
                o["adoptedChecks"] <- JsonValue.Create adopted
                o["fileLevelChecks"] <- JsonValue.Create fileChecked
                o["shiftedRows"] <- JsonValue.Create shifted

                let ranvierObj = JsonObject()
                ranvierObj["mode"] <- JsonValue.Create(RanvierMode.name mode)

                match Volatile.Read &service with
                | Some s ->
                    let struct (_, _, cacheHits, files) = RanvierCommands.counts s workspace
                    let status = RanvierCommands.statusJson s workspace (Volatile.Read &graphStamp)
                    ranvierObj["analysed"] <- JsonValue.Create true
                    ranvierObj["stamp"] <- JsonValue.Create(Volatile.Read &graphStamp)
                    ranvierObj["projects"] <- status["projects"].DeepClone()
                    ranvierObj["cacheHits"] <- JsonValue.Create cacheHits
                    ranvierObj["files"] <- JsonValue.Create files
                | None -> ranvierObj["analysed"] <- JsonValue.Create false

                o["ranvier"] <- ranvierObj
                return o
            })

    member this.StatusText(reloadFirst: bool, daemonPid: int) : Task<string> =
        task {
            let! o = this.StatusJson(reloadFirst, daemonPid)
            let wsId = o["workspaceId"].GetValue<string>()
            let uptime = o["uptimeSeconds"].GetValue<float>()
            let rss = o["workingSetMb"].GetValue<float>()
            let loadedProjs = o["loadedProjects"].GetValue<int>()
            let srcFiles = o["sourceFiles"].GetValue<int>()
            let promoted = o["promotedFiles"].GetValue<int>()
            let declCnt = o["declCheckedCount"].GetValue<int64>()
            let adoptedCnt = o["adoptedChecks"].GetValue<int64>()
            let fileCnt = o["fileLevelChecks"].GetValue<int64>()
            let shiftedCnt = o["shiftedRows"].GetValue<int64>()
            let sb = StringBuilder()
            sb.AppendLine($"workspace: %s{workspaceRoot} (id=%s{wsId})") |> ignore
            sb.AppendLine($"daemon: pid=%d{daemonPid}, uptime=%.1f{uptime}s, rss=%.1f{rss}MB, coldLoadMs=%d{coldLoadMs}") |> ignore
            sb.AppendLine($"projects: %d{loadedProjs} loaded, %d{failedProjects.Length} failed, %d{srcFiles} files (%d{promoted} promoted)") |> ignore
            let ranvierLine =
                let r = o["ranvier"].AsObject()
                let modeName = r["mode"].GetValue<string>()

                if modeName = "off" then
                    "ranvier: off (RFS_RANVIER=off)"
                elif not (r["analysed"].GetValue<bool>()) then
                    $"ranvier: %s{modeName}; no loaded project references Ranvier"
                else
                    let analysed = r["projects"].AsArray().Count
                    let built = r["projects"].AsArray() |> Seq.filter (fun p -> p["built"].GetValue<bool>()) |> Seq.length
                    let head = $"ranvier: %s{modeName}; %d{analysed} projects analysed (%d{built} built)"

                    let hits = r["cacheHits"].GetValue<int>()
                    let files = r["files"].GetValue<int>()

                    if modeName = "nocache" then
                        head
                    else
                        $"%s{head}; %d{hits} of %d{files} files from the cache"

            sb.AppendLine ranvierLine |> ignore
            sb.Append($"incremental: declChecks=%d{declCnt}, adopted=%d{adoptedCnt}, fileChecks=%d{fileCnt}, shifted=%d{shiftedCnt}") |> ignore

            if not failedProjects.IsEmpty then
                sb.AppendLine() |> ignore
                for fp in failedProjects do
                    sb.AppendLine($"failed %s{relPath fp.Project}: %s{LoadFailure.summarize fp.Reason}") |> ignore

                sb.Append("full load log: rfs status --json (failedProjects[].reason)") |> ignore

            return sb.ToString()
        }

    /// The text of `CheckDetailedAsync`.
    member this.CheckAsync(fileOpt: string option, projectOpt: string option, severity: string, downstream: bool, ct: CancellationToken, ?ranvier: bool) : Task<Result<string, string>> =
        task {
            let! outcome = this.CheckDetailedAsync(fileOpt, projectOpt, severity, downstream, ct, ?ranvier = ranvier)
            return outcome |> Result.map (fun o -> o.Text)
        }

    /// Diagnostics of a file, a project or the workspace. `Error` when the target cannot be checked at all: an unknown
    /// file or project, or a workspace without projects.
    member _.CheckDetailedAsync(fileOpt: string option, projectOpt: string option, severity: string, downstream: bool, ct: CancellationToken, ?ranvier: bool) : Task<Result<CheckOutcome, string>> =
        let filesIn (graphs: ProjectGraph list) = graphs |> List.sumBy (fun g -> g.FilesOf.Length)
        let withRanvier = defaultArg ranvier true

        let diagnosticsOf (targets: ProjectGraph list) =
            task {
                let! dicts = Task.WhenAll(targets |> List.map (fun tg -> tg.AllDiagnostics()))
                return List.zip targets (dicts |> Array.map (fun d -> d.Values |> Array.concat) |> List.ofArray)
            }

        withLock (fun () ->
            task {
                let targetPathOpt = fileOpt |> Option.map resolveInputPath
                let focus = match targetPathOpt with Some p -> [ p ] | None -> []
                do! syncDiskCoreAsync focus

                let sw = Stopwatch.StartNew()
                let struct (_, _, declBefore, _, fileBefore, _) = totals ()
                let maxSev = lspSeverityOf severity

                // The one tail of every branch: the reports, the single file when one is reported alone, and the counts of the summary
                let finish (reports: (ProjectGraph * FSharpDiagnostic[]) list) (oneFile: string option) (projects: int) (files: int) =
                    task {
                        let! hazards, notes =
                            if withRanvier then ranvierReport reports oneFile ct else Task.FromResult(([], []))

                        sw.Stop()
                        let struct (_, _, declAfter, _, fileAfter, _) = totals ()
                        let all = reports |> List.collect (fun (_, d) -> List.ofArray d)
                        return Ok(formatDiagnostics all hazards notes maxSev projects files sw.ElapsedMilliseconds (declAfter - declBefore) (fileAfter - fileBefore))
                    }

                match targetPathOpt, projectOpt with
                | Some fullPath, _ ->
                    if not (File.Exists fullPath) then
                        return Error $"File not found: %s{relPath fullPath}"
                    else
                        match workspace.OwnersOf fullPath with
                        | [] ->
                            if fullPath.EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase) then
                                match workspace.Projects |> List.tryFind (fun g -> String.Equals(Path.GetFullPath g.Spec.ProjectFile, fullPath, StringComparison.OrdinalIgnoreCase)) with
                                | None -> return Error $"Project is not loaded: %s{relPath fullPath}"
                                | Some g ->
                                    let targets =
                                        if downstream then g :: workspace.ReferencingProjects g else [ g ]
                                        |> List.distinct

                                    let! reports = diagnosticsOf targets
                                    return! finish reports None targets.Length (filesIn targets)
                            else
                                return Error $"File does not belong to any loaded F# project: %s{relPath fullPath}"
                        | owners ->
                            if not downstream && owners.Length = 1 then
                                let g = owners.Head
                                let! fileDiags = g.Diagnostics fullPath
                                return! finish [ g, fileDiags ] (Some fullPath) 1 1
                            else
                                let related =
                                    if downstream then
                                        owners @ (owners |> List.collect workspace.ReferencingProjects)
                                    else
                                        owners
                                    |> List.distinct

                                let! reports = diagnosticsOf related
                                return! finish reports None related.Length (filesIn related)

                | None, Some projQuery ->
                    let resolvedProj = resolveInputPath projQuery

                    let matched =
                        workspace.Projects
                        |> List.tryFind (fun g ->
                            String.Equals(Path.GetFullPath g.Spec.ProjectFile, resolvedProj, StringComparison.OrdinalIgnoreCase)
                            || String.Equals(Path.GetFileNameWithoutExtension g.Spec.ProjectFile, projQuery, StringComparison.OrdinalIgnoreCase)
                            || String.Equals(Path.GetFileName g.Spec.ProjectFile, projQuery, StringComparison.OrdinalIgnoreCase))

                    match matched with
                    | None -> return Error $"Project not found among loaded projects: %s{projQuery}"
                    | Some g ->
                        let targets = if downstream then g :: workspace.ReferencingProjects g else [ g ]
                        let targets = List.distinct targets
                        let! reports = diagnosticsOf targets
                        return! finish reports None targets.Length (filesIn targets)

                | None, None ->
                    let graphs = workspace.Projects

                    if graphs.IsEmpty && failedProjects.IsEmpty then
                        return Error $"No F# project was found under %s{workspaceRoot}. Pass --workspace <dir>, or name the projects in RFS_PROJECTS."
                    else
                        let! reports = diagnosticsOf graphs
                        return! finish reports None graphs.Length (filesIn graphs)
            })

    /// The answer to a Ranvier query. Syncs first, with the file of the query as the focus, then waits as `check` does
    /// for the analysis; an answer made while it is behind starts with a note saying so.
    member this.RanvierAsync(query: RanvierQuery, ct: CancellationToken) : Task<Result<string, string>> =
        let focusOf (scope: RanvierScope) =
            match scope with
            | RanvierScope.File f -> [ resolveInputPath f ]
            | _ -> []

        let focus =
            match query with
            | RanvierQuery.At(f, _, _) -> [ resolveInputPath f ]
            | RanvierQuery.Graph(scope, _)
            | RanvierQuery.Find(_, scope)
            | RanvierQuery.Hazards(scope, _, _) -> focusOf scope
            | RanvierQuery.Status -> []

        withLock (fun () ->
            task {
                do! syncDiskCoreAsync focus

                match Volatile.Read &service with
                | _ when mode = RanvierMode.Off -> return Ok "ranvier: off (RFS_RANVIER=off); nothing to show"
                | None -> return Ok "ranvier: no loaded project references Ranvier; nothing to show"
                | Some s ->
                    let! state = awaitAnalysis s ct

                    let behind =
                        match state with
                        | AnalysisState.Ready -> None
                        | AnalysisState.FirstWalk(built, total) ->
                            Some $"ranvier: the graph may be behind (the first analysis is under way (%d{built} of %d{total} projects built))\n"
                        | AnalysisState.StillRunning -> Some "ranvier: the graph may be behind (the analysis is still running after 30 s)\n"

                    let root = workspaceRoot
                    let stamp = Volatile.Read &graphStamp

                    return
                        RanvierCommands.answer s workspace root stamp query
                        |> Result.map (fun text -> (defaultArg behind "") + text)
            })

    member _.SymbolAsync(rawFile: string, line1Based: int, col1BasedOpt: int option, symbolOpt: string option, ct: CancellationToken) : Task<Result<string, string>> =
        withLock (fun () ->
            task {
                let fullPath = resolveInputPath rawFile

                if not (File.Exists fullPath) then
                    return Error $"File not found: %s{relPath fullPath}"
                else
                    do! syncDiskCoreAsync [ fullPath ]

                    match pickGraphFor fullPath with
                    | None -> return Error $"File is not in any loaded F# project: %s{relPath fullPath}"
                    | Some graph ->
                        let text = File.ReadAllText fullPath

                        match PositionResolver.resolve text line1Based col1BasedOpt symbolOpt with
                        | Error e -> return Error e
                        | Ok resolved ->
                            let! hoverOpt = Hover.at workspace.OwnersOf graph fullPath resolved.Line0 resolved.Char0 ct
                            let! defOpt = Definition.at workspace.OwnersOf graph fullPath resolved.Line0 resolved.Char0 ct
                            let! typeDefOpt = TypeDefinition.at workspace.OwnersOf graph fullPath resolved.Line0 resolved.Char0 ct
                            let! implRes = Implementation.find scope graph fullPath resolved.Line0 resolved.Char0 ct

                            let cache = Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
                            let sb = StringBuilder()
                            let qualName = String.Join(".", resolved.Names)
                            sb.AppendLine($"symbol: %s{qualName} (%s{relPath fullPath}:%d{resolved.Line1}:%d{resolved.Col1})") |> ignore

                            match hoverOpt with
                            | Some md ->
                                let sigText, docOpt = parseHoverMarkdown md
                                sb.AppendLine($"type: %s{singleLineMessage sigText}") |> ignore

                                match docOpt with
                                | Some doc -> sb.AppendLine($"doc: %s{doc}") |> ignore
                                | None -> ()
                            | None ->
                                sb.AppendLine("type: (no type tooltip at position)") |> ignore

                            match defOpt with
                            | Some d -> sb.AppendLine(formatLocationLine cache "def" d) |> ignore
                            | None -> ()

                            match typeDefOpt with
                            | Some td ->
                                let sameAsDef =
                                    match defOpt with
                                    | Some d ->
                                        String.Equals(Path.GetFullPath d.FileName, Path.GetFullPath td.FileName, StringComparison.OrdinalIgnoreCase)
                                        && d.StartLine = td.StartLine
                                        && d.StartColumn = td.StartColumn
                                    | None -> false

                                if not sameAsDef then
                                    sb.AppendLine(formatLocationLine cache "typedef" td) |> ignore
                            | None -> ()

                            match implRes with
                            | Ok impls when impls.Length > 0 ->
                                sb.AppendLine($"impls (%d{impls.Length}):") |> ignore

                                for i in 0 .. min (impls.Length - 1) 9 do
                                    sb.AppendLine("  " + formatLocationLine cache "impl" impls[i]) |> ignore

                                if impls.Length > 10 then
                                    sb.AppendLine($"  ... (+%d{impls.Length - 10} more)") |> ignore
                            | _ -> ()

                            return Ok(sb.ToString().TrimEnd())
            })

    member _.ReferencesAsync
        (rawFile: string, line1Based: int, col1BasedOpt: int option, symbolOpt: string option, mode: string, maxResults: int, ct: CancellationToken)
        : Task<Result<string, string>> =
        withLock (fun () ->
            task {
                let fullPath = resolveInputPath rawFile

                if not (File.Exists fullPath) then
                    return Error $"File not found: %s{relPath fullPath}"
                else
                    do! syncDiskCoreAsync [ fullPath ]

                    match pickGraphFor fullPath with
                    | None -> return Error $"File is not in any loaded F# project: %s{relPath fullPath}"
                    | Some graph ->
                        let text = File.ReadAllText fullPath

                        match PositionResolver.resolve text line1Based col1BasedOpt symbolOpt with
                        | Error e -> return Error e
                        | Ok resolved ->
                            let sw = Stopwatch.StartNew()
                            let cache = Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
                            let sb = StringBuilder()
                            let modeNorm = mode.Trim().ToLowerInvariant()
                            let cap = if maxResults <= 0 then 100 else min maxResults 500

                            if modeNorm = "supertypes" || modeNorm = "subtypes" then
                                let! preparedOpt = TypeHierarchy.prepare scope graph fullPath resolved.Line0 resolved.Char0 ct

                                match preparedOpt with
                                | None
                                | Some [||] ->
                                    let symName = String.Join(".", resolved.Names)
                                    return Error $"Symbol '%s{symName}' is not a type, so it has no type hierarchy."
                                | Some items ->
                                    let maxDepth = 5
                                    let seen = HashSet<string>()
                                    let shown = ref 0
                                    let omitted = ref 0

                                    let describe (it: TypeHierarchyItem) =
                                        let p = Paths.ofUri it.Uri
                                        $"%A{it.Kind} %s{it.Name} (%s{relPath p}:%d{int it.SelectionRange.Start.Line + 1}:%d{int it.SelectionRange.Start.Character + 1})"

                                    let keyOf (it: TypeHierarchyItem) =
                                        $"%s{it.Uri}|%d{it.SelectionRange.Start.Line}|%d{it.SelectionRange.Start.Character}"

                                    let rec walk (it: TypeHierarchyItem) (depth: int) : Task<unit> =
                                        task {
                                            if seen.Add(keyOf it) then
                                                if shown.Value < cap then
                                                    sb.AppendLine(String(' ', depth * 2) + describe it) |> ignore
                                                    shown.Value <- shown.Value + 1
                                                else
                                                    omitted.Value <- omitted.Value + 1

                                                if depth < maxDepth then
                                                    let! next =
                                                        if modeNorm = "supertypes" then
                                                            TypeHierarchy.supertypes scope graph it ct
                                                        else
                                                            TypeHierarchy.subtypes scope graph it ct

                                                    for child in defaultArg next [||] do
                                                        do! walk child (depth + 1)
                                        }

                                    do! walk items[0] 0
                                    sw.Stop()

                                    if omitted.Value > 0 then
                                        sb.AppendLine($"... (+%d{omitted.Value} more)") |> ignore

                                    let found = shown.Value + omitted.Value - 1
                                    let noun = if found = 1 then modeNorm.TrimEnd 's' else modeNorm
                                    sb.Append($"%d{found} %s{noun} of %s{items[0].Name}, up to %d{maxDepth} level(s) (%d{sw.ElapsedMilliseconds}ms)") |> ignore
                                    return Ok(sb.ToString())
                            elif modeNorm = "incoming" || modeNorm = "outgoing" then
                                let! preparedOpt = CallHierarchy.prepare scope graph fullPath resolved.Line0 resolved.Char0 ct

                                match preparedOpt with
                                | None
                                | Some [||] ->
                                    let symName = String.Join(".", resolved.Names)
                                    return Error $"Symbol '%s{symName}' is not callable for call hierarchy."
                                | Some items ->
                                    let target = items[0]

                                    if modeNorm = "incoming" then
                                        let! incomingOpt = CallHierarchy.incoming scope graph target ct
                                        sw.Stop()

                                        match incomingOpt with
                                        | None -> return Error "Call hierarchy moved while reading workspace."
                                        | Some calls ->
                                            let limited = calls |> Array.truncate cap

                                            for c in limited do
                                                let callerPath = Paths.ofUri c.From.Uri
                                                let l1 = int c.From.SelectionRange.Start.Line + 1
                                                let c1 = int c.From.SelectionRange.Start.Character + 1
                                                let site =
                                                    c.FromRanges
                                                    |> Array.tryHead
                                                    |> Option.map (fun fr -> $"{int fr.Start.Line + 1}:{int fr.Start.Character + 1}")
                                                    |> Option.defaultValue $"{l1}:{c1}"
                                                sb.AppendLine($"%s{relPath callerPath}:%s{site} [caller:%s{c.From.Name}] %s{snippetAt cache callerPath l1}") |> ignore

                                            if calls.Length > cap then
                                                sb.AppendLine($"... (+%d{calls.Length - cap} more callers)") |> ignore

                                            sb.Append($"%d{calls.Length} incoming caller(s) to %s{target.Name} (%d{sw.ElapsedMilliseconds}ms)") |> ignore
                                            return Ok(sb.ToString())
                                    else
                                        let! outgoingOpt = CallHierarchy.outgoing scope graph target ct
                                        sw.Stop()

                                        match outgoingOpt with
                                        | None -> return Error "Call hierarchy moved while reading workspace."
                                        | Some calls ->
                                            let limited = calls |> Array.truncate cap

                                            for c in limited do
                                                let calleePath = Paths.ofUri c.To.Uri
                                                let l1 = int c.To.SelectionRange.Start.Line + 1
                                                let c1 = int c.To.SelectionRange.Start.Character + 1
                                                let site =
                                                    c.FromRanges
                                                    |> Array.tryHead
                                                    |> Option.map (fun fr -> $"{int fr.Start.Line + 1}:{int fr.Start.Character + 1}")
                                                    |> Option.defaultValue $"{l1}:{c1}"
                                                sb.AppendLine($"%s{relPath fullPath}:%s{site} -> %s{c.To.Name} (%s{relPath calleePath}:%d{l1}:%d{c1})") |> ignore

                                            if calls.Length > cap then
                                                sb.AppendLine($"... (+%d{calls.Length - cap} more callees)") |> ignore

                                            sb.Append($"%d{calls.Length} outgoing call(s) from %s{target.Name} (%d{sw.ElapsedMilliseconds}ms)") |> ignore
                                            return Ok(sb.ToString())
                            else
                                let includeDef = modeNorm <> "uses"

                                match! retryOnMoved ct (fun () -> References.find scope graph fullPath resolved.Line0 resolved.Char0 ct) with
                                | References.Answer.Moved -> return Error "Workspace files changed concurrently; please retry."
                                | References.Answer.Found uses ->
                                    sw.Stop()

                                    let filtered =
                                        uses
                                        |> List.filter (fun (struct (_, isDef)) -> includeDef || not isDef)
                                        |> List.sortBy (fun (struct (r, _)) -> relPath r.FileName, r.StartLine, r.StartColumn)

                                    let defCount = uses |> List.filter (fun (struct (_, d)) -> d) |> List.length
                                    let useCount = uses.Length - defCount
                                    let fileCount = uses |> List.map (fun (struct (r, _)) -> Path.GetFullPath r.FileName) |> List.distinct |> List.length
                                    let shown = filtered |> List.truncate cap

                                    for struct (r, isDef) in shown do
                                        let tag = if isDef then "def" else "use"
                                        let snip = snippetAt cache r.FileName r.StartLine
                                        sb.AppendLine($"%s{relPath r.FileName}:%d{r.StartLine}:%d{r.StartColumn + 1} [%s{tag}] %s{snip}") |> ignore

                                    if filtered.Length > cap then
                                        sb.AppendLine($"... (+%d{filtered.Length - cap} more)") |> ignore

                                    sb.Append($"%d{uses.Length} references (%d{defCount} def, %d{useCount} uses) across %d{fileCount} file(s) (%d{sw.ElapsedMilliseconds}ms)") |> ignore
                                    return Ok(sb.ToString())
            })

    member _.SearchAsync(queryOpt: string option, fileOpt: string option, maxResults: int, ct: CancellationToken) : Task<Result<string, string>> =
        withLock (fun () ->
            task {
                let cap = if maxResults <= 0 then 50 else min maxResults 500
                let query = queryOpt |> Option.defaultValue ""

                match fileOpt with
                | Some rawFile when not (String.IsNullOrWhiteSpace rawFile) ->
                    let fullPath = resolveInputPath rawFile

                    if not (File.Exists fullPath) then
                        return Error $"File not found: %s{relPath fullPath}"
                    else
                        do! syncDiskCoreAsync [ fullPath ]

                        match pickGraphFor fullPath with
                        | None -> return Error $"File is not in any loaded F# project: %s{relPath fullPath}"
                        | Some graph ->
                            let! docSyms = DocumentSymbols.hierarchical graph fullPath ct
                            let sb = StringBuilder()
                            let qTrim = query.Trim()
                            let relFile = relPath fullPath
                            let emitSym, getCount = emitDocSym relFile qTrim cap sb

                            match docSyms with
                            | Some(U2.C2 syms) ->
                                for s in syms do
                                    emitSym 0 s
                            | Some(U2.C1 infos) ->
                                for info in infos do
                                    if getCount () < cap then
                                        let l1 = int info.Location.Range.Start.Line + 1
                                        let c1 = int info.Location.Range.Start.Character + 1
                                        sb.AppendLine($"%A{info.Kind} %s{info.Name} (%s{relFile}:%d{l1}:%d{c1})") |> ignore
                            | None -> ()

                            if getCount () = 0 && sb.Length = 0 then
                                sb.Append($"No symbols found in %s{relFile}.") |> ignore

                            return Ok(sb.ToString().TrimEnd())

                | _ ->
                    do! syncDiskCoreAsync []
                    let! res = WorkspaceSymbols.search host workspace.ProjectsNow workspace.LoadingNow workspace.FilesNow query ct
                    let sb = StringBuilder()

                    match res with
                    | Some(U2.C2 syms) ->
                        let limited = syms |> Array.truncate cap

                        for sym in limited do
                            let pathStr, l1, c1 =
                                match sym.Location with
                                | U2.C1 loc ->
                                    relPath (Paths.ofUri loc.Uri),
                                    int loc.Range.Start.Line + 1,
                                    int loc.Range.Start.Character + 1
                                | U2.C2 docLoc ->
                                    relPath (Paths.ofUri docLoc.Uri), 1, 1

                            let containerPrefix =
                                match sym.ContainerName with
                                | Some c when not (String.IsNullOrWhiteSpace c) -> c + "."
                                | _ -> ""

                            sb.AppendLine($"%s{pathStr}:%d{l1}:%d{c1} %A{sym.Kind} %s{containerPrefix}%s{sym.Name}") |> ignore

                        if syms.Length > cap then
                            sb.AppendLine($"... (+%d{syms.Length - cap} more matches)") |> ignore

                        sb.Append($"%d{syms.Length} workspace symbol match(es)") |> ignore
                        return Ok(sb.ToString())
                    | Some(U2.C1 infos) ->
                        let limited = infos |> Array.truncate cap

                        for sym in limited do
                            let p = relPath (Paths.ofUri sym.Location.Uri)
                            let l1 = int sym.Location.Range.Start.Line + 1
                            let c1 = int sym.Location.Range.Start.Character + 1
                            sb.AppendLine($"%s{p}:%d{l1}:%d{c1} %A{sym.Kind} %s{sym.Name}") |> ignore

                        sb.Append($"%d{infos.Length} workspace symbol match(es)") |> ignore
                        return Ok(sb.ToString())
                    | None -> return Ok "0 workspace symbol match(es)"
            })

    member _.RenameAsync
        (rawFile: string, line1Based: int, newName: string, col1BasedOpt: int option, symbolOpt: string option, applyEdits: bool, ct: CancellationToken)
        : Task<Result<string, string>> =
        withLock (fun () ->
            task {
                let fullPath = resolveInputPath rawFile

                if not (File.Exists fullPath) then
                    return Error $"File not found: %s{relPath fullPath}"
                else
                    do! syncDiskCoreAsync [ fullPath ]

                    match pickGraphFor fullPath with
                    | None -> return Error $"File is not in any loaded F# project: %s{relPath fullPath}"
                    | Some graph ->
                        let text = File.ReadAllText fullPath

                        match PositionResolver.resolve text line1Based col1BasedOpt symbolOpt with
                        | Error e -> return Error e
                        | Ok resolved ->
                            let sw = Stopwatch.StartNew()

                            match! Rename.rename scope graph fullPath resolved.Line0 resolved.Char0 newName ct with
                            | Error msg -> return Error msg
                            | Ok None -> return Ok "Rename produced 0 edits."
                            | Ok(Some wsEdit) ->
                                let editsByFile =
                                    match wsEdit.Changes with
                                    | Some map ->
                                        [ for KeyValue(uri, edits) in map -> Paths.ofUri uri, edits ]
                                    | None -> []

                                if editsByFile.IsEmpty then
                                    return Ok "Rename produced 0 edits."
                                else
                                    let sb = StringBuilder()
                                    let mutable totalEdits = 0

                                    for filePath, edits in editsByFile do
                                        totalEdits <- totalEdits + edits.Length
                                        let lineNums =
                                            edits
                                            |> Array.map (fun e -> string (int e.Range.Start.Line + 1))
                                            |> Array.distinct

                                        let joinedLines = String.Join(", ", lineNums)
                                        sb.AppendLine($"%s{relPath filePath}: %d{edits.Length} edit(s) at line(s) %s{joinedLines}") |> ignore

                                    if applyEdits then
                                        let! applied = applyEditsToDisk Map.empty (editsByFile |> List.map (fun (f, e) -> f, List.ofArray e) |> Map.ofList)
                                        // no guard is passed, so applyEditsToDisk cannot answer Error here
                                        let errCount, errLines = match applied with Ok r -> r | Error e -> invalidOp e
                                        sw.Stop()
                                        sb.Append($"Renamed to '%s{newName}': %d{totalEdits} edit(s) across %d{editsByFile.Length} file(s), %d{errCount} compiler error(s) after check (%d{sw.ElapsedMilliseconds}ms)") |> ignore

                                        if errCount > 0 then
                                            sb.AppendLine() |> ignore

                                            for l in errLines do
                                                sb.AppendLine l |> ignore
                                    else
                                        sw.Stop()
                                        sb.Append($"Dry-run rename to '%s{newName}': %d{totalEdits} edit(s) across %d{editsByFile.Length} file(s) (%d{sw.ElapsedMilliseconds}ms)") |> ignore

                                    return Ok(sb.ToString().TrimEnd())
            })

    member _.FixAsync
        (rawFile: string, line1Based: int, col1BasedOpt: int option, symbolOpt: string option, applyOpt: string option, ct: CancellationToken)
        : Task<Result<string, string>> =
        withLock (fun () ->
            task {
                let fullPath = resolveInputPath rawFile

                if not (File.Exists fullPath) then
                    return Error $"File not found: %s{relPath fullPath}"
                else
                    do! syncDiskCoreAsync [ fullPath ]

                    match pickGraphFor fullPath with
                    | None -> return Error $"File is not in any loaded F# project: %s{relPath fullPath}"
                    | Some graph ->
                        let text = File.ReadAllText fullPath

                        match PositionResolver.resolve text line1Based col1BasedOpt symbolOpt with
                        | Error e -> return Error e
                        | Ok resolved ->
                            let allLines = text.Split('\n')
                            let lineText = allLines[resolved.Line0].TrimEnd('\r')
                            let pos0: Ionide.LanguageServerProtocol.Types.Position = { Line = uint32 resolved.Line0; Character = uint32 resolved.Char0 }

                            let range: Ionide.LanguageServerProtocol.Types.Range =
                                if col1BasedOpt.IsSome || symbolOpt.IsSome then
                                    { Start = pos0; End = pos0 }
                                else
                                    { Start = { Line = uint32 resolved.Line0; Character = 0u }
                                      End = { Line = uint32 resolved.Line0; Character = uint32 lineText.Length } }

                            let! fileDiags = graph.Diagnostics fullPath

                            let lineDiags =
                                fileDiags
                                |> Array.filter (fun d -> d.StartLine <= resolved.Line0 + 1 && d.EndLine >= resolved.Line0 + 1)
                                |> Array.map CodeActions.fcsDiagToLsp

                            let config =
                                { FSharpConfig.Default with
                                    UnusedOpensAnalyzer = true
                                    UnusedDeclarationsAnalyzer = true
                                    SimplifyNameAnalyzer = true }

                            let request: CodeActionParams =
                                { TextDocument = { Uri = Paths.toUri fullPath }
                                  Range = range
                                  Context = { Diagnostics = lineDiags; Only = None; TriggerKind = None }
                                  WorkDoneToken = None
                                  PartialResultToken = None }

                            let! result = CodeActions.provide config scope graph fullPath request ct

                            let actions =
                                match result with
                                | Some items ->
                                    items
                                    |> Array.choose (function
                                        | U2.C2 ca when ca.Edit.IsSome -> Some ca
                                        | _ -> None)
                                | None -> [||]

                            let editsOf (ca: CodeAction) : (string * TextEdit[]) list =
                                match ca.Edit with
                                | Some { Changes = Some map } -> [ for KeyValue(uri, edits) in map -> Paths.ofUri uri, edits ]
                                | Some { DocumentChanges = Some dcs } ->
                                    [ for dc in dcs do
                                          match dc with
                                          | U4.C1 tde ->
                                              yield
                                                  Paths.ofUri tde.TextDocument.Uri,
                                                  tde.Edits
                                                  |> Array.map (function
                                                      | U2.C1 te -> te
                                                      | U2.C2 ate -> { Range = ate.Range; NewText = ate.NewText })
                                          | _ -> () ]
                                | _ -> []

                            let describe (i: int) (ca: CodeAction) =
                                let perFile = editsOf ca
                                let k = perFile |> List.sumBy (fun (_, e) -> e.Length)
                                let files = perFile |> List.map (fst >> relPath) |> List.distinct |> String.concat ", "
                                let kind = ca.Kind |> Option.defaultValue "other"
                                $"%d{i + 1}. [%s{kind}] %s{ca.Title}: %d{k} edit(s) in %s{files}"

                            match applyOpt with
                            | None ->
                                if actions.Length = 0 then
                                    return Ok $"No code actions with edits at %s{relPath fullPath}:%d{line1Based}."
                                else
                                    return Ok(String.Join("\n", actions |> Array.mapi describe))
                            | Some sel ->
                                let sel = sel.Trim()

                                let chosen =
                                    match Int32.TryParse sel with
                                    | true, n when n >= 1 && n <= actions.Length -> Some actions[n - 1]
                                    | true, _ -> None
                                    | false, _ -> actions |> Array.tryFind (fun a -> String.Equals(a.Title, sel, StringComparison.OrdinalIgnoreCase))

                                match chosen with
                                | None ->
                                    let have = if actions.Length = 0 then "none" else String.Join("; ", actions |> Array.mapi describe)
                                    return Error $"No code action '%s{sel}' at %s{relPath fullPath}:%d{line1Based}. Available: %s{have}"
                                | Some ca ->
                                    let sw = Stopwatch.StartNew()

                                    let byFile =
                                        editsOf ca
                                        |> List.groupBy fst
                                        |> List.map (fun (f, xs) -> f, xs |> List.collect (snd >> List.ofArray))
                                        |> Map.ofList

                                    let total = byFile |> Map.toList |> List.sumBy (fun (_, e) -> e.Length)
                                    let! applied = applyEditsToDisk (Map.ofList [ fullPath, text ]) byFile

                                    match applied with
                                    | Error e -> return Error e
                                    | Ok(errCount, errLines) ->
                                        sw.Stop()
                                        let sb = StringBuilder()
                                        sb.Append($"Applied '%s{ca.Title}': %d{total} edit(s) across %d{byFile.Count} file(s), %d{errCount} compiler error(s) after check (%d{sw.ElapsedMilliseconds}ms)") |> ignore

                                        for l in errLines do
                                            sb.AppendLine().Append l |> ignore

                                        return Ok(sb.ToString())
            })

    /// Formats a file (or a line range) with Fantomas at four spaces. Returns the report line and whether the file differs from its
    /// formatted form (so `--check` can fail a build); `check` leaves the file alone.
    member _.FormatCoreAsync(rawFile: string, lines: (int * int) option, check: bool, ct: CancellationToken) : Task<Result<string * bool, string>> =
        withLock (fun () ->
            task {
                let fullPath = resolveInputPath rawFile

                if not (File.Exists fullPath) then
                    return Error $"File not found: %s{relPath fullPath}"
                else
                    do! syncDiskCoreAsync [ fullPath ]

                    match pickGraphFor fullPath with
                    | None -> return Error $"File is not in any loaded F# project: %s{relPath fullPath}"
                    | Some graph ->
                        let options: FormattingOptions =
                            { TabSize = 4u
                              InsertSpaces = true
                              TrimTrailingWhitespace = None
                              InsertFinalNewline = None
                              TrimFinalNewlines = None }

                        let sourceText = File.ReadAllText fullPath
                        let srcLines = sourceText.Split('\n') |> Array.map (fun l -> l.TrimEnd '\r')
                        // A final line break ends the last line; it does not start another
                        let lineCount = if sourceText.Length = 0 then 0 elif sourceText.EndsWith '\n' then srcLines.Length - 1 else srcLines.Length

                        match lines with
                        | Some(a, b) when min a b > lineCount ->
                            return Error $"%s{relPath fullPath} has %d{lineCount} line(s); --lines %d{a}-%d{b} starts past the end."
                        | _ ->

                            use timeoutCts = CancellationTokenSource.CreateLinkedTokenSource ct

                            let format: Task<TextEdit[] option> =
                                match lines with
                                | None -> Formatting.formatDocument formatRunner graph fullPath options timeoutCts.Token
                                | Some(a, b) ->
                                    let last = min lineCount (max a b)
                                    let first = min (min a b) last

                                    let range: Ionide.LanguageServerProtocol.Types.Range =
                                        { Start = { Line = uint32 (first - 1); Character = 0u }
                                          End = { Line = uint32 (last - 1); Character = uint32 srcLines[last - 1].Length } }

                                    Formatting.formatRange formatRunner graph fullPath range options timeoutCts.Token

                            let! outcome =
                                task {
                                    try
                                        let! edits = format.WaitAsync(formatTimeout, ct)
                                        return Ok edits
                                    with :? TimeoutException ->
                                        timeoutCts.Cancel()
                                        // the formatter's own failure after we stopped waiting is nobody's to observe
                                        format.ContinueWith((fun (t: Task<TextEdit[] option>) -> t.Exception |> ignore), TaskScheduler.Default) |> ignore
                                        return Error $"Fantomas did not finish in %d{int formatTimeout.TotalSeconds} s on %s{relPath fullPath}; the file was not changed."
                                }

                            match outcome with
                            | Error e -> return Error e
                            | Ok None ->
                                // The tool is cached as missing per directory; forget that so an install is found on the next call
                                Formatting.clearToolCache ()

                                return
                                    Error
                                        $"Could not format %s{relPath fullPath}: no Fantomas found, or it failed on this file. Install it with `dotnet tool install fantomas` (a local tool in .config/dotnet-tools.json, or --global) and retry."
                            | Ok(Some edits) when check ->
                                let differs = edits.Length > 0
                                return Ok((if differs then $"%s{relPath fullPath} would change" else $"%s{relPath fullPath} is formatted"), differs)
                            | Ok(Some edits) when edits.Length = 0 -> return Ok($"formatted %s{relPath fullPath}: 0 edit(s)", false)
                            | Ok(Some edits) ->
                                let! applied = applyEditsToDisk (Map.ofList [ fullPath, sourceText ]) (Map.ofList [ fullPath, List.ofArray edits ])

                                match applied with
                                | Error e -> return Error e
                                | Ok(errCount, errLines) ->
                                    let sb = StringBuilder()
                                    sb.Append($"formatted %s{relPath fullPath}: %d{edits.Length} edit(s)") |> ignore

                                    if errCount > 0 then
                                        sb.Append($", %d{errCount} compiler error(s) after check") |> ignore

                                        for l in errLines do
                                            sb.AppendLine().Append l |> ignore

                                    return Ok(sb.ToString(), false)
            })

    member this.FormatAsync(rawFile: string, lines: (int * int) option, check: bool, ct: CancellationToken) : Task<Result<string, string>> =
        task {
            let! r = this.FormatCoreAsync(rawFile, lines, check, ct)
            return r |> Result.map fst
        }

    member _.TypesAsync(rawFile: string, lines: (int * int) option, ct: CancellationToken) : Task<Result<string, string>> =
        withLock (fun () ->
            task {
                let fullPath = resolveInputPath rawFile

                if not (File.Exists fullPath) then
                    return Error $"File not found: %s{relPath fullPath}"
                else
                    do! syncDiskCoreAsync [ fullPath ]

                    match pickGraphFor fullPath with
                    | None -> return Error $"File is not in any loaded F# project: %s{relPath fullPath}"
                    | Some graph ->
                        let srcLines = (File.ReadAllText fullPath).Split('\n') |> Array.map (fun l -> l.TrimEnd '\r')

                        let first, last =
                            match lines with
                            | Some(a, b) -> max 1 (min a b), min srcLines.Length (max a b)
                            | None -> 1, srcLines.Length

                        let range: Ionide.LanguageServerProtocol.Types.Range =
                            { Start = { Line = uint32 (first - 1); Character = 0u }
                              End = { Line = uint32 (max (first - 1) (last - 1)); Character = 10000u } }

                        let config = { TypeAnnotations = true; ParameterNames = true; DisableLongTooltip = false }
                        let! hintsOpt = InlayHints.provide config graph fullPath range ct
                        let hints = defaultArg hintsOpt [||]
                        let cap = 300

                        let label (h: InlayHint) =
                            match h.Label with
                            | U2.C1 s -> s
                            | U2.C2 parts -> parts |> Array.map (fun p -> p.Value) |> String.concat ""

                        let rows =
                            hints
                            |> Array.sortBy (fun h -> h.Position.Line, h.Position.Character)
                            |> Array.map (fun h ->
                                let l0 = int h.Position.Line
                                let c0 = int h.Position.Character
                                let pos = $"%d{l0 + 1}:%d{c0 + 1}"

                                if h.Kind = Some InlayHintKind.Type then
                                    let lineText = if l0 < srcLines.Length then srcLines[l0] else ""
                                    let e = min c0 lineText.Length
                                    let mutable s = e

                                    while s > 0 && (Char.IsLetterOrDigit lineText[s - 1] || lineText[s - 1] = '_' || lineText[s - 1] = '\'') do
                                        s <- s - 1

                                    // The row's position is the identifier's start, so it can be passed to `rfs symbol`
                                    $"%d{l0 + 1}:%d{s + 1} %s{lineText.Substring(s, e - s)}%s{label h}"
                                else
                                    $"%s{pos} %s{label h}")

                        let sb = StringBuilder()

                        for r in rows |> Array.truncate cap do
                            sb.AppendLine r |> ignore

                        if rows.Length > cap then
                            sb.AppendLine($"+%d{rows.Length - cap} more") |> ignore

                        if rows.Length = 0 then
                            return Ok $"No type or parameter hints in %s{relPath fullPath}."
                        else
                            return Ok(sb.ToString().TrimEnd())
            })

    member _.Dispose() =
        try
            match Volatile.Read &service with
            | Some s -> s.Dispose()
            | None -> ()
        with _ ->
            ()

        try
            workspace.Dispose()
        with _ ->
            ()

        try
            (client :> IDisposable).Dispose()
        with _ ->
            ()

        try
            host.Dispose()
        with _ ->
            ()

        gate.Dispose()

    interface IDisposable with
        member this.Dispose() = this.Dispose()
