namespace Rfs.Reactive

open System.Collections.Generic

/// A source range: 1-based lines, 0-based columns, as FCS gives them. File is the full path.
type Site =
    { File: string
      Line: int
      Column: int
      EndLine: int
      EndColumn: int }

/// The kind of reactive node a create call makes.
type NodeKind =
    | Signal
    | Memo
    | Effect
    | AsyncValue
    | Boundary
    | Editable
    /// A Ranvier.View binding lambda: Ranvier.View runs it in a tracked computation of each mounted instance. Or a bridge
    /// of Ranvier 0.2.6 (bindSignalTo, bindMemoTo, SignalPort.bindSignal, SignalPort.bindMemo), a Ranvier Binding that
    /// reads its source and posts its value to its target in each flush.
    | Binding

/// Whether an event happens on every run of its code (Must) or only on some paths (May).
type Certainty =
    | Must
    | May

/// A project function or value. Global: FSharpMemberOrFunctionOrValue.XmlDocSig. Local: its definition site.
type SymbolKey =
    | Global of string
    | Local of Site
    /// The field set of (holder type key, field name): every value the project stores into that field of any value of the type.
    | Field of holder: string * field: string
    /// What a project function returns, when its declared return type is a holder type.
    | Returns of SymbolKey
    /// The instances of type T that Ranvier.View hands to the bindings, handlers and hooks of templates over T.
    | InstanceOf of typeKey: string
    /// The props values given to components over 'props = P.
    | PropsOf of typeKey: string

/// What an expression that names a node resolves to, before the project join.
type NodeRef =
    /// A create call in this project.
    | Node of Site
    /// A let-bound value or captured name; Join resolves it.
    | Bound of SymbolKey
    /// A parameter, flattened index over curried and tupled groups. Param(Local l, 0) is the first parameter of the
    /// lambda at l, walked as code the graph cannot see: what its unseen callers give, and the instances Lends gives it.
    | Param of fn: SymbolKey * index: int
    | Unknown of why: string
    /// A holder value of this type built in the project: a record or anonymous-record construction, a project class's constructor.
    | Holder of typeKey: string
    /// x.F, with x of holder type T: the field set of (T, F), plus unknown when x may be a value from unseen code, or
    /// when the field can be set from outside the assembly and T escapes.
    | FieldRead of from: NodeRef * holder: string * field: string * settable: bool
    /// A template, part or component over key built by the project with a checked Ranvier.View release: key is
    /// InstanceOf T for a template or part over T, PropsOf P for a Component<P>. It proves the value built; it names no
    /// node.
    | ViewOf of key: SymbolKey

/// The code an event runs inside, innermost first.
type Frame =
    /// A tracked slot of the create call at that site, or the body of the node CE that creates its node there.
    | Tracked of computation: Site * runsEveryTime: bool
    /// untrack and untracked { }, Peek scope, createEffectOn act, onCleanup and cleanup { } bodies, a node CE's code
    /// after a reactive bind, and the bodies of asyncMemo and stream.
    | Untracked
    /// batch (fun () -> ...).
    | Batched
    /// A lambda not given to a Ranvier slot.
    | Lambda of Site
    /// A project function body.
    | Body of SymbolKey
    /// A module-level do or let. A file's initialisation runs on first access to its values, which may be inside a
    /// computation, a batch or code outside the project: its context is TopLevel or unknown.
    | ModuleInit
    /// The condition or body of a for or while loop: what runs inside may run more than once. Its context is the frame outside it.
    | Loop
    /// The body of the [<EntryPoint>] function: the program starts there, outside any computation (TopLevel).
    | EntryPoint
    /// A Ranvier.View event handler's body: it runs later, untracked, outside any batch and tracked body, any number of times.
    | Handler of Site

