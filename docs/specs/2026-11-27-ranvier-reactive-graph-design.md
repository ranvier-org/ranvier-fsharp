# Ranvier Reactive-Graph Analysis in `ranvierautocomplete` Design

**Date:** 2026-11-27
**Status:** Approved (2026-11-27)
**Repository:** `ranvier-fsharp` (`C:\wk\ranvier-release\ranvier-fsharp`)

---

## 1. Intent & Why

The owner wants `ranvierautocomplete` to act as a proof engine for code that uses Ranvier (the reactive library in
`C:\wk\ranvier-release\Ranvier`). It answers from the compiler's typed tree, without running the program, what a Ranvier
program's graph can do. It reports each property as **proven**, **violated** or **unknown**.

The analysis is opt-in and off by default, so a user who does not turn it on pays nothing for it. The first release
delivers two CodeLenses and three hazard diagnostics:

- **On a signal write:** which effects that write can end up running, through which memos, and when (now, or at the end of
  the enclosing `batch`).
- **On an effect or memo:** which signals can wake it, and every write site of those signals.
- **Hazards:** a write that feeds back into its own reader, two unbatched writes that wake the same effect twice, and a
  write that wakes nothing.

Later releases reuse the same graph for the owner's wider aims: classifying a declaration as reactive or dead; checking
that a node is reachable only through the owner and execution that created it; and checking that a program stays inside
the fragment the Rocq proofs in `Ranvier/proofs` cover, so their guarantees hold for it. The first release must leave room
for these and must not decide them.

---

## 2. Goals, Non-Goals & Anti-Goals

### Goals (first release)

1. **Graph extraction.** For each implementation file of a project that references Ranvier, extract from
   `ImplementationFile` the nodes the code creates, the reads (tracked or untracked), the writes, the owner nesting, and
   where node references flow. Join the files into one project graph.
2. **Write lens.** On each write to a Ranvier node (`x.Value <- v`, `Signal.update x f`), show what it may run, for
   example `may run 2 effects · via 3 memos · at end of batch`. Clicking lists those effects. A write the graph proves
   wakes nothing shows `wakes nothing`. When an unknown node or edge is reachable from the write, the text adds `+ unknown`.
3. **Wake lens.** On each computation (`createEffect*`, `createMemo*`, `createAsync*`, and the other tracked-body
   creators), show for example `woken by 3 signals · 7 write sites`. Clicking lists the write sites. It adds `+ unknown`
   the same way.
4. **Hazard diagnostics**, three-state (section 6.5):
   - **H1, feedback write:** a computation writes a node that reaches the same computation through tracked reads,
     including a direct self-write.
   - **H2, unbatched double wake:** two writes in one straight-line block, outside any `batch` and outside any tracked
     body, to nodes that both reach the same effect. The effect runs twice and sees the state in between.
   - **H3, dead write:** a write to a node with no tracked reader.
5. **Low priority.** The analysis never delays compiler diagnostics, semantic tokens, hover, completion or any other
   existing feature (section 6.4).
6. **Opt-in, off by default.** The analysis runs only when the user turns it on, through a setting in the client's
   `FSharp` configuration or a CLI flag that sets the same key. It can be switched on and off while the server runs.
   Once on, it analyses only projects that reference the `Ranvier` assembly.

### Later goals (not in the first release; the design must leave room)

- Reactive/dead classification per declaration: reactive; runs once (every read untracked); a dead node (a memo nothing
  reads, a signal no tracked code reads); a read outside the graph (a `.Value` in plain code, which creates no dependency).
- Reachability and ownership: a node is reachable only through the owner that created it, including owners captured with
  `getOwner` and re-entered with `runWithOwner` (`Ranvier/src/Ranvier/Api.fs:535`, `:554`). "Proven" for this needs a new
  Rocq theory, since the proofs exclude `createRoot` and the owner API (`Ranvier/proofs/README.md`).
- A fragment-membership check that ties a program to the proven guarantees (`Ranvier/proofs/CORRESPONDENCE.md`).
- Attributes that packages built on Ranvier (Ranvier.View and others) put on their functions, declaring what each
  creates, reads, writes and owns, and that each package's own CI checks against its source.
- A join with a traced run's graph through the `File.fs:line` site each traced node carries
  (`Ranvier/src/Ranvier.Mcp/Diagnosis.fs:11`).

### Non-Goals

