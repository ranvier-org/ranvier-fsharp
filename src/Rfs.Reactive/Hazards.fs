/// The hazard diagnostics over a ReactiveGraph (spec §2 Goal 4, §6.5 and §6.6): H1 feedback write (RVR001), H2
/// unbatched double wake (RVR002) and H3 dead write (RVR003). Violated and Proven are proven claims; where the graph
/// cannot see, the verdict is Unknown.
module Rfs.Reactive.Hazards

open System.Collections.Generic
open Rfs.Reactive.Queries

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
        /// H1: the computation the write feeds back into. H2: the first write, then the effect or binding that runs twice.
        Related: Site list
    }

let private infoOf (graph: ReactiveGraph) (n: Site) : NodeInfo option =
    match graph.Nodes.TryGetValue n with
    | true, info -> Some info
    | _ -> None

let private nameOf (graph: ReactiveGraph) (n: Site) =
    match infoOf graph n with
    | Some i -> i.Name
    | None -> $"node at line {n.Line}"

let private hasReaders (graph: ReactiveGraph) (n: Site) =
    match graph.Readers.TryGetValue n with
    | true, rs -> not rs.IsEmpty
    | _ -> false

let private kindWord (kind: NodeKind) =
    match kind with
    | Effect -> "effect"
    | Memo -> "memo"
    | AsyncValue -> "async value"
    | Boundary -> "boundary"
    | Editable -> "editable"
    | Signal -> "signal"
    | Binding -> "binding"

/// The kind of a node as a word, "computation" when the graph has no info for it.
let private wordFor (graph: ReactiveGraph) (n: Site) =
    match infoOf graph n with
    | Some i -> kindWord i.Kind
    | None -> "computation"

/// A node the graph has no info for cannot be vouched for, so it counts as unclean.
let private unclean (graph: ReactiveGraph) (n: Site) =
    match infoOf graph n with
    | Some i -> i.Escapes || i.UnknownReaders || i.Many
    | None -> true

/// The effects and bindings among the reached nodes: the computations a write wakes.
let private effectsIn (graph: ReactiveGraph) (reached: HashSet<Site>) =
    reached
    |> Seq.filter (fun r -> infoOf graph r |> Option.exists (fun i -> i.Kind = Effect || i.Kind = Binding))
    |> Set.ofSeq

// ---------- H1 ----------

/// Whether the write runs inside the tracked body of the computation, through calls.
let private runsIn (c: Site) (w: WriteInfo) =
    w.Writer = Some c || List.contains (InTracked c) w.Contexts

/// Whether the write may run in code the graph cannot see.
let private unseen (w: WriteInfo) =
    w.MayRunUnseen || List.contains UnknownContext w.Contexts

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

        match graph.Readers.TryGetValue node with
        | true, rs ->
            for r, _ in rs do
                add r
        | _ -> ()

        for w in graph.Writes do
            if runsIn node w then
                if w.TargetUnknown then
                    unnamedWrite <- true

                for t in w.Targets do
                    add t

    region, unnamedWrite

