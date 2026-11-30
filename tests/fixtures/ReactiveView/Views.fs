module Views

open Ranvier
open Ranvier.Api
open Ranvier.View
open Ranvier.View.Dsl
open Ranvier.Css
open Ranvier.Css.View

type Props = { Start: Signal<int> }
type Item = { Name: string }

type State =
    { Count: Signal<int> // @fCount
      Label: Signal<string>
      Shown: Signal<bool>
      Hidden: Signal<bool> // @fHidden
      Spare: Signal<int> // @fSpare
      Hooked: Signal<int>
      Styled: Signal<bool>
      Items: Signal<Item[]>
      Tint: Signal<string> }

type Other = { Z: Signal<int> }
type Props2 = { Seed: Signal<int> }

let private setup (_: Setup) (props: Props) : State =
    props.Start.Value <- 2 // @startWrite
    { Count = createSignal 0 // @vcount
      Label = createSignal "" // @vlabel
      Shown = createSignal true // @vshown
      Hidden = createSignal false // @vhidden
      Spare = createSignal 0 // @vspare
      Hooked = createSignal 0 // @vhooked
      Styled = createSignal false // @vstyled
      Items = createSignal [||] // @vitems
      Tint = createSignal "" } // @vtint

let private bump (s: State) =
    s.Count.Value <- s.Count.Value + 1 // @vbump
    s.Label.Value <- string s.Count.Peek // @vlabelw

let private spareWrite (s: State) = s.Spare.Value <- 1 // @vspareWrite
let private hookedWrite (s: State) = s.Hooked.Value <- 1 // @vhookedWrite
let private helper (f: State -> bool) = button.disabled f

let private row: Component<unit -> Item> =
    Component.template (fun _ cur -> cur) (span () { fun (cur: unit -> Item) -> (cur ()).Name }) // @rowBind

let private bar: TemplateView<State> =
    div () {
        span () { fun (s: State) -> string s.Count.Value } // @bText

        button (button.onClick (fun (s: State) _ -> bump s; spareWrite s; hookedWrite s)) { // @bClick
            fun (s: State) -> s.Label.Value // @bLabel
        }

        button (button.disabled (fun (s: State) -> s.Hidden.Value)) { "x" } // @bAttr
        show (fun (s: State) -> s.Shown.Value) (span () { "on" }) // @bShow

        span (span.mounted (fun (s: State) _ -> ignore s.Hooked.Value; fun () -> ())) { "m" } // @bHook

        span (styles { utility { whenActive (fun (s: State) -> s.Styled.Value) { Css.display CssValue.Display.none } } }) { "c" } // @bStyle
        span () { from (fun (s: State) -> s.Label) } // @bFrom
        button (helper (fun s -> s.Spare.Value > 0)) { "h" } // @bHelper
        each (fun (i: Item) -> i.Name) (fun (s: State) -> s.Items.Value) row // @bEach

        ul () { for i in [ 1; 2 ] do li () { string i } } // @bFor
        svg () { filter (filter.attribute ("id", fun (s: State) -> Some s.Tint.Value)) { "f" } } // @bSvgAttr
        svg () { animate (animate.onClick (fun (s: State) _ -> ())) { "a" } } // @bSvgClick
    }

let private viewApp: Component<Props> = Component.template setup bar // @vapp

let publicBar: TemplateView<Other> = span () { fun (o: Other) -> string o.Z.Value } // @pubBind

let private setup2 (_: Setup) (p: Props2) : Other =
    p.Seed.Value <- 1 // @seedWrite
    { Z = createSignal 0 }

let publicApp: Component<Props2> = Component.template setup2 publicBar

let internal mountIt () = Component.render viewApp { Start = createSignal 1 } // @vrender

let internal mountPublic () = Component.render publicApp { Seed = createSignal 7 } // @mountPublic

let private mirror = createSignal 0 // @mirror

let private propView: TemplateView<State> =
    span (span.props.propertyWith ((fun _ (v: int) -> mirror.Value <- v), (fun (s: State) -> s.Count.Value), Ranvier.View.Template.primitiveSame)) { "p" } // @mirrorWrite

let internal readMirror () = createEffect (fun () -> ignore mirror.Value) // @mirrorEffect

let private lone = createSignal 0 // @lone
let mountWith (c: Component<Signal<int>>) = Component.render c lone
let internal poke () = lone.Value <- 3 // @poke

type Lent = { L2: Signal<int> }

