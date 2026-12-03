module Core

// The Ranvier 0.2.7 fixture: core calls whose shape changed from 0.2.6, each written as the 0.2.6 fixture
// (tests/fixtures/Reactive) writes it where it has a counterpart, and the read-only signal new in 0.2.7.

open Ranvier
open Ranvier.Api
open Ranvier.CE

// Signal.update takes the function first (Unknowns.fs @update, Values.fs @viaUpdate and @viaNested at 0.2.6).
let upd () =
    let u = createSignal 0 // @u
    Signal.update (fun v -> v + 1) u // @update

let updPiped () =
    let p = createSignal 0 // @p
    p |> Signal.update (fun v -> v + 1) // @updatePipe

let viaUpdate () =
    let u = createSignal 0 // @updateU

    createEffect (fun () ->
        ignore u.Value
        Signal.update (fun v -> v * 2) u) // @viaUpdate

let keep (s: Signal<int>) = s

let viaNested () =
    let outer = createSignal (createSignal 0)
    Signal.update (fun v -> keep v) outer // @viaNested

// MemoTable's lookups. TryGet, MemoTable.tryGet and TryGetValue give a voption, as 0.2.6's TryGetExisting did; TryRead
// and MemoTable.tryRead give a Reading, as 0.2.6's TryGet and tryGet did (MemoTables.fs @rdTryGet, @rdFnTryGet and
// @rdExisting at 0.2.6).
let private ms = createSignal 0 // @mtS
let private mt = createMemoTable 8 (fun (k: int) -> k + ms.Value) // @mtT
let private rdGet = createEffect (fun () -> mt.Get 0 |> ignore) // @rdGet
let private rdTryGet = createEffect (fun () -> mt.TryGet 1 |> ignore) // @rdTryGet
let private rdFnTryGet = createEffect (fun () -> MemoTable.tryGet 2 mt |> ignore) // @rdFnTryGet
let private rdTryGetValue = createEffect (fun () -> mt.TryGetValue 3 |> ignore) // @rdTryGetValue
let private rdTryRead = createEffect (fun () -> mt.TryRead 4 |> ignore) // @rdTryRead
let private rdFnTryRead = createEffect (fun () -> MemoTable.tryRead 5 mt |> ignore) // @rdFnTryRead
let private rdPeek = createEffect (fun () -> mt.PeekResident 6 |> ignore) // @rdPeek

// A let! of a source whose static type is not IReactive. 0.2.7's Bind and BindReturn take any 'S :> IReactive<'K>,
// where 0.2.6's took an IReactive<'K> (Ces.fs @twoBinds, @effectWrite, @draftCe, @boundaryCe and @streamCe at 0.2.6).
let private a = createSignal 0 // @ceA
let private b = createSignal 0 // @ceB
let private coldMemo = memo { return a.Value + 1 } // @coldMemo
let private twoBinds = memo { let! x = a in let! y = b in return x + y } // @twoBinds
let private memoSource = memo { let! x = coldMemo in let! y = b in return x + y } // @memoSource
let private ew = createSignal 0 // @ceEw
let private effectWrite = effect { let! x = a in ew.Value <- x } // @effectWrite
let private draftCe = draft { let! x = a in return x } // @draftCe
let private pend = createSignal 0 // @cePend

let private boundaryCe =
    boundary { // @boundaryCe
        pending (fun _ -> pend.Value)
        let! x = a
        return x
    }

let private streamCe = stream { let! x = a in return Unchecked.defaultof<StreamSource<int>> } // @streamCe
let private asyncBound = asyncMemo { let! x = a in return x } // @asyncBound
let private rdTryAt = memo { let! r = MemoTable.tryAt 7 mt in return r } // @rdTryAt
let private rr = createSignal 0 // @ceRr
let private rowKept = System.GC.KeepAlive(row { let! x = rr in return x }) // @rowKept

// and! of a signal and a memo: 0.2.7's MergeSources over any two sources makes a MergedPair, where 0.2.6's made a
// MergedReactive (Ces.fs @andMemo at 0.2.6). Two signals still make a MergedSignals.
let private andMemo =
    memo { // @andMemo
        let! x = a
        and! y = coldMemo
        return x + y
    }

