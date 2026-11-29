module Rfs.Reactive.Tests.HintTests

open System.Collections.Generic
open System.IO
open Expecto
open Rfs.Reactive
open Rfs.Reactive.Queries
open Rfs.Reactive.Queries.LensText

/// The project graph of every unit of the Ranvier.View fixture, joined once per run.
let private viewGraph = lazy (Join.build (Fixture.viewFragments ()))

/// The project graph of every unit of the Reactive fixture, joined once per run.
let private graph = lazy (Join.build (Fixture.fragments ()))

let private views = Fixture.viewPath "Views.fs"

let private onLine (marker: string) (s: Site) =
    Path.GetFileName s.File = "Views.fs" && s.Line = Fixture.viewLine "Views.fs" marker

let private one (what: string) (marker: string) (found: 'T list) : 'T =
    match found with
    | [ x ] -> x
    | _ -> failtestf "expected one %s on @%s, found %A" what marker found

/// The node created on the marked line of Views.fs.
let private nodeAt (marker: string) : Site =
    [ for KeyValue(s, _) in viewGraph.Force().Nodes do
          if onLine marker s then
              s ]
    |> one "node" marker

/// The write on the marked line of Views.fs.
let private writeAt (marker: string) : WriteInfo =
    viewGraph.Force().Writes |> List.filter (fun w -> onLine marker w.At) |> one "write" marker

let private bindingHint (marker: string) : BindingHint =
    bindingHints (viewGraph.Force()) views |> List.filter (fun h -> onLine marker h.At) |> one "binding hint" marker

let private fieldHint (marker: string) : FieldHint =
    fieldHints (viewGraph.Force()) views
    |> List.filter (fun h -> onLine marker h.Info.Decl)
    |> one "field hint" marker

let private signalHint (marker: string) : SignalHint =
    signalHints (viewGraph.Force()) views |> List.filter (fun h -> onLine marker h.At) |> one "signal hint" marker

let private bindingText (detail: Detail) (marker: string) =
    text (bindingParts detail views (bindingHint marker))

let private fieldText (detail: Detail) (marker: string) =
    text (fieldParts detail views (fieldHint marker))

/// Every source file of a graph's nodes and writes.
let private files (g: ReactiveGraph) : string list =
    Seq.append (g.Nodes.Keys |> Seq.map (fun s -> s.File)) (g.Writes |> Seq.map (fun w -> w.At.File))
    |> Seq.distinct
    |> List.ofSeq

/// Every write and wake lens of both fixtures, each with the graph it came from.
let private writeAndWakeLenses () : (ReactiveGraph * WriteLens) list * (ReactiveGraph * WakeLens) list =
    let lenses =
        [ for g in [ graph.Force(); viewGraph.Force() ] do
              for f in files g -> [ for l in writeLenses g f -> g, l ], [ for l in wakeLenses g f -> g, l ] ]

    List.collect fst lenses, List.collect snd lenses

/// The write and wake lens text and Unknown rules as a511cab had them, copied from its Queries.fs: the oracle the drift
/// guards hold today's code to.
module private A511cab =
    let private count (n: int) (noun: string) =
        if n = 1 then $"{n} {noun}" else $"{n} {noun}s"

    let private withUnknown (unknown: bool) (text: string) =
        if unknown then text + " + unknown" else text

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

    let wake (lens: WakeLens) : string =
        "woken by "
        + count lens.Signals.Length "signal"
        + " · "
        + count lens.WriteSites.Length "write site"
        |> withUnknown lens.Unknown

    /// A node the graph has no info for counts as flagged: it cannot be vouched for.
    let private flagged (graph: ReactiveGraph) (f: NodeInfo -> bool) (n: Site) =
        match graph.Nodes.TryGetValue n with
        | true, info -> f info
        | _ -> true

    /// WriteLens.Unknown of the write w.
    let writeUnknown (graph: ReactiveGraph) (w: WriteInfo) : bool =
        let reached = reach graph false true w.Targets

        w.TargetUnknown
        || not graph.Complete
        || Seq.append w.Targets reached
           |> Seq.exists (flagged graph (fun i -> i.Escapes || i.UnknownReaders))

    /// WakeLens.Unknown of the computation at, with its upstream walk.
    let wakeUnknown (graph: ReactiveGraph) (at: Site) : bool =
        let upstream = Dictionary<Site, Site list>()

        for KeyValue(source, readers) in graph.Readers do
            for reader, _ in readers do
                match upstream.TryGetValue reader with
                | true, preds -> upstream[reader] <- source :: preds
                | _ -> upstream[reader] <- [ source ]

        let kindOf (n: Site) =
            match graph.Nodes.TryGetValue n with
            | true, info -> Some info.Kind
            | _ -> None

        let signals = HashSet<Site>()
        let passed = HashSet<Site>()
        let queue = Queue<Site>()
        queue.Enqueue at

        while queue.Count > 0 do
            match upstream.TryGetValue(queue.Dequeue()) with
            | true, preds ->
                for p in preds do
                    match kindOf p with
                    | Some k when k = Signal || k = Editable ->
                        signals.Add p |> ignore

                        if k = Editable && passed.Add p then
                            queue.Enqueue p
                    | Some Effect -> ()
                    | _ -> if passed.Add p then queue.Enqueue p
            | _ -> ()

        not graph.Complete
        || flagged graph (fun i -> i.ReadsUnknown) at
        || passed |> Seq.exists (flagged graph (fun i -> i.ReadsUnknown))
        || signals |> Seq.exists (flagged graph (fun i -> i.Escapes))

/// A site on a line of a made-up file.
let private site (file: string) (line: int) : Site =
    { File = file
      Line = line
      Column = 0
      EndLine = line
      EndColumn = 1 }

let private here = site "Views.fs"

/// A write group of one definition.
let private group (name: string) (sites: Site list) : WriteGroup =
    { In = Some name
      File = (List.head sites).File
      Sites = sites }

/// A field of the made-up file, declared on line 30, that holds nodes.
let private fieldOf (nodes: Site list) : FieldInfo =
    { Holder = "State"
      Field = "Count"
      Decl = here 30
      Nodes = nodes
      Unknown = false }

let private fieldHintOf (nodes: Site list) (writable: int) : FieldHint =
    { Info = fieldOf nodes
      Writes = []
      Readers = []
      NotRead = false
      Why = []
      Writable = writable }

let private signalHintAt (line: int) : SignalHint =
    { At = here line
      Writes = []
      Readers = []
      NotRead = false
      Why = [] }

let private bindingHintOf (reads: (string * Site) list) : BindingHint =
    { At = here 10
      Reads = reads
      Writes = []
      Why = [] }

let private nodeInfo (kind: NodeKind) (label: string) : NodeInfo =
    { Kind = kind
      Name = label
      Many = false
      Escapes = false
      UnknownReaders = false
      ReadsUnknown = false
      CustomComparer = false
      CreatedAtInit = true
      Label = label }

let private fieldText' (detail: Detail) (hint: FieldHint) = text (fieldParts detail "Views.fs" hint)
let private signalText' (detail: Detail) (hint: SignalHint) = text (signalParts detail "Views.fs" hint)
let private bindingText' (detail: Detail) (hint: BindingHint) = text (bindingParts detail "Views.fs" hint)

let private twoReasons = [ "part of the project can't be analysed"; "`Count` is passed to code the graph can't see" ]

[<Tests>]
let tests =
    testList
        "Reactive.Hints"
        [ testCase "a binding names what it reads and what wakes it"
          <| fun () -> Expect.equal (bindingText short "bText") "reads Count · woken by bump (:40)" "s.Count, written in bump"

          testCase "a binding nothing writes says so"
          <| fun () -> Expect.equal (bindingText short "bAttr") "reads Hidden · nothing writes it" "s.Hidden has no write"

          testCase "a binding that reads no signal says so"
          <| fun () -> Expect.equal (bindingText short "rowBind") "reads no signal" "(cur ()).Name reads no node"

          testCase "an unknown binding withholds nothing writes it"
          <| fun () ->
              let t = bindingText short "pubBind"
              Expect.stringEnds t " + unknown" "publicBar is public: outside code can run it with its own Other"
              Expect.isFalse (t.Contains "nothing writes") $"no claim that nothing writes it: \"{t}\""

          testCase "a field names its writes and counts its readers"
          <| fun () ->
              Expect.equal (fieldText short "fCount") "written in bump (:40) · read by 2 bindings" "Count"
              Expect.equal (fieldText short "fHidden") "never written · read by 1 binding" "Hidden"
              Expect.equal (fieldText short "fSpare") "written in spareWrite (:43) + unknown" "Spare"

          testCase "everything spells out the reasons"
          <| fun () ->
              let spare = fieldText full "fSpare"
              Expect.stringContains spare " + unknown: `Spare` may be read where the graph can't see" "the helper's binding"
              Expect.stringContains spare "`Spare` may hold a signal from code the graph can't see" "the field set's reason"

              let poke =
                  writeLenses (viewGraph.Force()) views
                  |> List.filter (fun l -> onLine "poke" l.At)
                  |> one "write lens" "poke"

              Expect.stringEnds (text (writePartsWith full poke)) "`lone` is passed to code the graph can't see" "lone escapes"

          testCase "a signal's creation line reads as a field does"
          <| fun () ->
              Expect.equal
                  (text (signalParts short views (signalHint "vhidden")))
                  "read by 1 binding · never written"
                  "Hidden's signal"

          testCase "the links go to the sites"
          <| fun () ->
              let parts = bindingParts short views (bindingHint "bText")
              let linksOf (part: string) = parts |> List.filter (fun (t, _) -> t = part) |> one "part" part |> snd
              Expect.equal (linksOf "Count") [ nodeAt "vcount" ] "the signal"
              Expect.equal (linksOf "bump (:40)") [ (writeAt "vbump").At ] "the write"

          testCase "every unknown has a reason"
          <| fun () ->
              let writes, wakes = writeAndWakeLenses ()

              for g, l in writes do
                  let w = g.Writes |> List.find (fun w -> w.At = l.At)
                  Expect.equal l.Unknown (A511cab.writeUnknown g w) $"the write lens at %A{l.At} is unknown as at a511cab"
                  Expect.equal l.Unknown (not l.Why.IsEmpty) $"the write lens at %A{l.At}: %A{l.Why}"

              for g, l in wakes do
                  Expect.equal l.Unknown (A511cab.wakeUnknown g l.At) $"the wake lens at %A{l.At} is unknown as at a511cab"
                  Expect.equal l.Unknown (not l.Why.IsEmpty) $"the wake lens at %A{l.At}: %A{l.Why}"

              Expect.exists writes (fun (_, l) -> l.Unknown) "some write lens is unknown"
              Expect.exists wakes (fun (_, l) -> l.Unknown) "some wake lens is unknown"

          testCase "today's text is unchanged"
          <| fun () ->
              let writes, wakes = writeAndWakeLenses ()

              for _, l in writes do
                  Expect.equal (writeParts l) (A511cab.writeParts l) $"the write lens at %A{l.At} reads as at a511cab"

              for _, l in wakes do
                  Expect.equal (wake l) (A511cab.wake l) $"the wake lens at %A{l.At} reads as at a511cab"

              Expect.exists writes (fun (_, l) -> l.Unknown) "an unknown write lens is among them"
              Expect.exists wakes (fun (_, l) -> l.Unknown) "an unknown wake lens is among them"

          testCase "names past three become +N more, and the tooltip has them all"
          <| fun () ->
              let there = site "State.fs"

              let hint =
                  { At = here 10
                    Reads = [ "X", here 9 ]
                    Writes =
                      [ group "a" [ here 1 ]
                        group "b" [ here 2 ]
                        group "c" [ here 3 ]
                        group "d" [ here 4 ]
                        group "e" [ there 40; there 41 ] ]
                    Why = [] }

              let parts = bindingParts short "Views.fs" hint
              Expect.equal (text parts) "reads X · woken by a (:1), b (:2), c (:3) +2 more" "three names"

              Expect.equal
                  (parts |> List.filter (fun (t, _) -> t = "+2 more") |> one "part" "+2 more" |> snd)
                  [ here 1; here 2; here 3; here 4; there 40; there 41 ]
                  "+2 more links to every site"

              Expect.stringEnds
                  (text (bindingParts { AllNames = true; Reasons = false } "Views.fs" hint))
                  "d (:4), e (State.fs:40, State.fs:41)"
                  "every name, the other file's sites with its name"

          testCase "sites in no definition stand alone"
          <| fun () ->
              let hint =
                  { At = here 10
                    Reads = [ "X", here 9 ]
                    Writes = [ { In = None; File = "Views.fs"; Sites = [ here 28 ] } ]
                    Why = [] }

              let parts = bindingParts short "Views.fs" hint
              Expect.equal (text parts) "reads X · woken by :28" "the line alone"
              Expect.contains parts (":28", [ here 28 ]) "linked to its site"

          testCase "a reader the graph has no info for makes the hint unknown"
          <| fun () ->
              // The signal's only reader has no NodeInfo: the graph cannot say what kind of code reads it.
              let s, reader = here 20, here 21

              let g: ReactiveGraph =
                  { Nodes = readOnlyDict [ s, nodeInfo Signal "Count" ]
                    Readers = readOnlyDict [ s, [ reader, Must ] ]
                    Writes = []
                    Complete = true
                    Fields = [ fieldOf [ s ] ] }

              let unnamed = "the target may be a signal the graph can't name"
              let field = fieldHints g "Views.fs" |> one "field hint" "Count"
              let signal = signalHints g "Views.fs" |> one "signal hint" "Count"
              Expect.equal field.Why [ unnamed ] "the field hint's reason"
              Expect.equal signal.Why [ unnamed ] "the signal hint's reason"

              for t in [ fieldText' short field; fieldText' full field; signalText' short signal; signalText' full signal ] do
                  Expect.stringStarts t "+ unknown" $"unknown: \"{t}\""
                  Expect.isFalse (t.Contains "wakes nothing") $"no claim that nothing reads it: \"{t}\""

          testCase "an unknown binding that reads no signal keeps the suffix"
          <| fun () ->
              let hint = { bindingHintOf [] with Why = [ "it reads a value the graph can't resolve" ] }
              Expect.equal (bindingText' short hint) "reads no signal + unknown" "short"
              Expect.equal (bindingText' full hint) "reads no signal + unknown: it reads a value the graph can't resolve" "full"

          testCase "nothing writes them counts names, not signals"
          <| fun () ->
              Expect.equal
                  (bindingText' short (bindingHintOf [ "Count", here 1; "Hidden", here 2 ]))
                  "reads Count, Hidden · nothing writes them"
                  "two names"

              Expect.equal
                  (bindingText' short (bindingHintOf [ "Count", here 1; "Count", here 2 ]))
                  "reads Count · nothing writes it"
                  "two signals, one name"

          testCase "a field of more than one node counts them first"
          <| fun () ->
              let hint (writable: int) =
                  { fieldHintOf [ here 1; here 2 ] writable with
                      Writes = [ group "bump" [ here 40 ] ]
                      Readers = [ Binding, here 50 ] }

              Expect.equal (fieldText' short (hint 2)) "holds 2 signals · written in bump (:40) · read by 1 binding" "all writable"
              Expect.equal (fieldText' short (hint 1)) "holds 2 nodes · written in bump (:40) · read by 1 binding" "one memo among them"

          testCase "no reader, proven, wakes nothing"
          <| fun () ->
              let written = [ group "bump" [ here 40 ] ]

              Expect.equal
                  (fieldText' short { fieldHintOf [ here 1 ] 1 with Writes = written; NotRead = true })
                  "written in bump (:40) · wakes nothing"
                  "a field"

              Expect.equal
                  (signalText' short { signalHintAt 1 with Writes = written; NotRead = true })
                  "wakes nothing · written in bump (:40)"
                  "a signal"

          testCase "readers of several kinds are counted by kind"
          <| fun () ->
              let readers = [ Binding, here 50; Effect, here 51; Binding, here 52; Memo, here 53 ]
              let field = fieldParts short "Views.fs" { fieldHintOf [ here 1 ] 1 with Writes = [ group "bump" [ here 40 ] ]; Readers = readers }
              Expect.equal (text field) "written in bump (:40) · read by 2 bindings, 1 effect, 1 memo" "a field"
              Expect.contains field ("2 bindings", [ here 50; here 52 ]) "a count links to its readers"

              Expect.equal
                  (signalText' short { signalHintAt 1 with Readers = readers })
                  "read by 2 bindings, 1 effect, 1 memo · never written"
                  "a signal"

          testCase "a hint that is only unknown reads + unknown"
          <| fun () ->
              let why = [ "`Count` may be read where the graph can't see" ]
              let field = { fieldHintOf [ here 1 ] 1 with Why = why }
              let signal = { signalHintAt 1 with Why = why }
              Expect.equal (fieldText' short field) "+ unknown" "a field"
              Expect.equal (signalText' short signal) "+ unknown" "a signal"
              Expect.equal (fieldText' full field) "+ unknown: `Count` may be read where the graph can't see" "a field, in full"
              Expect.equal (signalText' full signal) "+ unknown: `Count` may be read where the graph can't see" "a signal, in full"

          testCase "the reasons are joined by a semicolon"
          <| fun () ->
              let written = [ group "bump" [ here 40 ] ]
              let readers = [ Binding, here 50 ]
              let reasons = " + unknown: part of the project can't be analysed; `Count` is passed to code the graph can't see"

              Expect.equal
                  (fieldText' full { fieldHintOf [ here 1 ] 1 with Writes = written; Readers = readers; Why = twoReasons })
                  ("written in bump (:40) · read by 1 binding" + reasons)
                  "a field"

              Expect.equal
                  (signalText' full { signalHintAt 1 with Writes = written; Readers = readers; Why = twoReasons })
                  ("read by 1 binding · written in bump (:40)" + reasons)
                  "a signal"

              Expect.equal
                  (bindingText' full { bindingHintOf [ "Count", here 1 ] with Writes = written; Why = twoReasons })
                  ("reads Count · woken by bump (:40)" + reasons)
                  "a binding" ]
