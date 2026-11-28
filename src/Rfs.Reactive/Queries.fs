/// The lens queries over a ReactiveGraph and the text of the two lenses (spec §2, Goals 2 and 3). Counts are "may"
/// counts. A lens states "wakes nothing", a timing or a count only when the graph proves it: where the graph cannot
/// see, it says "+ unknown" or leaves the timing out.
module Rfs.Reactive.Queries

open System
open System.Collections.Generic

/// When the effects a write wakes run.
type Timing =
    | Now
    | EndOfBatch
    | AfterUpdate
    | TimingUnknown

type WriteLens =
    { At: Site
      /// The effects the write may wake, directly or through computations.
      Effects: Site list
      /// The bindings the write may run, directly or through computations.
      Bindings: Site list
      /// The computations that lie on a path from the write's targets to one of Effects or Bindings: memos, async
      /// values, boundaries and editables.
      Memos: Site list
      /// TimingUnknown when there are no effects and no bindings, when a path passes an async value, or when the
      /// contexts disagree or include one the graph cannot see.
      Timing: Timing
      /// Something the graph cannot see is reachable from the write, so the counts may be short.
      Unknown: bool
      WakesNothing: bool }

type WakeLens =
    { At: Site
      /// The writable nodes (signals and editables) the computation may be woken by, through any computations.
      Signals: Site list
      /// Every write that may target one of Signals.
      WriteSites: Site list
      /// The signal set or the write-site set may be incomplete: the computation or a computation upstream has a read
      /// the graph cannot resolve, an upstream writable node escapes (so it may be written where the graph cannot
      /// see), or the graph is not Complete.
      Unknown: bool }

/// The sort key of a site: file, then position.
let order (s: Site) =
    s.File, s.Line, s.Column, s.EndLine, s.EndColumn

let private sorted (sites: seq<Site>) =
    sites |> Seq.distinct |> Seq.sortBy order |> List.ofSeq

let private inFile (file: string) (s: Site) =
    String.Equals(IO.Path.GetFullPath s.File, IO.Path.GetFullPath file, StringComparison.OrdinalIgnoreCase)

let private readersOf (graph: ReactiveGraph) (n: Site) : Site list =
    match graph.Readers.TryGetValue n with
    | true, rs -> rs |> List.map fst
    | _ -> []

let private kindOf (graph: ReactiveGraph) (n: Site) : NodeKind option =
    match graph.Nodes.TryGetValue n with
    | true, info -> Some info.Kind
    | _ -> None

/// A node that ends a path: an effect or a binding.
let private isEnd (graph: ReactiveGraph) (n: Site) =
    match kindOf graph n with
    | Some Effect
    | Some Binding -> true
    | _ -> false

let private isEffect (graph: ReactiveGraph) (n: Site) = kindOf graph n = Some Effect

let private isBinding (graph: ReactiveGraph) (n: Site) = kindOf graph n = Some Binding

/// A node the graph has no info for counts as flagged: it cannot be vouched for.
let private flagged (graph: ReactiveGraph) (f: NodeInfo -> bool) (n: Site) =
    match graph.Nodes.TryGetValue n with
    | true, info -> f info
    | _ -> true

/// Every node reached from starts through at least one reader edge. Effects and bindings end a path; every other
/// computation passes on. With strict, only Must edges are followed and only nodes with Many = false are entered,
/// the starts included: the paths one run has. Without allowAsync a path does not pass an async value. A node
/// with no NodeInfo is passed
/// on unless strict, where it cannot be vouched for.
let reach (graph: ReactiveGraph) (strict: bool) (allowAsync: bool) (starts: seq<Site>) : HashSet<Site> =
    let reached = HashSet<Site>()
    let queue = Queue<Site>()

    let usable n =
        match graph.Nodes.TryGetValue n with
        | true, i -> not (strict && i.Many) && (allowAsync || i.Kind <> AsyncValue)
        | _ -> not strict

    for s in starts do
        if not strict || usable s then
            queue.Enqueue s

    while queue.Count > 0 do
        let n = queue.Dequeue()

        for r, certainty in (match graph.Readers.TryGetValue n with
                             | true, rs -> rs
                             | _ -> []) do
            if (certainty = Must || not strict) && usable r && reached.Add r && not (isEnd graph r) then
                queue.Enqueue r

    reached

let private timingOf (contexts: Context list) : Timing =
    let all p =
        not contexts.IsEmpty && List.forall p contexts

    if all ((=) TopLevel) then Now
    elif all ((=) InBatch) then EndOfBatch
    elif all (function
        | InTracked _ -> true
        | _ -> false) then AfterUpdate
    else TimingUnknown

