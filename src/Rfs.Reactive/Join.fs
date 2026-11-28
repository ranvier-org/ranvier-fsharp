/// Joins the fragments of one project into its ReactiveGraph (spec §6.2): names resolve through Bind chains and
/// parameters, and each function's call contexts come from a fixpoint over the project call graph.
/// The join over-approximates. Readers holds every tracked edge from a node with neither Escapes nor UnknownReaders;
/// from a node with either, an edge to a computation the graph cannot see may be missing. Whatever it cannot resolve
/// is marked unknown (TargetUnknown, Escapes, UnknownReaders, ReadsUnknown, UnknownContext, Complete), never dropped.
module Rfs.Reactive.Join

open System.Collections.Generic

/// What a reference may denote.
type private Values =
    { Nodes: Set<Site>
      /// Lambdas given to a function parameter (LambdaArg), when the parameter is a function.
      Lambdas: Set<Site>
      /// Holder values built in the project, by type key.
      Holders: Set<string>
      /// Templates, parts and components built in the project, by the instance or props key they are over.
      Views: Set<SymbolKey>
      /// Something the graph cannot name.
      Unknown: bool }

let private noValues =
    { Nodes = Set.empty
      Lambdas = Set.empty
      Holders = Set.empty
      Views = Set.empty
      Unknown = false }

let private unknownValues = { noValues with Unknown = true }

let private union (a: Values) (b: Values) =
    { Nodes = a.Nodes + b.Nodes
      Lambdas = a.Lambdas + b.Lambdas
      Holders = a.Holders + b.Holders
      Views = a.Views + b.Views
      Unknown = a.Unknown || b.Unknown }

/// The computation whose run some code is part of.
type private Writer =
    | NoWriter
    | WrittenBy of Site
    | WriterUnknown

/// Where some code runs: how a write there flushes, the computation a tracked read there is recorded in (None when
/// untracked), the computation whose run it is part of, and whether it happens on every run of that computation
/// (or of the enclosing body, when there is none).
type private Env =
    { Context: Context
      Tracker: Site option
      Writer: Writer
      Certainty: Certainty
      /// Reached through code the graph cannot see: a tracked read here may be recorded in a computation it cannot
      /// see.
      Opaque: bool
      /// The function whose body runs here and the values one call passed it, when the Env is that call's: its
      /// parameters then denote that call's arguments (a summary applied per call), not every call's.
      Scope: (SymbolKey * Values list) option }

/// An Env being read from the innermost frame outwards: None is a part no frame has decided yet.
type private Pending =
    { /// Decided only for a lambda kept and run later by code the graph cannot see.
      Context: Context option
      /// A batch encloses the code: the context is InBatch unless a tracked body encloses it too.
      Batched: bool
      /// Some None: untracked.
      Tracker: Site option option
      Writer: Writer option
      Certainty: Certainty
      Opaque: bool }

let private both (a: Certainty) (b: Certainty) = if a = Must && b = Must then Must else May

/// Module initialisation.
let private topLevel: Env =
    { Env.Context = TopLevel
      Tracker = None
      Writer = NoWriter
      Certainty = Must
      Opaque = false
      Scope = None }

/// Callers the graph cannot see: a public function's, or those of a function no project code runs.
let private outside: Env =
    { Env.Context = UnknownContext
      Tracker = None
      Writer = WriterUnknown
      Certainty = Must
      Opaque = true
      Scope = None }

let private undecided: Pending =
    { Pending.Context = None
      Batched = false
      Tracker = None
      Writer = None
      Certainty = Must
      Opaque = false }

/// The pending parts decided by the frames outside them, which e stands for.
let private finish (p: Pending) (e: Env) : Env =
    { Env.Context =
        match p.Context, e.Context with
        | Some c, _ -> c
        // A tracked body flushes only once its update has finished, batch or not (spec §3).
        | None, InTracked c -> InTracked c
        // A batch inside the body decides the flush whatever its unseen caller.
        | None, _ when p.Batched -> InBatch
        | None, c -> c
      Tracker = defaultArg p.Tracker e.Tracker
      Writer = defaultArg p.Writer e.Writer
      Certainty = both p.Certainty e.Certainty
      // Opaque code outside an undecided tracker may run the read anywhere; a tracker decided inside it holds.
      Opaque = p.Opaque || (p.Tracker.IsNone && e.Opaque)
      Scope = e.Scope }

let private add (d: Dictionary<'K, HashSet<'V>>) (key: 'K) (value: 'V) : bool =
    match d.TryGetValue key with
    | true, set -> set.Add value
    | _ ->
        d[key] <- HashSet [ value ]
        true

let private kindName (kind: NodeKind) =
    match kind with
    | Signal -> "signal"
    | Memo -> "memo"
    | Effect -> "effect"
    | AsyncValue -> "async value"
    | Boundary -> "boundary"
    | Editable -> "editable"
    | Binding -> "binding"