let private ew2 = createSignal 0 // @ceEw2

let private andEffect =
    effect { // @andEffect
        let! x = b
        and! y = coldMemo
        ew2.Value <- x + y // @andWrite
    }

let private rs2 = createSignal 0 // @ceRs2

let private rowPair =
    System.GC.KeepAlive(
        row { // @rowPair
            let! x = rr
            and! y = rs2
            return x + y
        }
    )

// memoTable's and! of the key and a source, either way round: 0.2.7's TablePair, 0.2.6's TableInput (MemoTables.fs
// @ceAnd and @ceAndKey at 0.2.6).
let private ka = createSignal 0 // @ceKa

let private ceAnd =
    memoTable { // @ceAnd
        maxEntries 4
        let! k = memoTable.key
        and! x = ka
        return k + x
    }

let private kc = createSignal 0 // @ceKc

let private ceAndKey =
    memoTable { // @ceAndKey
        maxEntries 4
        let! x = kc
        and! k = memoTable.key
        return k + x
    }

let internal writeKa () = ka.Value <- 1 // @ceKaWrite

// asyncMemo's header. 0.2.7 holds the policy and the comparer in an AsyncOpts: Run calls d () itself when either is
// set, and the node runs the header when neither is. The comparer is new in 0.2.7.
let private ah1 = createSignal 0 // @ceAh1
let private ah2 = createSignal 0 // @ceAh2
let private ah3 = createSignal 0 // @ceAh3

let private owningAsyncE =
    createEffect (fun () -> // @owningAsyncE
        asyncMemo { // @owningAsync
            do ignore ah1.Value
            owning
            return a.Value
        }
        |> ignore)

let private comparerAsyncE =
    createEffect (fun () -> // @comparerAsyncE
        asyncMemo { // @comparerAsync
            do ignore ah2.Value
            comparer HashIdentity.Structural
            return a.Value
        }
        |> ignore)

let private policyAsyncE =
    createEffect (fun () -> // @policyAsyncE
        asyncMemo { // @policyAsync
            do ignore ah3.Value
            policy FlightPolicy.Drop
            return a.Value
        }
        |> ignore)

// The async creators with a comparer, new in 0.2.7, and the creator with a policy, whose compute has the same shape
// at 0.2.6 and 0.2.7.
let private ac = createSignal 0 // @ceAc
let private ap = createSignal 0 // @ceAp
let private ao = createSignal 0 // @ceAo

let private asyncCmp =
    createAsyncWithComparer HashIdentity.Structural (fun _ _ -> System.Threading.Tasks.Task.FromResult ac.Value) // @asyncCmp

let private asyncPolicy =
    createAsyncWithPolicy FlightPolicy.Drop (fun _ _ -> System.Threading.Tasks.Task.FromResult ap.Value) // @asyncPolicy

let private asyncOnCmp =
    createAsyncOnWithComparer HashIdentity.Structural (fun () -> ao.Value) (fun k _ _ -> System.Threading.Tasks.Task.FromResult k) // @asyncOnCmp

// ReadOnlySignal, new in 0.2.7, is its signal.
let private rs = createSignal 0 // @roS
let private roView = rs.AsReadOnly() // @roView
let private roFn = Signal.readOnly rs // @roFn
let private roValue = createEffect (fun () -> roView.Value |> ignore) // @roValue
let private roTry = createEffect (fun () -> roView.TryValue |> ignore) // @roTry
let private roGet = createEffect (fun () -> ReadOnlySignal.get roFn |> ignore) // @roGet
let private roFnTry = createEffect (fun () -> ReadOnlySignal.tryRead roFn |> ignore) // @roFnTry
let private roPeek = createEffect (fun () -> roView.Peek |> ignore) // @roPeek
let private roFnPeek = createEffect (fun () -> ReadOnlySignal.peek roFn |> ignore) // @roFnPeek
let private roBind = memo { let! x = roView in let! y = b in return x + y } // @roBind

let private roAnd =
    memo { // @roAnd
        let! x = roView
        and! y = coldMemo
        return x + y
    }

let internal writeRo () = rs.Value <- 1 // @roWrite
