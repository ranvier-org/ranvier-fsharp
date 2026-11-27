/// Turns one declaration unit's typed tree into a graph Fragment of plain data (spec §6.2, §6.3).
/// What the walk cannot model becomes an unknown (an Unknown NodeRef, an Escape, or Fragment.Opaque), never nothing.
/// The walk recurses: every caller runs it on a thread with GraphHost.StackSize, never on a pool thread.
module Rfs.Reactive.Extract

open System
open System.Collections.Generic
open System.Collections.Immutable
open FSharp.Compiler.CodeAnalysis
open FSharp.Compiler.Symbols
open FSharp.Compiler.Symbols.FSharpExprPatterns
open FSharp.Compiler.Text

/// f (), or fallback when the compiler throws, as some properties of unresolved symbols do.
let private attempt (fallback: 'T) (f: unit -> 'T) : 'T =
    try
        f ()
    with _ ->
        fallback

let private isRanvierEntity (e: FSharpEntity) =
    attempt true (fun () -> e.Assembly.SimpleName = "Ranvier")

/// The current compilation's assembly has no file name; referenced assemblies have one.
let private inProjectEntity (e: FSharpEntity) =
    attempt true (fun () -> e.Assembly.FileName.IsNone)

/// A value of this entity may be a project object: equality, hashing or ToString on it may run project code.
let private mayBeProjectObject (e: FSharpEntity) =
    inProjectEntity e || attempt true (fun () -> e.IsInterface || e.TryFullName = Some "System.Object")

let private inProject (m: FSharpMemberOrFunctionOrValue) =
    attempt false (fun () -> m.Assembly.FileName.IsNone)

let private isFSharpCore (m: FSharpMemberOrFunctionOrValue) =
    attempt false (fun () -> m.Assembly.SimpleName = "FSharp.Core")

/// A module-level let value of this project (not a function or member). Other declarations read it as a getter Call.
let private moduleValue (m: FSharpMemberOrFunctionOrValue) =
    inProject m && attempt false (fun () -> m.IsValue && m.IsModuleValueOrMember && not m.IsMember)

let rec private stripAbbrev (t: FSharpType) =
    if t.IsAbbreviation then stripAbbrev t.AbbreviatedType else t

let private fullNameOf (t: FSharpType) =
    attempt None (fun () ->
        let t = stripAbbrev t
        if t.HasTypeDefinition then t.TypeDefinition.TryFullName else None)

/// The type names an entity the predicate holds for, through abbreviations, generic arguments, functions and tuples.
/// A type parameter counts as such an entity when orParameter is true.
let rec private mentions (holds: FSharpEntity -> bool) (orParameter: bool) (t: FSharpType) : bool =
    attempt true (fun () ->
        if t.IsAbbreviation then
            mentions holds orParameter t.AbbreviatedType
        elif t.IsGenericParameter then
            orParameter
        else
            (t.HasTypeDefinition && holds t.TypeDefinition)
            || Seq.exists (mentions holds orParameter) t.GenericArguments)

let private mentionsRanvier = mentions isRanvierEntity false

/// A value of this type can be a node, or a tuple or option holding one. A collection or record of nodes is not one:
/// storing a node in it is an Escape, and taking one out is Unknown.
let rec private canBeNode (t: FSharpType) : bool =
    attempt true (fun () ->
        if t.IsAbbreviation then
            canBeNode t.AbbreviatedType
        elif t.IsGenericParameter then
            true
        elif t.IsFunctionType then
            false
        elif t.IsTupleType || t.IsStructTupleType then
            Seq.exists canBeNode t.GenericArguments
        elif t.HasTypeDefinition then
            let e = t.TypeDefinition

            isRanvierEntity e
            || e.IsInterface
            || (match e.TryFullName with
                | Some "System.Object" -> true
                | Some("Microsoft.FSharp.Core.FSharpOption`1" | "Microsoft.FSharp.Core.FSharpValueOption`1") ->
                    Seq.exists canBeNode t.GenericArguments
                | _ -> false)
        else
            false)

let private touchesRanvier (model: ApiModel) (symbol: FSharpSymbol) : bool =
    attempt true (fun () ->
        match symbol with
        | :? FSharpGenericParameter -> false
        | :? FSharpMemberOrFunctionOrValue as m -> (ApiModel.roleOf model m).IsSome || mentionsRanvier m.FullType
        | :? FSharpField as f -> (f.DeclaringEntity |> Option.exists isRanvierEntity) || mentionsRanvier f.FieldType
        | :? FSharpUnionCase as u ->
            mentionsRanvier u.ReturnType
            || u.Fields |> Seq.exists (fun f -> mentionsRanvier f.FieldType)
        | :? FSharpParameter as p -> mentionsRanvier p.Type
        | :? FSharpActivePatternCase as a -> mentionsRanvier a.Group.OverallType
        | :? FSharpEntity as e -> isRanvierEntity e || (e.IsFSharpAbbreviation && mentionsRanvier e.AbbreviatedType)
        | _ -> symbol.Assembly.SimpleName = "Ranvier")

