module Hazards

open Ranvier
open Ranvier.Api

let private loop = createSignal 0 // @loop
let private looper = createEffect (fun () -> loop.Value <- loop.Value + 1) // @looper
let private target = createSignal 0 // @target
let private source = createSignal 5 // @source
let private settler = createEffect (fun () -> if target.Value <> source.Value then target.Value <- source.Value) // @settler
let private x = createSignal 0 // @x
let private y = createSignal 0 // @y
let private both = createEffect (fun () -> ignore (x.Value + y.Value)) // @both
let internal twoWrites () =
    x.Value <- 1 // @w1
    y.Value <- 2 // @w2
let internal batched () =
    batch (fun () ->
        x.Value <- 1 // @bw1
        y.Value <- 2) // @bw2
let private orphan = createSignal 0 // @orphan
do orphan.Value <- 3 // @deadWrite

// A public function: its callers are unseen, so two writes in it may run unbatched or batched.
let publicWrites () =
    x.Value <- 3 // @pw1
    y.Value <- 4 // @pw2

// Two writes to the node the effect reads: each is Computed([], false), yet together they never settle.
let private twice = createSignal 0 // @twice
let private twicer =
    createEffect (fun () ->
        ignore twice.Value
        twice.Value <- 1 // @tw1
        twice.Value <- 2) // @tw2

// Two writes whose only path to the effect passes an async value, which may merge them into one re-run.
let private ap = createSignal 0 // @ap
let private aq = createSignal 0 // @aq
let private asyncSum =
    createAsyncOn (fun () -> ap.Value + aq.Value) (fun k _ _ -> System.Threading.Tasks.Task.FromResult k) // @asyncSum
let private asyncSeen = createEffect (fun () -> asyncSum.Value |> ignore) // @asyncSeen
let internal asyncWrites () =
    ap.Value <- 1 // @aw1
    aq.Value <- 2 // @aw2

// Fix round 1. One write site reached through two calls in one run: it writes the node twice.
let private cn = createSignal 0 // @cn
let private ca = createSignal 1 // @ca
let private cb = createSignal 2 // @cb
let private copy (s: Signal<int>) = cn.Value <- s.Value // @copyWrite
let private copier =
    createEffect (fun () ->
        ignore cn.Value
        copy ca
        copy cb)

// Two effects that write the node each other reads.
let private fn = createSignal 0 // @fn
let private fc =
    createEffect (fun () ->
        ignore fn.Value
        fn.Value <- 2) // @fcWrite
let private fe = createEffect (fun () -> if fn.Value = 2 then fn.Value <- 3) // @feWrite

// One effect site created twice: two instances write the node.
let private mn = createSignal 0 // @mn
let private ma = createSignal 1 // @ma
let private mb = createSignal 2 // @mb
let private mk (s: Signal<int>) =
    createEffect (fun () -> if mn.Value <> s.Value then mn.Value <- s.Value) // @mkWrite
let private mkA = mk ma
let private mkB = mk mb

// A closure that writes the node by name, run from the effect.
let private un = createSignal 0 // @un
let private cbs = ResizeArray<unit -> unit>()
do cbs.Add(fun () -> un.Value <- 9) // @cbWrite
let private runner =
    createEffect (fun () ->
        ignore un.Value
        un.Value <- 1 // @runnerWrite
        for f in cbs do
            f ())

// H3: a write whose target is a parameter of a public function, and a helper called with two nodes.
let private lone = createSignal 0 // @lone
let reset (s: Signal<int>) = s.Value <- 0 // @resetWrite
do reset lone
let private lone2 = createSignal 0 // @lone2
let private helper (s: Signal<int>) = s.Value <- 5 // @helperWrite
do helper lone2
do helper x

// H2: the effect that reads both nodes is created after the writes, so it runs once.
let private lw = createSignal 0 // @lw
let private lh = createSignal 0 // @lh
let internal lateEffect () =
    lw.Value <- 1 // @lateW1
    lh.Value <- 2 // @lateW2
    createEffect (fun () -> ignore (lw.Value + lh.Value)) |> ignore

// H1: a memo writes the node it reads, and nothing pulls the memo.
let private mm = createSignal 0 // @mm
let private memoSelf =
    createMemo (fun _ ->
        mm.Value <- mm.Value + 1 // @memoWrite
        mm.Value)

// Fix round 2. A closure that batches its write: its context is InBatch, yet it runs where the graph cannot see.
let private bn = createSignal 0 // @bn
let private bcbs = ResizeArray<unit -> unit>()
do bcbs.Add(fun () -> batch (fun () -> bn.Value <- 9)) // @bcbWrite
let private batchRunner =
    createEffect (fun () ->
        ignore bn.Value
        bn.Value <- 1 // @batchRunnerWrite
        for f in bcbs do
            f ())

// A public function whose body batches its write to a node an effect reads and writes.
let private pn = createSignal 0 // @pn
let publicBatched () = batch (fun () -> pn.Value <- 9) // @pbWrite
let private pubRunner =
    createEffect (fun () ->
        ignore pn.Value
        pn.Value <- 1) // @pubRunnerWrite

