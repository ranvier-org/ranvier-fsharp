module Rfs.Reactive.Tests.HazardTests

open System.IO
open Expecto
open Rfs.Reactive
open Rfs.Reactive.Hazards

/// The hazards of every unit of the fixture, joined once per run.
let private hazards = lazy (Hazards.all (Join.build (Fixture.fragments ())))

let private onLine (file: string) (marker: string) (s: Site) =
    (Path.GetFileName s.File, s.Line) = Fixture.at file marker

/// The hazard with that code on the marker's line, of which there must be exactly one.
let private hazard (code: string) (file: string) (marker: string) : Hazard =
    match hazards.Force() |> List.filter (fun h -> h.Code = code && onLine file marker h.At) with
    | [ h ] -> h
    | found -> failtestf "expected one %s on @%s, found %A" code marker found

let private noHazard (code: string) (file: string) (marker: string) =
    Expect.isEmpty
        (hazards.Force() |> List.filter (fun h -> h.Code = code && onLine file marker h.At))
        $"no {code} on @{marker}"

/// The hazard is Unknown, and its reason mentions the text.
let private isUnknownBecause (text: string) (h: Hazard) =
    match h.Verdict with
    | Verdict.Unknown why -> why.Contains text
    | _ -> false

let private isNotProven (h: Hazard) = h.Verdict <> Verdict.Proven

/// The hazards of every unit of the Ranvier.View fixture, joined once per run.
let private viewHazards = lazy (Hazards.all (Join.build (Fixture.viewFragments ())))

let private onViewLine (marker: string) (s: Site) =
    Path.GetFileName s.File = "Views.fs" && s.Line = Fixture.viewLine "Views.fs" marker

/// A site on a line of a made-up file.
let private at (n: int) : Site =
    { File = "Synthetic.fs"
      Line = n
      Column = 0
      EndLine = n
      EndColumn = 1 }

/// Two signals read by one binding (line 3), written one after the other at top level in one block.
let private doubleRunGraph () : ReactiveGraph =
    let node kind many =
        { Kind = kind
          Name = $"{kind}"
          Many = many
          Escapes = false
          UnknownReaders = false
          ReadsUnknown = false
          CustomComparer = false
          CreatedAtInit = false
          Label = $"{kind}" }

    let a, b, binding = at 1, at 2, at 3

    let write (line: int) (target: Site) =
        { At = at line
          Targets = [ target ]
          TargetUnknown = false
          Contexts = [ TopLevel ]
          Certainty = Must
          Value = AlwaysDiffers
          Writer = None
          Block =
            { File = "Synthetic.fs"
              Line = 9
              Column = 0
              EndLine = 20
              EndColumn = 1 }
          MayRepeat = false
          MayRunUnseen = false
          ReadBefore = []
          Posted = false
          In = None }

    { Nodes =
        readOnlyDict [ a, node Signal false; b, node Signal false; binding, node Binding true ]
      Readers =
        readOnlyDict [ a, [ binding, Must ]; b, [ binding, Must ] ]
      Writes = [ write 10 a; write 11 b ]
      Complete = true
      Fields = [] }

/// An effect (line 2) writes n (line 1) before it reads n, at line 10. Another signal m (line 3) has a Must edge into
/// the effect, and a write at top level changes m (line 11).
let private wakerGraph (many: bool) : ReactiveGraph =
    let node kind many =
        { Kind = kind
          Name = $"{kind}"
          Many = many
          Escapes = false
          UnknownReaders = false
          ReadsUnknown = false
          CustomComparer = false
          CreatedAtInit = true
          Label = $"{kind}" }

    let n, c, m = at 1, at 2, at 3

    let write (line: int) (target: Site) (writer: Site option) (context: Context) =
        { At = at line
          Targets = [ target ]
          TargetUnknown = false
          Contexts = [ context ]
          Certainty = Must
          Value = AlwaysDiffers
          Writer = writer
          Block = at line
          MayRepeat = false
          MayRunUnseen = false
          ReadBefore = []
          Posted = false
          In = None }

    { Nodes = readOnlyDict [ n, node Signal false; c, node Effect false; m, node Signal many ]
      Readers = readOnlyDict [ n, [ c, Must ]; m, [ c, Must ] ]
      Writes = [ write 10 n (Some c) (InTracked c); write 11 m None TopLevel ]
      Complete = true
      Fields = [] }

