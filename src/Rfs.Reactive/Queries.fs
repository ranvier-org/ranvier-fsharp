/// The lens and hint queries over a ReactiveGraph and their text (spec §2, Goals 2 and 3; hint display design §5.3,
/// §5.4). Counts are "may" counts. A lens states "wakes nothing", a timing or a count only when the graph proves it:
/// where the graph cannot see, it says "+ unknown" or leaves the timing out.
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
      WakesNothing: bool
      /// The reasons behind Unknown (design §5.4), in rule order: one per rule that fired, but one per node for the
      /// escape and unseen-reader rules and one per field for ruling 3's; empty iff not Unknown.
      Why: string list }

type WakeLens =
    { At: Site
      /// The writable nodes (signals and editables) the computation may be woken by, through any computations.
      Signals: Site list
      /// Every write that may target one of Signals.
      WriteSites: Site list
      /// The signal set or the write-site set may be incomplete: the computation or a computation upstream has a read
      /// the graph cannot resolve, an upstream writable node escapes (so it may be written where the graph cannot
      /// see), or the graph is not Complete.
      Unknown: bool
      /// The reasons behind Unknown (design §5.4), in rule order: one per rule that fired, but one per node for the
      /// escape and unseen-reader rules and one per field for ruling 3's; empty iff not Unknown.
      Why: string list }

/// The writes of one definition in one file, or one write in no definition.
type WriteGroup =
    { In: string option
      File: string
      Sites: Site list }

type BindingHint =
    { At: Site
      /// The writable nodes upstream of the binding, each with its Label, in site order.
      Reads: (string * Site) list
      /// The writes that may target one of Reads, ordered by their first site.
      Writes: WriteGroup list
      /// The reasons of the binding's wake lens; empty when it is known.
      Why: string list }

type FieldHint =
    { Info: FieldInfo
      /// The writes that may target one of Info.Nodes, ordered by their first site.
      Writes: WriteGroup list
      /// The direct readers of Info.Nodes in ReactiveGraph.Readers, in site order.
      Readers: (NodeKind * Site) list
      /// No reader, and the graph proves there is none it cannot see.
      NotRead: bool
      /// Empty when the hint is known: the field is not Unknown, the graph is Complete, and no node Escapes or has
      /// UnknownReaders.
      Why: string list
      /// How many of Info.Nodes are signals or editables: the text names writes only when some are, and says
      /// "holds N signals" rather than "holds N nodes" when all are (ruling 5).
      Writable: int }

type SignalHint =
    { At: Site
      /// The writes that may target the signal, ordered by their first site.
      Writes: WriteGroup list
      /// The direct readers of the signal in ReactiveGraph.Readers, in site order.
      Readers: (NodeKind * Site) list
      /// No reader, and the graph proves there is none it cannot see.
      NotRead: bool
      /// Empty when the hint is known: no field it is stored into is Unknown, the graph is Complete, and the signal
      /// neither Escapes nor has UnknownReaders.
      Why: string list }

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

/// The reasons behind "+ unknown", word for word: design §5.4's five, then ruling 3's.
module private Reasons =
    let unnamed = "the target may be a signal the graph can't name"
    let incomplete = "part of the project can't be analysed"
    let escapes (label: string) = $"`{label}` is passed to code the graph can't see"
    let unseenReaders (label: string) = $"`{label}` may be read where the graph can't see"
    let readsUnknown = "it reads a value the graph can't resolve"
    let fieldUnknown (field: string) = $"`{field}` may hold a signal from code the graph can't see"

/// A field's name as code reads it: a backing field's @ dropped.
let private withoutAt (field: string) =
    if field.EndsWith '@' then field.Substring(0, field.Length - 1) else field

/// One reason per rule that fired, each once, in the order of Reasons: unnamed (the target may be unnamed), the graph
/// not Complete, a node of escaping that Escapes, a node of unseen that has UnknownReaders, a computation of reading
/// that ReadsUnknown, and each field of unknownFields. A node the graph has no info for cannot be vouched for: it gives
/// the unnamed reason.
let private unknownWhy
    (graph: ReactiveGraph)
    (unnamed: bool)
    (escaping: seq<Site>)
    (unseen: seq<Site>)
    (reading: seq<Site>)
    (unknownFields: string list)
    : string list =
    let infos (sites: seq<Site>) =
        sites
        |> Seq.distinct
        |> Seq.sortBy order
        |> Seq.map (fun s ->
            match graph.Nodes.TryGetValue s with
            | true, info -> Some info
            | _ -> None)
        |> List.ofSeq

    let escaping, unseen, reading = infos escaping, infos unseen, infos reading

    [ if unnamed || List.exists Option.isNone (escaping @ unseen @ reading) then
          yield Reasons.unnamed
      if not graph.Complete then
          yield Reasons.incomplete
      for i in List.choose id escaping do
          if i.Escapes then
              yield Reasons.escapes i.Label
      for i in List.choose id unseen do
          if i.UnknownReaders then
              yield Reasons.unseenReaders i.Label
      if reading |> List.choose id |> List.exists (fun i -> i.ReadsUnknown) then
          yield Reasons.readsUnknown
      for f in unknownFields do
          yield Reasons.fieldUnknown f ]
    |> List.distinct

