namespace Rfs.Server

open System
open System.Collections.Generic
open System.IO
open System.Runtime.ExceptionServices
open System.Security.Cryptography
open System.Text
open System.Threading
open System.Threading.Tasks
open FSharp.Compiler.CodeAnalysis
open FSharp.Compiler.Declarations
open FSharp.Compiler.Diagnostics
open FSharp.Compiler.Symbols
open FSharp.Compiler.Text
open Rfs.Checker
open Rfs.Reactive

/// <summary>
/// The one thread the Ranvier analysis reads FCS results and walks on (spec §6.4): below normal priority, with the graph
/// thread's stack, as the walk recurses. A caller hands it one piece of work and waits for it, as StackGuard's
/// large-stack workers do. Its work never calls ProjectGraph.ReadFile, so a caller inside a read never waits on itself.
/// </summary>
[<Sealed>]
type private ReactiveWorker() =
    // Owns pending, finished, stopping and exited; the hand-off waits and pulses on it
    let sync = obj ()
    // One caller at a time
    let callers = obj ()
    let mutable pending: unit -> unit = Unchecked.defaultof<_>
    let mutable finished = 0L
    let mutable stopping = false
    let mutable exited = false

    /// The next piece of work, or null once stopping with none handed over
    let take () =
        lock sync (fun () ->
            while isNull (box pending) && not stopping do
                Monitor.Wait sync |> ignore

            let work = pending
            pending <- Unchecked.defaultof<_>
            work)

    let loop () =
        let mutable work = take ()

        while not (isNull (box work)) do
            work ()

            lock sync (fun () ->
                finished <- finished + 1L
                Monitor.PulseAll sync)

            work <- take ()

        lock sync (fun () ->
            exited <- true
            Monitor.PulseAll sync)

    let thread =
        Thread(loop, GraphHost.StackSize, IsBackground = true, Name = "rfs-reactive", Priority = ThreadPriority.BelowNormal)

    do thread.Start()

    /// Hands `work` over and waits until it has run: false when stopping, and nothing ran
    let handOver (work: unit -> unit) : bool =
        lock callers (fun () ->
            lock sync (fun () ->
                if stopping then
                    false
                else
                    let ticket = finished + 1L
                    pending <- work
                    Monitor.PulseAll sync

                    while finished < ticket && not exited do
                        Monitor.Wait sync |> ignore

                    finished >= ticket))

    /// Runs `f` on the worker and returns what it gave, or raises what it raised; a call from the worker runs inline.
    /// ObjectDisposedException once stopping.
    member _.Run(f: unit -> 'T) : 'T =
        if obj.ReferenceEquals(Thread.CurrentThread, thread) then
            f ()
        else
            let outcome = ref ValueNone
            let failure: ExceptionDispatchInfo ref = ref null

            let work () =
                try
                    outcome.Value <- ValueSome(f ())
                with ex ->
                    failure.Value <- ExceptionDispatchInfo.Capture ex

            if not (handOver work) then
                raise (ObjectDisposedException "rfs-reactive")

            if not (isNull failure.Value) then
                failure.Value.Throw()

            outcome.Value.Value

    /// Lets the work handed over finish, ends the thread and waits up to `timeout` for it: true once it has ended
    member _.Stop(timeout: TimeSpan) : bool =
        lock sync (fun () ->
            stopping <- true
            Monitor.PulseAll sync)

        thread.Join timeout

    member _.Alive: bool = thread.IsAlive

/// A graph's file, as offered: one job of it is queued or runs at a time
[<Struct; CustomEquality; NoComparison>]
type private FileKey =
    { Graph: ProjectGraph
      Path: string }

    member k.Same(other: FileKey) =
        obj.ReferenceEquals(k.Graph, other.Graph)
        && String.Equals(k.Path, other.Path, StringComparison.OrdinalIgnoreCase)

    override k.Equals(other: obj) =
        match other with
        | :? FileKey as o -> k.Same o
        | _ -> false

    override k.GetHashCode() =
        HashCode.Combine(LanguagePrimitives.PhysicalHash k.Graph, StringComparer.OrdinalIgnoreCase.GetHashCode k.Path)

    interface IEquatable<FileKey> with
        member k.Equals(other: FileKey) = k.Same other

/// A unit of a result being read: FCS objects, kept only while its job runs
[<NoEquality; NoComparison>]
type private PlannedUnit =
    { Declaration: DeclarationKey voption
      /// The effective span (1-based lines): the declaration's, widened over the leaves Extract.units joined to it
      First: int
      Last: int
      Source: string
      Leaves: FSharpImplementationFileDeclaration list }

[<NoEquality; NoComparison>]
type private Plan =
    { /// FileView.Identity of the result planned
      Identity: obj
      /// The slot's entries up to this one were there when the plan was made
      Mark: int64
      Stamp: string
      /// FileView.Inputs: the text version of the file and of each file before it that the result is of
      Inputs: int64[]
      /// FileView.Generation: the graph's restarts when the result was read
      Generation: int64
      Units: PlannedUnit[]
      /// The file's text names InternalsVisibleTo
      Friends: bool
      /// Builds the file's symbol uses: worker, under the file's lock, in a read of its own before the first walk. A plan
      /// whose units are all reused builds none.
      Uses: unit -> FSharpSymbolUse[] }

[<NoEquality; NoComparison>]
type private Opened =
    | Planned of Plan
    /// The result has an error, or no implementation file: the file's last fragments stay
    | Kept of identity: obj * mark: int64

module private ReactivePlan =
    let private model = ApiModel.core

    /// Only projects with a -r: option whose file name is Ranvier.dll are analysed
    let referencesRanvier (graph: ProjectGraph) = RanvierReference.ofGraph graph

    let isSignature (path: string) =
        path.EndsWith(".fsi", StringComparison.OrdinalIgnoreCase)

    /// The text may give the assembly's internals to a friend assembly: it names InternalsVisibleTo. A text search, so a
    /// mention in a comment counts too, which only makes more nodes escape.
    let namesFriends (text: string) =
        text.Contains("InternalsVisibleTo", StringComparison.Ordinal)

    /// A file the build generates for the project (the SDK's AssemblyInfo, where `<InternalsVisibleTo>` items land)
    /// names InternalsVisibleTo. One that cannot be read counts as naming it.
    let generatedNameFriends (graph: ProjectGraph) =
        graph.Spec.GeneratedFiles
        |> List.exists (fun f ->
            try
                File.Exists f && namesFriends (File.ReadAllText f)
            with _ ->
                true)

    let private inFile (path: string) (r: range) =
        r.StartLine > 0 && String.Equals(r.FileName, path, StringComparison.OrdinalIgnoreCase)

    /// Where a leaf is written in the file: its body, and where its value is declared
    let private leafRanges (path: string) (d: FSharpImplementationFileDeclaration) : range list =
        let ranges =
            match d with
            | FSharpImplementationFileDeclaration.MemberOrFunctionOrValue(v, _, body) ->
                [ yield body.Range

                  match (try Some v.DeclarationLocation with _ -> None) with
                  | Some r -> yield r
                  | None -> () ]
            | FSharpImplementationFileDeclaration.InitAction action -> [ action.Range ]
            | FSharpImplementationFileDeclaration.Entity _ -> []

        ranges |> List.filter (inFile path)

    /// The offset each line starts at
    let private lineStarts (text: string) : int[] =
        let starts = ResizeArray<int>([ 0 ])
        let mutable i = text.IndexOf '\n'

        while i >= 0 do
            starts.Add(i + 1)
            i <- text.IndexOf('\n', i + 1)

        starts.ToArray()

    /// Lines `first` to `last` (1-based) of the text, as written
    let private slice (text: string) (starts: int[]) (first: int) (last: int) =
        let first = max 1 first
        let last = min starts.Length last

        if last < first then
            ""
        else
            let start = starts[first - 1]
            let stop = if last < starts.Length then starts[last] else text.Length
            text.Substring(start, stop - start)

    /// SHA-256 hex of the fingerprints of the signatures the result was set up from, in order, then of the file's own
    /// declarations, by key, then of the file's header: the text before its first declaration (its module or namespace
    /// line, the attributes on it), which no unit's text holds, with blank lines and the space around lines left out
    let private envStamp (view: FileView) (header: string) : string =
        use hash = IncrementalHash.CreateHash HashAlgorithmName.SHA256

        let add (s: string) =
            hash.AppendData(Encoding.UTF8.GetBytes s)
            hash.AppendData [| 0uy |]

        for signature in view.Before do
            add signature.Fingerprint

        hash.AppendData [| 1uy |]

        for KeyValue(_, fingerprint) in view.Result.Fingerprints |> Seq.sortBy (fun kv -> kv.Key) do
            add fingerprint

        hash.AppendData [| 2uy |]

        for line in header.Split '\n' do
            match line.Trim() with
            | "" -> ()
            | text -> add text

        Convert.ToHexString(hash.GetHashAndReset())

    /// The units of the view's result, read from `results`: one per declaration of `declarations` (the spans
    /// ProjectGraph.DeclarationLines gives for the view's text). Worker; under the file's lock for a file checked by
    /// declaration.
    let plan (path: string) (view: FileView) (declarations: ParsedDeclaration[]) (results: FSharpCheckFileResults) (mark: int64) : Opened =
        match results.ImplementationFile with
        | None -> Kept(view.Identity, mark)
        | Some impl ->
            let spans = declarations |> Array.map (fun d -> d.Range.StartLine, d.Range.EndLine)
            let starts = lineStarts view.Text

            let units =
                Extract.units impl spans
                |> Array.mapi (fun i (start, leaves) ->
                    let first, last = if spans.Length > 0 then spans[i] else (start, start)
                    let written = leaves |> List.collect (leafRanges path)
                    let first = written |> List.fold (fun m (r: range) -> min m r.StartLine) first
                    let last = written |> List.fold (fun m (r: range) -> max m r.EndLine) last

                    { Declaration = if declarations.Length > 0 then ValueSome declarations[i].Key else ValueNone
                      First = first
                      Last = last
                      Source = slice view.Text starts first last
                      Leaves = leaves })

            Planned
                { Identity = view.Identity
                  Mark = mark
                  Stamp =
                    let headerEnd = if spans.Length > 0 then fst spans[0] - 1 else starts.Length
                    envStamp view (slice view.Text starts 1 headerEnd)
                  Inputs = view.Inputs
                  Generation = view.Generation
                  Units = units
                  Friends = namesFriends view.Text
                  Uses =
                    fun () ->
                        results.GetAllUsesOfAllSymbolsInFile()
                        |> Seq.filter (fun su -> inFile path su.Range)
                        |> Seq.toArray }

    /// What the join is given for an implementation file of the project with no entry: nothing of it is known (its first
    /// extraction found an error, it has not settled, it was never offered), so no graph with it is Complete
    let missing (path: string) : Fragment =
        { File = path
          StartLine = 1
          Events = []
          Defines = []
          Opaque = true }

    /// The unit's last entry moved to its first line, while its text and the file's envStamp are the same
    let reuse (previous: FileEntry voption) (stamp: string) (u: PlannedUnit) : UnitEntry voption =
        match previous, u.Declaration with
        | ValueSome p, ValueSome key when String.Equals(p.Stamp, stamp, StringComparison.Ordinal) ->
            match p.ByKey.TryGetValue key with
            | true, e when String.Equals(e.Text, u.Source, StringComparison.Ordinal) ->
                ValueSome { e with Fragment = e.Fragment |> Option.map (Fragment.rebase u.First) }
            | _ -> ValueNone
        | _ -> ValueNone

    /// The unit walked, or None when no use in its span can touch a node. Worker; under the file's lock for a file
    /// checked by declaration.
    let extract (path: string) (fileUses: FSharpSymbolUse[]) (u: PlannedUnit) : UnitEntry =
        let uses =
            fileUses
            |> Array.filter (fun su -> u.First <= su.Range.StartLine && su.Range.StartLine <= u.Last)

        let fragment =
            if u.Leaves.IsEmpty || (try Extract.canSkip model uses with _ -> false) then
                None
            else
                Some(Extract.extract model path u.First u.Leaves)

        { Key = u.Declaration
          Text = u.Source
          Fragment = fragment }

    /// The file's entry, with no text key: the job gives it one when the texts its result is of are still the latest
    let entry (plan: Plan) (units: UnitEntry[]) : FileEntry =
        FileEntry.Create(plan.Stamp, units, plan.Friends, ValueNone)

/// A job of the queue: its file, its token and, once it has planned, the result it reads
[<Sealed; AllowNullLiteral>]
type private RunningJob(key: FileKey, cancellation: CancellationTokenSource) =
    member _.Key = key
    member _.Cancellation = cancellation
    /// FileView.Identity of the result the job read; null before. Under the service's gate.
    member val Reading: obj = null with get, set

/// A graph's files with their latest texts and versions, and those of each graph in its closure, read in one turn of
/// the graph thread with its generation (ProjectGraph.Restarts) and whether its references are current then
[<NoEquality; NoComparison>]
type private TextsSnapshot =
    { Texts: Dictionary<ProjectGraph, struct (string * string * int64)[]>
      Restarts: int64
      ReferencesCurrent: bool }

/// What attaching an analysed graph made: its Checked subscription and the root of its settled-results effect
[<NoEquality; NoComparison>]
type private Attachment =
    { Checked: IDisposable
      Watch: Ranvier.Owner
      /// A file the build generates for the project names InternalsVisibleTo: read once, by the graph's first job
      GeneratedFriends: Lazy<bool> }

/// <summary>
/// The Ranvier analysis (spec §6.4), which exists only while <c>FSharpConfig.RanvierAnalysis</c> is on. It extracts the
/// fragments of each settled file of the projects that reference Ranvier, joins each project's into a graph and gives
/// it to <c>onGraph</c>, on the worker.
/// </summary>
/// <remarks>
/// <para>
/// Files are offered, through <c>GraphTurn.afterPump</c> so compiler diagnostics go first, when an open file's result
/// settles at a new result and on each analysed graph's <c>Checked</c> events; by its whole-check hook; and by
/// <c>QueueAll</c> and <c>Loaded</c>, which offer a file they find unsettled once it settles. An offer names the result
/// it is for (<c>FileView.Identity</c>). A project's graph is Complete only while every implementation file has an
/// entry. The queue holds one job per file. Once no file has been offered for 500 ms the jobs run one at a time on the
/// pool, then the projects whose fragments changed are joined. A newer result cancels the running job of its file; an offer of
/// the result that job reads, or that a job reads before it ends, is done by it. A job reads the file with
/// <c>ProjectGraph.ReadFile</c> once to plan its units, once for the file's symbol uses before its first walk, then once
/// per unit it cannot reuse, so a check of the file waits for one of those reads, never for two walks; every FCS read and
/// walk goes to the worker. A job that finds an error in the file stores
/// nothing, and one that finds a newer result than its plan's is queued again.
/// </para>
/// <para>
/// Threads. <c>gate</c> owns the queue, the running job, the attached graphs, the fragments, the graphs, the slot and
/// <c>disposed</c> (also read with Volatile outside it). The graph thread owns <c>afterChecked</c> and the settled-results
/// effects. Disposal cancels the jobs, unsubscribes and clears the hooks, posts the effects' disposal, drops the
/// fragments and graphs, then joins the worker; a job still on the pool finds <c>disposed</c> and stores nothing.
/// </para>
/// </remarks>
[<Sealed>]
type internal ReactiveService
    (
        host: GraphHost,
        workspace: Workspace,
        documents: Documents,
        onGraph: ProjectGraph -> ReactiveGraph -> unit,
        /// The folder of the cache of each file's entry (ReactiveCache), or None while there is none: read at each use
        cacheDir: unit -> string option,
        /// How long no file has been offered before the queued jobs run, then the joins; 500 ms by default
        ?quietFor: TimeSpan
    ) =
    let gate = obj ()
    let quietFor = defaultArg quietFor (TimeSpan.FromMilliseconds 500.)
    let mutable disposed = false
    let lifetime = new CancellationTokenSource()
    let worker = ReactiveWorker()
    let attached = Dictionary<ProjectGraph, Attachment>(HashIdentity.Reference)
    let files = Dictionary<ProjectGraph, Dictionary<string, FileEntry>>(HashIdentity.Reference)
    let graphs = Dictionary<ProjectGraph, ReactiveGraph>(HashIdentity.Reference)
    // Graphs with fragments stored since their last join
    let unjoined = HashSet<ProjectGraph>(HashIdentity.Reference)
    // The files in offer order; one is run while it is in `queued`, so an entry can be stale
    let queue = Queue<FileKey>()
    // Each queued file with the result offered: the newest, or null once an offer did not name one
    let queued = Dictionary<FileKey, obj>()
    let mutable running: RunningJob = null
    // A drain is on the pool: set by the offer that starts it, cleared by it once the queue is empty
    let mutable draining = false
    let mutable idle: TaskCompletionSource<unit> = null
    // Released, under gate, by each offer made while a drain runs: one waiting for quiet waits again
    let offered = new SemaphoreSlim(0)
    // The whole-check hook's results: the file, the FileResult they are of, and when each was stored. At most two.
    let slot = List<struct (FileKey * obj * FSharpCheckFileResults * int64)>()
    let mutable slotStored = 0L
    let mutable slotUses = 0
    // How many graphs were built, for tests
    let mutable joinsRun = 0
    // Graph thread writes, any thread reads: how often the settled-results effects ran, and the files they looked at
    let mutable watchRuns = 0
    let mutable watchVisits = 0
    // Any thread: the gate every walk waits on, for tests
    let mutable held: ManualResetEventSlim = null
    // Graph thread: the files whose Checked event has an afterPump step not yet run
    let afterChecked = HashSet<FileKey>()
    // How long after a project's last join its cache is written
    let writeAfter = TimeSpan.FromSeconds 2.
    // Any thread: each text's hash, while the text lives
    let hashes = System.Runtime.CompilerServices.ConditionalWeakTable<string, string>()
    // Under gate: the files whose entry the cache gave, until a job stores one; queueGraph asks for no check of them
    let fromCache = HashSet<FileKey>()
    // Under gate: the graphs whose cache is being read; their files are queued once it is
    let looking = HashSet<ProjectGraph>(HashIdentity.Reference)
    // Under gate: the graphs whose cache was read
    let looked = HashSet<ProjectGraph>(HashIdentity.Reference)
    // Under gate: each graph's pending cache write
    let writes = Dictionary<ProjectGraph, CancellationTokenSource>(HashIdentity.Reference)
    // Under gate: each graph's reference stamp (ReactiveCache.referenceStamp), read once
    let stamps = Dictionary<ProjectGraph, string voption>(HashIdentity.Reference)
    // Under gate: the cache files a miss or a failed write was logged for
    let cacheLogged = HashSet<string>(StringComparer.OrdinalIgnoreCase)
    // Under gate: the cache reads under way, which Idle waits for
    let lookups = HashSet<Task>(HashIdentity.Reference)
    // Under gate: a cache read stored entries while a drain ran: it goes round once more, to join them
    let mutable rejoin = false
    // Under gate: each join's turn, taken with its fragments, and each graph's last stored: a join that ends after a
    // later one (a cache read's and a drain's) stores nothing
    let mutable joinTurn = 0L
    let lastJoined = Dictionary<ProjectGraph, int64>(HashIdentity.Reference)
    // Any thread: the waits for a file to settle and the cache reads under way, each until the offers or the drain it
    // posts have run; read by Busy
    let mutable settling = 0
    // For tests: entries the cache gave, cache files written, and files queueGraph asked to settle
    let mutable cacheHits = 0
    let mutable cacheWrites = 0
    let mutable requested = 0

    let log (what: string) (ex: exn) =
        eprintfn "[ranvierautocomplete] Ranvier analysis: %s: %O" what ex

    let isDisposed () = Volatile.Read &disposed

    /// Under gate
    let quiet () =
        if not (isNull idle) then
            idle.TrySetResult() |> ignore
            idle <- null

    /// The results the hook kept for the result `result` is the identity of, and the slot's mark now
    let slotted (key: FileKey) (result: obj) : struct (FSharpCheckFileResults option * int64) =
        lock gate (fun () ->
            let found =
                slot
                |> Seq.tryPick (fun (struct (k, r, results, _)) ->
                    if obj.ReferenceEquals(r, result) && k.Same key then Some results else None)

            if found.IsSome then
                slotUses <- slotUses + 1

            struct (found, slotStored))

    let slotMark () = lock gate (fun () -> slotStored)

    /// Under gate: drops the file's entries of the result `read` (null for none)
    let dropRead (key: FileKey) (read: obj) =
        if not (isNull read) then
            slot.RemoveAll(fun (struct (k, r, _, _)) -> obj.ReferenceEquals(r, read) && k.Same key) |> ignore

    /// Drops the file's entries that were there when the job planned (or started, when it did not plan), and any of the
    /// result it read, stored since: the job has chosen its results
    let release (key: FileKey) (mark: int64) (read: obj) =
        lock gate (fun () ->
            slot.RemoveAll(fun (struct (k, _, _, stored)) -> stored <= mark && k.Same key) |> ignore
            dropRead key read)

    /// Undoes an attachment; its effect is disposed on the graph thread
    let detach (graph: ProjectGraph) (attachment: Attachment) =
        attachment.Checked.Dispose()
        graph.OnWholeCheck None

        try
            host.Post(fun () -> attachment.Watch.Dispose())
        with :? ObjectDisposedException ->
            ()

    /// Forgets the graphs no longer loaded: a reload replaced them
    let dropGone () =
        let live = HashSet<ProjectGraph>(workspace.Projects, HashIdentity.Reference)

        let gone =
            lock gate (fun () ->
                let gone =
                    [ for KeyValue(graph, attachment) in attached do
                          if not (live.Contains graph) then
                              yield graph, attachment ]

                for graph, _ in gone do
                    attached.Remove graph |> ignore
                    files.Remove graph |> ignore
                    graphs.Remove graph |> ignore
                    unjoined.Remove graph |> ignore
                    looking.Remove graph |> ignore
                    looked.Remove graph |> ignore
                    lastJoined.Remove graph |> ignore
                    stamps.Remove graph |> ignore

                    match writes.TryGetValue graph with
                    | true, pending ->
                        writes.Remove graph |> ignore
                        pending.Cancel()
                    | _ -> ()

                slot.RemoveAll(fun (struct (k, _, _, _)) -> not (live.Contains k.Graph)) |> ignore
                fromCache.RemoveWhere(fun k -> not (live.Contains k.Graph)) |> ignore
                gone)

        for graph, attachment in gone do
            detach graph attachment

    let waitHeld (ct: CancellationToken) =
        match Volatile.Read &held with
        | null -> ()
        | gate -> gate.Wait ct

    /// The plan of the file's published result: its units' spans from the parse, then, under the file's lock, its check
    /// results (for a whole check, the hook's when they are of this very result, else checked again) and its units
    let openFile (key: FileKey) (ct: CancellationToken) : Task<Opened> =
        key.Graph.ReadFile(
            key.Path,
            (fun (text: TextView) -> worker.Run(fun () -> DeclarationChecker.Split text.Parse)),
            (fun (view: FileView) (declarations: ParsedDeclaration[]) ->
                if view.Result.Diagnostics |> Array.exists (fun d -> d.Severity = FSharpDiagnosticSeverity.Error) then
                    Kept(view.Identity, slotMark ())
                else
                    let struct (kept, mark) =
                        if view.Whole then slotted key view.Identity else struct (None, slotMark ())

                    worker.Run(fun () ->
                        let results =
                            match kept with
                            | Some results -> results
                            | None when view.Whole -> view.Result.CheckResultsNotKept
                            | None -> view.Result.CheckResults

                        ReactivePlan.plan key.Path view declarations results mark)),
            true,
            ct
        )

    let commit (key: FileKey) (entry: FileEntry) =
        lock gate (fun () ->
            if not disposed && attached.ContainsKey key.Graph then
                let byPath =
                    match files.TryGetValue key.Graph with
                    | true, byPath -> byPath
                    | _ ->
                        let byPath = Dictionary<string, FileEntry>(StringComparer.OrdinalIgnoreCase)
                        files[key.Graph] <- byPath
                        byPath

                byPath[key.Path] <- entry
                fromCache.Remove key |> ignore
                unjoined.Add key.Graph |> ignore)

    /// `work` on the worker, in a read of the file's published result while it is still `identity`: ValueNone once it is not
    let readSame (key: FileKey) (identity: obj) (ct: CancellationToken) (work: unit -> 'T) : Task<'T voption> =
        key.Graph.ReadFile(
            key.Path,
            (fun (view: FileView) ->
                if obj.ReferenceEquals(view.Identity, identity) then
                    ValueSome(worker.Run work)
                else
                    ValueNone),
            ct
        )

    /// The graphs whose assemblies the graph's checks read from the projects the checker holds, not from files: those it
    /// references, transitively (ProjectGraph.References, as the workspace resolved them)
    let closureOf (graph: ProjectGraph) : ProjectGraph list =
        let seen = HashSet<ProjectGraph>(HashIdentity.Reference)

        let rec visit (g: ProjectGraph) =
            for r in g.References do
                if seen.Add r then
                    visit r

        visit graph
        List.ofSeq seen

    /// Graph thread: the files, latest texts and versions of the graph and of each graph in its closure, with its
    /// generation and whether its references are current, all in one turn
    let textsNow (graph: ProjectGraph) : TextsSnapshot =
        let all = Dictionary<ProjectGraph, struct (string * string * int64)[]>(HashIdentity.Reference)

        let read (g: ProjectGraph) =
            let paths = g.FilesOf
            let texts = g.TextsNow paths.Length

            all[g] <-
                Array.init texts.Length (fun i ->
                    let struct (text, version) = texts[i]
                    struct (paths[i], text, version))

        read graph

        for r in closureOf graph do
            read r

        { Texts = all
          Restarts = graph.Restarts
          ReferencesCurrent = graph.ReferencesCurrentNow() }

    let hashOf (text: string) : string =
        hashes.GetValue(text, fun t -> ReactiveCache.textHash t)

    /// The graph's reference stamp, read once: the checker reads no assembly again for it. Pool: it reads file times.
    let stampOf (graph: ProjectGraph) : string voption =
        match lock gate (fun () -> match stamps.TryGetValue graph with | true, s -> ValueSome s | _ -> ValueNone) with
        | ValueSome stamp -> stamp
        | ValueNone ->
            let inMemory = closureOf graph |> List.choose (fun g -> Rfs.Projects.ProjectSpec.referencePath graph.Spec g.Spec)
            let stamp = ReactiveCache.referenceStamp graph.Spec inMemory graph.CreatedUtc
            lock gate (fun () -> stamps[graph] <- stamp)
            stamp

    /// The graph's project key and each of its files' text keys, from a textsNow snapshot. ValueNone when a reference
    /// stamp of it or of a graph it references is (an assembly newer than the graph's checks read). Pool.
    let rec keysOf (snapshot: TextsSnapshot) (graph: ProjectGraph) (depth: int) : struct (string * string[]) voption =
        match stampOf graph with
        | ValueNone -> ValueNone
        | ValueSome stamp ->
            let referenced =
                [ for r in graph.References ->
                      if depth < 32 && snapshot.Texts.ContainsKey r then
                          match keysOf snapshot r (depth + 1) with
                          | ValueSome(struct (projectKey, keys)) ->
                              ValueSome(r.Spec.ProjectFile, (if keys.Length = 0 then projectKey else Array.last keys))
                          | ValueNone -> ValueNone
                      else
                          ValueNone ]

            if referenced |> List.exists ValueOption.isNone then
                ValueNone
            else
                let projectKey =
                    ReactiveCache.projectKey stamp (referenced |> List.map ValueOption.get |> Array.ofList)

                let own = snapshot.Texts[graph] |> Array.map (fun (struct (path, text, _)) -> path, hashOf text)
                ValueSome(struct (projectKey, ReactiveCache.chain projectKey own))

    /// The text key of the texts a result is of while they are what it read: its own texts (FileView.Inputs) the
    /// latest, no restart since (FileView.Generation), and the projects it references settled on the assemblies its
    /// context holds, so their latest texts give the signatures it read. ValueNone otherwise, or with no cache: an
    /// entry with none is not cached.
    let keyOf (key: FileKey) (inputs: int64[]) (generation: int64) : Task<string voption> =
        task {
            if inputs.Length = 0 || (cacheDir ()).IsNone then
                return ValueNone
            else
                try
                    let! snapshot = host.Read(fun () -> textsNow key.Graph)
                    let own = snapshot.Texts[key.Graph]
                    let last = inputs.Length - 1

                    let same =
                        snapshot.Restarts = generation
                        && snapshot.ReferencesCurrent
                        && own.Length > last
                        && (let struct (path, _, _) = own[last] in String.Equals(path, key.Path, StringComparison.OrdinalIgnoreCase))
                        && Array.forall2 (fun (struct (_, _, version)) input -> version = input) own[..last] inputs

                    if same then
                        match keysOf snapshot key.Graph 0 with
                        | ValueSome(struct (_, keys)) -> return ValueSome keys[last]
                        | ValueNone -> return ValueNone
                    else
                        return ValueNone
                with _ ->
                    return ValueNone
        }

    /// Logs what went wrong with a cache file, once for each
    let logCache (name: string) (what: string) =
        if lock gate (fun () -> cacheLogged.Add name) then
            eprintfn "[ranvierautocomplete] Ranvier analysis: the cache %s: %s" name what

    /// One file's extraction. True when the file has a newer result than the plan's: it is queued again.
    let job (current: RunningJob) : Task<bool> =
        let key = current.Key
        let ct = current.Cancellation.Token

        task {
            // The slot's entries the job may have chosen from: those there now, until it plans
            let mutable mark = slotMark ()

            try
                dropGone ()

                let struct (attachment, previous) =
                    lock gate (fun () ->
                        let previous =
                            match files.TryGetValue key.Graph with
                            | true, byPath ->
                                match byPath.TryGetValue key.Path with
                                | true, e -> ValueSome e
                                | _ -> ValueNone
                            | _ -> ValueNone

                        match attached.TryGetValue key.Graph with
                        | true, a -> struct (ValueSome a, previous)
                        | _ -> struct (ValueNone, previous))

                match attachment with
                | ValueNone -> return false
                | ValueSome attachment ->
                    // Read here, off the gate, so the join finds it read
                    attachment.GeneratedFriends.Force() |> ignore

                    match! openFile key ct with
                    | Kept(identity, planned) ->
                        mark <- planned
                        lock gate (fun () -> current.Reading <- identity)
                        return false
                    | Planned plan ->
                        mark <- plan.Mark
                        lock gate (fun () -> current.Reading <- plan.Identity)
                        let entries = Array.zeroCreate<UnitEntry> plan.Units.Length
                        let mutable fileUses: FSharpSymbolUse[] = null
                        let mutable moved = false
                        let mutable i = 0

                        while not moved && i < plan.Units.Length do
                            ct.ThrowIfCancellationRequested()
                            let u = plan.Units[i]

                            match ReactivePlan.reuse previous plan.Stamp u with
                            | ValueSome reused -> entries[i] <- reused
                            | ValueNone ->
                                // Each read holds the file's lock for one piece: the uses, once, then one unit's walk
                                if isNull fileUses then
                                    match! readSame key plan.Identity ct plan.Uses with
                                    | ValueSome uses -> fileUses <- uses
                                    | ValueNone -> moved <- true

                                if not moved then
                                    waitHeld ct
                                    let uses = fileUses

                                    match! readSame key plan.Identity ct (fun () -> ReactivePlan.extract key.Path uses u) with
                                    | ValueSome e -> entries[i] <- e
                                    | ValueNone -> moved <- true

                            i <- i + 1

                        if not moved then
                            let! textKey = keyOf key plan.Inputs plan.Generation
                            let entry = ReactivePlan.entry plan entries
                            commit key { entry with TextKey = textKey }

                        return moved
            finally
                release key mark (lock gate (fun () -> current.Reading))
        }

    /// Under gate: queues the file for the result offered, merged with an offer already queued
    let enqueue (key: FileKey) (result: obj) =
        match queued.TryGetValue key with
        | true, offered -> queued[key] <- (if isNull offered || isNull result then null else result)
        | _ ->
            queued[key] <- result
            queue.Enqueue key

    /// Under gate: the project's fragments, and whether the assembly gives its internals to friends, when some were
    /// stored since its last join and no job of it is queued. An implementation file with no entry gives an Opaque
    /// fragment, so the graph is not Complete while the analysis lacks a file (a file whose units are all skipped has
    /// an entry and no fragment).
    let toJoinWhen (whileQueued: bool) (graph: ProjectGraph) : struct (Fragment list * bool * int64) voption =
        match attached.TryGetValue graph with
        | true, attachment when
            not disposed
            && unjoined.Contains graph
            && (whileQueued || not (queued.Keys |> Seq.exists (fun k -> obj.ReferenceEquals(k.Graph, graph))))
            ->
            unjoined.Remove graph |> ignore

            let byPath =
                match files.TryGetValue graph with
                | true, byPath -> byPath
                | _ -> Dictionary<string, FileEntry>()

            let entries = List.ofSeq byPath.Values

            let fragments =
                [ for f in entries do
                      for u in f.Units do
                          match u.Fragment with
                          | Some fragment -> yield fragment
                          | None -> ()

                  for path in graph.Spec.SourceFiles do
                      if not (ReactivePlan.isSignature path) && not (byPath.ContainsKey path) then
                          yield ReactivePlan.missing path ]
                |> List.sortBy (fun f -> f.File, f.StartLine)

            joinTurn <- joinTurn + 1L
            ValueSome(struct (fragments, attachment.GeneratedFriends.Value || entries |> List.exists _.Friends, joinTurn))
        | _ -> ValueNone

    /// Under gate: toJoinWhen, waiting while a job of the graph is queued
    let toJoin (graph: ProjectGraph) = toJoinWhen false graph

    let quietly (ex: exn) =
        match ex with
        | :? OperationCanceledException
        | :? ObjectDisposedException -> true
        | _ -> isDisposed ()

    let join (graph: ProjectGraph) (fragments: Fragment list) (friends: bool) (turn: int64) =
        let built = worker.Run(fun () -> Join.buildWith friends fragments)
        Interlocked.Increment &joinsRun |> ignore

        let stored =
            lock gate (fun () ->
                let newer =
                    match lastJoined.TryGetValue graph with
                    | true, last -> turn > last
                    | _ -> true

                let stored = not disposed && attached.ContainsKey graph && newer

                if stored then
                    graphs[graph] <- built
                    lastJoined[graph] <- turn

                stored)

        // What reads the graph is analysis work too: on the worker, never on the graph thread
        if stored then
            try
                worker.Run(fun () -> onGraph graph built)
            with ex ->
                if not (quietly ex) then
                    log "a consumer of the project graph failed" ex

    /// Under gate: the next job, or null when the queue is empty
    let rec take () : RunningJob =
        if disposed || queue.Count = 0 then
            null
        else
            let key = queue.Dequeue()

            if queued.Remove key then
                running <- RunningJob(key, CancellationTokenSource.CreateLinkedTokenSource lifetime.Token)
                running
            else
                take ()

    /// Under gate: ends the drain when no job is queued and no cache read stored entries since its joins, so the next
    /// offer starts another
    let stop () : bool =
        if disposed || (queue.Count = 0 && not rejoin) then
            draining <- false
            quiet ()
            true
        else
            rejoin <- false
            false

    /// Writes the graph's keyed entries to its cache file writeAfter after its last join: a later join moves the write
    /// on. Off the gate and the graph thread; a failure is logged once and changes nothing else.
    let scheduleWrite (graph: ProjectGraph) =
        match cacheDir () with
        | None -> ()
        | Some dir ->
            let pending = new CancellationTokenSource()

            let previous =
                lock gate (fun () ->
                    if disposed || not (attached.ContainsKey graph) then
                        ValueNone
                    else
                        let previous =
                            match writes.TryGetValue graph with
                            | true, p -> p
                            | _ -> null

                        writes[graph] <- pending
                        ValueSome previous)

            match previous with
            | ValueNone -> ()
            | ValueSome previous ->
                if not (isNull previous) then
                    previous.Cancel()

                let name = ReactiveCache.fileName graph.Spec

                task {
                    try
                        use linked = CancellationTokenSource.CreateLinkedTokenSource(pending.Token, lifetime.Token)
                        do! Task.Delay(writeAfter, linked.Token)

                        let entries =
                            lock gate (fun () ->
                                match writes.TryGetValue graph with
                                | true, p when obj.ReferenceEquals(p, pending) && not disposed ->
                                    writes.Remove graph |> ignore

                                    match files.TryGetValue graph with
                                    | true, byPath -> [| for KeyValue(path, e) in byPath do if e.TextKey.IsSome then yield path, e |]
                                    | _ -> [||]
                                | _ -> [||])

                        // The cache may have been turned off, and the graph replaced by a reload, since the write was set
                        let live = workspace.Projects |> List.exists (fun g -> obj.ReferenceEquals(g, graph))

                        match cacheDir () with
                        | Some dir when entries.Length > 0 && live ->
                            let! snapshot = host.Read(fun () -> textsNow graph)

                            match keysOf snapshot graph 0 with
                            | ValueSome(struct (projectKey, _)) ->
                                ReactiveCache.write dir name projectKey entries
                                Interlocked.Increment &cacheWrites |> ignore
                            | ValueNone -> ()
                        | _ -> ()
                    with
                    | :? OperationCanceledException
                    | :? ObjectDisposedException -> ()
                    | ex -> logCache name $"could not be written: {ex.Message}"
                }
                |> ignore

    /// Under gate, once the queue is empty: what toJoin gives for each project with fragments stored since its join
    let joins () : (ProjectGraph * struct (Fragment list * bool * int64)) list =
        if queue.Count > 0 then
            []
        else
            [ for graph in List.ofSeq unjoined do
                  match toJoin graph with
                  | ValueSome fragments -> yield graph, fragments
                  | ValueNone -> () ]

    /// Under gate: the job ended. Its file is queued again when `again`; an offer queued since of the result it read is
    /// done.
    let finish (current: RunningJob) (again: bool) : unit =
        let key = current.Key
        running <- null

        if again then
            if not disposed && attached.ContainsKey key.Graph then
                enqueue key null
        else
            match queued.TryGetValue key with
            | true, offered when not (isNull offered) && obj.ReferenceEquals(offered, current.Reading) ->
                queued.Remove key |> ignore
            | _ -> ()

            dropRead key current.Reading

    /// Once no file has been offered for quietFor, runs the queued jobs one at a time until the queue is empty, then
    /// joins each project whose fragments changed: a run of edits is extracted and joined once, after it, and while
    /// edits keep coming the analysis's reads of a file do not meet the requests that follow them
    let drain () : Task =
        task {
            try
                let mutable stopped = false

                while not stopped do
                    // Nothing runs while offers keep coming: until none has come for quietFor
                    let mutable woken = true

                    while woken do
                        lock gate (fun () ->
                            while offered.Wait 0 do
                                ())

                        let! w = offered.WaitAsync(quietFor, lifetime.Token)
                        woken <- w

                    let mutable current = lock gate take

                    while not (isNull current) do
                        let! again =
                            task {
                                try
                                    return! job current
                                with ex ->
                                    if not (quietly ex) then
                                        log $"extracting %s{current.Key.Path} failed" ex

                                    return false
                            }

                        lock gate (fun () -> finish current again)
                        current.Cancellation.Dispose()
                        current <- lock gate take

                    for graph, struct (fragments, friends, turn) in lock gate joins do
                        try
                            join graph fragments friends turn
                            scheduleWrite graph
                        with ex ->
                            if not (quietly ex) then
                                log "joining the project graph failed" ex

                    stopped <- lock gate stop
            with ex ->
                // The next offer starts a drain again
                lock gate (fun () ->
                    running <- null
                    draining <- false
                    quiet ())

                if not (quietly ex) then
                    log "the job queue stopped" ex
        }

    /// Queues the file for `result` (FileView.Identity; null when the offer cannot name it). The running job of the file
    /// is cancelled when it reads another result; when it reads this one, the offer is done by it.
    let offer (graph: ProjectGraph) (path: string) (result: obj) =
        if not (ReactivePlan.isSignature path) then
            let key = { Graph = graph; Path = path }

            let struct (cancel, start) =
                lock gate (fun () ->
                    let current = running
                    let same = not (isNull current) && current.Key.Same key

                    if disposed || not (attached.ContainsKey graph) then
                        struct (null, false)
                    elif same && not (isNull result) && obj.ReferenceEquals(current.Reading, result) then
                        dropRead key result
                        struct (null, false)
                    else
                        enqueue key result
                        let start = not draining
                        draining <- true

                        // Wakes a drain waiting to join: the job runs first
                        if not start then
                            offered.Release() |> ignore

                        let cancel = if same && not (isNull current.Reading) then current.Cancellation else null
                        struct (cancel, start))

            if not (isNull cancel) then
                try
                    cancel.Cancel()
                with :? ObjectDisposedException ->
                    ()

            if start then
                Task.Run(fun () -> drain ()) |> ignore

    /// Graph thread: FileView.Identity of the file's last published result, null when there is none to name
    let identityOf (graph: ProjectGraph) (path: string) : obj =
        match (try graph.PublishedIdentityNow path with _ -> ValueNone) with
        | ValueSome identity -> identity
        | ValueNone -> null

    /// An analysed graph's whole-check hook. On the uses flight's thread: keeps the results, in place of the file's older
    /// ones, while the slot has room, and offers the file for that result either way.
    let hookFor (graph: ProjectGraph) : string -> int64 -> FileResult -> FSharpCheckFileResults -> unit =
        fun path _ result results ->
            let key = { Graph = graph; Path = path }
            let identity = box result

            lock gate (fun () ->
                if not disposed then
                    slot.RemoveAll(fun (struct (k, _, _, _)) -> k.Same key) |> ignore

                    if slot.Count < 2 then
                        slotStored <- slotStored + 1L
                        slot.Add(struct (key, identity, results, slotStored)))

            offer graph path identity

    /// Graph thread: a declaration of the file was published; the offer waits for every effect of the pump
    let onChecked (graph: ProjectGraph) (path: string) =
        let key = { Graph = graph; Path = path }

        if not (isDisposed ()) && afterChecked.Add key then
            GraphTurn.afterPump host (fun () ->
                afterChecked.Remove key |> ignore
                offer graph path (identityOf graph path))

    /// Graph thread: an effect that offers each open file whose first owner is the graph once for each result it settles
    /// at, so that an edit which only moves lines, and publishes no declaration result (no Checked event), is extracted
    /// too. A run reads the open documents only, and the files' first owners, as the publisher's rows do.
    let watch (graph: ProjectGraph) : Ranvier.Owner =
        // Graph thread: each open file's result last offered
        let offered = Dictionary<string, obj>(StringComparer.OrdinalIgnoreCase)

        Ranvier.Api.createRoot (fun owner ->
            Ranvier.Api.createEffect (fun () ->
                Interlocked.Increment &watchRuns |> ignore
                let opened = HashSet<string>(StringComparer.OrdinalIgnoreCase)

                for path in documents.OpenPathsNow() do
                    Interlocked.Increment &watchVisits |> ignore

                    let owned =
                        match workspace.OwnersNow path with
                        | first :: _ -> obj.ReferenceEquals(first, graph)
                        | [] -> false

                    if owned && not (ReactivePlan.isSignature path) then
                        opened.Add path |> ignore
                        let settled = try graph.TrySettledDiagnostics path with _ -> ValueNone

                        if settled.IsSome && not (isDisposed ()) then
                            match (try graph.PublishedIdentityNow path with _ -> ValueNone) with
                            | ValueSome identity ->
                                match offered.TryGetValue path with
                                | true, last when obj.ReferenceEquals(last, identity) -> ()
                                | _ ->
                                    offered[path] <- identity
                                    GraphTurn.afterPump host (fun () -> offer graph path identity)
                            | ValueNone -> ()

                for path in List.ofSeq offered.Keys do
                    if not (opened.Contains path) then
                        offered.Remove path |> ignore)
            |> ignore

            owner)

    /// Graph thread: subscribes to an analysed graph's checks and settled results and registers its whole-check hook,
    /// once. True while it is attached.
    let attach (graph: ProjectGraph) : bool =
        if isDisposed () || not (ReactivePlan.referencesRanvier graph) then
            false
        elif lock gate (fun () -> attached.ContainsKey graph) then
            true
        else
            let attachment =
                { Checked = graph.Checked.Subscribe(fun (_, path) -> onChecked graph path)
                  Watch = watch graph
                  GeneratedFriends = lazy (ReactivePlan.generatedNameFriends graph) }

            graph.OnWholeCheck(Some(hookFor graph))

            let kept =
                lock gate (fun () ->
                    if not disposed then
                        attached[graph] <- attachment

                    not disposed)

            if not kept then
                detach graph attachment

            kept

    /// Offers the file once its result settles. The read that found it unsettled asked for that result already, and the
    /// wait reads the same, so it asks for no other check. It ends with the service, or once the graph is gone.
    let offerWhenSettled (graph: ProjectGraph) (path: string) =
        let settled () =
            if isDisposed () || not (workspace.Projects |> Seq.exists (fun g -> obj.ReferenceEquals(g, graph))) then
                ValueSome false
            else
                graph.TrySettledDiagnostics path |> ValueOption.map (fun _ -> true)

        // Counted until the offer has run, so Busy sees the wait, then the offer's drain
        Interlocked.Increment &settling |> ignore

        let waiting =
            task {
                try
                    let! settled = host.WhenSettled(settled, lifetime.Token, true)

                    if settled then
                        host.Post(fun () ->
                            try
                                offer graph path (identityOf graph path)
                            finally
                                Interlocked.Decrement &settling |> ignore)
                    else
                        Interlocked.Decrement &settling |> ignore
                with _ ->
                    // Cancelled with the service, the host disposed, or the file's check failed: nothing to offer
                    Interlocked.Decrement &settling |> ignore
            }
            :> Task

        waiting

    /// Has Idle wait for the wait of a changed file, so its offer is made by the time Idle completes
    let trackSettle (waiting: Task) =
        lock gate (fun () -> if not waiting.IsCompleted then lookups.Add waiting |> ignore)
        waiting.ContinueWith(fun (_: Task) -> lock gate (fun () -> lookups.Remove waiting |> ignore)) |> ignore

    /// Graph thread: offers each of the graph's files whose result is settled; one that is not is offered when it
    /// settles, so the graph does not stay without it. A file whose entry the cache gave is left alone: asking whether
    /// it is settled would ask for its check.
    let queueFiles (graph: ProjectGraph) =
        let cached =
            lock gate (fun () ->
                HashSet<string>(
                    [ for k in fromCache do
                          if obj.ReferenceEquals(k.Graph, graph) then
                              yield k.Path ],
                    StringComparer.OrdinalIgnoreCase
                ))

        for path in workspace.FilesOf graph do
            if not (ReactivePlan.isSignature path) && not (cached.Contains path) then
                Interlocked.Increment &requested |> ignore

                match (try graph.TrySettledDiagnostics path with _ -> ValueNone) with
                | ValueSome _ -> offer graph path (identityOf graph path)
                | ValueNone -> offerWhenSettled graph path |> ignore

    /// Starts a drain, or has the running one go round once more, so the entries a cache read stored are joined
    let kick () =
        let start =
            lock gate (fun () ->
                if disposed then
                    false
                elif draining then
                    rejoin <- true
                    offered.Release() |> ignore
                    false
                else
                    draining <- true
                    true)

        if start then
            Task.Run(fun () -> drain ()) |> ignore

    /// Pool: stores, for each file of the graph with no entry yet, the entry its cache file holds under the text key the
    /// graph's latest texts give; the files it stored, and whether every implementation file has an entry now
    let lookup (dir: string) (graph: ProjectGraph) : Task<struct (HashSet<string> * bool)> =
        task {
            let hits = HashSet<string>(StringComparer.OrdinalIgnoreCase)
            let mutable complete = false
            let name = ReactiveCache.fileName graph.Spec

            try
                let! snapshot = host.Read(fun () -> textsNow graph)

                // With an assembly newer than the graph's checks read, nothing is cached for it
                let read =
                    match keysOf snapshot graph 0 with
                    | ValueSome(struct (projectKey, keys)) -> ValueSome(keys, ReactiveCache.read dir name projectKey)
                    | ValueNone -> ValueNone

                match read with
                | ValueNone
                | ValueSome(_, Error "no cache file") -> ()
                | ValueSome(_, Error why) -> logCache name $"missed: {why}"
                | ValueSome(keys, Ok entries) ->
                    match lock gate (fun () -> match attached.TryGetValue graph with | true, a -> ValueSome a | _ -> ValueNone) with
                    | ValueNone -> ()
                    | ValueSome attachment ->
                        // Read here, off the gate, so the join finds it read
                        attachment.GeneratedFriends.Force() |> ignore
                        let own = snapshot.Texts[graph]

                        lock gate (fun () ->
                            if not disposed && attached.ContainsKey graph then
                                let byPath =
                                    match files.TryGetValue graph with
                                    | true, byPath -> byPath
                                    | _ ->
                                        let byPath = Dictionary<string, FileEntry>(StringComparer.OrdinalIgnoreCase)
                                        files[graph] <- byPath
                                        byPath

                                for i in 0 .. own.Length - 1 do
                                    let struct (path, _, _) = own[i]

                                    match entries.TryGetValue path with
                                    | true, entry when
                                        entry.TextKey = ValueSome keys[i]
                                        && not (ReactivePlan.isSignature path)
                                        && not (byPath.ContainsKey path)
                                        ->
                                        byPath[path] <- entry
                                        fromCache.Add { Graph = graph; Path = path } |> ignore
                                        hits.Add path |> ignore
                                    | _ -> ()

                                if hits.Count > 0 then
                                    unjoined.Add graph |> ignore
                                    cacheHits <- cacheHits + hits.Count

                                complete <-
                                    graph.Spec.SourceFiles
                                    |> List.forall (fun path -> ReactivePlan.isSignature path || byPath.ContainsKey path))
            with ex ->
                if not (quietly ex) then
                    logCache name $"could not be read: {ex.Message}"

            return struct (hits, complete)
        }

    /// Graph thread: attaches the graph if it is analysed and queues its files. The first time, while there is a cache,
    /// its file is read first: the files it gives are not queued, and the rest are queued once it is read.
    let queueGraph (graph: ProjectGraph) =
        // A reload's graph replaces its project's: the old one's entries, stamp and pending write go first
        dropGone ()

        if attach graph then
            let dir = cacheDir ()

            let read =
                lock gate (fun () ->
                    if looking.Contains graph then ValueSome false
                    elif dir.IsSome && looked.Add graph then ValueSome(looking.Add graph)
                    else ValueNone)

            match read with
            | ValueSome true ->
                // Counted until its files are queued, so Busy sees the read, then their offers and drain
                Interlocked.Increment &settling |> ignore

                let readCache () : Task<unit> =
                    task {
                        let mutable posted = false

                        try
                            let! struct (hits, complete) = lookup dir.Value graph

                            // Every file's entry is there: the graph is joined now, not after the checks the open files'
                            // results wait for, which keep a drain from joining while they offer files. A job queued since
                            // brings the same entry or a newer one, which the drain joins after it.
                            let joined =
                                complete
                                && hits.Count > 0
                                && (match lock gate (fun () -> toJoinWhen true graph) with
                                    | ValueSome(struct (fragments, friends, turn)) ->
                                        try
                                            join graph fragments friends turn
                                            true
                                        with ex ->
                                            if not (quietly ex) then
                                                log "joining the project graph failed" ex

                                            false
                                    | ValueNone -> false)

                            lock gate (fun () -> looking.Remove graph |> ignore)

                            try
                                host.Post(fun () ->
                                    try
                                        queueFiles graph

                                        if hits.Count > 0 && not joined then
                                            kick ()
                                    finally
                                        Interlocked.Decrement &settling |> ignore)

                                posted <- true
                            with :? ObjectDisposedException ->
                                ()
                        finally
                            if not posted then
                                Interlocked.Decrement &settling |> ignore
                    }

                // On the pool: here, on the graph thread, host.Read runs inline, and the file, the keys and the join
                // would all run on it
                let reading = Task.Run<unit>(readCache) :> Task

                lock gate (fun () ->
                    if not reading.IsCompleted then
                        lookups.Add reading |> ignore)

                reading.ContinueWith(fun (_: Task) -> lock gate (fun () -> lookups.Remove reading |> ignore)) |> ignore
            // Its cache is still being read: the read queues its files
            | ValueSome false -> ()
            | ValueNone -> queueFiles graph

    /// Graph thread. Queues every file of every analysed project that TrySettledDiagnostics finds settled.
    member _.QueueAll() : unit =
        for graph in workspace.Projects do
            queueGraph graph

    /// A project loaded (where Server.fs calls publisher.Loaded): attaches it, if analysed, and queues its settled files.
    /// Any thread.
    member internal _.Loaded(graph: ProjectGraph) : unit =
        if not (isDisposed ()) then
            try
                host.Post(fun () -> queueGraph graph)
            with :? ObjectDisposedException ->
                ()

    /// Files changed on disk and already given to the workspace: offers each one that is not a signature file, for each
    /// attached graph that owns it, now when its result is settled and when it settles otherwise. Any thread; does
    /// nothing once the service is disposed.
    member internal _.Changed(paths: string list) : unit =
        if not (isDisposed ()) then
            try
                host.Post(fun () ->
                    for path in paths do
                        if not (ReactivePlan.isSignature path) then
                            for graph in workspace.OwnersNow path do
                                if lock gate (fun () -> attached.ContainsKey graph) then
                                    match (try graph.TrySettledDiagnostics path with _ -> ValueNone) with
                                    | ValueSome _ -> offer graph path (identityOf graph path)
                                    | ValueNone -> trackSettle (offerWhenSettled graph path))
            with :? ObjectDisposedException ->
                ()

    /// Whether the project is analysed: it references Ranvier, so the service offers its files and builds its graph
    member _.IsAnalysed(graph: ProjectGraph) : bool =
        lock gate (fun () -> attached.ContainsKey graph)

    /// The last complete graph of a project, if one was built
    member _.GraphOf(graph: ProjectGraph) : ReactiveGraph voption =
        lock gate (fun () ->
            match graphs.TryGetValue graph with
            | true, g -> ValueSome g
            | _ -> ValueNone)

    /// Completes when no job is queued or running and no join waits, once the posts and settle steps made before the
    /// call have offered their files
    member internal _.Idle() : Task =
        task {
            do! host.Read ignore

            // A cache read under way posts its graph's misses and its join when it ends: after it, the read below runs them
            let reading = lock gate (fun () -> Array.ofSeq lookups)

            if reading.Length > 0 then
                try
                    do! Task.WhenAll reading
                with _ ->
                    ()

            // A read that ended before the list was taken may have its post still queued
            do! host.Read ignore

            do! host.WhenSettled((fun () -> ValueSome()), CancellationToken.None, true)

            let waiting =
                lock gate (fun () ->
                    if disposed || not draining then
                        Task.CompletedTask
                    else
                        if isNull idle then
                            idle <- TaskCompletionSource<unit>(TaskCreationOptions.RunContinuationsAsynchronously)

                        idle.Task :> Task)

            do! waiting
        }

    /// Whether a wait for a file to settle, a cache read, a job or a drain's walks and joins is under way or queued: work
    /// that may yet build a graph. Read at once and changes nothing; any thread.
    member internal _.Busy: bool =
        lock gate (fun () ->
            not disposed
            && (Volatile.Read &settling > 0
                || draining
                || queue.Count > 0
                || not (isNull running)
                || lookups.Count > 0
                || looking.Count > 0))

    /// How many units have a fragment, over every file of every graph
    member internal _.FragmentCount: int =
        lock gate (fun () ->
            files.Values
            |> Seq.sumBy (fun byPath ->
                byPath.Values
                |> Seq.sumBy (fun f -> f.Units |> Array.sumBy (fun u -> if u.Fragment.IsSome then 1 else 0))))

    /// How many plans read the whole-check hook's results instead of checking the file again. For tests.
    member internal _.SlotUses: int = lock gate (fun () -> slotUses)

    /// How many entries the slot holds. For tests.
    member internal _.SlotCount: int = lock gate (fun () -> slot.Count)

    /// FileView.Identity of the result the running job reads, null when none runs or it has not planned. For tests.
    member internal _.RunningResult: obj = lock gate (fun () -> if isNull running then null else running.Reading)

    /// How many project graphs were built. For tests.
    member internal _.Joins: int = Volatile.Read &joinsRun

    /// How many file entries the cache gave, how many cache files were written, and how many files queueGraph asked to
    /// settle. For tests.
    member internal _.CacheHits: int = lock gate (fun () -> cacheHits)

    member internal _.CacheWrites: int = Volatile.Read &cacheWrites

    member internal _.Requested: int = Volatile.Read &requested

    /// How many times the settled-results effects ran, and how many files they looked at. For tests.
    member internal _.WatchRuns: int = Volatile.Read &watchRuns

    member internal _.WatchVisits: int = Volatile.Read &watchVisits

    member internal _.WorkerAlive: bool = worker.Alive

    /// Test-only: every walk waits on the gate before it starts, holding no lock
    member internal _.HoldWalks(gate: ManualResetEventSlim) : unit = Volatile.Write(&held, gate)

    /// Cancels the jobs, unsubscribes and clears the hooks, disposes the effects, drops the fragments and graphs, and
    /// joins the worker
    member _.Dispose() =
        let undo =
            lock gate (fun () ->
                if disposed then
                    ValueNone
                else
                    Volatile.Write(&disposed, true)
                    let undo = [ for KeyValue(graph, attachment) in attached -> graph, attachment ]
                    attached.Clear()
                    files.Clear()
                    graphs.Clear()
                    unjoined.Clear()
                    slot.Clear()
                    queue.Clear()
                    queued.Clear()
                    fromCache.Clear()
                    lastJoined.Clear()
                    stamps.Clear()
                    // Their delays end with the lifetime
                    writes.Clear()
                    quiet ()
                    ValueSome undo)

        match undo with
        | ValueNone -> ()
        | ValueSome undo ->
            try
                lifetime.Cancel()
            with ex ->
                log "cancelling the jobs failed" ex

            for graph, attachment in undo do
                detach graph attachment

            if not (worker.Stop(TimeSpan.FromSeconds 5.)) then
                eprintfn "[ranvierautocomplete] Ranvier analysis: the rfs-reactive worker did not stop within 5 s"

    interface IDisposable with
        member this.Dispose() = this.Dispose()

/// Each graph's hazard checks, computed once: the diagnostics and the ranvier.graph answers read the same list
module internal HazardCache =
    let private cache = System.Runtime.CompilerServices.ConditionalWeakTable<ReactiveGraph, Hazards.Hazard list>()

    let all (graph: ReactiveGraph) : Hazards.Hazard list =
        cache.GetValue(graph, fun g -> Hazards.all g)

/// What the Ranvier analysis publishes as editor diagnostics (spec §6.4 item 9)
module internal RanvierDiagnostics =
    /// The violated hazards of a project's graph as warnings on their writes, with the path the job ran with. An
    /// unknown or proven verdict publishes nothing.
    let ofGraph (graph: ReactiveGraph) : (string * Rfs.Lsp.Diagnostic) list =
        [ for h in HazardCache.all graph do
              match h.Verdict with
              | Hazards.Verdict.Violated ->
                  let at = h.At

                  yield
                      at.File,
                      { File = at.File
                        Range =
                          { Start =
                              { Line = max 0 (at.Line - 1)
                                Character = max 0 at.Column }
                            End =
                              { Line = max 0 (at.EndLine - 1)
                                Character = max 0 at.EndColumn } }
                        Severity = 2
                        Code = h.Code
                        Message = h.Message
                        Source = "Ranvier" }
              | _ -> () ]
