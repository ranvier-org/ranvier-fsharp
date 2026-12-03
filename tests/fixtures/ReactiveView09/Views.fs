module Views

// The Ranvier.View fixture at the newest checked release, 0.9.0, on Ranvier 0.2.7 (its floor). Each call here has a
// counterpart in tests/fixtures/ReactiveView (Ranvier.View 0.7.0) that ViewModelTests and ViewTests already cover; the
// typed SVG attribute members are new in 0.9.0.

open Ranvier
open Ranvier.Api
open Ranvier.View
open Ranvier.View.Dsl

type Props = { Start: Signal<int> }

type State =
    { Count: Signal<int>
      Label: Signal<string>
      Hidden: Signal<bool>
      Radius: Signal<int>
      Paint: Signal<string>
      Hooked: Signal<int> }

let private setup (_: Setup) (props: Props) : State =
    props.Start.Value <- 2 // @startWrite
    { Count = createSignal 0 // @vcount
      Label = createSignal "" // @vlabel
      Hidden = createSignal false // @vhidden
      Radius = createSignal 4 // @vradius
      Paint = createSignal "red" // @vpaint
      Hooked = createSignal 0 } // @vhooked

let private bump (s: State) =
    s.Count.Value <- s.Count.Value + 1 // @vbump
    s.Label.Value <- string s.Count.Peek // @vlabelw

let private bar: TemplateView<State> =
    div () {
        span () { fun (s: State) -> string s.Count.Value } // @bText

        button (button.onClick (fun (s: State) _ -> bump s)) { // @bClick
            fun (s: State) -> s.Label.Value // @bLabel
        }

        button (button.disabled (fun (s: State) -> s.Hidden.Value)) { "x" } // @bAttr
        span (span.mounted (fun (s: State) _ -> ignore s.Hooked.Value; fun () -> ())) { "m" } // @bHook
        svg () { circle (circle.r (fun (s: State) -> string s.Radius.Value)) { "r" } } // @bSvgOwn
        svg () { circle (circle.fill (fun (s: State) -> s.Paint.Value)) { "f" } } // @bSvgInherited
    }

let private viewApp: Component<Props> = Component.template setup bar // @vapp

let internal mountIt () = Component.render viewApp { Start = createSignal 1 } // @vrender
