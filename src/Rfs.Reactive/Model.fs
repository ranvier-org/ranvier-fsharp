namespace Rfs.Reactive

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

/// Whether an event happens on every run of its code (Must) or only on some paths (May).
type Certainty =
    | Must
    | May

/// A project function or value. Global: FSharpMemberOrFunctionOrValue.XmlDocSig. Local: its definition site.
type SymbolKey =
    | Global of string
    | Local of Site

/// What an expression that names a node resolves to, before the project join.
type NodeRef =
    /// A create call in this project.
    | Node of Site
    /// A let-bound value or captured name; Join resolves it.
    | Bound of SymbolKey
    /// A parameter, flattened index over curried and tupled groups.
    | Param of fn: SymbolKey * index: int
    | Unknown of why: string

/// The code an event runs inside, innermost first.
type Frame =
    /// A tracked slot of the create call at that site.
    | Tracked of computation: Site * runsEveryTime: bool
    /// untrack, Peek scope, createEffectOn act, createRoot body.
    | Untracked
    /// batch (fun () -> ...).
    | Batched
    /// A lambda not given to a Ranvier slot.
    | Lambda of Site
    /// A project function body.
    | Body of SymbolKey
    /// A module-level do or let, or an entry point.
    | ModuleInit
    /// The condition or body of a for or while loop: what runs inside may run more than once. Its context is the frame outside it.
    | Loop

type WrittenValue =
    /// The target's own value (.Value, .Peek or Signal.update's argument) plus or minus a nonzero integer literal,
    /// `not` of it, or an item consed onto it.
    | AlwaysDiffers
    /// Any other value: the nodes it reads, and whether it calls code outside the project and FSharp.Core operators.
    | Computed of reads: NodeRef list * opaque: bool

type Event =
    | Create of node: Site * kind: NodeKind * customComparer: bool * frames: Frame list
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

type Definition =
    { Key: SymbolKey
      Name: string
      Params: int
      Public: bool
      Site: Site }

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

            let key k =
                match k with
                | Global _ -> k
                | Local s -> Local(site s)

            let nodeRef r =
                match r with
                | Node s -> Node(site s)
                | Bound k -> Bound(key k)
                | Param(fn, i) -> Param(key fn, i)
                | Unknown _ -> r

            let frame f =
                match f with
                | Tracked(s, every) -> Tracked(site s, every)
                | Lambda s -> Lambda(site s)
                | Body k -> Body(key k)
                | Untracked
                | Batched
                | ModuleInit
                | Loop -> f

            let frames = List.map frame

            let written w =
                match w with
                | AlwaysDiffers -> w
                | Computed(reads, opaque) -> Computed(List.map nodeRef reads, opaque)

            let event e =
                match e with
                | Create(n, kind, custom, fs) -> Create(site n, kind, custom, frames fs)
                | Bind(k, r) -> Bind(key k, nodeRef r)
                | Read(t, at, c, fs) -> Read(nodeRef t, site at, c, frames fs)
                | Write(t, at, c, v, block, fs) -> Write(nodeRef t, site at, c, written v, site block, frames fs)
                | Call(callee, args, at, c, fs) ->
                    Call(key callee, List.map (Option.map nodeRef) args, site at, c, frames fs)
                | LambdaArg(l, callee, i, fs) -> LambdaArg(site l, key callee, i, frames fs)
                | Escape(t, at, fs) -> Escape(nodeRef t, site at, frames fs)

            let definition (d: Definition) =
                { d with
                    Key = key d.Key
                    Site = site d.Site }

            { fragment with
                StartLine = newStartLine
                Events = List.map event fragment.Events
                Defines = List.map definition fragment.Defines }
