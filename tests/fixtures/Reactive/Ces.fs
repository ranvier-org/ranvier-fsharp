module Ces

open Ranvier
open Ranvier.CE

let private a = createSignal 0 // @ceA
let private b = createSignal 0 // @ceB
let private watch = createEffect (fun () -> a.Value + b.Value |> ignore) // @ceWatch

let internal batchedWrites () =
    batched {
        a.Value <- 1 // @ceBw1
        b.Value <- 2 // @ceBw2
    }

let private peekE = createEffect (fun () -> untracked { return a.Value } |> ignore) // @ceUntracked
let private rootE = createEffect (fun () -> createRoot (fun _ -> b.Value) |> ignore) // @rootRead
let private rootCeE = createEffect (fun () -> root { return a.Value } |> ignore) // @rootCe
let private cleanupE = createEffect (fun () -> cleanup { b.Value |> ignore }) // @ceCleanup
let private seqE = createEffect (fun () -> seq { yield a.Value } |> Seq.iter ignore) // @ceSeq
let private taskE = createEffect (fun () -> (task { return b.Value }).Result |> ignore) // @ceTask

type internal OnceBuilder() =
    member _.Zero() = ()
    member _.Delay(f: unit -> unit) = f
    member _.Run(f: unit -> unit) = f ()

let internal once = OnceBuilder()
let private onceE = createEffect (fun () -> once { a.Value |> ignore }) // @ceOnce
let private dispatchE = createEffect (fun () -> dispatch Graph.Current { b.Value |> ignore }) // @ceDispatch
let private edited = createEditable (fun _ -> a.Value) // @ceEditable
let private isEditedR = Editable.isEdited edited
let private structE = createEffect (fun () -> (isEditedR :> IReactive<bool>).ReadTracked() |> ignore) // @ceStruct

// Builder members that run their lambdas now, inside root, whose body runs in the effect's tracking: Combine's second
// part, a while guard, a try body, a finally, a use body and a bind on root.owner run on every run; a loop body and a
// handler on some. Task 3c builds on these.
let private c = createSignal 0 // @ceC
let private d = createSignal 0 // @ceD
let private items = [ 1; 2 ]
let private resource = new System.IO.MemoryStream()
let private ownerOf (_: Owner) = 0

let private combineE =
    createEffect (fun () -> // @combineE
        root {
            for _ in items do
                d.Value |> ignore

            return c.Value
        }
        |> ignore)

let private whileE = createEffect (fun () -> root { while c.Value < 0 do ignore d.Value } |> ignore) // @whileE

let private tryWithE =
    createEffect (fun () -> root { try ignore c.Value with _ -> ignore d.Value } |> ignore) // @tryWithE

let private tryFinallyE =
    createEffect (fun () -> root { try ignore c.Value finally ignore d.Value } |> ignore) // @tryFinallyE

let private usingE = createEffect (fun () -> root { use r = resource in return c.Value } |> ignore) // @usingE

let private ownerE =
    createEffect (fun () -> root { let! o = root.owner in return ownerOf o + c.Value } |> ignore) // @ownerE

let private graphE = createEffect (fun () -> Graph.Current { return c.Value } |> ignore) // @graphE

// Task 3c: the node CEs. A case whose test reads a signal's readers or flags has a signal of its own.
let private pre = createSignal 0 // @cePre
let private nb = createSignal 0 // @ceNb
let private ew = createSignal 0 // @ceEw
let private deb = createSignal 0 // @ceDeb
let private sg = createSignal 0 // @ceSg
let private rr = createSignal 0 // @ceRr
let private pend = createSignal 0 // @cePend
let private q = createSignal 0 // @ceQ

let private coldMemo = memo { return a.Value + 1 } // @coldMemo
let private boundMemo = memo { let! x = a in return x + b.Value } // @boundMemo
let private twoBinds = memo { let! x = a in let! y = b in return x + y } // @twoBinds

let private prefixE =
    createEffect (fun () -> // @prefixE
        memo { let p = pre.Value in let! x = a in return x + p } |> ignore) // @prefixMemo

// Combine leaves the step's phase open, so Run is the cold one although a let! follows the for loop.
let private comboE =
    createEffect (fun () -> // @comboE
        memo { // @comboMemo
            for _ in items do
                ()

            let p = q.Value
            let! x = a
            return x + p
        }
        |> ignore)

let private nestedMemo =
    memo { // @nestedMemo
        let! x = a

        if x > 0 then
            let! y = nb
            return x + y
        else
            return 0
    }

let private andMemo =
    memo { // @andMemo
        let! x = a
        and! y = b
        return x + y
    }

let private prevMemo = memo { let! p = memo.previousOr 0 in let! x = a in return x + p } // @prevMemo
let private effectWrite = effect { let! x = a in ew.Value <- x } // @effectWrite
let private asyncMemoA = asyncMemo { return a.Value } // @asyncMemo

