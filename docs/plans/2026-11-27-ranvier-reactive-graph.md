# Ranvier Reactive-Graph Analysis Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** An opt-in analysis in `ranvierautocomplete`, off by default. It extracts a Ranvier program's reactive graph from the typed tree and reports a write lens, a wake lens and three hazard diagnostics (H1–H3), each as proven, violated or unknown.

**Architecture:**
- **`src/Rfs.Reactive`**, a new library that depends only on FCS:
  - turns each top-level declaration's typed tree into a plain-data `Fragment`;
  - joins a project's fragments into a `ReactiveGraph`;
  - answers lens and hazard queries.
- **`ReactiveService` in `Rfs.Server`**, which exists only while the `RanvierAnalysis` option is on:
  - queues a job per settled file from `GraphTurn.afterPump`;
  - walks one declaration at a time under the file's check lock, on one worker thread at below-normal priority;
  - feeds two lens kinds and a `Ranvier` diagnostics source.
- **Closed files** are walked from the check results the uses pass already builds. A new internal `Rfs.Checker` hook hands those results over.

**Tech Stack:**
- F# / .NET 10, the fickle-fsharp FCS fork (branch `fickle_decl`).
- Fixtures: Ranvier 0.2.4 and Ranvier.Traced 0.2.4 (Task 3b; Tasks 1–3 ran on 0.2.0). The server's own Ranvier is also 0.2.4 (Task 3a).
- Ionide.LanguageServerProtocol 0.7.0, Expecto 11.1.1.
- No new NuGet package, and no new package reference in any shipped project.

**Spec:** `docs/specs/2026-11-27-ranvier-reactive-graph-design.md`, approved 2026-11-27. Read it before any task. Section numbers below (§6.4 and so on) are that document's.

## Global Constraints

**The option**
- Config key `RanvierAnalysis: bool`, default `false`, JSON name `RanvierAnalysis`, read like `WorkspaceDiagnostics` (`src/Rfs.Server/Config.fs`).
- CLI flag `--ranvier-analysis`, taking an optional `true`/`false`, parsed exactly like `--workspace-diagnostics`.
- Server member `RanvierServer.EnableRanvierAnalysis()`.
- **With the option off,** none of these exist: a `ReactiveService`, a worker thread, an `afterPump` step, a registered checker hook, `ranvierWrite`/`ranvierWake` lenses, `Ranvier`-source diagnostics, fragments.
  - The one addition on the default path is a tracked read of an empty `Signal<Map<_,_>>` in the publisher's open-row effect (Task 10). Task 11 benchmarks it.
- **With the option on,** only projects whose `ProjectSpec.OtherOptions` holds a `-r:` path with file name `Ranvier.dll` are analysed. Ranvier.Traced ships the same assembly name.

**Ranvier symbols.** A member is identified by its assembly (`Assembly.SimpleName = "Ranvier"`) and by the key `DeclaringEntity.FullName + "." + CompiledName`, never by display name.

**Diagnostics**
- Source `Ranvier`.
- Codes: `RVR001` (H1), `RVR002` (H2), `RVR003` (H3).
- Severity 2 (Warning), and only for violated.
- Unknown publishes nothing in this release; it shows only in lens text. My call on spec §7, chosen to avoid noise.

**Lenses**
- Data kinds `ranvierWrite` and `ranvierWake`.
- Command `fsharp.showReferences`, with the argument shape of `CodeLens.fs:468-484`.
- Exact titles are in Task 4.

**No FCS objects kept.** No type in `Rfs.Reactive.Model` holds an `FSharpExpr`, `FSharpSymbol`, `FSharpCheckFileResults` or `FSharpImplementationFileContents`.

**Units**
- A unit is one declaration line span from `ProjectGraph.DeclarationLines(file, text)`.
- It contains every `ImplementationFile` leaf (`MemberOrFunctionOrValue` or `InitAction`) whose range starts inside the span.
- Fragment reuse key: the unit's exact text, plus `envStamp`. `envStamp` is the SHA-256 hex of the `view.Before` fingerprints in order, followed by `view.Result.Fingerprints` values ordered by key.

**Builds and tests**
- Build: `$fcs = 'C:\wk\ranvier-release\fickle-fsharp\artifacts\bin\FSharp.Compiler.Service\Release\net10.0\'`, then `dotnet build RanvierFSharp.slnx -c Release "-p:FickleFcsDir=$fcs"`.
- Run a suite: `dotnet run --project <tests/X/X.fsproj> -c Release --no-build "-p:FickleFcsDir=$fcs"`. During a task, add `-- --filter-test-case "<name>"`.
- A gate is always unfiltered.

**Repository rules**
- Label every figure as measured here, from documentation, or general knowledge.
- Write scripts to files, and use absolute paths.
- Use `rfs check --fail-on-error`.
- Merging, tagging and publishing are coordinator steps.
- Pack only in Release.

## Review Focus

These inputs are implied by the spec but no main-path test covers them. Each has a test in its owning task.

1. **A file with compile errors mid-edit.** The typed tree is partial, so a fragment from it could support a false "proven".
   - Expected: a job is skipped when the result has any Error diagnostic. The file's last error-free fragments, lenses and hazards stay.
   - Test: Task 8, `a file with an error keeps its last fragments`.
2. **An edit above a Ranvier site.** Lenses come from the last graph, so their lines can be stale.
   - Expected: once the job for the new text finishes, the lens is on the new line, and the client was asked to refresh.
   - Test: Task 9, `a lens moves with its write after an edit above it`.
3. **Generic, `inline` or SRTP code that is handed a node,** for example `let inline get x = (^a: (member Value: 'b) x)`.
   - Expected: no "proven" rests on it. A `TraitCall` on a node-typed argument is an unknown edge.
   - Test: Task 2, `a trait call on a node is an unknown edge`.
4. **Nodes in collections, or passed to FSharp.Core functions** (`List.map createSignal`, `ResizeArray.Add s`).
   - Expected: the write lens shows `+ unknown`, and no H3 is reported.
   - Test: Task 3, `a node stored in a collection escapes`.
5. **The option switched off, on and off while jobs run.**
   - Expected: no worker thread is left, no `Ranvier` diagnostics remain, and the fragment count is 0.
   - Test: Task 8, `toggling while jobs run leaves nothing behind`.

---

### Task 0: Workspace and baseline

**Files:** none in the product. This task creates the fork worktree and the feature worktree.

- [ ] **Step 1: Build the FCS fork where `FickleFcsDir` expects it**
  1. Run `git -C C:\Users\shaya\RiderProjects\fickle-fsharp fetch origin fickle_decl`.
  2. Run `git -C C:\Users\shaya\RiderProjects\fickle-fsharp worktree add --detach C:\wk\ranvier-release\fickle-fsharp origin/fickle_decl`.
  3. Run `pwsh -NoProfile -File C:\wk\ranvier-release\ranvier-fsharp\build\fork.ps1 -ForkDir C:\wk\ranvier-release\fickle-fsharp`.

  Expected: six `OK:` lines, the first ending `FSharp.Compiler.Service.dll`. CI builds the same ref (`.github/workflows/ci.yml:36-37`).
- [ ] **Step 2: Create the feature worktree** with superpowers:using-git-worktrees.
  - Branch: `feat/ranvier-reactive-graph`.
  - Base: `main`, **not** the current `perf/stack-memory-and-worker-pool`. That branch holds someone else's uncommitted work and an unpushed commit.
  - Every later path is relative to this worktree.
- [ ] **Step 3: Bring the spec and plan in, and commit them**
  1. Copy `docs/specs/2026-11-27-ranvier-reactive-graph-design.md` and `docs/plans/2026-11-27-ranvier-reactive-graph.md` from `C:\wk\ranvier-release\ranvier-fsharp`.
  2. Commit them with message `docs: ranvier reactive-graph design and plan`.
- [ ] **Step 4: Baseline**
  1. Build (Global Constraints).
  2. Run `tests/Rfs.Server.Tests` and `tests/Rfs.Checker.Tests` unfiltered.
  3. Record their pass and fail counts in `results/reactive/baseline.md`, labelled measured here.

  Expected: both suites pass. If one fails, stop and report: a red baseline invalidates every later gate.
- [ ] **Step 5: Benchmark baseline, in the background on a quiet machine**
  1. Run `pwsh -NoProfile -File build/final-run.ps1 -Small -Rebuild`. It takes about 0.39 h (from documentation: `docs/server-results.md`).
  2. Move `results/server-final/` to `results/reactive/off-before/`.

---

### Task 1: `Rfs.Reactive` project, the graph model and the Ranvier API model

**Files:**
- Create: `src/Rfs.Reactive/Rfs.Reactive.fsproj`, `src/Rfs.Reactive/Model.fs`, `src/Rfs.Reactive/ApiModel.fs`
- Create: `tests/Rfs.Reactive.Tests/Rfs.Reactive.Tests.fsproj`, `Fixture.fs`, `ApiModelTests.fs`, `Program.fs`
- Create: `tests/fixtures/Reactive/Reactive.fsproj`, `Directory.Build.props`, `Directory.Packages.props`, `Basics.fs`
- Modify: `RanvierFSharp.slnx` (both projects), `.github/workflows/ci.yml` (add the suite to the `fast` matrix entry)

**Interfaces**

Produces (`Model.fs`, namespace `Rfs.Reactive`):

