/// Written values for the extraction tests. Static analysis only: several of these effects never settle if run.
module Values

open Ranvier
open Ranvier.Api

let viaLocal () =
    let c = createSignal 0 // @localC
    createEffect (fun () ->
        let k = c.Value
        c.Value <- k * 2) // @viaLocal

let viaMatch () =
    let c = createSignal 0 // @matchC
    createEffect (fun () ->
        match c.Value with
        | n -> c.Value <- n * 3) // @viaMatch

let viaUpdate () =
    let u = createSignal 0 // @updateU
    createEffect (fun () ->
        ignore u.Value
        Signal.update u (fun v -> v * 2)) // @viaUpdate

let setTo (s: Signal<int>) n = s.Value <- n * 2 // @viaParam

let viaFloat () =
    let f = createSignal 0.0
    let g = createSignal nan
    createEffect (fun () -> if f.Value <> g.Value then f.Value <- g.Value) // @viaFloat

let settles () =
    let target = createSignal 0
    let source = createSignal 5 // @guardSource
    createEffect (fun () -> if target.Value <> source.Value then target.Value <- source.Value) // @guarded

let viaRef () =
    let c = createSignal 0
    createEffect (fun () ->
        let r = ref 0
        r.Value <- c.Value
        c.Value <- r.Value * 2 + 1) // @viaRef

let viaFresh () =
    let xs = createSignal [ 1 ]
    let out = createSignal [ 0 ]
    createEffect (fun () -> out.Value <- List.filter (fun x -> x > 0) xs.Value) // @viaFresh

let (|Big|Small|) (n: int) = if n > 10 then Big else Small

let classify (n: int) = // @classify
    match n with
    | Big -> 1
    | Small -> 0
