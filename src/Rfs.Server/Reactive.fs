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

/// A unit as last extracted, with what its reuse compares: its declaration and the text of its effective span
type private UnitEntry =
    { Key: DeclarationKey voption
      Text: string
      /// None when Extract.canSkip skipped it, or it has no leaves
      Fragment: Fragment option }

/// A file's units as last extracted, and the envStamp of the result they were extracted from
type private FileEntry =
    { Stamp: string
      Units: UnitEntry[]
      ByKey: IReadOnlyDictionary<DeclarationKey, UnitEntry> }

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
    { Identity: obj
      Version: int64
      Stamp: string
      Units: PlannedUnit[]
      Uses: FSharpSymbolUse[] }

[<NoEquality; NoComparison>]
type private Opened =
    | Planned of Plan
    /// The result has an error, or no implementation file: the file's last fragments stay
    | Kept of version: int64

module private ReactivePlan =
    let private model = ApiModel.core

    /// Only projects with a -r: option whose file name is Ranvier.dll are analysed
    let referencesRanvier (graph: ProjectGraph) =
        graph.Spec.OtherOptions
        |> List.exists (fun o ->
            o.StartsWith("-r:", StringComparison.Ordinal)
            && String.Equals(Path.GetFileName(o.Substring 3), "Ranvier.dll", StringComparison.OrdinalIgnoreCase))

    let isSignature (path: string) =
        path.EndsWith(".fsi", StringComparison.OrdinalIgnoreCase)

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
    /// declarations, by key
    let private envStamp (view: FileView) : string =
        use hash = IncrementalHash.CreateHash HashAlgorithmName.SHA256

        let add (s: string) =
            hash.AppendData(Encoding.UTF8.GetBytes s)
            hash.AppendData [| 0uy |]

        for signature in view.Before do
            add signature.Fingerprint

        hash.AppendData [| 1uy |]

        for KeyValue(_, fingerprint) in view.Result.Fingerprints |> Seq.sortBy (fun kv -> kv.Key) do
            add fingerprint

        Convert.ToHexString(hash.GetHashAndReset())

    /// The units of the view's result, read from `results`: one per declaration of `declarations` (the spans
    /// ProjectGraph.DeclarationLines gives for the view's text). Worker; under the file's lock for a file checked by
    /// declaration.
    let plan (path: string) (view: FileView) (declarations: ParsedDeclaration[]) (results: FSharpCheckFileResults) : Opened =
        match results.ImplementationFile with
        | None -> Kept view.Version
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
                  Version = view.Version
                  Stamp = envStamp view
                  Units = units
                  Uses = results.GetAllUsesOfAllSymbolsInFile() |> Seq.filter (fun su -> inFile path su.Range) |> Seq.toArray }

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
    let extract (path: string) (plan: Plan) (u: PlannedUnit) : UnitEntry =
        let uses =
            plan.Uses
            |> Array.filter (fun su -> u.First <= su.Range.StartLine && su.Range.StartLine <= u.Last)

        let fragment =
            if u.Leaves.IsEmpty || (try Extract.canSkip model uses with _ -> false) then
                None
            else
                Some(Extract.extract model path u.First u.Leaves)

        { Key = u.Declaration
          Text = u.Source
          Fragment = fragment }

    let entry (stamp: string) (units: UnitEntry[]) : FileEntry =
        let byKey = Dictionary<DeclarationKey, UnitEntry>(HashIdentity.Structural)

        for u in units do
            match u.Key with
            | ValueSome key -> byKey[key] <- u
            | ValueNone -> ()

        { Stamp = stamp
          Units = units
          ByKey = byKey }

