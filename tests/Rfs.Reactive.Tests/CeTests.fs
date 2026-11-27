/// Ranvier 0.2.4 in the analysis: createRoot, a node held in a Ranvier struct, the scope CEs and their builder members,
/// CEs the analysis does not model, and the 0.2.4 lambda creators. The fixture is tests/fixtures/Reactive/Ces.fs.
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
              Expect.stringContains (defaultArg (ranvier ()).FileName "") "0.2.4" "the fixture references Ranvier 0.2.4"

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

              Expect.equal passed [ [ None ] ] "root.owner's value is not a node" ]