- Optimisation suggestions, such as field-level selection memos (dropped by the owner).
- A graph view or panel. The first release is lenses and diagnostics only.
- A second language server process, a runtime-only analysis, or an FSharp.Analyzers.SDK analyzer (section 4).
- C# code written against `Ranvier.CSharp`.

### Anti-Goals (a failure even if everything else works)

- Any delay to compiler diagnostics, semantic colouring, hover or completion on an edit.
- **"Proven" on anything that is not proven.** An unsound "proven" is worse than no answer.
- Keeping typed trees for closed files, which undoes the server's memory profile (it keeps no check results for closed
  files; `src/Rfs.Checker/FileLevel.fs:451`).
- Error-severity diagnostics for unknowns. Noise would get the feature turned off.
- **Any cost for a user who has not turned it on.** With the option off, the server starts no worker thread, runs no
  extraction, emits no new lens kinds, publishes no hazard diagnostics and keeps no fragments.
- Anything measurable for projects that do not reference Ranvier, even with the option on.

---

## 3. Constraints & Invariants (facts from the code)

### The typed tree

- `FinishFile` builds `FSharpCheckFileResults` with `keepAssemblyContents = true` and the file's `CheckedImplFile`
  (fork: `src/Compiler/Service/Declarations/DeclarationFinish.fs:852-873`), so `FileResult.CheckResults.ImplementationFile`
  is present.
- `ViewResults` passes no implementation file (`DeclarationFinish.fs` near line 521), so ad-hoc position views have none.
- **Measured here:** `ImplementationFile` was present for all 20 `AstroShowcase` files, both from a closed file's
  `CheckResultsNotKept` and from a promoted file's `CheckResults` (section 8).
- Typed trees are not frozen. A later check on the same `FileStart` changes them in place, for example by solving
  inference variables, so a query must read the latest `FileResult` (fork: `DeclarationTypes.fs`, the `FileResult`
  `CheckResults` remarks). A walk must hold the file's check lock (`ProjectContext.HoldingCheckLock`) while it reads.
- `DeclarationResult.Checked`, the per-declaration typed contents, is `internal`. Only the whole-file
  `ImplementationFile` is public.
- Open files keep `CheckResults` once it is built (`src/Rfs.Checker/FileGraph.fs:1370`). Closed files' results are built
  by checking the file again and are not kept (`CheckResultsNotKept`, `FileLevel.fs:451`).
- Referenced assemblies have no typed bodies. A call into a package such as Ranvier.View is opaque: its effect on nodes
  is unknown until that package carries attributes (a later goal).

### The server

- Each project's graph runs on one thread (`src/Rfs.Checker/GraphHost.fs:265`).
- Compiler diagnostics are published from effects inside that thread's update pass (`src/Rfs.Server/Publisher.fs`).
- `GraphTurn.afterPump` (`Publisher.fs:92`) runs work after every effect of an update pass, still on that thread.
- The diagnostics publisher groups diagnostics by source (`Publisher.fs:305`).
- CodeLens generation reads only the latest parse and does not block (`src/Rfs.Server/Features/CodeLens.fs:113`).
  Resolution is per lens kind. The `references` kind returns `N References` with Ionide's `fsharp.showReferences`
  command and a list of locations (`CodeLens.fs:468-484`).
- References and definitions already answer from the last settled state while a check is pending
  (`docs/server-results.md`).
- `Ranvier.AutoComplete` and the other untraced-only packages pack in Release only (`AGENTS.md`).

### Ranvier semantics

- Memos compute only when read. Effects run at flush.
- A write that changes the value marks its readers dirty and requests a flush (`Ranvier/src/Ranvier/Core.fs:4300-4330`).
- The flush runs when no batch is open, and only after the outermost body or read has finished (`Core.fs:3400-3420`). So
  a write inside a tracked body never runs effects inline, and each write at top level outside a `batch` flushes on its
  own.
- A write equal to the current value, under the signal's comparer, wakes nothing.
- By default, memos stop propagation by identity: reference equality for objects, value equality for value types and
  strings (`JsIdentityPolicy`, `Ranvier/src/Ranvier/Types.fs:539`).
- `createEffectOn`'s `compute` is tracked and pure, and its `act` runs untracked (`Api.fs:318-333`).
- `untrack` runs its body without recording reads (`Api.fs:501`).
- Pure bodies must not create owned nodes. The runtime raises the `ScopeMessages` errors (`Core.fs:1535`).

---

## 4. Approaches

