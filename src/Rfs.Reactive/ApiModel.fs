namespace Rfs.Reactive

open System.Collections.Generic
open FSharp.Compiler.Symbols

/// How a lambda argument of a Ranvier call runs.
// Frame has Tracked and Untracked cases in the same namespace.
[<RequireQualifiedAccess>]
type Slot =
    /// Tracked, and runs on every evaluation.
    | Tracked
    /// Tracked, but may run on some evaluations only.
    | TrackedMay
    | Untracked
    | Batch
    /// Runs before the call returns, in the caller's tracking context.
    | RunsNow
    /// Runs before the call returns on some runs only, in the caller's tracking context: a handler.
    | MayRunNow
    /// Runs before the call returns at least once, in the caller's tracking context: a while loop's guard.
    | LoopGuard
    /// Runs before the call returns any number of times, in the caller's tracking context: a loop's body.
    | Loop
    /// Runs later, outside the call.
    | Deferred

/// What a call to a Ranvier member does to the graph.
type Role =
    | Creates of NodeKind * lambdaSlots: (int * Slot) list * customComparer: bool
    | ReadsTracked
    | ReadsUntracked
    | WritesValue
    /// Signal.update: an untracked read then a write.
    | Updates
    /// batch, untrack, createRoot, runWithOwner, onCleanup, and a scope builder's Run over its Delay lambda.
    | Scope of lambda: int * Slot
    /// Its value is its argument's at that index, a lambda included: a builder's Delay, Return or ReturnFrom.
    | PassesThrough of int
    /// A builder member that runs its lambda arguments before it returns, each in its slot (Combine, While, For,
    /// TryWith, TryFinally, Using). Its value is what they return; its other arguments escape, as a Scope's do.
    | Runs of lambdaSlots: (int * Slot) list
    /// A bind on a token that reads nothing (root.owner). The continuation at that index runs now, in the caller's
    /// frames, and its parameter, the token's value, is not a node.
    | BindsToken of continuation: int
    /// getOwner, tryGetOwner, a CE builder value, a builder's Zero, root.owner.
    | NoNodeEffect
    /// A Ranvier member this release does not model.
    | Opaque

/// Roles of the Ranvier core API, keyed by DeclaringEntity.FullName + "." + CompiledName. A CE builder member is keyed
/// by its overload, the key then its first parameter's type in parentheses (ApiModel.overloadOf), so an overload the
/// table does not list is Opaque. A key is listed plain or by overload, never both.
type ApiModel = { Roles: IReadOnlyDictionary<string, Role> }

