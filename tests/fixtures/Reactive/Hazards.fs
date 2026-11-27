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