/// Every node reached from starts through at least one reader edge. Effects and bindings end a path; every other
/// computation passes on. With strict, only Must edges are followed and only nodes with Many = false are entered,
/// the starts included: the paths one run has. Without allowAsync a path does not pass an async value. A node
/// with no NodeInfo is passed on unless strict, where it cannot be vouched for.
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

    let nodes = Seq.append w.Targets reached
    let why = unknownWhy graph w.TargetUnknown nodes nodes [] []
    let unknown = not why.IsEmpty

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
      WakesNothing = effects.IsEmpty && bindings.IsEmpty && not unknown
      Why = why }

/// The write lenses of the writes in file, in source order.
let writeLenses (graph: ReactiveGraph) (file: string) : WriteLens list =
    graph.Writes
    |> List.filter (fun w -> inFile file w.At)
    |> List.sortBy (fun w -> order w.At)
    |> List.map (writeLens graph)

let private isWritable k = k = Signal || k = Editable

/// Every write that may target one of nodes.
let private writesTo (graph: ReactiveGraph) (nodes: seq<Site>) : WriteInfo list =
    let nodes = HashSet<Site>(nodes)
    graph.Writes |> List.filter (fun w -> w.Targets |> List.exists nodes.Contains)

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

    let writeSites = writesTo graph signals |> List.map (fun w -> w.At)
    let why = unknownWhy graph false signals [] (Seq.append [ at ] passed) []

    { At = at
      Signals = sorted signals
      WriteSites = sorted writeSites
      Unknown = not why.IsEmpty
      Why = why }

/// Node -> the nodes it is read from, inverted from Readers.
let private upstreamOf (graph: ReactiveGraph) : Dictionary<Site, Site list> =
    let upstream = Dictionary<Site, Site list>()

    for KeyValue(source, readers) in graph.Readers do
        for reader, _ in readers do
            match upstream.TryGetValue reader with
            | true, preds -> upstream[reader] <- source :: preds
            | _ -> upstream[reader] <- [ source ]

    upstream

/// One wake lens per memo, effect, async value, boundary and editable node created in file, in source order. A binding
/// has none.
let wakeLenses (graph: ReactiveGraph) (file: string) : WakeLens list =
    let upstream = upstreamOf graph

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

/// Groups writes by the definition they sit in and their file, each group's sites in order, the groups ordered by
/// their first site. A write in no definition is a group of its own.
let private groups (writes: WriteInfo list) : WriteGroup list =
    writes
    |> List.map (fun w -> w.At, w.In)
    |> List.distinct
    |> List.sortBy (fun (at, _) -> order at)
    |> List.groupBy (fun (at, def) -> def, at.File, (if def.IsNone then Some at else None))
    |> List.map (fun ((def, file, _), sites) ->
        { In = def
          File = file
          Sites = List.map fst sites })

/// The direct readers of nodes, with their kinds, in site order; and whether some reader has no NodeInfo. Such a
/// reader cannot be vouched for: it makes the hint unknown, with the unnamed reason, and never a proven "no reader".
let private readersWithKinds (graph: ReactiveGraph) (nodes: seq<Site>) : (NodeKind * Site) list * bool =
    let readers =
        nodes |> Seq.collect (readersOf graph) |> Seq.distinct |> Seq.sortBy order |> List.ofSeq

    let known = readers |> List.choose (fun r -> kindOf graph r |> Option.map (fun k -> k, r))
    known, known.Length < readers.Length

/// One per Binding node created in file, in source order. Reads and Why come from the binding's wake lens.
let bindingHints (graph: ReactiveGraph) (file: string) : BindingHint list =
    let upstream = upstreamOf graph

    [ for KeyValue(site, info) in graph.Nodes do
          if info.Kind = Binding && inFile file site then
              yield site ]
    |> List.sortBy order
    |> List.map (fun at ->
        let lens = wakeLens graph upstream at

        { At = at
          Reads = [ for s in lens.Signals -> graph.Nodes[s].Label, s ]
          Writes = groups (writesTo graph lens.Signals)
          Why = lens.Why })

