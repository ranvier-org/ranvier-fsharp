/// The hazard diagnostics over a ReactiveGraph (spec §2 Goal 4, §6.5 and §6.6): H1 feedback write (RVR001), H2
/// unbatched double wake (RVR002) and H3 dead write (RVR003). Violated and Proven are proven claims; where the graph
/// cannot see, the verdict is Unknown.
module Rfs.Reactive.Hazards

open System.Collections.Generic

/// What the graph proves about a hazard.
[<RequireQualifiedAccess>]
type Verdict =
    /// The safe side is proven: the hazard cannot happen.
    | Proven
    /// The hazard happens, under the value conditions its message states.
    | Violated
    /// The graph cannot tell. Nothing is published for it.
    | Unknown of why: string

type Hazard =
    {
        /// RVR001 (H1), RVR002 (H2) or RVR003 (H3).
        Code: string
        /// The write the hazard is reported on.
        At: Site
        Message: string
        Verdict: Verdict
        /// H1: the computation the write feeds back into. H2: the first write, then the effect that runs twice.
        Related: Site list
    }

let private order (s: Site) =
    s.File, s.Line, s.Column, s.EndLine, s.EndColumn

let private readersOf (graph: ReactiveGraph) (n: Site) : (Site * Certainty) list =
    match graph.Readers.TryGetValue n with
    | true, rs -> rs
    | _ -> []

let private infoOf (graph: ReactiveGraph) (n: Site) : NodeInfo option =
    match graph.Nodes.TryGetValue n with
    | true, info -> Some info
    | _ -> None

let private nameOf (graph: ReactiveGraph) (n: Site) =
    match infoOf graph n with
    | Some i -> i.Name
    | None -> $"node at line {n.Line}"

let private kindWord (kind: NodeKind) =
    match kind with
    | Effect -> "effect"
    | Memo -> "memo"
    | AsyncValue -> "async value"
    | Boundary -> "boundary"
    | Editable -> "editable"
    | Signal -> "signal"

/// A node the graph has no info for cannot be vouched for, so it counts as unclean.
let private unclean (graph: ReactiveGraph) (n: Site) =
    match infoOf graph n with
    | Some i -> i.Escapes || i.UnknownReaders
    | None -> true

/// The nodes reachable from start through at least one reader edge. Every computation that is not an effect passes
/// reachability on and an effect ends a path, as in the lenses. With strict, only Must edges are followed and only
/// nodes with Many = false are entered, start included: the paths a single run has. Without allowAsync a path does
/// not pass an async value.
let private walk (graph: ReactiveGraph) (strict: bool) (allowAsync: bool) (start: Site) : HashSet<Site> =
    let reached = HashSet<Site>()
    let queue = Queue<Site>()

    let usable (n: Site) =
        match infoOf graph n with
        | Some i -> not (strict && i.Many) && (allowAsync || i.Kind <> AsyncValue)
        | None -> false

    if strict && not (usable start) then
        reached
    else
        queue.Enqueue start

        while queue.Count > 0 do
            for r, certainty in readersOf graph (queue.Dequeue()) do
                if (certainty = Must || not strict) && usable r && reached.Add r then
                    if infoOf graph r |> Option.exists (fun i -> i.Kind <> Effect) then
                        queue.Enqueue r

        reached

// ---------- H1 ----------

/// Whether the write runs inside the tracked body of the computation, through calls. A write that reaches the body only
/// through code the graph cannot see needs a reference to its node there, and that makes the node Escape, which a
/// Proven verdict already rules out.
let private runsIn (c: Site) (w: WriteInfo) =
    w.Writer = Some c || List.contains (InTracked c) w.Contexts

/// What a change of n can touch: the computations that read it, the nodes those computations write, and what reads
/// those. The flag is set when a computation reached writes a node the graph cannot name.
let private feedbackRegion (graph: ReactiveGraph) (n: Site) : HashSet<Site> * bool =
    let region = HashSet<Site>([ n ])
    let queue = Queue<Site>([ n ])
    let mutable unnamedWrite = false

    let add (s: Site) =
        if region.Add s then
            queue.Enqueue s

    while queue.Count > 0 do
        let node = queue.Dequeue()

        for r, _ in readersOf graph node do
            add r

        for w in graph.Writes do
            if w.Writer = Some node || List.contains (InTracked node) w.Contexts then
                if w.TargetUnknown then
                    unnamedWrite <- true

                for t in w.Targets do
                    add t

    region, unnamedWrite