let private debounceE =
    createEffect (fun () -> // @debounceE
        memo { // @debounceMemo
            debounce (System.TimeSpan.FromMilliseconds 10.0)
            let! x = a
            return x + deb.Value
        }
        |> ignore)

let private comparedMemo = memo { let! x = withComparer HashIdentity.Structural a in return x } // @comparedMemo

let private signalE =
    createEffect (fun () -> // @signalE
        signal { return sg.Value } |> ignore) // @signalCe

let private rowKept = System.GC.KeepAlive(row { let! x = rr in return x }) // @rowKept

// One CE of each other node builder, for the kind each makes.
let private editableCe = editable { return a.Value } // @editableCe
let private draftCe = draft { let! x = a in return x } // @draftCe

let private boundaryCe =
    boundary { // @boundaryCe
        pending (fun _ -> pend.Value)
        let! x = a
        return x
    }

let private tailMemo = memo { return! coldMemo } // @tailMemo

let private streamCe = stream { let! x = a in return Unchecked.defaultof<StreamSource<int>> } // @streamCe

// Builder members called by hand, outside a CE's Run(Delay ...): at module level, and in an effect.
let private handRun = memo.Run(memo.Delay(fun () -> memo.Return(a.Value + 2))) // @handRun
let private hb = createSignal 0 // @ceHb
let private handE = createEffect (fun () -> memo.Run(memo.Delay(fun () -> memo.Return(hb.Value))) |> ignore) // @handE

// A timer-gated source, and a key comparer made outside the CE that binds it.
let private debouncedMemo = memo { let! x = debounced (System.TimeSpan.FromMilliseconds 10.0) a in return x } // @debSrc
let private outsideComparer = withComparer HashIdentity.Structural a
let private outsideMemo = memo { let! x = outsideComparer in return x } // @outsideMemo

// Fix round 1. A comparer's argument runs once, at Run, in the caller: Run calls d () there for a header with one.
let private strict = createSignal false // @ceStrict

let private comparerE =
    createEffect (fun () -> // @comparerE
        memo { // @comparerMemo
            comparer (if strict.Value then HashIdentity.Structural else HashIdentity.Structural)
            return a.Value
        }
        |> ignore)

// A timing header built on the builder value: the Run's delayed type carries the timer.
let private timing = memo.Debounce(memo.Yield(), System.TimeSpan.FromMilliseconds 10.0)
let private timedMemo = memo { for () in timing do let! x = a in return x } // @timedMemo

// asyncMemo: what follows a part that awaited runs in the await's continuation.
let private aw = createSignal 0 // @ceAw
let private ab = createSignal 0 // @ceAb

let private awaitMemo =
    asyncMemo { // @awaitMemo
        if a.Value > 0 then
            do! System.Threading.Tasks.Task.CompletedTask

        aw.Value <- 1 // @awaitWrite
        return 0
    }

let private awaitBind =
    asyncMemo { // @awaitBind
        if a.Value > 0 then
            do! System.Threading.Tasks.Task.CompletedTask

        let! x = ab
        aw.Value <- x // @awaitBindWrite
        return x
    }

// Fix round 2. A statement before the first custom operation is part of the header. A Run without arguments in its
// header (owning, node) hands the node fun () -> (d ()).Body(): the node runs the header on each evaluation.
let private hd1 = createSignal 0 // @ceHd1
let private hd2 = createSignal 0 // @ceHd2
let private hd3 = createSignal 0 // @ceHd3

let private owningE =
    createEffect (fun () -> // @owningE
        memo { // @owningMemo
            do ignore hd1.Value
            owning
            return a.Value
        }
        |> ignore)

let private nodeE =
    createEffect (fun () -> // @nodeE
        effect { // @nodeEffect
            do ignore hd2.Value
            node
            ignore a.Value
        }
        |> ignore)

let private boundHeaderE =
    createEffect (fun () -> // @boundHeaderE
        memo { // @boundHeaderMemo
            do ignore hd3.Value
            owning
            let! x = a
            return x
        }
        |> ignore)

// Task 4: the lens shapes. An effect behind an async value, an effect behind an editable, a memo downstream of an
// editable.
let private qa = createSignal 0 // @lqa
let private qb = createSignal 0 // @lqb

let private qAsync =
    createAsyncOn (fun () -> qa.Value) (fun k _ _ -> System.Threading.Tasks.Task.FromResult k) // @lqAsync

let private qAsyncE = createEffect (fun () -> qAsync.Value |> ignore) // @lqAsyncE
let private qe = createEditable (fun _ -> qb.Value) // @lqe
let private qeE = createEffect (fun () -> qe.Value |> ignore) // @lqeE
let private qm = createMemo (fun _ -> qe.Value * 2) // @lqm
let internal writeBehindAsync () = batch (fun () -> qa.Value <- 1) // @lqWriteA
let internal writeBehindEditable () = batch (fun () -> qb.Value <- 1) // @lqWriteE
let internal edit () = qe.Value <- 5 // @lqEdit