/// One per FieldInfo declared in file, in Decl order.
let fieldHints (graph: ReactiveGraph) (file: string) : FieldHint list =
    graph.Fields
    |> List.filter (fun i -> inFile file i.Decl)
    |> List.sortBy (fun i -> order i.Decl)
    |> List.map (fun i ->
        let readers, unvouched = readersWithKinds graph i.Nodes
        let why = unknownWhy graph unvouched i.Nodes i.Nodes [] (if i.Unknown then [ withoutAt i.Field ] else [])

        { Info = i
          Writes = groups (writesTo graph i.Nodes)
          Readers = readers
          NotRead = readers.IsEmpty && why.IsEmpty
          Why = why
          Writable = i.Nodes |> List.filter (fun n -> kindOf graph n |> Option.exists isWritable) |> List.length })

/// One per Signal node created in file, in source order (ruling 11). Editables keep their wake lens.
let signalHints (graph: ReactiveGraph) (file: string) : SignalHint list =
    [ for KeyValue(site, info) in graph.Nodes do
          if info.Kind = Signal && inFile file site then
              yield site ]
    |> List.sortBy order
    |> List.map (fun at ->
        let fields =
            [ for i in graph.Fields do
                  if i.Unknown && List.contains at i.Nodes then
                      yield withoutAt i.Field ]

        let readers, unvouched = readersWithKinds graph [ at ]
        let why = unknownWhy graph unvouched [ at ] [ at ] [] fields

        { At = at
          Writes = groups (writesTo graph [ at ])
          Readers = readers
          NotRead = readers.IsEmpty && why.IsEmpty
          Why = why })

