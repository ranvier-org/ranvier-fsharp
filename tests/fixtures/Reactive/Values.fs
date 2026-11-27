/// Written values for the extraction tests. Static analysis only: several of these effects never settle if run.
module Values

open Ranvier
open Ranvier.Api

let viaLocal () =
    let c = createSignal 0 // @localC
    createEffect (fun () ->
        let k = c.Value
        c.Value <- k * 2) // @viaLocal

let viaMatch () =
    let c = createSignal 0 // @matchC
    createEffect (fun () ->
        match c.Value with
        | n -> c.Value <- n * 3) // @viaMatch

let viaUpdate () =
    let u = createSignal 0 // @updateU
    createEffect (fun () ->
        ignore u.Value
        Signal.update u (fun v -> v * 2)) // @viaUpdate

let setTo (s: Signal<int>) n = s.Value <- n * 2 // @viaParam

let viaFloat () =
    let f = createSignal 0.0
    let g = createSignal nan
    createEffect (fun () -> if f.Value <> g.Value then f.Value <- g.Value) // @viaFloat

let settles () =
    let target = createSignal 0
    let source = createSignal 5 // @guardSource
    createEffect (fun () -> if target.Value <> source.Value then target.Value <- source.Value) // @guarded

let viaRef () =
    let c = createSignal 0
    createEffect (fun () ->
        let r = ref 0
        r.Value <- c.Value
        c.Value <- r.Value * 2 + 1) // @viaRef

let viaFresh () =
    let xs = createSignal [ 1 ]
    let out = createSignal [ 0 ]
    createEffect (fun () -> out.Value <- List.filter (fun x -> x > 0) xs.Value) // @viaFresh

let (|Big|Small|) (n: int) = if n > 10 then Big else Small

let classify (n: int) = // @classify
    match n with
    | Big -> 1
    | Small -> 0

let apply (s: Signal<int>) (p: Signal<int> * int) = s.Value <- snd p * 2 // @viaTupleParam

let applyLet (s: Signal<int>) (p: Signal<int> * int) =
    let _, n = p
    s.Value <- n // @viaTupleLet

let applyObj (s: Signal<int>) (o: obj) = s.Value <- unbox o // @viaObjParam

let applyOption (s: Signal<int>) (p: (Signal<int> * int) option) =
    match p with
    | Some(_, n) -> s.Value <- n // @viaOptionParam
    | None -> ()

let keep (s: Signal<int>) = s

let viaNested () =
    let outer = createSignal (createSignal 0)
    Signal.update outer (fun v -> keep v) // @viaNested

let viaTwoCases () =
    let c = createSignal 0 // @twoCasesC
    createEffect (fun () ->
        match c.Value with
        | 0 -> ()
        | n -> c.Value <- n * 3) // @viaTwoCases

let viaTree () =
    let c = createSignal 0 // @treeC
    let flag = createSignal false
    createEffect (fun () ->
        match Some c.Value with
        | Some n when flag.Value -> c.Value <- n * 3 // @viaTree
        | Some n -> ignore n
        | None -> ())

let applyKind (s: Signal<int>) (k: KeyChange) = s.Value <- (if k = KeyChange.Added then 1 else 0) // @viaRanvierEnum

let applyChange (s: Signal<int>) (ch: PositionalChange<int>) =
    match ch with
    | PositionalChange.RemoveAt i -> s.Value <- i // @viaRanvierUnion
    | _ -> ()

let report (s: Signal<string>) (e: JournalReplayedFailure) = s.Value <- string e // @viaRanvierClass

let copyNodes (s: Signal<int>) (a: Signal<int>) (m: Memo<int>) = s.Value <- a.Value + m.Value // @viaNodeParams

let viaJournal () =
    let log = createSignal ""
    let journal = MemoryJournal "log"
    createEffect (fun () -> log.Value <- string journal) // @viaJournal

let viaBuilder () =
    let log = createSignal ""
    let text = System.Text.StringBuilder()
    createEffect (fun () -> log.Value <- string text) // @viaBuilder

let mapWith (s: Signal<int>) (g: int -> int) =
    createEffect (fun () -> s.Value <- List.sum (List.map g [ 1; 2 ])) // @viaFunctionParam

let pickByType (s: Signal<int>) (n: INode) =
    s.Value <- (match n with :? Signal<int> -> 1 | _ -> 0) // @viaNodeType

// A known gap (pending test): the type test rule looks at a parameter only when the test names it directly.
let pickByAlias (s: Signal<int>) (n: INode) =
    let m = n
    s.Value <- (match m with :? Signal<int> -> 1 | _ -> 0) // @viaAliasType

let pickByMatch (s: Signal<int>) (n: INode) =
    match n with
    | m -> s.Value <- (match m with :? Signal<int> -> 1 | _ -> 0) // @viaMatchType

let pickByTuple (s: Signal<int>) (n: INode) =
    let m, _ = n, 0
    s.Value <- (match m with :? Signal<int> -> 1 | _ -> 0) // @viaTupleType

// Join: a write in batch inside an effect, directly and through a private function, waits for the effect's update.
let private batchedTarget = createSignal 0
let private setBatched () = batchedTarget.Value <- 2 // @setBatched

let private batcher =
    createEffect (fun () -> // @batcher
        batch (fun () ->
            batchedTarget.Value <- 1 // @batchedWrite
            setBatched ()))

// Join: a create inside a tracked body makes a fresh node on every run.
let private outerEffect =
    createEffect (fun () ->
        let inner = createSignal 0 // @innerNode
        ignore inner.Value)

// Join: a computation reading a node the graph cannot name.
let viaHolder () =
    let holder = ResizeArray [ createSignal 0 ]
    createEffect (fun () -> ignore holder[0].Value) // @fromHolder

// Join: an override is reached through dispatch, from code the graph cannot see, as well as through its direct call.
let private overridden = createSignal 0

type private Described() =
    override _.ToString() =
        overridden.Value <- 1 // @overrideWrite
        "described"

let private describe () = Described().ToString()
do ignore (describe ())

// A base call is not dispatched: it reaches the override directly, from module init.
type private Plainly() =
    inherit Described()
    member _.Base() = base.ToString()

do ignore (Plainly().Base())

// Join: a file's initialisation runs on first access to its values, maybe inside a computation the graph cannot see.
let private readAtInit = createSignal 0 // @readAtInit
let private initValue = readAtInit.Value // @initRead
