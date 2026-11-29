module Rfs.Reactive.Tests.QueryTests

open System.Collections.Generic
open System.IO
open Expecto
open Rfs.Reactive
open Rfs.Reactive.Queries

/// The project graph of every unit of the fixture, joined once per run.
let private graph = lazy (Join.build (Fixture.fragments ()))

let private onLine (file: string) (marker: string) (s: Site) =
    (Path.GetFileName s.File, s.Line) = Fixture.at file marker

let private one (what: string) (marker: string) (found: 'T list) : 'T =
    match found with
    | [ x ] -> x
    | _ -> failtestf "expected one %s on @%s, found %A" what marker found

let private writeLens (file: string) (marker: string) : WriteLens =
    writeLenses (graph.Force()) (Fixture.path file)
    |> List.filter (fun l -> onLine file marker l.At)
    |> one "write lens" marker

let private wakeLens (file: string) (marker: string) : WakeLens =
    wakeLenses (graph.Force()) (Fixture.path file)
    |> List.filter (fun l -> onLine file marker l.At)
    |> one "wake lens" marker

let private writeText file marker = LensText.write (writeLens file marker)
let private wakeText file marker = LensText.wake (wakeLens file marker)

/// A site on a line of a made-up file.
let private line (n: int) : Site =
    { File = "Synthetic.fs"
      Line = n
      Column = 0
      EndLine = n
      EndColumn = 1 }

/// The project graph of every unit of the Ranvier.View fixture, joined once per run.
let private viewGraph = lazy (Join.build (Fixture.viewFragments ()))

let private viewWriteLens (marker: string) : WriteLens =
    let line = Fixture.viewLine "Views.fs" marker

    writeLenses (viewGraph.Force()) (Fixture.viewPath "Views.fs")
    |> List.filter (fun l -> l.At.Line = line)
    |> one "write lens" marker

/// The binding node on the marked line of Views.fs.
let private viewBinding (marker: string) : Site =
    let line = Fixture.viewLine "Views.fs" marker

    [ for KeyValue(s, info) in viewGraph.Force().Nodes do
          if info.Kind = Binding && s.Line = line && Path.GetFileName s.File = "Views.fs" then
              s ]
    |> one "binding" marker

/// Hand-built write lenses with the text each one reads.
let private bindingCases : (WriteLens * string) list =
    let blank =
        { At = line 1
          Effects = []
          Bindings = []
          Memos = []
          Timing = Now
          Unknown = false
          WakesNothing = false
          Why = [] }

    let e, b1, b2, b3, m = line 2, line 3, line 4, line 5, line 6

    [ { blank with Bindings = [ b1 ] }, "updates 1 binding · now"
      { blank with Effects = [ e ]; Bindings = [ b1; b2; b3 ] }, "may run 1 effect · updates 3 bindings · now"
      { blank with Bindings = [ b1 ]; Timing = TimingUnknown; Unknown = true }, "updates 1 binding + unknown"
      { blank with Timing = TimingUnknown; Unknown = true }, "may run 0 effects + unknown"
      { blank with Effects = [ e ]; Bindings = [ b1 ]; Memos = [ m ]; Timing = EndOfBatch },
      "may run 1 effect · updates 1 binding · via 1 memo · at end of batch"
      { blank with WakesNothing = true; Timing = TimingUnknown }, "wakes nothing" ]

[<Tests>]
let tests =
    testList
        "Reactive.Queries"
        [ testCase "a write in an unseen context leaves the timing out"
          <| fun () ->
              Expect.equal
                  (writeText "Basics.fs" "write1")
                  "may run 1 effect · via 1 memo"
                  "count -> doubled -> logEffect, and counter's callers are unknown"

          testCase "a write in a batch runs its effects at the end of the batch"
          <| fun () ->
              Expect.equal
                  (writeText "Basics.fs" "write2")
                  "may run 1 effect · via 1 memo · at end of batch"
                  "batch in the write's own body"

          testCase "a memo that leads to no effect is not counted"
          <| fun () ->
              Expect.equal
                  (writeText "Calls.fs" "add")
                  "may run 1 effect · now"
                  "total's readers are watcher and the memo reader, which has no readers"

          testCase "a write to an escaped node counts what it sees and says unknown"
          <| fun () ->
              Expect.equal (writeText "Calls.fs" "writeK") "may run 0 effects + unknown" "k escapes through bag"

          testCase "a write to a node nothing reads, seen entirely, wakes nothing"
          <| fun () -> Expect.equal (writeText "Calls.fs" "writeD") "wakes nothing" "d has no readers and no flags"

          testCase "a wake lens counts the upstream signals and their write sites"
          <| fun () ->
              Expect.equal
                  (wakeText "Basics.fs" "logEffect")
                  "woken by 1 signal · 2 write sites"
                  "count, written at @write1 and @write2"

          testCase "text pluralises counts"
          <| fun () ->
              let lens =
                  { At = line 1
                    Effects = [ line 2; line 3 ]
                    Bindings = []
                    Memos = []
                    Timing = TimingUnknown
                    Unknown = false
                    WakesNothing = false
                    Why = [] }

              Expect.equal (LensText.write lens) "may run 2 effects" "2 effects, no memos, no timing"

              Expect.equal
                  (LensText.wake
                      { At = line 1
                        Signals = []
                        WriteSites = [ line 4 ]
                        Unknown = true
                        Why = [] })
                  "woken by 0 signals · 1 write site + unknown"
                  "0 signals, 1 write site"

          testCase "timing follows the contexts, and a mix is unknown"
          <| fun () ->
              let g = graph.Force()
              let w = g.Writes |> List.find (fun w -> onLine "Basics.fs" "write2" w.At)
              let timing contexts =
                  (writeLenses { g with Writes = [ { w with Contexts = contexts } ] } w.At.File |> List.exactlyOne).Timing

              Expect.equal (timing [ TopLevel ]) Now "top level"
              Expect.equal (timing [ InBatch ]) EndOfBatch "batch"
              Expect.equal (timing [ InTracked w.At ]) AfterUpdate "tracked body"
              Expect.equal (timing [ TopLevel; InBatch ]) TimingUnknown "a mix"
              Expect.equal (timing [ TopLevel; UnknownContext ]) TimingUnknown "an unseen context"
              Expect.equal (timing []) TimingUnknown "no context"

          // Ruling 1: a wake lens on an editable.
          testCase "an editable gets a wake lens, its seed is tracked"
          <| fun () ->
              Expect.equal
                  (wakeText "Ces.fs" "lqe")
                  "woken by 1 signal · 1 write site"
                  "qb, written at @lqWriteE"

          // Ruling 2: every non-effect computation passes reachability on.
          testCase "an effect behind an editable is counted, and the editable is a via"
          <| fun () ->
              Expect.equal
                  (writeText "Ces.fs" "lqWriteE")
                  "may run 1 effect · via 1 memo · at end of batch"
                  "qb -> qe -> qeE; qm leads to no effect"

          // Ruling 3: timing through an async value.
          testCase "a path through an async value leaves the timing out"
          <| fun () ->
              Expect.equal
                  (writeText "Ces.fs" "lqWriteA")
                  "may run 1 effect · via 1 memo"
                  "qa -> qAsync -> qAsyncE runs after the async work; the write is in a batch"

          // Ruling 4: upstream editables are counted and passed through.
          testCase "a wake lens passes through an editable and counts it"
          <| fun () ->
              Expect.equal
                  (wakeText "Ces.fs" "lqm")
                  "woken by 2 signals · 2 write sites"
                  "qe (written at @lqEdit) and qb (written at @lqWriteE)"

          testCase "a wake lens is unknown when the graph may miss a signal or a writer"
          <| fun () ->
              let g = graph.Force()
              let file = Fixture.path "Basics.fs"
              let effect = (wakeLens "Basics.fs" "logEffect").At
              let count = (wakeLens "Basics.fs" "logEffect").Signals |> List.exactlyOne

              let flagged (site: Site) (f: NodeInfo -> NodeInfo) =
                  let nodes = Dictionary<Site, NodeInfo>(g.Nodes)
                  nodes[site] <- f nodes[site]
                  { g with Nodes = nodes }

              let unknown (g: ReactiveGraph) =
                  (wakeLenses g file |> List.find (fun l -> l.At = effect)).Unknown

              Expect.isFalse (unknown g) "the unmodified graph"
              Expect.isTrue (unknown (flagged effect (fun i -> { i with ReadsUnknown = true }))) "the computation reads unseen"
              Expect.isTrue (unknown (flagged count (fun i -> { i with Escapes = true }))) "an upstream signal escapes"
              Expect.isTrue (unknown { g with Complete = false }) "an incomplete graph"

          // The wake lens and H3 rest on it: a write whose target the graph cannot name can only hit an escaped node.
          testCase "in every store shape the node written is named by the write or escapes"
          <| fun () ->
              let g = graph.Force()

              let failures =
                  [ for i in 1..20 do
                        let a = g.Nodes.Keys |> Seq.filter (onLine "Stores.fs" $"a%d{i}") |> List.ofSeq |> one "node" $"a%d{i}"
                        let w = g.Writes |> List.filter (fun w -> onLine "Stores.fs" $"w%d{i}" w.At) |> one "write" $"w%d{i}"
                        let text = writeText "Stores.fs" $"w%d{i}"

                        if not (List.contains a w.Targets || g.Nodes[a].Escapes) then
                            yield $"case %d{i}: a%d{i} is neither a target of the write nor escaped"

                        if w.TargetUnknown && not (text.EndsWith " + unknown") then
                            yield $"case %d{i}: the write's target may be unnamed, yet its lens is \"%s{text}\"" ]

              Expect.isEmpty failures ("each shape keeps the invariant:\n" + String.concat "\n" failures)

          testCase "text names the bindings a write updates"
          <| fun () ->
              for lens, text in bindingCases do
                  Expect.equal (LensText.write lens) text "exact text"

          testCase "the parts join to the text"
          <| fun () ->
              for lens, _ in bindingCases do
                  Expect.equal (String.concat "" (List.map fst (LensText.writeParts lens))) (LensText.write lens) "joined"

                  for text, links in LensText.writeParts lens do
                      let expected =
                          if text.StartsWith "may run" then lens.Effects
                          elif text.StartsWith "updates" then lens.Bindings
                          else []

                      Expect.equal links expected $"the links of `{text}`"

          testCase "a write a binding reads updates it"
          <| fun () ->
              let lens = viewWriteLens "vlabelw"
              Expect.equal lens.Bindings (List.sortBy order [ viewBinding "bLabel"; viewBinding "bFrom" ]) "both bindings, in site order"
              Expect.isFalse lens.WakesNothing "it wakes the bindings"
              Expect.equal (LensText.write lens) "updates 2 bindings · now" "text"

          testCase "a write only a helper's binding reads is unknown, not dead"
          <| fun () ->
              let lens = viewWriteLens "vspareWrite"
              Expect.isTrue lens.Unknown "the helper's binding is out of sight"
              Expect.isFalse lens.WakesNothing "not dead"

          testCase "a Ranvier member the model does not list, called in a tracked body, makes the lens unknown"
          <| fun () ->
              Expect.equal
                  (wakeText "Unknowns.fs" "selectorRead")
                  "woken by 0 signals · 0 write sites + unknown"
                  "selector.Get 1 may read anything"

              Expect.equal
                  (wakeText "Unknowns.fs" "selectorUntracked")
                  "woken by 0 signals · 0 write sites"
                  "untrack (fun () -> selector.Get 2) reads nothing tracked"

              // The lambda is walked below host's untrack, but it runs where spawn applies it: in spawned's effect.
              Expect.equal
                  (wakeText "Unknowns.fs" "spawned")
                  "woken by 0 signals · 0 write sites + unknown"
                  "spawn (fun () -> selector.Get 3)"

              Expect.equal
                  (wakeText "Unknowns.fs" "spawnHost")
                  "woken by 0 signals · 0 write sites"
                  "host runs the lambda nowhere: it hands it on"

          testCase "a Ranvier constructor the model does not list, called in a tracked body, makes the lens unknown"
          <| fun () ->
              Expect.equal
                  (wakeText "Unknowns.fs" "ctorE")
                  "woken by 0 signals · 0 write sites + unknown"
                  "CycleDetectedException(box 0) in an effect"

          testCase "a node builder's members called by hand in a tracked body make the lens unknown"
          <| fun () ->
              Expect.equal
                  (wakeText "Ces.fs" "handE")
                  "woken by 1 signal · 0 write sites + unknown"
                  "memo.Run(memo.Delay(fun () -> memo.Return(hb.Value))) in an effect"

          testCase "Graph.Current reads no node, and a dispatch builder's members stay unknown"
          <| fun () ->
              Expect.equal (wakeText "Ces.fs" "graphE") "woken by 1 signal · 0 write sites" "Graph.Current { return c.Value }"

              Expect.equal
                  (wakeText "Ces.fs" "ceDispatch")
                  "woken by 1 signal · 1 write site + unknown"
                  "dispatch Graph.Current { b.Value |> ignore }: the dispatch builder is not modelled"

          testCase "no wake lens on a binding"
          <| fun () ->
              let g = viewGraph.Force()

              for l in wakeLenses g (Fixture.viewPath "Views.fs") do
                  Expect.notEqual (g.Nodes[l.At].Kind) Binding "a binding has no wake lens"
        ]
