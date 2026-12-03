module Rfs.Reactive.Tests.RecordTests

open System.IO
open Expecto
open Rfs.Reactive

/// The project graph of every unit of the fixture, joined once per run.
let private graph = lazy (Join.build (Fixture.fragments ()))

let private file = "Records.fs"

let private onLine (marker: string) (s: Site) =
    (Path.GetFileName s.File, s.Line) = Fixture.at file marker

/// The node created on the marked line of Records.fs.
let private nodeAt (marker: string) : Site =
    match graph.Force().Nodes.Keys |> Seq.filter (onLine marker) |> List.ofSeq with
    | [ s ] -> s
    | found -> failtestf "expected one node on @%s, found %A" marker found

let private infoAt (marker: string) : NodeInfo = graph.Force().Nodes[nodeAt marker]

let private readersOf (marker: string) : (Site * Certainty) list =
    match graph.Force().Readers.TryGetValue(nodeAt marker) with
    | true, readers -> readers
    | _ -> []

/// The write on the marked line of Records.fs.
let private writeAt (marker: string) : WriteInfo =
    match graph.Force().Writes |> List.filter (fun w -> onLine marker w.At) with
    | [ w ] -> w
    | found -> failtestf "expected one write on @%s, found %A" marker found

let private nodesAt (markers: string list) : Site list = markers |> List.map nodeAt |> List.sort

/// A site on a line of a made-up file, for fragments written by hand.
let private line (n: int) : Site =
    { File = "Synthetic.fs"
      Line = n
      Column = 0
      EndLine = n
      EndColumn = 1 }