module ApiModel =
    let private api name = "Ranvier.Api." + name

    /// Every node type with a value accessor, by full name.
    let private nodeTypes =
        [ "Ranvier.Signal`1"
          "Ranvier.AsyncSource`1"
          "Ranvier.Memo`1"
          "Ranvier.AsyncMemo`1"
          "Ranvier.Boundary`1"
          "Ranvier.Editable`1"
          "Ranvier.StreamMemo`1"
          "Ranvier.Timed`1" ]

    /// Full names of the Ranvier types whose values are graph nodes: the types above, Effect, INode, and the projection
    /// and collection nodes. Any other Ranvier type (an owner, a journal, an exception) is not a node.
    let nodeTypeNames: Set<string> =
        set (
            nodeTypes
            @ [ "Ranvier.Effect"
                "Ranvier.INode"
                "Ranvier.Projection`2"
                "Ranvier.Lookup`2"
                "Ranvier.KeyedCollection`2"
                "Ranvier.Grouping`3" ]
        )

    let private table: (string * Role) list =
        let creates names kind slots custom =
            [ for n in names -> api n, Creates(kind, slots, custom) ]

        let tracked0 = [ 0, Slot.Tracked ]
        let tracked1 = [ 1, Slot.Tracked ]

        let accessors =
            [ for t in nodeTypes do
                  yield t + ".get_Value", ReadsTracked
                  yield t + ".get_TryValue", ReadsTracked
                  yield t + ".TryValue", ReadsTracked
                  yield t + ".get_Peek", ReadsUntracked
                  yield t + ".Peek", ReadsUntracked
                  yield t + ".set_Value", WritesValue ]

        // The fourteen Ranvier.CE builder values; dispatch takes the graph. What a CE does is in its builder's members.
        let builderValues =
            [ for b in
                  [ "signal"; "memo"; "effect"; "asyncMemo"; "stream"; "editable"; "draft"; "boundary"; "row"
                    "cleanup"; "batched"; "untracked"; "root"; "dispatch" ] ->
                  "Ranvier.CE.Builders." + b, NoNodeEffect ]

        // A scope builder's members, keyed by overload. A CE is Run(Delay(fun () -> body)): Run is the scope, over the
        // lambda Delay passes through. unitStep is the type of Combine's first part; delayed is the type of a delayed
        // body, which Run, TryWith and TryFinally take: a lambda, or the GraphDelayed and OwnerDelayed of g { } and
        // o { }. The node builders (memo, effect, ...) and dispatch are not listed: their members are Opaque.
        let scopeBuilder (entity: string) (unitStep: string) (delayed: string) (run: Slot) (own: (string * Role) list) =
            let shared =
                [ "Zero()", NoNodeEffect
                  "Delay(fun)", PassesThrough 0
                  $"Combine({unitStep})", Runs [ 1, Slot.RunsNow ]
                  "While(fun)", Runs [ 0, Slot.LoopGuard; 1, Slot.Loop ]
                  $"TryWith({delayed})", Runs [ 0, Slot.RunsNow; 1, Slot.MayRunNow ]
                  $"TryFinally({delayed})", Runs [ 0, Slot.RunsNow; 1, Slot.RunsNow ]
                  "Using('T)", Runs [ 1, Slot.RunsNow ]
                  "For(System.Collections.Generic.IEnumerable`1)", Runs [ 1, Slot.Loop ]
                  $"Run({delayed})", Scope(0, run) ]

            [ for m, role in shared @ own -> "Ranvier.CE." + entity + "." + m, role ]

        let unitStep = "Microsoft.FSharp.Core.Unit"
        let returns = [ "Return('T)", PassesThrough 0; "ReturnFrom('T)", PassesThrough 0 ]

        let scopeBuilders =
            scopeBuilder "BatchedBuilder" unitStep "fun" Slot.Batch returns
            @ scopeBuilder "UntrackedBuilder" unitStep "fun" Slot.Untracked returns
            @ scopeBuilder "CleanupBuilder" unitStep "fun" Slot.Deferred []
            // root changes only the owner: its body runs now, in the caller's tracking.
            @ scopeBuilder
                "RootBuilder"
                "Ranvier.Internal.RootFire"
                "fun"
                Slot.RunsNow
                [ "Return('T)", PassesThrough 0
                  "get_owner()", NoNodeEffect
                  "Bind(Ranvier.Internal.RootOwnerToken)", BindsToken 1
                  "BindReturn(Ranvier.Internal.RootOwnerToken)", BindsToken 1 ]
            @ scopeBuilder "GraphCeExtensions.Graph" unitStep "Ranvier.Internal.GraphDelayed`1" Slot.RunsNow returns
            @ scopeBuilder "GraphCeExtensions.Owner" unitStep "Ranvier.Internal.OwnerDelayed`1" Slot.RunsNow returns

        creates [ "createSignal" ] Signal [] false
        @ creates [ "createSignalWithComparer" ] Signal [] true
        @ creates [ "createMemo"; "createMemoWith"; "createOptionMemo" ] Memo tracked0 false
        @ creates [ "createMemoWithComparer"; "createOwningMemoWithComparer" ] Memo tracked1 true
        @ creates [ "createEffect"; "createEffectNode" ] Effect tracked0 false
        @ creates [ "createEffectOn" ] Effect [ 0, Slot.Tracked; 1, Slot.Untracked ] false
        @ creates [ "createEffectOnWithComparer" ] Effect [ 1, Slot.Tracked; 2, Slot.Untracked ] true
        @ creates [ "createAsync"; "createAsyncWith" ] AsyncValue [ 0, Slot.TrackedMay ] false
        @ creates [ "createAsyncWithPolicy"; "createOwningAsyncWithPolicy" ] AsyncValue [ 1, Slot.TrackedMay ] false
        @ creates [ "createSuspense" ] Boundary [ 0, Slot.TrackedMay; 1, Slot.TrackedMay ] false
        @ creates [ "createErrorBoundary" ] Boundary [ 0, Slot.TrackedMay; 1, Slot.TrackedMay ] false
        @ creates
            [ "createBoundary" ]
            Boundary
            [ 0, Slot.TrackedMay; 1, Slot.TrackedMay; 2, Slot.TrackedMay ]
            false
        @ creates [ "createEditable"; "createDraft" ] Editable [ 0, Slot.TrackedMay ] false
        // 0.2.4's split creators: read is the tracked key, and compute or start runs on an unequal key, untracked.
        @ creates [ "createMemoOn"; "createMemoWithOn" ] Memo [ 0, Slot.Tracked; 1, Slot.Untracked ] false
        @ creates
            [ "createMemoOnWithComparer"; "createOwningMemoOnWithComparer" ]
            Memo
            [ 1, Slot.Tracked; 2, Slot.Untracked ]
            true
        @ creates
            [ "createAsyncOn"; "createAsyncWithOn"; "createStreamOn" ]
            AsyncValue
            [ 0, Slot.Tracked; 1, Slot.Deferred ]
            false
        @ creates
            [ "createAsyncOnWithPolicy"; "createOwningAsyncOnWithPolicy" ]
            AsyncValue
            [ 1, Slot.Tracked; 2, Slot.Deferred ]
            false
        @ creates
            [ "createStreamFoldOn" ]
            AsyncValue
            [ 1, Slot.Deferred; 2, Slot.Tracked; 3, Slot.Deferred ]
            false
        @ [ api "untrack", Scope(0, Slot.Untracked)
            api "batch", Scope(0, Slot.Batch)
            // RunRoot changes only the owner: the body runs now, in the caller's tracking.
            api "createRoot", Scope(0, Slot.RunsNow)
            api "runWithOwner", Scope(1, Slot.RunsNow)
            api "onCleanup", Scope(0, Slot.Deferred)
            api "getOwner", NoNodeEffect
            api "tryGetOwner", NoNodeEffect
            // module Signal carries ModuleSuffix beside type Signal<'T>: FCS names it SignalModule.
            "Ranvier.SignalModule.update", Updates
            "Ranvier.IReactive`1.ReadTracked", ReadsTracked
            "Ranvier.ITryReactive`1.ReadTryTracked", ReadsTracked ]
        @ accessors
        @ builderValues
        @ scopeBuilders

    /// The roles of Ranvier core.
    let core: ApiModel =
        { Roles = dict table |> Dictionary |> fun d -> d :> IReadOnlyDictionary<string, Role> }

    let rec private spell (t: FSharpType) =
        if t.IsAbbreviation then spell t.AbbreviatedType
        elif t.IsFunctionType then "fun"
        elif t.IsGenericParameter then "'T"
        elif t.HasTypeDefinition then defaultArg t.TypeDefinition.TryFullName "?"
        else "?"

    /// The key of the member's overload: key, then in parentheses its first parameter's type. That is the type's full
    /// name (System.Collections.Generic.IEnumerable`1), fun for a function, 'T for a type parameter whatever its name,
    /// and nothing when the member has no parameter but unit: Ranvier.CE.BatchedBuilder.Zero().
    let overloadOf (key: string) (mfv: FSharpMemberOrFunctionOrValue) : string =
        let first =
            try
                match [ for g in mfv.CurriedParameterGroups do for p in g -> spell p.Type ] with
                | []
                | [ "Microsoft.FSharp.Core.Unit" ] -> ""
                | t :: _ -> t
            with _ ->
                // No overload key holds it: the member is Opaque unless the table lists its plain key.
                "?"

        key + "(" + first + ")"

    /// None: not a Ranvier member. Some Opaque: a Ranvier member, or an overload of one, not in the table.
    let roleOf (model: ApiModel) (mfv: FSharpMemberOrFunctionOrValue) : Role option =
        let isRanvier =
            try
                mfv.Assembly.SimpleName = "Ranvier"
            with _ ->
                false

        if not isRanvier then
            None
        else
            let key =
                match mfv.DeclaringEntity with
                | Some e -> e.FullName + "." + mfv.CompiledName
                | None -> mfv.CompiledName

            match model.Roles.TryGetValue key with
            | true, role -> Some role
            | _ ->
                match model.Roles.TryGetValue(overloadOf key mfv) with
                | true, role -> Some role
                | _ -> Some Opaque