| Approach | Cost | Verdict |
|---|---|---|
| **A. Inside `Rfs.Server`**, with extraction in a new library | Reuses typed trees the fork already keeps; the measured walk costs are in section 8 | **Chosen by the owner** |
| B. A second language server with its own `FSharpChecker` | About one more FSAC process: 424–1083 MB peak and a 5.0–11.8 s cold check on the benchmark corpora (from documentation: FSAC's figures in `docs/server-results.md`, as the closest stand-in). It checks every edit twice and needs editor configuration | Rejected |
| FSharp.Analyzers.SDK analyzer | Analyzers report only diagnostics, not lenses | Dropped |
| Runtime only, through `Ranvier.Mcp` | Needs a running traced app; the owner wants answers from the code | Dropped |

---

## 5. Owner-Decided Design Points

- Three-state reporting (proven / violated / unknown), with unknown never an error.
- Both lenses: the effects a write can run, and the writes that can wake a computation.
- Approach A, at low priority: the analysis runs only after the other features and never delays them.
- Optimisation suggestions are out.
- **Off by default, behind an option.** Users who have not opted in pay nothing for the feature.
- Measure the walk before designing further (done: section 8).
- **Violated assumes values change.** A must path counts as violated even though an equal write or a memo's cutoff
  could stop it in a particular run. The diagnostic states that condition, for example "if `yaw` and `pitch` both
  change, this effect runs twice". Proven and unknown are not affected.
- **H1 reports only writes that may never settle**, not every re-run caused by a computation's own write. Ranvier
  supports effects that write what they read and settle ("the fixpoint an effect is allowed to climb", `Core.fs:5434`).

---

## 6. Design

### 6.1 Components

- **`Rfs.Reactive`**, a new library project under `src/`. It references `Rfs.Checker` and the fork's FCS, and holds:
  - **`ApiModel`**, the description of Ranvier core's public API. For each member: what it creates (signal, memo,
    effect, async value, boundary, root, projection, lookup, editable), which lambda arguments run tracked and which
    untracked, which introduce an owner, and which members read or write a node (`get_Value`, `set_Value`, `Peek`,
    `TryValue`, `Signal.update`, and so on). It identifies members by symbol (`FSharpMemberOrFunctionOrValue` in the
    `Ranvier` assembly), never by name. Its format is the one package attributes will use later.
  - **`Extract`**, which turns one declaration's typed tree into a graph fragment (section 6.2).
  - **`ProjectGraph` join**, which turns the fragments of all files into one graph.
  - **`Queries`**, which compute downstream effects from a write, upstream writes for a computation, and the hazards.
- **`Rfs.Server` changes:**
  - **the option:** a key in `FSharpConfig` (`src/Rfs.Server/Config.fs:60`), false by default, read from the client's
    `FSharp` settings like `CodeLenses` and `WorkspaceDiagnostics`. A CLI flag in `src/Ranvier.AutoComplete/Program.fs`
    sets it through `updateConfig`, as `--workspace-diagnostics` does (`Server.fs:323-324`). A runtime change is picked
    up the way the publisher picks up `WorkspaceDiagnostics` (`Publisher.fs:1074`);
  - two lens kinds beside `references` in `Features/CodeLens.fs`, with the same `fsharp.showReferences` command for the
    list;
  - hazard diagnostics under their own source, merged by the publisher;
  - the low-priority scheduling of section 6.4.
- **Packaging:** `Rfs.Reactive` ships inside the existing `Ranvier.AutoComplete` tool and any other package that bundles
  `Rfs.Server`. No new NuGet package. A separate launcher package stays possible later, since
  `src/Ranvier.AutoComplete/Program.fs` only calls `Server.runWith`.

### 6.2 The graph model

- **Abstract nodes.** Each `create*` call site in source is one abstract node, keyed by its range. The same key is what
  a traced node's `File.fs:line` site gives, which allows the later runtime join. A call site that can run more than once
  (in a loop, in a function called from several places, in a projection factory) is one abstract node marked **many**.
- **Edges.** A tracked read of node N inside the body of computation C is an edge N → C. These count:
  - reads directly in the body;
  - reads in project functions the body calls, through per-function summaries (which parameters and captured nodes a
    function reads, writes and passes on). A summary is computed once per declaration and reused while the
    declaration's syntax hash and its `TypedUses` fingerprints are unchanged.
