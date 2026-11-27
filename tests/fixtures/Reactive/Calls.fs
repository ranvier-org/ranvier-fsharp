module Calls

open Ranvier
open Ranvier.Api

let private total = createSignal 0 // @total
let private watcher = createEffect (fun () -> ignore total.Value) // @watcher
let private add n = total.Value <- total.Value + n // @add
let private readIt (s: Signal<int>) = s.Value // @readIt
let private reader = createMemo (fun _ -> readIt total) // @reader
do add 1 // @init
let private bumpOther () = total.Value <- 0 // @bumpOther
let private caller = createEffect (fun () -> bumpOther ()) // @caller
let private dead () =
    let d = createSignal 0 // @d
    d.Value <- 1 // @writeD
do dead ()
let shared = createSignal 0 // @shared
let bag = ResizeArray<Signal<int>>()
let stored () =
    let k = createSignal 0 // @k
    bag.Add k // @stored
    k.Value <- 1 // @writeK
let private iterated = createSignal 0 // @iterated
let private iterReader = createEffect (fun () -> List.iter (fun _ -> ignore iterated.Value) [ 1 ]) // @iterReader