/// The state of the fixpoint over the project's call graph, and the queries the graph is read with. With friends, the
/// assembly gives its internals to friend assemblies, whose code the graph cannot see.
type private Project(fragments: Fragment list, friends: bool) =
    let events = fragments |> List.collect (fun f -> f.Events)
    /// The events from the last back. A function's body comes before the calls to it, so a pass this way meets a call
    /// before the calls in the body it enters.
    let backwards = List.rev events
    let defs = Dictionary<SymbolKey, Definition>()
    let binds = Dictionary<SymbolKey, ResizeArray<NodeRef>>()
    /// The contexts each function's body runs in: one Env per way its callers run it.
    let envs = Dictionary<SymbolKey, HashSet<Env>>()
    let parameters = Dictionary<SymbolKey * int, Values>()
    /// Where each lambda given to a function parameter may run: the Envs of the places that parameter escapes.
    let runs = Dictionary<Site, HashSet<Env>>()
    /// Functions whose callers the graph cannot see.
    let opened = HashSet<SymbolKey>()
    /// Holder types a value of which may reach code the graph cannot see: every node and holder in their field sets
    /// may too. It grows during the fixpoint.
    let escapedTypes = HashSet<string>()
    /// Each holder type's fields that have a field set.
    let fieldsOf = Dictionary<string, HashSet<string>>()
    /// Each project class's project subclasses that are holders (Extends): a value of the class may be one of them.
    let subclasses = Dictionary<string, HashSet<string>>()
    /// Instance and props keys a project-built template, part or component over which reached code the graph cannot
    /// see (ruling T5-1): that code may mount or render it with values of its own, so each key's values include
    /// unknown. It grows during the fixpoint.
    let exposed = HashSet<SymbolKey>()
    /// The fixpoint has converged once: every value the project's code gives has reached the state. A function value
    /// with no lambda, a holder with no value of its type, and a name with no value then have none from code the graph
    /// sees, so each may be unseen code's. Before, such an absence is a value the fixpoint has not reached yet.
    let mutable settled = false
    /// The (holder type, field) of each field read the FieldRead rule found unseen, in the latest Step and every
    /// resolution after it. A read may look unseen before its holder's values arrive, so each Step starts it afresh:
    /// the fixpoint's last Step changed nothing, so it read the final state.
    let unseenReads = HashSet<string * string>()

    do
        let bind (k: SymbolKey) (r: NodeRef) =
            match binds.TryGetValue k with
            | true, rs -> rs.Add r
            | _ -> binds[k] <- ResizeArray [ r ]

            match k with
            | Field(t, f) -> add fieldsOf t f |> ignore
            | _ -> ()

        for fragment in fragments do
            for d in fragment.Defines do
                // A friend assembly calls what is internal as code outside the assembly calls what is public
                let d = if friends && d.Internal then { d with Public = true } else d

                match defs.TryGetValue d.Key with
                | true, known -> defs[d.Key] <- { known with Public = known.Public || d.Public }
                | _ -> defs[d.Key] <- d

            for e in fragment.Events do
                match e with
                | Bind(k, r) -> bind k r
                // A store adds its value to the field set, whatever holder it goes through.
                | Store(_, t, f, value, _) -> bind (Field(t, f)) value
                | Extends(sub, b) -> add subclasses b sub |> ignore
                | _ -> ()

        // A public template or component (after the friends rule): outside code may mount it with instances or props
        // of its own.
        for e in events do
            match e with
            | Exposes(by, key) ->
                match defs.TryGetValue by with
                | true, d when d.Public -> bind key (Unknown "a template or component code outside the graph can reach")
                | _ -> ()
            | _ -> ()

        for d in defs.Values do
            if d.Public then
                opened.Add d.Key |> ignore

    member _.Events = events
    member _.Definitions = defs
    member _.Opened = opened
    member _.EscapedTypes = escapedTypes
    member _.HasEnvs(key: SymbolKey) = envs.ContainsKey key

    /// The fields of holder type t that have a field set.
    member _.FieldsOf(t: string) : string list =
        match fieldsOf.TryGetValue t with
        | true, fs -> List.ofSeq fs
        | _ -> []

    /// A read of field f of holder type t was unseen by the FieldRead rule, in the fixpoint's last Step or after it.
    member _.ReadUnseen(t: string, f: string) : bool = unseenReads.Contains((t, f))

    /// A key code outside the graph may read: a public value, or what a public function returns (after the friends
    /// rule).
    member p.IsOpen(k: SymbolKey) : bool =
        match k with
        | Returns f -> p.IsOpen f
        | Field _ -> false
        // Outside code reaches these only through a public template or component (Exposes), and then it brings values of
        // its own: Ranvier.View hands the project's only to the project's functions.
        | InstanceOf _
        | PropsOf _ -> false
        | Global _
        | Local _ ->
            match defs.TryGetValue k with
            | true, d -> d.Public
            | _ -> false

    member _.Parameter(f: SymbolKey, i: int) : Values =
        match parameters.TryGetValue((f, i)) with
        | true, v -> v
        | _ -> noValues

    /// What a reference may denote, through Bind chains and parameters, in code whose Env has this scope. A name with
    /// no Bind is unknown, and so is a parameter of a function without a Definition (a lambda the walk did not see run),
    /// plus the instances Ranvier.View lends it. A field read denotes its field set, plus unknown when its holder may
    /// come from unseen code, or when unseen code may set the field. An exposed instance or props key denotes its values
    /// plus unknown. Once settled, a holder with no value of the read's type and a name with no value are unknown.
    member p.ResolveIn(scope: (SymbolKey * Values list) option, r: NodeRef) : Values =
        // The field reads whose holder is being resolved, and in which scope.
        let reading = HashSet<NodeRef * bool>()

        // A name reached both in the call's scope and through a module value is followed in each. visited holds the
        // names whose values this resolution already counts.
        let rec go (visited: HashSet<SymbolKey * bool>) (scope: (SymbolKey * Values list) option) (r: NodeRef) =
            match r with
            | Node s -> { noValues with Nodes = Set.singleton s }
            | Unknown _ -> unknownValues
            | Holder t -> { noValues with Holders = Set.singleton t }
            | ViewOf k -> { noValues with Views = Set.singleton k }
            | Param(f, i) when not (defs.ContainsKey f) -> union unknownValues (p.Parameter(f, i))
            | Param(f, i) ->
                match scope with
                | Some(g, passed) when g = f && i < passed.Length ->
                    // Lambdas are not paired with their call: every lambda given to the parameter.
                    union passed[i] { noValues with Lambdas = (p.Parameter(f, i)).Lambdas }
                | _ -> p.Parameter(f, i)
            | Bound k when not (visited.Add((k, scope.IsSome))) -> noValues
            | Bound k ->
                // A module value outlives the call: what any call stored in it. So does a field set, what a function
                // returns, and the instances and props Ranvier.View hands out.
                let scope =
                    match k with
                    | Global _
                    | Field _
                    | Returns _
                    | InstanceOf _
                    | PropsOf _ -> None
                    | Local _ -> scope

                let bound =
                    match binds.TryGetValue k with
                    | true, rs -> rs |> Seq.map (go visited scope) |> Seq.fold union noValues
                    | _ -> unknownValues

                if exposed.Contains k then union bound unknownValues else bound
            | FieldRead(from, t, f, settable) ->
                let set = go visited None (Bound(Field(t, f)))

                // The holder's values are not this read's: they are resolved on their own. A read met again while
                // its holder is resolved stands for its field set; the outer read adds its own unknown.
                if reading.Add((r, scope.IsSome)) then
                    let holder =
                        try
                            go (HashSet()) scope from
                        finally
                            reading.Remove((r, scope.IsSome)) |> ignore

                    let unseen =
                        holder.Unknown
                        || (settled && not (holder.Holders.Contains t))
                        || (settable && escapedTypes.Contains t)

                    if unseen then
                        unseenReads.Add((t, f)) |> ignore
                        { set with Unknown = true }
                    else
                        set
                else
                    set

        match r, go (HashSet()) scope r with
        // A name bound only through a cycle, or only to values no code the graph sees gives.
        | Bound _, v when settled && v = noValues -> unknownValues
        | _, v -> v

    /// What a reference may denote in any Env.
    member p.Resolve(r: NodeRef) : Values = p.ResolveIn(None, r)

    /// Every Env the code inside these frames may run in.
    member _.EnvsOf(frames: Frame list) : Env list =
        let rec go (p: Pending) (frames: Frame list) : Env list =
            match frames with
            | [] -> [ finish p outside ]
            | Tracked(c, _) :: _ ->
                [ finish
                      p
                      { Env.Context = InTracked c
                        Tracker = Some c
                        Writer = WrittenBy c
                        Certainty = Must
                        Opaque = false
                        // The computation is one abstract node for every call of the function creating it.
                        Scope = None } ]
            | Untracked :: rest -> go { p with Tracker = Some(defaultArg p.Tracker None) } rest
            | Batched :: rest -> go { p with Batched = true } rest
            | Loop :: rest -> go p rest
            | Lambda l :: rest ->
                // Code the graph cannot see runs the lambda, now or later, any number of times. Now, in the enclosing
                // code: a tracked read joins the enclosing computation (a may edge). Later, anywhere: in any
                // computation, and in a context the graph cannot see, unless a batch inside the lambda decides it.
                let now =
                    { p with
                        Writer = Some(defaultArg p.Writer WriterUnknown)
                        Certainty = May
                        Opaque = p.Opaque || p.Tracker.IsNone }

                let later =
                    { now with Context = Some(defaultArg p.Context (if p.Batched then InBatch else UnknownContext)) }

                // There its parameters are another function's, or another call's: names in it denote any call's values.
                let elsewhere =
                    match runs.TryGetValue l with
                    | true, es -> [ for e in es -> finish now { e with Scope = None } ]
                    | _ -> []

                // An outer lambda already decided the context: the two walks would be the same.
                (if p.Context.IsSome then [] else go now rest) @ go later rest @ elsewhere
            | Body g :: _ ->
                match envs.TryGetValue g with
                | true, es -> [ for e in es -> finish p e ]
                | _ when defs.ContainsKey g -> []
                | _ -> [ finish p outside ]
            // A file's initialisation runs on first access to its values: outside any computation, or inside one
            // (another file's effect, a batch, outside code) that the graph cannot name.
            | ModuleInit :: _ -> [ finish p topLevel; finish p outside ]
            | EntryPoint :: _ -> [ finish p topLevel ]
            // Ranvier.View runs a handler on an event, untracked and outside any batch, whoever built the template: a
            // batch inside the handler decides its flush.
            | Handler _ :: _ -> [ finish p topLevel ]

        go undecided frames |> List.distinct

    /// One pass over the events with the current state. True when any context, parameter, run or escaped type grew. With
    /// onlyCalls, only the calls into project functions and the opened functions, the Envs and parameters they derive,
    /// from the last event back.
    member p.Step(onlyCalls: bool) : bool =
        let mutable changed = false
        unseenReads.Clear()

        let addParameter (key: SymbolKey * int) (v: Values) =
            let before = p.Parameter key
            let after = union before v

            if after <> before then
                parameters[key] <- after
                changed <- true

        // A holder value that reaches code the graph cannot see escapes its type. A template, part or component that does
        // exposes its key: that code may mount or render it with values of its own.
        let escape (v: Values) =
            for t in v.Holders do
                if escapedTypes.Add t then
                    changed <- true

            for k in v.Views do
                if exposed.Add k then
                    changed <- true

        // What an escape at these frames reaches: the value's holders and views, and the lambdas a function parameter in
        // it was given, which may run here.
        let escapeAt (r: NodeRef) (frames: Frame list) =
            let v = p.Resolve r
            escape v
            let lambdas = v.Lambdas

            if not lambdas.IsEmpty then
                for env in p.EnvsOf frames do
                    for l in lambdas do
                        if add runs l env then
                            changed <- true

        for e in (if onlyCalls then backwards else events) do
            match e with
            | _ when onlyCalls -> ()
            | Call(g, args, _, _, _) when not (defs.ContainsKey g) ->
                // A callee with no Definition is opaque.
                for r in List.choose id args do
                    escape (p.Resolve r)
            | Bind(k, r) when p.IsOpen k -> escape (p.Resolve r)
            // A store through a holder that may be unseen code's: that code may read the value back.
            | Store(into, _, _, value, _) when (p.Resolve into).Unknown -> escape (p.Resolve value)
            | _ -> ()

            match e with
            | Call(g, args, _, certainty, frames) when defs.ContainsKey g ->
                for env in p.EnvsOf frames do
                    let passed =
                        [ for i in 0 .. max args.Length defs[g].Params - 1 ->
                              match List.tryItem i args with
                              | Some(Some r) -> p.ResolveIn(env.Scope, r)
                              | Some None -> noValues
                              // A call that passes fewer arguments than the function takes: the rest are unknown.
                              | None -> unknownValues ]

                    let called =
                        { env with
                            Certainty = both env.Certainty certainty
                            Scope = Some(g, [ for v in passed -> { v with Lambdas = Set.empty } ]) }

                    if add envs g called then
                        changed <- true

                    passed |> List.iteri (fun i v -> addParameter (g, i) v)
            | _ when onlyCalls -> ()
            | LambdaArg(l, g, i, _) when defs.ContainsKey g ->
                addParameter (g, i) { noValues with Lambdas = Set.singleton l }
            | Escape(r, _, frames) -> escapeAt r frames
            // Handed to a template, part or component that may be unseen code's: that code receives the value.
            | Hands(view, value, _, frames) when (p.Resolve view).Unknown -> escapeAt value frames
            // Given to the function a parameter holds: each lambda given to the parameter receives it as its first
            // parameter. Any other function is code the graph cannot see.
            | Lends(fn, value, _, frames) ->
                let f = p.Resolve fn

                if p.Unseen f then
                    escapeAt value frames

                let given = p.Resolve value

                for l in f.Lambdas do
                    addParameter (Local l, 0) given
            | _ -> ()

        // An escaped type's field sets escape with it, and so do the holders stored in them and the keys of the views. Its
        // value may be a subclass instance (`this` in its constructor): its project subclasses escape too.
        let mutable grew = not onlyCalls

        while grew do
            grew <- false

            for t in List.ofSeq escapedTypes do
                match subclasses.TryGetValue t with
                | true, subs ->
                    for sub in subs do
                        if escapedTypes.Add sub then
                            changed <- true
                            grew <- true
                | _ -> ()

                for f in p.FieldsOf t do
                    let stored = p.Resolve(Bound(Field(t, f)))

                    for h in stored.Holders do
                        if escapedTypes.Add h then
                            changed <- true
                            grew <- true

                    for k in stored.Views do
                        if exposed.Add k then
                            changed <- true

        for key in opened do
            let passed = List.replicate defs[key].Params unknownValues

            if add envs key { outside with Scope = Some(key, passed) } then
                changed <- true

            passed |> List.iteri (fun i v -> addParameter (key, i) v)

        changed

    member p.Fixpoint() =
        while p.Step false do
            ()

    /// A function value Ranvier.View runs may be one the graph cannot see: it may be unknown, or, once the fixpoint has
    /// settled, no lambda reaches it (it was not one at any call the graph sees).
    member _.Unseen(f: Values) : bool = f.Unknown || (settled && f.Lambdas.IsEmpty)

    /// Runs the fixpoint again with every value settled: what has none by now has none from code the graph sees. First
    /// the Envs are derived again from the converged state: one a pass derived before then may carry, in its scope, a
    /// value the fixpoint had not reached yet, which settled reads as unknown. Only calls and opened functions derive
    /// Envs, and the rest of the state has converged.
    member p.Settle() =
        envs.Clear()

        while p.Step true do
            ()

        settled <- true
        p.Fixpoint()

