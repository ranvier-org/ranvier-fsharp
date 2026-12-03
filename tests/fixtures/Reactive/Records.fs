module Records

open System
open Ranvier
open Ranvier.Api

type private Model = { Count: Signal<int>; Label: Signal<string>; Size: int }
type private Boxed = { Inner: Model }
type private Session() =
    member val State: obj = null with get, set
type private Pair<'a> = { Item: 'a }
type private Cell = { mutable Cell: Signal<int> }
type private Res =
    { R: Signal<int> }
    interface IDisposable with
        member _.Dispose() = ()
type private Leaky = { L: Signal<int> }
type private Outer = { In: Leaky }
type Shared = { S: Signal<int> }
type Open = { mutable O: Signal<int> }
type private Counter() =
    let c = createSignal 0 // @ctr
    member _.Bump() = c.Value <- c.Value + 1 // @ctrBump
type private Slot = { mutable Held: Leaky }
type SharedBox() =
    member val SB = createSignal 0 // @sbox
type private LeakBase() =
    member val LB = createSignal 0 // @lbase
type private LeakSub() =
    inherit LeakBase()
[<CustomEquality; NoComparison>]
type private Custom =
    { C: Signal<int> }
    override this.Equals(other: obj) = obj.ReferenceEquals(this, other)
    override this.GetHashCode() = 0
type private Box2(l: Leaky) = member val Kept = l with get, set // @hold
type private Latch() =
    member val Held: obj = null with get, set
type private CBase() =
    member val CB = createSignal 0 // @ceqBase
type private CSub() =
    inherit CBase()
    override _.Equals(other: obj) = (Console.WriteLine(other); false)
    override _.GetHashCode() = 0
type private ObjBase() =
    member val OB = createSignal 0 // @objBase
// `this` in a base class's constructor and members is the subclass instance.
type private ThisBase(sink: obj -> unit) as this =
    do sink (box this)
    member val TB = createSignal 0 // @thisBase
type private ThisSub(sink: obj -> unit) =
    inherit ThisBase(sink)
    member val TS = createSignal 0 // @thisSub
type private LetBase() as self =
    let publish (sink: obj -> unit) = sink (box self)
    member val LBN = createSignal 0 // @letBase
    member _.Publish(sink: obj -> unit) = publish sink
type private LetSub() =
    inherit LetBase()
    member val LS = createSignal 0 // @letSub
// The same through a base class that holds no node.
type private PlainBase(sink: obj -> unit) as this =
    do sink (box this)
type private PlainSub(sink: obj -> unit) =
    inherit PlainBase(sink)
    member val PS = createSignal 0 // @plainSub
type private PlainLetBase() as self =
    let publish (sink: obj -> unit) = sink (box self)
    member _.Publish(sink: obj -> unit) = publish sink
type private PlainLetSub() =
    inherit PlainLetBase()
    member val PLS = createSignal 0 // @plainLetSub
// A project class behind a Ranvier interface: equality on a record that holds one runs the class's own Equals.
type private FakeReactive(sink: obj -> unit) =
    member val FR = createSignal 0 // @fakeNode
    interface IReactive<int> with
        member _.Graph = Unchecked.defaultof<Graph>
        member _.ReadTracked() = 0
    override _.Equals(other: obj) = (sink other; false)
    override _.GetHashCode() = 0
type private ViaReactive = { VR: IReactive<int> }
type private Hub() =
    member val State: obj = null with get, set
type private Props = { Hub: Hub }
type private Panel = { Shown: Signal<int> }

let private build () =
    let count = createSignal 0 // @rcount
    let label = createSignal "" // @rlabel
    { Count = count; Label = label; Size = 1 }

let private model = build ()
let private watcher = createEffect (fun () -> ignore model.Count.Value) // @rwatch
let private bump () = model.Count.Value <- model.Count.Value + 1 // @rbump
let private relabelled = { model with Label = createSignal "x" } // @rlabel2
let private writeCopy () = relabelled.Count.Value <- 2 // @rcopy
let private writeLabel () = relabelled.Label.Value <- "y" // @rlabelw
let private boxed = { Inner = model }
let private nested () = boxed.Inner.Count.Value <- 3 // @rnested
let private session = Session()
let private viaSession () =
    session.State <- box model
    (session.State :?> Model).Label.Value <- "z" // @rsession
let private anon = {| Flag = createSignal false |} // @rflag
let private anonWrite () = anon.Flag.Value <- true // @ranon
let private pairs () =
    let a = { Item = createSignal 0 } // @pa
    let b = { Item = createSignal "s" } // @pb
    a.Item.Value <- 5 // @pairWrite
    b.Item.Value <- "t"
let private cell = { Cell = createSignal 0 } // @cell
let private reassign () =
    cell.Cell <- createSignal 9 // @cell2
    cell.Cell.Value <- 1 // @cellWrite