```fsharp
/// A source range: 1-based lines, 0-based columns, as FCS gives them. File is the full path.
type Site = { File: string; Line: int; Column: int; EndLine: int; EndColumn: int }

type NodeKind = Signal | Memo | Effect | AsyncValue | Boundary | Editable

type Certainty = Must | May

/// A project function or value. Global: FSharpMemberOrFunctionOrValue.XmlDocSig. Local: its definition site.
type SymbolKey = Global of string | Local of Site

/// What an expression that names a node resolves to, before the project join
type NodeRef =
    | Node of Site                         // a create call in this project
    | Bound of SymbolKey                   // a let-bound value or captured name; Join resolves it
    | Param of fn: SymbolKey * index: int  // a parameter, flattened index over curried and tupled groups
    | Unknown of why: string

/// The code an event runs inside, innermost first
type Frame =
    | Tracked of computation: Site * runsEveryTime: bool  // a tracked slot of the create call at that site
    | Untracked                                           // untrack, Peek scope, createEffectOn's act, createRoot's body
    | Batched                                             // batch (fun () -> ...)
    | Lambda of Site                                      // a lambda not given to a Ranvier slot
    | Body of SymbolKey                                   // a project function's body
    | ModuleInit                                          // a module-level do or let, or [<EntryPoint>]

type WrittenValue =
    /// The target's own value (.Value, .Peek or Signal.update's argument) plus or minus a nonzero integer literal,
    /// `not` of it, or an item consed onto it
    | AlwaysDiffers
    /// Any other value: the nodes it reads, and whether it calls code outside the project and FSharp.Core operators
    | Computed of reads: NodeRef list * opaque: bool

type Event =
    | Create of node: Site * kind: NodeKind * customComparer: bool * frames: Frame list
    | Bind of SymbolKey * NodeRef
    | Read of target: NodeRef * at: Site * certainty: Certainty * frames: Frame list
    | Write of target: NodeRef * at: Site * certainty: Certainty * value: WrittenValue * block: Site * frames: Frame list
    | Call of callee: SymbolKey * args: NodeRef option list * at: Site * certainty: Certainty * frames: Frame list
    | LambdaArg of lambda: Site * callee: SymbolKey * index: int * frames: Frame list  // a lambda passed to a project fn
    | Escape of target: NodeRef * at: Site * frames: Frame list    // given to opaque code, stored, returned from public

type Definition = { Key: SymbolKey; Name: string; Params: int; Public: bool; Site: Site }

type Fragment =
    { File: string
      /// The unit's first line when extracted: Fragment.rebase moves every Site of this file by the difference
      StartLine: int
      Events: Event list
      Defines: Definition list
      /// The unit contains code this release cannot model (a quotation, an object expression capturing a node)
      Opaque: bool }

module Fragment =
    val rebase: newStartLine: int -> Fragment -> Fragment
```

Produces (`ApiModel.fs`):

```fsharp
[<RequireQualifiedAccess>]   // Frame has Tracked and Untracked cases in the same namespace
type Slot = Tracked | TrackedMay | Untracked | Batch | RunsNow | Deferred
type Role =
    | Creates of NodeKind * lambdaSlots: (int * Slot) list * customComparer: bool
    | ReadsTracked | ReadsUntracked | WritesValue | Updates   // Updates: Signal.update, an untracked read then a write
    | Scope of lambda: int * Slot                             // batch, untrack, createRoot, runWithOwner, onCleanup
    | NoNodeEffect                                            // getOwner, tryGetOwner
    | Opaque                                                  // a Ranvier member this release does not model
type ApiModel = { Roles: IReadOnlyDictionary<string, Role> }
module ApiModel =
    val core: ApiModel
    /// None: not a Ranvier member. Some Opaque: a Ranvier member not in the table.
    val roleOf: ApiModel -> FSharpMemberOrFunctionOrValue -> Role option
```

Produces (`tests/Rfs.Reactive.Tests/Fixture.fs`):
- `Fixture.load: unit -> ProjectGraph * IReadOnlyDictionary<string, FileResult>` loads `tests/fixtures/Reactive` once per run, through `ProjectSpec.loadFor` and `ProjectGraph.Create`, as the spike did (scratchpad `walkprobe/Program.fs`).
- `Fixture.line: file: string -> marker: string -> int` returns the 1-based line that ends with `// @marker`.
- `Fixture.at: file -> marker -> string * int` returns `(fileName, line)`, for comparing with `Site`.

**Coverage of the first release.** This is my call on spec §7. Anything else in the Ranvier assembly is `Opaque`, which is sound: a node passed to it is an unknown edge.

| Key (`Ranvier.Api.` unless shown) | Role |
|---|---|
| `createSignal` | `Creates(Signal, [], false)` |
| `createSignalWithComparer` | `Creates(Signal, [], true)` |
| `createMemo`, `createMemoWith`, `createOptionMemo` | `Creates(Memo, [0, Slot.Tracked], false)` |
| `createMemoWithComparer`, `createOwningMemoWithComparer` | `Creates(Memo, [1, Slot.Tracked], true)` |
| `createEffect`, `createEffectNode` | `Creates(Effect, [0, Slot.Tracked], false)` |
| `createEffectOn` | `Creates(Effect, [0, Slot.Tracked; 1, Slot.Untracked], false)` |
| `createEffectOnWithComparer` | `Creates(Effect, [1, Slot.Tracked; 2, Slot.Untracked], true)` |
| `createAsync`, `createAsyncWith` | `Creates(AsyncValue, [0, Slot.TrackedMay], false)` |
| `createAsyncWithPolicy`, `createOwningAsyncWithPolicy` | `Creates(AsyncValue, [1, Slot.TrackedMay], false)` |
| `createSuspense`, `createErrorBoundary`, `createBoundary` | `Creates(Boundary, every lambda argument Slot.TrackedMay, false)` |
| `createEditable`, `createDraft` | `Creates(Editable, [0, Slot.TrackedMay], false)` |
| `untrack` | `Scope(0, Slot.Untracked)` |
| `batch` | `Scope(0, Slot.Batch)` |
| `createRoot` | `Scope(0, Slot.Untracked)` |
| `runWithOwner` | `Scope(1, Slot.RunsNow)` |
| `onCleanup` | `Scope(0, Slot.Deferred)` |
| `getOwner`, `tryGetOwner` | `NoNodeEffect` |
| `Ranvier.Signal.update` | `Updates` |
| `get_Value` and `TryValue` on every node type with them | `ReadsTracked` |
| `Peek` on every node type with it | `ReadsUntracked` |
| `set_Value` on every node type with it | `WritesValue` |

- [ ] **Step 1: Create the fixture project.**
  - `Reactive.fsproj`: `net10.0`, `PackageReference Include="Ranvier" Version="0.2.0"`, Compile `Basics.fs`. Later tasks add files.
  - `Directory.Build.props` and `Directory.Packages.props`: copy them from `tests/fixtures/Graph`, which turns central package management off.
  - `Basics.fs` holds exactly this:

```fsharp
module Basics

open Ranvier
open Ranvier.Api

let counter () =
    let count = createSignal 0 // @count
    let doubled = createMemo (fun _ -> count.Value * 2) // @doubled
    let log = ResizeArray<int>()
    createEffect (fun () -> log.Add doubled.Value) |> ignore // @logEffect
    count.Value <- 1 // @write1
    batch (fun () -> count.Value <- 2) // @write2
    log

let untracked () =
    let a = createSignal 0 // @a
    let b = createSignal 0 // @b
    createEffect (fun () -> ignore (a.Value + untrack (fun () -> b.Value))) |> ignore // @readsA
    createEffectOn (fun () -> a.Value) (fun v -> ignore (v + b.Value)) |> ignore // @onA
    b.Value <- 1 // @writeB
    a.Value <- 1 // @writeA

let branches (flag: bool) =
    let s = createSignal 0 // @s
    createEffect (fun () -> if flag then ignore s.Value) |> ignore // @mayRead
    s.Value <- 1 // @writeS

let plain (x: int) = x + 1 // @plain
```

- [ ] **Step 2: Create both projects and the empty test list.**
  - `Rfs.Reactive.fsproj`:
    - `IsPackable` false, `GenerateDocumentationFile` true;
    - Compile `Model.fs`, `ApiModel.fs`;
    - the FCS `Reference` with `HintPath $(FickleFcsDir)FSharp.Compiler.Service.dll`, as `src/Rfs.Checker/Rfs.Checker.fsproj` has it;
    - `InternalsVisibleTo` for `Rfs.Reactive.Tests` and `Rfs.Server`.
  - The test project references `Rfs.Reactive` and `Rfs.Checker`, plus Expecto. `Program.fs` runs `runTestsInAssemblyWithCLIArgs`, like the other suites.
- [ ] **Step 3: Write the failing tests** in `ApiModelTests.fs` (list `Reactive.ApiModel`):
  - `createSignal is a signal creator`: take the symbol use on line `@count` whose symbol's `DisplayName` is `createSignal`, from `GetAllUsesOfAllSymbolsInFile()`. Then `Expect.equal (ApiModel.roleOf ApiModel.core mfv) (Some(Creates(Signal, [], false))) ""`.
  - `createEffectOn tracks compute and not act`: the role is `Some(Creates(Effect, [0, Slot.Tracked; 1, Slot.Untracked], false))`.
  - `the model holds no compiler objects`: for every F# record and union type in the `Rfs.Reactive` assembly (`FSharpType.IsRecord`/`IsUnion`), no field type, generic arguments included, comes from the `FSharp.Compiler.Service` assembly. This guards the types later tasks add too.
  - `a non-Ranvier member has no role`: `ResizeArray.Add` gives `None`.
  - `every node accessor in the Ranvier assembly has a role`:
    1. Enumerate the public entities of the `Ranvier` assembly through `FSharpCheckFileResults.ProjectContext.GetReferencedAssemblies()`.
    2. For every member named `get_Value`, `set_Value`, `Peek` or `TryValue`, `roleOf` must not be `Some Opaque`.
    3. The failure message lists the keys that are `Opaque`. This finds the node types the table above must cover.