let private framesOf (e: Event) =
    match e with
    | Create(_, _, _, _, fs)
    | Read(_, _, _, fs)
    | Write(_, _, _, _, _, fs)
    | Call(_, _, _, _, fs)
    | LambdaArg(_, _, _, fs)
    | Escape(_, _, fs)
    | Hands(_, _, _, fs)
    | Lends(_, _, _, fs) -> fs
    | Bind _
    | Store _
    | Exposes _
    | Extends _
    | Table _
    | Posted _
    | Named _
    | FieldDecl _ -> []

/// Whether code in these frames may run more than once: in a loop, a lambda, a handler or a tracked body (which re-runs),
/// or in a function whose body runs more than once. Such a function is opened (public, reached through dispatch, or
/// without a call the graph sees), called more than once, or called from such code.
let private runsMany (p: Project) : Frame list -> bool =
    let calls =
        p.Events
        |> List.choose (fun e ->
            match e with
            | Call(g, _, _, _, frames) -> Some(g, frames)
            | _ -> None)
        |> List.groupBy fst
        |> dict

    let many = HashSet<SymbolKey>(p.Opened)

    let inMany (frames: Frame list) =
        frames
        |> List.exists (fun f ->
            match f with
            | Loop
            | Lambda _
            | Handler _
            | Tracked _ -> true
            | _ -> false)
        || (match List.tryLast frames with
            | Some(Body h) -> many.Contains h || not (p.Definitions.ContainsKey h)
            | _ -> false)

    let mutable changed = true

    while changed do
        changed <- false

        for KeyValue(g, sites) in calls do
            if not (many.Contains g)
               && (sites.Length > 1 || sites |> List.exists (fun (_, frames) -> inMany frames)) then
                many.Add g |> ignore
                changed <- true

    inMany

