module Stores

// The store shapes of the Task 4 probe of "an unknown reference can only be an escaped node": in each, a node a is
// stored or passed some way and written back through what holds it. The write must name a, or a must escape.

open System.Collections.Generic
open Ranvier
open Ranvier.Api

type R = { S: Signal<int> }

type H(s: Signal<int>) =
    member _.S = s

type D = W of Signal<int>

let private a1 = createSignal 0 // @a1
let private b1 = createSignal 0
let private e1 = createEffect (fun () -> ignore a1.Value)
let internal listLoop () =
    for s in [ a1; b1 ] do s.Value <- 1 // @w1

let private a2 = createSignal 0 // @a2
let private b2 = createSignal 0
let private e2 = createEffect (fun () -> ignore a2.Value)
let internal arrayLoop () =
    for s in [| a2; b2 |] do s.Value <- 1 // @w2

let private a3 = createSignal 0 // @a3
let private b3 = createSignal 0
let private e3 = createEffect (fun () -> ignore a3.Value)
let internal arrayIndex () =
    let arr = [| a3; b3 |]
    arr.[0].Value <- 1 // @w3

let private a4 = createSignal 0 // @a4
let private e4 = createEffect (fun () -> ignore a4.Value)
let internal recordField () =
    let r = { S = a4 }
    r.S.Value <- 1 // @w4

let private a5 = createSignal 0 // @a5
let private e5 = createEffect (fun () -> ignore a5.Value)
let internal optionMatch () =
    match Some a5 with
    | Some s -> s.Value <- 1 // @w5
    | None -> ()

let private a6 = createSignal 0 // @a6
let private b6 = createSignal 0
let private e6 = createEffect (fun () -> ignore a6.Value)
let internal mutableLocal (cond: bool) =
    let mutable m = a6
    if cond then m <- b6
    m.Value <- 1 // @w6

let private a7 = createSignal 0 // @a7
let private e7 = createEffect (fun () -> ignore a7.Value)
let internal closure () =
    let f = fun () -> a7
    (f ()).Value <- 1 // @w7

let private a8 = createSignal 0 // @a8
let private e8 = createEffect (fun () -> ignore a8.Value)
let internal refCell () =
    let c = ref a8
    c.Value.Value <- 1 // @w8

let private a9 = createSignal 0 // @a9
let private e9 = createEffect (fun () -> ignore a9.Value)
let internal dictionary () =
    let d = Dictionary<int, Signal<int>>()
    d[0] <- a9
    d[0].Value <- 1 // @w9

let private a10 = createSignal 0 // @a10
let private e10 = createEffect (fun () -> ignore a10.Value)
let reset (s: Signal<int>) = s.Value <- 0 // @w10
let internal publicParameter () = reset a10

let private a11 = createSignal 0 // @a11
let private b11 = createSignal 0
let private e11 = createEffect (fun () -> ignore a11.Value)
let internal seqIter () =
    Seq.iter (fun (s: Signal<int>) -> s.Value <- 0) [ a11; b11 ] // @w11

let private a12 = createSignal 0 // @a12
let private e12 = createEffect (fun () -> ignore a12.Value)
let internal classWrapper () =
    let h = H(a12)
    h.S.Value <- 1 // @w12

let private a13 = createSignal 0 // @a13
let private b13 = createSignal 0
let private e13 = createEffect (fun () -> ignore a13.Value)
let internal tuple () =
    let t = (a13, b13)
    (fst t).Value <- 1 // @w13

let private a14 = createSignal 0 // @a14
let private e14 = createEffect (fun () -> ignore a14.Value)
let internal optionGet () =
    (Option.get (Some a14)).Value <- 1 // @w14

let private a15 = createSignal 0 // @a15
let private e15 = createEffect (fun () -> ignore a15.Value)
let internal boxed () =
    (unbox<Signal<int>> (box a15)).Value <- 1 // @w15

let private a16 = createSignal 0 // @a16
let private e16 = createEffect (fun () -> ignore a16.Value)
let internal identity () =
    (id a16).Value <- 1 // @w16

let private a17 = createSignal 0 // @a17
let private e17 = createEffect (fun () -> ignore a17.Value)
let internal union () =
    match W a17 with
    | W s -> s.Value <- 1 // @w17

let private a18 = createSignal 0 // @a18
let private e18 = createEffect (fun () -> ignore a18.Value)
let internal lazyValue () =
    let l = lazy a18
    l.Value.Value <- 1 // @w18

let private a19 = createSignal 0 // @a19
let private e19 = createEffect (fun () -> ignore a19.Value)
let internal optionMap () =
    let o = Option.map id (Some a19)
    o.Value.Value <- 1 // @w19

let private a20 = createSignal 0 // @a20
let private e20 = createEffect (fun () -> ignore a20.Value)
let internal arrayCreate () =
    let arr = Array.create 1 a20
    arr[0].Value <- 1 // @w20