/// True only when no use is of a Ranvier symbol and no use's symbol has a type that mentions a Ranvier entity
/// (through generic arguments, function types, tuples and abbreviations). Pass the uses whose range starts in the span.
/// It is also false when the span uses a project member or module value defined outside it: a skipped unit would hide
/// that call, and with it the context the callee runs in.
let canSkip (model: ApiModel) (uses: FSharpSymbolUse[]) : bool =
    let defined =
        HashSet<FSharpSymbol>(
            uses |> Seq.filter (fun su -> su.IsFromDefinition) |> Seq.map (fun su -> su.Symbol),
            HashIdentity.Structural
        )

    let callsOut (su: FSharpSymbolUse) =
        match su.Symbol with
        | :? FSharpMemberOrFunctionOrValue as m ->
            not su.IsFromDefinition
            && inProject m
            && attempt true (fun () -> m.IsModuleValueOrMember)
            && not (defined.Contains m)
        | _ -> false

    uses |> Array.forall (fun su -> not (touchesRanvier model su.Symbol || callsOut su))

let private sameFile (file: string) (r: range) =
    String.Equals(r.FileName, file, StringComparison.OrdinalIgnoreCase)

/// Where a member or value is written in this file: its implementation location, else its declaration, else its body.
let private locationOf (file: string) (v: FSharpMemberOrFunctionOrValue) (fallback: range) : range =
    match attempt None (fun () -> v.ImplementationLocation) with
    | Some r when sameFile file r -> r
    | _ ->
        match attempt None (fun () -> Some v.DeclarationLocation) with
        | Some r when sameFile file r -> r
        | _ -> fallback

/// For each span (first line, last line), the ImplementationFile leaves (MemberOrFunctionOrValue or InitAction) whose
/// range starts inside it, in source order.
let units
    (impl: FSharpImplementationFileContents)
    (spans: (int * int)[])
    : (int * FSharpImplementationFileDeclaration list)[] =
    let leaves = ResizeArray<int * int * FSharpImplementationFileDeclaration>()

    let rec collect (d: FSharpImplementationFileDeclaration) =
        match d with
        | FSharpImplementationFileDeclaration.Entity(_, subs) -> List.iter collect subs
        | FSharpImplementationFileDeclaration.MemberOrFunctionOrValue(v, _, body) ->
            let r = locationOf impl.FileName v body.Range
            leaves.Add(r.StartLine, r.StartColumn, d)
        | FSharpImplementationFileDeclaration.InitAction action ->
            leaves.Add(action.Range.StartLine, action.Range.StartColumn, d)

    List.iter collect impl.Declarations
    let ordered = leaves |> Seq.sortBy (fun (l, c, _) -> l, c) |> Seq.toArray

    spans
    |> Array.map (fun (first, last) -> first, [ for l, _, d in ordered do if l >= first && l <= last then d ])

/// What a local name stands for during the walk.
type private Named =
    /// Bind events were emitted under this key; the name reads as Bound key.
    | LBound of SymbolKey
    /// The name stands for this flow directly: a parameter, a tuple, a closure, a beta-reduced argument.
    | LFlow of Flow
    /// A function of a let rec: it was walked once as an opaque lambda, and applying it is opaque.
    | LRecFn

/// What an expression's value may carry. Fn holds compiler objects, and lives only during the walk.
and private Flow =
    | Refs of NodeRef list
    | Tup of Flow list
    /// A lambda not run yet, with the scope it closes over. Id tells closure instances apart.
    | Fn of lambda: FSharpExpr * env: ImmutableDictionary<FSharpMemberOrFunctionOrValue, Named> * id: int

type private Env = ImmutableDictionary<FSharpMemberOrFunctionOrValue, Named>

type private Ctx =
    { Frames: Frame list
      Certainty: Certainty
      /// The straight-line block a write is in: a body, branch, loop body or handler.
      Block: Site
      Env: Env }

let private isEnvValue (ctx: Ctx) (e: FSharpExpr) =
    match e with
    | Value v -> ctx.Env.ContainsKey v
    | _ -> false

let private lambdaParts (e: FSharpExpr) =
    match e with
    | Lambda(p, b) -> Some(p, b)
    | DebugPoint(_, Lambda(p, b)) -> Some(p, b)
    | _ -> None

/// A write's value being walked: the nodes it reads, and whether it runs code other than FSharp.Core and reads.
type private ValueScope() =
    member val Reads: NodeRef list = [] with get, set
    member val Opaque = false with get, set

let private core = "Microsoft.FSharp.Core.Operators."

let private coreKey (m: FSharpMemberOrFunctionOrValue) =
    attempt "" (fun () ->
        (match m.DeclaringEntity with
         | Some e -> e.FullName + "."
         | None -> "")
        + m.CompiledName)

let private passThrough =
    set
        [ core + "Identity"
          core + "Box"
          core + "Unbox"
          "Microsoft.FSharp.Core.LanguagePrimitives.IntrinsicFunctions.UnboxGeneric"
          "Microsoft.FSharp.Core.LanguagePrimitives.IntrinsicFunctions.UnboxFast" ]

let private isOption (t: FSharpType) =
    match fullNameOf t with
    | Some("Microsoft.FSharp.Core.FSharpOption`1" | "Microsoft.FSharp.Core.FSharpValueOption`1") -> true
    | _ -> false

let private integral =
    set
        [ "System.SByte"; "System.Byte"; "System.Int16"; "System.UInt16"; "System.Int32"; "System.UInt32"
          "System.Int64"; "System.UInt64"; "System.IntPtr"; "System.UIntPtr" ]

let rec private strip (e: FSharpExpr) =
    match e with
    | DebugPoint(_, x) -> strip x
    | _ -> e

let private isNonzeroInt (e: FSharpExpr) =
    match strip e with
    | Const(v, _) ->
        match v with
        | :? int32 as i -> i <> 0
        | :? int64 as i -> i <> 0L
        | :? int16 as i -> i <> 0s
        | :? sbyte as i -> i <> 0y
        | :? byte as i -> i <> 0uy
        | :? uint16 as i -> i <> 0us
        | :? uint32 as i -> i <> 0u
        | :? uint64 as i -> i <> 0UL
        | :? nativeint as i -> i <> 0n
        | :? unativeint as i -> i <> 0un
        | _ -> false
    | _ -> false