type WrittenValue =
    /// The target's own value (.Value, .Peek or Signal.update's argument) plus or minus a nonzero integer literal,
    /// `not` of it, or an item consed onto it.
    | AlwaysDiffers
    /// Any other value: the nodes it reads, and whether it calls code outside the project and FSharp.Core operators.
    | Computed of reads: NodeRef list * opaque: bool

type Event =
    /// certainty: Must when the create runs on every run of its enclosing code.
    | Create of node: Site * kind: NodeKind * customComparer: bool * certainty: Certainty * frames: Frame list
    | Bind of SymbolKey * NodeRef
    | Read of target: NodeRef * at: Site * certainty: Certainty * frames: Frame list
    | Write of
        target: NodeRef *
        at: Site *
        certainty: Certainty *
        value: WrittenValue *
        block: Site *
        frames: Frame list
    | Call of callee: SymbolKey * args: NodeRef option list * at: Site * certainty: Certainty * frames: Frame list
    /// A lambda passed to a project function.
    | LambdaArg of lambda: Site * callee: SymbolKey * index: int * frames: Frame list
    /// Given to opaque code, stored, returned from public.
    | Escape of target: NodeRef * at: Site * frames: Frame list
    /// A store of value into field of holder type, through the holder reference into (Holder T for a construction).
    | Store of into: NodeRef * holder: string * field: string * value: NodeRef * at: Site
    /// Outside code reaches the values of key (InstanceOf T or PropsOf P) when by is Public: by's value or result type
    /// mentions TemplateView<T> or Component<P>.
    | Exposes of by: SymbolKey * key: SymbolKey
    /// value is handed to the template, part or component view (props to a component, an instance to a template): it
    /// escapes when view may be one the project did not build.
    | Hands of view: NodeRef * value: NodeRef * at: Site * frames: Frame list
    /// Ranvier.View gives value (an instance) as the first argument of the function value fn, a parameter of the
    /// enclosing function: value escapes unless fn may be only lambdas given to that parameter, whose first parameter
    /// then denotes it too.
    | Lends of fn: NodeRef * value: NodeRef * at: Site * frames: Frame list
    /// Holder type sub is a project class with the project class baseType among its bases: `this` in the constructor and
    /// members of baseType may be a sub, so when baseType escapes, sub escapes with it.
    | Extends of sub: string * baseType: string
    /// The node created at that site is a MemoTable: one memo node for all its keys. Each key's slot compares the values
    /// it computes and reads what the body reads for that key only, so a read of the table is a may edge. A read by the
    /// table's own body is no edge: the union of its keys' reads already covers it.
    | Table of node: Site
    /// The write at that site goes through its target's port: Post, or a bridge. On the target graph's thread it runs
    /// inline, as a write of Value does; off it, it is queued and coalesces with later posts into one drain.
    | Posted of write: Site
    /// A local let binds the create at node: its name, for NodeInfo.Label.
    | Named of node: Site * name: string
    /// A field of a holder entity the file declares, whose type can be a node or a holder.
    | FieldDecl of holder: string * field: string * at: Site

type Definition =
    { Key: SymbolKey
      /// Its display name; a constructor's is its type's.
      Name: string
      Params: int
      /// Callable from code outside the project graph: accessible outside the assembly, or a member reached through
      /// dispatch (an override, an interface implementation). Its callers include unknown ones.
      Public: bool
      /// Not Public, but accessible to the whole assembly (internal, inside entities that are public or internal): a
      /// friend assembly (InternalsVisibleTo) can call it.
      Internal: bool
      Site: Site
      /// The declaration's body: a write inside it sits in this definition.
      Span: Site }

type Fragment =
    { File: string
      /// The unit's first line when extracted: Fragment.rebase moves every Site of this file by the difference.
      StartLine: int
      Events: Event list
      Defines: Definition list
      /// The unit contains code this release cannot model (a quotation, an object expression capturing a node).
      Opaque: bool }