/// Whether code in these frames may run more than once within one run of its enclosing tracked body (or program): under
/// a loop, lambda or handler, or in a function called more than once or from such code. A tracked body's own re-runs do
/// not count.
let private repeatsWithin (p: Project) : Frame list -> bool =
    let calls =
        p.Events
        |> List.choose (fun e ->
            match e with
            | Call(g, _, _, _, frames) -> Some(g, frames)
            | _ -> None)
        |> List.groupBy fst
        |> dict

    let repeated = HashSet<SymbolKey>(p.Opened)

    let inRepeated (frames: Frame list) =
        let rec go (frames: Frame list) =
            match frames with
            | []
            | Tracked _ :: _ -> false
            | (Loop | Lambda _ | Handler _) :: _ -> true
            | [ Body h ] -> repeated.Contains h || not (p.Definitions.ContainsKey h)
            | _ :: rest -> go rest

        go frames

    let mutable changed = true

    while changed do
        changed <- false

        for KeyValue(g, sites) in calls do
            if not (repeated.Contains g)
               && (sites.Length > 1 || sites |> List.exists (fun (_, frames) -> inRepeated frames)) then
                repeated.Add g |> ignore
                changed <- true

    inRepeated

/// The project graph of the fragments of one project. internalsVisible: the assembly carries InternalsVisibleTo, so
/// friend assemblies may call its internal functions and read its internal values, as outside code does its public ones.
let buildWith (internalsVisible: bool) (fragments: Fragment list) : ReactiveGraph =
    let p = Project(fragments, internalsVisible)
    p.Fixpoint()

    let bodies =
        p.Events
        |> List.choose (fun e ->
            match List.tryLast (framesOf e) with
            | Some(Body g) when p.Definitions.ContainsKey g -> Some g
            | _ -> None)
        |> List.distinct

    let called =
        p.Events
        |> List.choose (fun e ->
            match e with
            | Call(g, _, _, _, _) -> Some g
            | _ -> None)
        |> set

    // A function no project code calls has callers the graph cannot see (a dispatch slot, a handler). Then one whose
    // callers never run (only itself, say): unseen callers too.
    for opener in [ (fun g -> not (called.Contains g)); (fun _ -> true) ] do
        let silent = bodies |> List.filter (fun g -> not (p.HasEnvs g) && opener g)

        if not silent.IsEmpty then
            p.Opened.UnionWith silent
            p.Fixpoint()

    p.Settle()

    let framesMany = runsMany p
    let framesRepeat = repeatsWithin p
    let creates = Dictionary<Site, NodeKind * bool * bool * int>()
    // Sites with a create that is not one of module initialisation's, on every run of it
    let createdLater = HashSet<Site>()
    let names = Dictionary<Site, string>()
    // The first local let each node is bound to (Event.Named), for its Label.
    let localNames = Dictionary<Site, string>()
    let escapes = HashSet<Site>()
    let unknownReaders = HashSet<Site>()
    let readsUnknown = HashSet<Site>()
    let edges = Dictionary<Site, Dictionary<Site, Certainty>>()

    // The MemoTable nodes (Event.Table): a read of one is a may edge, and its own body's read of it is none.
    let tables =
        HashSet<Site>(
            p.Events
            |> List.choose (fun e ->
                match e with
                | Table s -> Some s
                | _ -> None)
        )

    // The writes through a port (Event.Posted).
    let posted =
        HashSet<Site>(
            p.Events
            |> List.choose (fun e ->
                match e with
                | Posted s -> Some s
                | _ -> None)
        )

    let addEdge (n: Site) (c: Site) (certainty: Certainty) =
        let readers =
            match edges.TryGetValue n with
            | true, rs -> rs
            | _ ->
                let rs = Dictionary<Site, Certainty>()
                edges[n] <- rs
                rs

        // An edge that is must on one path is must.
        match readers.TryGetValue c with
        | true, Must -> ()
        | _ -> readers[c] <- certainty

    let isPublic (k: SymbolKey) = p.IsOpen k

    // Each file's definitions, for the one a write sits in (ruling 1).
    let definedIn =
        fragments
        |> List.collect (fun f -> f.Defines)
        |> List.groupBy (fun d -> d.Span.File)
        |> dict

    let holds (span: Site) (at: Site) =
        (span.Line, span.Column) <= (at.Line, at.Column)
        && (at.EndLine, at.EndColumn) <= (span.EndLine, span.EndColumn)

    // The innermost definition whose body holds the site: of those that hold it, the last to start, then the first to
    // end. None for a name the compiler could not give, so a hint never reads " (:40)".
    let definitionHolding (at: Site) : string option =
        match definedIn.TryGetValue at.File with
        | true, ds ->
            ds
            |> List.filter (fun d -> holds d.Span at)
            |> List.sortBy (fun d -> -d.Span.Line, -d.Span.Column, d.Span.EndLine, d.Span.EndColumn)
            |> List.tryHead
            |> Option.bind (fun d -> if d.Name = "" then None else Some d.Name)
        | _ -> None

    let writes = Dictionary<Site, WriteInfo>()
    let order = ResizeArray<Site>()
    // By frames, the (computation, node) pairs of the Must edges read so far in event order: a fragment's events are in
    // the order its walk met them, and an inlined closure's events where it is applied.
    let readSoFar = Dictionary<Frame list, HashSet<Site * Site>>(HashIdentity.Structural)

    for e in p.Events do
        match e with
        | Create(site, kind, custom, certainty, frames) ->
            let many' = framesMany frames

            if certainty <> Must || frames <> [ ModuleInit ] then
                createdLater.Add site |> ignore

            match creates.TryGetValue site with
            | true, (k, c, m, n) -> creates[site] <- (k, c || custom, m || many', n + 1)
            | _ -> creates[site] <- (kind, custom, many', 1)
        | Bind(k, r) ->
            match k, r with
            | Global _, Node s when p.Definitions.ContainsKey k && not (names.ContainsKey s) ->
                names[s] <- p.Definitions[k].Name
            | _ -> ()

            // A node bound to a public value, or returned from a public function, is reachable from outside the
            // assembly.
            if isPublic k then
                escapes.UnionWith (p.Resolve r).Nodes
        | Escape(r, _, _) -> escapes.UnionWith (p.Resolve r).Nodes
        | Hands(view, value, _, _) when (p.Resolve view).Unknown -> escapes.UnionWith (p.Resolve value).Nodes
        | Lends(fn, value, _, _) when p.Unseen(p.Resolve fn) -> escapes.UnionWith (p.Resolve value).Nodes
        | Store(into, _, _, value, _) ->
            // Stored through a holder that may be unseen code's.
            if (p.Resolve into).Unknown then
                escapes.UnionWith (p.Resolve value).Nodes
        | Call(g, args, _, _, _) when not (p.Definitions.ContainsKey g) ->
            // A callee with no Definition (a skipped unit, or outside the fragments) is opaque.
            for r in List.choose id args do
                escapes.UnionWith (p.Resolve r).Nodes
        | Read(target, _, certainty, frames) ->
            for env in p.EnvsOf frames do
                let v = p.ResolveIn(env.Scope, target)
                // Several nodes, or one that may be another: each is read on some runs only.
                let one = if v.Nodes.Count = 1 && not v.Unknown then Must else May

                // The node the graph cannot name escaped, which marks it; the computation reading it is marked here.
                match env.Tracker with
                | Some c when v.Unknown || v.Nodes.IsEmpty -> readsUnknown.Add c |> ignore
                | _ -> ()

                for n in v.Nodes do
                    match env.Tracker with
                    | Some c when c = n && tables.Contains n -> ()
                    | Some c ->
                        let edge =
                            if tables.Contains n then
                                May
                            else
                                both certainty (both env.Certainty one)

                        addEdge n c edge

                        if edge = Must then
                            match readSoFar.TryGetValue frames with
                            | true, pairs -> pairs.Add((c, n)) |> ignore
                            | _ -> readSoFar[frames] <- HashSet [ c, n ]
                    | None -> ()

                    if env.Opaque then
                        unknownReaders.Add n |> ignore
        | Write(target, at, certainty, value, block, frames) ->
            let es = p.EnvsOf frames

            let v =
                es
                |> List.map (fun e ->
                    let v = p.ResolveIn(e.Scope, target)
                    { v with Unknown = v.Unknown || v.Nodes.IsEmpty })
                |> List.fold union noValues

            // One known node in every Env; with several, each is written on some runs only.
            let one = if v.Nodes.Count = 1 && not v.Unknown then Must else May

            let writer =
                let ws = es |> List.map (fun e -> e.Writer) |> List.distinct

                let computations =
                    ws
                    |> List.choose (fun w ->
                        match w with
                        | WrittenBy c -> Some c
                        | _ -> None)

                match computations with
                | [ c ] when not (List.contains WriterUnknown ws) -> Some c
                | _ -> None

            // Each read of the value resolved as the target is, in each Env: the nodes any call passes. A read with
            // no node to name may be anything, so the value is opaque.
            let resolved =
                match value with
                | AlwaysDiffers -> AlwaysDiffers
                | Computed(reads, opaque) ->
                    let vs =
                        [ for e in (if es.IsEmpty then [ outside ] else es) do
                              for r in reads -> p.ResolveIn(e.Scope, r) ]

                    let nodes = vs |> List.fold (fun (acc: Set<Site>) v -> acc + v.Nodes) Set.empty
                    let unresolved = vs |> List.exists (fun v -> v.Unknown || v.Nodes.IsEmpty)
                    Computed([ for n in nodes -> Node n ], opaque || unresolved)

            let info =
                { At = at
                  Targets = Set.toList v.Nodes
                  TargetUnknown = v.Unknown || v.Nodes.IsEmpty
                  Contexts = es |> List.map (fun e -> e.Context) |> List.distinct |> List.sort
                  Certainty = es |> List.fold (fun c e -> both c e.Certainty) (both certainty one)
                  Value = resolved
                  Writer = writer
                  Block = block
                  MayRepeat =
                    framesRepeat frames
                    || (es |> List.countBy (fun e -> e.Context) |> List.exists (fun (_, n) -> n > 1))
                  MayRunUnseen = es |> List.exists (fun e -> e.Writer = WriterUnknown)
                  ReadBefore =
                    match writer, readSoFar.TryGetValue frames with
                    | Some c, (true, pairs) -> [ for c', n in pairs do if c' = c then yield n ] |> List.sort
                    | _ -> []
                  Posted = posted.Contains at
                  In = definitionHolding at }

            match writes.TryGetValue at with
            | true, known ->
                // The same write walked more than once (a local function inlined at each call): one write that may
                // run in any of their contexts.
                let value =
                    match known.Value, info.Value with
                    | AlwaysDiffers, AlwaysDiffers -> AlwaysDiffers
                    | Computed(a, x), Computed(b, y) -> Computed(List.distinct (a @ b) |> List.sort, x || y)
                    // Not the same in every walk: neither always differs nor is proven to settle.
                    | Computed(r, _), AlwaysDiffers
                    | AlwaysDiffers, Computed(r, _) -> Computed(r, true)

                writes[at] <-
                    { known with
                        Targets = List.distinct (known.Targets @ info.Targets) |> List.sort
                        TargetUnknown = known.TargetUnknown || info.TargetUnknown
                        Contexts = List.distinct (known.Contexts @ info.Contexts) |> List.sort
                        Certainty = both known.Certainty info.Certainty
                        Value = value
                        Writer = (if known.Writer = info.Writer then known.Writer else None)
                        // Walked more than once.
                        MayRepeat = true
                        MayRunUnseen = known.MayRunUnseen || info.MayRunUnseen
                        // Read first in every walk.
                        ReadBefore =
                            if known.Writer = info.Writer then
                                known.ReadBefore |> List.filter (fun n -> List.contains n info.ReadBefore)
                            else
                                [] }
            | _ ->
                writes[at] <- info
                order.Add at
        | Named(n, name) when not (localNames.ContainsKey n) -> localNames[n] <- name
        | _ -> ()

    // Every node in a field set of an escaped type may be read or written by code the graph cannot see.
    for t in p.EscapedTypes do
        for f in p.FieldsOf t do
            escapes.UnionWith (p.Resolve(Bound(Field(t, f)))).Nodes

    // The field each node is first stored into, in source order, for its Label. A backing field X@ is the property X.
    let fieldNames = Dictionary<Site, string>()

    let stores =
        p.Events
        |> List.choose (fun e ->
            match e with
            | Store(_, _, f, value, at) -> Some(at, f, value)
            | _ -> None)
        |> List.sortBy (fun (at, _, _) -> at.File, at.Line, at.Column)

    for _, f, value in stores do
        let f = if f.EndsWith '@' then f.Substring(0, f.Length - 1) else f

        for n in (p.Resolve value).Nodes do
            if not (fieldNames.ContainsKey n) then
                fieldNames[n] <- f

    let nodes = Dictionary<Site, NodeInfo>()
    let readers = Dictionary<Site, (Site * Certainty) list>()

    for KeyValue(site, (kind, custom, many', count)) in creates do
        let name =
            match names.TryGetValue site with
            | true, n -> n
            | _ -> $"{kindName kind} at line {site.Line}"

        let label =
            if names.ContainsKey site then
                name
            else
                match fieldNames.TryGetValue site with
                | true, f -> f
                | _ ->
                    match localNames.TryGetValue site with
                    | true, l -> l
                    | _ -> name

        nodes[site] <-
            { Kind = kind
              Name = name
              // A site walked more than once runs more than once.
              Many = many' || count > 1
              Escapes = escapes.Contains site
              UnknownReaders = unknownReaders.Contains site
              ReadsUnknown = readsUnknown.Contains site
              CustomComparer = custom
              CreatedAtInit = not (createdLater.Contains site)
              Label = label }

        readers[site] <-
            match edges.TryGetValue site with
            | true, rs -> [ for KeyValue(c, certainty) in rs -> c, certainty ] |> List.sort
            | _ -> []

    // Each declared field's set, every one resolved before any unseen read is looked up: resolving one may meet a read
    // of another.
    let declared =
        p.Events
        |> List.choose (fun e ->
            match e with
            | FieldDecl(t, f, at) -> Some(t, f, at, p.Resolve(Bound(Field(t, f))))
            | _ -> None)

    let fields =
        [ for t, f, at, set in declared do
              if not set.Nodes.IsEmpty then
                  { Holder = t
                    Field = f
                    Decl = at
                    Nodes = Set.toList set.Nodes
                    Unknown = set.Unknown || p.ReadUnseen(t, f) } ]
        |> List.sortBy (fun i -> i.Decl)

    { Nodes = nodes :> IReadOnlyDictionary<_, _>
      Readers = readers :> IReadOnlyDictionary<_, _>
      Writes = [ for at in order -> writes[at] ]
      Complete = fragments |> List.forall (fun f -> not f.Opaque)
      Fields = fields }

/// The project graph of the fragments of one project whose assembly gives no friend assembly its internals.
let build (fragments: Fragment list) : ReactiveGraph = buildWith false fragments
