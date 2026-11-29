module MemoTables

// let rec over a table value: F# checks the recursive reference at run time (warning 40).
#nowarn "40"

open Ranvier
open Ranvier.Api
open Ranvier.CE

// The five Api creators. Each table's body reads a signal of its own; weigh and stampOf read one too.
let private s1 = createSignal 0 // @mtS1
let private t1 = createMemoTable 8 (fun (k: int) -> k + s1.Value) // @mtT1
let private s2 = createSignal 0 // @mtS2
let private t2 = createMemoTableWithComparer HashIdentity.Structural 8 (fun (k: int) -> k + s2.Value) // @mtT2
let private s3 = createSignal 0 // @mtS3
let private w3 = createSignal 1 // @mtW3

let private t3 =
    createMemoTableWeighted 100L (fun (v: int) -> int64 (v + w3.Value)) (fun (k: int) -> k + s3.Value) // @mtT3

let private s4 = createSignal 0 // @mtS4
let private p4 = createSignal 1 // @mtP4
let private t4 = createMemoTableByStamp 8 (fun (v: int) -> v % (p4.Value + 1)) (fun (k: int) -> k + s4.Value) // @mtT4
let private s5 = createSignal 0 // @mtS5

let private t5 =
    createMemoTableByStampWeighted 100L (fun (v: int) -> int64 v) (fun (v: int) -> v) (fun (k: int) -> k + s5.Value) // @mtT5

// The four MemoTable factories, with optional arguments. onCycle runs untracked.
let private s6 = createSignal 0 // @mtS6
let private t6 = MemoTable.Create(8, (fun (k: int) -> k + s6.Value)) // @mtT6
let private s7 = createSignal 0 // @mtS7
let private c7 = createSignal 0 // @mtC7

let private t7 =
    MemoTable.Create(8, (fun (k: int) -> k + s7.Value), comparer = HashIdentity.Structural, onCycle = (fun _ -> c7.Value)) // @mtT7

let private s8 = createSignal 0 // @mtS8
let private t8 = MemoTable.CreateWeighted(100L, (fun (v: int) -> int64 v), (fun (k: int) -> k + s8.Value)) // @mtT8
let private s9 = createSignal 0 // @mtS9
let private t9 = MemoTable.CreateByStamp(8, (fun (v: int) -> v), (fun (k: int) -> k + s9.Value), maxDormantNodes = 4) // @mtT9
let private s10 = createSignal 0 // @mtS10

let private t10 =
    MemoTable.CreateByStampWeighted(100L, (fun (v: int) -> int64 v), (fun (v: int) -> v), (fun (k: int) -> k + s10.Value)) // @mtT10

// Every reader of t1, and the inspections that read nothing.
let private rdGet = createEffect (fun () -> t1.Get 0 |> ignore) // @rdGet
let private rdTryGet = createEffect (fun () -> t1.TryGet 1 |> ignore) // @rdTryGet
let private rdFnGet = createEffect (fun () -> MemoTable.get 2 t1 |> ignore) // @rdFnGet
let private rdFnTryGet = createEffect (fun () -> MemoTable.tryGet 3 t1 |> ignore) // @rdFnTryGet
let private rdAt = memo { let! v = MemoTable.at 4 t1 in return v } // @rdAt
let private rdTryAt = memo { let! r = MemoTable.tryAt 5 t1 in return r } // @rdTryAt
let private rdCtor = createEffect (fun () -> (MemoTableAt(6, t1) :> IReactive<int>).ReadTracked() |> ignore) // @rdCtor

let private rdTryCtor =
    createEffect (fun () -> (MemoTableTryAt(7, t1) :> IReactive<Reading<int>>).ReadTracked() |> ignore) // @rdTryCtor

let private rdTryRead = memo { let! r = tryRead (MemoTable.at 8 t1) in return r } // @rdTryRead
let private rdExisting = createEffect (fun () -> t1.TryGetExisting 9 |> ignore) // @rdExisting
let private rdPeek = createEffect (fun () -> t1.PeekResident 0 |> ignore) // @rdPeek

let private rdQueries =
    createEffect (fun () -> // @rdQueries
        let sizes = t1.SlotCount + t1.ResidentCount + int t1.TotalWeight + int t1.MaxWeight + t1.MaxDormantNodes
        let flags = t1.ContainsKey 0 || t1.IsDisposed || t1.SlotRuns 0 > sizes
        ignore flags)

let internal manage () =
    t2.MaxWeight <- 4L
    t2.MaxDormantNodes <- 2
    t2.Evict 0 |> ignore
    MemoTable.evict 1 t2 |> ignore
    t2.Trim()
    MemoTable.trim t2
    t2.Dispose()
    MemoTable.dispose t2

