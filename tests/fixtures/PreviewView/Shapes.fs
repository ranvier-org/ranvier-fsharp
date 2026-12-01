module PreviewView.Shapes

#nowarn "44"

open Ranvier
open Ranvier.Api
open Ranvier.View
open Ranvier.View.Dsl

type CounterState = { Count: Signal<int> }

let counter: Component<unit> = // @counter
    Component.template (fun _ () -> { Count = createSignal 0 }) (span () { fun (s: CounterState) -> string s.Count.Value })

type CardProps = { Heading: string }

let card (title: string) : Component<CardProps> = // @card
    Component.template
        (fun _ (props: CardProps) -> {| Title = title + props.Heading |})
        (span () { fun (s: {| Title: string |}) -> s.Title })

type BoardProps = { Rows: int }

type Board = // @Board
    { Rows: Signal<int> }

    static member Create(_: Setup, props: BoardProps) = { Rows = createSignal props.Rows }

    static member View: TemplateView<Board> = span () { fun (b: Board) -> string b.Rows.Value }

type PanelProps = { Caption: string }

type Panel(setup: Setup, props: PanelProps) = // @Panel
    member _.Caption = props.Caption

    static member View: TemplateView<Panel> = span () { fun (p: Panel) -> p.Caption }

let private secret: Component<unit> = // @secret
    Component.template (fun _ () -> { Count = createSignal 1 }) (span () { fun (s: CounterState) -> string s.Count.Value })

let listView<'T> (heading: string) : Component<'T list> = // @listView
    Component.template (fun _ (items: 'T list) -> {| Heading = heading; Total = List.length items |}) (span () { fun (s: {| Heading: string; Total: int |}) -> s.Heading })

let sugared: Component<unit> = // @sugared
    Ranvier.View.Sugar.Builders.Component.template (fun _ () -> { Count = createSignal 2 }) (span () { fun (s: CounterState) -> string s.Count.Value })

let defined: Component<unit> = // @defined
    Template.Component.define (fun _ () -> ()) (fun t -> t.fragment [||])

let pageComponent = 3 // @plain
