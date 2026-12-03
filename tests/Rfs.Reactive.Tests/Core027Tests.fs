/// The Ranvier 0.2.7 fixture (tests/fixtures/Reactive027): each core call whose shape changed from 0.2.6 gets the
/// verdict its 0.2.6 counterpart gets in CeTests, ExtractTests and MemoTableTests, and the read-only signal new in 0.2.7
/// is the signal it views. The model is one table for both releases; the last tests compare its roles release against
/// release.
module Rfs.Reactive.Tests.Core027Tests

open System.IO
open Expecto
open FSharp.Compiler.Symbols
open Rfs.Reactive

let private file = "Core.fs"

/// The project graph of every unit of the fixture, joined once per run.
let private graph = lazy (Join.build (Fixture.reactive027Fragments ()))

let private onLine (marker: string) (s: Site) =
    Path.GetFileName s.File = file && s.Line = Fixture.reactive027Line file marker

let private nodesOn (marker: string) : Site list =
    graph.Force().Nodes.Keys |> Seq.filter (onLine marker) |> List.ofSeq

/// The node created on the marked line.
let private nodeAt (marker: string) : Site =
    match nodesOn marker with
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

/// The write on the marked line.
let private writeAt (marker: string) : WriteInfo =
    match graph.Force().Writes |> List.filter (fun w -> onLine marker w.At) with
    | [ w ] -> w
    | found -> failtestf "expected one write on @%s, found %A" marker found

/// The Ranvier assembly a fixture file references.
let private ranvierOf (check: string -> string * FSharp.Compiler.CodeAnalysis.FSharpCheckFileResults) (file: string) =
    (snd (check file)).ProjectContext.GetReferencedAssemblies()
    |> List.find (fun a -> a.SimpleName = "Ranvier")

let private ranvier027 () = ranvierOf Fixture.reactive027CheckResults file

let private ranvier026 () = ranvierOf Fixture.checkResults "Ces.fs"

let rec private entitiesOf (e: FSharpEntity) : seq<FSharpEntity> =
    seq {
        yield e

        for n in e.NestedEntities do
            yield! entitiesOf n
    }

/// The member used on the marked line under the display name.
let private memberOn (marker: string) (displayName: string) : FSharpMemberOrFunctionOrValue =
    let line = Fixture.reactive027Line file marker

    (snd (Fixture.reactive027CheckResults file)).GetAllUsesOfAllSymbolsInFile()
    |> Seq.pick (fun su ->
        match su.Symbol with
        | :? FSharpMemberOrFunctionOrValue as m when su.Range.StartLine = line && m.DisplayName = displayName ->
            Some m
        | _ -> None)

/// The distinct roles the model gives the public members of a Ranvier assembly, by the type each is a member of (the
/// extended type for an extension member) and its display name: an overload's role is under its member's name.
let private rolesByName (asm: FSharpAssembly) : Map<string, Role list> =
    [ for e in asm.Contents.Entities |> Seq.collect entitiesOf do
          if e.Accessibility.IsPublic then
              for m in e.MembersFunctionsAndValues do
                  if m.Accessibility.IsPublic then
                      let owner =
                          try
                              match m.ApparentEnclosingEntity with
                              | Some owner -> owner.FullName
                              | None -> e.FullName
                          with _ ->
                              e.FullName

                      match ApiModel.roleOf ApiModel.core m with
                      | Some role -> yield owner + "." + m.DisplayName, role
                      | None -> () ]
    |> List.groupBy fst
    |> List.map (fun (name, roles) -> name, roles |> List.map snd |> List.distinct)
    |> Map.ofList

