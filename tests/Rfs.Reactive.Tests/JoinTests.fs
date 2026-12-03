module Rfs.Reactive.Tests.JoinTests

open System.IO
open Expecto
open Rfs.Reactive

/// The project graph of every unit of the fixture, joined once per run.
let private graph = lazy (Join.build (Fixture.fragments ()))

let private onLine (file: string) (marker: string) (s: Site) =
    (Path.GetFileName s.File, s.Line) = Fixture.at file marker

/// The node created on the marked line.
let private nodeAt (file: string) (marker: string) : Site =
    match graph.Force().Nodes.Keys |> Seq.filter (onLine file marker) |> List.ofSeq with
    | [ s ] -> s
    | found -> failtestf "expected one node on @%s, found %A" marker found

let private infoAt (file: string) (marker: string) : NodeInfo = graph.Force().Nodes[nodeAt file marker]

let private readersOf (file: string) (marker: string) : (Site * Certainty) list =
    match graph.Force().Readers.TryGetValue(nodeAt file marker) with
    | true, readers -> readers
    | _ -> []

/// The write on the marked line.
let private writeAt (file: string) (marker: string) : WriteInfo =
    match graph.Force().Writes |> List.filter (fun w -> onLine file marker w.At) with
    | [ w ] -> w
    | found -> failtestf "expected one write on @%s, found %A" marker found

/// A site on a line of a made-up file, for fragments written by hand: shapes the fixture text does not have.
let private line (n: int) : Site =
    { File = "Synthetic.fs"
      Line = n
      Column = 0
      EndLine = n
      EndColumn = 1 }

let private privateFn (name: string) (parameters: int) : Definition =
    { Key = Global("M:Synthetic." + name)
      Name = name
      Params = parameters
      Public = false
      Internal = false
      Site = line 0
      Span = line 0 }

let private joinedWith (friends: bool) (defines: Definition list) (events: Event list) : ReactiveGraph =
    Join.buildWith
        friends
        [ { File = "Synthetic.fs"
            StartLine = 1
            Events = events
            Defines = defines
            Opaque = false } ]

let private joined (defines: Definition list) (events: Event list) : ReactiveGraph = joinedWith false defines events

/// A private module value s holding the signal created on line 1.
let private signalOnLine1 =
    [ Create(line 1, NodeKind.Signal, false, Must, [ ModuleInit ])
      Bind(Global "P:Synthetic.s", Node(line 1)) ]

let private s = Bound(Global "P:Synthetic.s")

