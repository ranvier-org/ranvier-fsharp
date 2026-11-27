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
    /// batch, untrack, createRoot, runWithOwner, onCleanup.
    | Scope of lambda: int * Slot
    /// getOwner, tryGetOwner.
    | NoNodeEffect
    /// A Ranvier member this release does not model.
    | Opaque

/// Roles of the Ranvier core API, keyed by DeclaringEntity.FullName + "." + CompiledName.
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
        @ [ api "untrack", Scope(0, Slot.Untracked)
            api "batch", Scope(0, Slot.Batch)
            api "createRoot", Scope(0, Slot.Untracked)
            api "runWithOwner", Scope(1, Slot.RunsNow)
            api "onCleanup", Scope(0, Slot.Deferred)
            api "getOwner", NoNodeEffect
            api "tryGetOwner", NoNodeEffect
            // module Signal carries ModuleSuffix beside type Signal<'T>: FCS names it SignalModule.
            "Ranvier.SignalModule.update", Updates ]
        @ accessors

    /// The roles of Ranvier core.
    let core: ApiModel =
        { Roles = dict table |> Dictionary |> fun d -> d :> IReadOnlyDictionary<string, Role> }

    /// None: not a Ranvier member. Some Opaque: a Ranvier member not in the table.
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
            | _ -> Some Opaque