/// <summary>
/// The Ranvier analysis (spec §6.4), which exists only while <c>FSharpConfig.RanvierAnalysis</c> is on. It extracts the
/// fragments of each settled file of the projects that reference Ranvier, joins each project's into a graph and gives
/// it to <c>onGraph</c>.
/// </summary>
/// <remarks>
/// <para>
/// Files are offered by each analysed graph's <c>Checked</c> events (through <c>GraphTurn.afterPump</c>, so compiler
/// diagnostics go first), by its whole-check hook, and by <c>QueueAll</c> and <c>Loaded</c>. The queue holds one job per
/// file, and jobs run one at a time on the pool: a newer offer for the running file cancels it. A job reads the file with
/// <c>ProjectGraph.ReadFile</c> once to plan its units, then once per unit it cannot reuse, so a check of the file waits
/// for at most one unit's walk; every FCS read and walk goes to the worker. A job that finds an error in the file stores
/// nothing, and one that finds a newer result than its plan's is queued again.
/// </para>
/// <para>
/// Threads. <c>gate</c> owns the queue, the running job, the attached graphs, the fragments, the graphs, the slot and
/// <c>disposed</c> (also read with Volatile outside it). The graph thread owns <c>afterChecked</c>. Disposal cancels
/// the jobs, unsubscribes and clears the hooks, drops the fragments and graphs, then joins the worker; a job still on
/// the pool finds <c>disposed</c> and stores nothing.
/// </para>
/// </remarks>
[<Sealed>]
type internal ReactiveService(host: GraphHost, workspace: Workspace, onGraph: ProjectGraph -> ReactiveGraph -> unit) =
    let gate = obj ()
    let mutable disposed = false
    let lifetime = new CancellationTokenSource()
    let worker = ReactiveWorker()
    let attached = Dictionary<ProjectGraph, IDisposable>(HashIdentity.Reference)
    let files = Dictionary<ProjectGraph, Dictionary<string, FileEntry>>(HashIdentity.Reference)
    let graphs = Dictionary<ProjectGraph, ReactiveGraph>(HashIdentity.Reference)
    // Graphs with fragments stored since their last join
    let unjoined = HashSet<ProjectGraph>(HashIdentity.Reference)
    let queue = Queue<FileKey>()
    let queued = HashSet<FileKey>()
    let mutable running: struct (FileKey * CancellationTokenSource) voption = ValueNone
    // A drain is on the pool: set by the offer that starts it, cleared by it once the queue is empty
    let mutable draining = false
    let mutable idle: TaskCompletionSource<unit> = null
    // The whole-check hook's results, by file and version, until a job of that version ends: at most two
    let slot = List<struct (FileKey * int64 * FSharpCheckFileResults)>()
    // Any thread: the gate every walk waits on, for tests
    let mutable held: ManualResetEventSlim = null
    // Graph thread: the files whose Checked event has an afterPump step not yet run
    let afterChecked = HashSet<FileKey>()

    let log (what: string) (ex: exn) =
        eprintfn "[ranvierautocomplete] Ranvier analysis: %s: %O" what ex

    /// Under gate
    let quiet () =
        if not (isNull idle) then
            idle.TrySetResult() |> ignore
            idle <- null

    /// The results the whole-check hook kept for the file's version
    let slotted (key: FileKey) (version: int64) : FSharpCheckFileResults option =
        lock gate (fun () ->
            slot
            |> Seq.tryPick (fun (struct (k, v, results)) -> if v = version && k.Same key then Some results else None))

    let release (key: FileKey) (version: int64) =
        lock gate (fun () -> slot.RemoveAll(fun (struct (k, v, _)) -> v <= version && k.Same key) |> ignore)

    /// Forgets the graphs no longer loaded: a reload replaced them
    let dropGone () =
        let live = HashSet<ProjectGraph>(workspace.Projects, HashIdentity.Reference)

        let gone =
            lock gate (fun () ->
                let gone =
                    [ for KeyValue(graph, subscription) in attached do
                          if not (live.Contains graph) then
                              yield graph, subscription ]

                for graph, _ in gone do
                    attached.Remove graph |> ignore
                    files.Remove graph |> ignore
                    graphs.Remove graph |> ignore
                    unjoined.Remove graph |> ignore

                slot.RemoveAll(fun (struct (k, _, _)) -> not (live.Contains k.Graph)) |> ignore
                gone)

        for graph, subscription in gone do
            subscription.Dispose()
            graph.OnWholeCheck None

    let waitHeld (ct: CancellationToken) =
        match Volatile.Read &held with
        | null -> ()
        | gate -> gate.Wait ct

    /// The plan of the file's published result: its units' spans from the parse, then, under the file's lock, its check
    /// results (the hook's for a whole check of that version, else checked again) and its units
    let openFile (key: FileKey) (ct: CancellationToken) : Task<Opened> =
        key.Graph.ReadFile(
            key.Path,
            (fun (text: TextView) -> worker.Run(fun () -> DeclarationChecker.Split text.Parse)),
            (fun (view: FileView) (declarations: ParsedDeclaration[]) ->
                if view.Result.Diagnostics |> Array.exists (fun d -> d.Severity = FSharpDiagnosticSeverity.Error) then
                    Kept view.Version
                else
                    let kept = if view.Whole then slotted key view.Version else None

                    worker.Run(fun () ->
                        let results =
                            match kept with
                            | Some results -> results
                            | None when view.Whole -> view.Result.CheckResultsNotKept
                            | None -> view.Result.CheckResults

                        ReactivePlan.plan key.Path view declarations results)),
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
                unjoined.Add key.Graph |> ignore)

    /// One file's extraction. True when the file has a newer result than the plan's: it is queued again.
    let job (key: FileKey) (ct: CancellationToken) : Task<bool> =
        task {
            dropGone ()

            let struct (live, previous) =
                lock gate (fun () ->
                    let previous =
                        match files.TryGetValue key.Graph with
                        | true, byPath ->
                            match byPath.TryGetValue key.Path with
                            | true, e -> ValueSome e
                            | _ -> ValueNone
                        | _ -> ValueNone

                    struct (attached.ContainsKey key.Graph, previous))

            if not live then
                return false
            else
                match! openFile key ct with
                | Kept version ->
                    release key version
                    return false
                | Planned plan ->
                    try
                        let entries = Array.zeroCreate<UnitEntry> plan.Units.Length
                        let mutable moved = false
                        let mutable i = 0

                        while not moved && i < plan.Units.Length do
                            ct.ThrowIfCancellationRequested()
                            let u = plan.Units[i]

                            match ReactivePlan.reuse previous plan.Stamp u with
                            | ValueSome reused -> entries[i] <- reused
                            | ValueNone ->
                                waitHeld ct

                                let! walked =
                                    key.Graph.ReadFile(
                                        key.Path,
                                        (fun (view: FileView) ->
                                            if obj.ReferenceEquals(view.Identity, plan.Identity) then
                                                ValueSome(worker.Run(fun () -> ReactivePlan.extract key.Path plan u))
                                            else
                                                ValueNone),
                                        ct
                                    )

                                match walked with
                                | ValueSome e -> entries[i] <- e
                                | ValueNone -> moved <- true

                            i <- i + 1

                        if not moved then
                            commit key (ReactivePlan.entry plan.Stamp entries)

                        return moved
                    finally
                        release key plan.Version
        }

    /// Under gate: the project's fragments, when some were stored since its last join and no job of it is queued
    let toJoin (graph: ProjectGraph) : Fragment list option =
        if
            not disposed
            && unjoined.Contains graph
            && not (queue |> Seq.exists (fun k -> obj.ReferenceEquals(k.Graph, graph)))
        then
            unjoined.Remove graph |> ignore

            [ match files.TryGetValue graph with
              | true, byPath ->
                  for f in byPath.Values do
                      for u in f.Units do
                          match u.Fragment with
                          | Some fragment -> yield fragment
                          | None -> ()
              | _ -> () ]
            |> List.sortBy (fun f -> f.File, f.StartLine)
            |> Some
        else
            None

    let join (graph: ProjectGraph) (fragments: Fragment list) =
        let built = worker.Run(fun () -> Join.build fragments)

        let stored =
            lock gate (fun () ->
                let stored = not disposed && attached.ContainsKey graph

                if stored then
                    graphs[graph] <- built

                stored)

        if stored then
            try
                onGraph graph built
            with ex ->
                log "a consumer of the project graph failed" ex

    /// Under gate: the next job, or None once the queue is empty, which ends the drain
    let take () : struct (FileKey * CancellationTokenSource) voption =
        if disposed || queue.Count = 0 then
            draining <- false
            quiet ()
            ValueNone
        else
            let key = queue.Dequeue()
            queued.Remove key |> ignore
            let next = struct (key, CancellationTokenSource.CreateLinkedTokenSource lifetime.Token)
            running <- ValueSome next
            ValueSome next

    /// Under gate: the job of `key` ended; queued again when `again`. The project's fragments when they are to be joined.
    let finish (key: FileKey) (again: bool) : Fragment list option =
        running <- ValueNone

        if again && not disposed && attached.ContainsKey key.Graph && queued.Add key then
            queue.Enqueue key

        toJoin key.Graph

    let quietly (ex: exn) =
        match ex with
        | :? OperationCanceledException
        | :? ObjectDisposedException -> true
        | _ -> Volatile.Read &disposed

    /// Runs the queued jobs one at a time until the queue is empty
    let drain () : Task =
        task {
            try
                let mutable next = lock gate take

                while next.IsSome do
                    let struct (key, cts) = next.Value

                    let! again =
                        task {
                            try
                                return! job key cts.Token
                            with ex ->
                                if not (quietly ex) then
                                    log $"extracting %s{key.Path} failed" ex

                                return false
                        }

                    match lock gate (fun () -> finish key again) with
                    | Some fragments ->
                        try
                            join key.Graph fragments
                        with ex ->
                            if not (quietly ex) then
                                log "joining the project graph failed" ex
                    | None -> ()

                    cts.Dispose()
                    next <- lock gate take
            with ex ->
                // The next offer starts a drain again
                lock gate (fun () ->
                    running <- ValueNone
                    draining <- false
                    quiet ())

                log "the job queue stopped" ex
        }

    let offer (graph: ProjectGraph) (path: string) =
        if not (ReactivePlan.isSignature path) then
            let key = { Graph = graph; Path = path }

            let struct (cancel, start) =
                lock gate (fun () ->
                    if disposed || not (attached.ContainsKey graph) then
                        struct (null, false)
                    else
                        if queued.Add key then
                            queue.Enqueue key

                        let start = not draining
                        draining <- true

                        let cancel =
                            match running with
                            | ValueSome(struct (k, cts)) when k.Same key -> cts
                            | _ -> null

                        struct (cancel, start))

            if not (isNull cancel) then
                try
                    cancel.Cancel()
                with :? ObjectDisposedException ->
                    ()

            if start then
                Task.Run(fun () -> drain ()) |> ignore

    /// An analysed graph's whole-check hook. On the uses flight's thread: keeps the results while the slot has room,
    /// replacing an older version's, and offers the file either way.
    let hookFor (graph: ProjectGraph) : string -> int64 -> FSharpCheckFileResults -> unit =
        fun path version results ->
            let key = { Graph = graph; Path = path }

            lock gate (fun () ->
                if not disposed then
                    slot.RemoveAll(fun (struct (k, v, _)) -> v <= version && k.Same key) |> ignore

                    if slot.Count < 2 then
                        slot.Add(struct (key, version, results)))

            offer graph path

    /// Graph thread: a declaration of the file was published; the offer waits for every effect of the pump
    let onChecked (graph: ProjectGraph) (path: string) =
        let key = { Graph = graph; Path = path }

        if not (Volatile.Read &disposed) && afterChecked.Add key then
            GraphTurn.afterPump host (fun () ->
                afterChecked.Remove key |> ignore
                offer graph path)

    /// Graph thread: subscribes to an analysed graph's checks and registers its whole-check hook, once. True while it is
    /// attached.
    let attach (graph: ProjectGraph) : bool =
        if Volatile.Read &disposed || not (ReactivePlan.referencesRanvier graph) then
            false
        elif lock gate (fun () -> attached.ContainsKey graph) then
            true
        else
            let subscription = graph.Checked.Subscribe(fun (_, path) -> onChecked graph path)
            graph.OnWholeCheck(Some(hookFor graph))

            let kept =
                lock gate (fun () ->
                    if not disposed then
                        attached[graph] <- subscription

                    not disposed)

            if not kept then
                subscription.Dispose()
                graph.OnWholeCheck None

            kept

    /// Graph thread: attaches the graph if it is analysed and offers each of its files whose result is settled
    let queueGraph (graph: ProjectGraph) =
        if attach graph then
            for path in workspace.FilesOf graph do
                if not (ReactivePlan.isSignature path) then
                    match (try graph.TrySettledDiagnostics path with _ -> ValueNone) with
                    | ValueSome _ -> offer graph path
                    | ValueNone -> ()

    /// Graph thread. Queues every file of every analysed project that TrySettledDiagnostics finds settled.
    member _.QueueAll() : unit =
        for graph in workspace.Projects do
            queueGraph graph

    /// A project loaded (where Server.fs calls publisher.Loaded): attaches it, if analysed, and queues its settled files.
    /// Any thread.
    member internal _.Loaded(graph: ProjectGraph) : unit =
        if not (Volatile.Read &disposed) then
            try
                host.Post(fun () -> queueGraph graph)
            with :? ObjectDisposedException ->
                ()

    /// The last complete graph of a project, if one was built
    member _.GraphOf(graph: ProjectGraph) : ReactiveGraph voption =
        lock gate (fun () ->
            match graphs.TryGetValue graph with
            | true, g -> ValueSome g
            | _ -> ValueNone)

    /// Completes when no job is queued or running, once the posts and settle steps made before the call have offered
    /// their files
    member internal _.Idle() : Task =
        task {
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

    /// How many units have a fragment, over every file of every graph
    member internal _.FragmentCount: int =
        lock gate (fun () ->
            files.Values
            |> Seq.sumBy (fun byPath ->
                byPath.Values
                |> Seq.sumBy (fun f -> f.Units |> Array.sumBy (fun u -> if u.Fragment.IsSome then 1 else 0))))

    member internal _.WorkerAlive: bool = worker.Alive

    /// Test-only: every walk waits on the gate before it starts, holding no lock
    member internal _.HoldWalks(gate: ManualResetEventSlim) : unit = Volatile.Write(&held, gate)

    /// Cancels the jobs, unsubscribes and clears the hooks, drops the fragments and graphs, and joins the worker
    member _.Dispose() =
        let undo =
            lock gate (fun () ->
                if disposed then
                    ValueNone
                else
                    Volatile.Write(&disposed, true)
                    let undo = [ for KeyValue(graph, subscription) in attached -> graph, subscription ]
                    attached.Clear()
                    files.Clear()
                    graphs.Clear()
                    unjoined.Clear()
                    slot.Clear()
                    queue.Clear()
                    queued.Clear()
                    quiet ()
                    ValueSome undo)

        match undo with
        | ValueNone -> ()
        | ValueSome undo ->
            try
                lifetime.Cancel()
            with ex ->
                log "cancelling the jobs failed" ex

            for graph, subscription in undo do
                subscription.Dispose()
                graph.OnWholeCheck None

            if not (worker.Stop(TimeSpan.FromSeconds 5.)) then
                eprintfn "[ranvierautocomplete] Ranvier analysis: the rfs-reactive worker did not stop within 5 s"

    interface IDisposable with
        member this.Dispose() = this.Dispose()
