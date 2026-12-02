module PreviewView.Keys

open Ranvier
open Ranvier.Api
open Ranvier.View
open Ranvier.View.Dsl

type CounterState = { Count: Signal<int> }

let private view = span () { fun (s: CounterState) -> string s.Count.Value }

// A type beside a module of its name: the module compiles as CounterModule.
type Counter = { Seed: int }

module Counter =
    let shared: Component<unit> = // @shared
        Component.template (fun _ () -> { Count = createSignal 0 }) view

module Outer =
    module Inner =
        let deep: Component<unit> = // @deep
            Component.template (fun _ () -> { Count = createSignal 0 }) view

[<CompiledName("Renamed")>]
let original: Component<unit> = // @original
    Component.template (fun _ () -> { Count = createSignal 0 }) view

let make () : Component<unit> = // @make
    Component.template (fun _ () -> { Count = createSignal 0 }) view
