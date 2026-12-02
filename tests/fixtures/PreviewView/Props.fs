module PreviewView.Props

open Ranvier
open Ranvier.Api
open Ranvier.View
open Ranvier.View.Dsl

type Mode =
    | Compact
    | Full

type Shape =
    | Circle of radius: float
    | Rect of width: float * height: float

/// Node recurses; Branch doesn't, since its children start as an empty list, so Branch is the starting case.
type Tree =
    | Node of left: Tree * right: Tree
    | Branch of children: Tree list
    | Leaf of value: int

type Level =
    | Low = 0
    | High = 1

type Inner = { Caption: string; Size: int }

/// A case whose first field is a callback: the callback must end before the next field.
type Action =
    | Idle
    | Pressed of onPress: (unit -> unit) * label: string

type Pressing = Pressing of onPress: (unit -> unit) * label: string

/// A record whose zero value is written on one line, with a callback first in the record, a tuple and a union case.
type Handler =
    { OnFire: unit -> unit
      Name: string
      Hooks: (unit -> unit) * int
      Press: Pressing }

/// Every value kind a props file can build.
type KindsProps =
    { Count: Signal<int>
      ``type``: string
      Label: string
      Number: int
      Ratio: float
      Price: decimal
      Enabled: bool
      Initial: char
      Inner: Inner
      Mode: Mode
      Shape: Shape
      Tree: Tree
      Level: Level
      Limit: int option
      Tags: string list
      Scores: int[]
      Corner: int * int
      Picked: Signal<Mode>
      OnClick: unit -> unit
      OnPick: int -> string -> unit
      Format: int -> string
      Action: Action
      Hook: (unit -> unit) * int
      Handler: Signal<Handler>
      Draft: Editable<string> }

let kinds: Component<KindsProps> = // @kinds
    Component.template (fun _ (props: KindsProps) -> props) (span () { fun (p: KindsProps) -> p.Label })

/// A function whose tupled argument starts with a callback.
let pressable (onPress: unit -> unit, label: string) : Component<unit> = // @pressable
    Component.template (fun _ () -> {| Label = label; Press = onPress |}) (span () { fun (s: {| Label: string; Press: unit -> unit |}) -> s.Label })

/// Props that are not a record: a string, and a tuple.
let titled: Component<string> = // @titled
    Component.template (fun _ (title: string) -> {| Title = title |}) (span () { fun (s: {| Title: string |}) -> s.Title })

let pair: Component<int * string> = // @pair
    Component.template (fun _ (n: int, text: string) -> {| Text = text + string n |}) (span () { fun (s: {| Text: string |}) -> s.Text })

/// Generic props at a concrete type.
type Labelled<'T> = { Content: 'T; Note: string }

let labelled: Component<Labelled<int>> = // @labelled
    Component.template (fun _ (props: Labelled<int>) -> props) (span () { fun (p: Labelled<int>) -> p.Note })

type MeterProps = { Start: int }

/// A private type of the ofMembers shape, which the props file builds through Reflected.ofMembers.
type private Meter = // @Meter
    { Level: Signal<int> }

    static member Create(_: Setup, props: MeterProps) = { Level = createSignal props.Start }

    static member View: TemplateView<Meter> = span () { fun (m: Meter) -> string m.Level.Value }

type IEngine =
    abstract Run: unit -> unit

type Clock() =
    member _.Now = 0

/// The kinds a props file can't build: an interface, a class and an open type parameter.
type OpaqueProps<'T> =
    { Engine: IEngine
      Clock: Clock
      Item: 'T
      Size: int }

let opaque<'T> () : Component<OpaqueProps<'T>> = // @opaque
    Component.template (fun _ (props: OpaqueProps<'T>) -> props) (span () { fun (p: OpaqueProps<'T>) -> string p.Size })

type private Tone =
    | Soft
    | Loud of level: int

type private Note = { Text: string; Pinned: bool }

type private HiddenProps =
    { Tone: Tone
      Note: Note
      Hits: Signal<int>
      OnTap: unit -> unit
      Measure: string -> int }

let private hidden: Component<HiddenProps> = // @hidden
    Component.template (fun _ (props: HiddenProps) -> props) (span () { fun (p: HiddenProps) -> p.Note.Text })

let sheet = "body { margin: 0 }"

let theme () = ".card { color: red }"

let private quiet () = ".quiet { opacity: 0.5 }"

let notCss = 3
