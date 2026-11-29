module Unknowns

open Ranvier
open Ranvier.Api

let inline get x = (^a: (member Value: 'b) x)

let viaTrait () =
    let t = createSignal 0 // @t
    createEffect (fun () -> ignore (get t)) |> ignore // @traitRead
    t.Value <- 1 // @writeT

let viaOpaque (sink: obj -> unit) =
    let o = createSignal 0 // @o
    sink (box o) // @escape
    o.Value <- 1 // @writeO

let bump () =
    let c = createSignal 0 // @c
    c.Value <- c.Value + 1 // @inc

let upd () =
    let u = createSignal 0 // @u
    Signal.update u (fun v -> v + 1) // @update

// A Ranvier member the model does not list (a selector's Get), called in a tracked body and in an untracked one.
let private picked = createSignal 0 // @picked
let private selector = createSelector (fun () -> picked.Value) // @selector
let private selectorRead = createEffect (fun () -> selector.Get 1 |> ignore) // @selectorRead
let private selectorUntracked = createEffect (fun () -> untrack (fun () -> selector.Get 2) |> ignore) // @selectorUntracked

// The same member in a lambda handed, from an untracked body, to a function that runs it in an effect of its own.
let private spawn (f: unit -> bool) = createEffect (fun () -> f () |> ignore) // @spawned
let private host = createEffect (fun () -> untrack (fun () -> spawn (fun () -> selector.Get 3)) |> ignore) // @spawnHost

// A Ranvier constructor the model does not list, called in a tracked body.
let private ctorE = createEffect (fun () -> CycleDetectedException(box 0) |> ignore) // @ctorE
