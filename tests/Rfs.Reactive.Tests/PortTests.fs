/// Ranvier 0.2.6's ports and bridges in the analysis: the posts, a port as its signal, a port in a record, the four
/// bridge functions and the bridge CE, and the lenses and hazards through them. The fixture is
/// tests/fixtures/Reactive/Ports.fs.
module Rfs.Reactive.Tests.PortTests

open System.IO
open Expecto
open FSharp.Compiler.Symbols
open Rfs.Reactive
open Rfs.Reactive.Hazards
open Rfs.Reactive.Queries

let private file = "Ports.fs"

/// The project graph of every unit of the fixture, joined once per run.
let private graph = lazy (Join.build (Fixture.fragments ()))

let private hazards = lazy (Hazards.all (graph.Force()))

let private onLine (marker: string) (s: Site) =
    (Path.GetFileName s.File, s.Line) = Fixture.at file marker

let private one (what: string) (marker: string) (found: 'T list) : 'T =
    match found with
    | [ x ] -> x
    | _ -> failtestf "expected one %s on @%s, found %A" what marker found

/// The node created on the marked line of Ports.fs.
let private nodeAt (marker: string) : Site =
    graph.Force().Nodes.Keys |> Seq.filter (onLine marker) |> List.ofSeq |> one "node" marker

let private infoAt (marker: string) : NodeInfo = graph.Force().Nodes[nodeAt marker]

let private readersOf (marker: string) : (Site * Certainty) list =
    match graph.Force().Readers.TryGetValue(nodeAt marker) with
    | true, readers -> readers
    | _ -> []

/// Whether the computation created on the second marker's line reads the node created on the first's.
let private reads (node: string) (computation: string) : bool =
    readersOf node |> List.exists (fun (c, _) -> c = nodeAt computation)

/// The write on the marked line of Ports.fs.
let private writeAt (marker: string) : WriteInfo =
    graph.Force().Writes |> List.filter (fun w -> onLine marker w.At) |> one "write" marker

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

/// The write on the marked line targets the node created on the other marker's line, and that node only.
let private writes (write: string) (target: string) =
    let w = writeAt write
    Expect.equal w.Targets [ nodeAt target ] $"@{write} writes @{target}"
    Expect.isFalse w.TargetUnknown $"@{write} has no target the graph cannot name"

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

/// The members of the Ranvier entity of that full name with that compiled name: one at least.
let private membersOf (entity: string) (compiledName: string) : FSharpMemberOrFunctionOrValue list =
    let e =
        (ranvier ()).Contents.Entities
        |> Seq.collect entitiesOf
        |> Seq.find (fun e -> e.TryFullName = Some entity)

    match e.MembersFunctionsAndValues |> Seq.filter (fun m -> m.CompiledName = compiledName) |> List.ofSeq with
    | [] -> failtestf "no %s in %s" compiledName entity
    | found -> found

[<Tests>]
let tests =
    testList
        "Reactive.Ports"
        [ testCase "each 0.2.6 member has its role, and the bridge CE's timing operations are Opaque"
          <| fun () ->
              let ce = "Ranvier.CE."

              let expected =
                  [ "Ranvier.Signal`1", "CreatePort", WrapsReceiver
                    "Ranvier.Signal`1", "Post", Posts None
                    "Ranvier.ISignalTarget`1", "ResolvePort", ResolvesPort None
                    "Ranvier.SignalModule", "createPort", Wraps(0, false)
                    "Ranvier.SignalModule", "post", Posts(Some 1)
                    "Ranvier.SignalPort`1", "get_Signal", WrapsReceiver
                    "Ranvier.SignalPort`1", "get_Graph", NoNodeEffect
                    "Ranvier.SignalPort`1", "Post", Posts None
                    "Ranvier.SignalPortModule", "post", Posts(Some 1)
                    "Ranvier.SignalPortModule", "signal", Wraps(0, false)
                    "Ranvier.SignalPortModule", "bindSignal", Bridges Must
                    "Ranvier.SignalPortModule", "bindMemo", Bridges May
                    "Ranvier.Api", "bindSignalTo", Bridges Must
                    "Ranvier.Api", "bindMemoTo", Bridges May
                    ce + "Builders", "bridge", ResolvesPort(Some 0)
                    ce + "BridgeBuilder`1", ".ctor", Wraps(0, false)
                    ce + "BridgeBuilder`1", "get_Port", WrapsReceiver
                    // Five ColdPhase overloads and the FS10401 one; the nine BoundPhase ones are extensions.
                    ce + "BridgeBuilder`1", "Run", RunsCe(Ce.Bridge, false)
                    ce + "BuilderExtensions", "BridgeBuilder`1.Run", RunsCe(Ce.Bridge, true) ]

              for entity, name, role in expected do
                  for m in membersOf entity name do
                      Expect.equal (ApiModel.roleOf ApiModel.core m) (Some role) $"{entity}.{name}"

              Expect.equal (membersOf (ce + "BridgeBuilder`1") "Run").Length 6 "the ColdPhase Run overloads"
              Expect.equal (membersOf (ce + "BuilderExtensions") "BridgeBuilder`1.Run").Length 9 "the BoundPhase ones"

              for name in [ "Debounce"; "Throttle"; "ThrottleFirst"; "ThrottleLast"; "Clock" ] do
                  for m in membersOf (ce + "BridgeBuilder`1") name do
                      Expect.equal (ApiModel.roleOf ApiModel.core m) (Some Opaque) $"bridge's {name}"

          testCase "each of the four posts writes its signal, as a write of Value does"
          <| fun () ->
              for post, target in [ "post1", "pS1"; "post2", "pS2"; "post3", "pS3"; "post4", "pS4" ] do
                  writes post target
                  let w = writeAt post
                  Expect.equal w.Certainty Must $"@{post} runs on every run of posts"
                  Expect.equal w.Contexts [ TopLevel ] $"@{post} runs from the entry point"
                  Expect.isFalse (infoAt target).Escapes $"@{target} is written, not given to code the graph cannot see"

          testCase "a post's write hint is a write's"
          <| fun () ->
              for post in [ "post1"; "post2"; "post3"; "post4" ] do
                  Expect.equal (writeText post) "may run 1 effect · now" $"@{post}"

          testCase "an effect's wake lens counts a post"
          <| fun () ->
              for effect in [ "pE1"; "pE2"; "pE3"; "pE4" ] do
                  Expect.equal (wakeText effect) "woken by 1 signal · 1 write site" $"@{effect}"

          testCase "SignalPort is a node type of Ranvier 0.2.6"
          <| fun () ->
              let port = "Ranvier.SignalPort`1"
              let types = set [ for e in (ranvier ()).Contents.Entities |> Seq.collect entitiesOf -> defaultArg e.TryFullName "" ]
              Expect.isTrue (types.Contains port) $"{port} is a type of the fixture's Ranvier"
              Expect.isTrue (ApiModel.nodeTypeNames.Contains port) "a port is a node type"

          testCase "every way to get a port, and back to its signal, is the signal"
          <| fun () ->
              // qByFn = Signal.createPort q, qBack = SignalPort.signal qPort, qProp = qPort.Signal, qResolved = ResolvePort.
              for write in [ "qw1"; "qw2"; "qw3"; "qw4" ] do
                  writes write "qS"

              Expect.isFalse (infoAt "qS").Escapes "no port, and not qPort.Graph, gives q to code the graph cannot see"

          testCase "a read of a port's signal reads the signal"
          <| fun () ->
              Expect.contains (readersOf "qS") (nodeAt "qRead", Must) "qPort.Signal.Value"
              Expect.isFalse (infoAt "qRead").ReadsUnknown "the read resolves to q"

          testCase "a port in a record field is followed"
          <| fun () ->
              writes "rPost" "rS"
              Expect.equal (wakeText "rRead") "woken by 1 signal · 1 write site" "outlet.Out.Post 5"

          testCase "a feedback post is a feedback write"
          <| fun () ->
              Expect.equal (hazard "RVR001" "loopPost").Verdict Verdict.Violated "loop.Post(loop.Value + 1) in its reader"

          testCase "two unbatched posts are reported, never as violated"
          <| fun () ->
              // Off the owning thread a post is queued, and coalesces with later posts into one drain.
              for second in [ "dp2"; "dp3" ] do
                  let h = hazard "RVR002" second
                  Expect.isTrue (isUnknownBecause "post" h) $"@{second}: %A{h.Verdict}"

          testCase "a post then an unbatched write is reported, never as violated"
          <| fun () ->
              // The post is the first write of the pair, and the second is a write of Value.
              let h = hazard "RVR002" "dv2"
              Expect.isTrue (isUnknownBecause "post" h) $"@dv2: %A{h.Verdict}"
              Expect.isTrue (onLine "dp4" h.Related.Head) $"the first write is dx.Post 5: %A{h.Related}"
              Expect.isFalse (writeAt "dv2").Posted "dy.Value <- 6 is no post"

          testCase "a post to a signal nothing reads is a dead write"
          <| fun () -> Expect.equal (hazard "RVR003" "deadPost").Verdict Verdict.Violated "dead.Post 1"

          testCase "each bridge is a binding that reads its source on every run"
          <| fun () ->
              for bind, source in [ "bind1", "bSrc"; "bind2", "bMemo"; "bind3", "bSrc"; "bind4", "bMemo" ] do
                  // Ranvier makes a Binding<SignalPort<'T>, 'T>: no wake lens, and a write to its source updates it.
                  Expect.equal (infoAt bind).Kind NodeKind.Binding $"@{bind} is a binding"

                  Expect.isEmpty
                      (wakeLenses (graph.Force()) (Fixture.path file) |> List.filter (fun l -> onLine bind l.At))
                      $"@{bind} has no wake lens"

                  Expect.contains (readersOf source) (nodeAt bind, Must) $"@{bind} reads @{source}"
                  Expect.isFalse (infoAt bind).ReadsUnknown $"@{bind} reads only its source"
                  Expect.isFalse (infoAt source).Escapes $"@{source} is read, not given to code the graph cannot see"

          testCase "each bridge writes its target in its own run, a memo's bridge as may"
          <| fun () ->
              for bind, target, certainty in
                  [ "bind1", "bDst1", Must; "bind2", "bDst2", May; "bind3", "bDst3", Must; "bind4", "bDst4", May ] do
                  writes bind target
                  let w = writeAt bind
                  Expect.equal w.Writer (Some(nodeAt bind)) $"@{bind} is the writer"
                  Expect.equal w.Contexts [ InTracked(nodeAt bind) ] $"@{bind} writes in its run"
                  Expect.equal w.Certainty certainty $"@{bind}"
                  Expect.isFalse (infoAt target).Escapes $"@{target} is written, not given to code the graph cannot see"

          testCase "the reader of the bridges' targets is woken by the bridges"
          <| fun () ->
              Expect.equal (wakeText "bRead") "woken by 4 signals · 4 write sites" "bt1 to bt4"
              Expect.equal (writeText "bind1") "may run 1 effect · after the current update" "bindSignalTo bs bt1"

          testCase "a bridge whose memo reads its target feeds back"
          <| fun () ->
              let h = hazard "RVR001" "fLoop"
              Expect.isTrue (isUnknownBecause "reads a node the loop changes" h) $"fm reads ft (%A{h.Verdict})"
              Expect.equal h.Related [ nodeAt "fLoop" ] "the bridge runs again"

          testCase "a bridge whose source does not read its target is no feedback"
          <| fun () ->
              writes "gQuiet" "gT"
              Expect.equal (writeAt "gQuiet").Writer (Some(nodeAt "gQuiet")) "the bridge writes gt"
              noHazard "RVR001" "gQuiet"

          testCase "a bridge CE reads its let! source and not its continuation, and writes its target as may"
          <| fun () ->
              Expect.equal (infoAt "ceBound").Kind NodeKind.Effect "bridge ct { let! x = cs in return x + cu.Value }"
              Expect.contains (readersOf "cSrc") (nodeAt "ceBound", Must) "let! x = cs"
              Expect.isFalse (reads "cUntracked" "ceBound") "x + cu.Value runs after the bind, untracked"
              writes "ceBound" "cDst"
              let w = writeAt "ceBound"
              Expect.equal w.Certainty May "an equal output posts nothing"
              Expect.equal w.Writer (Some(nodeAt "ceBound")) "the bridge's node writes ct"

          testCase "a bridge CE with no let! reads its return, tracked"
          <| fun () ->
              Expect.equal (infoAt "ceCold").Kind NodeKind.Effect "bridge ct0 { return c0.Value + 1 }"
              Expect.contains (readersOf "cSrc0") (nodeAt "ceCold", Must) "the return runs in the node's tracked compute"
              writes "ceCold" "cDst0"
              Expect.equal (writeAt "ceCold").Certainty May "an equal output posts nothing"

          testCase "a bridge CE with two let!s reads both"
          <| fun () ->
              Expect.contains (readersOf "cSrc") (nodeAt "ceTwo", Must) "let! x = cs"
              Expect.isTrue (reads "cSrc2" "ceTwo") "let! y = c2, in x's continuation"
              Expect.isFalse (reads "cUntracked" "ceTwo") "cu.Value in the return"
              writes "ceTwo" "cDst2"

          testCase "a bridge CE's node header gives the node, and its comparer a custom one"
          <| fun () ->
              Expect.equal (infoAt "ceNode").Name "ceNode" "bridge (ctN.CreatePort ()) { node; ... }: Run returns the node"
              writes "ceNode" "cDstN"
              Expect.isTrue (infoAt "ceCmp").CustomComparer "comparer HashIdentity.Structural"
              Expect.isFalse (infoAt "ceBound").CustomComparer "no comparer"
              writes "ceCmp" "cDstC"

          testCase "the reader of the bridge CEs' targets is woken by them"
          <| fun () ->
              Expect.equal (wakeText "cRead") "woken by 5 signals · 5 write sites" "ct, ct0, ct2, ctN and ctC"

          testCase "a bridge CE that writes the signal it reads feeds back"
          <| fun () ->
              let h = hazard "RVR001" "ceLoop"

              Expect.isTrue
                  (isUnknownBecause "reads a node the loop changes" h)
                  $"bridge cl {{ return cl.Value + 1 }} posts a value computed from cl (%A{h.Verdict})"

              Expect.equal h.Related [ nodeAt "ceLoop" ] "the bridge's node runs again"

          testCase "a bridge CE with a timing header stays opaque"
          <| fun () ->
              let created = graph.Force().Nodes.Keys |> Seq.filter (onLine "ceTimed") |> List.ofSeq
              Expect.isEmpty created "debounce: a timer stands between cts and the bridge"
              Expect.isTrue (infoAt "cTimedSrc").Escapes "the CE's body is given to code the graph cannot see"
              Expect.isTrue (infoAt "cTimedDst").Escapes "and so is its target"

          testCase "a post or a bridge through a target typed ISignalTarget writes a node the graph cannot name"
          <| fun () ->
              // send, sendLater and bridgeTo are given a signal nothing reads, and Relay, whose ResolvePort gives relayed's
              // port: ResolvePort is a signal's or a port's only when the target is one. sendLater's effect and
              // bridgeTo's bridge are one node for both calls, so their write's target is resolved over both.
              for write in [ "sendPost"; "sendLaterPost"; "bridgeTo" ] do
                  Expect.isTrue (writeAt write).TargetUnknown $"@{write} may write a node the graph cannot name"
                  Expect.notEqual (writeText write) "wakes nothing" $"@{write} may wake relayRead"

                  for h in hazardsOn "RVR003" write do
                      Expect.notEqual h.Verdict Verdict.Violated $"@{write}: %A{h.Verdict}"

          testCase "ports compare by reference, so comparing records of ports keeps neither"
          <| fun () ->
              // mailA = mailB: the records' generated equality compares the ports, which are nodes, by reference.
              Expect.isFalse (infoAt "mailS").Escapes "mail is not given to code the graph cannot see"

          testCase "no unit of the Ports fixture is Opaque"
          <| fun () ->
              let fallen =
                  Fixture.fragments ()
                  |> List.filter (fun f -> Path.GetFileName f.File = file && f.Opaque)
                  |> List.map (fun f -> f.StartLine)

              Expect.isEmpty fallen "every unit of Ports.fs is walked" ]
