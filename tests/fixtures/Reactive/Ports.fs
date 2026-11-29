module Ports

open System
open Ranvier
open Ranvier.Api
open Ranvier.CE

// The four posts. Each target is read by an effect of its own.
let private p1 = createSignal 0 // @pS1
let private e1 = createEffect (fun () -> ignore p1.Value) // @pE1
let private p2 = createSignal 0 // @pS2
let private port2 = p2.CreatePort()
let private e2 = createEffect (fun () -> ignore p2.Value) // @pE2
let private p3 = createSignal 0 // @pS3
let private e3 = createEffect (fun () -> ignore p3.Value) // @pE3
let private p4 = createSignal 0 // @pS4
let private port4 = Signal.createPort p4
let private e4 = createEffect (fun () -> ignore p4.Value) // @pE4

let internal posts () =
    p1.Post 1 // @post1
    port2.Post 2 // @post2
    Signal.post 3 p3 // @post3
    SignalPort.post 4 port4 // @post4

// A port is its signal: each way to get one, and each way back.
let private q = createSignal 0 // @qS
let private qPort = q.CreatePort()
let private qByFn = Signal.createPort q
let private qBack = SignalPort.signal qPort
let private qProp = qPort.Signal
let private qResolved = (q :> ISignalTarget<int>).ResolvePort()
let private qGraph = qPort.Graph
let private qRead = createEffect (fun () -> ignore qPort.Signal.Value) // @qRead

let internal identity () =
    qByFn.Post 1 // @qw1
    qBack.Value <- 2 // @qw2
    qProp.Value <- 3 // @qw3
    qResolved.Post 4 // @qw4

// A port in a record field.
type private Outlet = { Out: SignalPort<int> }

let private r = createSignal 0 // @rS
let private outlet = { Out = r.CreatePort() }
let private rRead = createEffect (fun () -> ignore r.Value) // @rRead
let internal recordPost () = outlet.Out.Post 5 // @rPost

// A post in an effect, of the signal it reads: a feedback write.
let private loop = createSignal 0 // @loopS
let private looper = createEffect (fun () -> loop.Post(loop.Value + 1)) // @loopPost

// RVR002: two unbatched posts, a write then a post, and a post then a write, that one effect reads.
let private dx = createSignal 0 // @dX
let private dy = createSignal 0 // @dY
let private dBoth = createEffect (fun () -> ignore (dx.Value + dy.Value)) // @dBoth

let internal twoPosts () =
    dx.Post 1 // @dp1
    dy.Post 2 // @dp2

let internal writeThenPost () =
    dx.Value <- 3 // @dv1
    SignalPort.post 4 (dy.CreatePort()) // @dp3

let internal postThenWrite () =
    dx.Post 5 // @dp4
    dy.Value <- 6 // @dv2

// RVR003: a post to a signal nothing reads.
let private dead = createSignal 0 // @deadS
let internal deadPost () = dead.Post 1 // @deadPost

// The four bridges, from one signal and one memo. An effect reads every target.
let private bs = createSignal 0 // @bSrc
let private bm = createMemo (fun _ -> bs.Value + 1) // @bMemo
let private bt1 = createSignal 0 // @bDst1
let private bt2 = createSignal 0 // @bDst2
let private bt3 = createSignal 0 // @bDst3
let private bt4 = createSignal 0 // @bDst4
do bindSignalTo bs bt1 // @bind1
do bindMemoTo bm bt2 // @bind2
do SignalPort.bindSignal bs (bt3.CreatePort()) // @bind3
do SignalPort.bindMemo bm (Signal.createPort bt4) // @bind4
let private bRead = createEffect (fun () -> ignore (bt1.Value + bt2.Value + bt3.Value + bt4.Value)) // @bRead

// RVR001: a bridge whose source reads its target feeds back into it; one whose source does not, does not.
let private ft = createSignal 0 // @fT
let private fm = createMemo (fun _ -> ft.Value + 1) // @fM
do bindMemoTo fm ft // @fLoop
let private gs = createSignal 0 // @gS
let private gm = createMemo (fun _ -> gs.Value + 1) // @gM
let private gt = createSignal 0 // @gT
do bindMemoTo gm gt // @gQuiet
let private gRead = createEffect (fun () -> ignore gt.Value) // @gRead

// The bridge CE: with a let!, with none, with two, with the node and comparer headers.
let private cs = createSignal 0 // @cSrc
let private cu = createSignal 0 // @cUntracked
let private ct = createSignal 0 // @cDst
do bridge ct { let! x = cs in return x + cu.Value } // @ceBound
let private c0 = createSignal 0 // @cSrc0
let private ct0 = createSignal 0 // @cDst0
do bridge ct0 { return c0.Value + 1 } // @ceCold
let private c2 = createSignal 0 // @cSrc2
let private ct2 = createSignal 0 // @cDst2

do
    bridge ct2 { // @ceTwo
        let! x = cs
        let! y = c2
        return x + y + cu.Value
    }

let private ctN = createSignal 0 // @cDstN
let private ceNode: INode = bridge (ctN.CreatePort()) { node; let! x = cs in return x } // @ceNode
let private ctC = createSignal 0 // @cDstC
do bridge ctC { comparer HashIdentity.Structural; let! x = cs in return x } // @ceCmp
let private cRead = createEffect (fun () -> ignore (ct.Value + ct0.Value + ct2.Value + ctN.Value + ctC.Value)) // @cRead

// A bridge CE that writes the signal it reads.
let private cl = createSignal 0 // @cLoopS
do bridge cl { return cl.Value + 1 } // @ceLoop

// A timing header: the CE stays Opaque.
let private cts = createSignal 0 // @cTimedSrc
let private ctt = createSignal 0 // @cTimedDst
do bridge ctt { debounce (TimeSpan.FromMilliseconds 10.0); let! x = cts in return x } // @ceTimed

// A project class may implement ISignalTarget with a ResolvePort of its own, so a target typed ISignalTarget may be a
// node the graph cannot name: Relay posts to relayed, which an effect reads, while sent, sentLater and bridged have no
// reader. sendLater's effect and bridgeTo's bridge are one node for both calls.
let private relayed = createSignal 0 // @relayedS
let private relayRead = createEffect (fun () -> ignore relayed.Value) // @relayRead

type private Relay(target: Signal<int>) =
    member val Target = target

    interface ISignalTarget<int> with
        member this.ResolvePort() = this.Target.CreatePort()

let private relay = Relay relayed
let private sent = createSignal 0 // @sentS
let private send (t: ISignalTarget<int>) = t.ResolvePort().Post 1 // @sendPost
let private sentLater = createSignal 0 // @sentLaterS
let private sendLater (t: ISignalTarget<int>) = createEffect (fun () -> t.ResolvePort().Post 2) // @sendLaterPost
let private bridged = createSignal 0 // @bridgedS
let private bridgeTo (t: ISignalTarget<int>) = bridge t { return 3 } // @bridgeTo

let internal throughTargets () =
    send sent
    send relay
    sendLater sentLater
    sendLater relay
    bridgeTo bridged
    bridgeTo relay

// Ports compare by reference: comparing two records of ports gives neither to code the graph cannot see.
type private Mailbox = { Box: SignalPort<obj> }

let private mail = createSignal (box 0) // @mailS
let private mailA = { Box = mail.CreatePort() }
let private mailB = { Box = mail.CreatePort() }
let internal sameMailbox () = mailA = mailB