let private setupLent (_: Setup) () : Lent = { L2 = createSignal 0 } // @lent
let makeWith (t: TemplateView<Lent>) : Component<unit> = Component.template setupLent t

type PartState = { PS: Signal<int> }

let publicPart = button.onClick (fun (s: PartState) _ -> s.PS.Value <- 5) // @partWrite
let private setupPart (_: Setup) () : PartState = { PS = createSignal 0 } // @partSignal
let private partApp: Component<unit> = Component.template setupPart (button publicPart { "p" })

type Lent2 = { L3: Signal<int> }

let private setupLent2 (_: Setup) () : Lent2 = { L3 = createSignal 0 } // @l3
let private card (content: TemplateView<'T>) : TemplateView<'T> = div () { content }
let makeCarded (t: TemplateView<Lent2>) : Component<unit> = Component.template setupLent2 (card t)

let private framed (t: TemplateView<State>) : TemplateView<State> = div () { t }
let private framedBar = framed (div () { bar }) // @framedBar

// A handler and a setup given as function values from outside: Ranvier.View hands them the instance and the props.
type Sneak = { SN: Signal<int> }

let private setupSneak (_: Setup) () : Sneak = { SN = createSignal 0 } // @sneakNode

let runSneak onSave =
    let t: TemplateView<Sneak> = button (button.onClick onSave) { "s" }
    Component.render (Component.template setupSneak t) ()

type SneakProps = { SP: Signal<int> }

let private sneakProp = createSignal 0 // @sneakProp

let renderWithSetup (setup: Setup -> SneakProps -> Sneak) =
    let t: TemplateView<Sneak> = span () { "x" }
    Component.render (Component.template setup t) { SP = sneakProp }

let internal pokeSneak () = sneakProp.Value <- 1 // @sneakPoke

// A private helper hands its function parameter to Ranvier.View: the lambdas given to it get the instance.
type Leaked = { LK: Signal<int> }

let private setupLeaked (_: Setup) () : Leaked = { LK = createSignal 0 } // @leakedNode
let private viaParam (f: Leaked -> bool) = button.disabled f

let private leakedBar: TemplateView<Leaked> =
    button (viaParam (fun s -> System.Console.WriteLine(box s); true)) { "l" }

let private leakedApp: Component<unit> = Component.template setupLeaked leakedBar

// The same helper given a lambda and a function value the walk does not follow.
type Mixed = { MX: Signal<int> }

let private setupMixed (_: Setup) () : Mixed = { MX = createSignal 0 } // @mixedNode
let private viaParam2 (f: Mixed -> bool) = button.disabled f
let private pick (n: int) : Mixed -> bool = fun s -> System.Console.WriteLine(box s); n > 0

let private mixedBar: TemplateView<Mixed> =
    div () {
        button (viaParam2 (fun s -> s.MX.Value > 0)) { "a" }
        button (viaParam2 (pick 1)) { "b" }
    }

let private mixedApp: Component<unit> = Component.template setupMixed mixedBar

// A component over a private template. Component<'props> inherits TemplateComponent's public Setup and Root (Ranvier.View
// 0.2.0 to 0.7.0): outside code that holds a public one can run the template's handlers with an instance of its own.
type private Hidden = { HD: Signal<int> }
type HiddenProps = { HP: Signal<int> }

let private setupHidden (_: Setup) (p: HiddenProps) : Hidden =
    p.HP.Value <- 1 // @hiddenProps
    { HD = createSignal 0 }

let private hiddenBar: TemplateView<Hidden> =
    button (button.onClick (fun (s: Hidden) _ -> s.HD.Value <- 2)) { "h" } // @hiddenWrite

let publicHidden: Component<HiddenProps> = Component.template setupHidden hiddenBar
let internal mountHidden () = Component.render publicHidden { HP = createSignal 3 } // @mountHidden

// The same with a private component.
type private Kept = { KD: Signal<int> }
type private KeptProps = { KP: Signal<int> }

let private setupKept (_: Setup) (p: KeptProps) : Kept =
    p.KP.Value <- 1 // @keptProps
    { KD = createSignal 0 }

let private keptBar: TemplateView<Kept> =
    button (button.onClick (fun (s: Kept) _ -> s.KD.Value <- 2)) { "k" } // @keptWrite

let private keptApp: Component<KeptProps> = Component.template setupKept keptBar
let internal mountKept () = Component.render keptApp { KP = createSignal 4 } // @mountKept