/// A range as a Site, with the caller's spelling of the path when the range is in that file.
let private siteIn (file: string) (r: range) : Site =
    { File = (if sameFile file r then file else r.FileName)
      Line = r.StartLine
      Column = r.StartColumn
      EndLine = r.EndLine
      EndColumn = r.EndColumn }

let private keyOf (file: string) (m: FSharpMemberOrFunctionOrValue) : SymbolKey =
    match attempt "" (fun () -> m.XmlDocSig) with
    | "" -> Local(siteIn file (attempt Range.range0 (fun () -> m.DeclarationLocation)))
    | sig' -> Global sig'

/// Accessible outside the assembly: public, inside public entities only.
let private isPublic (m: FSharpMemberOrFunctionOrValue) =
    let rec entityPublic (e: FSharpEntity) =
        e.Accessibility.IsPublic
        && (match e.DeclaringEntity with
            | Some p -> entityPublic p
            | None -> true)

    attempt true (fun () ->
        m.Accessibility.IsPublic
        && (match m.DeclaringEntity with
            | Some e -> entityPublic e
            | None -> true))

let private isEntryPoint (m: FSharpMemberOrFunctionOrValue) =
    attempt false (fun () ->
        m.Attributes
        |> Seq.exists (fun a -> a.AttributeType.TryFullName = Some "Microsoft.FSharp.Core.EntryPointAttribute"))

let private noLocals: Env =
    ImmutableDictionary.Create<FSharpMemberOrFunctionOrValue, Named>(HashIdentity.Structural)

