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