[<Tests>]
let tests =
    testList
        "Reactive.Core027"
        [ testCase "the fixture references Ranvier 0.2.7"
          <| fun () ->
              Expect.stringContains (defaultArg (ranvier027 ()).FileName "") "0.2.7" "the 0.2.7 fixture"
              Expect.stringContains (defaultArg (ranvier026 ()).FileName "") "0.2.6" "the 0.2.6 fixture it is compared to"

          testCase "Signal.update with the function first is an update"
          <| fun () -> Expect.equal (ApiModel.roleOf ApiModel.core (memberOn "update" "update")) (Some Updates) ""

          testCase "Signal.update's write targets the signal, and an increment always differs"
          <| fun () ->
              // Unknowns.fs @update at 0.2.6, with the signal first.
              for marker, signal in [ "update", "u"; "updatePipe", "p" ] do
                  let write = writeAt marker
                  Expect.equal write.Targets [ nodeAt signal ] $"@{marker} writes @{signal}"
                  Expect.isFalse write.TargetUnknown $"@{marker}"
                  Expect.equal write.Value AlwaysDiffers $"@{marker}: fun v -> v + 1"

          testCase "Signal.update's value reads its target"
          <| fun () ->
              // Values.fs @viaUpdate at 0.2.6.
              match (writeAt "viaUpdate").Value with
              | Computed(reads, _) -> Expect.contains reads (Node(nodeAt "updateU")) "fun v -> v * 2 reads u"
              | value -> failtestf "expected a Computed value, found %A" value

          testCase "Signal.update's argument may hold a node"
          <| fun () ->
              // Values.fs @viaNested at 0.2.6: keep v is given the signal held in outer, a node the graph cannot name.
              let args =
                  [ for fragment in Fixture.reactive027Fragments () do
                        for e in fragment.Events do
                            match e with
                            | Call(Global callee, args, at, _, _) when
                                callee.StartsWith "M:Core.keep" && onLine "viaNested" at
                                ->
                                yield args
                            | _ -> () ]

              match args with
              | [ [ Some(Unknown _) ] ] -> ()
              | _ -> failtestf "keep v passes an unknown node, found %A" args

          testCase "every lookup of a table reads it, as a may edge"
          <| fun () ->
              // MemoTables.fs's readers at 0.2.6. TryGet, MemoTable.tryGet and TryGetValue give a voption, and TryRead
              // and MemoTable.tryRead a Reading; MemoTable.tryAt is bound by a let!.
              let readers =
                  [ "rdGet"; "rdTryGet"; "rdFnTryGet"; "rdTryGetValue"; "rdTryRead"; "rdFnTryRead"; "rdTryAt" ]

              for marker in readers do
                  Expect.contains (readersOf "mtT") (nodeAt marker, May) $"@{marker} reads the table"
                  Expect.isFalse (infoAt marker).ReadsUnknown $"@{marker} resolves its read"

              Expect.isFalse (readersOf "mtT" |> List.exists (fun (_, c) -> c = Must)) "no read of a table is must"
              Expect.isFalse (reads "mtT" "rdPeek") "PeekResident is untracked"
              Expect.isFalse (infoAt "mtT").UnknownReaders "the table is private, and every lookup is modelled"

          testCase "a let! reads its source whatever the source's static type"
          <| fun () ->
              // 0.2.7's Bind and BindReturn take any 'S :> IReactive<'K> (Ces.fs's let!s at 0.2.6).
              Expect.contains (readersOf "ceA") (nodeAt "twoBinds", Must) "let! x = a"
              Expect.isTrue (reads "ceB" "twoBinds") "let! y = b"
              Expect.contains (readersOf "coldMemo") (nodeAt "memoSource", Must) "let! x = coldMemo"
              Expect.isTrue (reads "ceB" "memoSource") "let! y = b"

              for marker in [ "effectWrite"; "draftCe"; "boundaryCe"; "streamCe"; "asyncBound" ] do
                  Expect.isTrue (reads "ceA" marker) $"@{marker}: let! x = a"

              Expect.isTrue (reads "mtT" "rdTryAt") "let! r = MemoTable.tryAt 7 mt"

              for marker in [ "twoBinds"; "memoSource"; "effectWrite"; "draftCe"; "boundaryCe"; "streamCe"; "asyncBound" ] do
                  Expect.isFalse (infoAt marker).ReadsUnknown $"@{marker} resolves its reads"

          testCase "each node builder over a let! makes its kind of node, and row none"
          <| fun () ->
              let kinds =
                  [ "coldMemo", NodeKind.Memo
                    "twoBinds", NodeKind.Memo
                    "effectWrite", NodeKind.Effect
                    "draftCe", NodeKind.Editable
                    "boundaryCe", NodeKind.Boundary
                    "streamCe", NodeKind.AsyncValue
                    "asyncBound", NodeKind.AsyncValue ]

              for marker, kind in kinds do
                  Expect.equal (infoAt marker).Kind kind $"@{marker}"

              Expect.isEmpty (nodesOn "rowKept") "row { } is a reader, not a node"
              Expect.isTrue (infoAt "ceRr").UnknownReaders "GC.KeepAlive (row { let! x = rr in return x })"

          testCase "a write in a bound effect's continuation runs in the effect's run"
          <| fun () ->
              let write = writeAt "effectWrite"
              Expect.equal write.Contexts [ InTracked(nodeAt "effectWrite") ] "ew.Value <- x"
              Expect.equal write.Certainty May "a continuation runs on some of the effect's runs"

          testCase "a boundary runs its pending lambda, tracked, on some runs"
          <| fun () ->
              Expect.contains (readersOf "cePend") (nodeAt "boundaryCe", May) "pending (fun _ -> pend.Value)"
              Expect.isFalse (infoAt "cePend").UnknownReaders "the boundary runs it, not code the graph cannot see"

          testCase "and! over a signal and a memo reads both"
          <| fun () ->
              // 0.2.7's MergeSources over two sources of different kinds makes a MergedPair, and is an extension member
              // (Ces.fs @andMemo at 0.2.6, a MergedReactive). The carrier is read whole, each source on every run.
              Expect.contains (readersOf "ceA") (nodeAt "andMemo", Must) "let! x = a"
              Expect.contains (readersOf "coldMemo") (nodeAt "andMemo", Must) "and! y = coldMemo"
              Expect.contains (readersOf "ceB") (nodeAt "andEffect", Must) "let! x = b"
              Expect.contains (readersOf "coldMemo") (nodeAt "andEffect", Must) "and! y = coldMemo"
              Expect.equal (writeAt "andWrite").Contexts [ InTracked(nodeAt "andEffect") ] "ew2.Value <- x + y"

              for marker in [ "andMemo"; "andEffect" ] do
                  Expect.isFalse (infoAt marker).ReadsUnknown $"@{marker} resolves its reads"

          testCase "and! in a row reads both sources where the row is run"
          <| fun () ->
              // 0.2.7's RowPair, 0.2.6's RowInput: the row is given to opaque code, which may run it anywhere.
              for marker in [ "ceRr"; "ceRs2" ] do
                  Expect.isTrue (infoAt marker).UnknownReaders $"@{marker}, read by the row"

          testCase "and! of the key and a source reads the source, either way round"
          <| fun () ->
              // MemoTables.fs @ceAnd and @ceAndKey at 0.2.6, over a TableInput; 0.2.7's carrier is a TablePair.
              Expect.contains (readersOf "ceKa") (nodeAt "ceAnd", Must) "let! k = memoTable.key and! x = ka"
              Expect.contains (readersOf "ceKc") (nodeAt "ceAndKey", Must) "let! x = kc and! k = memoTable.key"
              Expect.isFalse (infoAt "ceAnd").ReadsUnknown "the key token reads nothing"
              Expect.isFalse (infoAt "ceAndKey").ReadsUnknown "on either side of and!"

          testCase "an asyncMemo's header runs at Run when it sets the policy or the comparer"
          <| fun () ->
              // 0.2.7 holds both in an AsyncOpts. With either set, Run calls d () itself, in the caller.
              Expect.contains (readersOf "ceAh2") (nodeAt "comparerAsyncE", Must) "comparer: Run runs the header"
              Expect.isFalse (reads "ceAh2" "comparerAsync") "not the async memo's read"
              Expect.contains (readersOf "ceAh3") (nodeAt "policyAsyncE", Must) "policy: Run runs the header"
              Expect.isFalse (reads "ceAh3" "policyAsync") "not the async memo's read"

          testCase "an asyncMemo's header with neither runs in the node, untracked"
          <| fun () ->
              Expect.isFalse (reads "ceAh1" "owningAsyncE") "owning alone: Run does not run the header"
              Expect.isFalse (reads "ceAh1" "owningAsync") "an asyncMemo's body is untracked"
              Expect.isFalse (infoAt "ceAh1").UnknownReaders "the node runs it, not code the graph cannot see"

          testCase "each asyncMemo with a header is an async node"
          <| fun () ->
              for marker in [ "owningAsync"; "comparerAsync"; "policyAsync" ] do
                  Expect.equal (infoAt marker).Kind NodeKind.AsyncValue $"@{marker}"

              Expect.isTrue (infoAt "comparerAsync").CustomComparer "comparer HashIdentity.Structural"
              Expect.isFalse (infoAt "policyAsync").CustomComparer "policy sets no comparer"

          testCase "the async creators with a comparer make async nodes with a custom comparer"
          <| fun () ->
              for marker in [ "asyncCmp"; "asyncOnCmp" ] do
                  let info = infoAt marker
                  Expect.equal info.Kind NodeKind.AsyncValue $"@{marker}"
                  Expect.isTrue info.CustomComparer $"@{marker}"

              Expect.isFalse (infoAt "asyncPolicy").CustomComparer "a policy sets no comparer"
              Expect.contains (readersOf "ceAo") (nodeAt "asyncOnCmp", Must) "the source reads ao"
              Expect.isFalse (infoAt "asyncOnCmp").ReadsUnknown "createAsyncOnWithComparer's slots are known"

          testCase "createAsyncWithComparer's compute reads as createAsyncWithPolicy's does"
          <| fun () ->
              // The same compute, fun _ _ -> Task.FromResult s.Value, given to a creator modelled at 0.2.6 and to the
              // one 0.2.7 adds: the verdicts agree, whatever they are.
              Expect.equal (reads "ceAc" "asyncCmp") (reads "ceAp" "asyncPolicy") "the node's read of the signal"
              Expect.equal (infoAt "ceAc").UnknownReaders (infoAt "ceAp").UnknownReaders "the signal's unknown readers"
              Expect.equal (infoAt "asyncCmp").ReadsUnknown (infoAt "asyncPolicy").ReadsUnknown "the node's unknown reads"

          testCase "a read-only signal is the signal it views"
          <| fun () ->
              Expect.isEmpty (nodesOn "roView") "AsReadOnly makes no node"
              Expect.isEmpty (nodesOn "roFn") "Signal.readOnly makes no node"

              for marker in [ "roValue"; "roTry"; "roGet"; "roFnTry"; "roBind"; "roAnd" ] do
                  Expect.contains (readersOf "roS") (nodeAt marker, Must) $"@{marker} reads rs"
                  Expect.isFalse (infoAt marker).ReadsUnknown $"@{marker} resolves its read"

              Expect.contains (readersOf "coldMemo") (nodeAt "roAnd", Must) "and! y = coldMemo"

              for marker in [ "roPeek"; "roFnPeek" ] do
                  Expect.isFalse (reads "roS" marker) $"@{marker} is untracked"
                  Expect.isFalse (infoAt marker).ReadsUnknown $"@{marker} reads no unknown node"

              Expect.isFalse (infoAt "roS").UnknownReaders "rs and its views are private"
              Expect.equal (writeAt "roWrite").Targets [ nodeAt "roS" ] "rs.Value <- 1"

          testCase "every node accessor of Ranvier 0.2.7 has a role"
          <| fun () ->
              let accessorNames = set [ "get_Value"; "set_Value"; "Peek"; "get_Peek"; "TryValue"; "get_TryValue" ]

              let accessors =
                  [ for e in (ranvier027 ()).Contents.Entities |> Seq.collect entitiesOf do
                        if e.Accessibility.IsPublic then
                            for m in e.MembersFunctionsAndValues do
                                if accessorNames.Contains m.CompiledName then
                                    yield e.FullName + "." + m.CompiledName, ApiModel.roleOf ApiModel.core m ]

              Expect.contains (List.map fst accessors) "Ranvier.ReadOnlySignal`1.get_Value" "ReadOnlySignal's"

              let opaque = accessors |> List.filter (fun (_, r) -> r = Some Opaque) |> List.map fst
              Expect.isEmpty opaque $"these accessors are Opaque: %A{opaque}"

          testCase "a member of both releases has the same roles at 0.2.7 as at 0.2.6"
          <| fun () ->
              // A member whose 0.2.7 signature the model does not match falls to Opaque; a role that changed with a
              // signature changes the verdict of the same code.
              let before = rolesByName (ranvier026 ())
              let after = rolesByName (ranvier027 ())
              Expect.isGreaterThan before.Count 1000 "the enumeration finds Ranvier 0.2.6's members"
              Expect.isGreaterThan after.Count 1000 "and Ranvier 0.2.7's"

              let changed =
                  [ for KeyValue(name, roles) in after do
                        match before.TryFind name with
                        | Some old when set (List.map string roles) <> set (List.map string old) ->
                            yield $"{name}: %A{old} at 0.2.6, %A{roles} at 0.2.7"
                        | _ -> () ]

              Expect.isEmpty changed ("these members' roles changed:\n" + String.concat "\n" changed) ]