module Fragment =
    /// Moves every Site of the fragment's file by newStartLine minus the fragment's StartLine, SymbolKey.Local sites included.
    let rebase (newStartLine: int) (fragment: Fragment) : Fragment =
        let delta = newStartLine - fragment.StartLine

        if delta = 0 then
            fragment
        else
            let file = fragment.File

            let site (s: Site) =
                if s.File = file then
                    { s with
                        Line = s.Line + delta
                        EndLine = s.EndLine + delta }
                else
                    s

            let rec key k =
                match k with
                | Global _
                | Field _
                | InstanceOf _
                | PropsOf _ -> k
                | Local s -> Local(site s)
                | Returns f -> Returns(key f)

            let rec nodeRef r =
                match r with
                | Node s -> Node(site s)
                | Bound k -> Bound(key k)
                | Param(fn, i) -> Param(key fn, i)
                | FieldRead(from, t, f, settable) -> FieldRead(nodeRef from, t, f, settable)
                | ViewOf k -> ViewOf(key k)
                | Unknown _
                | Holder _ -> r

            let frame f =
                match f with
                | Tracked(s, every) -> Tracked(site s, every)
                | Lambda s -> Lambda(site s)
                | Body k -> Body(key k)
                | Handler s -> Handler(site s)
                | Untracked
                | Batched
                | ModuleInit
                | Loop
                | EntryPoint -> f

            let frames = List.map frame

            let written w =
                match w with
                | AlwaysDiffers -> w
                | Computed(reads, opaque) -> Computed(List.map nodeRef reads, opaque)

            let event e =
                match e with
                | Create(n, kind, custom, c, fs) -> Create(site n, kind, custom, c, frames fs)
                | Bind(k, r) -> Bind(key k, nodeRef r)
                | Read(t, at, c, fs) -> Read(nodeRef t, site at, c, frames fs)
                | Write(t, at, c, v, block, fs) -> Write(nodeRef t, site at, c, written v, site block, frames fs)
                | Call(callee, args, at, c, fs) ->
                    Call(key callee, List.map (Option.map nodeRef) args, site at, c, frames fs)
                | LambdaArg(l, callee, i, fs) -> LambdaArg(site l, key callee, i, frames fs)
                | Escape(t, at, fs) -> Escape(nodeRef t, site at, frames fs)
                | Store(into, t, f, v, at) -> Store(nodeRef into, t, f, nodeRef v, site at)
                | Exposes(by, k) -> Exposes(key by, key k)
                | Hands(view, value, at, fs) -> Hands(nodeRef view, nodeRef value, site at, frames fs)
                | Lends(fn, value, at, fs) -> Lends(nodeRef fn, nodeRef value, site at, frames fs)
                | Extends _ -> e
                | Table n -> Table(site n)
                | Posted w -> Posted(site w)
                | Named(n, name) -> Named(site n, name)
                | FieldDecl(t, f, at) -> FieldDecl(t, f, site at)

            let definition (d: Definition) =
                { d with
                    Key = key d.Key
                    Site = site d.Site
                    Span = site d.Span }

            { fragment with
                StartLine = newStartLine
                Events = List.map event fragment.Events
                Defines = List.map definition fragment.Defines }

/// Where a write runs, which decides when the effects it wakes run (spec §6.2, call context). A tracked body enclosing
/// the write, in its function or in a caller's context, wins over a batch (spec §3).
type Context =
    /// Outside any batch and tracked body: the write flushes on its own.
    | TopLevel
    /// Inside batch and no tracked body: the flush waits for the batch to end. A batch in the write's own body counts
    /// even when the body's callers are unseen.
    | InBatch
    /// Inside the tracked body of the computation at that site, batch or not: the flush waits for the current update to
    /// end.
    | InTracked of Site
    /// Reached from code the graph cannot see: a public function's callers, or a lambda given to opaque code.
    | UnknownContext

