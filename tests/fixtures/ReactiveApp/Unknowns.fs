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
