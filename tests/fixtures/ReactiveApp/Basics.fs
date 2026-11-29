module Basics

open Ranvier
open Ranvier.Api

let counter () =
    let count = createSignal 0 // @count
    let doubled = createMemo (fun _ -> count.Value * 2) // @doubled
    let log = ResizeArray<int>()
    createEffect (fun () -> log.Add doubled.Value) |> ignore // @logEffect
    count.Value <- 1 // @write1
    batch (fun () -> count.Value <- 2) // @write2
    log

let untracked () =
    let a = createSignal 0 // @a
    let b = createSignal 0 // @b
    createEffect (fun () -> ignore (a.Value + untrack (fun () -> b.Value))) |> ignore // @readsA
    createEffectOn (fun () -> a.Value) (fun v -> ignore (v + b.Value)) |> ignore // @onA
    b.Value <- 1 // @writeB
    a.Value <- 1 // @writeA

let branches (flag: bool) =
    let s = createSignal 0 // @s
    createEffect (fun () -> if flag then ignore s.Value) |> ignore // @mayRead
    s.Value <- 1 // @writeS

let plain (x: int) = x + 1 // @plain

let twoWrites () =
    let p = createSignal 0 // @twoP
    let q = createSignal 0 // @twoQ
    createEffect (fun () -> ignore q.Value) |> ignore // @twoEffect
    p.Value <- 1; q.Value <- 2 // @twoWrites
