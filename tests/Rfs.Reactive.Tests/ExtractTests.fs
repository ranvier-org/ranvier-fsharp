module Rfs.Reactive.Tests.ExtractTests

open System
open System.Collections.Concurrent
open System.IO
open Expecto
open FSharp.Compiler.CodeAnalysis
open FSharp.Compiler.Symbols
open Rfs.Reactive

/// The fixture file's results key, its fresh check results and its declaration spans, once per file.
type private Loaded =
    { Path: string
      Results: FSharpCheckFileResults
      Spans: (int * int)[] }

let private loadedFiles = ConcurrentDictionary<string, Lazy<Loaded>>()

let private loaded (file: string) : Loaded =
    loadedFiles
        .GetOrAdd(
            file,
            fun file ->
                lazy
                    (let graph, _ = Fixture.load ()
                     let path, results = Fixture.checkResults file

                     { Path = path
                       Results = results
                       Spans = graph.DeclarationLines(path, File.ReadAllText path) })
        )
        .Force()

/// The span (start, end) holding the marked line.
let private spanOf (file: string) (marker: string) : int * int =
    let line = Fixture.line file marker
    (loaded file).Spans |> Array.find (fun (s, e) -> s <= line && line <= e)

/// The fragment of the unit holding the marked line.
let private fragmentAt (file: string) (marker: string) : Fragment =
    let l = loaded file
    let start, _ = spanOf file marker

    let impl =
        match l.Results.ImplementationFile with
        | Some impl -> impl
        | None -> failwithf "%s has no implementation file" file

    let _, leaves = Extract.units impl l.Spans |> Array.find (fun (s, _) -> s = start)
    Fixture.onLargeStack (fun () -> Extract.extract ApiModel.core l.Path start leaves)

let private onLine (file: string) (marker: string) (s: Site) =
    (Path.GetFileName s.File, s.Line) = Fixture.at file marker

/// The definition site (line, column) of the value named on the marked line.
let private definedAt (file: string) (marker: string) (name: string) : int * int =
    let line = Fixture.line file marker

    (loaded file).Results.GetAllUsesOfAllSymbolsInFile()
    |> Seq.pick (fun su ->
        if su.IsFromDefinition && su.Range.StartLine = line && su.Symbol.DisplayName = name then
            Some(su.Range.StartLine, su.Range.StartColumn)
        else
            None)

/// True when the reference is the let-bound value named on the marked line.
let private isLocal (file: string) (marker: string) (name: string) (r: NodeRef) =
    match r with
    | Bound(Local s) -> Path.GetFileName s.File = file && (s.Line, s.Column) = definedAt file marker name
    | _ -> false

/// The innermost of Tracked and Untracked in the frames is Tracked.
let private isTracked (frames: Frame list) =
    frames
    |> List.tryPick (fun f ->
        match f with
        | Tracked _ -> Some true
        | Untracked -> Some false
        | _ -> None)
    |> Option.defaultValue false

let private readsOn (fragment: Fragment) (file: string) (marker: string) =
    fragment.Events
    |> List.choose (fun e ->
        match e with
        | Read(target, at, certainty, frames) when onLine file marker at -> Some(target, certainty, frames)
        | _ -> None)

let private writeOn (fragment: Fragment) (file: string) (marker: string) =
    let writes =
        fragment.Events
        |> List.choose (fun e ->
            match e with
            | Write(target, at, certainty, value, _, frames) when onLine file marker at ->
                Some(target, certainty, value, frames)
            | _ -> None)

    match writes with
    | [ w ] -> w
    | _ -> failtestf "expected one write on @%s, found %A in %A" marker writes fragment.Events

/// The reads and the opaque flag of the Computed value written on the marked line.
let private computedOn (file: string) (marker: string) : NodeRef list * bool =
    match writeOn (fragmentAt file marker) file marker with
    | _, _, Computed(reads, opaque), _ -> reads, opaque
    | _, _, value, _ -> failtestf "expected a Computed value on @%s, found %A" marker value

/// The symbol uses whose range starts in the span holding the marked line.
let private usesIn (file: string) (marker: string) : FSharpSymbolUse[] =
    let s, e = spanOf file marker

    (loaded file).Results.GetAllUsesOfAllSymbolsInFile()
    |> Seq.filter (fun su -> su.Range.StartLine >= s && su.Range.StartLine <= e)
    |> Seq.toArray