let private feedback (graph: ReactiveGraph) (w: WriteInfo) (c: Site) (n: Site) : Hazard option =
    match infoOf graph n, infoOf graph c with
    | Some target, Some computation ->
        let loose = walk graph false true n

        let verdict =
            if not (loose.Contains c) then
                if computation.ReadsUnknown then
                    Some(Verdict.Unknown $"the {kindWord computation.Kind} has reads the graph cannot resolve")
                else
                    None
            else
                let strict = walk graph true true n

                let violated =
                    w.Certainty = Must
                    && w.Targets = [ n ]
                    && not w.TargetUnknown
                    && w.Value = AlwaysDiffers
                    && not target.CustomComparer
                    && strict.Contains c

                if violated then
                    Some Verdict.Violated
                else
                    match w.Value with
                    | AlwaysDiffers -> Some(Verdict.Unknown "the write or a read edge on the path is conditional")
                    | Computed(_, true) -> Some(Verdict.Unknown "the written value calls code the graph cannot see")
                    | Computed(reads, false) ->
                        let region, unnamedWrite = feedbackRegion graph n

                        let readSites =
                            reads
                            |> List.choose (function
                                | Node s -> Some s
                                | _ -> None)

                        let others =
                            graph.Writes
                            |> List.exists (fun w' ->
                                w'.At <> w.At
                                && (w'.TargetUnknown || List.contains n w'.Targets)
                                && runsIn c w')

                        if target.CustomComparer then
                            Some(Verdict.Unknown $"`{target.Name}` has a custom comparer")
                        elif readSites.Length <> reads.Length then
                            Some(Verdict.Unknown "the written value reads a node the graph cannot resolve")
                        elif others then
                            Some(Verdict.Unknown "the run writes the node more than once")
                        elif unnamedWrite then
                            Some(Verdict.Unknown "a computation the write wakes writes a node the graph cannot name")
                        elif readSites |> List.exists region.Contains then
                            Some(Verdict.Unknown "the written value reads a node the loop changes")
                        elif not graph.Complete then
                            Some(Verdict.Unknown "the graph is incomplete")
                        elif Seq.append region (c :: readSites) |> Seq.exists (unclean graph) then
                            Some(Verdict.Unknown "a node in the loop escapes or has readers the graph cannot see")
                        else
                            Some Verdict.Proven

        verdict
        |> Option.map (fun v ->
            { Code = "RVR001"
              At = w.At
              Message =
                $"Feedback write: if `{target.Name}` changes on every run, the {kindWord computation.Kind} at line {c.Line} runs again forever."
              Verdict = v
              Related = [ c ] })
    | _ -> None

let private h1 (graph: ReactiveGraph) : Hazard list =
    [ for w in graph.Writes do
          match w.Writer with
          | Some c ->
              for n in List.distinct w.Targets do
                  match feedback graph w c n with
                  | Some h -> yield h
                  | None -> ()
          | None -> () ]

// ---------- H2 ----------

let private effectsIn (graph: ReactiveGraph) (reached: HashSet<Site>) =
    reached |> Seq.filter (fun r -> infoOf graph r |> Option.exists (fun i -> i.Kind = Effect)) |> Set.ofSeq

/// The hazard of writing w1 then w2 in one block, if the pair may have one.
let private pair (graph: ReactiveGraph) (w1: WriteInfo) (w2: WriteInfo) : Hazard option =
    match w1.Targets, w2.Targets with
    | [ n1 ], [ n2 ] when n1 <> n2 ->
        let strictBoth =
            Set.intersect
                (effectsIn graph (walk graph true false n1))
                (effectsIn graph (walk graph true false n2))

        let looseBoth =
            Set.intersect
                (effectsIn graph (walk graph false true n1))
                (effectsIn graph (walk graph false true n2))

        let unseen = List.contains UnknownContext w1.Contexts || List.contains UnknownContext w2.Contexts

        let verdict, effect =
            match Seq.tryHead strictBoth, Seq.tryHead looseBoth with
            | Some e, _ when unseen -> Some(Verdict.Unknown "the caller context of the writes is unknown"), Some e
            | Some e, _ -> Some Verdict.Violated, Some e
            | None, Some e ->
                Some(Verdict.Unknown "a path to the effect is conditional, passes an async value or crosses many instances"),
                Some e
            | None, None -> None, None

        match verdict, effect with
        | Some v, Some e ->
            Some
                { Code = "RVR002"
                  At = w2.At
                  Message =
                    $"Unbatched writes: if `{nameOf graph n1}` and `{nameOf graph n2}` both change, the effect at line {e.Line} runs twice and sees the state in between. Wrap the writes in `batch`."
                  Verdict = v
                  Related = [ w1.At; e ] }
        | _ -> None
    | _ -> None

let private h2 (graph: ReactiveGraph) : Hazard list =
    let eligible (w: WriteInfo) =
        w.Certainty = Must
        && not w.TargetUnknown
        // A write that may run in a batch or a tracked body is not this hazard.
        && not w.Contexts.IsEmpty
        && w.Contexts |> List.forall (fun c -> c = TopLevel || c = UnknownContext)

    let rank (h: Hazard) =
        match h.Verdict with
        | Verdict.Violated -> 0
        | _ -> 1

    graph.Writes
    |> List.filter eligible
    |> List.groupBy (fun w -> w.Block)
    |> List.collect (fun (_, writes) ->
        let writes = writes |> List.sortBy (fun w -> order w.At)

        [ for i, w2 in List.indexed writes do
              // One report per second write: the earliest first write that pairs it, a violated one before an unknown one.
              let candidates = writes |> List.take i |> List.choose (fun w1 -> pair graph w1 w2)

              match candidates |> List.sortBy rank |> List.tryHead with
              | Some h -> yield h
              | None -> () ])

// ---------- H3 ----------

let private h3 (graph: ReactiveGraph) : Hazard list =
    [ for w in graph.Writes do
          for n in List.distinct w.Targets do
              match infoOf graph n with
              | Some info when (readersOf graph n).IsEmpty ->
                  let verdict =
                      if info.Escapes then
                          Verdict.Unknown $"`{info.Name}` escapes, so it may be read where the graph cannot see"
                      elif info.UnknownReaders then
                          Verdict.Unknown $"`{info.Name}` may be read by a computation the graph cannot see"
                      elif not graph.Complete then
                          Verdict.Unknown "the graph is incomplete"
                      else
                          Verdict.Violated

                  yield
                      { Code = "RVR003"
                        At = w.At
                        Message = $"Dead write: nothing reads `{info.Name}` reactively, so this write wakes nothing."
                        Verdict = verdict
                        Related = [] }
              | _ -> () ]

/// Every hazard of the graph: all three kinds, with a verdict each, in source order.
let all (graph: ReactiveGraph) : Hazard list =
    h1 graph @ h2 graph @ h3 graph
    |> List.sortBy (fun h -> order h.At, h.Code)