[<Tests>]
let tests =
    testList
        "Reactive.Records"
        [ testCase "a field read names the node stored into it"
          <| fun () ->
              let write = writeAt "rbump"
              Expect.equal write.Targets [ nodeAt "rcount" ] "model.Count is the count build stored"
              Expect.isFalse write.TargetUnknown "model is built by build, a private function"
              Expect.equal write.Certainty Must "one node, on every run"

          testCase "a field read in an effect is a reader edge"
          <| fun () ->
              Expect.contains (readersOf "rcount") (nodeAt "rwatch", Must) "the watcher reads model.Count on every run"

          testCase "a copy-and-update keeps the other fields' nodes"
          <| fun () ->
              Expect.equal (writeAt "rcopy").Targets [ nodeAt "rcount" ] "the copy's Count is model's"
              let label = writeAt "rlabelw"
              Expect.equal label.Targets (nodesAt [ "rlabel"; "rlabel2" ]) "Label's field set holds both labels"
              Expect.equal label.Certainty May "one of two nodes"
              Expect.isFalse label.TargetUnknown "every Model is built in the project"

          testCase "a holder inside a holder is followed"
          <| fun () -> Expect.equal (writeAt "rnested").Targets [ nodeAt "rcount" ] "boxed.Inner is model"

          testCase "a node through box, an auto-property and a cast"
          <| fun () ->
              let write = writeAt "rsession"
              Expect.equal write.Targets (nodesAt [ "rlabel"; "rlabel2" ]) "State holds model, boxed"
              Expect.isFalse write.TargetUnknown "Session is private, and its State starts null"

          testCase "an anonymous record's field is followed"
          <| fun () -> Expect.equal (writeAt "ranon").Targets [ nodeAt "rflag" ] "anon.Flag is the flag stored"

          testCase "a generic holder's field set spans every instantiation"
          <| fun () ->
              let write = writeAt "pairWrite"
              Expect.equal write.Targets (nodesAt [ "pa"; "pb" ]) "one field set for Pair<'a>"
              Expect.equal write.Certainty May "one of two nodes"

          testCase "a field assignment adds to the field set"
          <| fun () ->
              let write = writeAt "cellWrite"
              Expect.equal write.Targets (nodesAt [ "cell"; "cell2" ]) "the construction's and the assignment's"
              Expect.isFalse write.TargetUnknown "Cell is private"

          testCase "use on a record disposes through its own member"
          <| fun () -> Expect.isFalse (infoAt "res").Escapes "Res.Dispose keeps nothing"

          testCase "a holder given to opaque code escapes its type and the holders it stores"
          <| fun () ->
              Expect.isTrue (infoAt "leak").Escapes "sink gets an Outer, whose In holds a Leaky"
              Expect.isFalse (infoAt "rcount").Escapes "no Model reaches unseen code"

          testCase "a public holder value escapes its type"
          <| fun () -> Expect.isTrue (infoAt "shs").Escapes "shared is public"

          testCase "a holder from a public function's parameter adds unknown"
          <| fun () ->
              let write = writeAt "pubwrite"
              Expect.equal write.Targets [ nodeAt "shs" ] "x.S is the S shared stored"
              Expect.isTrue write.TargetUnknown "outside code may pass its own Shared"

          testCase "a settable field of an escaped holder type may hold an unseen node"
          <| fun () ->
              let write = writeAt "openWrite"
              Expect.equal write.Targets [ nodeAt "opn" ] "opened.O is the O stored"
              Expect.isTrue write.TargetUnknown "outside code may set O of opened"

          testCase "rebase moves the sites in stores, field reads and returns"
          <| fun () ->
              let s = Local(line 2)

              let fragment =
                  { File = "Synthetic.fs"
                    StartLine = 1
                    Events =
                      [ Store(Bound(Local(line 3)), "T", "F", Node(line 4), line 5)
                        Escape(FieldRead(Param(s, 0), "T", "F", false), line 6, [ Body s ])
                        Bind(Returns s, FieldRead(Bound(Local(line 7)), "T", "F", true)) ]
                    Defines = []
                    Opaque = false }

              let moved = Local(line 5)

              Expect.equal
                  (Fragment.rebase 4 fragment).Events
                  [ Store(Bound(Local(line 6)), "T", "F", Node(line 7), line 8)
                    Escape(FieldRead(Param(moved, 0), "T", "F", false), line 9, [ Body moved ])
                    Bind(Returns moved, FieldRead(Bound(Local(line 10)), "T", "F", true)) ]
                  "every site moved by 3"

          testCase "a public holder class escapes its type through its constructor"
          <| fun () -> Expect.isTrue (infoAt "sbox").Escapes "outside code may build a SharedBox and read its SB"

          testCase "a subclass given to opaque code escapes its base's fields"
          <| fun () -> Expect.isTrue (infoAt "lbase").Escapes "sink gets a LeakSub, whose LB its LeakBase constructor made"

          testCase "a base constructor that leaks this escapes its subclass's fields"
          <| fun () ->
              Expect.isTrue (infoAt "thisBase").Escapes "sink gets this, a ThisBase"
              Expect.isTrue (infoAt "thisSub").Escapes "this may be a ThisSub, whose TS outside code then reads"

          testCase "a base let function that leaks self escapes its subclass's fields"
          <| fun () ->
              Expect.isTrue (infoAt "letBase").Escapes "publish gives self, a LetBase, to sink"
              Expect.isTrue (infoAt "letSub").Escapes "LetSub().Publish gives the LetSub itself"

          testCase "a base constructor that holds no node and leaks this escapes its subclass's fields"
          <| fun () -> Expect.isTrue (infoAt "plainSub").Escapes "PlainBase's constructor gives sink a PlainSub"

          testCase "a member of a base class that holds no node escapes its receiver"
          <| fun () ->
              Expect.isTrue (infoAt "plainLetSub").Escapes "PlainLetSub().Publish may give the PlainLetSub to unseen code"

          testCase "equality on a holder with its own Equals escapes it"
          <| fun () -> Expect.isTrue (infoAt "ceq").Escapes "(=) runs Custom.Equals, which may keep its argument"

          testCase "equality on a holder of a Ranvier interface escapes it"
          <| fun () ->
              // a = b runs FakeReactive.Equals on a.VR, which gives b.VR, a FakeReactive, to sink.
              Expect.isTrue (infoAt "fakeNode").Escapes "b's FakeReactive reaches sink"

          testCase "equality on an unsealed holder class escapes it"
          <| fun () -> Expect.isTrue (infoAt "ceqBase").Escapes "(=) on a CBase may run a subclass's Equals"

          testCase "an object expression over a holder base escapes its fields"
          <| fun () -> Expect.isTrue (infoAt "objBase").Escapes "sink gets an ObjBase, whose OB its constructor made"

          testCase "a method's receiver carries the instance's fields"
          <| fun () ->
              let write = writeAt "ctrBump"
              Expect.equal write.Targets [ nodeAt "ctr" ] "counter's c is the c its constructor made"
              Expect.isFalse write.TargetUnknown "Counter is private, and counter is built by its constructor"

          testCase "a local let names its node when no field does"
          <| fun () ->
              Expect.equal (infoAt "rlocal").Label "open'" "let open' = createSignal false, stored nowhere"
              Expect.equal (infoAt "rcount").Label "Count" "build stores count into Model.Count: the field wins over count"

          testCase "a backing field's @ is dropped"
          <| fun () -> Expect.equal (infoAt "sbox").Label "SB" "member val SB stores into SB@"

          testCase "a local the compiler made names no node"
          <| fun () ->
              let label = (infoAt "rmatched").Label
              Expect.isFalse (label = "matchValue" || label = "patternInput") $"match createSignal 0 with: {label}"
              let created = Fixture.line file "rmatched"
              Expect.equal label $"signal at line {created}" "no module value, field or source let names it"

          testCase "a mutable local names its node"
          <| fun () -> Expect.equal (infoAt "rmutable").Label "current" "let mutable current = createSignal 0"

          testCase "a write after a let is in the function that holds it"
          <| fun () ->
              // FCS gives a let the range of its binding, not of the body after it.
              Expect.equal (writeAt "pairWrite").In (Some "pairs") "a.Item.Value <- 5 follows let a and let b in pairs"

          testCase "a constructor's definition is named after its type"
          <| fun () ->
              let names =
                  Fixture.fragments ()
                  |> List.collect (fun f -> f.Defines)
                  |> List.filter (fun d -> Path.GetFileName d.Site.File = file)
                  |> List.map (fun d -> d.Name)

              Expect.contains names "Counter" "type private Counter() has a constructor"

          testCase "a class's auto-property is a field"
          <| fun () ->
              match graph.Force().Fields |> List.filter (fun i -> onLine "sbox" i.Decl) with
              | [ sb ] ->
                  Expect.equal (sb.Holder, sb.Field) ("Records.SharedBox", "SB@") "the backing field, as Store names it"
                  Expect.equal sb.Nodes [ nodeAt "sbox" ] "member val SB = createSignal 0 stores into SB@"
              | found -> failtestf "expected one FieldInfo declared on @sbox, found %A" found

          testCase "a same-file augmentation declares no field again"
          <| fun () ->
              let shared = graph.Force().Fields |> List.filter (fun i -> i.Holder = "Records.SharedBox")
              Expect.equal [ for i in shared -> i.Field ] [ "SB@" ] "one FieldInfo for SB, with type SharedBox with member _.Tag below"

          testCase "a field that holds only holders has no FieldInfo"
          <| fun () ->
              let boxed = graph.Force().Fields |> List.filter (fun i -> i.Holder = "Records.Boxed")
              Expect.isEmpty boxed "Boxed.Inner holds model, a Model, and no node"

          testCase "an anonymous record declares no field"
          <| fun () ->
              let anon = graph.Force().Fields |> List.filter (fun i -> i.Holder.StartsWith "{|")
              Expect.isEmpty anon "anon's Flag has a field set, but no type declares it"

          testCase "a store through a parameter that a later call gives does not escape"
          <| fun () ->
              // The fixpoint's first pass meets props.Hub.State <- box panel before the call that gives props its value.
              Expect.isFalse (infoAt "shown").Escapes "props is the Props built below it, whose Hub is a Hub built here"
              Expect.contains (readersOf "shown") (nodeAt "panelWatch", Must) "the watcher reads the Panel back through props" ]