// The memoTable CE. A let! of the key keeps tracking up to the next let!; a let! of the key followed by return runs the
// return untracked.
let private kb = createSignal 0 // @ceKb
let private kx = createSignal 0 // @ceKx

let private ceBind =
    memoTable { // @ceBind
        maxEntries 4
        let! k = memoTable.key
        let v = kb.Value
        let! x = kx
        return k + v + x
    }

let private kr = createSignal 0 // @ceKr
let private ceReturn = memoTable { maxEntries 4; let! k = memoTable.key in return k + kr.Value } // @ceReturn
let internal writeKr () = kr.Value <- 1 // @ceKrWrite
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
        and! (k: int) = memoTable.key
        return k + x
    }

let private cw = createSignal 1 // @ceW
let private cst = createSignal 1 // @ceSt
let private ccy = createSignal 0 // @ceCy

let private ceHeader =
    memoTable { // @ceHeader
        maxWeight 100L (fun (v: int) -> int64 (v + cw.Value))
        stamp (fun (v: int) -> v % (cst.Value + 1))
        stampComparer HashIdentity.Structural
        keyComparer HashIdentity.Structural
        maxDormant 8
        onCycle (fun _ -> ccy.Value)
        let! k = memoTable.key
        return k
    }

let internal writeCcy () = ccy.Value <- 1 // @ceCyWrite
let private ceCmp = memoTable { maxEntries 2; comparer HashIdentity.Structural; let! (k: int) = memoTable.key in return k } // @ceCmp
let private ceGraph = memoTable { maxEntries 2; graph Graph.Current; let! (k: int) = memoTable.key in return k } // @ceGraph

// Run probes the body in the caller, up to the first let!; each slot runs all of it.
let private pre = createSignal 0 // @cePre
let private post = createSignal 0 // @cePost

let private prefixE =
    createEffect (fun () -> // @prefixE
        memoTable { // @prefixTable
            maxEntries 2
            let p = pre.Value
            let! k = memoTable.key
            let q = post.Value
            let! x = kx
            return k + p + q + x
        }
        |> ignore)

// A structural member before the key: the probe builds the for loop as a thunk, and each slot runs it.
let private tf = createSignal 0 // @ceTf

let private forE =
    createEffect (fun () -> // @forE
        memoTable { // @forTable
            maxEntries 2

            for _ in [ 1; 2 ] do
                ignore tf.Value

            let! (k: int) = memoTable.key
            return k
        }
        |> ignore)

// A table in a record field, and one passed to a function.
type private Tables = { Main: MemoTable<int, int> }

let private rs = createSignal 0 // @mtRs
let private holder = { Main = createMemoTable 4 (fun (k: int) -> k + rs.Value) } // @mtRec
let private recReader = createEffect (fun () -> holder.Main.Get 0 |> ignore) // @mtRecRead
let private viaParam (t: MemoTable<int, int>) = t.Get 0
let private paramReader = createEffect (fun () -> viaParam t6 |> ignore) // @mtParamRead

// A table that reads itself, through let rec, with onCycle: at module level and in a function.
let private fseed = createSignal 1 // @mtFseed

let rec private fib: MemoTable<int, int> =
    memoTable { // @mtFib
        maxEntries 16
        onCycle (fun _ -> 0)
        let! k = memoTable.key
        let prev = if k < 2 then k else fib.Get(k - 1) + fib.Get(k - 2) // @mtFibSelf
        let! seed = fseed
        return prev + seed
    }

let private fibOut = createSignal 0 // @mtFibOut
let private fibE = createEffect (fun () -> fibOut.Value <- fib.Get 10) // @mtFibWrite
let private lseed = createSignal 1 // @mtLseed

let internal localFib () =
    let rec table: MemoTable<int, int> =
        memoTable { // @mtLocalFib
            maxEntries 16
            onCycle (fun _ -> 0)
            let! k = memoTable.key
            let prev = if k < 2 then k else table.Get(k - 1) + table.Get(k - 2) // @mtLocalSelf
            let! seed = lseed
            return prev + seed
        }

    table

// A table whose body reads itself and writes a node nothing reads: with its read of itself resolved, the write feeds
// nothing back into it.
let private flog = createSignal 0 // @mtFlog

let rec private logged: MemoTable<int, int> =
    createMemoTable 8 (fun (k: int) -> // @mtLogged
        flog.Value <- k // @mtLogWrite
        if k = 0 then 0 else logged.Get(k - 1))

// A let rec over a value that is no table: an effect node that disposes itself.
let private stop = createSignal false // @mtStop