/// One abstract node: a create call site.
type NodeInfo =
    { Kind: NodeKind
      /// The module value it is created into, else its kind and line ("signal at line 6"). Diagnostics name the node
      /// by it.
      Name: string
      /// The call site may run more than once, so the node stands for many instances.
      Many: bool
      /// A reference to it reaches code the graph cannot see, which may read, write or keep it. Readers may lack an
      /// edge from it: a read through opaque code or through an unknown reference is not an edge.
      Escapes: bool
      /// A tracked read of it may run in a computation the graph cannot see: in a lambda given to opaque code, or in
      /// a function called from outside the project.
      UnknownReaders: bool
      /// The computation has a tracked read whose node the project graph cannot resolve: in its body, through a call,
      /// or through a parameter that resolves to Unknown. It may be woken by nodes its Readers edges do not show.
      ReadsUnknown: bool
      CustomComparer: bool
      /// Every create of it runs at module initialisation, on every run of it, outside any function, lambda or loop.
      /// In an exe every file's initialisation runs before the entry point, so the node exists before any write that
      /// runs at top level.
      CreatedAtInit: bool
      /// The name hints show (design §5.3 Names): the module value, else the field it is first stored into (source
      /// order, without a backing field's @), else the local let, else Name. Name itself is unchanged.
      Label: string }

type WriteInfo =
    { At: Site
      /// The nodes it may write; empty with TargetUnknown: an unknown target.
      Targets: Site list
      /// The target may be a node the graph cannot name.
      TargetUnknown: bool
      /// Every context the write may run in, through calls, sorted.
      Contexts: Context list
      /// Must when the write happens on every run of its enclosing body, in every context, to one known target.
      Certainty: Certainty
      /// After Join every read in a Computed value is a Node site, resolved as the target is, in each context: every
      /// node any call passes. A read Join cannot resolve to a node makes the value opaque.
      Value: WrittenValue
      /// The computation whose tracked body the write runs in, through calls too. None when there is none, or when
      /// it may be more than one, or one the graph cannot see.
      Writer: Site option
      Block: Site
      /// The write may run more than once in one run of its enclosing code: under a loop or a lambda, in a function
      /// called more than once, or walked in more than one environment of the same context.
      MayRepeat: bool
      /// The write may run in code the graph cannot see: a closure handed to opaque code, or a function called from
      /// outside the project. A batch around the write hides it from Contexts, but not from here.
      MayRunUnseen: bool
      /// The nodes Writer reads on every run before the write, in the same frames as the write (the same body, with no
      /// call or lambda between), in every walk of it: when the write runs, the run already depends on them. Empty
      /// when Writer is None.
      ReadBefore: Site list
      /// The write goes through its target's port (Event.Posted). The graph cannot see which thread it runs on, so it
      /// cannot pin when the write flushes, nor whether a later post coalesces with it.
      Posted: bool
      /// The innermost definition whose Span holds At (ruling 1).
      In: string option }

/// A field a project holder entity declares (Event.FieldDecl), with the nodes its field set holds.
type FieldInfo =
    { Holder: string
      /// The field set's key, as Store names it (a backing field keeps its @).
      Field: string
      Decl: Site
      /// The nodes in the field set (Bound(Field(Holder, Field))), sorted.
      Nodes: Site list
      /// The field set resolves unknown, or a read of (Holder, Field) somewhere in the project was unseen by the
      /// FieldRead rule (Join.fs ResolveIn: unknown holder, holder not a project-built Holder, settable and escaped).
      Unknown: bool }

type ReactiveGraph =
    { Nodes: IReadOnlyDictionary<Site, NodeInfo>
      /// Tracked edges: node -> each computation that reads it, and the edge's certainty
      Readers: IReadOnlyDictionary<Site, (Site * Certainty) list>
      Writes: WriteInfo list
      /// False when any fragment is Opaque.
      Complete: bool
      /// Every FieldDecl with at least one node, sorted by Decl.
      Fields: FieldInfo list }