[<Tests>]
let tests =
    testList
        "Reactive.Hazards"
        [ testCase "an unconditional increment in its own reader is violated"
          <| fun () ->
              Expect.equal (hazard "RVR001" "Hazards.fs" "looper").Verdict Verdict.Violated "loop.Value <- loop.Value + 1"

          testCase "a write of a value the loop cannot change settles"
          <| fun () ->
              Expect.equal
                  (hazard "RVR001" "Hazards.fs" "settler").Verdict
                  Verdict.Proven
                  "the value reads source, which target does not reach"

          testCase "two writes to the node an effect reads never settle, and are not proven"
          <| fun () ->
              // Each write is Computed([], false), but together they change the node every run.
              Expect.isTrue (isUnknownBecause "more than once" (hazard "RVR001" "Hazards.fs" "tw1")) "first of two writes"
              Expect.isTrue (isUnknownBecause "more than once" (hazard "RVR001" "Hazards.fs" "tw2")) "second of two writes"

          testCase "a write before the computation reads the node, with nothing else waking it, is unknown"
          <| fun () ->
              let h = hazard "RVR001" "Hazards.fs" "wfWrite"

              Expect.isTrue
                  (isUnknownBecause "before" h)
                  $"its first run writes wf before reading it, so the write wakes nothing (%A{h.Verdict})"

          testCase "a write before the computation reads the node is unknown when the other node it reads is never written"
          <| fun () ->
              let h = hazard "RVR001" "Hazards.fs" "wgWrite"

              Expect.isTrue
                  (isUnknownBecause "before" h)
                  $"nothing writes wake and it does not escape, so the effect runs once (%A{h.Verdict})"

          testCase "a memo between the node and the computation is not another waker"
          <| fun () ->
              let h = hazard "RVR001" "Hazards.fs" "mpWrite"

              Expect.isTrue
                  (isUnknownBecause "before" h)
                  $"the change of mp reaches mpDouble, which the effect reads after the write (%A{h.Verdict})"

          testCase "a read of a memo on the path before the write is violated"
          <| fun () ->
              Expect.equal
                  (hazard "RVR001" "Hazards.fs" "mqWrite").Verdict
                  Verdict.Violated
                  "the run already depends on mq through mqDouble when it writes mq"

          testCase "a write before the computation reads the node is violated once a written node wakes it"
          <| fun () ->
              Expect.equal
                  (hazard "RVR001" "Hazards.fs" "whWrite").Verdict
                  Verdict.Violated
                  "pokeIt writes poke, and a run poke wakes finds wh among its last run's reads"

          testCase "a write before the computation reads the node is violated once an escaped node wakes it"
          <| fun () ->
              Expect.equal
                  (hazard "RVR001" "Hazards.fs" "wjWrite").Verdict
                  Verdict.Violated
                  "unseen code may write shared, and a run shared wakes finds wj among its last run's reads"

          testCase "a write before the computation reads the node is unknown when the waker stands for many instances"
          <| fun () ->
              let feedback (g: ReactiveGraph) =
                  Hazards.all g |> List.filter (fun h -> h.Code = "RVR001" && h.At = at 10) |> List.exactlyOne

              Expect.equal
                  (feedback (wakerGraph false)).Verdict
                  Verdict.Violated
                  "one m, written at top level, wakes the effect again"

              let h = feedback (wakerGraph true)

              Expect.isTrue
                  (isUnknownBecause "before" h)
                  $"the write may change another instance of m than the one the effect reads (%A{h.Verdict})"

          testCase "a write before the computation reads the node is unknown when only the computation writes the other node it reads"
          <| fun () ->
              let h = hazard "RVR001" "Hazards.fs" "wkWrite"

              Expect.isTrue
                  (isUnknownBecause "before" h)
                  $"the effect writes selfGate on some runs only, and a first run that skips it runs once (%A{h.Verdict})"

          testCase "a write before the computation reads the node is unknown when the other node it reads is an escaped memo"
          <| fun () ->
              let h = hazard "RVR001" "Hazards.fs" "wlWrite"

              Expect.isTrue
                  (isUnknownBecause "before" h)
                  $"unseen code may read fixedMemo but not write it, and it reads nothing (%A{h.Verdict})"

          testCase "a feedback message names the node and the kind of computation"
          <| fun () ->
              let h = hazard "RVR001" "Hazards.fs" "looper"
              let line = Fixture.line "Hazards.fs" "looper"

              Expect.equal
                  h.Message
                  $"Feedback write: if `loop` changes on every run, the effect at line {line} runs again forever."
                  "text"

          testCase "two unbatched writes waking one effect are violated"
          <| fun () ->
              let h = hazard "RVR002" "Hazards.fs" "w2"
              Expect.equal h.Verdict Verdict.Violated "both top level, both reach both"

              Expect.equal
                  (h.Related |> List.map (fun s -> Path.GetFileName s.File, s.Line))
                  [ Fixture.at "Hazards.fs" "w1"; Fixture.at "Hazards.fs" "both" ]
                  "the first write, then the effect"

          testCase "the same writes in batch are not reported"
          <| fun () -> noHazard "RVR002" "Hazards.fs" "bw2"

          testCase "writes in a public function are unknown, its callers are unseen"
          <| fun () -> Expect.isTrue (isUnknownBecause "caller context" (hazard "RVR002" "Hazards.fs" "pw2")) "unknown context"

          testCase "writes whose only path passes an async value are unknown"
          <| fun () ->
              Expect.isTrue (isUnknownBecause "async value" (hazard "RVR002" "Hazards.fs" "aw2")) "the async value may merge the re-runs"

          // Fix round 1: H1 Proven only when the loop provably settles.
          testCase "one write site reached through two calls is not proven"
          <| fun () ->
              Expect.isTrue (isNotProven (hazard "RVR001" "Hazards.fs" "copyWrite")) "copy ca; copy cb writes the node twice"

          testCase "two effects writing each other's node are not proven"
          <| fun () ->
              Expect.isTrue (isNotProven (hazard "RVR001" "Hazards.fs" "fcWrite")) "fc's write"
              Expect.isTrue (isNotProven (hazard "RVR001" "Hazards.fs" "feWrite")) "fe's write"

          testCase "a write in an effect created more than once is not proven"
          <| fun () ->
              Expect.isTrue (isNotProven (hazard "RVR001" "Hazards.fs" "mkWrite")) "two instances fight over the node"

          testCase "a closure writing the node from unseen code is not proven"
          <| fun () ->
              Expect.isTrue (isNotProven (hazard "RVR001" "Hazards.fs" "runnerWrite")) "cbs runs inside the effect"

          testCase "a violated feedback write in a memo nothing pulls is unknown"
          <| fun () ->
              Expect.isTrue (isUnknownBecause "pulls" (hazard "RVR001" "Hazards.fs" "memoWrite")) "no effect reads the memo"

          testCase "a write to a parameter of a public function is not dead"
          <| fun () ->
              Expect.isTrue (isUnknownBecause "target" (hazard "RVR003" "Hazards.fs" "resetWrite")) "outside callers pass other nodes"

          testCase "a write to two nodes, one of them read, is not dead"
          <| fun () ->
              Expect.isTrue (isUnknownBecause "targets" (hazard "RVR003" "Hazards.fs" "helperWrite")) "x is read"

          testCase "an effect created after the writes is not woken twice"
          <| fun () -> noHazard "RVR002" "Hazards.fs" "lateW2"

          testCase "an effect another function creates after the writes is unknown, not violated"
          <| fun () ->
              let h = hazard "RVR002" "Hazards.fs" "cfgW2"

              Expect.isTrue
                  (isUnknownBecause "may not exist" h)
                  $"main writes width and height, then startUi creates the effect: it runs once (%A{h.Verdict})"

          // Fix round 2: a batch hides UnknownContext, not the unseen writer.
          testCase "a closure that batches its write from unseen code is not proven"
          <| fun () ->
              Expect.isTrue (isNotProven (hazard "RVR001" "Hazards.fs" "batchRunnerWrite")) "bcbs runs inside the effect"

          testCase "a public function that batches its write is not proven"
          <| fun () ->
              Expect.isTrue (isNotProven (hazard "RVR001" "Hazards.fs" "pubRunnerWrite")) "callers may run it inside the effect"

          testCase "a third effect fed by an unseen write is not proven"
          <| fun () ->
              Expect.isTrue (isNotProven (hazard "RVR001" "Hazards.fs" "tcWrite")) "td writes tn when the closure fires"

          // Pending: a known gap (Task 5 ledger). The Proven read check looks at the loop's region and the nodes unseen
          // code writes, not at the nodes the computations those wake write (vd writes vr). H1 Proven publishes
          // nothing today; this test keeps the gap in view until it does.
          ptestCase "a value read that a computation woken by unseen code writes is not proven"
          <| fun () ->
              let h = hazard "RVR001" "Hazards.fs" "vcWrite"
              Expect.isTrue (isNotProven h) $"vd writes vr when the closure vc runs fires (%A{h.Verdict})"

          testCase "a write nothing reads is dead"
          <| fun () -> Expect.equal (hazard "RVR003" "Hazards.fs" "deadWrite").Verdict Verdict.Violated "orphan has no readers"

          testCase "an escaped node's write is unknown, not dead"
          <| fun () ->
              Expect.isTrue (isUnknownBecause "escapes" (hazard "RVR003" "Unknowns.fs" "writeO")) "o escapes through sink"

          testCase "messages state the value condition"
          <| fun () ->
              let h = hazard "RVR002" "Hazards.fs" "w2"
              Expect.stringContains h.Message "if `x` and `y` both change" "H2 condition"
              Expect.stringContains h.Message "Wrap the writes in `batch`." "H2 advice"

              Expect.equal
                  (hazard "RVR003" "Hazards.fs" "deadWrite").Message
                  "Dead write: nothing reads `orphan` reactively, so this write wakes nothing."
                  "H3 text"

          testCase "no dead write on a write a binding reads"
          <| fun () ->
              for marker in [ "vlabelw"; "vbump" ] do
                  Expect.isEmpty
                      (viewHazards.Force()
                       |> List.filter (fun h -> h.Code = "RVR003" && onViewLine marker h.At))
                      $"no RVR003 at @{marker}"

          testCase "a dead write in a handler is still dead"
          <| fun () ->
              match
                  viewHazards.Force()
                  |> List.filter (fun h -> h.Code = "RVR003" && onViewLine "vhookedWrite" h.At)
              with
              | [ h ] -> Expect.equal h.Verdict Verdict.Violated "read only by the untracked hook"
              | found -> failtestf "expected one RVR003 at @vhookedWrite, found %A" found

          testCase "a double run names a binding as a binding"
          <| fun () ->
              match Hazards.all (doubleRunGraph ()) |> List.filter (fun h -> h.Code = "RVR002") with
              | [ h ] ->
                  Expect.isTrue (isUnknownBecause "a path to the binding" h) $"the reason names a binding (%A{h.Verdict})"
                  Expect.isTrue (h.Message.Contains "the binding at line 3 runs twice") h.Message
              | found -> failtestf "expected one RVR002, found %A" found
        ]