let private writeLens (graph: ReactiveGraph) (w: WriteInfo) : WriteLens =
    // Every node a target reaches through at least one edge. Effects and bindings end a path; every other computation
    // passes on.
    let reached = reach graph false true w.Targets

    let effects = reached |> Seq.filter (isEffect graph) |> List.ofSeq
    let bindings = reached |> Seq.filter (isBinding graph) |> List.ofSeq

    // The computations among the reached nodes that lead to an effect or a binding.
    let leads = HashSet<Site>()
    let mutable changed = true

    let leadsOn n =
        readersOf graph n
        |> List.exists (fun r -> reached.Contains r && (isEnd graph r || leads.Contains r))

    while changed do
        changed <- false

        for n in reached do
            if not (isEnd graph n) && not (leads.Contains n) && leadsOn n then
                leads.Add n |> ignore
                changed <- true

    let unknown =
        w.TargetUnknown
        || not graph.Complete
        || Seq.append w.Targets reached
           |> Seq.exists (flagged graph (fun i -> i.Escapes || i.UnknownReaders))

    let throughAsync = leads |> Seq.exists (fun n -> kindOf graph n = Some AsyncValue)

    { At = w.At
      Effects = sorted effects
      Bindings = sorted bindings
      Memos = sorted leads
      Timing =
        if (effects.IsEmpty && bindings.IsEmpty) || throughAsync then
            TimingUnknown
        else
            timingOf w.Contexts
      Unknown = unknown
      WakesNothing = effects.IsEmpty && bindings.IsEmpty && not unknown }

/// The write lenses of the writes in file, in source order.
let writeLenses (graph: ReactiveGraph) (file: string) : WriteLens list =
    graph.Writes
    |> List.filter (fun w -> inFile file w.At)
    |> List.sortBy (fun w -> order w.At)
    |> List.map (writeLens graph)

let private isWritable k = k = Signal || k = Editable

let private wakeLens (graph: ReactiveGraph) (upstream: Dictionary<Site, Site list>) (at: Site) : WakeLens =
    let signals = HashSet<Site>()
    let passed = HashSet<Site>()
    let queue = Queue<Site>()
    queue.Enqueue at

    // Upstream through every computation that is not an effect. An editable is both counted and passed through: its
    // seed re-runs while it is unedited.
    while queue.Count > 0 do
        match upstream.TryGetValue(queue.Dequeue()) with
        | true, preds ->
            for p in preds do
                match kindOf graph p with
                | Some k when isWritable k ->
                    signals.Add p |> ignore

                    if k = Editable && passed.Add p then
                        queue.Enqueue p
                | Some Effect -> ()
                | _ -> if passed.Add p then queue.Enqueue p
        | _ -> ()

    let writeSites =
        graph.Writes
        |> List.filter (fun w -> w.Targets |> List.exists signals.Contains)
        |> List.map (fun w -> w.At)

    let unknown =
        not graph.Complete
        || flagged graph (fun i -> i.ReadsUnknown) at
        || passed |> Seq.exists (flagged graph (fun i -> i.ReadsUnknown))
        || signals |> Seq.exists (flagged graph (fun i -> i.Escapes))

    { At = at
      Signals = sorted signals
      WriteSites = sorted writeSites
      Unknown = unknown }

/// One wake lens per memo, effect, async value, boundary and editable node created in file, in source order. A binding
/// has none.
let wakeLenses (graph: ReactiveGraph) (file: string) : WakeLens list =
    // Node -> the nodes it is read from, inverted from Readers.
    let upstream = Dictionary<Site, Site list>()

    for KeyValue(source, readers) in graph.Readers do
        for reader, _ in readers do
            match upstream.TryGetValue reader with
            | true, preds -> upstream[reader] <- source :: preds
            | _ -> upstream[reader] <- [ source ]

    [ for KeyValue(site, info) in graph.Nodes do
          if inFile file site then
              match info.Kind with
              | Memo
              | Effect
              | AsyncValue
              | Boundary
              | Editable -> yield site
              | Signal
              | Binding -> () ]
    |> List.sortBy order
    |> List.map (wakeLens graph upstream)

module LensText =
    let private count (n: int) (noun: string) =
        if n = 1 then $"{n} {noun}" else $"{n} {noun}s"

    let private withUnknown (unknown: bool) (text: string) =
        if unknown then text + " + unknown" else text

    /// The segments of the text of a write lens, each with the sites it links to (none for an unlinked segment).
    let writeParts (lens: WriteLens) : (string * Site list) list =
        if lens.WakesNothing then
            [ "wakes nothing", [] ]
        else
            let parts =
                [ if not lens.Effects.IsEmpty || lens.Bindings.IsEmpty then
                      yield "may run " + count lens.Effects.Length "effect", lens.Effects

                  if not lens.Bindings.IsEmpty then
                      yield "updates " + count lens.Bindings.Length "binding", lens.Bindings

                  if not lens.Memos.IsEmpty then
                      yield "via " + count lens.Memos.Length "memo", []

                  match lens.Timing with
                  | Now -> yield "now", []
                  | EndOfBatch -> yield "at end of batch", []
                  | AfterUpdate -> yield "after the current update", []
                  | TimingUnknown -> () ]

            [ for i, part in List.indexed parts do
                  if i > 0 then
                      yield " · ", []

                  yield part
              if lens.Unknown then
                  yield " + unknown", [] ]

    /// The text of a write lens.
    let write (lens: WriteLens) : string =
        String.concat "" (List.map fst (writeParts lens))

    /// The text of a wake lens.
    let wake (lens: WakeLens) : string =
        "woken by "
        + count lens.Signals.Length "signal"
        + " · "
        + count lens.WriteSites.Length "write site"
        |> withUnknown lens.Unknown
