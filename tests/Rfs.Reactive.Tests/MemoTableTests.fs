/// Ranvier 0.2.5's MemoTable in the analysis: the creators and factories, the readers, the memoTable CE, a table in a
/// record, a table that reads itself or another table, and the lenses and hazards through a table. The fixture is
/// tests/fixtures/Reactive/MemoTables.fs.
module Rfs.Reactive.Tests.MemoTableTests

open System.IO
open Expecto
open FSharp.Compiler.Symbols
open Rfs.Reactive
open Rfs.Reactive.Hazards
open Rfs.Reactive.Queries

let private file = "MemoTables.fs"

/// The project graph of every unit of the fixture, joined once per run.
let private graph = lazy (Join.build (Fixture.fragments ()))

let private hazards = lazy (Hazards.all (graph.Force()))

let private onLine (marker: string) (s: Site) =
    (Path.GetFileName s.File, s.Line) = Fixture.at file marker

/// The node created on the marked line of MemoTables.fs.
let private nodeAt (marker: string) : Site =
    match graph.Force().Nodes.Keys |> Seq.filter (onLine marker) |> List.ofSeq with
    | [ s ] -> s
    | found -> failtestf "expected one node on @%s, found %A" marker found

let private infoAt (marker: string) : NodeInfo = graph.Force().Nodes[nodeAt marker]

let private readersOf (marker: string) : (Site * Certainty) list =
    match graph.Force().Readers.TryGetValue(nodeAt marker) with
    | true, readers -> readers
    | _ -> []

/// Whether the computation created on the second marker's line reads the node created on the first's.
let private reads (node: string) (computation: string) : bool =
    readersOf node |> List.exists (fun (c, _) -> c = nodeAt computation)

