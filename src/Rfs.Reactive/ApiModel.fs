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

/// What a node builder's CE makes (spec §6.3.1).
[<RequireQualifiedAccess>]
type Ce =
    /// A node of this kind, created at Run, whose body runs inside it in this slot: Tracked (memo, effect), TrackedMay
    /// (editable, draft, boundary, as their create functions' slots are) or Untracked (asyncMemo, stream, of which only
    /// the let! reads are tracked).
    | Node of NodeKind * Slot
    /// signal: its body runs once, now, in the caller's frames, and gives the signal's initial value.
    | Signal
    /// row: no node. The CE's value is its Delay lambda, a reader that runs wherever it is called.
    | Reader
    /// bridge target { } (0.2.6): an effect created at Run, whose body runs as memo's does, and which posts the body's
    /// value to target, the builder's port, when it differs from the last one posted.
    | Bridge

/// Where a node builder's Run runs the CE's header, For over the custom operations, with any statement written before
/// the first of them.
[<RequireQualifiedAccess>]
type HeaderRuns =
    /// The delayed type has no header.
    | Nowhere
    /// Run calls d () itself, once, in the caller's frames, and gives the node the body: let cfg = d ().
    | AtRun
    /// The node calls d (), header included, as its body: fun () -> (d ()).Body().
    | InNode

/// What a call to a Ranvier member does to the graph.
type Role =
    | Creates of NodeKind * lambdaSlots: (int * Slot) list * customComparer: bool
    | ReadsTracked
    /// A read of the node at that argument index, not the receiver, tracked or not: MemoTable.get, tryGet and tryRead
    /// key table (tracked) and MemoTable.evict key table (untracked), whose table is argument 1; ReadOnlySignal.get,
    /// tryRead (tracked) and peek (untracked), whose source is argument 0.
    | ReadsArg of source: int * tracked: bool
    | ReadsUntracked
    | WritesValue
    /// Signal.update: an untracked read then a write. The target is the argument typed Signal: the first in 0.2.6,
    /// the second in 0.2.7.
    | Updates
    /// batch, untrack, createRoot, runWithOwner, onCleanup, and a scope builder's Run over its Delay lambda.
    | Scope of lambda: int * Slot
    /// Its value is its argument's at that index, a lambda included: a builder's Delay, Return or ReturnFrom.
    | PassesThrough of int
    /// A builder member that runs its lambda arguments before it returns, each in its slot (Combine, While, For,
    /// TryWith, TryFinally, Using). Its value is what they return; its other arguments escape, as a Scope's do.
    | Runs of lambdaSlots: (int * Slot) list
    /// A bind on a token that reads nothing (root.owner; in a node CE previous, previousOr, cancellationToken and
    /// memoTable.key). The continuation at that index runs now, in the caller's frames (in a node CE, where the bind
    /// runs), and its parameter, the token's value, is not a node. Closed: the continuation runs after tracking closes,
    /// as a reactive bind's does (memoTable's BindReturn on the key, TableRunner.RunClosed).
    | BindsToken of continuation: int * closed: bool
    /// getOwner, tryGetOwner, Graph.Current, a CE builder value, a builder's Zero and Yield, root.owner, a token's value
    /// (memo.previous), and the custom operations that change no read (owning, policy, node).
    | NoNodeEffect
    /// A node builder's Run (spec §6.3.1). Over its Delay lambda it is the CE. Bound: the extension Run, whose top
    /// step is a reactive bind, and whose prefix runs once at Run in the caller's frames too.
    | RunsCe of Ce * bound: bool
    /// A node builder's member. It has this role only when called on the builder of a CE whose Run(Delay ...) the walk
    /// recognised; anywhere else it is Opaque.
    | InCe of Role
    /// In a node CE: Bind or BindReturn on a node, an and! carrier or a wrapper. The CE's node reads the source,
    /// argument 0, and the continuation, argument 1, runs after the read, untracked, on the value read.
    | BindsSource
    /// In a node CE: MergeSources, the carrier of an and!, whose value is both its arguments'.
    | Merges
    /// In memo: return! m, a read of m by the CE's node. When it ends the probe of a bound Run, Run's value is m.
    | ReturnsMemo
    /// In a node CE: For over a header, which is not a loop. Argument 0 is the header: the custom operations, with any
    /// statement written before them. Argument 1 is the CE's body. Where the header runs is up to the Run overload
    /// (HeaderRuns).
    | Configures
    /// In a node CE: the comparer and option custom operations.
    | SetsComparer
    /// In a node CE: a header operation whose lambda at that index the CE's node runs, in that slot. In boundary,
    /// pending and failed (TrackedMay: tracked, on some runs); in memoTable, maxWeight's weigh and stamp's stampOf
    /// (Tracked) and onCycle's recover (Untracked). Comparer: the operation sets the node's cutoff.
    | RunsInNode of lambda: int * slot: Slot * comparer: bool
    /// debounced, throttled and their kin: a timer stands between the source and the readers of the node they make.
    /// Opaque, and so is any CE that uses one.
    | TimerGated
    /// withComparer, tryRead and Signal.readOnly: the value is the argument's at that index. Comparer: withComparer,
    /// which gives the CE that binds it a custom key comparer; outside a node CE it is Opaque.
    | Wraps of source: int * comparer: bool
    /// The value is the receiver's: a port or a read-only handle is its signal (Signal.CreatePort, SignalPort.Signal,
    /// Signal.AsReadOnly), and a bridge builder is its target's port (BridgeBuilder.Port).
    | WrapsReceiver
    /// ISignalTarget.ResolvePort (None: the receiver) and bridge (Some 0): the target's port, which is the target when
    /// its static type is Signal or SignalPort. A project class may implement ISignalTarget with a ResolvePort of its own:
    /// with any other target the call is Opaque.
    | ResolvesPort of target: int option
    /// Signal.Post and SignalPort.Post (None: the receiver), Signal.post and SignalPort.post (Some 1): a write of the
    /// target through its port, whose value is the other argument (Event.Posted).
    | Posts of target: int option
    /// bindSignalTo, bindMemoTo, SignalPort.bindSignal and SignalPort.bindMemo: a Binding created at the call, as Ranvier
    /// makes, which reads argument 0 and posts its value to argument 1 on every run. A memo's write is May: nothing is
    /// posted while the memo is pending or failed.
    | Bridges of write: Certainty
    /// A Ranvier member this release does not model. Called where tracking may be on, it is an unknown read of the
    /// computation it runs in.
    | Opaque