type private Walker(model: ApiModel, file: string) =
    let events = ResizeArray<Event>()
    let mutable opaque = false
    let mutable nextFn = 0
    /// Applications of local closures walked inline; past it, applying one is opaque.
    let mutable inlineBudget = 512
    /// Closures walked as opaque lambdas, by closure and frames, with what each walk read: a write's value that uses
    /// the closure again gets those reads.
    let walkedOpaque = Dictionary<int * Frame list, ValueScope>()
    let values = Stack<ValueScope>()
    /// The argument flows each target of the enclosing decision trees receives, innermost tree on top.
    let targets = Stack<ResizeArray<Flow list>[]>()

    let site = siteIn file

    let emit (e: Event) = events.Add e

    let callsOpaque () =
        for v in values do
            v.Opaque <- true

    let branch (ctx: Ctx) (x: FSharpExpr) =
        { ctx with
            Certainty = May
            Block = site x.Range }

    let describe (e: FSharpExpr) =
        attempt "an expression the walk does not resolve" (fun () ->
            match e with
            | Call(_, m, _, _, _) -> "the result of " + m.DisplayName
            | Application _ -> "the result of a function value"
            | Value v -> "the value " + v.DisplayName
            | FSharpFieldGet(_, _, f) -> "the field " + f.Name
            | _ -> "an expression the walk does not resolve")

    member _.Events = events

    member _.Opaque
        with get () = opaque
        and set v = opaque <- v

    /// The flow of e. Type rule: a value the walk cannot resolve whose type can hold a node is Unknown.
    member w.Walk(ctx: Ctx, e: FSharpExpr) : Flow =
        match w.WalkCore(ctx, e) with
        | Refs [] when not (isEnvValue ctx e) && attempt true (fun () -> canBeNode e.Type) -> Refs [ Unknown(describe e) ]
        | f -> f

    member w.WalkCore(ctx: Ctx, e: FSharpExpr) : Flow =
        let at () = site e.Range
        let discard (x: FSharpExpr) = w.Walk(ctx, x) |> ignore

        match e with
        | DebugPoint(_, x)
        | TypeLambda(_, x)
        | Coerce(_, x) -> w.Walk(ctx, x)
        | Value v -> w.ValueOf(ctx, v)
        | Const _
        | DefaultValue _
        | ThisValue _
        | BaseValue _
        | WitnessArg _ -> Refs []
        | Lambda _ -> Fn(e, ctx.Env, w.NextFn())
        | Let((v, b, _), body) -> w.Walk(w.BindLocal(ctx, v, w.Walk(ctx, b)), body)
        | LetRec(binds, body) ->
            let inner = w.BindRec(ctx, [ for v, _, _ in binds -> v ], [ for _, b, _ in binds -> b ])
            w.Walk(inner, body)
        | Sequential(a, b) ->
            discard a
            w.Walk(ctx, b)
        | IfThenElse(c, t, f) ->
            discard c
            w.Union(ctx, [ w.Walk(branch ctx t, t); w.Walk(branch ctx f, f) ])
        | DecisionTree(d, ts) -> w.DecisionTree(ctx, d, ts)
        | DecisionTreeSuccess(i, args) ->
            let flows = args |> List.map (fun a -> w.Walk(ctx, a))

            if targets.Count > 0 then
                let received = targets.Peek()

                if i < received.Length then
                    received[i].Add flows

            Refs []
        | Call(obj, m, typeArgs, methodArgs, args) -> w.Call(ctx, e, obj, m, typeArgs @ methodArgs, args)
        | NewObject(ctor, _, args) ->
            match ApiModel.roleOf model ctor with
            | None when inProject ctor -> w.ProjectCall(ctx, at (), None, ctor, args, true)
            | _ -> w.OpaqueCall(ctx, at (), None, args)
        | Application(f, _, args) ->
            let ff = w.Walk(ctx, f)
            w.Apply(ctx, at (), ff, args |> List.map (fun a -> w.Walk(ctx, a)))
        | NewTuple(_, args) -> Tup [ for a in args -> w.Walk(ctx, a) ]
        | TupleGet(_, i, x) ->
            match w.Walk(ctx, x) with
            | Tup items when i < items.Length -> items[i]
            | f -> Refs(w.RefsOf(ctx, f))
        | NewUnionCase(t, _, [ x ]) when isOption t -> w.Walk(ctx, x)
        | UnionCaseGet(x, t, _, _) when isOption t -> w.Walk(ctx, x)
        | NewUnionCase(_, _, args)
        | NewRecord(_, args)
        | NewAnonRecord(_, args)
        | NewArray(_, args)
        | ILAsm(_, _, args) -> w.EscapeArgs(ctx, at (), args)
        | UnionCaseGet(x, _, _, _)
        | UnionCaseTest(x, _, _)
        | UnionCaseTag(x, _)
        | AnonRecordGet(x, _, _)
        | TypeTest(_, x) ->
            discard x
            Refs []
        | FSharpFieldGet(obj, _, _)
        | ILFieldGet(obj, _, _) ->
            Option.iter discard obj
            Refs []
        | FSharpFieldSet(obj, _, _, x)
        | ILFieldSet(obj, _, _, x) ->
            Option.iter discard obj
            w.Escape(ctx, at (), w.Walk(ctx, x))
            Refs []
        | ValueSet(v, x) ->
            w.Assign(ctx, v, x)
            Refs []
        | AddressOf x ->
            // A byref to a local: the callee may store any value in it.
            match strip x with
            | Value v ->
                match ctx.Env.TryGetValue v with
                | true, LBound key -> emit (Bind(key, Unknown "a byref to it was taken"))
                | _ -> ()
            | _ -> ()

            w.Walk(ctx, x)
        | AddressSet(a, x) ->
            discard a
            w.Escape(ctx, at (), w.Walk(ctx, x))
            Refs []
        | WhileLoop(guard, body, _) ->
            let loop = { ctx with Frames = Loop :: ctx.Frames }
            w.Walk(loop, guard) |> ignore
            w.Walk(branch loop body, body) |> ignore
            Refs []
        | FastIntegerForLoop(lo, hi, body, _, _, _) ->
            discard lo
            discard hi
            let loop = { ctx with Frames = Loop :: ctx.Frames }

            let inner =
                match body with
                | Lambda(_, b) -> b
                | b -> b

            w.Walk(branch loop inner, inner) |> ignore
            Refs []
        | TryWith(body, _, filter, _, handler, _, _) ->
            let fb = w.Walk(ctx, body)
            w.Walk(branch ctx filter, filter) |> ignore
            w.Union(ctx, [ fb; w.Walk(branch ctx handler, handler) ])
        | TryFinally(body, fin, _, _) ->
            let fb = w.Walk(ctx, body)
            discard fin
            fb
        | NewDelegate(_, x) ->
            w.Escape(ctx, at (), w.Walk(ctx, x))
            Refs []
        | Quote x ->
            // Quoted code runs only where something evaluates it: opaque, and what it names escapes.
            opaque <- true
            callsOpaque ()
            w.OpaqueBody(ctx, at (), x, ctx.Env)
            Refs []
        | ObjectExpr(_, baseCall, overrides, interfaces) ->
            callsOpaque ()
            discard baseCall
            let before = events.Count

            for o in overrides @ List.collect snd interfaces do
                w.OpaqueBody(ctx, at (), o.Body, ctx.Env)

            // An object expression that captures a node: its methods run where the walk cannot see.
            if events.Count > before then
                opaque <- true

            Refs []
        | TraitCall(_, name, _, _, _, args) ->
            callsOpaque ()
            let refs = args |> List.collect (fun a -> w.RefsOf(ctx, w.Walk(ctx, a)))
            w.EscapeRefs(ctx, at (), refs)

            if not refs.IsEmpty then
                emit (Read(Unknown("trait call " + name), at (), May, ctx.Frames))

            Refs []
        | _ ->
            // A form this walk does not model: anything inside may run, and any node in it escapes.
            callsOpaque ()

            for x in e.ImmediateSubExpressions do
                w.Escape(ctx, at (), w.Walk({ ctx with Certainty = May }, x))

            Refs []

    member w.ValueOf(ctx: Ctx, v: FSharpMemberOrFunctionOrValue) : Flow =
        match ctx.Env.TryGetValue v with
        | true, LBound key -> Refs [ Bound key ]
        | true, LFlow f -> f
        | true, LRecFn -> Refs []
        | _ when moduleValue v && attempt true (fun () -> canBeNode v.FullType) -> Refs [ Bound(keyOf file v) ]
        | _ -> Refs []

    member w.BindLocal(ctx: Ctx, v: FSharpMemberOrFunctionOrValue, flow: Flow) : Ctx =
        let key () =
            Local(site (attempt Range.range0 (fun () -> v.DeclarationLocation)))

        let local =
            match flow with
            | _ when attempt false (fun () -> v.IsMutable) ->
                let k = key ()

                for r in w.RefsOf(ctx, flow) do
                    emit (Bind(k, r))

                LBound k
            | Refs [] -> LFlow flow
            | Refs rs ->
                let k = key ()

                for r in List.distinct rs do
                    emit (Bind(k, r))

                LBound k
            | Tup _
            | Fn _ -> LFlow flow

        { ctx with Env = ctx.Env.SetItem(v, local) }

    member w.BindRec(ctx: Ctx, binds: FSharpMemberOrFunctionOrValue list, exprs: FSharpExpr list) : Ctx =
        let env = binds |> List.fold (fun (env: Env) v -> env.SetItem(v, LRecFn)) ctx.Env
        let inner = { ctx with Env = env }

        for b in exprs do
            match lambdaParts b with
            | Some _ -> w.RefsOf(inner, Fn(b, env, w.NextFn())) |> ignore
            | None -> w.Escape(inner, site b.Range, w.Walk(inner, b))

        inner

    member _.NextFn() =
        nextFn <- nextFn + 1
        nextFn

    member w.Assign(ctx: Ctx, v: FSharpMemberOrFunctionOrValue, x: FSharpExpr) : unit =
        let flow = w.Walk(ctx, x)

        match ctx.Env.TryGetValue v with
        | true, LBound key ->
            for r in w.RefsOf(ctx, flow) do
                emit (Bind(key, r))
        | false, _ when moduleValue v ->
            for r in w.RefsOf(ctx, flow) do
                emit (Bind(keyOf file v, r))
        | _ -> w.Escape(ctx, site x.Range, flow)

    member w.Union(ctx: Ctx, flows: Flow list) : Flow =
        match flows with
        | [] -> Refs []
        | [ f ] -> f
        | _ ->
            let tuples =
                flows
                |> List.choose (fun f ->
                    match f with
                    | Tup items -> Some items
                    | _ -> None)

            match tuples with
            | first :: _ when tuples.Length = flows.Length && tuples |> List.forall (fun t -> t.Length = first.Length) ->
                Tup [ for i in 0 .. first.Length - 1 -> w.Union(ctx, tuples |> List.map (fun t -> t[i])) ]
            | _ -> Refs(flows |> List.collect (fun f -> w.RefsOf(ctx, f)) |> List.distinct)

    member w.DecisionTree(ctx: Ctx, d: FSharpExpr, ts: (FSharpMemberOrFunctionOrValue list * FSharpExpr) list) : Flow =
        let received = Array.init ts.Length (fun _ -> ResizeArray<Flow list>())
        targets.Push received

        try
            w.Walk(ctx, d) |> ignore
        finally
            targets.Pop() |> ignore

        let results =
            ts
            |> List.mapi (fun i (vars, body) ->
                let bound =
                    vars
                    |> List.indexed
                    |> List.fold
                        (fun c (j, v) ->
                            let flows = [ for args in received[i] do if j < args.Length then args[j] ]
                            w.BindLocal(c, v, w.Union(c, flows)))
                        (branch ctx body)

                w.Walk(bound, body))

        w.Union(ctx, results)

    /// The nodes a flow carries. A closure in it may be run by whoever gets the value: it is walked as an opaque lambda.
    member w.RefsOf(ctx: Ctx, flow: Flow) : NodeRef list =
        match flow with
        | Refs rs -> rs
        | Tup items -> items |> List.collect (fun f -> w.RefsOf(ctx, f))
        | Fn(lambda, env, id) ->
            match walkedOpaque.TryGetValue((id, ctx.Frames)) with
            | true, walked ->
                for v in values do
                    v.Reads <- walked.Reads @ v.Reads
                    v.Opaque <- v.Opaque || walked.Opaque
            | _ ->
                let rec body (e: FSharpExpr) =
                    match e with
                    | Lambda(_, b) -> body b
                    | _ -> e

                let walked = ValueScope()
                walkedOpaque[(id, ctx.Frames)] <- walked
                values.Push walked

                try
                    w.OpaqueBody(ctx, site lambda.Range, body lambda, env)
                finally
                    values.Pop() |> ignore

            []

    /// Walks code that runs where the walk cannot see, any number of times: a Lambda frame, May, its result escapes.
    member w.OpaqueBody(ctx: Ctx, at: Site, body: FSharpExpr, env: Env) : unit =
        let inner =
            { Frames = Lambda at :: ctx.Frames
              Certainty = May
              Block = site body.Range
              Env = env }

        w.Escape(inner, site body.Range, w.Walk(inner, body))

    member w.EscapeRefs(ctx: Ctx, at: Site, refs: NodeRef list) : unit =
        for r in List.distinct refs do
            match r with
            // An unknown value's nodes escaped where they were stored.
            | Unknown _ -> ()
            | _ -> emit (Escape(r, at, ctx.Frames))

    member w.Escape(ctx: Ctx, at: Site, flow: Flow) : unit = w.EscapeRefs(ctx, at, w.RefsOf(ctx, flow))

    member w.Apply(ctx: Ctx, at: Site, f: Flow, args: Flow list) : Flow =
        match f, args with
        | _, [] -> f
        | Fn(lambda, env, _), a :: rest when inlineBudget > 0 ->
            match strip lambda with
            | Lambda(p, body) ->
                // A local closure applied here runs here: beta-reduce, in the caller's frames.
                inlineBudget <- inlineBudget - 1
                let result = w.Walk({ ctx with Env = env.SetItem(p, LFlow a) }, body)
                w.Apply(ctx, at, result, rest)
            | _ -> w.ApplyOpaque(ctx, at, f, args)
        | _ -> w.ApplyOpaque(ctx, at, f, args)

    /// A function value the walk cannot see into: it may keep or use its arguments.
    member w.ApplyOpaque(ctx: Ctx, at: Site, f: Flow, args: Flow list) : Flow =
        callsOpaque ()
        w.Escape(ctx, at, f)

        for a in args do
            w.Escape(ctx, at, a)

        Refs []

    member w.Call
        (
            ctx: Ctx,
            e: FSharpExpr,
            obj: FSharpExpr option,
            m: FSharpMemberOrFunctionOrValue,
            typeArgs: FSharpType list,
            args: FSharpExpr list
        ) : Flow =
        let at = site e.Range

        match ApiModel.roleOf model m with
        | Some role -> w.Ranvier(ctx, e, at, obj, args, role)
        | None when isFSharpCore m -> w.Core(ctx, e, at, obj, m, typeArgs, args)
        | None when obj.IsNone && args.IsEmpty && moduleValue m -> w.ValueOf(ctx, m)
        | None when inProject m && not (attempt true (fun () -> m.IsDispatchSlot)) ->
            w.ProjectCall(ctx, at, obj, m, args, false)
        | None -> w.OpaqueCall(ctx, at, obj, args)

    /// Code outside the project and FSharp.Core: node arguments escape, lambda arguments become Lambda frames.
    member w.OpaqueCall(ctx: Ctx, at: Site, obj: FSharpExpr option, args: FSharpExpr list) : Flow =
        callsOpaque ()
        w.EscapeArgs(ctx, at, Option.toList obj @ args)

    member w.Core
        (
            ctx: Ctx,
            e: FSharpExpr,
            at: Site,
            obj: FSharpExpr option,
            m: FSharpMemberOrFunctionOrValue,
            typeArgs: FSharpType list,
            args: FSharpExpr list
        ) : Flow =
        let key = coreKey m

        match key, args with
        | k, [ x; f ] when k = core + "op_PipeRight" ->
            let fx = w.Walk(ctx, x)
            w.Apply(ctx, at, w.Walk(ctx, f), [ fx ])
        | k, [ f; x ] when k = core + "op_PipeLeft" ->
            let ff = w.Walk(ctx, f)
            w.Apply(ctx, at, ff, [ w.Walk(ctx, x) ])
        | k, _ when k = core + "Ignore" ->
            for a in args do
                w.Walk(ctx, a) |> ignore

            Refs []
        | k, [ x ] when passThrough.Contains k -> w.Walk(ctx, x)
        | k, [ x ] when k = core + "Fst" || k = core + "Snd" ->
            match w.Walk(ctx, x) with
            | Tup [ a; b ] -> if k = core + "Fst" then a else b
            | f -> Refs(w.RefsOf(ctx, f))
        | k, [ a; b ] when k = core + "op_BooleanAnd" || k = core + "op_BooleanOr" ->
            w.Walk(ctx, a) |> ignore
            w.Walk({ ctx with Certainty = May }, b) |> ignore
            Refs []
        | _ ->
            // An FSharp.Core call given a project type, obj, an interface or a type parameter may run project code
            // (equality, hashing, ToString, operators).
            let types = attempt [] (fun () -> e.Type :: [ for a in args -> a.Type ])

            if (typeArgs @ types) |> List.exists (mentions mayBeProjectObject true) then
                callsOpaque ()

            w.EscapeArgs(ctx, at, Option.toList obj @ args)

    member w.EscapeArgs(ctx: Ctx, at: Site, args: FSharpExpr list) : Flow =
        for a in args do
            w.Escape(ctx, at, w.Walk(ctx, a))

        Refs []

    /// A call to a project function: a Call event that Join follows. A node passed to a parameter whose declared type
    /// does not mention Ranvier (generic, obj, SRTP) also escapes: such a callee may be skipped or opaque to the walk.
    member w.ProjectCall
        (ctx: Ctx, at: Site, obj: FSharpExpr option, m: FSharpMemberOrFunctionOrValue, args: FSharpExpr list, stores: bool)
        : Flow =
        callsOpaque ()
        let key = keyOf file m
        let all = Option.toList obj @ args

        let declared =
            let ps =
                attempt [] (fun () -> [ for g in m.CurriedParameterGroups do for p in g -> Some p.Type ])

            let ps = if obj.IsSome then None :: ps else ps
            if ps.Length = all.Length then ps else List.replicate all.Length None

        let argRefs =
            List.zip all declared
            |> List.mapi (fun i (a, declaredType) ->
                match w.Walk(ctx, a) with
                | Fn(lambda, _, _) as f ->
                    emit (LambdaArg(site lambda.Range, key, i, ctx.Frames))
                    w.RefsOf(ctx, f) |> ignore
                    None
                | f ->
                    let refs = w.RefsOf(ctx, f) |> List.distinct
                    // A function value passed on (a Param of the caller): the callee may run it anywhere.
                    let isFunction = attempt true (fun () -> (stripAbbrev a.Type).IsFunctionType)
                    let typed = declaredType |> Option.exists mentionsRanvier && not isFunction

                    match refs with
                    | [] -> None
                    | [ r ] ->
                        if stores || not typed then
                            w.EscapeRefs(ctx, at, refs)

                        Some r
                    | _ ->
                        w.EscapeRefs(ctx, at, refs)
                        Some(Unknown "an argument that may be one of several nodes"))

        emit (Call(key, argRefs, at, ctx.Certainty, ctx.Frames))
        Refs []

    member w.Ranvier(ctx: Ctx, e: FSharpExpr, at: Site, obj: FSharpExpr option, args: FSharpExpr list, role: Role) : Flow =
        let receiver () =
            match obj with
            | Some o -> w.RefsOf(ctx, w.Walk(ctx, o)) |> List.distinct
            | None -> []

        let others (skip: int option) =
            args
            |> List.iteri (fun i a ->
                if Some i <> skip then
                    w.Escape(ctx, at, w.Walk(ctx, a)))

        match role with
        | Creates(kind, slots, custom) ->
            emit (Create(at, kind, custom, ctx.Frames))
            callsOpaque ()
            w.EscapeRefs(ctx, at, receiver ())

            args
            |> List.iteri (fun i a ->
                match slots |> List.tryFind (fun (j, _) -> j = i) with
                // The computation's value is kept in the node.
                | Some(_, slot) -> w.Escape(ctx, at, w.Slot(ctx, at, true, slot, a))
                | None -> w.Escape(ctx, at, w.Walk(ctx, a)))

            if fullNameOf e.Type = Some "Microsoft.FSharp.Core.Unit" then
                Refs []
            else
                Refs [ Node at ]
        | ReadsTracked
        | ReadsUntracked ->
            let target = receiver ()
            others None
            let frames = if role = ReadsUntracked then Untracked :: ctx.Frames else ctx.Frames
            w.Reads(ctx, at, frames, target)
            Refs []
        | WritesValue ->
            let target = receiver ()

            match List.tryLast args with
            | Some value -> w.WriteTo(ctx, at, target, value, None)
            | None -> w.Writes(ctx, at, target, Computed([], true))

            Refs []
        | Updates ->
            match args with
            | [ s; f ] ->
                let target = w.RefsOf(ctx, w.Walk(ctx, s)) |> List.distinct
                w.Reads(ctx, at, Untracked :: ctx.Frames, target)

                match w.Walk(ctx, f) with
                | Fn(lambda, env, _) when (lambdaParts lambda).IsSome ->
                    // f runs now, in the caller's frames, on the target's current value.
                    let p, body = (lambdaParts lambda).Value
                    w.WriteTo({ ctx with Env = env }, at, target, body, Some p)
                | other ->
                    callsOpaque ()
                    w.Escape(ctx, at, other)
                    w.Writes(ctx, at, target, Computed([], true))
            | _ -> w.OpaqueCall(ctx, at, obj, args) |> ignore

            Refs []
        | Scope(index, slot) ->
            w.EscapeRefs(ctx, at, receiver ())
            others (Some index)

            match List.tryItem index args with
            | Some a ->
                let result = w.Slot(ctx, at, false, slot, a)

                if slot = Slot.Deferred then
                    w.Escape(ctx, at, result)
                    Refs []
                else
                    result
            | None -> Refs []
        | NoNodeEffect ->
            for a in Option.toList obj @ args do
                w.Walk(ctx, a) |> ignore

            Refs []
        | Opaque -> w.OpaqueCall(ctx, at, obj, args)

    /// Runs a lambda argument of a Ranvier call in its slot's frames, and gives its result.
    member w.Slot(ctx: Ctx, at: Site, inCreate: bool, slot: Slot, a: FSharpExpr) : Flow =
        let argSite = site a.Range

        let frames, certainty, keepsBlock =
            match slot with
            | Slot.Tracked -> Tracked(at, true) :: ctx.Frames, Must, false
            | Slot.TrackedMay -> Tracked(at, false) :: ctx.Frames, May, false
            // A create call's untracked slot runs later, inside the node's own run, on some runs only.
            | Slot.Untracked when inCreate -> Untracked :: Tracked(at, false) :: ctx.Frames, May, false
            | Slot.Untracked -> Untracked :: ctx.Frames, ctx.Certainty, true
            | Slot.Batch when inCreate -> Batched :: Tracked(at, false) :: ctx.Frames, May, false
            | Slot.Batch -> Batched :: ctx.Frames, ctx.Certainty, false
            | Slot.RunsNow -> ctx.Frames, ctx.Certainty, true
            | Slot.Deferred -> Untracked :: Lambda argSite :: ctx.Frames, May, false

        match w.Walk(ctx, a) with
        | Fn(lambda, env, _) ->
            let body =
                match strip lambda with
                | Lambda(_, b) -> b
                | b -> b

            let inner =
                { Frames = frames
                  Certainty = certainty
                  Block = (if keepsBlock then ctx.Block else site body.Range)
                  Env = env }

            w.Walk(inner, body)
        | other ->
            // A computation that is not a lambda here: what it reads is unknown.
            callsOpaque ()

            if frames |> List.exists (fun f -> f.IsTracked) then
                emit (Read(Unknown "a computation given as a function value", argSite, May, frames))

            w.Escape(ctx, argSite, other)
            Refs []

    member w.Reads(ctx: Ctx, at: Site, frames: Frame list, targets: NodeRef list) : unit =
        let read r certainty =
            emit (Read(r, at, certainty, frames))

            for v in values do
                v.Reads <- r :: v.Reads

        match targets with
        | [] -> read (Unknown "an unresolved node") May
        | [ r ] -> read r ctx.Certainty
        | rs ->
            for r in rs do
                read r May

    member w.Writes(ctx: Ctx, at: Site, targets: NodeRef list, value: WrittenValue) : unit =
        // A write inside a write's value: that value is not a plain computation.
        callsOpaque ()
        let write r certainty = emit (Write(r, at, certainty, value, ctx.Block, ctx.Frames))

        match targets with
        | [] -> write (Unknown "an unresolved node") May
        | [ r ] -> write r ctx.Certainty
        | rs ->
            for r in rs do
                write r May

    /// Walks the written value, then emits the write. own is Signal.update's argument, the target's current value.
    member w.WriteTo
        (ctx: Ctx, at: Site, targets: NodeRef list, valueExpr: FSharpExpr, own: FSharpMemberOrFunctionOrValue option)
        : unit =
        let scope = ValueScope()
        values.Push scope

        let result =
            try
                w.Walk(ctx, valueExpr)
            finally
                values.Pop() |> ignore

        // A node written as a value is kept in the target.
        w.Escape(ctx, at, result)

        let value =
            match targets with
            | [ t ] when not t.IsUnknown && w.AlwaysDiffers(ctx, t, valueExpr, own) -> AlwaysDiffers
            | _ -> Computed(List.distinct (List.rev scope.Reads), scope.Opaque)

        w.Writes(ctx, at, targets, value)

    /// The target's own value plus or minus a nonzero integer literal, `not` of it, or an item consed onto it.
    member w.AlwaysDiffers
        (ctx: Ctx, target: NodeRef, valueExpr: FSharpExpr, own: FSharpMemberOrFunctionOrValue option)
        : bool =
        let rec refsOf (x: FSharpExpr) =
            match strip x with
            | Coerce(_, y) -> refsOf y
            | Value v ->
                match ctx.Env.TryGetValue v with
                | true, LBound k -> [ Bound k ]
                | true, LFlow(Refs rs) -> rs
                | true, _ -> []
                | _ -> if moduleValue v then [ Bound(keyOf file v) ] else []
            | Call(None, m, _, _, []) when moduleValue m -> [ Bound(keyOf file m) ]
            | _ -> []

        let isOwn (x: FSharpExpr) =
            match strip x with
            | Value v -> own |> Option.exists (fun o -> o.Equals v)
            | Call(Some o, m, _, _, _) ->
                (match ApiModel.roleOf model m with
                 | Some(ReadsTracked | ReadsUntracked) ->
                     List.contains (attempt "" (fun () -> m.CompiledName)) [ "get_Value"; "get_Peek"; "Peek" ]
                 | _ -> false)
                && refsOf o = [ target ]
            | _ -> false

        attempt false (fun () ->
            match strip valueExpr with
            | Call(None, m, _, _, [ a; b ]) when isFSharpCore m ->
                let k = coreKey m
                let plus = k = core + "op_Addition"

                (plus || k = core + "op_Subtraction")
                && (fullNameOf valueExpr.Type |> Option.exists integral.Contains)
                && ((isOwn a && isNonzeroInt b) || (plus && isNonzeroInt a && isOwn b))
            | Call(None, m, _, _, [ a ]) when isFSharpCore m && coreKey m = core + "Not" -> isOwn a
            | NewUnionCase(t, uc, [ _; tail ]) when fullNameOf t = Some "Microsoft.FSharp.Collections.FSharpList`1" ->
                uc.CompiledName = "Cons" && isOwn tail
            | _ -> false)

    /// A top-level member, function or value: its body under Body (or ModuleInit), and its Definition.
    member w.Declaration
        (v: FSharpMemberOrFunctionOrValue, curried: FSharpMemberOrFunctionOrValue list list, body: FSharpExpr)
        : Definition =
        let key = keyOf file v
        let ps = List.concat curried
        let isFunction = not ps.IsEmpty || attempt false (fun () -> v.IsMember)

        // A function-typed parameter flows too: applying, storing or passing it on is an Escape of it.
        let env =
            ps
            |> List.indexed
            |> List.fold
                (fun (env: Env) (i, p) ->
                    if attempt true (fun () -> canBeNode p.FullType || (stripAbbrev p.FullType).IsFunctionType) then
                        env.SetItem(p, LFlow(Refs [ Param(key, i) ]))
                    else
                        env)
                noLocals

        let ctx =
            { Frames = (if isFunction && not (isEntryPoint v) then [ Body key ] else [ ModuleInit ])
              Certainty = Must
              Block = site body.Range
              Env = env }

        let result = w.Walk(ctx, body)

        if isFunction then
            // A call's result has no NodeRef: a node returned from a function escapes.
            w.Escape(ctx, site body.Range, result)
        else
            for r in w.RefsOf(ctx, result) |> List.distinct do
                emit (Bind(key, r))

        { Key = key
          Name = attempt "" (fun () -> v.DisplayName)
          Params = ps.Length
          Public = isPublic v
          Site = site (locationOf file v body.Range) }

    member w.Init(action: FSharpExpr) : unit =
        let ctx =
            { Frames = [ ModuleInit ]
              Certainty = Must
              Block = site action.Range
              Env = noLocals }

        w.Walk(ctx, action) |> ignore

/// The fragment of one unit: its leaves, from Extract.units, walked in order. A leaf the walk fails on makes the
/// fragment Opaque. Run it on a thread with GraphHost.StackSize.
let extract (model: ApiModel) (file: string) (startLine: int) (leaves: FSharpImplementationFileDeclaration list) : Fragment =
    let w = Walker(model, file)
    let defines = ResizeArray<Definition>()

    let rec leaf (d: FSharpImplementationFileDeclaration) =
        try
            match d with
            | FSharpImplementationFileDeclaration.MemberOrFunctionOrValue(v, curried, body) ->
                defines.Add(w.Declaration(v, curried, body))
            | FSharpImplementationFileDeclaration.InitAction action -> w.Init action
            | FSharpImplementationFileDeclaration.Entity(_, subs) -> List.iter leaf subs
        with _ ->
            w.Opaque <- true

    List.iter leaf leaves

    { File = file
      StartLine = startLine
      Events = List.ofSeq w.Events
      Defines = List.ofSeq defines
      Opaque = w.Opaque }
