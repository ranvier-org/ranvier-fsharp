/// Ranvier 0.2.4 in the analysis, run against the fixture's Ranvier 0.2.6: createRoot, a node held in a Ranvier struct,
/// the scope CEs and their builder members, CEs the analysis does not model, the 0.2.4 lambda creators, and the node CEs
/// (memo, effect, signal, ...). The fixture is tests/fixtures/Reactive/Ces.fs. 0.2.5's MemoTable is in MemoTableTests,
/// and 0.2.6's ports, bridges and bridge CE are in PortTests.
module Rfs.Reactive.Tests.CeTests

open System.Collections.Generic
open System.IO
open Expecto
open FSharp.Compiler.Symbols
open Rfs.Reactive

/// The project graph of every unit of the fixture, joined once per run.
let private graph = lazy (Join.build (Fixture.fragments ()))

let private onLine (marker: string) (s: Site) =
    (Path.GetFileName s.File, s.Line) = Fixture.at "Ces.fs" marker

/// The node created on the marked line of Ces.fs.
let private nodeAt (marker: string) : Site =
    match graph.Force().Nodes.Keys |> Seq.filter (onLine marker) |> List.ofSeq with
    | [ s ] -> s
    | found -> failtestf "expected one node on @%s, found %A" marker found

let private infoAt (marker: string) : NodeInfo = graph.Force().Nodes[nodeAt marker]

let private readersOf (marker: string) : (Site * Certainty) list =
    match graph.Force().Readers.TryGetValue(nodeAt marker) with
    | true, readers -> readers
    | _ -> []

/// The write on the marked line of Ces.fs.
let private writeAt (marker: string) : WriteInfo =
    match graph.Force().Writes |> List.filter (fun w -> onLine marker w.At) with
    | [ w ] -> w
    | found -> failtestf "expected one write on @%s, found %A" marker found

/// The Ranvier assembly the fixture references.
let private ranvier () : FSharpAssembly =
    (snd (Fixture.checkResults "Ces.fs")).ProjectContext.GetReferencedAssemblies()
    |> List.find (fun a -> a.SimpleName = "Ranvier")

/// The Ranvier assembly the 0.2.7 fixture, tests/fixtures/Reactive027, references.
let private ranvier027 () : FSharpAssembly =
    (snd (Fixture.reactive027CheckResults "Core.fs")).ProjectContext.GetReferencedAssemblies()
    |> List.find (fun a -> a.SimpleName = "Ranvier")

/// The member of the Ranvier entity at the path with that compiled name; there must be one.
let private memberOf (path: string list) (compiledName: string) : FSharpMemberOrFunctionOrValue =
    let entity =
        match (ranvier ()).Contents.FindEntityByPath path with
        | Some e -> e
        | None -> failtestf "%A is not in the fixture's Ranvier" path

    match entity.MembersFunctionsAndValues |> Seq.filter (fun m -> m.CompiledName = compiledName) |> List.ofSeq with
    | [ m ] -> m
    | found -> failtestf "expected one %s in %A, found %d" compiledName path found.Length

let private modelOf (roles: (string * Role) list) : ApiModel =
    { Roles = Dictionary(dict roles) :> IReadOnlyDictionary<string, Role> }

/// Whether the computation created on the second marker's line reads the node created on the first's.
let private reads (node: string) (computation: string) : bool =
    readersOf node |> List.exists (fun (c, _) -> c = nodeAt computation)

let rec private entitiesOf (e: FSharpEntity) : seq<FSharpEntity> =
    seq {
        yield e

        for n in e.NestedEntities do
            yield! entitiesOf n
    }