[<Tests>]
let tests =
    testList
        "Reactive.Join"
        [ testCase "bound names resolve to their node"
          <| fun () ->
              let readers = readersOf "Basics.fs" "count"
              Expect.contains readers (nodeAt "Basics.fs" "doubled", Must) "the memo doubled reads count on every run"

          testCase "a read in a called function is an edge of the caller's body"
          <| fun () ->
              // reader's memo calls readIt total, and readIt reads its parameter.
              let readers = readersOf "Calls.fs" "total"
              Expect.contains readers (nodeAt "Calls.fs" "reader", Must) "total is read in reader's body through readIt"

          testCase "a function called from the entry point runs at top level"
          <| fun () -> Expect.equal (writeAt "Calls.fs" "add").Contexts [ TopLevel ] "main's call is add's only call"

          testCase "module initialisation may run inside code the graph cannot see"
          <| fun () ->
              // A file's initialisation runs on first access to its values: in another file's effect, in a batch or
              // anywhere. dead is called only from do dead ().
              let contexts = (writeAt "Calls.fs" "writeD").Contexts
              Expect.equal contexts [ TopLevel; UnknownContext ] "do dead () is dead's only call"
              let readAtInit = infoAt "Values.fs" "readAtInit"
              Expect.isTrue readAtInit.UnknownReaders "the module-level read may be tracked by an unseen computation"

          testCase "a written value's reads are nodes"
          <| fun () ->
              let total = nodeAt "Calls.fs" "total"

              match (writeAt "Calls.fs" "add").Value with
              | Computed(reads, _) -> Expect.contains reads (Node total) "total.Value + n reads total"
              | value -> failtestf "expected a Computed value at @add, found %A" value

          testCase "a public function has an unknown caller context"
          <| fun () ->
              let contexts = (writeAt "Basics.fs" "write1").Contexts
              Expect.contains contexts UnknownContext "counter is public: code outside the project may call it"

          testCase "a write in a tracked body names its writer"
          <| fun () ->
              let caller = nodeAt "Calls.fs" "caller"
              let write = writeAt "Calls.fs" "bumpOther"
              Expect.equal write.Writer (Some caller) "bumpOther runs inside caller's tracked body"
              Expect.equal write.Contexts [ InTracked caller ] "caller is bumpOther's only call"

          testCase "a node stored in a collection escapes"
          <| fun () -> Expect.isTrue (infoAt "Calls.fs" "k").Escapes "bag.Add k gives k to code outside the project"

          testCase "a public module-level node escapes"
          <| fun () ->
              Expect.isTrue (infoAt "Calls.fs" "shared").Escapes "shared is public"
              Expect.isFalse (infoAt "Calls.fs" "total").Escapes "total is private, and readIt does not keep it"

          testCase "a create call in a public function is many"
          <| fun () ->
              Expect.isTrue (infoAt "Basics.fs" "count").Many "every call of the public counter creates a count"
              Expect.isFalse (infoAt "Calls.fs" "total").Many "a module-level create runs once"

          testCase "a read in a lambda given to opaque code is a may edge of the enclosing computation"
          <| fun () ->
              // List.iter may run its lambda inside the effect's run, or keep it and run it anywhere.
              let readers = readersOf "Calls.fs" "iterated"
              Expect.contains readers (nodeAt "Calls.fs" "iterReader", May) "iterReader's run may read iterated"
              let iterated = infoAt "Calls.fs" "iterated"
              Expect.isTrue iterated.UnknownReaders "the lambda may also run where the graph cannot see"

          testCase "a computation with a tracked read of an unresolved node reads unknown"
          <| fun () ->
              Expect.isTrue (infoAt "Values.fs" "fromHolder").ReadsUnknown "holder[0] comes from an opaque call"
              let traitRead = infoAt "Unknowns.fs" "traitRead"
              Expect.isTrue traitRead.ReadsUnknown "get's trait call, through the call, reads a node it cannot name"
              Expect.isFalse (infoAt "Basics.fs" "logEffect").ReadsUnknown "logEffect reads only doubled"

          testCase "a write in batch inside a tracked body waits for the update"
          <| fun () ->
              let batcher = InTracked(nodeAt "Values.fs" "batcher")
              Expect.equal (writeAt "Values.fs" "batchedWrite").Contexts [ batcher ] "batch inside the effect's body"
              Expect.equal (writeAt "Values.fs" "setBatched").Contexts [ batcher ] "a function called in that batch"
              Expect.equal (writeAt "Basics.fs" "write2").Contexts [ InBatch ] "batch in a function with unseen callers"

          testCase "a create inside a tracked body is many"
          <| fun () ->
              Expect.isTrue (infoAt "Values.fs" "innerNode").Many "each run of the effect creates a new inner"
              Expect.isFalse (infoAt "Calls.fs" "total").Many "a module-level create runs once"

          testCase "a member that implements a dispatch slot has callers outside the project"
          <| fun () ->
              // Module init reaches it through Plainly's base call; string, printf or a collection through dispatch.
              let contexts = (writeAt "Values.fs" "overrideWrite").Contexts
              Expect.equal contexts [ TopLevel; UnknownContext ] "the direct call, and dispatch from unseen code"

              let defined =
                  Fixture.fragments ()
                  |> List.collect (fun f -> f.Defines)
                  |> List.filter (fun d -> Path.GetFileName d.Site.File = "Values.fs" && d.Name = "ToString")

              Expect.isNonEmpty defined "the override has a Definition"
              Expect.all defined (fun d -> d.Public) "callable from code outside the project graph"

          testCase "a parameter given an unresolved node reads unknown in the caller's computation"
          <| fun () ->
              // let private get (s: Signal<int>) = s.Value, and createMemo (fun _ -> get (opaque ())) on line 3
              let get = privateFn "get" 1
              let inMemo = [ Tracked(line 3, true); ModuleInit ]

              let g =
                  joined
                      [ get ]
                      [ Create(line 3, NodeKind.Memo, false, Must, [ ModuleInit ])
                        Call(get.Key, [ Some(Unknown "opaque ()") ], line 3, Must, inMemo)
                        Read(Param(get.Key, 0), line 5, Must, [ Body get.Key ]) ]

              Expect.isTrue g.Nodes[line 3].ReadsUnknown "the memo reads whatever opaque () returns"

          testCase "a lambda given to a function may run where the function applies it"
          <| fun () ->
              // let private watch (g: unit -> unit) = createMemo (fun _ -> g ())   (line 2)
              // do watch (fun () -> ignore s.Value)                                  (line 3)
              let watch = privateFn "watch" 1
              let memo = line 2

              let g =
                  joined
                      [ watch ]
                      (signalOnLine1
                       @ [ Create(memo, NodeKind.Memo, false, Must, [ Body watch.Key ])
                           Escape(Param(watch.Key, 0), memo, [ Tracked(memo, true); Body watch.Key ])
                           LambdaArg(line 3, watch.Key, 0, [ ModuleInit ])
                           Read(s, line 3, May, [ Lambda(line 3); ModuleInit ])
                           Call(watch.Key, [ None ], line 3, Must, [ ModuleInit ]) ])

              Expect.contains g.Readers[line 1] (memo, May) "watch's memo runs the lambda, which reads s"
              Expect.isTrue g.Nodes[line 1].UnknownReaders "watch may also keep the lambda and run it anywhere"

          testCase "a parameter read is an edge from each call's argument to that call's computation"
          <| fun () ->
              // let private get (s: Signal<int>) = s.Value                          (line 5)
              // let private m1 = createMemo (fun _ -> get s)                         (line 3)
              // let private m2 = createMemo (fun _ -> get b), b on line 2           (line 4)
              let get = privateFn "get" 1
              let b = Global "P:Synthetic.b"

              let memoCalling (memo: int) (arg: NodeRef) =
                  [ Create(line memo, NodeKind.Memo, false, Must, [ ModuleInit ])
                    Call(get.Key, [ Some arg ], line memo, Must, [ Tracked(line memo, true); ModuleInit ]) ]

              let g =
                  joined
                      [ get ]
                      (signalOnLine1
                       @ [ Create(line 2, NodeKind.Signal, false, Must, [ ModuleInit ]); Bind(b, Node(line 2)) ]
                       @ memoCalling 3 s
                       @ memoCalling 4 (Bound b)
                       @ [ Read(Param(get.Key, 0), line 5, Must, [ Body get.Key ]) ])

              Expect.equal g.Readers[line 1] [ line 3, Must ] "m1 reads s through get on every run, and m2 never does"
              Expect.equal g.Readers[line 2] [ line 4, Must ] "m2 reads b through get on every run, and m1 never does"

          testCase "a module value a call stores into holds what any call stored"
          <| fun () ->
              // let mutable private current = s
              // let private keep (n: Signal<int>) = ignore current.Value; current <- n   (line 5)
              // m1 = createMemo (fun _ -> keep s) on line 3, m2 = createMemo (fun _ -> keep b) on line 4
              let keep = privateFn "keep" 1
              let current = Global "P:Synthetic.current"
              let b = Global "P:Synthetic.b"

              let memoCalling (memo: int) (arg: NodeRef) =
                  [ Create(line memo, NodeKind.Memo, false, Must, [ ModuleInit ])
                    Call(keep.Key, [ Some arg ], line memo, Must, [ Tracked(line memo, true); ModuleInit ]) ]

              let g =
                  joined
                      [ keep ]
                      (signalOnLine1
                       @ [ Create(line 2, NodeKind.Signal, false, Must, [ ModuleInit ])
                           Bind(b, Node(line 2))
                           Bind(current, s) ]
                       @ memoCalling 3 s
                       @ memoCalling 4 (Bound b)
                       @ [ Read(Bound current, line 5, Must, [ Body keep.Key ])
                           Bind(current, Param(keep.Key, 0)) ])

              Expect.contains g.Readers[line 2] (line 3, May) "m1's call may read the b m2's call stored"

          testCase "a public function called in the project still has callers outside it"
          <| fun () ->
              // let bump () = s.Value <- 1, public, and the entry point calls bump ()
              let bump = { privateFn "bump" 1 with Public = true }

              let g =
                  joined
                      [ bump ]
                      (signalOnLine1
                       @ [ Write(s, line 2, Must, Computed([], false), line 2, [ Body bump.Key ])
                           Call(bump.Key, [ None ], line 3, Must, [ EntryPoint ]) ])

              let contexts = g.Writes.Head.Contexts
              Expect.equal contexts [ TopLevel; UnknownContext ] "the entry point calls bump, and so may any code"

          testCase "a written value's reads through a parameter are every node the calls pass"
          <| fun () ->
              // let private copy (src: Signal<int>) = s.Value <- src.Value + 1 (line 5), called with a and b.
              let copy = privateFn "copy" 1
              let viaParam = Computed([ Param(copy.Key, 0) ], false)
              let unresolved = Computed([ Bound(Global "P:Synthetic.nowhere") ], false)
              let fromMain (arg: int) = Call(copy.Key, [ Some(Node(line arg)) ], line 6, Must, [ EntryPoint ])

              let g =
                  joined
                      [ copy ]
                      (signalOnLine1
                       @ [ Create(line 2, NodeKind.Signal, false, Must, [ EntryPoint ])
                           Create(line 3, NodeKind.Signal, false, Must, [ EntryPoint ])
                           Write(s, line 5, Must, viaParam, line 5, [ Body copy.Key ])
                           Write(s, line 7, Must, unresolved, line 7, [ EntryPoint ])
                           fromMain 2
                           fromMain 3 ])

              let valueAt (n: int) = (g.Writes |> List.find (fun w -> w.At = line n)).Value
              Expect.equal (valueAt 5) (Computed([ Node(line 2); Node(line 3) ], false)) "src is a or b"
              Expect.equal (valueAt 7) (Computed([], true)) "a name with no Bind may be any value"

          testCase "a read through a call made on some runs is may"
          <| fun () ->
              // let private readIt (n: Signal<int>) = n.Value; createMemo (fun _ -> if c then readIt s else 0) (line 3)
              let readIt = privateFn "readIt" 1

              let g =
                  joined
                      [ readIt ]
                      (signalOnLine1
                       @ [ Create(line 3, NodeKind.Memo, false, Must, [ ModuleInit ])
                           Call(readIt.Key, [ Some s ], line 3, May, [ Tracked(line 3, true); ModuleInit ])
                           Read(Param(readIt.Key, 0), line 5, Must, [ Body readIt.Key ]) ])

              Expect.equal g.Readers[line 1] [ line 3, May ] "the memo calls readIt on some runs only"

          testCase "a function no project code calls has callers the graph cannot see"
          <| fun () ->
              // let private onDispose () = s.Value <- 0, run only through an interface: no Call event.
              let onDispose = privateFn "onDispose" 1

              let g =
                  joined
                      [ onDispose ]
                      (signalOnLine1 @ [ Write(s, line 2, Must, Computed([], false), line 2, [ Body onDispose.Key ]) ])

              Expect.equal g.Writes.Head.Contexts [ UnknownContext ] "the write's context is unknown"
              Expect.equal g.Writes.Head.Writer None "and so is its writer"

          testCase "a node given to a function with no Definition escapes"
          <| fun () ->
              // A callee in a skipped unit or outside the fragments is opaque.
              let keep = Call(Global "M:Elsewhere.keep", [ Some s ], line 2, Must, [ ModuleInit ])
              let g = joined [] (signalOnLine1 @ [ keep ])

              Expect.isTrue g.Nodes[line 1].Escapes "keep may read, write or keep s"

          testCase "a create walked more than once is many"
          <| fun () ->
              // A local function inlined at two calls in make, which module init calls once.
              let make = privateFn "make" 1
              let create = Create(line 2, NodeKind.Signal, false, Must, [ Body make.Key ])
              let g = joined [ make ] [ create; create; Call(make.Key, [ None ], line 3, Must, [ ModuleInit ]) ]
              Expect.isTrue g.Nodes[line 2].Many "the create runs on each inlined call"

          testCase "a write knows the nodes its computation read before it"
          <| fun () ->
              Expect.equal
                  (writeAt "Hazards.fs" "looper").ReadBefore
                  [ nodeAt "Hazards.fs" "loop" ]
                  "loop.Value <- loop.Value + 1 reads loop for its value first"

              Expect.isEmpty (writeAt "Hazards.fs" "wfWrite").ReadBefore "wf is read after the write, and Peek is untracked"

          testCase "a friend assembly reaches what is internal"
          <| fun () ->
              // let internal s = createSignal 0 (line 1); let internal reset () = s.Value <- 0, which the entry point
              // calls.
              let value =
                  { Key = Global "P:Synthetic.s"
                    Name = "s"
                    Params = 0
                    Public = false
                    Internal = true
                    Site = line 1
                    Span = line 1 }

              let reset = { privateFn "reset" 0 with Internal = true }

              let events =
                  signalOnLine1
                  @ [ Write(s, line 2, Must, Computed([], false), line 2, [ Body reset.Key ])
                      Call(reset.Key, [], line 3, Must, [ EntryPoint ]) ]

              let alone = joinedWith false [ value; reset ] events
              let friends = joinedWith true [ value; reset ] events

              Expect.isFalse alone.Nodes[line 1].Escapes "without friends, s stays in the assembly"
              Expect.isTrue friends.Nodes[line 1].Escapes "a friend can read s"
              Expect.equal alone.Writes.Head.Contexts [ TopLevel ] "reset runs from the entry point only"
              Expect.equal friends.Writes.Head.Contexts [ TopLevel; UnknownContext ] "and from a friend's code"

          testCase "a node is created at init only when every create runs on every module initialisation"
          <| fun () ->
              let g =
                  joined
                      []
                      [ Create(line 1, NodeKind.Effect, false, Must, [ ModuleInit ])
                        Create(line 2, NodeKind.Effect, false, May, [ ModuleInit ])
                        Create(line 3, NodeKind.Effect, false, Must, [ EntryPoint ])
                        Create(line 4, NodeKind.Effect, false, Must, [ ModuleInit ])
                        Create(line 4, NodeKind.Effect, false, Must, [ Loop; ModuleInit ]) ]

              Expect.isTrue g.Nodes[line 1].CreatedAtInit "a module-level create"
              Expect.isFalse g.Nodes[line 2].CreatedAtInit "a conditional create may not run"
              Expect.isFalse g.Nodes[line 3].CreatedAtInit "a create in the entry point runs after the writes before it"
              Expect.isFalse g.Nodes[line 4].CreatedAtInit "one of its creates runs in a loop"

          testCase "a node with no name keeps its kind and line"
          <| fun () ->
              let g = joined [] [ Create(line 5, NodeKind.Signal, false, Must, [ ModuleInit ]) ]
              Expect.equal g.Nodes[line 5].Label "signal at line 5" "no module value, field or local let names it"

          testCase "a write in no definition is in none"
          <| fun () ->
              // let private f () = () on line 2, and s.Value <- 1 in a module-level do on line 3.
              let f = { privateFn "f" 0 with Span = line 2 }

              let g =
                  joined [ f ] (signalOnLine1 @ [ Write(s, line 3, Must, Computed([], false), line 3, [ ModuleInit ]) ])

              Expect.equal g.Writes.Head.In None "f's body does not hold the write"

          testCase "a write is in the innermost definition that holds it"
          <| fun () ->
              // A class whose constructor's body (lines 2 to 6) holds a member's (lines 3 to 4), which holds the write.
              let span (first: int) (last: int) = { line first with EndLine = last }
              let ctor = { privateFn "C" 0 with Span = span 2 6 }
              let bump = { privateFn "Bump" 0 with Span = span 3 4 }

              let g =
                  joined
                      [ ctor; bump ]
                      (signalOnLine1 @ [ Write(s, line 4, Must, Computed([], false), line 4, [ Body bump.Key ]) ])

              Expect.equal g.Writes.Head.In (Some "Bump") "Bump's body is inside the constructor's"

          testCase "of two definitions that start together, the first to end holds the write"
          <| fun () ->
              // A value whose body (lines 2 to 6) starts where a definition inside it (lines 2 to 4) does.
              let span (first: int) (last: int) = { line first with EndLine = last }
              let outer = { privateFn "outer" 0 with Span = span 2 6 }
              let inner = { privateFn "inner" 0 with Span = span 2 4 }

              let g =
                  joined
                      [ outer; inner ]
                      (signalOnLine1 @ [ Write(s, line 3, Must, Computed([], false), line 3, [ ModuleInit ]) ])

              Expect.equal g.Writes.Head.In (Some "inner") "inner ends first"

          testCase "a definition with no name names no write"
          <| fun () ->
              // A definition whose name the compiler could not give: the hint reads ":3", never " (:3)".
              let f = { privateFn "" 0 with Span = { line 2 with EndLine = 4 } }

              let g =
                  joined [ f ] (signalOnLine1 @ [ Write(s, line 3, Must, Computed([], false), line 3, [ ModuleInit ]) ])

              Expect.equal g.Writes.Head.In None "not Some \"\""

          testCase "a node stored into two fields is named by the first store in source order"
          <| fun () ->
              // The store on line 5 comes first among the events, the one on line 3 first in the file.
              let g =
                  joined
                      []
                      [ Create(line 1, NodeKind.Signal, false, Must, [ ModuleInit ])
                        Store(Holder "T", "T", "Later", Node(line 1), line 5)
                        Store(Holder "T", "T", "Earlier@", Node(line 1), line 3) ]

              Expect.equal g.Nodes[line 1].Label "Earlier" "line 3's field, without its @"

          testCase "a field read whose holder arrives late in the fixpoint is seen"
          <| fun () ->
              // let private g (x: T) = sink x.F, with the read's event before the call that gives g a T: the first Step
              // resolves x.F with g's parameter still empty, and a later Step with the T.
              let fn = privateFn "g" 1

              let g =
                  joined
                      [ fn ]
                      [ FieldDecl("T", "F", line 9)
                        Create(line 1, NodeKind.Signal, false, Must, [ ModuleInit ])
                        Store(Holder "T", "T", "F", Node(line 1), line 2)
                        Escape(FieldRead(Param(fn.Key, 0), "T", "F", false), line 3, [ Body fn.Key ])
                        Call(fn.Key, [ Some(Holder "T") ], line 4, Must, [ ModuleInit ]) ]

              match g.Fields with
              | [ f ] -> Expect.isFalse f.Unknown "g's x is the T the call passes, by the last Step"
              | found -> failtestf "expected one FieldInfo, found %A" found

          testCase "a holder that a later call gives is known in every call that passes it"
          <| fun () ->
              // type T = { F: Signal<int>; mutable G: Signal<int> }, built on line 1 with F = s
              // let mutable private current = Unchecked.defaultof<T>; let private keep (t: T) = current <- t
              // let private f (t: T) = t.F.Value <- 1 (line 5); let u = t in h u (line 6)
              // let private h (t: T) = t.G <- the signal of line 2 (line 7)
              // do f current (line 8); keep (the T of line 1) (line 9)
              // The fixpoint's first pass meets f's call before keep's, which gives current its value.
              let f = privateFn "f" 1
              let h = privateFn "h" 1
              let keep = privateFn "keep" 1
              let current = Global "P:Synthetic.current"
              let u = Local(line 6)

              let g =
                  joined
                      [ f; h; keep ]
                      (signalOnLine1
                       @ [ Store(Holder "T", "T", "F", s, line 1)
                           Create(line 2, NodeKind.Signal, false, Must, [ ModuleInit ])
                           Bind(current, Param(keep.Key, 0))
                           Write(FieldRead(Param(f.Key, 0), "T", "F", false), line 5, Must, Computed([], false), line 5, [ Body f.Key ])
                           Bind(u, Param(f.Key, 0))
                           Call(h.Key, [ Some(Bound u) ], line 6, Must, [ Body f.Key ])
                           Store(Param(h.Key, 0), "T", "G", Node(line 2), line 7)
                           Call(f.Key, [ Some(Bound current) ], line 8, Must, [ ModuleInit ])
                           Call(keep.Key, [ Some(Holder "T") ], line 9, Must, [ ModuleInit ]) ])

              let write = g.Writes |> List.find (fun w -> w.At = line 5)
              Expect.equal write.Targets [ line 1 ] "t is the T built on line 1, whose F is s"
              Expect.isFalse write.TargetUnknown "current holds only what keep stores, and keep's one call gives that T"
              Expect.isFalse g.Nodes[line 2].Escapes "h's t is that T too: the store goes through a holder built here"

          testCase "a view that a later call gives is the project's in every call that hands to it"
          <| fun () ->
              // let mutable private shown = Unchecked.defaultof<TemplateView<T>>; let private keep v = shown <- v
              // let private mount (v: TemplateView<T>) = hands s to v (line 5)
              // do mount shown (line 8); keep (a template over T built here) (line 9)
              let mount = privateFn "mount" 1
              let keep = privateFn "keep" 1
              let shown = Global "P:Synthetic.shown"

              let g =
                  joined
                      [ mount; keep ]
                      (signalOnLine1
                       @ [ Bind(shown, Param(keep.Key, 0))
                           Hands(Param(mount.Key, 0), s, line 5, [ Body mount.Key ])
                           Call(mount.Key, [ Some(Bound shown) ], line 8, Must, [ ModuleInit ])
                           Call(keep.Key, [ Some(ViewOf(InstanceOf "T")) ], line 9, Must, [ ModuleInit ]) ])

              Expect.isFalse g.Nodes[line 1].Escapes "v is the template built on line 9"

          testCase "a name bound only through a cycle is still unknown once the fixpoint settles"
          <| fun () ->
              // let rec private a = b and b = a, of holder type T, whose F field set holds s (line 1)
              // let private put (t: T) = t.G <- the signal of line 2 (line 6)
              // do put a (line 7); a.G <- the signal of line 3 (line 8); a.F.Value <- 1 (line 9)
              let put = privateFn "put" 1
              let a = Local(line 4)
              let b = Local(line 5)

              let g =
                  joined
                      [ put ]
                      (signalOnLine1
                       @ [ Store(Holder "T", "T", "F", s, line 1)
                           Create(line 2, NodeKind.Signal, false, Must, [ ModuleInit ])
                           Create(line 3, NodeKind.Signal, false, Must, [ ModuleInit ])
                           Bind(a, Bound b)
                           Bind(b, Bound a)
                           Store(Param(put.Key, 0), "T", "G", Node(line 2), line 6)
                           Call(put.Key, [ Some(Bound a) ], line 7, Must, [ ModuleInit ])
                           Store(Bound a, "T", "G", Node(line 3), line 8)
                           Write(FieldRead(Bound a, "T", "F", false), line 9, Must, Computed([], false), line 9, [ ModuleInit ]) ])

              Expect.isTrue g.Nodes[line 2].Escapes "put's t is a, which may be a T from code the graph cannot see"
              Expect.isTrue g.Nodes[line 3].Escapes "a store through a"
              let write = g.Writes |> List.find (fun w -> w.At = line 9)
              Expect.equal write.Targets [ line 1 ] "a.F is the F field set"
              Expect.isTrue write.TargetUnknown "and whatever an unseen T holds there" ]