- **Not edges.** Reads under `untrack`, through `.Peek`, in an untracked lambda (such as `createEffectOn`'s `act`), or in
  plain code outside any tracked body.
- **Writes.** Each write records its target node, whether it is inside a tracked body (it then runs nothing inline), and
  the enclosing `batch`, if any.
- **Resolving a node.** An expression resolves to an abstract node when it is a let-bound value, a closure capture, a
  record or class field written only with known nodes, or a parameter whose callers all pass known nodes.
  - **Unknown node:** anything else, such as a value from an opaque call, a collection element, or a mutable written
    from opaque code.
  - **Unknown edge:** a node passed to an opaque function, which may read, write or keep it.
- **May and must.** Each edge is **must** when the read happens on every run of the body (not under a branch, a
  `match`, a loop or a short-circuit), and **may** otherwise.
- **Call context (builder's call, recorded 2026-11-27).** Whether a write runs inside a `batch`, inside a tracked body,
  or at top level depends on the call path, not only on the code around the write, because batching is decided at run
  time (`Core.fs:3406-3415`).
  - The analysis computes, per project function, the contexts its callers run it in, over the same project call graph
    the parameter resolution above needs.
  - A function reached from opaque code has an **unknown** caller context. Examples are a handler passed to Ranvier.View
    and a callback given to the host.
  - A write's "enclosing body" is the innermost function or lambda body that contains it.
  - The model can later declare a context for an opaque caller. For example, Ranvier.View documents that `on` handlers
    run unbatched (`Ranvier.View/src/Ranvier.View/Dsl.fs:179`), so an attribute on `on` would make writes in handlers
    known-unbatched.
- **Visibility (builder's call, recorded 2026-11-27).** The graph is per project, and the rest of the world is open.
  - Anything accessible outside the assembly escapes: a public module-level node can be read and written by unknown
    code, and a public function's parameters have unknown callers.
  - Locals inside functions, where `AstroShowcase` creates its nodes (`App.fs`), are unaffected.
  - Joining the projects of a workspace is a later goal.

### 6.3 Extraction per file

- **Unit of work.** One unit is one top-level `FSharpImplementationFileDeclaration` that can touch a Ranvier node. A
  declaration is skipped only when the skip is sound, for example because no symbol use in it refers to the `Ranvier`
  assembly and no value in it has a type that mentions a Ranvier type. The builder chooses the exact test (section 7).
- **Reuse.** A declaration's fragment is reused without walking it again while its syntax hash is unchanged and the
  fingerprints of the declarations in its `TypedUses` are unchanged since the last extraction (the same key the
  summaries of section 6.2 use).
- **Copy out, then drop.** A fragment holds ranges, symbol keys and small records, never FCS symbols or `FSharpExpr`
  objects, so the typed tree is not kept alive past the walk.

#### 6.3.1 Computation expressions (added 2026-11-27, owner: "use newest ranvier too; check compatibility with CEs")

The analysis targets Ranvier 0.2.6. It was written against 0.2.4, the newest on nuget.org on 2026-11-27, which adds the
`Ranvier.CE` builders `signal`, `memo`, `effect`, `asyncMemo`, `stream`, `editable`, `draft`, `boundary`, `row`,
`cleanup`, `batched`, `untracked`, `root` and `dispatch`. The facts below are from source at ranvier-org/Ranvier
`74a3479` and from probes run against the package. The research note is
`docs/research/2026-11-27-ranvier-0.2.4-ce-semantics.md`. 0.2.5 adds one public API, `MemoTable` and its `memoTable`
builder (section 6.3.2); its other changes are internal. 0.2.6 adds `SignalPort`, `Post`, the bridges and the `bridge`
builder (section 6.3.3), and makes `DispatchBuilder` a struct, whose members stay opaque.

- **Shape.** FCS's unoptimised typed tree keeps every builder member as a call. A CE is an applied lambda over the
  builder value, `Run(Delay(fun () -> body))`, with the builder keyword's range. A CE whose top step is a reactive
  bind calls an extension `Run` (`Ranvier.CE.BuilderExtensions.<X>Builder.Run`); one without calls the intrinsic
  `Ranvier.CE.<X>Builder.Run`. Overloads share a key, so a member's role is chosen by its first parameter's type.
- **Nodes.** Each node builder creates its node synchronously inside `Run`, at the builder keyword.
- **Reads.** A `let!`/`and!`/`match!` source is a tracked read by the CE's own node, including a bind nested inside a
  continuation. The code after a reactive bind runs untracked, inside the node's run. Writes there wait for that run.
- **The prefix** (code before the first reactive bind):
  - in a CE with no bind, it is the node's tracked body (`memo`, `effect`, `editable`, `draft`, `boundary`), or its
    untracked body (`asyncMemo`, `stream`);
  - in a CE with a bind, it runs once inside `Run` in the caller's tracking, and it may run again inside the node on
    every evaluation. Which of the two happens is decided at run time, so the analysis assumes both.
- **Scopes.** `batched` is `batch`, `untracked` is `untrack`, `cleanup` is `onCleanup`. `root` and `createRoot` change
  only the owner: their body runs now, in the caller's tracking (`Core.fs:4389-4402`).
- **Stays opaque.** `dispatch` bodies (they run inline or on a later drain), and any CE with a timing header
  (`debounce`, `throttle`, `throttleFirst`, `throttleLast`, `clock`) or a `debounced*`/`throttled*` source, since a timer
  sits between the write and the node. The same goes for a node-builder member outside the `Run(Delay …)` shape, and
  any member or overload the model does not list. Each of these, run inside a computation's tracking, is also an
  unknown read of that computation, so its lens says `+ unknown`.
- **Node-carrying structs.** In 0.2.4 the `and!` carriers, `withComparer`/`tryRead` wrappers and the
  `Editable`/`Projection`/`Lookup` descriptors are .NET structs that hold a node. A Ranvier type that implements
  `IReactive<'T>` or `ITryReactive<'T>` can hold a node, value type or not.
- **Every other CE** (`seq`, `task`, `async`, Ranvier.View and Ranvier.Css builders) is an ordinary call into code the
  analysis does not model: its lambdas are opaque. A project-defined builder is project code and is followed like any
  project function. No CE shape may make the walk fail.

#### 6.3.2 MemoTable (added 2026-11-29, Ranvier 0.2.5)

The facts below are from source at ranvier-org/Ranvier `ab22233` (`MemoTable.fs`, `Api.fs`, `Builders.fs`).

- **One node.** A `MemoTable<'K, 'V>` is one memo node for all its keys, made by the five `createMemoTable*`
  functions, the four `MemoTable.Create*` factories and `memoTable { }`. Its key is data, not a node.
- **Its reads.** The compute lambda (or the CE body) runs hosted in the key's slot: the table reads what it reads.
  `weigh` and `stampOf` run after it, in the caller's context, which on a pull is the table's reader; the analysis gives
  their reads to the table too. `onCycle` runs untracked. A key or value comparer is an object, not a lambda.
- **Its readers.** `Get`, `TryGet`, `TryGetExisting`, `MemoTable.get` and `MemoTable.tryGet` read the table, and so does
  reading a `MemoTable.at`/`tryAt` (or `MemoTableAt`/`MemoTableTryAt`) descriptor, which stands for the table. Each such
  read is a may edge: a key's slot compares the values it computes, and reads what the body reads for that key only.
  The table's read of itself (through `let rec`) adds no edge. The queries of its state (the counts and budgets,
  `PeekResident`, `ContainsKey`, `SlotRuns`, `IsDisposed`, `Evict`'s result) read it untracked, as `Peek` reads a node:
  no edge, and a value computed from one is the table's, not settled. `Trim`, `Dispose` and the budget setters read
  nothing and wake nothing.
- **memoTable { }.** `Run` runs the header (`maxEntries`, `maxWeight`, `comparer`, `stamp`, `stampComparer`,
  `keyComparer`, `maxDormant`, `onCycle`, `graph`) at `Run`, then probes the body in the caller's tracking up to its first
  `let!`; each slot then runs all of it. `let! k = memoTable.key` keeps tracking up to the next `let!`, but followed by
  `return` it runs the return untracked (`TableRunner.RunClosed`), as a reactive bind's continuation runs.
- **Stays opaque.** A `memoTable` with no budget, or with no header, which does not compile (`FS10402`); the builder's
  members called by hand; and a table disposed through `IDisposable` (a `use` binding), where the table escapes.

#### 6.3.3 Ports and bridges (added 2026-11-29, Ranvier 0.2.6)

The facts below are from source at ranvier-org/Ranvier `cdd2c34` (`Core.fs`, `Api.fs`, `Builders.fs`).

- **A port is its signal.** `Signal.CreatePort`, `Signal.createPort`, `SignalPort.signal`, `port.Signal` and
  `BridgeBuilder.Port` give the node they are called on or given. `port.Graph` reads nothing. `SignalPort<'T>` is a node
  type, so a port in a field or a parameter is followed as a signal is, and compares by reference.
- **ISignalTarget.** It is public, and a project class may implement it with a `ResolvePort` of its own.
  `ResolvePort` and `bridge target` give the target's node only when the target's static type, under any upcast, is
  `Signal<'T>` or `SignalPort<'T>`. With any other target the call is opaque.
- **Post.** `Signal.Post`, `SignalPort.Post`, `Signal.post` and `SignalPort.post` write the target: on the target
  graph's thread inline, as `Value <- v` does; off it, into a single pending slot drained on the graph's next pump,
  which coalesces later posts. Under `Serialised`, "on the thread" means inside the graph, so a top-level post is
  queued too. The write hint, the wake lens, H1 and H3 treat a post as a write of `Value`. The graph cannot see the
  thread, so a post carries `Event.Posted`, and H2 never reports a pair that includes one as violated, whichever of the
  two writes it is.
- **Bridges.** `bindSignalTo`, `bindMemoTo`, `SignalPort.bindSignal` and `SignalPort.bindMemo` make a
  `Binding<SignalPort<'T>, 'T>` owned by the source's graph (`Api.fs:569, 597, 1426, 1448`). The analysis models it as
  a node of kind `Binding` created at the call, which reads argument 0 and posts its value to argument 1. Join, H1, H2
  and the lenses treat a binding as they treat an effect, except that the write hint counts it among the bindings and
  it has no wake lens. A memo's bridge writes "may": nothing is posted while the memo is pending or failed. A source the
  walk cannot resolve makes the posted value opaque. The analysis assumes one graph, so a bridge into another graph is
  a dependency inside this one.
- **bridge target { }.** An effect, as `memo { }` is a memo. With no `let!`, `Run` makes an `EffectOn` whose compute
  runs the whole body tracked, `return` included (`EvalCold`, `CreateDynamic`). With a `let!`, `Run` probes the body in
  the caller's tracking (`EvalBound`), then makes an `EffectOn` over the source that runs the return untracked
  (`CreateStatic`), or a dynamic one whose binds read tracked and whose continuations run untracked
  (`BindReactiveDynamic`). The node posts the body's value to the target as "may": an output equal to the last one is
  not posted. `node` makes `Run` return the node; `comparer` sets that output's cutoff.
- **Stays opaque.** A `bridge` with a timing header (`debounce`, `throttle`, `throttleFirst`, `throttleLast`, `clock`),
  as `memo` and `effect` with one are; the builder's members called by hand; and `Ranvier.Internal.BridgeRunner`.

### 6.4 Scheduling and priority

0. **Everything below runs only while the option is on.**
   - With it off, the server does exactly what it does today: no `afterPump` step is registered, no worker exists, and
     lens generation emits no Ranvier kinds.
   - Turning it on starts the worker and queues every settled file of each project that references Ranvier.
   - Turning it off cancels the jobs, stops the worker, drops all fragments and project graphs, withdraws the hazard
     diagnostics, and asks the client to refresh lenses.
1. When a file's `FileResult` settles, a `GraphTurn.afterPump` step queues an extraction job for that file and result
   version. This happens after every effect of the update pass, so compiler diagnostics have already been sent.
2. Jobs run on one dedicated worker thread per server, at below-normal OS thread priority, with the large stack the
   server's other workers use (`GraphHost.StackSize`). They never run on a graph thread. The join and what reads its
   graph (the hazards, the open documents' lens titles) run there too; the graph thread gets only their results.
3. A newer result version for the same file cancels the older job.
4. A job walks one declaration at a time. It holds the file's check lock only while it walks that declaration, releases
   it between declarations, and checks for cancellation before each one. A new check of the file waits for at most one
   declaration's walk, or one per-file setup read (the plan and the symbol uses). The plan read includes the first
   build of the kept `CheckResults` (measured on PagesAstro.fs: 8.1-11.9 ms, `results/reactive/report.md` §6).
5. **Open files** read the kept `CheckResults`.
6. **Closed files** extract inside the server's existing closed-file pass, which checks a file again and copies its
   symbol uses out (`FileLevel.fs:451`). Where that pass has not run for the current version, the reactive job asks for
   it at low priority. It never keeps the typed tree.
7. The project graph is rebuilt from all of the project's fragments, not just those a job changed: the join reruns its
   call-context fixpoint over every fragment's events, so its cost follows the size of the project's Ranvier-touching
   code (measured on AstroShowcase, 491 fragments: 166 ms and 201 MB allocated per build, `results/reactive/report.md`
   §7). So jobs and joins wait until no file has been offered for 500 ms, each offer starting the wait again: a run of
   edits is extracted and joined once, after it, and the analysis's reads of a file do not meet the requests that
   follow an edit. Lenses and hazards follow an edit about half a second later (`results/reactive/report.md` §8).
8. Lenses resolve from the latest complete project graph. While a job for the file is pending they answer from the last
   graph, as references already do. When the graph changes, the server sends `workspace/codeLens/refresh` if the client
   supports it.
9. Hazard diagnostics are published after the job, under their own source. Compiler diagnostics are never held back for
   them.

### 6.5 The three states

The graph over-approximates every run (it uses may edges), and must edges under-approximate it. A safety property ("the
bad thing never happens") is:

- **proven** when no bad path exists in the may graph and the path's region contains no unknown node or edge;
- **violated** when a bad path exists that uses only must edges, from a write that runs on every run of its enclosing
  body, with every caller context on the way known (section 6.2);
- **unknown** otherwise, including possible violations that rest on may edges.

One graph: the analysis assumes the program's nodes share one Ranvier `Graph`. A read of another `Graph`'s node inside a
computation is modelled as a Must edge to it, although a node reports its reads only to its own `Graph`, so in a program
with several the edge, and what is derived from it, may not exist.

Values: "violated" assumes that every write on the path changes its node's value, and that every computation on the path
produces a new value. Cutoffs (equal writes, identity cutoff, comparers, `createEffectOn`'s `act` cutoff) can stop a
particular run. The diagnostic states the assumption as a condition (section 5).

Reporting:

- **Diagnostics:** violated is a Warning; unknown is an Information diagnostic, or nothing at all (section 7); proven is
  nothing.
- **Lenses:** counts are "may" counts, and `+ unknown` marks an unknown reachable from the site.

### 6.6 The hazards

- **H1, feedback write that may never settle.** A computation C writes N, and N reaches C through tracked edges, a
  self-write included. A feedback write that settles is allowed (section 5).
  - **Proven safe** when every feedback write into C sits under a guard that stops changing the value, the condition the
    proofs' well-behaved programs meet (`Ranvier/proofs/README.md:55-57`), such as a clamp.
  - **Violated** when the write is unconditional, every edge on the path is must, and the written value always differs
    from the value read, for example `x.Value <- x.Value + 1` in an effect that reads `x`. A run's reads become the
    next run's edges, so the write must also find C among N's readers: before the write, C reads N, or a node on a must
    path from N to C, in its own body; or another node wakes C. That node has a must edge into C, the change of N does
    not reach it, and it stands for one instance. It also changes apart from C: a write that runs outside C's own runs
    targets it, or it is a signal or an editable that escapes. A memo between N and C is not one, since it changes only
    through N. Nor is a node nothing writes, or one only C writes, which C's first run may skip. Nor is an escaped memo,
    async value or boundary, since outside code can read those but not set them. Nor is a node that stands for many
    instances, where the write may change another instance than the one C reads. An effect that writes N before its
    first read of N, with nothing else waking it, runs once, and is unknown.
  - **Unknown** otherwise. The builder chooses which written-value patterns count as "always differs" and which count as
    a settling guard. Each must be sound.
- **H2, unbatched double wake.** Two writes, to N1 and N2, in one straight-line block outside any `batch` and outside
  any tracked body, where N1 and N2 both reach the same effect E. Each write flushes separately
  (`Core.fs:3400-3420`), so E runs twice and sees the state in between. Violated when both writes and both paths are
  must, the block's caller context is known to be unbatched and outside tracked bodies (section 6.2), and E exists
  when the first write runs: E is created at module initialisation, which in an exe runs before the entry point. An E
  created later (the entry point writes, then calls the function that creates E) is unknown. The diagnostic states the
  value condition and suggests wrapping the writes in `batch`.
  - **Example in `AstroShowcase`:** the page's frame callback (`tick`, `App.fs:542`) writes `yaw`, `pitch` and `dist`
    one after another inside `graph.Run` (`App.fs:706-715`). `graph.Run` activates the graph and does not batch (`Ranvier/src/Ranvier/Api.fs:923`).
    One effect reads all three (`App.fs:856`). The callback's caller is the host, so the first release reports this as
    unknown until the model declares the host callback's context.
- **H3, dead write.** A write to N where N has no tracked reader in the may graph and no reference to N escapes to
  opaque code. That is proven dead while the graph has every implementation file of the project: a file the analysis
  holds nothing of (its first extraction found an error, or it has not settled) may hold readers, so the graph is not
  complete and the write is unknown. A node escapes when code outside the assembly can reach it, and with
  `InternalsVisibleTo` a friend assembly reaches what is internal. When N escapes, the write is unknown and gets no
  diagnostic; its lens shows `+ unknown`.

---

## 7. Left to the Builder

- The `ApiModel`'s concrete format, and its full coverage of `Api.fs`, `Combinators.fs`, `Projections.fs`,
  `Collections.fs`, `Timed.fs` and `Streams.fs`.
- The sound skip test for declarations that cannot touch a node (section 6.3).
- How `ImplementationFile` declarations map to `DeclarationKey`s for reuse.
- The fragment and summary data structures, and their cache keys.
- Whether unknowns get an Information diagnostic or appear only in lens text.
- The flag name, the initialization option name, and the diagnostic source name and codes.
- Whether the lens kinds reuse `fsharp.showReferences` or add a command, if a client needs one.
- Tests (section 9).

---

## 8. Measured Cost

**Measured here.** A throwaway probe (scratchpad `walkprobe`) loaded `AstroShowcase` (20 implementation files) through the
`Rfs.Checker` and forked FCS in the `rfs` 0.1.4 global tool, on a machine with 24 logical processors and .NET 10.0.15.
For each file it timed getting the check results, then walked every `FSharpExpr` of `ImplementationFile` six times. The
median excludes the first walk, which includes JIT time.

| Measure | Result |
|---|---|
| Cold check of the project, all files settled | 6,147 ms |
| Checking all 20 files again (`CheckResultsNotKept`), summed | 3,679 ms |
| Walking every expression of all 20 files, summed median | 543 ms (14.8% of checking them again, same probe) |
| Expressions visited | 116,462 |
| Bytes allocated by the walk (short-lived) | 252.8 MB, about 2.2 KB per expression |
| Slowest single top-level declaration walk | 34.4 ms (`Fmm.fs`) |
| Per-declaration walk, 95th percentile, worst file | 3.1 ms |
| Building `CheckResults` for a promoted file, 3 largest files | 6–18 ms |
| Full walk of `PagesAstro.fs` (1,729 lines), promoted | 103 ms |
| Files with any call into Ranvier core | 3 of 20 (`App.fs`, `Harness.fs`, `Program.fs`) |
| `App.fs`: Ranvier core `create*` calls, `.Value` reads, `.Value` writes | 25, 38, 51 |
| `App.fs`: calls into Ranvier.View, against Ranvier core | 288 against 197 |

What this means for the design:

- **Locks:** a full walk under the file lock would block a new check for up to the file's walk time, 103 ms on
  `PagesAstro.fs`. Walking one declaration at a time bounds the wait at the slowest declaration, 34.4 ms in this
  project and 3.1 ms or less for 95% of declarations in every file.
- **Allocation:** allocation, not CPU time, is the walk's main cost. The sound skip test and the reuse of unchanged
  declarations (section 6.3) are what keep it small. Most `AstroShowcase` files make no Ranvier core call.
- **Ranvier.View:** most reactive code in `AstroShowcase` goes through Ranvier.View. Until that package carries
  attributes, the lenses on this app will often show `+ unknown`.

Not measured by this probe: the whole server under an edit loop with the analysis on (measured later, in
`results/reactive/report.md` §8); memory kept by fragments; the cost of interprocedural summaries.

---

## 9. Verification

- **Fixtures:** small Ranvier programs with the expected graph, lens texts and hazards, in an Expecto suite run
  unfiltered in Release like the repository's other suites.
- **Soundness against a run:** run each fixture under `Ranvier.Traced` and check that every edge the run records is in
  the static may graph, matched by site. A runtime edge missing from the static graph is a soundness bug.
- **Off costs nothing:** with the option off, the existing benchmark scenarios (`rfs-harness compare`,
  `docs/server-results.md`) match the server before this change. A test checks that no worker thread, job, fragment or
  Ranvier lens exists while the option is off, and that turning it off after it was on drops all of them.
- **Priority:** run the same scenarios with the analysis on and off. Diagnostics, semantic token and hover latencies must not regress beyond run-to-run noise on any
  scenario.
- **Projects without Ranvier:** the benchmark corpora (FSharp.Data.Adaptive, FsAutoComplete.Core, Fantomas.Core) do not
  reference Ranvier, so the comparison with the option on checks that the analysis costs nothing there.