let private one (what: string) (marker: string) (found: 'T list) : 'T =
    match found with
    | [ x ] -> x
    | _ -> failtestf "expected one %s on @%s, found %A" what marker found

let private writeText (marker: string) =
    writeLenses (graph.Force()) (Fixture.path file)
    |> List.filter (fun l -> onLine marker l.At)
    |> one "write lens" marker
    |> LensText.write

let private wakeText (marker: string) =
    wakeLenses (graph.Force()) (Fixture.path file)
    |> List.filter (fun l -> onLine marker l.At)
    |> one "wake lens" marker
    |> LensText.wake

let private hazardsOn (code: string) (marker: string) =
    hazards.Force() |> List.filter (fun h -> h.Code = code && onLine marker h.At)

let private hazard (code: string) (marker: string) : Hazard = hazardsOn code marker |> one code marker

let private noHazard (code: string) (marker: string) =
    Expect.isEmpty (hazardsOn code marker) $"no {code} on @{marker}"

let private isUnknownBecause (text: string) (h: Hazard) =
    match h.Verdict with
    | Verdict.Unknown why -> why.Contains text
    | _ -> false

/// The reads the walk extracts on the marked line: each one's target and frames, innermost first.
let private extractedReads (marker: string) : (NodeRef * Frame list) list =
    Fixture.fragments ()
    |> List.collect (fun f -> f.Events)
    |> List.choose (fun e ->
        match e with
        | Read(target, at, _, frames) when onLine marker at -> Some(target, frames)
        | _ -> None)

/// The innermost frame that decides tracking (Tracked or Untracked), and the computation of the innermost Tracked one.
let private tracking (frames: Frame list) =
    frames |> List.tryFind (fun f -> f.IsTracked || f = Untracked),
    frames
    |> List.tryPick (fun f ->
        match f with
        | Tracked(c, _) -> Some c
        | _ -> None)

/// A read of the module value of that name: Bound to its key.
let private ofValue (name: string) (target: NodeRef) = target = Bound(Global("P:MemoTables." + name))

/// The Ranvier assembly the fixture references.
let private ranvier () : FSharpAssembly =
    (snd (Fixture.checkResults file)).ProjectContext.GetReferencedAssemblies()
    |> List.find (fun a -> a.SimpleName = "Ranvier")

let rec private entitiesOf (e: FSharpEntity) : seq<FSharpEntity> =
    seq {
        yield e

        for n in e.NestedEntities do
            yield! entitiesOf n
    }

/// The one member of the Ranvier entity of that full name with that compiled name.
let private memberOf (entity: string) (compiledName: string) : FSharpMemberOrFunctionOrValue =
    let e =
        (ranvier ()).Contents.Entities
        |> Seq.collect entitiesOf
        |> Seq.find (fun e -> e.TryFullName = Some entity)

    match e.MembersFunctionsAndValues |> Seq.filter (fun m -> m.CompiledName = compiledName) |> List.ofSeq with
    | [ m ] -> m
    | found -> failtestf "expected one %s in %s, found %d" compiledName entity found.Length

/// A parameter that takes a function, an optional one included.
let private takesFunction (p: FSharpParameter) =
    p.Type.IsFunctionType
    || (p.IsOptionalArg
        && p.Type.GenericArguments.Count = 1
        && p.Type.GenericArguments[0].IsFunctionType)

[<Tests>]
let tests =
    testList
        "Reactive.MemoTables"
        [ testCase "the MemoTable names the model uses are types of Ranvier 0.2.6"
          <| fun () ->
              let types =
                  set [ for e in (ranvier ()).Contents.Entities |> Seq.collect entitiesOf -> defaultArg e.TryFullName "" ]

              for name in [ ApiModel.tableType; ApiModel.tableKeyToken ] do
                  Expect.isTrue (types.Contains name) $"{name} is a type of the fixture's Ranvier"

              Expect.isTrue (ApiModel.nodeTypeNames.Contains ApiModel.tableType) "a table is a node type"

          testCase "every creator and factory gives each lambda its slot"
          <| fun () ->
              let compute = Slot.Tracked
              let api = "Ranvier.Api"
              let factory = "Ranvier.MemoTable"

              let expected =
                  [ api, "createMemoTable", [ 1, compute, "compute" ], false
                    api, "createMemoTableWithComparer", [ 2, compute, "compute" ], true
                    api, "createMemoTableWeighted", [ 1, Slot.Tracked, "weigh"; 2, compute, "compute" ], false
                    api, "createMemoTableByStamp", [ 1, Slot.Tracked, "stampOf"; 2, compute, "compute" ], true
                    api,
                    "createMemoTableByStampWeighted",
                    [ 1, Slot.Tracked, "weigh"; 2, Slot.Tracked, "stampOf"; 3, compute, "compute" ],
                    true
                    factory, "Create", [ 1, compute, "compute"; 5, Slot.Untracked, "onCycle" ], true
                    factory,
                    "CreateWeighted",
                    [ 1, Slot.Tracked, "weigh"; 2, compute, "compute"; 6, Slot.Untracked, "onCycle" ],
                    true
                    factory,
                    "CreateByStamp",
                    [ 1, Slot.Tracked, "stampOf"; 2, compute, "compute"; 6, Slot.Untracked, "onCycle" ],
                    true
                    factory,
                    "CreateByStampWeighted",
                    [ 1, Slot.Tracked, "weigh"
                      2, Slot.Tracked, "stampOf"
                      3, compute, "compute"
                      7, Slot.Untracked, "onCycle" ],
                    true ]

              for entity, name, slots, custom in expected do
                  let m = memberOf entity name
                  let role = Creates(NodeKind.Memo, [ for i, slot, _ in slots -> i, slot ], custom)
                  Expect.equal (ApiModel.roleOf ApiModel.core m) (Some role) name

                  let ps = [ for g in m.CurriedParameterGroups do for p in g -> p ]

                  for i, _, parameter in slots do
                      Expect.equal ps[i].Name (Some parameter) $"{name}'s parameter {i}"
                      Expect.isTrue (takesFunction ps[i]) $"{name}'s {parameter} is a lambda"

                  let lambdas = ps |> List.filter takesFunction
                  Expect.equal lambdas.Length slots.Length $"every lambda of {name} has a slot"

          testCase "every table is a memo node, the comparer and stamp ones custom"
          <| fun () ->
              let expected =
                  [ "mtT1", false; "mtT2", true; "mtT3", false; "mtT4", true; "mtT5", true; "mtT6", true; "mtT7", true
                    "mtT8", true; "mtT9", true; "mtT10", true; "ceBind", false; "ceHeader", true; "ceCmp", true
                    "ceGraph", false ]

              for marker, custom in expected do
                  let info = infoAt marker
                  Expect.equal info.Kind NodeKind.Memo $"@{marker} is a memo"
                  Expect.equal info.CustomComparer custom $"@{marker}'s comparer"

          testCase "a table's body is tracked by the table"
          <| fun () ->
              for i in 1..10 do
                  Expect.contains (readersOf $"mtS{i}") (nodeAt $"mtT{i}", Must) $"t{i} reads s{i} on every run"

          testCase "weigh and stampOf are read by the table"
          <| fun () ->
              Expect.contains (readersOf "mtW3") (nodeAt "mtT3", Must) "weigh reads w3"
              Expect.contains (readersOf "mtP4") (nodeAt "mtT4", Must) "stampOf reads p4"
              Expect.contains (readersOf "ceW") (nodeAt "ceHeader", Must) "maxWeight's weigh reads cw"
              Expect.contains (readersOf "ceSt") (nodeAt "ceHeader", Must) "stamp's stampOf reads cst"

          testCase "onCycle runs untracked"
          <| fun () ->
              Expect.isEmpty (readersOf "mtC7") "onCycle = (fun _ -> c7.Value)"
              Expect.isEmpty (readersOf "ceCy") "onCycle (fun _ -> ccy.Value)"

              // The lambda is walked: its read of c7 is there, untracked, inside the table's run.
              let c7Reads = extractedReads "mtT7" |> List.filter (fst >> ofValue "c7")
              Expect.isNonEmpty c7Reads "onCycle's body is walked"

              for _, frames in c7Reads do
                  Expect.equal (tracking frames) (Some Untracked, Some(nodeAt "mtT7")) "untracked, in t7's run"

          testCase "every reader of a table reads it, as a may edge"
          <| fun () ->
              let readers =
                  [ "rdGet"; "rdTryGet"; "rdFnGet"; "rdFnTryGet"; "rdAt"; "rdTryAt"; "rdCtor"; "rdTryCtor"; "rdTryRead"
                    "rdExisting"; "mtOuter" ]

              for marker in readers do
                  Expect.contains (readersOf "mtT1") (nodeAt marker, May) $"@{marker} reads t1"
                  Expect.isFalse (infoAt marker).ReadsUnknown $"@{marker} resolves its read"

              Expect.isFalse (readersOf "mtT1" |> List.exists (fun (_, c) -> c = Must)) "no read of a table is must"

          testCase "an inspection of a table reads nothing"
          <| fun () ->
              Expect.isFalse (reads "mtT1" "rdPeek") "PeekResident is untracked"
              Expect.isFalse (reads "mtT1" "rdQueries") "the counts and flags are untracked"
              Expect.isFalse (infoAt "rdQueries").ReadsUnknown "and read no node"

          testCase "a let! of the key keeps tracking up to the next let!"
          <| fun () ->
              Expect.contains (readersOf "ceKb") (nodeAt "ceBind", Must) "let v = kb.Value after let! k"
              Expect.contains (readersOf "ceKx") (nodeAt "ceBind", Must) "let! x = kx"
              Expect.isFalse (infoAt "ceBind").ReadsUnknown "the key is no node"

          testCase "a let! of the key followed by return runs the return untracked"
          <| fun () ->
              Expect.isEmpty (readersOf "ceKr") "return k + kr.Value"

              // The return is walked: its read of kr is there, untracked, inside the table's run.
              let krReads = extractedReads "ceReturn" |> List.filter (fst >> ofValue "kr")
              Expect.isNonEmpty krReads "the return expression is walked"

              for _, frames in krReads do
                  Expect.equal (tracking frames) (Some Untracked, Some(nodeAt "ceReturn")) "untracked, in the table's run"

              Expect.equal (wakeText "ceReturn") "woken by 0 signals · 0 write sites" "the table's lens"
              Expect.equal (writeText "ceKrWrite") "wakes nothing" "the write's hint names no table"
              Expect.equal (hazard "RVR003" "ceKrWrite").Verdict Verdict.Violated "nothing reads kr"

          testCase "and! over the key reads the source"
          <| fun () ->
              Expect.contains (readersOf "ceKa") (nodeAt "ceAnd", Must) "let! k = memoTable.key and! x = ka"
              Expect.contains (readersOf "ceKc") (nodeAt "ceAndKey", Must) "let! x = kc and! k = memoTable.key"
              Expect.isFalse (infoAt "ceAnd").ReadsUnknown "the key token reads nothing"
              Expect.isFalse (infoAt "ceAndKey").ReadsUnknown "on either side of and!"

          testCase "Run probes the body in the caller up to the key, and each slot runs all of it"
          <| fun () ->
              Expect.contains (readersOf "cePre") (nodeAt "prefixE", Must) "let p = pre.Value, at Run"
              Expect.contains (readersOf "cePre") (nodeAt "prefixTable", Must) "and in each slot"
              Expect.contains (readersOf "cePost") (nodeAt "prefixTable", Must) "let q = post.Value, after the key"
              Expect.isFalse (reads "cePost" "prefixE") "the probe stops at let! k = memoTable.key"

          testCase "a structural member in a table's body runs in the slots, not in the probe"
          <| fun () ->
              Expect.contains (readersOf "ceTf") (nodeAt "forTable", May) "for _ in [ 1; 2 ] do ignore tf.Value"
              Expect.isFalse (reads "ceTf" "forE") "Run's probe builds the loop as a thunk"
              Expect.isFalse (infoAt "forTable").ReadsUnknown "For and Combine are modelled"

          testCase "a let rec over a value that is no table is walked where it is bound"
          <| fun () ->
              // The effect node is made once, when selfStopping forces it; its read of itself resolves, and disposing it
              // through IDisposable hands it to code the walk cannot see.
              let info = infoAt "mtSelfStop"
              Expect.equal info.Kind NodeKind.Effect "createEffectNode"
              Expect.isFalse info.Many "made once, not in a lambda the walk cannot see"
              Expect.isTrue info.Escapes "node.Dispose () through IDisposable"
              Expect.isFalse info.ReadsUnknown "its reads resolve"
              Expect.contains (readersOf "mtStop") (nodeAt "mtSelfStop", Must) "stop.Value on every run"

          testCase "a table in a record field is followed"
          <| fun () ->
              Expect.contains (readersOf "mtRec") (nodeAt "mtRecRead", May) "holder.Main.Get 0"
              Expect.isFalse (infoAt "mtRecRead").ReadsUnknown "holder.Main is the table"

          testCase "a table passed to a function is followed"
          <| fun () -> Expect.contains (readersOf "mtT6") (nodeAt "mtParamRead", May) "viaParam t6"

          testCase "a table's read of itself adds no edge"
          <| fun () ->
              for table, self, seed in [ "mtFib", "mtFibSelf", "mtFseed"; "mtLocalFib", "mtLocalSelf", "mtLseed" ] do
                  // The walk does extract the tracked read of the table by its own run: Join drops that edge.
                  let selfReads =
                      extractedReads self
                      |> List.filter (fun (_, frames) -> tracking frames = (Some(Tracked(nodeAt table, true)), Some(nodeAt table)))

                  Expect.isNonEmpty selfReads $"@{table}'s body reads it, tracked, through let rec"
                  Expect.isFalse (reads table table) $"@{table}'s read of itself is no edge"
                  Expect.isFalse (infoAt table).ReadsUnknown $"@{table}'s read of itself resolves"
                  Expect.isTrue (reads seed table) $"@{table} reads its seed"

              Expect.contains (readersOf "mtFib") (nodeAt "mtFibWrite", May) "fibE reads fib"
              Expect.equal (wakeText "mtFibWrite") "woken by 1 signal · 0 write sites" "fibE's lens"

          testCase "a write in a table that reads itself is no feedback"
          <| fun () ->
              // logged writes flog, which nothing reads. Its read of itself resolves, so no unknown read makes the
              // write a possible feedback.
              Expect.isFalse (reads "mtLogged" "mtLogged") "logged.Get (k - 1) is no edge"
              Expect.isFalse (infoAt "mtLogged").ReadsUnknown "logged's read of itself resolves"
              noHazard "RVR001" "mtLogWrite"

          testCase "the write lens on a signal a table reads"
          <| fun () -> Expect.equal (writeText "mtHintWrite") "may run 1 effect · via 1 memo · now" "hs.Value <- 1"

          testCase "the wake lens on an effect that reads a table, and on the table"
          <| fun () ->
              Expect.equal (wakeText "mtHe") "woken by 1 signal · 1 write site" "ht.Get 0"
              Expect.equal (wakeText "mtHt") "woken by 1 signal · 1 write site" "k + hs.Value"

          testCase "a feedback write through a table is reported, and not proven either way"
          <| fun () ->
              let h = hazard "RVR001" "mtLoopWrite"
              Expect.isTrue (isUnknownBecause "conditional" h) $"the table's cutoff may stop the loop (%A{h.Verdict})"
              Expect.equal (hazard "RVR001" "mtMemoLoopWrite").Verdict Verdict.Violated "the same loop through a memo"

          testCase "a feedback write of a table's count is not proven to settle"
          <| fun () ->
              let h = hazard "RVR001" "mtRunsWrite"
              Expect.notEqual h.Verdict Verdict.Proven $"sr.Value <- srt.SlotRuns 0 changes on every run (%A{h.Verdict})"

          testCase "a value computed from a table's queries reads the table"
          <| fun () ->
              let write = graph.Force().Writes |> List.filter (fun w -> onLine "mtQueryWrite" w.At) |> one "write" "mtQueryWrite"

              match write.Value with
              | Computed(reads, _) -> Expect.contains reads (Node(nodeAt "mtSrt")) "evict, PeekResident and ResidentCount"
              | AlwaysDiffers -> failtest "the value is computed"

              Expect.isFalse (reads "mtSrt" "mtQueryEffect") "and adds no edge"

          testCase "a feedback write of a constant through a table settles"
          <| fun () ->
              Expect.equal (hazard "RVR001" "mtSettleWrite").Verdict Verdict.Proven "ps.Value <- 3, which pt reads"

          testCase "a write the loop through a table does not read is no feedback"
          <| fun () -> noHazard "RVR001" "mtQuietWrite"

          testCase "two unbatched writes reaching an effect through a table are reported"
          <| fun () ->
              let h = hazard "RVR002" "mtDw2"
              Expect.isTrue (isUnknownBecause "conditional" h) $"the table may not wake the effect (%A{h.Verdict})"

          testCase "an unbatched pair of which only one write reaches the table's effect is not reported"
          <| fun () ->
              // ob is read only by ot's onCycle, which runs untracked: it does not reach oe.
              Expect.equal (writeText "mtOw1") "may run 1 effect · via 1 memo · now" "oa reaches oe through ot"
              Expect.equal (writeText "mtOw2") "wakes nothing" "ob reaches nothing"
              noHazard "RVR002" "mtOw2"

          testCase "a write to a signal only an untracked part of a table reads is dead"
          <| fun () ->
              Expect.equal (hazard "RVR003" "ceCyWrite").Verdict Verdict.Violated "onCycle reads ccy"
              Expect.equal (hazard "RVR003" "mtC7Write").Verdict Verdict.Violated "onCycle reads c7"

          testCase "a write to a signal a table tracks is not dead"
          <| fun () ->
              for marker in [ "mtS1Write"; "mtW3Write"; "ceKbWrite" ] do
                  noHazard "RVR003" marker

          testCase "a table nobody reads is a memo nobody reads"
          <| fun () ->
              Expect.equal (writeText "mtUsWrite") (writeText "mtUmsWrite") "the same lens"
              Expect.equal (writeText "mtUsWrite") "wakes nothing" "neither is read"

              for code in [ "RVR001"; "RVR002"; "RVR003" ] do
                  noHazard code "mtUsWrite"
                  noHazard code "mtUmsWrite"

          testCase "no unit of the MemoTables fixture is Opaque"
          <| fun () ->
              let fallen =
                  Fixture.fragments ()
                  |> List.filter (fun f -> Path.GetFileName f.File = file && f.Opaque)
                  |> List.map (fun f -> f.StartLine)

              Expect.isEmpty fallen "every unit of MemoTables.fs is walked" ]