let private feedback (graph: ReactiveGraph) (w: WriteInfo) (c: Site) (n: Site) : Hazard option =
    match infoOf graph n, infoOf graph c with
    | Some target, Some computation ->
        let loose = reach graph false true [ n ]

        let verdict =
            if not (loose.Contains c) then
                if computation.ReadsUnknown then
                    Some(Verdict.Unknown $"the {kindWord computation.Kind} has reads the graph cannot resolve")
                else
                    None
            else
                // A computation other than an effect or a binding computes only when something pulls it.
                let pulled =
                    computation.Kind = Effect
                    || computation.Kind = Binding
                    || not (effectsIn graph (reach graph true true [ c ])).IsEmpty

                let strict = reach graph true true [ n ]

                let violated =
                    w.Certainty = Must
                    && w.Targets = [ n ]
                    && not w.TargetUnknown
                    && w.Value = AlwaysDiffers
                    && not target.CustomComparer
                    && strict.Contains c

                // A run's reads are the next run's edges (Ranvier keeps a previous run's): a run that writes n before
                // its read of n wakes nothing, unless an earlier run read n. A read before the write, of n or of a node
                // on a Must path from n into C, gives each run that edge. Another waker gives it from C's second run
                // on: a node with a Must edge into C that the change of n does not reach (a memo between n and C
                // changes only through n), and that may change apart from C.
                let onPath (r: Site) =
                    r = n || (strict.Contains r && (reach graph true true [ r ]).Contains c)

                // A write that runs only in C's own runs may be one C's first run skips, and then nothing runs C again.
                let outsideC (w': WriteInfo) =
                    w'.MayRunUnseen || w'.Contexts |> List.exists (fun ctx -> ctx <> InTracked c)

                // One instance, changed by a write outside C, or escaped while outside code can set it: a memo, an
                // async value or a boundary changes only through what it reads. A node that stands for many instances
                // may change in another instance than the one C reads.
                let mayChange (m: Site) =
                    match infoOf graph m with
                    | Some i when not i.Many ->
                        (i.Escapes && (i.Kind = Signal || i.Kind = Editable))
                        || graph.Writes |> List.exists (fun w' -> List.contains m w'.Targets && outsideC w')
                    | _ -> false

                let ordered =
                    List.exists onPath w.ReadBefore
                    || graph.Readers
                       |> Seq.exists (fun (KeyValue(m, rs)) ->
                           m <> n && List.contains (c, Must) rs && not (loose.Contains m) && mayChange m)

                if violated && not pulled then
                    Some(Verdict.Unknown $"nothing pulls the {kindWord computation.Kind}, so it may never run")
                elif violated && not ordered then
                    Some(
                        Verdict.Unknown
                            $"the write may run before the {kindWord computation.Kind} reads `{target.Name}`, and nothing else is shown to wake it"
                    )
                elif violated then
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

                        // Another write to the node in the loop, or one from a context the graph cannot see: the node
                        // may change on every run. A write whose target the graph cannot name needs a reference to
                        // the node, which makes it Escape (checked below) unless a project call passes it.
                        // Written from code the graph cannot see (a closure handed to opaque code, a public function, a
                        // batch around the write does not change that), which may run inside the loop.
                        let unseenWritten =
                            graph.Writes
                            |> List.filter unseen
                            |> List.collect (fun w' -> w'.Targets)
                            |> Set.ofList

                        // What a node written from unseen code may wake joins the loop: its writes count as well.
                        let scanned =
                            HashSet<Site>(Seq.append region (reach graph false true unseenWritten))

                        let others =
                            graph.Writes
                            |> List.exists (fun w' ->
                                w'.At <> w.At
                                && List.contains n w'.Targets
                                && (unseen w' || scanned |> Seq.exists (fun k -> runsIn k w')))

                        let othersUnnamed =
                            graph.Writes
                            |> List.exists (fun w' ->
                                w'.At <> w.At && w'.TargetUnknown && scanned |> Seq.exists (fun k -> runsIn k w'))

                        if target.CustomComparer then
                            Some(Verdict.Unknown $"`{target.Name}` has a custom comparer")
                        elif readSites.Length <> reads.Length then
                            Some(Verdict.Unknown "the written value reads a node the graph cannot resolve")
                        elif w.MayRepeat then
                            Some(Verdict.Unknown "the write may run more than once in one run")
                        elif others || othersUnnamed then
                            Some(Verdict.Unknown "the loop writes the node more than once")
                        elif unnamedWrite then
                            Some(Verdict.Unknown "a computation the write wakes writes a node the graph cannot name")
                        elif readSites |> List.exists (fun r -> region.Contains r || unseenWritten.Contains r) then
                            Some(Verdict.Unknown "the written value reads a node the loop changes")
                        elif not graph.Complete then
                            Some(Verdict.Unknown "the graph is incomplete")
                        elif Seq.append region (c :: readSites) |> Seq.exists (unclean graph) then
                            Some(Verdict.Unknown "a node in the loop escapes, stands for many instances or has readers the graph cannot see")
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

let private contains (outer: Site) (inner: Site) =
    outer.File = inner.File
    && (outer.Line, outer.Column) <= (inner.Line, inner.Column)
    && (inner.EndLine, inner.EndColumn) <= (outer.EndLine, outer.EndColumn)

/// The hazard of writing w1 then w2 in one block, if the pair may have one.
let private pair (graph: ReactiveGraph) (w1: WriteInfo) (w2: WriteInfo) : Hazard option =
    match w1.Targets, w2.Targets with
    | [ n1 ], [ n2 ] when n1 <> n2 ->
        // An effect created in the block after the first write does not exist when the first write flushes.
        let exists (e: Site) =
            not (contains w1.Block e && order e > order w1.At)

        let effects (strict: bool) (allowAsync: bool) (n: Site) =
            effectsIn graph (reach graph strict allowAsync [ n ]) |> Set.filter exists

        let strictBoth = Set.intersect (effects true false n1) (effects true false n2)
        let looseBoth = Set.intersect (effects false true n1) (effects false true n2)

        let known =
            w1.Contexts = [ TopLevel ] && w2.Contexts = [ TopLevel ]

        // Writes whose only context is TopLevel run from the entry point, after every file's initialisation: an effect
        // created there exists when they run. One created anywhere else may not exist yet (the entry point may call the
        // function that creates it after the writes), and then it runs once.
        let existsFirst (e: Site) =
            infoOf graph e |> Option.exists (fun i -> i.CreatedAtInit)

        let verdict, effect =
            match strictBoth |> Seq.tryFind existsFirst, Seq.tryHead strictBoth, Seq.tryHead looseBoth with
            | Some e, _, _ when known -> Some Verdict.Violated, Some e
            | _, Some e, _ when known -> Some(Verdict.Unknown "the effect may not exist yet when the first write runs"), Some e
            | _, Some e, _ -> Some(Verdict.Unknown "the caller context of the writes is unknown"), Some e
            | _, None, Some e ->
                Some(
                    Verdict.Unknown
                        $"a path to the {wordFor graph e} is conditional, passes an async value or crosses many instances"
                ),
                Some e
            | _, None, None -> None, None

        // A post off the owning graph's thread is queued, and coalesces with later posts into one drain: the graph
        // cannot see the thread, so it cannot prove the writes flush apart.
        let verdict =
            match verdict with
            | Some Verdict.Violated when w1.Posted || w2.Posted ->
                Some(Verdict.Unknown "a post off the graph's thread is queued, and may flush with the other write")
            | v -> v

        match verdict, effect with
        | Some v, Some e ->
            Some
                { Code = "RVR002"
                  At = w2.At
                  Message =
                    $"Unbatched writes: if `{nameOf graph n1}` and `{nameOf graph n2}` both change, the {wordFor graph e} at line {e.Line} runs twice and sees the state in between. Wrap the writes in `batch`."
                  Verdict = v
                  Related = [ w1.At; e ] }
        | _ -> None
    | _ -> None

let private h2 (graph: ReactiveGraph) : Hazard list =
    // Both writes run on every run of their block. Contexts of exactly [TopLevel] can be Violated; contexts that
    // include UnknownContext give Unknown (the callers are unseen); anything else, such as [InBatch] or
    // [TopLevel; InBatch], gives no hazard, as the rule leaves it.
    let eligible (w: WriteInfo) =
        w.Certainty = Must
        && not w.TargetUnknown
        && (w.Contexts = [ TopLevel ] || List.contains UnknownContext w.Contexts)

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
    let targetsClean (w: WriteInfo) =
        graph.Complete
        && not w.TargetUnknown
        && w.Targets
           |> List.forall (fun n ->
               match infoOf graph n with
               | Some i -> not i.Escapes && not i.UnknownReaders && not (hasReaders graph n)
               | None -> false)

    [ for w in graph.Writes do
          for n in List.distinct w.Targets do
              match infoOf graph n with
              | Some info when not (hasReaders graph n) ->
                  let verdict =
                      if targetsClean w then
                          Verdict.Violated
                      elif info.Escapes then
                          Verdict.Unknown $"`{info.Name}` escapes, so it may be read where the graph cannot see"
                      elif info.UnknownReaders then
                          Verdict.Unknown $"`{info.Name}` may be read by a computation the graph cannot see"
                      elif w.TargetUnknown then
                          Verdict.Unknown "the write may also have a target the graph cannot name"
                      elif w.Targets.Length > 1 then
                          Verdict.Unknown "the write has several targets, and another may be read"
                      else
                          Verdict.Unknown "the graph is incomplete"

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