// A third effect reads a node that an unseen closure writes, and writes the node the loop reads.
let private tn = createSignal 0 // @tn
let private tu = createSignal 0 // @tu
let private tcbs = ResizeArray<unit -> unit>()
do tcbs.Add(fun () -> batch (fun () -> tu.Value <- 1)) // @tcbWrite
let private tc =
    createEffect (fun () ->
        ignore tn.Value
        tn.Value <- 1 // @tcWrite
        for f in tcbs do
            f ())
let private td = createEffect (fun () -> if tu.Value = 1 then tn.Value <- 2) // @tdWrite

// H2: the entry point writes both nodes, then calls the function that creates the effect reading them: the effect does
// not exist when the writes run, so it runs once.
let private width = createSignal 0 // @width
let private height = createSignal 0 // @height
let internal loadConfig () =
    width.Value <- 800 // @cfgW1
    height.Value <- 600 // @cfgW2
let internal startUi () =
    createEffect (fun () -> ignore (width.Value + height.Value)) |> ignore // @uiEffect

// H1: the effect writes the node before it reads it, and nothing else wakes it: its first run leaves no edge for the
// write to wake, so it runs once.
let private wf = createSignal 0 // @wf
let private writeFirst =
    createEffect (fun () ->
        wf.Value <- wf.Peek + 1 // @wfWrite
        ignore wf.Value)

// H1: the same, with another node that wakes the effect: from its second run on the write wakes it again.
let private wg = createSignal 0 // @wg
let private wake = createSignal 0 // @wake
let private writeFirstWoken =
    createEffect (fun () ->
        ignore wake.Value
        wg.Value <- wg.Peek + 1 // @wgWrite
        ignore wg.Value)

// A known gap (pending test): vc's written value reads vr, which vd writes; vd is woken by vu, which a closure vc runs
// writes from code the graph cannot see. vr is in neither the loop's region nor the nodes unseen code writes.
let private vn = createSignal 0 // @vn
let private vr = createSignal 0 // @vr
let private vu = createSignal 0 // @vu
let private vcbs = ResizeArray<unit -> unit>()
do vcbs.Add(fun () -> vu.Value <- 1) // @vcbWrite
let private vc =
    createEffect (fun () ->
        ignore vn.Value
        vn.Value <- vr.Value // @vcWrite
        for f in vcbs do
            f ())
let private vd = createEffect (fun () -> if vu.Value = 1 then vr.Value <- 2) // @vdWrite

// H1: the effect reads mp only through a memo, after writing mp, and nothing else wakes it. The memo is not another
// waker: the change of mp reaches it. The first run leaves no edge for the write to wake, so it runs once.
let private mp = createSignal 0 // @mp
let private mpDouble = createMemo (fun _ -> mp.Value * 2) // @mpDouble
let private writeFirstViaMemo =
    createEffect (fun () ->
        mp.Value <- mp.Peek + 1 // @mpWrite
        ignore mpDouble.Value)

// H1: the effect reads the memo before the write, so the run already depends on mq through it when it writes mq.
let private mq = createSignal 0 // @mq
let private mqDouble = createMemo (fun _ -> mq.Value * 2) // @mqDouble
let private readMemoFirst =
    createEffect (fun () ->
        ignore mqDouble.Value
        mq.Value <- mq.Peek + 1) // @mqWrite

// H1: wg's shape with a waker that a write targets: from the effect's second run on, the write wakes it again.
let private wh = createSignal 0 // @wh
let private poke = createSignal 0 // @poke
let private writeFirstPoked =
    createEffect (fun () ->
        ignore poke.Value
        wh.Value <- wh.Peek + 1 // @whWrite
        ignore wh.Value)
let internal pokeIt () = poke.Value <- 1 // @pokeWrite

// H1: the same with a waker that escapes, which code the graph cannot see may write.
let private wj = createSignal 0 // @wj
let private shared = createSignal 0 // @shared
do System.Console.WriteLine(box shared) // @sharedEscape
let private writeFirstShared =
    createEffect (fun () ->
        ignore shared.Value
        wj.Value <- wj.Peek + 1 // @wjWrite
        ignore wj.Value)

// H1: the only write of the other node the effect reads is the effect's own, on some runs. A first run that skips it
// leaves nothing to wake the effect, which runs once.
let private wk = createSignal 0 // @wk
let private selfGate = createSignal 0 // @selfGate
let private writeFirstSelfGated =
    createEffect (fun () ->
        if selfGate.Value > 0 then selfGate.Value <- 0
        wk.Value <- wk.Peek + 1 // @wkWrite
        ignore wk.Value)

// H1: the other node the effect reads escapes, but it is a memo that reads nothing. Code the graph cannot see may read
// it, but not write it, so it never changes, and the effect runs once.
let private wl = createSignal 0 // @wl
let private fixedMemo = createMemo (fun _ -> 7) // @fixedMemo
do System.Console.WriteLine(box fixedMemo) // @fixedEscape
let private writeFirstFixed =
    createEffect (fun () ->
        ignore fixedMemo.Value
        wl.Value <- wl.Peek + 1 // @wlWrite
        ignore wl.Value)