let internal selfStopping () =
    let rec node: INode =
        createEffectNode (fun () -> // @mtSelfStop
            if stop.Value then (node :?> System.IDisposable).Dispose())

    ()

// A table that reads another table.
let private outer = createMemoTable 4 (fun (k: int) -> t1.Get k * 2) // @mtOuter

// The lenses: a write to a signal a table's body reads, and an effect that reads the table.
let private hs = createSignal 0 // @mtHs
let private ht = createMemoTable 4 (fun (k: int) -> k + hs.Value) // @mtHt
let private he = createEffect (fun () -> ht.Get 0 |> ignore) // @mtHe
let internal hintWrite () = hs.Value <- 1 // @mtHintWrite

// RVR001: a feedback write through a table, through a memo, and a write the loop does not read.
let private ls = createSignal 0 // @mtLs
let private lt = createMemoTable 4 (fun (k: int) -> k + ls.Value) // @mtLt
let private lf = createEffect (fun () -> ignore (lt.Get 0); ls.Value <- ls.Peek + 1) // @mtLoopWrite
let private ms = createSignal 0 // @mtMs
let private mm = createMemo (fun _ -> ms.Value) // @mtMm
let private mf = createEffect (fun () -> ignore mm.Value; ms.Value <- ms.Peek + 1) // @mtMemoLoopWrite
let private qs = createSignal 0 // @mtQs
let private qo = createSignal 0 // @mtQo
let private qt = createMemoTable 4 (fun (k: int) -> k + qs.Value) // @mtQt
let private qf = createEffect (fun () -> qo.Value <- qt.Get 0) // @mtQuietWrite
let private ps = createSignal 0 // @mtPs
let private pt = createMemoTable 4 (fun (k: int) -> k + ps.Value) // @mtPt
let private pf = createEffect (fun () -> ignore (pt.Get 0); ps.Value <- 3) // @mtSettleWrite

// RVR001: an effect writes, from the table's counts, the signal the table reads. A count comes from the table.
let private sr = createSignal 0 // @mtSr
let private srt = createMemoTable 4 (fun (k: int) -> k + sr.Value) // @mtSrt
let private srf = createEffect (fun () -> ignore (srt.Get 0); sr.Value <- srt.SlotRuns 0) // @mtRunsWrite
let private qv = createSignal 0 // @mtQv

let private qvE =
    createEffect (fun () -> // @mtQueryEffect
        qv.Value <- (if MemoTable.evict 1 srt then 1 else 0) + ValueOption.defaultValue 0 (srt.PeekResident 0) + srt.ResidentCount) // @mtQueryWrite

// RVR002: an unbatched pair of which only one write reaches the table's effect, since onCycle reads the other.
let private oa = createSignal 0 // @mtOa
let private ob = createSignal 0 // @mtOb
let private ot = MemoTable.Create(4, (fun (k: int) -> k + oa.Value), onCycle = (fun _ -> ob.Value)) // @mtOt
let private oe = createEffect (fun () -> ot.Get 0 |> ignore) // @mtOe

let internal oneReaches () =
    oa.Value <- 1 // @mtOw1
    ob.Value <- 2 // @mtOw2

// RVR002: two unbatched writes whose effect reads them through a table, and the same writes batched.
let private da = createSignal 0 // @mtDa
let private db = createSignal 0 // @mtDb
let private dt = createMemoTable 4 (fun (k: int) -> k + da.Value + db.Value) // @mtDt
let private de = createEffect (fun () -> dt.Get 0 |> ignore) // @mtDe

let internal twoTableWrites () =
    da.Value <- 1 // @mtDw1
    db.Value <- 2 // @mtDw2

let internal batchedTableWrites () =
    batch (fun () ->
        da.Value <- 3 // @mtBw1
        db.Value <- 4) // @mtBw2

// RVR003: writes to signals that only a table reads, tracked or not.
let internal writeS1 () = s1.Value <- 1 // @mtS1Write
let internal writeW3 () = w3.Value <- 2 // @mtW3Write
let internal writeKb () = kb.Value <- 1 // @ceKbWrite
let internal writeC7 () = c7.Value <- 1 // @mtC7Write

// A table nobody reads, and a memo nobody reads.
let private us = createSignal 0 // @mtUs
let private unread = createMemoTable 4 (fun (k: int) -> k + us.Value) // @mtUnread
let internal writeUs () = us.Value <- 1 // @mtUsWrite
let private ums = createSignal 0 // @mtUms
let private unreadMemo = createMemo (fun _ -> ums.Value) // @mtUnreadMemo
let internal writeUms () = ums.Value <- 1 // @mtUmsWrite