let private disposed () =
    use r = { R = createSignal 0 } // @res
    r.R.Value <- 1
let private leak (sink: obj -> unit) =
    let o = { In = { L = createSignal 0 } } // @leak
    sink (box o)
let shared = { S = createSignal 0 } // @shs
let writeShared (x: Shared) = x.S.Value <- 1 // @pubwrite
let opened = { O = createSignal 0 } // @opn
let private writeOpen () = opened.O.Value <- 2 // @openWrite
let private counter = Counter()
let private sameModel () = model = relabelled // @req
// No Ranvier symbol and no project member: only the store into a holder's field keeps the unit from being skipped.
let private slotStore (s: Slot) (l: Leaky) = s.Held <- l // @slotStore
// Its holder contact is an auto-property's setter.
let private stash (l: Latch) (o: obj) = l.Held <- o // @stash
let private leakSub (sink: obj -> unit) = sink (box (LeakSub()))
let private custom = { C = createSignal 0 } // @ceq
let private sameCustom () = custom = custom
let private compareBase () =
    let cx: CBase = CSub() :> CBase
    let cy = CBase()
    cx = cy
let private leakObj (sink: obj -> unit) = sink (box { new ObjBase() with member _.ToString() = "x" })
let private leakThis (sink: obj -> unit) = ThisSub(sink) |> ignore
let private leakLet (sink: obj -> unit) = LetSub().Publish sink
let private leakPlain (sink: obj -> unit) = PlainSub(sink) |> ignore
let private leakPlainLet (sink: obj -> unit) = PlainLetSub().Publish sink
let private sameReactive (sink: obj -> unit) =
    let a = { VR = FakeReactive(sink) :> IReactive<int> }
    let b = { VR = FakeReactive(sink) :> IReactive<int> }
    a = b
// setup's props comes from its only call, in the `do` below: the fixpoint's first pass meets the store before props has
// any value.
let private setup (props: Props) =
    let panel = { Shown = createSignal 0 } // @shown
    props.Hub.State <- box panel
let private props = { Hub = Hub() }
let private watchPanel () = createEffect (fun () -> ignore (props.Hub.State :?> Panel).Shown.Value) |> ignore // @panelWatch

do
    bump (); writeCopy (); writeLabel (); nested (); viaSession (); anonWrite ()
    pairs (); reassign (); disposed (); leak ignore; writeOpen ()
    counter.Bump (); ignore (sameModel ()); leakSub ignore; ignore (sameCustom ())
    ignore (compareBase ()); leakObj ignore; setup props; watchPanel ()

/// The traced runner's entry: each function the `do` above calls, run again in a root of its own, with `record` called
/// after each. Roots are created here, not passed in: a call through a parameter is a May call to the analysis, and the
/// writes' Must certainty (Task 3's tests) stays. The `do` stays too, and this file's values are first touched by the
/// first root, so the `do` runs inside it.
let internal runAll (record: unit -> unit) =
    createRoot (fun _ -> bump ())
    record ()
    createRoot (fun _ -> writeCopy ())
    record ()
    createRoot (fun _ -> writeLabel ())
    record ()
    createRoot (fun _ -> nested ())
    record ()
    createRoot (fun _ -> viaSession ())
    record ()
    createRoot (fun _ -> anonWrite ())
    record ()
    createRoot (fun _ -> pairs ())
    record ()
    createRoot (fun _ -> reassign ())
    record ()
    createRoot (fun _ -> disposed ())
    record ()
    createRoot (fun _ -> leak ignore)
    record ()
    createRoot (fun _ -> writeOpen ())
    record ()
    createRoot (fun _ -> counter.Bump ())
    record ()
    createRoot (fun _ -> ignore (sameModel ()))
    record ()
    createRoot (fun _ -> leakSub ignore)
    record ()
    createRoot (fun _ -> ignore (sameCustom ()))
    record ()
    createRoot (fun _ -> ignore (compareBase ()))
    record ()
    createRoot (fun _ -> leakObj ignore)
    record ()
    createRoot (fun _ -> setup props)
    record ()
    createRoot (fun _ -> watchPanel ())
    record ()

let private localOnly () =
    let open' = createSignal false // @rlocal
    createEffect (fun () -> ignore open'.Value) |> ignore // @rlocalRead

// The compiler binds the matched value to a local of its own (matchValue): it names no node.
let private matched () =
    match createSignal 0 with // @rmatched
    | s when s.Value > 0 -> s.Value
    | _ -> 0

let private mutableLocal () =
    let mutable current = createSignal 0 // @rmutable
    current.Value

// An intrinsic augmentation in the same file: SharedBox's fields are declared once.
type SharedBox with
    member _.Tag = "box"