/// Roles of the Ranvier core API, keyed by DeclaringEntity.FullName + "." + CompiledName. A CE builder member is keyed
/// by its overload, the key then its first parameter's type in parentheses (ApiModel.overloadOf), so an overload the
/// table does not list is Opaque. A key is listed plain or by overload, never both.
type ApiModel = { Roles: IReadOnlyDictionary<string, Role> }

module ApiModel =
    let private api name = "Ranvier.Api." + name

    /// The header state of a CE with a timing operation (debounce, throttle, ...). A node builder's Run whose delayed
    /// type carries it puts a timer between the CE's sources and its node, however the header was built: the CE is
    /// Opaque (spec §6.3.1).
    let timedHeader = "Ranvier.Internal.TimedSpec`1"

    /// A MemoTable: one memo node for all its keys (Event.Table).
    let tableType = "Ranvier.MemoTable`2"

    /// memoTable.key's type: a part of an and! carrier of this type is no node and reads nothing.
    let tableKeyToken = "Ranvier.Internal.MemoTableKeyToken"

    /// Every node type with a value accessor, by full name. ReadOnlySignal (0.2.7) is its signal, and its accessors
    /// read the signal (Core.fs:11806-11845).
    let private nodeTypes =
        [ "Ranvier.Signal`1"
          "Ranvier.AsyncSource`1"
          "Ranvier.Memo`1"
          "Ranvier.AsyncMemo`1"
          "Ranvier.Boundary`1"
          "Ranvier.Editable`1"
          "Ranvier.StreamMemo`1"
          "Ranvier.Timed`1"
          "Ranvier.ReadOnlySignal`1" ]

    /// Full names of the Ranvier types whose values are graph nodes: the types above, Effect, INode, the projection and
    /// collection nodes, MemoTable, and SignalPort and ReadOnlySignal, each of which is its signal. Any other Ranvier
    /// type (an owner, a journal, an exception) is not a node.
    let nodeTypeNames: Set<string> =
        set (
            nodeTypes
            @ [ "Ranvier.Effect"
                "Ranvier.INode"
                "Ranvier.Projection`2"
                "Ranvier.Lookup`2"
                "Ranvier.KeyedCollection`2"
                "Ranvier.Grouping`3"
                tableType
                "Ranvier.SignalPort`1" ]
        )

    let private table: (string * Role) list =
        let creates names kind slots custom =
            [ for n in names -> api n, Creates(kind, slots, custom) ]

        let tracked0 = [ 0, Slot.Tracked ]
        let tracked1 = [ 1, Slot.Tracked ]

        // The accessors each node type has; only Signal and Editable have a setter.
        let accessors =
            [ for t in nodeTypes do
                  yield t + ".get_Value", ReadsTracked
                  yield t + ".get_TryValue", ReadsTracked
                  yield t + ".get_Peek", ReadsUntracked ]
            @ [ for t in [ "Ranvier.Signal`1"; "Ranvier.Editable`1" ] -> t + ".set_Value", WritesValue ]

        // The fifteen Ranvier.CE builder values; dispatch takes the graph. What a CE does is in its builder's members.
        let builderValues =
            [ for b in
                  [ "signal"; "memo"; "memoTable"; "effect"; "asyncMemo"; "stream"; "editable"; "draft"; "boundary"
                    "row"; "cleanup"; "batched"; "untracked"; "root"; "dispatch" ] ->
                  "Ranvier.CE.Builders." + b, NoNodeEffect ]

        // A scope builder's members, keyed by overload. A CE is Run(Delay(fun () -> body)): Run is the scope, over the
        // lambda Delay passes through. unitStep is the type of Combine's first part; delayed is the type of a delayed
        // body, which Run, TryWith and TryFinally take: a lambda, or the GraphDelayed and OwnerDelayed of g { } and
        // o { }. dispatch is not listed: its members are Opaque. The node builders (memo, effect, ...) follow.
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
                  "Bind(Ranvier.Internal.RootOwnerToken)", BindsToken(1, false)
                  "BindReturn(Ranvier.Internal.RootOwnerToken)", BindsToken(1, false) ]
            @ scopeBuilder "GraphCeExtensions.Graph" unitStep "Ranvier.Internal.GraphDelayed`1" Slot.RunsNow returns
            @ scopeBuilder "GraphCeExtensions.Owner" unitStep "Ranvier.Internal.OwnerDelayed`1" Slot.RunsNow returns

        // A node builder's structural members, which run their lambdas now, as a scope builder's do. step is the type
        // of Combine's first part.
        let runNow (step: string) =
            [ $"Combine({step})", Runs [ 1, Slot.RunsNow ]
              "While(fun)", Runs [ 0, Slot.LoopGuard; 1, Slot.Loop ]
              "TryWith(fun)", Runs [ 0, Slot.RunsNow; 1, Slot.MayRunNow ]
              "TryFinally(fun)", Runs [ 0, Slot.RunsNow; 1, Slot.RunsNow ]
              "Using('T)", Runs [ 1, Slot.RunsNow ]
              "For(System.Collections.Generic.IEnumerable`1)", Runs [ 1, Slot.Loop ] ]

        // asyncMemo's: what follows a part that awaited runs in the await's continuation, later and outside the
        // flight's run (AsyncRunner.EvalCombine, EvalWhile, EvalTryWith, EvalTryFinally, EvalForSeq, Builders.fs
        // 2917-3145): Combine's second part, a loop's guard and body, a handler, a finally. A try body and a use body
        // start now.
        let afterAwait (step: string) =
            [ $"Combine({step})", Runs [ 1, Slot.Deferred ]
              "While(fun)", Runs [ 0, Slot.Deferred; 1, Slot.Deferred ]
              "TryWith(fun)", Runs [ 0, Slot.RunsNow; 1, Slot.Deferred ]
              "TryFinally(fun)", Runs [ 0, Slot.RunsNow; 1, Slot.Deferred ]
              "Using('T)", Runs [ 1, Slot.RunsNow ]
              "For(System.Collections.Generic.IEnumerable`1)", Runs [ 1, Slot.Deferred ] ]

        // A node builder's members, keyed by overload (spec §6.3.1). Each but Run is InCe: it has its role only inside
        // a CE whose Run the walk recognises. structural is runNow or afterAwait. A member not listed here (the timing
        // operations debounce, throttle, throttleFirst, throttleLast and clock among them) makes its CE Opaque. bound
        // lists the members the builder adds in BuilderExtensions, the bound path's; extended: it has those members
        // and the bound Run.
        let nodeBuilder name (structural: (string * Role) list) (ce: Ce) (own: (string * Role) list) extended bound =
            let intrinsic = ("Delay(fun)", PassesThrough 0) :: ("Zero()", NoNodeEffect) :: structural @ own

            [ yield "Ranvier.CE." + name + ".Run(fun)", RunsCe(ce, false)
              for m, role in intrinsic -> "Ranvier.CE." + name + "." + m, InCe role
              if extended then
                  yield "Ranvier.CE.BuilderExtensions." + name + ".Run(fun)", RunsCe(ce, true)

                  for m, role in structural @ bound -> "Ranvier.CE.BuilderExtensions." + name + "." + m, InCe role ]

        let overloads (m: string) (firsts: string list) (role: Role) = [ for t in firsts -> $"{m}({t})", role ]
        // A let! source: an IReactive`1 in 0.2.6, and in 0.2.7 any 'S :> IReactive<'K> (Builders.fs:5285), whose
        // overload key is 'T. Each release has only its own; the other key matches nothing.
        let reactive = [ "Ranvier.IReactive`1"; "'T" ]
        // An and! carrier. 0.2.6's MergeSources over two IReactive`1 is on each builder. 0.2.7's, over any two sources
        // into a MergedPair, is on the builder's BuilderExtensions (mergedPair, in its bound list).
        let merges = overloads "MergeSources" [ "Ranvier.Signal`1"; "Ranvier.Memo`1"; "Ranvier.IReactive`1" ] Merges
        let mergedPair = overloads "MergeSources" [ "'T" ] Merges
        // A token's value, memo.previous, is written on the builder value, not on the CE's builder: the token bind
        // walks it.
        let tokens (getters: string list) (types: string list) =
            [ for g in getters -> g, NoNodeEffect ]
            @ overloads "Bind" types (BindsToken(1, false))
            @ overloads "BindReturn" types (BindsToken(1, false))

        let task = [ "System.Threading.Tasks.Task`1"; "System.Threading.Tasks.ValueTask`1" ]
        let plainTask = [ "System.Threading.Tasks.Task"; "System.Threading.Tasks.ValueTask" ]
        // An asyncMemo task bind's continuation may run after the await.
        let taskBinds (types: string list) =
            overloads "Bind" types (Runs [ 1, Slot.Deferred ])
            @ overloads "BindReturn" types (Runs [ 1, Slot.Deferred ])
            @ overloads "ReturnFrom" types (PassesThrough 0)

        // editable and draft: the same members, each on token types of its own.
        let editableLike (name: string) (tokenTypes: string list) =
            nodeBuilder
                name
                (runNow "Ranvier.Internal.EditableStep`3")
                (Ce.Node(Editable, Slot.TrackedMay))
                ([ "Return('T)", PassesThrough 0 ]
                 @ tokens [ "get_previous()"; "previousOr('T)" ] tokenTypes
                 @ merges
                 @ overloads "Bind" reactive BindsSource
                 @ overloads "BindReturn" reactive BindsSource)
                true
                mergedPair

        let nodeBuilders =
            nodeBuilder
                "MemoBuilder"
                (runNow "Ranvier.Internal.MemoStep`4")
                (Ce.Node(Memo, Slot.Tracked))
                ([ "Yield()", NoNodeEffect
                   "Return('T)", PassesThrough 0
                   "ReturnFrom(Ranvier.Memo`1)", ReturnsMemo
                   "For(Ranvier.Internal.MemoHeader`3)", Configures
                   "Owning(Ranvier.Internal.MemoHeader`3)", NoNodeEffect
                   "Comparer(Ranvier.Internal.MemoHeader`3)", SetsComparer
                   "Option(Ranvier.Internal.MemoHeader`3)", SetsComparer ]
                 @ tokens
                     [ "get_previous()"; "previousOr('T)" ]
                     [ "Ranvier.Internal.MemoPreviousToken"; "Ranvier.Internal.MemoPreviousOrToken`1" ]
                 @ merges
                 @ overloads "Bind" reactive BindsSource
                 @ overloads
                     "BindReturn"
                     [ "Ranvier.Signal`1"
                       "Ranvier.Memo`1"
                       "Ranvier.Internal.MergedSignals`2"
                       "Ranvier.Internal.MergedMemos`2"
                       "Ranvier.Internal.MergedReactive`2"
                       "Ranvier.Internal.MergedPair`4"
                       "Ranvier.IReactive`1" ]
                     BindsSource)
                true
                // 0.2.7 moves BindReturn over any source to BuilderExtensions.
                (overloads "Bind" reactive BindsSource @ overloads "BindReturn" [ "'T" ] BindsSource @ mergedPair)
            @ nodeBuilder
                "EffectBuilder"
                (runNow "Ranvier.Internal.EffectStep`2")
                (Ce.Node(Effect, Slot.Tracked))
                ([ "Yield()", NoNodeEffect
                   "For(Ranvier.Internal.EffectHeader`2)", Configures
                   "Node(Ranvier.Internal.EffectHeader`2)", NoNodeEffect ]
                 @ merges
                 @ overloads "Bind" reactive BindsSource)
                true
                (overloads "Bind" reactive BindsSource @ mergedPair)
            @ editableLike
                "EditableBuilder"
                [ "Ranvier.Internal.EditablePreviousToken"; "Ranvier.Internal.EditablePreviousOrToken`1" ]
            @ editableLike
                "DraftBuilder"
                [ "Ranvier.Internal.DraftPreviousToken"; "Ranvier.Internal.DraftPreviousOrToken`1" ]
            @ nodeBuilder
                "BoundaryBuilder"
                (runNow "Ranvier.Internal.BoundaryStep`2")
                (Ce.Node(Boundary, Slot.TrackedMay))
                ([ "Yield()", NoNodeEffect
                   "Return('T)", PassesThrough 0
                   "For(Ranvier.Internal.BoundaryHeader`3)", Configures
                   "Comparer(Ranvier.Internal.BoundaryHeader`3)", SetsComparer
                   "Pending(Ranvier.Internal.BoundaryHeader`3)", RunsInNode(1, Slot.TrackedMay, false)
                   "Failed(Ranvier.Internal.BoundaryHeader`3)", RunsInNode(1, Slot.TrackedMay, false) ]
                 @ merges
                 @ overloads "Bind" reactive BindsSource
                 @ overloads "BindReturn" reactive BindsSource)
                true
                mergedPair
            @ nodeBuilder
                "RowBuilder"
                (runNow "Ranvier.Internal.RowStep`2")
                Ce.Reader
                // A source, a reader function, or an and! carrier of them: 0.2.6's RowInput, 0.2.7's RowPair.
                (let sources =
                    reactive @ [ "fun"; "Ranvier.Internal.RowInput`1"; "Ranvier.Internal.RowPair`4" ]

                 [ "Return('T)", PassesThrough 0 ]
                 @ overloads "Bind" sources BindsSource
                 @ overloads "BindReturn" sources BindsSource
                 @ overloads "MergeSources" sources Merges)
                true
                []
            @ nodeBuilder
                "AsyncMemoBuilder"
                (afterAwait "Ranvier.Internal.AsyncStep`3")
                (Ce.Node(AsyncValue, Slot.Untracked))
                ([ "Yield()", NoNodeEffect
                   "Return('T)", PassesThrough 0
                   "For(Ranvier.Internal.AsyncHeader`3)", Configures
                   "Owning(Ranvier.Internal.AsyncHeader`3)", NoNodeEffect
                   "Policy(Ranvier.Internal.AsyncHeader`3)", NoNodeEffect
                   // 0.2.7: the cutoff on the memo's settled values (Builders.fs:6205-6211).
                   "Comparer(Ranvier.Internal.AsyncHeader`3)", SetsComparer ]
                 @ tokens
                     [ "get_previous()"; "get_cancellationToken()" ]
                     [ "Ranvier.Internal.AsyncPreviousToken"; "Ranvier.Internal.AsyncCancellationToken" ]
                 @ merges
                 @ overloads "Bind" reactive BindsSource
                 @ overloads "BindReturn" reactive BindsSource
                 @ taskBinds task)
                true
                (overloads "Bind" reactive BindsSource @ taskBinds plainTask @ mergedPair)
            @ nodeBuilder
                "StreamBuilder"
                (runNow "Ranvier.Internal.StreamStep`3")
                (Ce.Node(AsyncValue, Slot.Untracked))
                ([ "Yield()", NoNodeEffect
                   "Return(Ranvier.StreamSource`1)", PassesThrough 0
                   "ReturnFrom(Ranvier.StreamSource`1)", PassesThrough 0
                   "For(Ranvier.Internal.StreamHeader`2)", Configures
                   // fold's folder runs on the thread that delivers the stream's items.
                   "Fold(Ranvier.Internal.StreamHeader`2)", Opaque ]
                 @ tokens [ "get_cancellationToken()" ] [ "Ranvier.Internal.StreamCancellationToken" ]
                 @ merges
                 @ overloads "Bind" reactive BindsSource
                 @ overloads "BindReturn" reactive BindsSource)
                true
                (overloads "Bind" reactive BindsSource @ mergedPair)
            @ nodeBuilder
                "SignalBuilder"
                (runNow unitStep)
                Ce.Signal
                [ "Yield()", NoNodeEffect
                  "Return('T)", PassesThrough 0
                  "ReturnFrom('T)", PassesThrough 0
                  "For(Ranvier.Internal.SignalHeader`1)", Configures
                  "Comparer(Ranvier.Internal.SignalHeader`1)", SetsComparer ]
                false
                []
            // bridge (0.2.6, Builders.fs:2702-2925, 6642-6847 and 7695-7815). A cold Run makes a dynamic EffectOn whose
            // compute runs all of the body, tracked (EvalCold, CreateDynamic). A bound Run probes the body in the caller's
            // frames (EvalBound, ProbeBound), then makes a static EffectOn over the let! source whose act runs the return
            // untracked (CreateStatic, BindReturnReactive, BindReactiveStatic), or a dynamic one whose binds read tracked
            // and whose continuations run untracked (BindReactiveDynamic, RunUntrackedContinuation). node makes Run
            // return the node. comparer sets the cutoff on what is posted; its Equals runs in the act, untracked. The
            // timing operations are not listed: as in memo and effect, they make the CE Opaque.
            @ nodeBuilder
                "BridgeBuilder`1"
                (runNow "Ranvier.Internal.BridgeStep`3")
                Ce.Bridge
                ([ "Yield()", NoNodeEffect
                   "Return('T)", PassesThrough 0
                   "For(Ranvier.Internal.BridgeHeader`3)", Configures
                   "Node(Ranvier.Internal.BridgeHeader`3)", NoNodeEffect
                   "Comparer(Ranvier.Internal.BridgeHeader`3)", SetsComparer ]
                 @ merges
                 @ overloads "Bind" reactive BindsSource
                 @ overloads "BindReturn" reactive BindsSource)
                true
                (overloads "Bind" reactive BindsSource @ mergedPair)

        // SignalPort and the bridges (0.2.6, Core.fs:10891-11638, Api.fs:553-599 and 1320-1449). A port is its signal:
        // a write through it is a write of the signal, and its Graph reads nothing. A bridge is a Binding owned by the
        // source's graph (Binding<SignalPort<'T>, 'T>, Api.fs:569, 597, 1426, 1448), which reads the source and posts each
        // settled value to the target's port. The analysis assumes one graph, so a bridge to another graph is a
        // dependency in this one. ISignalTarget is a public interface: ResolvePort gives a signal's port only when the
        // target is a Signal or a SignalPort.
        let ports =
            let port = "Ranvier.SignalPort`1."
            let portFns = "Ranvier.SignalPortModule."

            [ "Ranvier.Signal`1.CreatePort", WrapsReceiver
              "Ranvier.Signal`1.Post", Posts None
              "Ranvier.ISignalTarget`1.ResolvePort", ResolvesPort None
              "Ranvier.SignalModule.createPort", Wraps(0, false)
              "Ranvier.SignalModule.post", Posts(Some 1)
              port + "get_Signal", WrapsReceiver
              port + "get_Graph", NoNodeEffect
              port + "Post", Posts None
              portFns + "post", Posts(Some 1)
              portFns + "signal", Wraps(0, false)
              portFns + "bindSignal", Bridges Must
              portFns + "bindMemo", Bridges May
              api "bindSignalTo", Bridges Must
              api "bindMemoTo", Bridges May
              // bridge target is BridgeBuilder(target.ResolvePort ()): the builder is its target, as the port is.
              "Ranvier.CE.Builders.bridge", ResolvesPort(Some 0)
              "Ranvier.CE.BridgeBuilder`1..ctor", Wraps(0, false)
              "Ranvier.CE.BridgeBuilder`1.get_Port", WrapsReceiver ]

        // memoTable (0.2.5), in Ranvier's MemoTableBuilder (Builders.fs:5961-6356). Run calls d () itself, which runs
        // the header, and TableRunner.ResolveGraph probes the body up to its first let! (2987-3000), in the caller's
        // frames; each key's slot then runs all of the body (EvalSlot, 3002-3020). The builder has no extension Run, so
        // its own Run is the bound one. A let! of the key keeps tracking (BindKey, 2927-2935); a let! of the key and
        // return runs the return closed (BindReturnKey, RunClosed, 2917-2925), as a reactive bind's continuation runs.
        let tableBuilder =
            let name = "Ranvier.CE.MemoTableBuilder."
            let header = "(Ranvier.Internal.MemoTableHeader`8)"
            // A source, or an and! carrier: 0.2.6's TableInput, 0.2.7's TablePair.
            let sources = reactive @ [ "Ranvier.Internal.TableInput`2"; "Ranvier.Internal.TablePair`5" ]

            let members =
                [ "Delay(fun)", PassesThrough 0
                  "Zero()", NoNodeEffect
                  "Yield()", NoNodeEffect
                  "Return('T)", PassesThrough 0
                  "For" + header, Configures
                  "MaxEntries" + header, NoNodeEffect
                  "MaxWeight" + header, RunsInNode(2, Slot.Tracked, false)
                  "Comparer" + header, SetsComparer
                  "Stamp" + header, RunsInNode(1, Slot.Tracked, true)
                  "StampComparer" + header, SetsComparer
                  // A key comparer is an object, called on lookups in the reader's context: it sets no cutoff.
                  "KeyComparer" + header, NoNodeEffect
                  "MaxDormant" + header, NoNodeEffect
                  "OnCycle" + header, RunsInNode(1, Slot.Untracked, false)
                  "Graph" + header, NoNodeEffect ]
                @ runNow "Ranvier.Internal.TableStep`3"
                @ overloads "Bind" [ tableKeyToken ] (BindsToken(1, false))
                @ overloads "BindReturn" [ tableKeyToken ] (BindsToken(1, true))
                @ overloads "Bind" sources BindsSource
                @ overloads "BindReturn" sources BindsSource
                @ overloads "MergeSources" (tableKeyToken :: sources) Merges

            // memoTable.key is read on the builder value, not on the CE's builder: the token bind walks it.
            [ name + "Run(fun)", RunsCe(Ce.Node(Memo, Slot.Tracked), true)
              name + "get_key()", NoNodeEffect ]
            @ [ for m, role in members -> name + m, InCe role ]

        // MemoTable's functions and members (MemoTable.fs, Api.fs:1074-1146 and 1791-2125). compute runs hosted in the
        // key's slot (runHostedCompute, MemoTable.fs:1243-1286). weigh and stampOf run after it, in the caller's
        // context, which on a pull is the table's reader (1499, 1750, 1758, 1865, 1869): the table reads them.
        // onCycle runs untracked (RunUntrackedHostedArg, 659). A comparer or key comparer is an object, not a lambda.
        // Get, TryGet and TryGetExisting read the table tracked. 0.2.7 renames them (MemoTable.fs:892-1263, Api.fs:
        // 2315-2335): TryGet, MemoTable.tryGet and TryGetValue are 0.2.6's TryGetExisting, with a voption, and TryRead
        // and MemoTable.tryRead are 0.2.6's TryGet, with a Reading. Each reads the table tracked. The queries that give
        // a value of the table's state (the counts, the budgets, PeekResident, ContainsKey, SlotRuns, IsDisposed, Evict's
        // bool) read it untracked, as Peek reads a node: no edge, and a value computed from one is the table's. The
        // passive Trim and Dispose, and the budget setters, which only trim, read nothing and wake nothing.
        let memoTables =
            let instance = tableType + "."
            let factory = "Ranvier.MemoTable."
            let tracked (indices: int list) = [ for i in indices -> i, Slot.Tracked ]
            let onCycle (index: int) = [ index, Slot.Untracked ]

            creates [ "createMemoTable" ] Memo (tracked [ 1 ]) false
            @ creates [ "createMemoTableWithComparer" ] Memo (tracked [ 2 ]) true
            @ creates [ "createMemoTableWeighted" ] Memo (tracked [ 1; 2 ]) false
            @ creates [ "createMemoTableByStamp" ] Memo (tracked [ 1; 2 ]) true
            @ creates [ "createMemoTableByStampWeighted" ] Memo (tracked [ 1; 2; 3 ]) true
            // Each factory takes a comparer or a stamp: optional for Create and CreateWeighted.
            @ [ factory + "Create", Creates(Memo, tracked [ 1 ] @ onCycle 5, true)
                factory + "CreateWeighted", Creates(Memo, tracked [ 1; 2 ] @ onCycle 6, true)
                factory + "CreateByStamp", Creates(Memo, tracked [ 1; 2 ] @ onCycle 6, true)
                factory + "CreateByStampWeighted", Creates(Memo, tracked [ 1; 2; 3 ] @ onCycle 7, true)
                instance + "Get", ReadsTracked
                instance + "TryGet", ReadsTracked
                // Get, when the key has a live slot.
                instance + "TryGetExisting", ReadsTracked
                instance + "TryRead", ReadsTracked
                instance + "TryGetValue", ReadsTracked
                factory + "get", ReadsArg(1, true)
                factory + "tryGet", ReadsArg(1, true)
                factory + "tryRead", ReadsArg(1, true)
                factory + "evict", ReadsArg(1, false)
                // A pointwise descriptor: its ReadTracked and ReadTryTracked read the table.
                factory + "at", Wraps(1, false)
                factory + "tryAt", Wraps(1, false)
                "Ranvier.MemoTableAt`2..ctor", Wraps(1, false)
                "Ranvier.MemoTableTryAt`2..ctor", Wraps(1, false) ]
            @ [ for m in
                    [ "PeekResident"; "ContainsKey"; "SlotRuns"; "Evict"; "get_SlotCount"; "get_ResidentCount"
                      "get_TotalWeight"; "get_IsDisposed"; "get_MaxWeight"; "get_MaxDormantNodes" ] ->
                    instance + m, ReadsUntracked ]
            @ [ for m in [ "Trim"; "Dispose"; "set_MaxWeight"; "set_MaxDormantNodes" ] -> instance + m, NoNodeEffect ]
            @ [ for m in [ "trim"; "dispose" ] -> factory + m, NoNodeEffect ]

        let wrappers =
            [ "Ranvier.CE.Builders.withComparer", Wraps(1, true)
              "Ranvier.CE.Builders.tryRead", Wraps(0, false) ]
            @ [ for t in [ "debounced"; "throttled"; "throttledFirst"; "throttledLast" ] do
                    for name in [ t; t + "With" ] -> "Ranvier.CE.Builders." + name, TimerGated ]

        creates [ "createSignal" ] Signal [] false
        @ creates [ "createSignalWithComparer" ] Signal [] true
        @ creates [ "createMemo"; "createMemoWith"; "createOptionMemo" ] Memo tracked0 false
        @ creates [ "createMemoWithComparer"; "createOwningMemoWithComparer" ] Memo tracked1 true
        @ creates [ "createEffect"; "createEffectNode" ] Effect tracked0 false
        @ creates [ "createEffectOn" ] Effect [ 0, Slot.Tracked; 1, Slot.Untracked ] false
        @ creates [ "createEffectOnWithComparer" ] Effect [ 1, Slot.Tracked; 2, Slot.Untracked ] true
        @ creates [ "createAsync"; "createAsyncWith" ] AsyncValue [ 0, Slot.TrackedMay ] false
        @ creates [ "createAsyncWithPolicy"; "createOwningAsyncWithPolicy" ] AsyncValue [ 1, Slot.TrackedMay ] false
        // 0.2.7: a comparer first, the cutoff on the settled values (Api.fs:606-709).
        @ creates [ "createAsyncWithComparer"; "createOwningAsyncWithComparer" ] AsyncValue [ 1, Slot.TrackedMay ] true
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
            [ "createAsyncOnWithComparer"; "createOwningAsyncOnWithComparer" ]
            AsyncValue
            [ 1, Slot.Tracked; 2, Slot.Deferred ]
            true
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
            // The thread's ambient graph, or a throw when there is none (Core.fs:4054): no node is read. The analysis
            // assumes one graph.
            "Ranvier.Graph.get_Current", NoNodeEffect
            // module Signal carries ModuleSuffix beside type Signal<'T>: FCS names it SignalModule. update takes the
            // signal first in 0.2.6 (update s f) and the function first in 0.2.7 (update f s): the walk tells them apart
            // by the argument that is a Signal.
            "Ranvier.SignalModule.update", Updates
            // ReadOnlySignal (0.2.7) is its signal: AsReadOnly and readOnly name the signal, and the module's reads read
            // it (Api.fs:1271, 1354-1380, Core.fs:11683). Its map, map2, zip and bind are Opaque, as Signal's are.
            "Ranvier.Signal`1.AsReadOnly", WrapsReceiver
            "Ranvier.SignalModule.readOnly", Wraps(0, false)
            "Ranvier.ReadOnlySignalModule.get", ReadsArg(0, true)
            "Ranvier.ReadOnlySignalModule.tryRead", ReadsArg(0, true)
            "Ranvier.ReadOnlySignalModule.peek", ReadsArg(0, false)
            "Ranvier.IReactive`1.ReadTracked", ReadsTracked
            "Ranvier.ITryReactive`1.ReadTryTracked", ReadsTracked ]
        @ accessors
        @ builderValues
        @ scopeBuilders
        @ nodeBuilders
        @ tableBuilder
        @ memoTables
        @ wrappers
        @ ports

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

    /// Where each node-builder Run overload runs its header, by its delayed type unit -> result: result's type, and for
    /// a header type the header state it must hold, each part a type at a path of type-argument indices into result
    /// (Builders.fs:3901-6401 in 0.2.6). The first entry whose type and states match wins. A timed delayed type
    /// (timedHeader) is not classified: its CE is Opaque.
    let private headers: (string * (int list * string) list * HeaderRuns) list =
        let internal' n = "Ranvier.Internal." + n

        [ for step in
              [ "MemoStep`4"; "MemoTail`3"; "EffectStep`2"; "EditableStep`3"; "RowStep`2"; "AsyncStep`3"; "StreamStep`3"
                "SignalResult`1"; "BridgeStep`3" ] do
              yield internal' step, [], HeaderRuns.Nowhere

          // bridge's Run with a comparer calls d () itself (let cfg = d ()); without one, the node runs (d ()).Body()
          // (Builders.fs:6816-6840, 7767-7792).
          for configured in [ "ConfiguredMemo`7"; "ConfiguredMemoTail`6"; "ConfiguredBridge`6" ] do
              yield internal' configured, [ [ 1 ], internal' "WithCmp`1" ], HeaderRuns.AtRun
              yield internal' configured, [ [ 1 ], internal' "NoCmp" ], HeaderRuns.InNode

          yield internal' "ConfiguredEffect`4", [], HeaderRuns.InNode
          yield internal' "ConfiguredBoundary`5", [], HeaderRuns.AtRun
          // asyncMemo in 0.2.6: the policy alone.
          yield internal' "ConfiguredAsync`6", [ [ 1 ], internal' "ExplicitPolicy" ], HeaderRuns.AtRun
          yield internal' "ConfiguredAsync`6", [ [ 1 ], internal' "DefaultPolicy" ], HeaderRuns.InNode
          // asyncMemo in 0.2.7: the policy and the comparer, in an AsyncOpts. Run calls d () itself when either is set,
          // and the node runs (d ()).Body() when neither is (Builders.fs:6301-6347 and 8533-8645 in 0.2.7).
          let opts = [ 1 ], internal' "AsyncOpts`2"
          yield internal' "ConfiguredAsync`6", [ opts; [ 1; 0 ], internal' "ExplicitPolicy" ], HeaderRuns.AtRun
          yield internal' "ConfiguredAsync`6", [ opts; [ 1; 1 ], internal' "WithCmp`1" ], HeaderRuns.AtRun

          yield
              internal' "ConfiguredAsync`6",
              [ opts; [ 1; 0 ], internal' "DefaultPolicy"; [ 1; 1 ], internal' "NoCmp" ],
              HeaderRuns.InNode

          yield internal' "ConfiguredStream`5", [ [ 0 ], internal' "FoldMode`2" ], HeaderRuns.AtRun
          yield internal' "ConfiguredStream`5", [ [ 0 ], internal' "LatestMode" ], HeaderRuns.InNode
          yield internal' "ConfiguredSignal`2", [ [ 0 ], internal' "WithCmp`1" ], HeaderRuns.AtRun
          // memoTable's three Run overloads with a budget call d () at Run (Builders.fs:6335-6346). Without one, Run is
          // a compile error (FS10402), and so is a body with no header.
          yield internal' "ConfiguredMemoTable`9", [ [ 0 ], internal' "HasTableBudget" ], HeaderRuns.AtRun ]

    /// Every type the header table names: each must be a type of Ranvier.
    let headerTypes: string list =
        [ for result, states, _ in headers do
              yield result

              for _, state in states do
                  yield state ]
        |> List.distinct

    /// Where a node builder's Run whose delayed type this is runs the CE's header. None: a delayed type the model
    /// does not classify, which makes the CE Opaque.
    let headerRuns (delayed: FSharpType) : HeaderRuns option =
        let rec strip (t: FSharpType) =
            if t.IsAbbreviation then strip t.AbbreviatedType else t

        // The type at the path of type-argument indices into t.
        let rec at (path: int list) (t: FSharpType) : FSharpType option =
            match path with
            | [] -> Some t
            | i :: rest when i < t.GenericArguments.Count -> at rest (strip t.GenericArguments[i])
            | _ -> None

        try
            match strip delayed with
            | t when t.IsFunctionType && t.GenericArguments.Count = 2 ->
                let result = strip t.GenericArguments[1]
                let name = spell result

                headers
                |> List.tryPick (fun (r, states, runs) ->
                    let holds (path, state) =
                        at path result |> Option.map spell = Some state

                    if r = name && List.forall holds states then Some runs else None)
            | _ -> None
        with _ ->
            None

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