- [ ] **Step 4: Run.** `dotnet run --project tests/Rfs.Reactive.Tests/Rfs.Reactive.Tests.fsproj -c Release "-p:FickleFcsDir=$fcs"`. Expected: it fails to compile, because `ApiModel` is not defined.
- [ ] **Step 5: Implement `Model.fs` and `ApiModel.fs`** with the types and table above.
  - `roleOf` returns `None` unless `mfv.Assembly.SimpleName = "Ranvier"`.
  - Accessors are keyed by `DeclaringEntity.FullName + "." + CompiledName`, so ``Ranvier.Signal`1.get_Value`` is a key.
  - `Fragment.rebase` shifts `Line`/`EndLine` of every `Site` whose `File` is the fragment's file, `SymbolKey.Local` sites included.
- [ ] **Step 6: Run the suite.** Expected: 5 tests pass.
- [ ] **Step 7: Commit** `feat(reactive): graph model and Ranvier core API model`.

---

### Task 2: Extraction of one unit

**Files:**
- Create: `src/Rfs.Reactive/Extract.fs`
- Create: `tests/Rfs.Reactive.Tests/ExtractTests.fs`, `tests/fixtures/Reactive/Unknowns.fs`

**Interfaces**
- Consumes: `Model`, `ApiModel` (Task 1).
- Produces (`module Rfs.Reactive.Extract`):
  - `units: impl: FSharpImplementationFileContents -> spans: (int * int)[] -> (int * FSharpImplementationFileDeclaration list)[]` gives, for each span (start line, end line), its leaves in source order.
  - `canSkip: model: ApiModel -> uses: FSharpSymbolUse[] -> bool`. It is true only when no use in the span is of a Ranvier symbol, and no use's symbol has a type that mentions a Ranvier entity. The check recurses through generic arguments, function types, tuples and abbreviations. Callers pass the uses whose range starts inside the span.
  - `extract: model: ApiModel -> file: string -> startLine: int -> leaves: FSharpImplementationFileDeclaration list -> Fragment`

**`Unknowns.fs`** (add it to `Reactive.fsproj` after `Basics.fs`):

```fsharp
module Unknowns

open Ranvier
open Ranvier.Api