[<Tests>]
let tests =
    testList
        "Reactive.Extract"
        [ testCase "a create call is a node at its site"
          <| fun () ->
              let fragment = fragmentAt "Basics.fs" "count"

              let createdOn marker kind =
                  fragment.Events
                  |> List.exists (fun e ->
                      match e with
                      | Create(site, k, _, _, _) -> k = kind && onLine "Basics.fs" marker site
                      | _ -> false)

              Expect.isTrue (createdOn "count" NodeKind.Signal) $"a Signal at @count in %A{fragment.Events}"
              Expect.isTrue (createdOn "doubled" NodeKind.Memo) "a Memo at @doubled"
              Expect.isTrue (createdOn "logEffect" NodeKind.Effect) "an Effect at @logEffect"

          testCase "a read in a memo body is tracked and must"
          <| fun () ->
              let fragment = fragmentAt "Basics.fs" "count"

              let hit =
                  readsOn fragment "Basics.fs" "doubled"
                  |> List.exists (fun (target, certainty, frames) ->
                      isLocal "Basics.fs" "count" "count" target
                      && certainty = Must
                      && (match frames with
                          | Tracked(c, true) :: _ -> onLine "Basics.fs" "doubled" c
                          | _ -> false))

              Expect.isTrue hit $"a must read of count in the memo's tracked frame, in %A{fragment.Events}"

          testCase "a write outside any body has no tracked frame"
          <| fun () ->
              let fragment = fragmentAt "Basics.fs" "write1"
              let _, certainty, _, frames = writeOn fragment "Basics.fs" "write1"
              Expect.equal certainty Must "the write runs on every run of counter"
              Expect.equal frames [ Body(Global "M:Basics.counter") ] "the write's frames"

          testCase "a write in batch has a Batched frame"
          <| fun () ->
              let fragment = fragmentAt "Basics.fs" "write2"
              let _, _, _, frames = writeOn fragment "Basics.fs" "write2"
              Expect.equal (List.tryHead frames) (Some Batched) $"the innermost frame of %A{frames}"

          testCase "untrack hides a read"
          <| fun () ->
              let fragment = fragmentAt "Basics.fs" "readsA"
              let reads = readsOn fragment "Basics.fs" "readsA"
              let ofA (t, _, _) = isLocal "Basics.fs" "a" "a" t
              let ofB (t, _, _) = isLocal "Basics.fs" "b" "b" t
              let tracked (_, _, frames) = isTracked frames

              Expect.isTrue (reads |> List.exists (fun r -> ofA r && tracked r)) $"a tracked read of a in %A{reads}"
              Expect.isTrue (reads |> List.exists ofB) "the read of b is recorded"
              Expect.isFalse (reads |> List.exists (fun r -> ofB r && tracked r)) "no tracked read of b"

          testCase "createEffectOn's act is untracked"
          <| fun () ->
              let fragment = fragmentAt "Basics.fs" "onA"
              let reads = readsOn fragment "Basics.fs" "onA"
              let ofA (t, _, _) = isLocal "Basics.fs" "a" "a" t
              let ofB (t, _, _) = isLocal "Basics.fs" "b" "b" t
              let tracked (_, _, frames) = isTracked frames

              Expect.isTrue (reads |> List.exists (fun r -> ofA r && tracked r)) $"a tracked read of a in %A{reads}"
              Expect.isTrue (reads |> List.exists ofB) "the read of b in act is recorded"
              Expect.isFalse (reads |> List.exists (fun r -> ofB r && tracked r)) "no tracked read of b"

          testCase "a read under if is may"
          <| fun () ->
              let fragment = fragmentAt "Basics.fs" "mayRead"

              let reads =
                  readsOn fragment "Basics.fs" "mayRead"
                  |> List.filter (fun (t, _, _) -> isLocal "Basics.fs" "s" "s" t)

              Expect.isNonEmpty reads "the read of s is recorded"
              Expect.all reads (fun (_, certainty, _) -> certainty = May) $"every read of s is May: %A{reads}"

          testCase "a counter increment always differs"
          <| fun () ->
              let _, _, value, _ = writeOn (fragmentAt "Unknowns.fs" "inc") "Unknowns.fs" "inc"
              Expect.equal value AlwaysDiffers "c.Value <- c.Value + 1"

              let _, _, updated, _ =
                  writeOn (fragmentAt "Unknowns.fs" "update") "Unknowns.fs" "update"

              Expect.equal updated AlwaysDiffers "Signal.update u (fun v -> v + 1)"

          testCase "a trait call on a node is an unknown edge"
          <| fun () ->
              let fragment = fragmentAt "Unknowns.fs" "traitRead"
              let ofT = isLocal "Unknowns.fs" "t" "t"

              let unknownEdge =
                  fragment.Events
                  |> List.exists (fun e ->
                      match e with
                      | Read(Unknown _, at, _, _) -> onLine "Unknowns.fs" "traitRead" at
                      | Escape(target, at, _) -> ofT target && onLine "Unknowns.fs" "traitRead" at
                      | _ -> false)

              let resolvedRead =
                  readsOn fragment "Unknowns.fs" "traitRead"
                  |> List.exists (fun (target, _, _) ->
                      match target with
                      | Node site -> onLine "Unknowns.fs" "t" site
                      | _ -> ofT target)

              Expect.isTrue unknownEdge $"an unknown read or an escape of t, in %A{fragment.Events}"
              Expect.isFalse resolvedRead "no read of t resolved to its node"

          testCase "a node passed to opaque code escapes"
          <| fun () ->
              let fragment = fragmentAt "Unknowns.fs" "escape"

              let escapes =
                  fragment.Events
                  |> List.exists (fun e ->
                      match e with
                      | Escape(target, at, _) -> isLocal "Unknowns.fs" "o" "o" target && onLine "Unknowns.fs" "escape" at
                      | _ -> false)

              Expect.isTrue escapes $"an escape of o at @escape, in %A{fragment.Events}"

          testCase "a unit that never touches Ranvier is skipped"
          <| fun () ->
              let plain = usesIn "Basics.fs" "plain"
              Expect.isNonEmpty plain "the span of plain has symbol uses"
              Expect.isTrue (Extract.canSkip ApiModel.core plain) "plain never touches Ranvier"
              Expect.isFalse (Extract.canSkip ApiModel.core (usesIn "Basics.fs" "count")) "counter creates nodes"

          testCase "a local read before a write is in the written value's reads"
          <| fun () ->
              let reads, _ = computedOn "Values.fs" "viaLocal"
              Expect.exists reads (isLocal "Values.fs" "localC" "c") $"let k = c.Value: c is in %A{reads}"

          testCase "a match variable carries its scrutinee's reads"
          <| fun () ->
              let reads, _ = computedOn "Values.fs" "viaMatch"
              Expect.exists reads (isLocal "Values.fs" "matchC" "c") $"match c.Value with n: c is in %A{reads}"

          testCase "a match with two cases carries its scrutinee's reads to the bound variable"
          <| fun () ->
              let reads, opaque = computedOn "Values.fs" "viaTwoCases"

              Expect.isTrue
                  (opaque || reads |> List.exists (isLocal "Values.fs" "twoCasesC" "c"))
                  $"match c.Value with 0 -> () | n -> ...: c is in %A{reads}, opaque = {opaque}"

          testCase "a decision tree's target variable carries its success arguments' reads"
          <| fun () ->
              // match Some c.Value with Some n when ... : n reaches the target only through DecisionTreeSuccess.
              let reads, opaque = computedOn "Values.fs" "viaTree"

              Expect.isTrue
                  (opaque || reads |> List.exists (isLocal "Values.fs" "treeC" "c"))
                  $"Some n -> c.Value <- n * 3: c is in %A{reads}, opaque = {opaque}"

          testCase "the non-node part of a parameter in a written value is unknown"
          <| fun () ->
              for marker in [ "viaTupleParam"; "viaTupleLet"; "viaObjParam"; "viaOptionParam" ] do
                  let reads, opaque = computedOn "Values.fs" marker

                  Expect.isTrue
                      (opaque || reads |> List.exists (fun r -> r.IsUnknown))
                      $"@{marker} depends on the caller's argument: %A{reads}, opaque = {opaque}"

          testCase "a parameter of a Ranvier data type in a written value is unknown"
          <| fun () ->
              // KeyChange is an enum, PositionalChange a union and JournalReplayedFailure a class: Ranvier entities that
              // are data, not nodes.
              for marker in [ "viaRanvierEnum"; "viaRanvierUnion"; "viaRanvierClass" ] do
                  let reads, opaque = computedOn "Values.fs" marker

                  Expect.isTrue
                      (opaque || reads |> List.exists (fun r -> r.IsUnknown))
                      $"@{marker} depends on the caller's argument: %A{reads}, opaque = {opaque}"

          testCase "a parameter of a node type in a written value is a plain read"
          <| fun () ->
              let reads, opaque = computedOn "Values.fs" "viaNodeParams"
              Expect.isFalse opaque "a.Value + m.Value reads two node parameters, a Signal and a Memo"

              let indexes =
                  reads
                  |> List.choose (fun r ->
                      match r with
                      | Param(_, i) -> Some i
                      | _ -> None)

              Expect.equal (List.sort indexes) [ 1; 2 ] $"the reads are a and m: %A{reads}"
              Expect.equal reads.Length 2 $"only a and m are read: %A{reads}"

          testCase "a value FSharp.Core formats from a stateful object is opaque"
          <| fun () ->
              // string calls ToString: MemoryJournal's counts its entries, and StringBuilder's returns its text.
              for marker in [ "viaJournal"; "viaBuilder" ] do
                  let _, opaque = computedOn "Values.fs" marker
                  Expect.isTrue opaque $"@{marker} reads state that may change between runs"

          testCase "a function value FSharp.Core runs in a written value is opaque"
          <| fun () ->
              let _, opaque = computedOn "Values.fs" "viaFunctionParam"
              Expect.isTrue opaque "List.map runs g, the caller's code, which may read nodes"

          testCase "a type test on a node parameter in a written value is unknown"
          <| fun () ->
              let reads, opaque = computedOn "Values.fs" "viaNodeType"

              Expect.isTrue
                  (opaque || reads |> List.exists (fun r -> r.IsUnknown || r.IsParam))
                  $"which node the caller passes decides the value: %A{reads}, opaque = {opaque}"

          testCase "an internal definition is marked as visible to friend assemblies"
          <| fun () ->
              let definition file marker name =
                  (fragmentAt file marker).Defines |> List.find (fun d -> d.Name = name)

              let add = definition "Calls.fs" "add" "add"
              let readIt = definition "Calls.fs" "readIt" "readIt"
              let plain = definition "Basics.fs" "plain" "plain"
              Expect.isTrue (add.Internal && not add.Public) "let internal add"
              Expect.isFalse (readIt.Internal || readIt.Public) "let private readIt"
              Expect.isTrue (plain.Public && not plain.Internal) "public plain is Public, not Internal"

          // Pending: a known gap (Task 2 ledger). The rule looks only at Param refs the type test names directly
          // (Extract.fs holdsParam), so a node parameter reached through a let alias, a match variable or a tuple
          // pattern gives Computed([], false), which H1 could take as proven to settle. H1 Proven publishes nothing
          // today; this test keeps the gap in view until it does.
          ptestCase "a type test on a node parameter reached through a name is unknown"
          <| fun () ->
              let proven =
                  [ for marker in [ "viaAliasType"; "viaMatchType"; "viaTupleType" ] do
                        let reads, opaque = computedOn "Values.fs" marker

                        if not (opaque || reads |> List.exists (fun r -> r.IsUnknown || r.IsParam)) then
                            yield $"@%s{marker}: %A{reads}, opaque = {opaque}" ]

              Expect.isEmpty proven ("which node the caller passes decides the value:\n" + String.concat "\n" proven)

          testCase "Signal.update's argument may hold a node"
          <| fun () ->
              let fragment = fragmentAt "Values.fs" "viaNested"

              let args =
                  fragment.Events
                  |> List.choose (fun e ->
                      match e with
                      | Call(Global callee, args, at, _, _) when
                          callee.StartsWith "M:Values.keep" && onLine "Values.fs" "viaNested" at
                          ->
                          Some args
                      | _ -> None)

              match args with
              | [ [ Some(Unknown _) ] ] -> ()
              | _ -> failtestf "keep v passes an unknown node, found %A in %A" args fragment.Events

          testCase "Signal.update's value reads its target"
          <| fun () ->
              let reads, _ = computedOn "Values.fs" "viaUpdate"
              Expect.exists reads (isLocal "Values.fs" "updateU" "u") $"fun v -> v * 2: u is in %A{reads}"

          testCase "a non-node parameter in a written value is unknown"
          <| fun () ->
              let reads, opaque = computedOn "Values.fs" "viaParam"

              Expect.isTrue
                  (opaque || reads |> List.exists (fun r -> r.IsUnknown))
                  $"n * 2 depends on the caller: %A{reads}, opaque = {opaque}"

          testCase "a guarded write keeps only its value's reads"
          <| fun () ->
              let reads, opaque = computedOn "Values.fs" "guarded"
              Expect.isFalse opaque "source.Value is a plain read"

              match reads with
              | [ r ] -> Expect.isTrue (isLocal "Values.fs" "guardSource" "source" r) $"the read is source: %A{r}"
              | _ -> failtestf "expected only source in %A" reads

          testCase "a value read through a ref cell is opaque"
          <| fun () ->
              let _, opaque = computedOn "Values.fs" "viaRef"
              Expect.isTrue opaque "r.Value was written from c.Value"

          testCase "a freshly allocated value is opaque"
          <| fun () ->
              let _, opaque = computedOn "Values.fs" "viaFresh"
              Expect.isTrue opaque "List.filter makes a new list on every run, and lists compare by reference"

          testCase "a float value is opaque"
          <| fun () ->
              let _, opaque = computedOn "Values.fs" "viaFloat"
              Expect.isTrue opaque "a NaN written over NaN wakes the readers again, under the IEEE cutoff"

          testCase "a unit that stores into a holder's field is not skippable"
          <| fun () ->
              // A field set is read by units other than the one that stores into it: skipping the store would leave a
              // read of the field naming fewer values than it may hold.
              let uses = usesIn "Records.fs" "slotStore"
              Expect.isNonEmpty uses "the span of slotStore has symbol uses"
              Expect.isFalse (Extract.canSkip ApiModel.core uses) "slotStore stores into Slot.Held"

          testCase "a holder class that stores a constructor parameter is not skippable"
          <| fun () ->
              // Box2's constructor stores l into Kept's backing field: no field symbol use names it.
              let uses = usesIn "Records.fs" "hold"
              Expect.isNonEmpty uses "the span of Box2 has symbol uses"
              Expect.isFalse (Extract.canSkip ApiModel.core uses) "Box2 is a holder type, defined here"

          testCase "a unit whose holder contact is an auto-property setter is not skippable"
          <| fun () ->
              let uses = usesIn "Records.fs" "stash"
              Expect.isFalse (Extract.canSkip ApiModel.core uses) "stash stores into Latch.Held"
              let setter = uses |> Array.filter (fun su -> su.Symbol.DisplayName = "Held")
              Expect.isNonEmpty setter "the setter's use"
              Expect.isFalse (Extract.canSkip ApiModel.core setter) "the setter call alone keeps the unit"

          testCase "a project active pattern use is not skippable"
          <| fun () ->
              let uses = usesIn "Values.fs" "classify"
              Expect.isNonEmpty uses "the span of classify has symbol uses"
              Expect.isFalse (Extract.canSkip ApiModel.core uses) "classify runs the project's (|Big|Small|)"

          testCase "a leaf outside every span is kept"
          <| fun () ->
              let l = loaded "Values.fs"
              let impl = l.Results.ImplementationFile.Value
              let dropped = spanOf "Values.fs" "viaParam"
              let spans = l.Spans |> Array.filter (fun s -> s <> dropped)

              let isSetTo (d: FSharpImplementationFileDeclaration) =
                  match d with
                  | FSharpImplementationFileDeclaration.MemberOrFunctionOrValue(v, _, _) -> v.DisplayName = "setTo"
                  | _ -> false

              let total (us: (int * FSharpImplementationFileDeclaration list)[]) =
                  us |> Array.sumBy (fun (_, leaves) -> leaves.Length)

              let holding =
                  Extract.units impl spans |> Array.filter (fun (_, leaves) -> List.exists isSetTo leaves)

              Expect.equal holding.Length 1 "setTo is in exactly one unit"
              Expect.equal (total (Extract.units impl spans)) (total (Extract.units impl l.Spans)) "no leaf is lost"

          testCase "rebase moves a local name and a definition's span"
          <| fun () ->
              let at (n: int) : Site =
                  { File = "Synthetic.fs"
                    Line = n
                    Column = 0
                    EndLine = n
                    EndColumn = 1 }

              // let private f () = (a body on lines first + 1 to first + 4), at first.
              let f (first: int) : Definition =
                  { Key = Global "M:Synthetic.f"
                    Name = "f"
                    Params = 1
                    Public = false
                    Internal = false
                    Site = at first
                    Span = { at (first + 1) with EndLine = first + 4 } }

              let fragment =
                  { File = "Synthetic.fs"
                    StartLine = 1
                    Events = [ Named(at 3, "open'") ]
                    Defines = [ f 2 ]
                    Opaque = false }

              let moved = Fragment.rebase 4 fragment
              Expect.equal moved.Events [ Named(at 6, "open'") ] "the local name's site moved by 3"
              Expect.equal moved.Defines [ f 5 ] "the definition's site and span moved by 3"

          testCase "rebase moves a field declaration"
          <| fun () ->
              let at (n: int) : Site =
                  { File = "Synthetic.fs"
                    Line = n
                    Column = 6
                    EndLine = n
                    EndColumn = 11 }

              let fragment =
                  { File = "Synthetic.fs"
                    StartLine = 1
                    Events = [ FieldDecl("Synthetic.State", "Count", at 3) ]
                    Defines = []
                    Opaque = false }

              Expect.equal
                  (Fragment.rebase 4 fragment).Events
                  [ FieldDecl("Synthetic.State", "Count", at 6) ]
                  "the declaration's site moved by 3, its holder and field kept" ]