[<Tests>]
let tests =
    testList
        "Reactive.Ces"
        [ testCase "a read inside createRoot is tracked by the enclosing effect"
          <| fun () ->
              // createRoot changes only the owner: its body runs now, in the effect's tracking.
              Expect.contains (readersOf "ceB") (nodeAt "rootRead", Must) "the effect reads b on every run"

          testCase "root runs its body now in the caller's tracking"
          <| fun () -> Expect.contains (readersOf "ceA") (nodeAt "rootCe", Must) "root { return a.Value } in the effect"

          testCase "batched is batch"
          <| fun () ->
              // batchedWrites is internal, and the entry point is its only caller.
              Expect.equal (writeAt "ceBw1").Contexts [ InBatch ] "a.Value <- 1 waits for the batch"
              Expect.equal (writeAt "ceBw2").Contexts [ InBatch ] "b.Value <- 2 waits for the batch"

          testCase "untracked records no read"
          <| fun () ->
              let peek = nodeAt "ceUntracked"
              Expect.isFalse (readersOf "ceA" |> List.exists (fun (c, _) -> c = peek)) "untracked { return a.Value }"

          testCase "cleanup runs later and untracked"
          <| fun () ->
              let cleanup = nodeAt "ceCleanup"
              Expect.isFalse (readersOf "ceB" |> List.exists (fun (c, _) -> c = cleanup)) "cleanup { b.Value }"

          testCase "seq and task bodies are opaque but sound"
          <| fun () ->
              Expect.contains (readersOf "ceA") (nodeAt "ceSeq", May) "the effect may run the seq's body"
              Expect.contains (readersOf "ceB") (nodeAt "ceTask", May) "the effect may run the task's body"
              Expect.isTrue (infoAt "ceA").UnknownReaders "the seq may be run where the graph cannot see"
              Expect.isTrue (infoAt "ceB").UnknownReaders "the task's body may run where the graph cannot see"

          testCase "a builder defined in the project is followed"
          <| fun () ->
              let once = nodeAt "ceOnce"
              Expect.exists (readersOf "ceA") (fun (c, _) -> c = once) "once { a.Value |> ignore } inside the effect"

          testCase "dispatch stays opaque"
          <| fun () ->
              // On the graph's thread the body runs inline, in the effect's tracking; off it, on a later drain.
              Expect.contains (readersOf "ceB") (nodeAt "ceDispatch", May) "the body may run inline"
              Expect.isTrue (infoAt "ceB").UnknownReaders "or on a drain the graph cannot see"

          testCase "a node in a Ranvier struct stays a node"
          <| fun () ->
              let reader = nodeAt "ceStruct"

              Expect.isTrue
                  ((infoAt "ceStruct").ReadsUnknown
                   || readersOf "ceEditable" |> List.exists (fun (c, _) -> c = reader))
                  "the effect reads the edit flag of edited through the EditableIsEdited struct"

              // The struct value is followed through its name, not lost as data.
              let targets =
                  Fixture.fragments ()
                  |> List.collect (fun f -> f.Events)
                  |> List.choose (fun e ->
                      match e with
                      | Read(target, at, _, _) when onLine "ceStruct" at -> Some target
                      | _ -> None)

              Expect.exists targets (fun t -> t.IsBound) $"the read is of isEditedR's value: %A{targets}"

          testCase "the walk never falls back on the fixture"
          <| fun () ->
              // Extract.extract marks a fragment Opaque when the walk throws on one of its leaves. The fixture has no
              // quotation and no object expression capturing a node, the other two causes.
              let fallen =
                  Fixture.fragments ()
                  |> List.filter (fun f -> f.Opaque)
                  |> List.map (fun f -> Path.GetFileName f.File, f.StartLine)

              Expect.isEmpty fallen "no unit of any fixture file is Opaque"

          testCase "new 0.2.4 lambda creators are modelled"
          <| fun () ->
              Expect.stringContains (defaultArg (ranvier ()).FileName "") "0.2.6" "the fixture references Ranvier 0.2.6"

              let expected =
                  [ "createMemoOn", NodeKind.Memo, [ 0, Slot.Tracked, "read"; 1, Slot.Untracked, "compute" ], false
                    "createMemoWithOn", NodeKind.Memo, [ 0, Slot.Tracked, "read"; 1, Slot.Untracked, "compute" ], false
                    "createMemoOnWithComparer",
                    NodeKind.Memo,
                    [ 1, Slot.Tracked, "read"; 2, Slot.Untracked, "compute" ],
                    true
                    "createOwningMemoOnWithComparer",
                    NodeKind.Memo,
                    [ 1, Slot.Tracked, "read"; 2, Slot.Untracked, "compute" ],
                    true
                    "createAsyncOn",
                    NodeKind.AsyncValue,
                    [ 0, Slot.Tracked, "read"; 1, Slot.Deferred, "compute" ],
                    false
                    "createAsyncWithOn",
                    NodeKind.AsyncValue,
                    [ 0, Slot.Tracked, "read"; 1, Slot.Deferred, "compute" ],
                    false
                    "createAsyncOnWithPolicy",
                    NodeKind.AsyncValue,
                    [ 1, Slot.Tracked, "read"; 2, Slot.Deferred, "compute" ],
                    false
                    "createOwningAsyncOnWithPolicy",
                    NodeKind.AsyncValue,
                    [ 1, Slot.Tracked, "read"; 2, Slot.Deferred, "compute" ],
                    false
                    "createStreamOn", NodeKind.AsyncValue, [ 0, Slot.Tracked, "read"; 1, Slot.Deferred, "start" ], false
                    "createStreamFoldOn",
                    NodeKind.AsyncValue,
                    [ 1, Slot.Deferred, "fold"; 2, Slot.Tracked, "read"; 3, Slot.Deferred, "start" ],
                    false ]

              for name, kind, slots, custom in expected do
                  let m = memberOf [ "Ranvier"; "Api" ] name
                  let role = Creates(kind, [ for i, slot, _ in slots -> i, slot ], custom)
                  Expect.equal (ApiModel.roleOf ApiModel.core m) (Some role) name

                  // Each slot is the lambda parameter of that name, and no lambda parameter is left without a slot.
                  let ps = [ for g in m.CurriedParameterGroups do for p in g -> p ]

                  for i, _, parameter in slots do
                      Expect.equal ps[i].Name (Some parameter) $"{name}'s parameter {i}"
                      Expect.isTrue ps[i].Type.IsFunctionType $"{name}'s {parameter} is a lambda"

                  let lambdas = ps |> List.filter (fun p -> p.Type.IsFunctionType)
                  Expect.equal lambdas.Length slots.Length $"every lambda of {name} has a slot"

          testCase "IReactive and ITryReactive reads are tracked reads"
          <| fun () ->
              let read = memberOf [ "Ranvier"; "IReactive`1" ] "ReadTracked"
              let tryRead = memberOf [ "Ranvier"; "ITryReactive`1" ] "ReadTryTracked"
              Expect.equal (ApiModel.roleOf ApiModel.core read) (Some ReadsTracked) "IReactive.ReadTracked"
              Expect.equal (ApiModel.roleOf ApiModel.core tryRead) (Some ReadsTracked) "ITryReactive.ReadTryTracked"

          testCase "an overload the model does not list is opaque"
          <| fun () ->
              // BatchedBuilder.For has one overload, over a sequence. A key names an overload by its first parameter's
              // type.
              let forMember = memberOf [ "Ranvier"; "CE"; "BatchedBuilder" ] "For"
              let key = "Ranvier.CE.BatchedBuilder.For"
              let listed = modelOf [ key + "(System.Collections.Generic.IEnumerable`1)", NoNodeEffect ]
              let another = modelOf [ key + "(Ranvier.Internal.MemoHeader`1)", NoNodeEffect ]
              Expect.equal (ApiModel.roleOf listed forMember) (Some NoNodeEffect) "the sequence overload is listed"
              Expect.equal (ApiModel.roleOf another forMember) (Some Opaque) "only another overload is listed"

          testCase "a scope builder's members run their lambdas now"
          <| fun () ->
              // Inside root, whose body runs in the effect's tracking.
              let c = readersOf "ceC"

              for marker in [ "combineE"; "whileE"; "tryWithE"; "tryFinallyE"; "usingE"; "ownerE"; "graphE" ] do
                  Expect.contains c (nodeAt marker, Must) $"@{marker} reads c on every run"

              let d = readersOf "ceD"
              Expect.contains d (nodeAt "combineE", May) "a for loop's body runs on some runs"
              Expect.contains d (nodeAt "whileE", May) "a while loop's body runs on some runs"
              Expect.contains d (nodeAt "tryWithE", May) "a handler runs on some runs"
              Expect.contains d (nodeAt "tryFinallyE", Must) "a finally runs on every run"
              Expect.isFalse (infoAt "ceC").UnknownReaders "no member hands c's reads to code the graph cannot see"
              Expect.isFalse (infoAt "ceD").UnknownReaders "no member hands d's reads to code the graph cannot see"

              // let! o = root.owner binds the Owner root made: ownerOf o passes no node.
              let passed =
                  Fixture.fragments ()
                  |> List.collect (fun f -> f.Events)
                  |> List.choose (fun e ->
                      match e with
                      | Call(Global callee, args, at, _, _) when
                          callee.StartsWith "M:Ces.ownerOf" && onLine "ownerE" at
                          ->
                          Some args
                      | _ -> None)

              Expect.equal passed [ [ None ] ] "root.owner's value is not a node"

          testCase "every key the model lists names a member of Ranvier 0.2.6 or 0.2.7"
          <| fun () ->
              // A misspelt key matches no member, and its member falls silently to Opaque. One table serves both
              // releases: a key of a member one of them renamed names a member of the other.
              let known =
                  set
                      [ for asm in [ ranvier (); ranvier027 () ] do
                            for e in asm.Contents.Entities |> Seq.collect entitiesOf do
                                for m in e.MembersFunctionsAndValues do
                                    let key =
                                        match m.DeclaringEntity with
                                        | Some d -> d.FullName + "." + m.CompiledName
                                        | None -> m.CompiledName

                                    yield key
                                    yield ApiModel.overloadOf key m ]

              Expect.isGreaterThan known.Count 1000 "the enumeration finds Ranvier's members"
              let missing = [ for key in ApiModel.core.Roles.Keys do if not (known.Contains key) then key ]
              Expect.isEmpty missing $"these keys name no member or overload of the fixtures' Ranvier: %A{missing}"

          testCase "a cold memo reads its body on every run"
          <| fun () -> Expect.contains (readersOf "ceA") (nodeAt "coldMemo", Must) "memo { return a.Value + 1 }"

          testCase "a bound memo reads its let! source and not its continuation"
          <| fun () ->
              Expect.contains (readersOf "ceA") (nodeAt "boundMemo", Must) "let! x = a"
              Expect.isFalse (reads "ceB" "boundMemo") "x + b.Value runs after the bind, untracked"

          testCase "a memo reads both of two sequential let!s"
          <| fun () ->
              Expect.isTrue (reads "ceA" "twoBinds") "let! x = a"
              Expect.isTrue (reads "ceB" "twoBinds") "let! y = b, in x's continuation"

          testCase "a bound memo's prefix runs in the caller, and may run again in the memo"
          <| fun () ->
              let readers = readersOf "cePre"
              Expect.contains readers (nodeAt "prefixE", Must) "Run probes the body in the effect"
              Expect.contains readers (nodeAt "prefixMemo", May) "a dynamic memo runs it again on each evaluation"

          testCase "a let! inside a continuation is tracked by the memo"
          <| fun () -> Expect.isTrue (reads "ceNb" "nestedMemo") "let! y = nb inside if, after let! x = a"

          testCase "and! reads both sources"
          <| fun () ->
              // The carrier is read whole: each source on every run, not one of the two.
              Expect.contains (readersOf "ceA") (nodeAt "andMemo", Must) "let! x = a"
              Expect.contains (readersOf "ceB") (nodeAt "andMemo", Must) "and! y = b"

          testCase "a previous token reads nothing"
          <| fun () ->
              Expect.isFalse (reads "prevMemo" "prevMemo") "memo.previousOr 0 is not a read of the memo"
              Expect.contains (readersOf "ceA") (nodeAt "prevMemo", Must) "the let! after the token, on every run"

          testCase "a write in an effect's continuation runs in the effect's run"
          <| fun () ->
              let write = writeAt "effectWrite"
              Expect.equal write.Contexts [ InTracked(nodeAt "effectWrite") ] "ew.Value <- x"
              Expect.equal write.Certainty May "a continuation runs on some of the effect's runs"

          testCase "a cold Run whose body reaches a let! runs the body in the memo only"
          <| fun () ->
              // Combine leaves the phase open, so the CE takes the cold Run, which does not probe its body.
              Expect.contains (readersOf "ceQ") (nodeAt "comboMemo", Must) "q.Value after the for loop, on every run"
              Expect.isFalse (reads "ceQ" "comboE") "Run does not run the body in the effect"
              Expect.contains (readersOf "ceA") (nodeAt "comboMemo", Must) "let! x = a"

          testCase "a cold asyncMemo's body is untracked"
          <| fun () -> Expect.isFalse (reads "ceA" "asyncMemo") "asyncMemo { return a.Value }"

          testCase "a memo with a timing header stays opaque"
          <| fun () ->
              let created = graph.Force().Nodes.Keys |> Seq.filter (onLine "debounceMemo") |> List.ofSeq
              Expect.isEmpty created "no memo is modelled for the CE"
              Expect.contains (readersOf "ceDeb") (nodeAt "debounceE", May) "the effect may run the CE's body"
              Expect.isTrue (infoAt "ceDeb").UnknownReaders "the body may run where the graph cannot see"

          testCase "a memo with a debounced source stays opaque"
          <| fun () ->
              let created = graph.Force().Nodes.Keys |> Seq.filter (onLine "debSrc") |> List.ofSeq
              Expect.isEmpty created "let! x = debounced ... a: a timer stands between a and the memo"

          testCase "withComparer outside a node CE is opaque"
          <| fun () ->
              // Passed through, the memo that binds it would read a with no custom comparer.
              let info = infoAt "outsideMemo"
              Expect.isTrue info.ReadsUnknown "let! x = outsideComparer, made by withComparer outside the CE"
              Expect.isFalse (reads "ceA" "outsideMemo") "no edge from a, whose comparer the memo would not know"

          testCase "withComparer gives the memo a custom comparer"
          <| fun () -> Expect.isTrue (infoAt "comparedMemo").CustomComparer "let! x = withComparer ... a"

          testCase "a signal's body runs once, now, in the caller"
          <| fun () -> Expect.contains (readersOf "ceSg") (nodeAt "signalE", Must) "signal { return sg.Value }"

          testCase "a row given to opaque code has unknown readers"
          <| fun () -> Expect.isTrue (infoAt "ceRr").UnknownReaders "GC.KeepAlive (row { let! x = rr in return x })"

          testCase "each node builder makes its kind of node, and row none"
          <| fun () ->
              let kinds =
                  [ "coldMemo", NodeKind.Memo
                    "effectWrite", NodeKind.Effect
                    "signalCe", NodeKind.Signal
                    "editableCe", NodeKind.Editable
                    "draftCe", NodeKind.Editable
                    "boundaryCe", NodeKind.Boundary
                    "asyncMemo", NodeKind.AsyncValue
                    "streamCe", NodeKind.AsyncValue ]

              for marker, kind in kinds do
                  Expect.equal (infoAt marker).Kind kind $"@{marker}"

              let rows = graph.Force().Nodes.Keys |> Seq.filter (onLine "rowKept") |> List.ofSeq
              Expect.isEmpty rows "row { } is a reader, not a node"

          testCase "a boundary runs its pending lambda, tracked, on some runs"
          <| fun () ->
              Expect.contains (readersOf "cePend") (nodeAt "boundaryCe", May) "pending (fun _ -> pend.Value)"
              Expect.isFalse (infoAt "cePend").UnknownReaders "the boundary runs it, not code the graph cannot see"

          testCase "return! is a read of the memo by the CE's node"
          <| fun () -> Expect.contains (readersOf "coldMemo") (nodeAt "tailMemo", Must) "memo { return! coldMemo }"

          testCase "a comparer's argument runs once, at Run, in the caller"
          <| fun () ->
              // Run calls d () for a header with arguments, so the memo never runs them.
              Expect.contains (readersOf "ceStrict") (nodeAt "comparerE", Must) "Run evaluates the header in the effect"
              Expect.isFalse (reads "ceStrict" "comparerMemo") "comparer (if strict.Value ...) is not the memo's read"

          testCase "a Run whose delayed type carries a timer stays opaque"
          <| fun () ->
              let created = graph.Force().Nodes.Keys |> Seq.filter (onLine "timedMemo") |> List.ofSeq
              Expect.isEmpty created "for () in timing do ..., a debounce header built on the builder value"

              let types = (ranvier ()).Contents.Entities |> Seq.collect entitiesOf
              let named = types |> Seq.exists (fun t -> t.TryFullName = Some ApiModel.timedHeader)
              Expect.isTrue named $"{ApiModel.timedHeader} is a type of the fixture's Ranvier"

          testCase "a write after an asyncMemo part that awaited may run outside the flight"
          <| fun () ->
              let write = writeAt "awaitWrite"
              Expect.contains write.Contexts (InTracked(nodeAt "awaitMemo")) "when the task had already completed"
              Expect.contains write.Contexts UnknownContext "in the await's continuation"

          testCase "a let! after an asyncMemo part that awaited may be read outside the flight"
          <| fun () ->
              Expect.contains (readersOf "ceAb") (nodeAt "awaitBind", May) "let! x = ab, when the task had completed"
              Expect.isTrue (infoAt "ceAb").UnknownReaders "after the await, in whatever computation is current"
              Expect.contains (writeAt "awaitBindWrite").Contexts UnknownContext "the let!'s continuation, there too"

          testCase "a lazy Run's header runs in the node, a statement before owning included"
          <| fun () ->
              Expect.contains (readersOf "ceHd1") (nodeAt "owningMemo", Must) "do ignore hd1.Value; owning"
              Expect.isFalse (reads "ceHd1" "owningE") "Run does not run that header in the effect"

          testCase "an effect's node header runs in the effect it makes"
          <| fun () ->
              Expect.contains (readersOf "ceHd2") (nodeAt "nodeEffect", Must) "do ignore hd2.Value; node"
              Expect.isFalse (reads "ceHd2" "nodeE") "not in the effect around it"

          testCase "a bound lazy Run's header runs in the probe, and may run again in the node"
          <| fun () ->
              Expect.contains (readersOf "ceHd3") (nodeAt "boundHeaderE", Must) "the probe, at Run, in the effect"
              Expect.contains (readersOf "ceHd3") (nodeAt "boundHeaderMemo", May) "a dynamic memo's evaluations"

          testCase "every type the header table names is a type of Ranvier 0.2.6 or 0.2.7"
          <| fun () ->
              // A misspelt name leaves its Run overloads unclassified, and their CEs fall silently to Opaque.
              let typesOf (asm: FSharpAssembly) =
                  set [ for e in asm.Contents.Entities |> Seq.collect entitiesOf -> defaultArg e.TryFullName "" ]

              let types = Set.union (typesOf (ranvier ())) (typesOf (ranvier027 ()))
              let missing = ApiModel.headerTypes |> List.filter (fun t -> not (types.Contains t))
              Expect.isEmpty missing $"these header table types are not in the fixtures' Ranvier: %A{missing}"

          testCase "a node builder's members called by hand are opaque"
          <| fun () ->
              // memo.Run(memo.Delay ...) on the builder value is not the applied builder lambda a CE compiles to.
              let created = graph.Force().Nodes.Keys |> Seq.filter (onLine "handRun") |> List.ofSeq
              Expect.isEmpty created "no memo is modelled for the hand-written Run" ]