let inline get x = (^a: (member Value: 'b) x)

let viaTrait () =
    let t = createSignal 0 // @t
    createEffect (fun () -> ignore (get t)) |> ignore // @traitRead
    t.Value <- 1 // @writeT

let viaOpaque (sink: obj -> unit) =
    let o = createSignal 0 // @o
    sink (box o) // @escape
    o.Value <- 1 // @writeO

let bump () =
    let c = createSignal 0 // @c
    c.Value <- c.Value + 1 // @inc
```

- [ ] **Step 1: Write the failing tests** (list `Reactive.Extract`). Each test extracts the unit holding the marker's line from the fixture's `CheckResultsNotKept` and inspects `Events`.
  - `a create call is a node at its site`: `counter` has `Create` at `@count` with kind `Signal`, at `@doubled` with `Memo`, and at `@logEffect` with `Effect`.
  - `a read in a memo body is tracked and must`: there is a `Read` of `Bound(Local <count's definition site>)`, `Must`, whose frames start with `Tracked(<site of @doubled>, true)`.
  - `a write outside any body has no tracked frame`: `@write1` is a `Write`, `Must`, whose frames are `[Body(Global "M:Basics.counter")]`. Use the fixture's real `XmlDocSig` value.
  - `a write in batch has a Batched frame`: `@write2` frames start with `Batched`.
  - `untrack hides a read`: `@readsA` has a tracked read of `a` and no tracked read of `b`. "Tracked" means the innermost of `Tracked` and `Untracked` in its frames is `Tracked`.
  - `createEffectOn's act is untracked`: at `@onA`, the read of `a` is tracked and the read of `b` is not.
  - `a read under if is may`: the read of `s` at `@mayRead` is `May`.
  - `a counter increment always differs`: the `Write` at `@inc` has value `AlwaysDiffers`.
  - `a trait call on a node is an unknown edge`: at `@traitRead`, there is a `Read` with target `Unknown _` or an `Escape` of `t`, and no `Read` of `t` resolved to a node.
  - `a node passed to opaque code escapes`: at `@escape`, there is `Escape(Bound(Local <o>), _, _)`.
  - `a unit that never touches Ranvier is skipped`: `canSkip` is true for the span of `@plain`, and false for `counter`.
- [ ] **Step 2: Run.** Expected: it fails to compile, because `Extract` is not defined.
- [ ] **Step 3: Implement `Extract.fs`.** It is a recursive walk over `FSharpExpr` with the frames as an immutable list.
  - **Certainty.** Certainty becomes `May` under `IfThenElse` branches, `DecisionTree` targets, loops, `TryWith` handlers, and the right side of `&&`/`||`.
  - **Must on every run.** A `Tracked(_, true)` frame comes only from a `Tracked` slot. `TrackedMay` gives `Tracked(_, false)`. Inside such a frame every event is `May`.
  - **Calls.** A call whose `roleOf` is `None` and whose callee is in the project becomes a `Call`. One whose callee is outside the project and FSharp.Core is opaque: node arguments become `Escape`, and lambda arguments become `Lambda` frames.
  - **FSharp.Core allow-list.** These pass nodes through or ignore them: `ignore`, `id`, `box`, `unbox`, `fst`, `snd`, `Some`, `ValueSome`, `( |> )`, `( <| )`. Any other FSharp.Core call that is given a node is an `Escape`.
  - **Recursion depth.** The walk recurses. Every caller runs it on a thread with `GraphHost.StackSize` (Task 8). No caller uses a pool thread.
- [ ] **Step 4: Run the suite.** Expected: Task 1's 5 tests and these 11 pass.
- [ ] **Step 5: Commit** `feat(reactive): extract a declaration's graph fragment`.

---

### Task 3: Project join

**Files:**
- Create: `src/Rfs.Reactive/Join.fs`
- Create: `tests/Rfs.Reactive.Tests/JoinTests.fs`, `tests/fixtures/Reactive/Calls.fs`

**Interfaces**
- Consumes: `Fragment`, `Event`, `Frame` (Task 1).
- Produces (`Model.fs`, appended):

```fsharp
type Context = TopLevel | InBatch | InTracked of Site | UnknownContext
type NodeInfo =
    { Kind: NodeKind; Name: string; Many: bool; Escapes: bool; UnknownReaders: bool; CustomComparer: bool }
type WriteInfo =
    { At: Site
      Targets: Site list            // empty with TargetUnknown: an unknown target
      TargetUnknown: bool
      Contexts: Context list
      Certainty: Certainty
      Value: WrittenValue
      Writer: Site option           // the computation whose tracked body the write runs in, through calls too
      Block: Site }
type ReactiveGraph =
    { Nodes: IReadOnlyDictionary<Site, NodeInfo>
      /// Tracked edges: node -> each computation that reads it, and the edge's certainty
      Readers: IReadOnlyDictionary<Site, (Site * Certainty) list>
      Writes: WriteInfo list
      Complete: bool }              // false when any fragment is Opaque
```

- Produces (`module Rfs.Reactive.Join`): `build: Fragment list -> ReactiveGraph`.

**`Calls.fs`**:

```fsharp
module Calls

open Ranvier
open Ranvier.Api

let private total = createSignal 0 // @total
let private watcher = createEffect (fun () -> ignore total.Value) // @watcher
let private add n = total.Value <- total.Value + n // @add
let private readIt (s: Signal<int>) = s.Value // @readIt
let private reader = createMemo (fun _ -> readIt total) // @reader
do add 1 // @init
let private bumpOther () = total.Value <- 0 // @bumpOther
let private caller = createEffect (fun () -> bumpOther ()) // @caller
let private dead () =
    let d = createSignal 0 // @d
    d.Value <- 1 // @writeD
do dead ()
let shared = createSignal 0 // @shared
let bag = ResizeArray<Signal<int>>()
let stored () =
    let k = createSignal 0 // @k
    bag.Add k // @stored
    k.Value <- 1 // @writeK
```

- [ ] **Step 1: Write the failing tests** (list `Reactive.Join`). They build from every unit of the fixture.
  - `bound names resolve to their node`: the readers of `@count` include `(<@doubled site>, Must)`.
  - `a read in a called function is an edge of the caller's body`: the readers of `@total` include `@reader`, via `readIt`'s parameter.
  - `a private function called from module init runs at top level`: the write at `@add` has contexts `[TopLevel]`.
  - `a public function has an unknown caller context`: `@write1` contexts contain `UnknownContext`.
  - `a write in a tracked body names its writer`: the `WriteInfo` at `@bumpOther` has `Writer = Some <@caller site>`, and contexts `[InTracked <@caller site>]`.
  - `a node stored in a collection escapes`: `Nodes[<@k site>].Escapes` is true.
  - `a public module-level node escapes`: `Nodes[<@shared site>].Escapes` is true, and `Nodes[<@total site>].Escapes` is false.
  - `a create call in a public function is many`: `Nodes[<@count site>].Many` is true, and `Nodes[<@total site>].Many` is false.
- [ ] **Step 2: Run.** Expected: it fails to compile.
- [ ] **Step 3: Implement `Join.build`.**
  - Index every `Bind` and `Defines`.
  - Resolve `Bound` through `Bind` chains.
  - Compute function summaries and contexts to a fixpoint over the project call graph:

```text
summary(f) = for each parameter i: tracked reads, untracked reads, writes, escapes (with certainty)
context(f) = ∪ over call sites of the caller's effective context
             (innermost frame: Tracked c → InTracked c; Batched → InBatch; Untracked → the frame outside it;
              Body g → context(g); Lambda to opaque → UnknownContext; ModuleInit → TopLevel)
             ∪ {UnknownContext} when f is Public
param(f, i) = ∪ over call sites of the argument's node; Unknown if any site passes Unknown or f is Public
iterate until no summary, context or param set changes
```

  - **Certainty through calls.** An access through a call is `Must` only when the call and the callee's access are both `Must`.
  - **Opaque lambdas.** A read inside a `Lambda` frame given to opaque code sets `UnknownReaders` on its node. It adds no edge.
  - **Escapes.** A node escapes when it is bound to a `Public` definition, is an `Escape` target, or is passed to a parameter that escapes. Spec §6.2: anything accessible outside the assembly is open.
  - **Many.** A create call is `Many` when its enclosing function is `Public`, has more than one call site, or is reached from a loop or from a `Lambda` frame.
- [ ] **Step 4: Run the suite.** Expected: all tests so far pass.
- [ ] **Step 5: Commit** `feat(reactive): join fragments into a project graph`.

---

### Task 3a: The server's own Ranvier moves to 0.2.4

Added 2026-11-27 at the owner's request ("bump the server's Ranvier to 0.2.4 too"). This change ships to every user, option on or off, so its gate is every suite, and nothing else rides in its commit. It must stay one self-contained commit that could be cherry-picked into its own PR.

**Files:**
- Modify: `Directory.Packages.props`: `Ranvier` and `Ranvier.Traced` from `0.2.1` to `0.2.4`. Leave `Ranvier.Terminal` and `Ranvier.Terminal.Traced` at `0.1.3`, the newest on nuget.org (measured here, 2026-11-27).
- Modify: product code only where 0.2.4 breaks the build, with the smallest change that keeps behaviour.
- Create: `results/reactive/ranvier-0.2.4.md`, the evidence below.

**Facts (measured here, 2026-11-27):**
- `Ranvier.Terminal` 0.1.3 depends on `Ranvier.Terminal.View` 0.1.3, which depends on `Ranvier` ≥ 0.2.1. `Ranvier.Terminal.Traced` 0.1.3 depends on `Ranvier.Traced` ≥ 0.2.1 through `Ranvier.Terminal.View.Traced`. Those assemblies were compiled against 0.2.1, and `Rfs.Agent` will run them on 0.2.4.
- Ranvier 0.2.4 was built from ranvier-org/Ranvier commit `74a347974b49447b2947bb2f0cf67a165c4c1e9c`.
- `Rfs.Checker`, `Rfs.Agent`, `Rfs.Checker.Tests`, `Rfs.Server.Tests` and `Rfs.Reactive.Tests` (through `Rfs.Checker`) reference Ranvier.
- Baseline at `e08da77` plus Task 1's slnx test fix (`d7053a3`): Rfs.Checker.Tests 444/444 in 51:09; Rfs.Server.Tests 746/747 in 11:39, the one failure being the slnx project-count test that `d7053a3` fixed.

- [ ] **Step 1: Binary compatibility.** Write a script to a file (System.Reflection.Metadata, in the box). For every assembly in the `Ranvier.Terminal*` 0.1.3 packages' `lib/net10.0` (or nearest TFM) folders, list each TypeRef and MemberRef whose resolution scope is the assembly `Ranvier`, and check that it resolves in `Ranvier.dll` 0.2.4 by type full name, member name and signature blob (not by name alone). Run it for the plain and the `.Traced` packages.
  Expected: zero unresolved references. If any is unresolved, stop with BLOCKED and list them. A third-party package cannot be fixed from here; the owner decides.
- [ ] **Step 2: Bump and build.** Edit `Directory.Packages.props`, then build (Global Constraints). Also build `src/Rfs.Checker` and `src/Rfs.Agent` with `-p:RanvierTrace=true`.
  Expected: 0 errors in all three builds; no new warnings.
- [ ] **Step 3: Every suite, unfiltered.** Run each of `tests/Rfs.Checker.Tests`, `Rfs.Server.Tests`, `Rfs.Agent.Tests`, `Rfs.Lsp.Tests`, `Rfs.Harness.Tests`, `Rfs.Decl.Tests`, `Rfs.Checkpoint.Tests`, `Rfs.Reactive.Tests` once, one at a time, in the background, logging each to a file.
  Expected: Rfs.Checker.Tests 444/444, Rfs.Server.Tests 747/747, the others all pass. For any failure, re-run that suite's failing tests at the parent commit (a detached worktree of `HEAD~`, never a stash). A test that also fails there is pre-existing: record it, don't fix it. One that passes there is caused by the bump: fix it in Step 2's way, or stop with BLOCKED if the fix would change behaviour.
- [ ] **Step 4: Record** pass/fail counts and elapsed times per suite, the binary-compatibility result, and every code change in `results/reactive/ranvier-0.2.4.md`, every figure labelled measured here.
- [ ] **Step 5: Commit** `build(deps): Ranvier and Ranvier.Traced 0.2.4`, containing only this task's changes.

---

### Task 3b: Ranvier 0.2.4 in the analysis, two soundness fixes, scope CEs

Added 2026-11-27 (owner: "use newest ranvier too; check compatibility with CEs"). Spec §6.3.1 holds the rules. `docs/research/2026-11-27-ranvier-0.2.4-ce-semantics.md` holds the evidence: §6 for typed-tree shapes and keys, §7 for API drift. Where the note and this task differ, this task wins.

**Files:**
- Modify: `tests/fixtures/Reactive/Reactive.fsproj`: `Ranvier` `0.2.0` → `0.2.4`. Compile `Ces.fs` after `Calls.fs`, before `Program.fs`.
- Create: `tests/fixtures/Reactive/Ces.fs`.
- Modify: `tests/fixtures/Reactive/Program.fs`: `main` also calls `Ces.batchedWrites ()`. Keep every existing line.
- Modify: `src/Rfs.Reactive/ApiModel.fs`, `src/Rfs.Reactive/Extract.fs`, and `src/Rfs.Reactive/Model.fs` only if a new `Slot` or `Role` case needs it (update `Fragment.rebase` if a `Frame` changes).
- Create: `tests/Rfs.Reactive.Tests/CeTests.fs` (list `Reactive.Ces`). Existing test files change only where a test checks the API table.

**Interfaces**
- Consumes: `Extract`, `Join.build`, `ReactiveGraph.Readers`, `WriteInfo.Contexts`, `NodeInfo.UnknownReaders`/`ReadsUnknown` (Tasks 2–3).
- Produces, for Task 3c:
  - a role that passes an argument's flow through, a lambda included (`Delay`, `Return`, `ReturnFrom`);
  - structural handling of the builder members `Zero`, `Return`, `ReturnFrom`, `Combine`, `While`, `For` over a sequence, `TryWith`, `TryFinally` and `Using`, with:
    - `Combine`'s second part, `TryFinally`'s two parts and `Using`'s body run now, in the current frames, Must;
    - `While`'s and `For`'s bodies run now under `Frame.Loop`, May;
    - `TryWith`'s handler runs now, May.

**Fixture** (`Ces.fs`; adjust an API name only where 0.2.4 spells it differently, keeping each marker on its line; at most one create call per line):

```fsharp
module Ces

open Ranvier
open Ranvier.CE

let private a = createSignal 0 // @ceA
let private b = createSignal 0 // @ceB
let private watch = createEffect (fun () -> a.Value + b.Value |> ignore) // @ceWatch

let internal batchedWrites () =
    batched {
        a.Value <- 1 // @ceBw1
        b.Value <- 2 // @ceBw2
    }

let private peekE = createEffect (fun () -> untracked { return a.Value } |> ignore) // @ceUntracked
let private rootE = createEffect (fun () -> createRoot (fun _ -> b.Value) |> ignore) // @rootRead
let private rootCeE = createEffect (fun () -> root { return a.Value } |> ignore) // @rootCe
let private cleanupE = createEffect (fun () -> cleanup { b.Value |> ignore }) // @ceCleanup
let private seqE = createEffect (fun () -> seq { yield a.Value } |> Seq.iter ignore) // @ceSeq
let private taskE = createEffect (fun () -> (task { return b.Value }).Result |> ignore) // @ceTask

type internal OnceBuilder() =
    member _.Zero() = ()
    member _.Delay(f: unit -> unit) = f
    member _.Run(f: unit -> unit) = f ()

let internal once = OnceBuilder()
let private onceE = createEffect (fun () -> once { a.Value |> ignore }) // @ceOnce
let private dispatchE = createEffect (fun () -> dispatch Graph.Current { b.Value |> ignore }) // @ceDispatch
let private edited = createEditable (fun () -> a.Value) // @ceEditable
let private isEditedR = Editable.isEdited edited
let private structE = createEffect (fun () -> isEditedR.ReadTracked() |> ignore) // @ceStruct
```

- [ ] **Step 1: Move the fixture to 0.2.4 and add `Ces.fs`.** Build the test project (Global Constraints).
  Expected: it compiles, and every existing test passes unchanged. Task 4's six expected lens texts (task-3-report "Fix round 2") still hold.
- [ ] **Step 2: Write the failing tests** (list `Reactive.Ces`):
  - `a read inside createRoot is tracked by the enclosing effect`: `Readers[@ceB]` holds `(@rootRead, Must)`. Today it fails, because `createRoot` is modelled `Untracked`.
  - `root runs its body now in the caller's tracking`: `Readers[@ceA]` holds `(@rootCe, Must)`.
  - `batched is batch`: `@ceBw1` and `@ceBw2` have contexts `[InBatch]`.
  - `untracked records no read`: no reader in `Readers[@ceA]` is at `@ceUntracked`.
  - `cleanup runs later and untracked`: no reader in `Readers[@ceB]` is at `@ceCleanup`.
  - `seq and task bodies are opaque but sound`: `Readers[@ceA]` holds `(@ceSeq, May)` and `Readers[@ceB]` holds `(@ceTask, May)`, and both nodes have `UnknownReaders = true`.
  - `a builder defined in the project is followed`: `Readers[@ceA]` holds a reader at `@ceOnce` (May or Must).
  - `dispatch stays opaque`: `Readers[@ceB]` holds `(@ceDispatch, May)`, and `@ceB` has `UnknownReaders = true`.
  - `a node in a Ranvier struct stays a node`: `@ceStruct` has `ReadsUnknown = true`, or `Readers[@ceEditable]` holds `@ceStruct`. Today neither is true: `canBeNode` treats a Ranvier value type as data.
  - `the walk never falls back on the fixture`: no fragment of any fixture file is the walk's exception fallback.
  - `new 0.2.4 lambda creators are modelled` (ApiModel): each entry below exists in the 0.2.4 assembly with the stated slot indices.
- [ ] **Step 3: Run.** Expected: the createRoot, struct and scope-builder tests fail. The seq/task/dispatch/project-builder ones may already pass; keep them, since they pin the sound outcome.
- [ ] **Step 4: Implement.**
  - **ApiModel:**
    - `Ranvier.Api.createRoot` becomes `Scope(0, Slot.RunsNow)`, and the Model doc that lists `createRoot` under `Untracked` is corrected.
    - Add `Ranvier.IReactive`1.ReadTracked` and `Ranvier.ITryReactive`1.ReadTryTracked` as `ReadsTracked` on the receiver.
    - Add the lambda creators below. Check each index against the 0.2.4 signature by reflection, and record the check in the report.
      - `createMemoOn` and `createMemoWithOn`: Memo, `[0 Tracked; 1 Untracked]`.
      - `createMemoOnWithComparer` and `createOwningMemoOnWithComparer`: Memo, `[1 Tracked; 2 Untracked]`, custom comparer.
      - `createAsyncOn` and `createAsyncWithOn`: AsyncValue, `[0 Tracked; 1 Deferred]`.
      - `createAsyncOnWithPolicy` and `createOwningAsyncOnWithPolicy`: AsyncValue, `[1 Tracked; 2 Deferred]`.
      - `createStreamOn`: AsyncValue, `[0 Tracked; 1 Deferred]`.
      - `createStreamFoldOn`: AsyncValue, its `fold` and `start` slots `Deferred` and its `read` slot `Tracked`.
    - `Signal`/`Memo`/`AsyncMemo`/`AsyncSource`/`StreamMemo` `map`, `map2`, `zip` and `bind` stay `Opaque`: a role cannot yet say "this node argument is read by the node created".
  - **Scope CEs:**
    - The builder values `Ranvier.CE.Builders.<name>` (all fourteen) have no node effect.
    - `Delay` of `BatchedBuilder`, `UntrackedBuilder`, `CleanupBuilder` and `RootBuilder` passes its lambda through.
    - Their `Run` is a scope over the lambda that `Delay` wraps: Batch, Untracked, Deferred and RunsNow respectively.
    - Their structural members follow the Interfaces rules above. `RootBuilder.Bind`/`BindReturn` on the owner token: no read; the continuation runs now, and its parameter is an `Owner`, not a node.
    - `GraphCeExtensions.Graph.Run`/`Owner.Run` are `Scope(…, RunsNow)` over their `Delay` lambda.
    - `dispatch` and `DispatchBuilder` stay `Opaque`.
    - Members of the node builders (`MemoBuilder`, `EffectBuilder`, …) stay `Opaque` until Task 3c.
  - **Overloads:** where one key covers overloads with different semantics, choose by the first parameter's type. An overload the model does not list is `Opaque`.
  - **Extract `canBeNode`:** a Ranvier type that implements `Ranvier.IReactive`1` or `Ranvier.ITryReactive`1` can hold a node, value type or not.
- [ ] **Step 5: Run the suite.** Expected: all pass, unfiltered.
- [ ] **Step 6: Commit** `feat(reactive): Ranvier 0.2.4, createRoot runs now, scope CEs`.

---

### Task 3c: Ranvier's node-creating CEs

Spec §6.3.1. The mapping is the research note's "Mapping proposal" (M.1), with the simplifications below. Where the two differ, this task wins.

**Files:**
- Modify: `tests/fixtures/Reactive/Ces.fs` (append only), `src/Rfs.Reactive/ApiModel.fs`, `src/Rfs.Reactive/Extract.fs`, `src/Rfs.Reactive/Model.fs` if needed.
- Modify: `tests/Rfs.Reactive.Tests/CeTests.fs`.

**Interfaces**
- Consumes: Task 3b's pass-through role and structural members.
- Produces: a `Create` for every recognised node CE, at its builder keyword's range, with kind:
  - `memo`: Memo.
  - `effect`: Effect.
  - `signal`: Signal.
  - `editable` and `draft`: Editable.
  - `boundary`: Boundary.
  - `asyncMemo` and `stream`: AsyncValue.

  `row` creates no node.

**Rules.** `N` is the CE's node; "caller frames" are the frames at the `Run` call.
- **Cold `Run`** (the intrinsic key):
  - `memo` and `effect`: the body is walked in `Tracked(N, true)`.
  - `editable`, `draft` and `boundary`: the body is walked in `Tracked(N, false)`, as their `create*` slots are.
  - `asyncMemo` and `stream`: the body is walked in `Untracked :: Tracked(N, false) ::` caller frames, because their bodies are untracked except for `let!` reads.
- **Bound `Run`** (the extension key): the prefix is walked twice.
  1. Once in the caller frames, at the caller's certainty, stopping on each path at the first reactive bind, of which only the source argument is walked.
  2. Once more as cold above, at May.

  A probe cannot tell static from dynamic, so the second walk is always emitted.
- **Reactive `Bind`/`BindReturn`** (first parameter a node type, `IReactive`1`, a `MergeSources` carrier or a `withComparer`/`tryRead` wrapper):
  - The read is `Read(refs(source), source argument's range, Tracked(N, c) ::` the frames outside this CE`)`.
  - `c` is the bind's certainty in the body. Tracking resumes at N even inside a continuation.
  - The continuation is walked in `Untracked :: Tracked(N, false) ::` caller frames. Its parameter is the read value, not the node.
- **Merges and wrappers:** `MergeSources(a, b)` flows `refs a ∪ refs b`. `withComparer` and `tryRead` pass their source's refs through; `withComparer` also marks the create's custom comparer.
- **Tokens:** a token bind (`previous`, `previousOr`, `cancellationToken`, `owner`) reads nothing, and its continuation stays in the current region.
- **`return!` and `ReturnFrom m`:** a tracked read of `m` by N. A bound `return!` tail also makes the `Run` result May the refs of `m`.
- **Headers:** a `For` whose first parameter is a header type is the header, not a loop. `comparer` and `option` set the custom comparer. `pending` and `failed` lambdas are walked in `Tracked(N, false)`.
- **Timing:** a CE with a timing header (`debounce`, `throttle`, `throttleFirst`, `throttleLast`, `clock`), or whose bind source is a `debounced*`/`throttled*` call, stays entirely `Opaque`.
- **Fallback:** an `asyncMemo` task bind's continuation is `Deferred`. `stream`'s `fold` folder is opaque.
- **`signal { }`:** the body is walked once in the caller frames, Must. Its result is the initial value, not a write.
- **`row { }`:** the `Delay` lambda is a lambda value. Its bind sources are read in that lambda's frames, not resumed to any node. Its continuation is `Untracked ::` those frames.
- Any node-builder member or overload not covered here makes its whole CE `Opaque`, which is Task 3b's behaviour.

- [ ] **Step 1: Write the failing tests**, appending fixtures to `Ces.fs` with one marker per case:
  - a cold `memo { return a.Value + 1 }`: `(N, Must)` in `Readers[@ceA]`;
  - a bound `memo { let! x = a in return x + b.Value }`: `a` → N Must; no reader of `b` at N;
  - two sequential `let!`s: both sources → N;
  - a prefix read in a bound memo created inside an effect E: the read has readers E (Must) and N (May);
  - a `let!` nested inside a continuation: tracked by N;
  - `and!`: both sources → N;
  - a `previous` token: no self edge;
  - an `effect { let! x = a in b.Value <- x }`: the write's contexts are `[InTracked N]`;
  - a cold `asyncMemo { return a.Value }`: no reader of `a` at N;
  - a `debounce` header memo: its reads are May with `UnknownReaders`, as in Task 3b;
  - `withComparer`: the create's `CustomComparer = true`;
  - `signal { return a.Value }` inside an effect E: `a` → E;
  - a `row` handed to an opaque function: `UnknownReaders`.
- [ ] **Step 2: Run.** Expected: they fail.
- [ ] **Step 3: Implement** the rules above.
- [ ] **Step 4: Run the suite**, unfiltered. Expected: all pass, and Task 3b's tests are unchanged.
- [ ] **Step 5: Commit** `feat(reactive): Ranvier node CEs`.

---

### Task 4: Lens queries and their text

**Files:**
- Create: `src/Rfs.Reactive/Queries.fs`
- Create: `tests/Rfs.Reactive.Tests/QueryTests.fs`

**Interfaces**
- Consumes: `ReactiveGraph` (Task 3).
- Produces (`module Rfs.Reactive.Queries`):

```fsharp
type Timing = Now | EndOfBatch | AfterUpdate | TimingUnknown
type WriteLens = { At: Site; Effects: Site list; Memos: Site list; Timing: Timing; Unknown: bool; WakesNothing: bool }
type WakeLens = { At: Site; Signals: Site list; WriteSites: Site list; Unknown: bool }
val writeLenses: ReactiveGraph -> file: string -> WriteLens list
val wakeLenses: ReactiveGraph -> file: string -> WakeLens list   // one per Memo, Effect, AsyncValue and Boundary node
module LensText =
    val write: WriteLens -> string
    val wake: WakeLens -> string
```

**Rules**
- **Timing.**
  - Every context `TopLevel` → `Now`.
  - Every context `InBatch` → `EndOfBatch`.
  - Every context `InTracked _` → `AfterUpdate`.
  - Anything else → `TimingUnknown`.
- **`Effects` and `Memos`.** `Effects` are the effects reachable from the write's targets through `Readers`. `Memos` are the memos on some path from a target to one of `Effects`.
- **`Unknown`.** It is true when any node reachable from the write in the may graph has `Escapes` or `UnknownReaders`, when the write's target is unknown, or when the graph is not `Complete`. `Many` is not unknown here: may counts over-approximate every instance.
- **`WakesNothing`.** It is true when there are no effects and `Unknown` is false.
- **`Signals`.** The writable nodes (`Signal`, `Editable`) upstream through memos.
- **`WriteSites`.** Every `WriteInfo` that targets those signals.

**Exact text**
- **Write lens.**
  - With `WakesNothing`: `wakes nothing`.
  - Otherwise, these parts joined by ` · `:
    1. `may run {n} effect` or `may run {n} effects`;
    2. when there are memos: `via {m} memo` or `via {m} memos`;
    3. the timing: `now`, `at end of batch` or `after the current update`, left out for `TimingUnknown`.
  - Then ` + unknown` when `Unknown` is true.
- **Wake lens.** `woken by {n} signal` or `{n} signals`, then ` · {m} write site` or ` · {m} write sites`, then ` + unknown` when `Unknown` is true.

- [ ] **Step 1: Write the failing tests** (list `Reactive.Queries`). Each compares the text at a marker.
  - `@write1` is `may run 1 effect · via 1 memo`. The context is unknown, so the timing is left out.
  - `@write2` is `may run 1 effect · via 1 memo · at end of batch`.
  - `@add` is `may run 1 effect · now`. The memo `reader` leads to no effect, so it is not counted.
  - `@writeK` is `may run 0 effects + unknown`.
  - `@writeD` is `wakes nothing`.
  - `@logEffect`'s wake lens is `woken by 1 signal · 2 write sites` (`@write1`, `@write2`).
  - Pluralisation: `LensText.write` of a record with 2 effects and 0 memos is `may run 2 effects`.
- [ ] **Step 2: Run.** Expected: it fails to compile.
- [ ] **Step 3: Implement** with plain graph searches over `Readers`. Memos pass reachability on; effects end a path.
- [ ] **Step 4: Run the suite.** Expected: these pass.
- [ ] **Step 5: Commit** `feat(reactive): write and wake lens queries`.

---

### Task 5: Hazards H1, H2, H3

**Files:**
- Create: `src/Rfs.Reactive/Hazards.fs`
- Create: `tests/Rfs.Reactive.Tests/HazardTests.fs`, `tests/fixtures/Reactive/Hazards.fs`

**Interfaces**
- Consumes: `ReactiveGraph`, and reachability from `Queries` (Task 4).
- Produces (`module Rfs.Reactive.Hazards`):

```fsharp
[<RequireQualifiedAccess>]   // NodeRef has an Unknown case in the same namespace
type Verdict = Proven | Violated | Unknown of why: string
type Hazard = { Code: string; At: Site; Message: string; Verdict: Verdict; Related: Site list }
val all: ReactiveGraph -> Hazard list
```

**Rules** (spec §6.5 and §6.6, made concrete).
- **Region clean:** no node on the paths involved has `Escapes` or `UnknownReaders`, and the graph is `Complete`. Proven needs a clean region.
- **Violated** also needs every node on the path to be `Many = false`. An abstract node that stands for many instances may join paths that no single run has.

- **H1 `RVR001`.** For each write W with `Writer = Some c`, whose target N reaches c through `Readers`:
  - **Violated** when all of these hold:
    - W is `Must` and every edge on the path is `Must`;
    - every node on the path is `Many = false`;
    - W's value is `AlwaysDiffers`;
    - N is not `CustomComparer`.
  - **Proven** when all of these hold:
    - W's value is `Computed(reads, false)`;
    - no node in `reads` is reachable from N, N included;
    - N is not `CustomComparer`;
    - the region is clean.
  - **Unknown** otherwise.
  - Message: ``Feedback write: if `{N.Name}` changes on every run, the {kind} at line {c.Line} runs again forever.`` Here `{kind}` is `effect`, `memo`, `async value` or `boundary`.
- **H2 `RVR002`.** For each pair of writes W1 before W2 with the same `Block`, both `Must`, whose `Contexts` are exactly `[TopLevel]`, with distinct single targets N1 and N2, where some effect E is reached from both by all-`Must` paths over `Once` nodes:
  - **Violated** at W2, with `Related = [W1.At; E]`.
  - When the contexts include `UnknownContext`: **Unknown**.
  - Message: ``Unbatched writes: if `{N1.Name}` and `{N2.Name}` both change, the effect at line {E.Line} runs twice and sees the state in between. Wrap the writes in `batch`.``
- **H3 `RVR003`.** For each write W to a known node N:
  - **Violated** (dead) when N has no readers, and is not `Escapes` and not `UnknownReaders`.
  - When N escapes: **Unknown**.
  - Message: ``Dead write: nothing reads `{N.Name}` reactively, so this write wakes nothing.``

**`Hazards.fs` fixture:**

```fsharp
module Hazards

open Ranvier
open Ranvier.Api

let private loop = createSignal 0 // @loop
let private looper = createEffect (fun () -> loop.Value <- loop.Value + 1) // @looper
let private target = createSignal 0 // @target
let private source = createSignal 5 // @source
let private settler = createEffect (fun () -> if target.Value <> source.Value then target.Value <- source.Value) // @settler
let private x = createSignal 0 // @x
let private y = createSignal 0 // @y
let private both = createEffect (fun () -> ignore (x.Value + y.Value)) // @both
let private twoWrites () =
    x.Value <- 1 // @w1
    y.Value <- 2 // @w2
do twoWrites ()
let private batched () =
    batch (fun () ->
        x.Value <- 1 // @bw1
        y.Value <- 2) // @bw2
do batched ()
let private orphan = createSignal 0 // @orphan
do orphan.Value <- 3 // @deadWrite
```

- [ ] **Step 1: Write the failing tests** (list `Reactive.Hazards`):
  - `an unconditional increment in its own reader is violated`: H1 at `@looper`'s write is `Verdict.Violated`.
  - `a write of a value the loop cannot change settles`: H1 at `@settler` is `Verdict.Proven`. `settler` reads `target` and writes it, with a value that reads only `source`, which `target` does not reach.
  - `two unbatched writes waking one effect are violated`: H2 at `@w2` is `Verdict.Violated`, with `Related` holding `@w1` and `@both`.
  - `the same writes in batch are not reported`: there is no `RVR002` at `@bw2`.
  - `a write nothing reads is dead`: H3 at `@deadWrite` is `Verdict.Violated`.
  - `an escaped node's write is unknown, not dead`: H3 at `@writeO` (`Unknowns.fs`) is `Verdict.Unknown _`.
  - `messages state the value condition`: the H2 message contains ``if `x` and `y` both change``.
- [ ] **Step 2: Run.** Expected: it fails to compile.
- [ ] **Step 3: Implement `Hazards.all`** with the rules above.
- [ ] **Step 4: Run the suite.** Expected: these pass.
- [ ] **Step 5: Commit** `feat(reactive): hazards H1-H3 with three-state verdicts`.

---

### Task 6: Soundness against a traced run

**Files:**
- Create: `tests/fixtures/ReactiveTraced/ReactiveTraced.fsproj`, `Run.fs`, `Directory.Build.props`, `Directory.Packages.props`
- Create: `tests/Rfs.Reactive.Tests/SoundnessTests.fs`

**Interfaces**
- Consumes: `Join.build`, `ReactiveGraph.Readers` (Task 3).
- Produces: the runner's stdout, one line per observed edge, `{sourceFile}:{sourceLine} -> {readerFile}:{readerLine}`.

- [ ] **Step 1: Create the runner.**
  - It references `Ranvier.Traced` 0.2.4, and compiles `../Reactive/Basics.fs`, `../Reactive/Calls.fs` and `../Reactive/Ces.fs` as links, then `Run.fs`.
    - `Ces.fs` is the ground truth for Tasks 3b–3c's CE mapping. Every CE node's traced `Site` must map to its builder keyword's fixture line. If the trace attributes CE nodes to a Ranvier source line instead, stop with NEEDS_CONTEXT and report what `Site` holds.
    - `Hazards.fs` is left out: its `looper` never settles by design.
    - `Unknowns.fs` is left out: its `sink` is a parameter.
  - `Run.fs` calls every public scenario function: `Basics.counter`, `Basics.untracked`, `Basics.branches true`, `Basics.branches false`, `Calls.stored`, `Ces.batchedWrites` (it writes `Ces`'s signals, so its effects re-run). Referencing `Calls` and `Ces` runs their module-level `do` bindings.
  - After each call it takes `Ranvier.Trace.snapshot Graph.Current` (`Ranvier/src/Ranvier/TraceApi.fs:268`), maps `Sources` to `Site` strings through the snapshot nodes' `Site` (`File.fs:line`), and prints the union.
  - Fixture rule: at most one create call per line, because a trace site carries no column.
- [ ] **Step 2: Write the failing test.** `every traced edge is in the static may graph`:
  1. Run `dotnet run --project tests/fixtures/ReactiveTraced -c Release` in a temp copy, made with `copyFixtureDir` as in `tests/Rfs.Server.Tests/PublishFixTests.fs:18`.
  2. Parse the edges.
  3. For each edge, assert that `Readers[source]` holds a reader on the same file and line.
  4. The failure message lists every missing edge. Each one is a soundness bug.
- [ ] **Step 3: Run.** Expected: it fails until the runner prints. Then it passes. A missing edge means fixing `Extract` or `Join`, never the test.
- [ ] **Step 4: Commit** `test(reactive): traced runs stay inside the static may graph`.

---

### Task 7: Checker hook for closed files' check results

**Files:**
- Modify: `src/Rfs.Checker/FileLevel.fs`, in the uses flight around line 451, and the `ProjectShared` hooks beside `FlightHook`.
- Modify: `src/Rfs.Checker/ProjectGraph.fs`, beside `OnFlight` (line 1788).
- Test: `tests/Rfs.Checker.Tests/`, a new test in the suite file that holds the `OnFlight` tests.

**Interfaces**
- Produces:
  - `member internal ProjectGraph.OnWholeCheck(hook: string -> int64 -> FSharpCheckFileResults -> unit) : unit`.
  - The hook runs synchronously on the uses flight's thread, only for a whole-checked result (`lock = ValueNone`). It gets the path, the text version and the same `CheckResultsNotKept` object the uses were built from, after `SymbolUses.ofCheckWithParse` returns.
  - Default: no hook. The cost is one null check.

- [ ] **Step 1: Write the failing test.** `the whole-check hook sees the results the uses were built from`:
  1. Register a hook that records `(path, version, cr.ImplementationFile.IsSome)`.
  2. Read a closed file of the `Deps` fixture with `ReadInOneTurn`, which builds its uses.
  3. Expect exactly one record for that path, with `true`.
- [ ] **Step 2: Run** the Checker suite filtered to it. Expected: it fails to compile.
- [ ] **Step 3: Implement.** Bind `let checkResults = result.CheckResultsNotKept` once. Pass it to `SymbolUses.ofCheckWithParse`, then to the hook inside the `ValueNone` lock branch.
- [ ] **Step 4: Run `tests/Rfs.Checker.Tests` unfiltered.** Expected: Task 0's baseline count plus 1, all passing.
- [ ] **Step 5: Commit** `feat(checker): internal hook on whole-checked results`.

---

### Task 8: The option and `ReactiveService`

**Files:**
- Modify: `src/Rfs.Server/Config.fs` (the key), `src/Ranvier.AutoComplete/Program.fs` (the flag, help text, `RunOptions`), `src/Rfs.Server/Server.fs` (lifecycle, `EnableRanvierAnalysis`)
- Create: `src/Rfs.Server/Reactive.fs`, compiled after `Progress.fs` and before `Features/Hover.fs`
- Modify: `src/Rfs.Server/Rfs.Server.fsproj`: the Compile item, and a `ProjectReference` to `..\Rfs.Reactive\Rfs.Reactive.fsproj` with `PrivateAssets="all"`, so the `Ranvier.FSharp.Server` nuspec gets no dependency on an unpublished package.
- Modify: `src/Ranvier.AutoComplete/Ranvier.AutoComplete.fsproj`, `src/Rfs.Agent/Rfs.Agent.fsproj`, `tests/Rfs.Server.Tests/Rfs.Server.Tests.fsproj`: a plain `ProjectReference` to `Rfs.Reactive` each, so its DLL is in every output that loads `Rfs.Server`.
  - `Rfs.Agent.fsproj` has uncommitted edits on `perf/stack-memory-and-worker-pool`. Expect a merge conflict there later.
- Create: `tests/Rfs.Server.Tests/ReactiveServiceTests.fs`, and `tests/fixtures/ReactiveApp/` (a copy of `tests/fixtures/Reactive` with `Basics.fs`, `Unknowns.fs`, `Calls.fs` and `Hazards.fs`)

**Interfaces**
- Consumes: `Extract`, `Join`, `Hazards` (Tasks 2–5); `ProjectGraph.OnWholeCheck` (Task 7); `ProjectGraph.Checked`, `ReadFile`, `DeclarationLines`, `TrySettledDiagnostics`; `GraphTurn.afterPump`.
- Produces (`Reactive.fs`):

```fsharp
type internal ReactiveService =
    new: host: GraphHost * workspace: Workspace * onGraph: (ProjectGraph -> ReactiveGraph -> unit) -> ReactiveService
    /// Graph thread. Queues every file of every analysed project that TrySettledDiagnostics finds settled.
    member QueueAll: unit -> unit
    /// The last complete graph of a project, if one was built
    member GraphOf: ProjectGraph -> ReactiveGraph voption
    member internal Idle: unit -> Task          // completes when no job is queued or running
    member internal FragmentCount: int
    member internal WorkerAlive: bool
    /// Test-only: every walk waits on the gate before it starts
    member internal HoldWalks: gate: ManualResetEventSlim -> unit
    interface IDisposable                       // cancels jobs, joins the worker, drops fragments and graphs
```

- `RanvierServer` gets:
  - `member _.EnableRanvierAnalysis() : unit`, which calls `updateConfig (JObject(JProperty("RanvierAnalysis", true)))`;
  - `member internal _.Reactive: ReactiveService option`.
- `Program.fs`'s `RunOptions` gets `RanvierAnalysis: bool`. Its `runWith` callback calls `server.EnableRanvierAnalysis()` when the option is set, beside `EnableWorkspaceDiagnostics`.

**Behaviour** (spec §6.4)
- **Lifecycle.** `updateConfig` compares the old and new `RanvierAnalysis`.
  - Off → on: create the service, then `QueueAll`. Register `Checked` subscriptions and the `OnWholeCheck` hook on every analysed graph, and on each graph loaded later, at the point where `Server.fs` calls `publisher.Loaded graph`.
  - On → off: dispose the service, unregister the hook (`OnWholeCheck` with a no-op) and dispose the subscriptions.
  - Fragments and graphs are keyed by `ProjectGraph` instance. One no longer in `workspace.Projects` (a reload) is dropped at the next job.
- **Queueing.**
  - A `Checked` event for a file posts `GraphTurn.afterPump host (fun () -> offer graph path)`.
  - The queue coalesces by path: one job per path, and a newer offer cancels the running job for that path.
- **Worker.** One thread, `Thread(loop, GraphHost.StackSize, IsBackground = true, Name = "rfs-reactive", Priority = ThreadPriority.BelowNormal)`.
- **Driving a job.** A job is a `task` on the pool that drives `graph.ReadFile` once per unit.
  - Inside each `read` it runs the walk on the worker with a synchronous hand-off, the pattern of `LargeStackWorker.Run` in `StackGuard.fs`.
  - The worker never calls `ReadFile` itself, so the hand-off cannot deadlock.
  - Before each unit: check cancellation, and check that `view.Identity` equals the first unit's. If it differs, end the job; a newer one is queued.
- **Open files.** A file checked by declaration (`not view.Whole`) is walked from `view.Result.CheckResults`, which the server keeps for open files (`FileGraph.fs:1370`), under the lock `ReadFile` holds for that unit.
- **Errors.** A job whose `view.Result.Diagnostics` has an Error is skipped. The file's previous fragments stay.
- **Closed files.**
  - The `OnWholeCheck` hook stores `(path, version) → checkResults` in a slot of capacity 2 and offers the path. When the slot is full, it drops the results and offers the path anyway.
  - For a `view.Whole` file, the job uses the slot's results when the version matches `view.Version`. Otherwise it reads `view.Result.CheckResultsNotKept` on the worker.
  - The job removes the slot entry after the walk.
- **Reuse.** A unit whose cache entry has equal text and an equal `envStamp` (Global Constraints) is `Fragment.rebase`d, not walked. Skipped units (`Extract.canSkip`) store `None`.
- **After a job.** `Join.build` over all of the project's fragments, then `onGraph graph g`. The callback's lens and diagnostic consumers arrive in Tasks 9 and 10.

- [ ] **Step 1: Write the failing tests** (list `Server.Reactive`; sessions through `startSessionWith` from `PublishTests.fs:52`):
  - `the option is off by default`: `FSharpConfig.Default.RanvierAnalysis = false`, and after `Flushed`, `s.Server.Reactive = None`.
  - `the flag and the JSON key turn it on`: `parseArgs [| "--ranvier-analysis" |]` gives `RanvierAnalysis = true`. `FSharpConfig.UpdateFromJson` with `{"FSharp":{"RanvierAnalysis":true}}` sets it.
  - `turning it on extracts every file of a Ranvier project`: `prepare` calls `EnableRanvierAnalysis()`. After `Reactive.Idle()`, `FragmentCount > 0`, and `GraphOf` the project is `ValueSome`.
  - `a project without Ranvier gets no fragments`: the same, on the `Deps` fixture: `FragmentCount = 0` and `WorkerAlive` is true.
  - `a file with an error keeps its last fragments`:
    1. Record `GraphOf`.
    2. Change `Basics.fs` to add `let broken : int = "x"`.
    3. After `Idle`, the graph is the same object.
  - `turning it off drops everything`:
    1. Enable, then `Idle`.
    2. `updateConfig {"RanvierAnalysis": false}`.
    3. Expect `Reactive = None`, and no thread named `rfs-reactive` among the threads that `Process.GetCurrentProcess().Threads` can name. Assert through `WorkerAlive` before disposal and a `Join` with a 5 s timeout.
  - `toggling while jobs run leaves nothing behind`: on, off, on, off within 50 ms, with an edit in between. Then expect no `rfs-reactive` worker, and no `Ranvier`-source diagnostic in `publishesOf` after `Flushed`.
- [ ] **Step 2: Run** the filtered list. Expected: it fails to compile.
- [ ] **Step 3: Implement** the config key (default, `ApplyObject`), the CLI flag (both `=` and spaced forms, and the help line `--ranvier-analysis   Analyse Ranvier reactive graphs (off by default)`), `Reactive.fs` and the lifecycle above.
- [ ] **Step 4: Run** the filtered list. Expected: 7 pass.
- [ ] **Step 5: Run `tests/Rfs.Server.Tests` unfiltered.** Expected: the baseline count plus 7, all passing.
- [ ] **Step 6: Commit** `feat(server): opt-in reactive analysis service`.

---

### Task 9: Ranvier lenses

**Files:**
- Modify: `src/Rfs.Server/Features/CodeLens.fs` (`lenses` and `resolve`), `src/Rfs.Server/Server.fs` (pass the service; read `RefreshSupport`; send the refresh)
- Test: `tests/Rfs.Server.Tests/ReactiveServiceTests.fs`

**Interfaces**
- Consumes: `ReactiveService.GraphOf` (Task 8), `Queries.writeLenses`, `wakeLenses`, `LensText` (Task 4).
- Produces:
  - `CodeLens.lenses` gains a parameter `reactive: ReactiveService option`, placed before `graph`.
  - `CodeLens.resolve` gains the same parameter, before `lens`.
  - Data uses `makeData uri "ranvierWrite" line col`, and `"ranvierWake"` for the wake lens. `line` and `col` are the site's 0-based start.

**Behaviour**
- **Generation.**
  - With the service present and `GraphOf` the file's first owner `ValueSome g`, add one lens per `writeLenses g path` and per `wakeLenses g path`.
  - With the service absent, nothing is added: the lens list equals today's.
- **Resolve.**
  - Find the lens whose `At` starts at `(line + 1, col)` in the current graph.
  - The title is from `LensText`.
  - When the list is not empty, the command is `fsharp.showReferences`, with `[uri; position; locations]`. A write lens lists its effects' sites; a wake lens lists its write sites.
  - When no lens matches (the graph moved on), the title is `""`.
- **Refresh.**
  - In `Initialize`, store `canRefreshLenses` from `Workspace.CodeLens.RefreshSupport`.
  - In `onGraph`, compute the set of `(path, line, title)` over open documents. When it differs from the last set and `canRefreshLenses` holds, send `(client :> ILspClient).WorkspaceCodeLensRefresh()`.

- [ ] **Step 1: Write the failing tests:**
  - `a write lens shows what it may run`: open `Basics.fs` with the option on. After `Idle`, the resolved lens at `@write2` has title `may run 1 effect · via 1 memo · at end of batch`, command `fsharp.showReferences`, and one location, at `@logEffect`.
  - `a wake lens lists its write sites`: at `@logEffect`, the title is `woken by 1 signal · 2 write sites`.
  - `no Ranvier lens kinds while off`: no lens `Data.kind` starts with `ranvier`.
  - `a lens moves with its write after an edit above it`:
    1. Insert a blank line at line 1 of `Basics.fs`.
    2. After `Idle`, the `ranvierWrite` lens for `@write2` is at the old line plus 1.
    3. A `workspace/codeLens/refresh` request reached the test client, which advertised `refreshSupport: true`.
- [ ] **Step 2: Run.** Expected: they fail.
- [ ] **Step 3: Implement** the behaviour above.
- [ ] **Step 4: Run `tests/Rfs.Server.Tests` unfiltered.** Expected: all pass. That includes the existing CodeLens tests (`RenameAndIonideTests.fs:497`), updated only for the new parameter (`None`).
- [ ] **Step 5: Commit** `feat(server): Ranvier write and wake lenses`.

---

### Task 10: Hazard diagnostics through the publisher

**Files:**
- Modify: `src/Rfs.Server/Publisher.fs` (a signal, the open-row send, two members), `src/Rfs.Server/Reactive.fs` (call them from `onGraph`)
- Test: `tests/Rfs.Server.Tests/ReactiveServiceTests.fs`

**Interfaces**
- Consumes: `Hazards.all` (Task 5), and `onGraph` (Task 8).
- Produces:
  - `member internal Publisher.SetRanvierDiagnostics(byPath: IReadOnlyDictionary<string, Rfs.Lsp.Diagnostic list>) : unit`. It posts to the graph thread, and writes the signal only when a path's list differs.
  - `member internal Publisher.ClearRanvierDiagnostics() : unit`.

**Behaviour**
- Add `let mutable ranvier: Signal<Map<string, Rfs.Lsp.Diagnostic list>>`, created empty in the root beside `analyzerFlags`.
- In the open-row branch of `publishing` (around `Publisher.fs:716-728`), append `ranvier.Value |> Map.tryFind (rowKey r.Path) |> Option.defaultValue []` after `extraAnalyzers`.
- Closed rows publish no hazards in this release, as with the built-in analyzers.
- Diagnostics: `{ File = path; Range = <write site, 0-based>; Severity = 2; Code = hazard.Code; Message = hazard.Message; Source = "Ranvier" }`. Only `Verdict = Violated` produces one.
- Turning the option off calls `ClearRanvierDiagnostics` before the service is disposed.

- [ ] **Step 1: Write the failing tests:**
  - `a violated hazard is a warning on the write`: open `Hazards.fs` with the option on. After `Idle` and `Flushed`, the last publish holds `RVR002` at `@w2` with severity 2 and source `Ranvier`, and `RVR003` at `@deadWrite`.
  - `compiler diagnostics are not held for hazards`: with `ReactiveService.HoldWalks gate` closed, add a type error to the open file. Its compiler diagnostic is published while the gate is still closed. Then open the gate.
  - `unknown verdicts publish nothing`: no `Ranvier` diagnostic at `@writeO` in `Unknowns.fs`.
  - `turning it off withdraws hazards`: after off and `Flushed`, the last publish of `Hazards.fs` has no `Ranvier` diagnostic.
- [ ] **Step 2: Run.** Expected: they fail.
- [ ] **Step 3: Implement** the behaviour above.
- [ ] **Step 4: Run `tests/Rfs.Server.Tests` unfiltered.** Expected: all pass.
- [ ] **Step 5: Commit** `feat(server): publish Ranvier hazards under their own source`.

---

### Task 11: Packaging, CI, documentation and the cost gate

**Files:**
- Modify: `src/Rfs.Server/Rfs.Server.fsproj`. Pack `Rfs.Reactive.dll` into `lib/$(TargetFramework)`, the way `src/Rfs.Projects/Rfs.Projects.fsproj` packs `FSharp.Compiler.Service.dll`.
- Modify: `build/verify-packages.ps1`. Set `ExtraLibs = @('Rfs.Reactive.dll')` for `Ranvier.FSharp.Server` and `.Traced` (lines 131–132), and assert `tools/net10.0/any/Rfs.Reactive.dll` in the `Ranvier.AutoComplete` and `Ranvier.FSharp.Agent` tool packages.
- Modify: `README.md` (a short "Ranvier analysis (opt-in)" section with the flag and the key), `docs/rfs.md` if it lists server options.
- Modify: `servers.json`. Add `ranvier-reactive`, a copy of `ranvier` with `"RanvierAnalysis": true` in `initOptions`.
- Create: `results/reactive/report.md`

- [ ] **Step 1: Pack and verify.**
  1. Run `pwsh -NoProfile -File build/pack.ps1 -Configuration Release`.
  2. Run `pwsh -NoProfile -File build/verify-packages.ps1 -NupkgDir ./artifacts/nupkg`.

  Expected: verify passes with the new assertions, and fails if they are reverted (check it once).
- [ ] **Step 2: Run every suite unfiltered in Release** (Global Constraints; `AGENTS.md` lists them), plus `tests/Rfs.Reactive.Tests`. Expected: all pass. Record the counts.
- [ ] **Step 3: Cost gate, option off.**
  1. Run `build/final-run.ps1 -Small -Rebuild` on a quiet machine.
  2. Compare with `results/reactive/off-before/` with `rfs-harness compare`. Its usage is in `docs/server-results.md`.

  Expected: no scenario's diagnostics, semantic token or hover latency differs beyond run-to-run noise. The noise is the spread of `results/server-final/repeat/` (from documentation: how `docs/server-results.md` reads repeats).
- [ ] **Step 4: Cost gate, option on.** Run the same `small` scenarios for `ranvier-reactive` and compare with the option-off run. The corpora do not reference Ranvier, so the expected outcome is the same: no regression.
- [ ] **Step 5: Smoke test on `AstroShowcase`.**
  1. Open `C:\wk\ranvier-release\AstroShowcase` in a client with `RanvierAnalysis` on.
  2. Record whether `App.fs:706-715` gets `RVR002`. Spec §6.6 expects unknown, so no diagnostic, because `tick`'s caller is the host.
  3. Record the lens texts on `yaw`, `pitch` and `dist`, and the time from save to lens refresh (measured here: name the client and what was timed).
- [ ] **Step 6: Write `results/reactive/report.md`.** Include the figures from Steps 2–5, each labelled. Then list what is still not measured: memory kept by fragments, and the summaries' cost on a larger Ranvier app.
- [ ] **Step 7: Commit** `build(reactive): bundle Rfs.Reactive, document the option, record the cost gate`.
- [ ] **Step 8: Hand off.** Push the branch and open the PR with the coordinator. Merging is a coordinator step.