module LensText =
    /// How much a text spells out (design §5.4): every name, or up to 3 then "+N more"; and the reasons behind
    /// "+ unknown".
    type Detail = { AllNames: bool; Reasons: bool }

    /// The text as it shows by default.
    let short = { AllNames = false; Reasons = false }

    /// The text under everything, and each new hint's tooltip.
    let full = { AllNames = true; Reasons = true }

    /// The text of parts: their segments joined.
    let text (parts: (string * Site list) list) : string = String.concat "" (List.map fst parts)

    let private count (n: int) (noun: string) =
        if n = 1 then $"{n} {noun}" else $"{n} {noun}s"

    /// " + unknown", with ": " and the reasons joined by "; " under Reasons; nothing when known.
    let private unknownPart (detail: Detail) (unknown: bool) (why: string list) : (string * Site list) list =
        if not unknown then []
        elif detail.Reasons && not why.IsEmpty then [ " + unknown: " + String.concat "; " why, [] ]
        else [ " + unknown", [] ]

    /// The segments joined by " · ", then the unknown part; with no segment, the unknown part without its leading
    /// space.
    let private sentence (segments: (string * Site list) list list) (unknown: (string * Site list) list) =
        let body =
            [ for i, segment in List.indexed segments do
                  if i > 0 then
                      yield " · ", []

                  yield! segment ]

        match body, unknown with
        | [], [ part, links ] -> [ part.TrimStart(), links ]
        | _ -> body @ unknown

    /// The parts with ", " between each two.
    let private listed (parts: (string * Site list) list) =
        [ for i, part in List.indexed parts do
              if i > 0 then
                  yield ", ", []

              yield part ]

    /// Named parts joined by ", ": up to 3 and then "+N more", linked to every site of every name, unless AllNames.
    let private names (detail: Detail) (named: (string * Site list) list) : (string * Site list) list =
        let shown = if detail.AllNames then named else List.truncate 3 named

        [ yield! listed shown
          if shown.Length < named.Length then
              yield " ", []
              yield $"+{named.Length - shown.Length} more", List.collect snd named ]

    /// A write group's name, linked to its sites: "bump (:40, :41)", or ":28" in no definition. A site in another file
    /// than file carries that file's name.
    let private groupName (file: string) (group: WriteGroup) : string * Site list =
        let sites =
            group.Sites
            |> List.map (fun s -> if inFile file s then $":{s.Line}" else $"{IO.Path.GetFileName s.File}:{s.Line}")
            |> String.concat ", "

        match group.In with
        | Some name -> $"{name} ({sites})", group.Sites
        | None -> sites, group.Sites

    let private readerNoun (kind: NodeKind) (n: int) =
        let one, many =
            match kind with
            | Binding -> "binding", "bindings"
            | Effect -> "effect", "effects"
            | Memo -> "memo", "memos"
            | AsyncValue -> "async value", "async values"
            | Boundary -> "boundary", "boundaries"
            | Editable -> "editable", "editables"
            | Signal -> "signal", "signals"

        if n = 1 then $"{n} {one}" else $"{n} {many}"

    /// "read by 2 bindings, 1 effect", each count linked to its readers; "wakes nothing" when the graph proves no
    /// tracked code reads it; else nothing.
    let private readBy (readers: (NodeKind * Site) list) (notRead: bool) =
        if not readers.IsEmpty then
            let counted =
                [ for kind in [ Binding; Effect; Memo; AsyncValue; Boundary; Editable; Signal ] do
                      match readers |> List.filter (fun (k, _) -> k = kind) |> List.map snd with
                      | [] -> ()
                      | sites -> yield readerNoun kind sites.Length, sites ]

            [ ("read by ", []) :: listed counted ]
        elif notRead then
            [ [ "wakes nothing", [] ] ]
        else
            []

    /// "written in <write sites>"; "never written" when known; else nothing (ruling 4).
    let private writtenIn (detail: Detail) (file: string) (writes: WriteGroup list) (known: bool) =
        if not writes.IsEmpty then
            [ ("written in ", []) :: names detail (List.map (groupName file) writes) ]
        elif known then
            [ [ "never written", [] ] ]
        else
            []

    /// The segments of the text of a write lens, each with the sites it links to (none for an unlinked segment).
    let writePartsWith (detail: Detail) (lens: WriteLens) : (string * Site list) list =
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

            sentence (List.map List.singleton parts) (unknownPart detail lens.Unknown lens.Why)

    /// The segments of the text of a write lens as it shows by default.
    let writeParts (lens: WriteLens) : (string * Site list) list = writePartsWith short lens

    /// The text of a write lens.
    let write (lens: WriteLens) : string = text (writeParts lens)

    /// The text of a wake lens.
    let wakeWith (detail: Detail) (lens: WakeLens) : string =
        "woken by "
        + count lens.Signals.Length "signal"
        + " · "
        + count lens.WriteSites.Length "write site"
        + text (unknownPart detail lens.Unknown lens.Why)

    /// The text of a wake lens as it shows by default.
    let wake (lens: WakeLens) : string = wakeWith short lens

    /// "reads <signals> · woken by <write sites>", "reads <signals> · nothing writes it" (them, for more than one
    /// name) when known, or "reads no signal"; then the unknown part. Signals of one Label share one name, linked to
    /// each. file: the hint's own file; a site in another file carries its file name.
    let bindingParts (detail: Detail) (file: string) (hint: BindingHint) : (string * Site list) list =
        let known = hint.Why.IsEmpty
        let unknown = unknownPart detail (not known) hint.Why

        if hint.Reads.IsEmpty then
            sentence [ [ "reads no signal", [] ] ] unknown
        else
            let reads =
                hint.Reads |> List.groupBy fst |> List.map (fun (label, rs) -> label, List.map snd rs)

            sentence
                [ yield ("reads ", []) :: names detail reads
                  if not hint.Writes.IsEmpty then
                      yield ("woken by ", []) :: names detail (List.map (groupName file) hint.Writes)
                  elif known then
                      yield [ (if reads.Length > 1 then "nothing writes them" else "nothing writes it"), [] ] ]
                unknown

    /// "holds N signals · " first for more than one node; "written in <write sites>" or "never written" when the field
    /// holds a writable node; "read by <readers>" or "wakes nothing"; then the unknown part. file: the hint's own file; a
    /// site in another file carries its file name.
    let fieldParts (detail: Detail) (file: string) (hint: FieldHint) : (string * Site list) list =
        let nodes = hint.Info.Nodes
        let known = hint.Why.IsEmpty

        sentence
            [ if nodes.Length > 1 then
                  let noun = if hint.Writable = nodes.Length then "signals" else "nodes"
                  yield [ $"holds {nodes.Length} {noun}", nodes ]
              if hint.Writable > 0 then
                  yield! writtenIn detail file hint.Writes known
              yield! readBy hint.Readers hint.NotRead ]
            (unknownPart detail (not known) hint.Why)

    /// "read by <readers> · written in <write sites>", with the field-hint rules. file: the hint's own file; a site in
    /// another file carries its file name.
    let signalParts (detail: Detail) (file: string) (hint: SignalHint) : (string * Site list) list =
        let known = hint.Why.IsEmpty

        sentence
            (readBy hint.Readers hint.NotRead @ writtenIn detail file hint.Writes known)
            (unknownPart detail (not known) hint.Why)
