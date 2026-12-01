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

/// Every value kind a props file can build.
type KindsProps =
    { Count: Signal<int>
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
      Draft: Editable<string> }

let kinds: Component<KindsProps> = // @kinds
    Component.template (fun _ (props: KindsProps) -> props) (span () { fun (p: KindsProps) -> p.Label })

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
