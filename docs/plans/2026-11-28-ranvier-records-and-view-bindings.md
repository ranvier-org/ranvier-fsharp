# Ranvier Reactive Graph: Signals in Records and Ranvier.View Bindings Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** With the Ranvier analysis on, a write through a record field names its signal, a Ranvier.View binding counts as a reader, a write's hint (`updates 2 bindings`, with links) sits at the end of its line, and the editor shows fewer lenses. With the option off, nothing changes.

**Architecture:**
- **Fields by type (G1).** `Extract` emits a `Store` event for every value stored into a field of a project *holder* type. A field read becomes a `FieldRead` reference. `Join` resolves the reference to the field set of (type, field), and adds unknown where the holder may come from unseen code. Escape is per type and transitive.
- **Ranvier.View (G2).** A new `ViewModel` classifies each argument of a call into a checked Ranvier.View, Ranvier.Css(.View) or Hmr release, by the parameter type it is passed to. `Extract` walks a binding as a new `Binding` node with a tracked body, a handler under a new `Handler` frame, and setup and hooks once, untracked. The instance and the props are new symbol keys, `InstanceOf T` and `PropsOf P`, bound from setup results and from the props the project passes.
- **Presentation (G3).** `Queries` counts the bindings a write reaches. The server sends write hints as inlay hints from a `NoInlining` function that runs only while the analysis is on, and drops signature and references lenses on lines that carry a Ranvier lens.

**Tech Stack:**
- F# / .NET 10, the fickle-fsharp FCS fork, Ionide.LanguageServerProtocol 0.7.0, Expecto 11.1.1.
- Fixtures only: Ranvier 0.2.4, Ranvier.Traced 0.2.4, and Ranvier.View 0.2.0, Ranvier.Css 0.1.1 and Ranvier.Css.View 0.1.1 (a new fixture, Task 4).
- No new package reference in any shipped project.

**Spec:** `docs/specs/2026-11-28-ranvier-records-and-view-bindings-design.md` (the *design*), approved 2026-11-28, with its appendix `docs/specs/2026-11-28-ranvier-view-binding-api.md`. The design builds on `docs/specs/2026-11-27-ranvier-reactive-graph-design.md` (the *base spec*), and every base-spec constraint still holds. Read the design and the appendix before any task. Section numbers below (§5.1 and so on) are the design's.

## Global Constraints

**The option** (unchanged from the base plan)
- Config key `RanvierAnalysis`, CLI flag `--ranvier-analysis`, default off.
- **With the option off:** every lens, inlay hint and diagnostic is exactly what it is at 33c5c36, and no code path loads `Rfs.Reactive.dll`.
  - Server code that names an `Rfs.Reactive` type lives in a `[<MethodImpl(MethodImplOptions.NoInlining)>]` function that is called only while the analysis runs. No `task`/`async` state machine on a default path may name one. This is how commit 019e276 did it.
  - The inlay-hint handler's option-off path is the call it makes today.

**Soundness before precision (G4).** Every new answer over-approximates. Where the graph cannot see, it says unknown (`TargetUnknown`, `Escapes`, `UnknownReaders`, `ReadsUnknown`, `+ unknown`), never a confident wrong verdict.

**Symbols**
- A member is identified by its assembly and by the key `DeclaringEntity.FullName + "." + CompiledName`, never by its display name. This is the base rule; for overloads it applies through `ApiModel`'s overload handling.
- The view assemblies, by `Assembly.SimpleName`: `Ranvier.View`, `Ranvier.View.Dom`, `Ranvier.Css`, `Ranvier.Css.View`, `Ranvier.View.WebCore.Hmr`.
- **Checked versions.** A release enters `ViewModel.checkedVersions` only when Task 4's mechanical comparison and Task 2's runtime read both pass for it. These are the candidates (from documentation: the local package cache):
  - Ranvier.View and Ranvier.View.Dom: 0.2.0, 0.3.0, 0.4.0, 0.5.0, 0.7.0.
  - Ranvier.Css: 0.1.1, 0.2.0, 0.3.0, 0.3.1.
  - Ranvier.Css.View: 0.1.1, 0.2.0, 0.3.0, 0.3.1, 0.3.2.
  - Ranvier.View.WebCore.Hmr: 0.1.3.
- A call into any other version behaves as at 33c5c36.

**Model.** No type in `Rfs.Reactive.Model` holds an FCS object. The existing test `the model holds no compiler objects` guards the new cases.

**Text** (exact strings in Task 6)
- Write hints use the parts `may run N effects`, `updates N bindings`, `via N memos`, a timing, ` + unknown` and `wakes nothing`, joined by ` · `.
- Wake lens text is unchanged.

**Links.** A hint's linked part carries the command `fsharp.showReferences`, with the argument shape `ranvierCommand` builds (`src/Rfs.Server/Features/CodeLens.fs:492-501`).

**Diagnostics.** Unchanged: source `Ranvier`, codes `RVR001` to `RVR003`, a Warning only for violated.

**Builds and tests.** These are the commands in `.superpowers/sdd/2026-11-27-ranvier-reactive-graph/constraints.md`:
- `$fcs = 'C:\wk\ranvier-release\fickle-fsharp\artifacts\bin\FSharp.Compiler.Service\Release\net10.0\'`.
- Build: `dotnet build RanvierFSharp.slnx -c Release "-p:FickleFcsDir=$fcs"`.
- Run a suite: `dotnet run --project <tests/X/X.fsproj> -c Release --no-build "-p:FickleFcsDir=$fcs"`. Add `-- --filter-test-case "<name>"` while working.
- Each task ends with its suites unfiltered.
- The final gate (Task 10) runs Reactive, Server, Decl, Harness, Checkpoint, Agent and Lsp unfiltered.
- The Server suite has a known intermittent hang in its LSP test client, tracked separately. A hung run is re-run once and reported; it never counts as a pass.

**Repository rules**
- Label every figure as measured here, from documentation, or general knowledge.
- Write scripts to files, and use absolute paths.
- Use `rfs check --fail-on-error` where the exit code matters.
- Work only in this worktree.
- Never modify `C:\wk\ranvier-release\AstroShowcase`, nor the Ranvier, Ranvier.View or Ranvier.Css checkouts. Read the checkouts only with `git -C <checkout> log` and `git -C <checkout> show`. Never fetch, check out or build in them.
- `<scratchpad>` below is the session's scratchpad directory, which the controller gives each task. Committed files never contain a path under a user profile; write `<scratchpad>` or a path relative to `C:\wk\ranvier-release`.
- Never `git stash`. Never push, merge, tag, publish or open a PR. Commit on branch `worktree-feat+ranvier-reactive-graph`, with the trailer `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
- Nothing the analysis prints suggests an optimisation (base non-goal).

## Review Focus

These are the inputs the design implies that the main-path tests do not reach. Each has a test in its owning task.

1. **A lambda that reaches a binding slot as a function value, through a project helper.** AstroShowcase's `Styles.btnWhen (fun s -> …)` (Styles.fs:405-412, App.fs:1103-1105) is one.
   - Expected: the helper's lambda is walked as code the graph cannot see, so the nodes it reads get `UnknownReaders`. A write to one of them says `+ unknown`, never `wakes nothing`, and no H3 fires on it.
   - Test: Task 5, `a binding given through a project function is unknown, not missed`.
2. **A generic holder type used at two instantiations** (`Pair<Signal<int>>` and `Pair<Signal<string>>`).
   - Expected: one field set per generic definition. A read gives both nodes, `May`, never one wrong node.
   - Test: Task 3, `a generic holder's field set spans every instantiation`.
3. **A Ranvier.View release not on the checked list** (an app upgrades).
   - Expected: no call into it is classified. Its lambdas are unmodelled, as at 33c5c36, and no binding or instance comes from it.
   - Test: Task 4, `an unchecked version classifies nothing`.
4. **A settable field of a holder type that escapes.** Outside code may store its own node there.
   - Expected: a write through the field has `TargetUnknown`.
   - Test: Task 3, `a settable field of an escaped holder type may hold an unseen node`.
5. **Inlay hints when the user's type and parameter hints are both off** (the owner's setting), and inlay hints with the option off.
   - Expected with the analysis on: the Ranvier hints only.
   - Expected with the option off: exactly `InlayHints.provide`'s response.
   - Tests: Task 7, `the analysis's hints come whatever the type and parameter hint settings` and `with the option off the hints are today's`.

---

### Task 1: Probe the typed trees and record the shapes

This is the design's "measurement probe first" (§7). It writes no product code. Every later task reads its facts, and Task 10 compares its counts with the finished build.

**Files**
- Create: `results/reactive/records-probe.md`, `results/reactive/records-probe-astroshowcase.txt`, `results/reactive/records-probe-reactiveapp.txt`.
- The probe program stays in the scratchpad (`<scratchpad>\recprobe\`), uncommitted. It is modelled on `<scratchpad>\lensprobe\Program.fs`, which loads a project through `Rfs.Checker`.

**Interfaces**
- Produces the facts F1 to F9 in `records-probe.md`. Later tasks cite them by number.

- [ ] **Step 1: Make the copies.**
  1. Copy `C:\wk\ranvier-release\AstroShowcase` to `<scratchpad>\astro-rb\asis`, without `bin` and `obj`.
  2. Copy `tests/fixtures/ReactiveApp` to `<scratchpad>\astro-rb\reactiveapp`.
  3. Restore both.
- [ ] **Step 2: Write the probe.** For one project it prints these, each with file and line:
  - **F1, holder types.** Every project record, anonymous record and class with a field whose type `canBeNode` (`Extract.fs:140`) or is itself such a type, transitively. Print its fields.
    - For a class, print how its `let` fields, `val` fields and `member val` backing fields appear as `FSharpField`s, and the backing field's name.
  - **F2, stores.** Every typed-tree expression that stores into a holder field, with its `FSharpExprPatterns` case: `NewRecord`, the form `{ x with … }` takes, `NewAnonRecord`, `FSharpFieldSet`, an auto-property setter call, a constructor's field initialiser.
    - Print how `this` appears in a constructor and in a member body (`ThisValue`, or a curried parameter of the member).
  - **F3, reads.** Every `FSharpFieldGet`, `AnonRecordGet` and auto-property getter call on a holder field.
    - Also: how `box`, `:?>` and `:>` around a holder appear.
  - **F4, holder escapes under today's walk.** Every holder-typed expression that is:
    - given to code outside the project;
    - given to an FSharp.Core function outside `passThrough` (`Extract.fs:363`);
    - applied as an opaque function value;
    - returned from a function (public or not);
    - stored into a collection, a union case or a non-holder record.
  - **F5, view calls.** Every call to a member of a view assembly with a function-typed argument. Print:
    - the member key;
    - the assembly's `QualifiedName` and `FileName`;
    - the argument index;
    - the declared parameter type and the instantiated argument type;
    - whether the argument is a `Lambda`, a module function passed as a value (and its typed-tree form), a parameter, or a call's result;
    - the classification §5.2's rule gives it: Binding, Handler, run-once by name, or none.
  - **F6, setup's arrival.** The exact form in which `Component.template`'s first argument arrives (App.fs:1352): a `Lambda` wrapping a call to `setup`, a `Value`, or something else.
  - **F7, view type names.** The full names of `TemplateView`, `Component`, `Source` and `Setup`, and the generated element types' builder members (`Run`, `Delay`, `Combine`, `Yield`, `For`, `Zero`, or what they are).
    - Also: the Ranvier.Css member that `Styles.btnWhen` hands its condition to.
  - **F8, configuration.** Whether `DEBUG` is among the `--define:` options the server loads AstroShowcase with, so whether the `#if DEBUG` host call (Program.fs:76-80) is in the analysed tree.
  - **F9, interface calls.** Every call to an interface slot whose receiver's static type is a sealed project type (`use x = …` on a record).
- [ ] **Step 3: Run the probe** on both copies. Write each full listing to its `.txt` file.
- [ ] **Step 4: Write `records-probe.md`.**
  - F1 to F9 as short sections, each with counts and the cases that decide a later task's rule.
  - Label every figure measured here.
  - If a shape contradicts a rule in Tasks 3 to 5, say so first, under **Rules this changes**. The controller then rules on it before Task 3.
- [ ] **Step 5: Commit** `docs(reactive): probe record and Ranvier.View shapes on AstroShowcase and ReactiveApp`.

---

### Task 2: Runtime, host and client research

This is research; it writes no product code. It gives the runtime column of the checked list, the hot-reload host's behaviour (§5.2), Task 9's branch, and the design's "verify early" item (§5.3).

**Files**
- Create: `results/reactive/view-versions.md`.

**Interfaces**
- Produces:
  - for each candidate release: **runtime ok**, **runtime differs** (with how), or **source not found**;
  - the host finding H;
  - the headless-mount finding M;
  - the client finding C.

- [ ] **Step 1: Find each release's source.**
  - Use `git -C C:\wk\ranvier-release\Ranvier.View log --all --format="%h %ad %s"`, and the same for `C:\wk\ranvier-release\Ranvier.Css`.
  - Find the commit that sets each candidate version in its `.fsproj`.
  - A release whose commit is not in the local history: clone that checkout's `origin` URL into `<scratchpad>\src\<repo>` and look there.
  - A release found nowhere is **source not found**, and stays off the list.
- [ ] **Step 2: Read each release's runtime**, with `git show <commit>:<path>`, for the four assumptions of §5.2:
  - the render and isolated `createEffect` calls that run the bindings (TemplateDom.fs);
  - event handlers run as `runWithOwner … (untrack …)`, outside any batch;
  - placed hooks run once, untracked (Placement.fs);
  - `setup` runs under `untrack` at mount.
  - For Ranvier.Css.View, also read the `readAttribute "class"` and `"style"` funnel (Bindings.fs).
  - Record file:line for each, per release.
- [ ] **Step 3: Read the hot-reload host, finding H.**
  - Find the source of `Ranvier.View.WebCore.Hmr` 0.1.3, the same way as Step 1.
  - Record what `Dev.RunWith` does with its component and its props factory: does it render the component with the factory's result, and does it keep either where other code can reach it?
  - If the source is not found, H is **unmodelled**: Task 4 leaves `RunWith` out of the model, and Task 10 reports that.
- [ ] **Step 4: Look for a headless mount, finding M.**
  - Search Ranvier.View's test projects for a mount that runs without a window: a test backend, or a DOM double.
  - Record the path and how a test mounts a `TemplateView`, or **none**.
  - Also record which versions of `ranvier.view.traced` the local package cache holds.
- [ ] **Step 5: Read the client, finding C.**
  - In the installed Ionide 8.1.0 extension, record the `vscode-languageclient` version it bundles.
  - Record whether its client handles `workspace/inlayHint/refresh`, and whether it runs an inlay-hint label part's `command`.
  - Quote the code paths by file and identifier. Committed text names no path under a user profile.
- [ ] **Step 6: Write `view-versions.md`.** It holds:
  - a table with one row per candidate release: source commit, runtime result, and an empty **members** column that Task 4 fills;
  - then H, M and C.
- [ ] **Step 7: Commit** `docs(reactive): Ranvier.View runtime, hot-reload host and Ionide client research`.

---

### Task 3: Fields followed by type (G1)

**Files**
- Modify: `src/Rfs.Reactive/Model.fs`, `src/Rfs.Reactive/Extract.fs`, `src/Rfs.Reactive/Join.fs`.
- Create: `tests/fixtures/Reactive/Records.fs`, compiled before `Program.fs` in `Reactive.fsproj`.
- Create: `tests/Rfs.Reactive.Tests/RecordTests.fs`, compiled after `JoinTests.fs`, with test list `Reactive.Records`.

**Interfaces**
- Consumes: Task 1's F1 to F4 and F9.
- Produces (`Model.fs`):

```fsharp
type SymbolKey =
    | Global of string
    | Local of Site
    /// The field set of (holder type key, field name): every value the project stores into that field of any value of the type.
    | Field of holder: string * field: string
    /// What a project function returns, when its declared return type is a holder type.
    | Returns of SymbolKey

type NodeRef =
    | Node of Site
    | Bound of SymbolKey
    | Param of fn: SymbolKey * index: int
    | Unknown of why: string
    /// A holder value of this type built in the project: a record or anonymous-record construction, a project class's constructor.
    | Holder of typeKey: string
    /// x.F, with x of holder type T: the field set of (T, F), plus unknown when x may be a value from unseen code, or
    /// when the field can be set from outside the assembly and T escapes.
    | FieldRead of from: NodeRef * holder: string * field: string * settable: bool

type Event =
    | …                                   // every existing case, unchanged
    /// A store of value into field of holder type, through the holder reference into (Holder T for a construction).
    | Store of into: NodeRef * holder: string * field: string * value: NodeRef * at: Site
```

- `Fragment.rebase` moves the sites inside the new cases (`Returns (Local s)`, `FieldRead`'s `from`, `Store`'s `into`, `value` and `at`).

**`Records.fs`.** Adjust a spelling only where the compiler needs it, keeping each marker on its line:

```fsharp
module Records

open System
open Ranvier
open Ranvier.Api

type private Model = { Count: Signal<int>; Label: Signal<string>; Size: int }
type private Boxed = { Inner: Model }
type private Session() =
    member val State: obj = null with get, set
type private Pair<'a> = { Item: 'a }
type private Cell = { mutable Cell: Signal<int> }
type private Res =
    { R: Signal<int> }
    interface IDisposable with
        member _.Dispose() = ()
type private Leaky = { L: Signal<int> }
type private Outer = { In: Leaky }
type Shared = { S: Signal<int> }
type Open = { mutable O: Signal<int> }

let private build () =
    let count = createSignal 0 // @rcount
    let label = createSignal "" // @rlabel
    { Count = count; Label = label; Size = 1 }

let private model = build ()
let private watcher = createEffect (fun () -> ignore model.Count.Value) // @rwatch
let private bump () = model.Count.Value <- model.Count.Value + 1 // @rbump
let private relabelled = { model with Label = createSignal "x" } // @rlabel2
let private writeCopy () = relabelled.Count.Value <- 2 // @rcopy
let private writeLabel () = relabelled.Label.Value <- "y" // @rlabelw
let private boxed = { Inner = model }
let private nested () = boxed.Inner.Count.Value <- 3 // @rnested
let private session = Session()
let private viaSession () =
    session.State <- box model
    (session.State :?> Model).Label.Value <- "z" // @rsession
let private anon = {| Flag = createSignal false |} // @rflag
let private anonWrite () = anon.Flag.Value <- true // @ranon
let private pairs () =
    let a = { Item = createSignal 0 } // @pa
    let b = { Item = createSignal "s" } // @pb
    a.Item.Value <- 5 // @pairWrite
    b.Item.Value <- "t"
let private cell = { Cell = createSignal 0 } // @cell
let private reassign () =
    cell.Cell <- createSignal 9 // @cell2
    cell.Cell.Value <- 1 // @cellWrite
let private disposed () =
    use r = { R = createSignal 0 } // @res
    r.R.Value <- 1
let private leak (sink: obj -> unit) =
    let o = { In = { L = createSignal 0 } } // @leak
    sink (box o)
let shared = { S = createSignal 0 } // @shs
let writeShared (x: Shared) = x.S.Value <- 1 // @pubwrite
let opened = { O = createSignal 0 } // @opn
let private writeOpen () = opened.O.Value <- 2 // @openWrite

do
    bump (); writeCopy (); writeLabel (); nested (); viaSession (); anonWrite ()
    pairs (); reassign (); disposed (); leak ignore; writeOpen ()
```

**Rules** (§5.1, made concrete)
- **Holder type** (`isHolder: FSharpType -> bool`, private), after abbreviations are stripped:
  - a record, a class or a struct defined in the project (`inProjectEntity`), or an anonymous record;
  - with a field whose type `canBeNode` or is a holder, transitively. Each type is visited once.
  - A class's fields are its `FSharpFields`, the backing fields of `member val` included (F1).
- **Type key** (`typeKey: FSharpType -> string`, private):
  - the generic definition's `FullName`, so one field set serves every instantiation;
  - for an anonymous record, `"{|" + String.concat ";" sortedFieldNames + "|}"`. Using names only is my call on §7: two anonymous types with the same field names share one field set, which over-approximates.
- **The type rule** of `Walk`, `BindLocal`, `Apply` and `Declaration` uses `mayHold t = canBeNode t || isHolder t` where it uses `canBeNode` today. A holder the walk cannot follow is then `Unknown`, and a holder-typed parameter is a `Param`.
  - A member's receiver is its first parameter, or `this` in a constructor is `Holder T`, as F2 records.
- **Construction.** `NewRecord`, `NewAnonRecord`, and `NewObject` of a holder class give `Refs [Holder T]`.
  - For each field of node-capable or holder type, the construction emits `Store(Holder T, T, F, r, at)`, one per ref `r` of the argument's flow, and does not escape it.
  - Any other argument (a function, a collection, a template) escapes, as today.
  - A holder class's constructor is a `ProjectCall` with `stores = false`. The constructor body's stores and the call's parameters carry the arguments.
- **Copy and update** take the typed-tree form F2 records. When that form is a `NewRecord` of field reads, the rule above already covers it.
- **Field reads.** These give `Refs [ FieldRead(r, T, F, settable) ]` for each ref `r` of `x`'s flow, or `FieldRead(Unknown _, …)` when the flow is empty:
  - `FSharpFieldGet(Some x, _, F)` and `AnonRecordGet` on a holder field;
  - a call to the getter of a `member val` property (F1, F3), whose field is the backing field's name.
  - `settable` is true when the field is `mutable`, or the property has a setter, and the field or setter is accessible outside the assembly.
  - Reading a mutable field still taints the written value as opaque, as `Extract.fs:709` does now.
- **Field stores.** `FSharpFieldSet` on a holder field, and a call to a `member val` setter, emit `Store(into, T, F, r, at)`.
  - `into` is each ref of the receiver's flow.
  - The value does not escape.
  - A `member val` accessor's own declaration body is not walked; its `Definition` is kept. Outside callers are what `settable` stands for.
- **Returns.** A function whose declared return type is a holder emits `Bind(Returns key, r)` for each ref of its result, instead of escaping it. Node refs in a result escape, as today.
  - A `ProjectCall` whose type is a holder gives `Refs [Bound(Returns key)]`; any other gives `Refs []`, as today.
- **Interface calls on a sealed project type** (F9): a call to an interface slot, whose receiver's static type is a project record, a project union or a sealed project class, is a `ProjectCall` to that type's own implementing member, found through its `ImplementedAbstractSignatures`.
- **Join:**
  - `Values` gains `Holders: Set<string>`.
  - `Holder t` resolves to `{ Holders = {t} }`.
  - `Bound(Field _)` and `Bound(Returns _)` resolve through their binds with no call scope, as a `Global` does.
  - A `Store` adds its value to the binds of `Field(T, F)`.
  - `FieldRead(from, t, f, settable)` resolves to the binds of `Field(t, f)`, plus unknown when any of these holds:
    - `from` resolves to unknown;
    - `from`'s `Holders` lack `t`;
    - `settable` holds and `t` has escaped.
  - **Escaped types**, computed inside the fixpoint (`Step` reports a change when the set grows). A type escapes when:
    - it is among the `Holders` of an `Escape` target, or of an argument of a `Call` whose callee has no `Definition`;
    - it is among the `Holders` of a `Bind` to a public key: a public `Global`, or `Returns` of a public function (after the friends rule of `Project`'s constructor);
    - it is among the `Holders` of a `Store` value whose `into` resolves to unknown;
    - it is among the `Holders` of a field set of an escaped type.
  - **Escaped nodes:** today's rules, plus every node in a field set of an escaped type, plus every node of a `Store` value whose `into` resolves to unknown.
  - An escaped node keeps its reader edges (`Join.fs:3-5`).

- [ ] **Step 1: Write the failing tests** (list `Reactive.Records`, on `Join.build (Fixture.fragments ())`, with the `nodeAt`/`writeAt`/`readersOf` helpers of `JoinTests.fs`):
  - `a field read names the node stored into it`: at `@rbump`, `Targets = [@rcount]`, `TargetUnknown = false`, `Certainty = Must`.
  - `a field read in an effect is a reader edge`: the readers of `@rcount` contain `(@rwatch, Must)`.
  - `a copy-and-update keeps the other fields' nodes`: `@rcopy` has `Targets = [@rcount]`. `@rlabelw` has `Targets = [@rlabel; @rlabel2]`, `Certainty = May`, `TargetUnknown = false`.
  - `a holder inside a holder is followed`: `@rnested` has `Targets = [@rcount]`.
  - `a node through box, an auto-property and a cast`: `@rsession` has `Targets = [@rlabel; @rlabel2]`, `TargetUnknown = false`.
  - `an anonymous record's field is followed`: `@ranon` has `Targets = [@rflag]`.
  - `a generic holder's field set spans every instantiation`: `@pairWrite` has `Targets = [@pa; @pb]`, `Certainty = May`.
  - `a field assignment adds to the field set`: `@cellWrite` has `Targets = [@cell; @cell2]`, `TargetUnknown = false`.
  - `use on a record disposes through its own member`: `Nodes[@res].Escapes = false`.
  - `a holder given to opaque code escapes its type and the holders it stores`: `Nodes[@leak].Escapes = true`, and `Nodes[@rcount].Escapes = false`.
  - `a public holder value escapes its type`: `Nodes[@shs].Escapes = true`.
  - `a holder from a public function's parameter adds unknown`: `@pubwrite` has `Targets = [@shs]`, `TargetUnknown = true`.
  - `a settable field of an escaped holder type may hold an unseen node`: `@openWrite` has `Targets = [@opn]`, `TargetUnknown = true`.
  - `rebase moves the sites in stores, field reads and returns`: a synthetic fragment with one `Store`, one `FieldRead` over a `Param(Local s, 0)`, and one `Bind(Returns(Local s), …)`, rebased by +3. Every `Site` in it has moved by 3.
- [ ] **Step 2: Run.** Expected: it fails to compile (`Store` is not defined).
- [ ] **Step 3: Implement** the model cases, the extraction rules and the join rules above.
- [ ] **Step 4: Run the Reactive suite unfiltered.** Expected: the 14 new tests and every existing test pass.
  - `Stores.fs`'s `@w4` now names `a4`. The query test at `QueryTests.fs:170-180` accepts either a named target or an escaped node, so it stays green.
  - Any other existing expectation that changes is a finding: report it with the rule that changes it, and do not edit the test to pass.
- [ ] **Step 5: Commit** `feat(reactive): follow nodes through record and class fields by type`.

---

### Task 4: The Ranvier.View model and the checked list (V1)

**Files**
- Create: `src/Rfs.Reactive/ViewModel.fs`, compiled after `ApiModel.fs`.
- Create: `tests/fixtures/ReactiveView/` with `ReactiveView.fsproj`, `Directory.Build.props` and `Directory.Packages.props` (copied from `tests/fixtures/Reactive`), `Views.fs` and `Program.fs`.
- Create: `tests/Rfs.Reactive.Tests/ViewModelTests.fs`, with test list `Reactive.ViewModel`.
- Modify: `tests/Rfs.Reactive.Tests/Fixture.fs`, `results/reactive/view-versions.md` (the members column).
- Create: `results/reactive/view-members/<assembly>-<version>.txt`, one per candidate release.

**Interfaces**
- Consumes: Task 1's F5, F6 and F7; Task 2's runtime column and H.
- Produces (`ViewModel.fs`):

```fsharp
namespace Rfs.Reactive

/// How Ranvier.View runs one argument of a call (§5.2).
[<RequireQualifiedAccess>]
type ViewArg =
    /// 'inst -> T, T not a function: a binding, run many times, tracked. readsResult: Dsl.from's accessor, whose
    /// result's Value Ranvier.View reads.
    | Binding of readsResult: bool
    /// 'inst -> 'event -> unit: runs later, untracked, outside any batch and tracked body.
    | Handler
    /// Runs once per mount, untracked: the placed hooks, Dsl.view, Component.ofMembers/ofClass setup.
    | RunsOnce
    /// Component.template's setup: runs once per mount, untracked; its result is the instance.
    | Setup
    /// A props value (factory = false), or a function run once whose result is the props (factory = true):
    /// Component.render/renderWith's props, Dsl.render/renderOf's props, the hot-reload host's factory.
    | Props of factory: bool
    /// Runs at the call, any number of times: Element.For's body.
    | AtBuild
    /// Runs at the call, once: a builder's Delay.
    | Now
    /// Declared type is the instance parameter itself: an instance value, which Ranvier.View hands only to the
    /// template's functions.
    | Instance
    /// Declared type is a type of a view assembly (a template, component, source, element, part or Setup): composed
    /// into the template, not an escape.
    | Composed
    /// Anything else: walked as an argument to code outside the project, as today.
    | Unmodelled

type ViewCall =
    { /// One per argument, the receiver excluded, in order.
      Args: ViewArg list
      /// The type key of the instance the call's Binding, Handler, RunsOnce and Setup lambdas take.
      Instance: string option
      /// The type key of the props, for Setup and Props arguments.
      PropsType: string option }

module ViewModel =
    /// Assembly simple name -> its checked versions, as view-versions.md lists them.
    val checkedVersions: Map<string, string list>
    val isChecked: simpleName: string -> version: string -> bool
    /// None: m is not a member of a view assembly at a checked version.
    val classify: m: FSharpMemberOrFunctionOrValue -> argTypes: FSharpType list -> resultType: FSharpType -> ViewCall option
```

- `Fixture.fs` gains `viewDir`, `viewPath`, `loadView` and `viewFragments`. They work as `dir`, `path`, `load` and `fragments` do, over `tests/fixtures/ReactiveView`.

**The rule** (§5.2). An argument's declared type is `D` (from `m.CurriedParameterGroups`, flattened) and its instantiated type is `A`:
1. **By name.** A member key in the named table below takes the role the table gives. The table's keys are the full keys Task 1's F5 and F7 record.

   | Member (display name) | Argument | Role |
   |---|---|---|
   | `mounted`, `ref`, `widget`, `lend`, `motion`, `exit`, `reflow`, `both` (each placed hook) | the hook | `RunsOnce` |
   | `Dsl.view` | the reader | `RunsOnce` |
   | `Dsl.render`, `Dsl.renderOf` | the props function | `Props true` |
   | `Component.template` | setup | `Setup` |
   | `Component.ofMembers`, `Component.ofClass` | setup | `RunsOnce` |
   | `Component.render`, `Component.renderWith` | the props | `Props false` |
   | `Dsl.from` | the accessor | `Binding true` |
   | `Element.For` (and each element builder's `For`) | the body | `AtBuild` |
   | each element builder's `Delay` | the lambda | `Now` |
   | `Ranvier.View.WebCore.Hmr.Dev.RunWith` (only when Task 2's H confirms it) | the props factory | `Props true` |

2. **By shape.** Otherwise, `D` may be a function `G -> R`, where `G` is a generic parameter of `m` or of its declaring entity that also occurs in `m`'s declared return type or among that entity's type parameters (the *instance parameter*). Then:
   - `R` a function type `E -> unit` gives `Handler`;
   - `R` not a function type gives `Binding false`;
   - `D` the instance parameter `G` itself gives `Instance`.
3. **Composed.** Otherwise, a `D` that mentions a type defined in a view assembly gives `Composed`.
4. Otherwise, `Unmodelled`.

- `Instance` is the type key of the first parameter of the first `A` classified `Binding`, `Handler`, `RunsOnce` or `Props true`. For `Setup`, it is the type key of setup's return type.
- `PropsType` is the type key of the `'props` type argument of the `Component<_>` in the call's argument or result types.
- **Version.** It is read the way Task 2's research decides: the assembly's `QualifiedName` version when it differs per release, else the version folder of `FSharpAssembly.FileName` in the package cache. An assembly loaded from anywhere else is unchecked.

**`ReactiveView.fsproj`**
- `net10.0`, `OutputType` Exe.
- Packages: Ranvier 0.2.4, Ranvier.View 0.2.0, Ranvier.Css 0.1.1, Ranvier.Css.View 0.1.1.
- If restore or compile fails on Ranvier 0.2.4, use the Ranvier version that AstroShowcase's `obj/project.assets.json` resolves, and record it in the report.
- Compile `Views.fs`, then `Program.fs` (`[<EntryPoint>] let main _ = Views.mountIt () |> ignore; 0`).

**`Views.fs`** (a sketch). Spell element arguments, parts and the CE as AstroShowcase's App.fs:1095-1110 and 1351-1360 do, and the `styles { }` condition as F7 names it. Keep each marker on its line, and at most one lambda of interest per marked line:

```fsharp
module Views

open Ranvier
open Ranvier.Api
open Ranvier.View
open Ranvier.View.Dsl
open Ranvier.Css
open Ranvier.Css.View

type Props = { Start: Signal<int> }
type Item = { Name: string }
type State =
    { Count: Signal<int>; Label: Signal<string>; Shown: Signal<bool>; Hidden: Signal<bool>
      Spare: Signal<int>; Hooked: Signal<int>; Styled: Signal<bool>; Items: Signal<Item[]> }
type Other = { Z: Signal<int> }
type Props2 = { Seed: Signal<int> }

let private setup (_: Setup) (props: Props) : State =
    props.Start.Value <- 2 // @startWrite
    { Count = createSignal 0 // @vcount
      Label = createSignal "" // @vlabel
      Shown = createSignal true // @vshown
      Hidden = createSignal false // @vhidden
      Spare = createSignal 0 // @vspare
      Hooked = createSignal 0 // @vhooked
      Styled = createSignal false // @vstyled
      Items = createSignal [||] } // @vitems

let private bump (s: State) =
    s.Count.Value <- s.Count.Value + 1 // @vbump
    s.Label.Value <- string s.Count.Peek // @vlabelw

let private spareWrite (s: State) = s.Spare.Value <- 1 // @vspareWrite
let private hookedWrite (s: State) = s.Hooked.Value <- 1 // @vhookedWrite
let private helper (f: State -> bool) = button.disabled f

let private row: Component<unit -> Item> =
    Component.template (fun _ cur -> cur) (span () { fun (cur: unit -> Item) -> (cur ()).Name })

let private bar: TemplateView<State> =
    div () {
        span () { fun (s: State) -> string s.Count.Value } // @bText
        button (button.onClick (fun (s: State) _ -> bump s; spareWrite s; hookedWrite s)) { // @bClick
            fun (s: State) -> s.Label.Value // @bLabel
        }
        button (button.disabled (fun (s: State) -> s.Hidden.Value)) { "x" } // @bAttr
        show (fun (s: State) -> s.Shown.Value) (span () { "on" }) // @bShow
        span (span.mounted (fun (s: State) _ -> ignore s.Hooked.Value; fun () -> ())) { "m" } // @bHook
        span (styles { (* the F7 condition member *) (fun (s: State) -> s.Styled.Value) }) { "c" } // @bStyle
        span () { from (fun (s: State) -> s.Count) } // @bFrom
        button (helper (fun s -> s.Spare.Value > 0)) { "h" } // @bHelper
        each (fun (i: Item) -> i.Name) (fun (s: State) -> s.Items.Value) row // @bEach
        ul () { for i in [ 1; 2 ] do li () { string i } } // @bFor
    }

let private viewApp: Component<Props> = Component.template setup bar // @vapp

let publicBar: TemplateView<Other> = span () { fun (o: Other) -> string o.Z.Value } // @pubBind

let private setup2 (_: Setup) (p: Props2) : Other =
    p.Seed.Value <- 1 // @seedWrite
    { Z = createSignal 0 }

let publicApp: Component<Props2> = Component.template setup2 publicBar

let internal mountIt () = Component.render viewApp { Start = createSignal 1 } // @vrender
```

- [ ] **Step 1: Create the fixture** and the `Fixture.fs` functions. Restore it, and check it compiles with no error (`rfs check --fail-on-error`).
- [ ] **Step 2: Write the failing tests** (list `Reactive.ViewModel`). Each test takes the call on the marked line from the file's typed tree and classifies it with its instantiated argument types:
  - `a yielded lambda is a binding`: `@bText` and `@bLabel` give `Binding false`, with `Instance = Some "Views.State"`.
  - `an event handler is a handler`: `@bClick`'s handler gives `Handler`.
  - `attribute, show and style conditions are bindings`: `@bAttr`, `@bShow` and `@bStyle` give `Binding false`.
  - `a placed hook runs once`: `@bHook` gives `RunsOnce`.
  - `from's accessor reads what it returns`: `@bFrom` gives `Binding true`.
  - `each's key is not a binding, its items are`: `@bEach` gives `[Unmodelled; Binding false; Composed]`.
  - `a for in a template runs at build`: `@bFor`'s body gives `AtBuild`.
  - `template's setup is the setup`: `@vapp` gives `[Setup; Composed]`, with `Instance = Some "Views.State"` and `PropsType = Some "Views.Props"`.
  - `render's props are props`: `@vrender` gives `[Composed; Props false]`, with `PropsType = Some "Views.Props"`.
  - `an unchecked version classifies nothing`: `isChecked "Ranvier.View" "0.6.0" = false`, `isChecked "Ranvier.View" "0.2.0" = true`, `isChecked "Ranvier.View.WebCore.Hmr" "0.1.4" = false`.
  - `a member outside the view assemblies is not classified`: `ResizeArray.Add` gives `None`.
  - `every 0.2.0 view member classifies as the committed table says`: for every public member of the fixture's `Ranvier.View`, `Ranvier.Css` and `Ranvier.Css.View` with a function-typed parameter, the line `<key> <index> <role>` matches `results/reactive/view-members/<assembly>-<version>.txt`, in order.
- [ ] **Step 3: Run.** Expected: it fails to compile (`ViewModel` is not defined).
- [ ] **Step 4: Implement `ViewModel.fs`** with the rule and the table above. `checkedVersions` starts with 0.2.0 (Ranvier.View, Ranvier.View.Dom) and 0.1.1 (Ranvier.Css, Ranvier.Css.View).
- [ ] **Step 5: Make the member tables and the comparison.**
  1. Write a scratchpad tool, `<scratchpad>\viewmembers\`, that references the built `Rfs.Reactive.dll`.
  2. For each candidate release, make a one-file project `<scratchpad>\viewver\<id>-<version>\` that references that package.
  3. Load each project through `Rfs.Checker`, and write `results/reactive/view-members/<assembly>-<version>.txt`: one line `<key> <index> <role>` per public member with a function-typed parameter, sorted.
  4. Compare each release's table with 0.2.0's (Ranvier.View and Ranvier.View.Dom) or with 0.1.1's (Ranvier.Css and Ranvier.Css.View). In `view-versions.md`'s members column, write **same**, or the members whose role differs or that are new.
  5. A release enters `checkedVersions` only when its members are **same** and Task 2 found its runtime ok.
  6. Hmr 0.1.3 enters only when Task 2's H confirms it. Its table is the evidence; no fixture references it.
- [ ] **Step 6: Run the Reactive suite unfiltered.** Expected: every test passes.
- [ ] **Step 7: Commit** `feat(reactive): classify Ranvier.View arguments for the checked releases`.

---

### Task 5: Bindings, handlers and the instance in the walk and the join

**Files**
- Modify: `src/Rfs.Reactive/Model.fs`, `src/Rfs.Reactive/Extract.fs`, `src/Rfs.Reactive/Join.fs`.
- Create: `tests/Rfs.Reactive.Tests/ViewTests.fs`, with test list `Reactive.View`.

**Interfaces**
- Consumes: `ViewModel.classify` and `ViewArg` (Task 4); `Holder`, `FieldRead`, `Store` and `Returns` (Task 3).
- Produces (`Model.fs`):

```fsharp
type NodeKind = Signal | Memo | Effect | AsyncValue | Boundary | Editable | Binding

type SymbolKey =
    | …                                   // Task 3's cases
    /// The instances of type T that Ranvier.View hands to the bindings, handlers and hooks of templates over T.
    | InstanceOf of typeKey: string
    /// The props values given to components over 'props = P.
    | PropsOf of typeKey: string

type Frame =
    | …
    /// A Ranvier.View event handler's body: it runs later, untracked, outside any batch and tracked body, any number of times.
    | Handler of Site

type Event =
    | …
    /// Outside code reaches the values of key (InstanceOf T or PropsOf P) when by is Public: by's value or result type
    /// mentions TemplateView<T> or Component<P>.
    | Exposes of by: SymbolKey * key: SymbolKey
```

- Every `match` on `NodeKind` and `Frame` gains the new case:
  - `Join.kindName` and `Hazards.kindWord` give `"binding"`;
  - `Queries.wakeLenses` skips a `Binding`;
  - `Fragment.rebase` moves `Handler`'s site.

**Rules** (§5.2). In `Walker.Call`, `ViewModel.classify` is tried after `ApiModel.roleOf` and before the FSharp.Core and project branches. On `Some call`, `w.View(ctx, e, at, obj, args, call)` walks each argument by its role:
- **`Binding readsResult`:**
  - A `Lambda` emits `Create(lambdaSite, Binding, false, May, Lambda lambdaSite :: ctx.Frames)`. It walks the body under `Tracked(lambdaSite, true) :: Lambda lambdaSite :: ctx.Frames`, `Must`, with the lambda's parameter bound to `LFlow(Refs [ Bound(InstanceOf T) ], opaque taint)`.
  - With `readsResult`, the body's result refs get a tracked `Read` at the lambda site.
  - A function value that is not a `Lambda` is escaped as today (Review Focus 1).
- **`Handler`:** the body walks under `Handler lambdaSite :: ctx.Frames`, `Must`. The first parameter is `Bound(InstanceOf T)`; the event parameter follows the type rule.
- **`RunsOnce`:** the body walks under `Untracked :: Lambda lambdaSite :: ctx.Frames`, `May`, with the instance parameter bound. Its result escapes (`RefsOf` walks closures in it as opaque).
- **`Setup`:** walked as `RunsOnce`, with the props parameter bound to `Bound(PropsOf P)`. Each ref of its result emits `Bind(InstanceOf T, r)`, and is not escaped.
- **`Props false`:** each ref of the argument emits `Bind(PropsOf P, r)`, and is not escaped.
- **`Props true`:** walked as `RunsOnce`. Each ref of its result emits `Bind(PropsOf P, r)`, and `RefsOf` walks closures in the result as opaque.
- **`AtBuild`:** as `Slot.Loop`. **`Now`:** as `Slot.RunsNow`.
- **`Instance`:** each ref of the argument emits `Bind(InstanceOf T, r)`, and is not escaped.
- **A module function passed as a value.** If F6 shows that a function such as `setup` arrives as a value rather than a `Lambda`, then `Binding`, `Handler`, `RunsOnce`, `Setup` and `Props true` treat it as a lambda whose body calls that function with the bound parameters.
- **`Composed`:** walked, and its flow dropped (no escape).
- **`Unmodelled`:** as `OpaqueCall` treats an argument.
- The receiver is `Composed` when its type is a view-assembly type, and escaped otherwise.
- The call's value is `Refs []`.
- `Component.ofMembers` and `Component.ofClass` emit `Bind(InstanceOf T, Unknown "a component whose instance Ranvier.View builds")`.

**Exposure**
- A `Declaration` whose value type or return type mentions `TemplateView<T>` emits `Exposes(key, InstanceOf T)`. One that mentions `Component<P>` emits `Exposes(key, PropsOf P)`.
- Wherever the walk escapes an argument expression whose type mentions `TemplateView<T>` or `Component<P>`, it emits `Bind(InstanceOf T, Unknown "a template given to code the graph cannot see")` or `Bind(PropsOf P, …)`. These places are:
  - `EscapeArgs`;
  - `Core`'s argument loop;
  - an `Application` whose function is applied opaquely;
  - `FSharpFieldSet`, `ILFieldSet` and `AddressSet` values;
  - `NewDelegate`;
  - the unmodelled-form fallback;
  - a `ProjectCall` argument whose declared parameter type does not mention the same type.
- A public `Component<P>` adds unknown to `PropsOf P` only, never to an `InstanceOf`.

**Join**
- `InstanceOf` and `PropsOf` keys resolve through their binds with no call scope. With no bind, a key is unknown, as any key is.
- `Exposes(by, key)` binds `Unknown` to `key` when `by`'s definition is `Public`, after the friends rule.
- `EnvsOf`: `Handler _ :: _` gives `[ finish p topLevel ]`: context `TopLevel`, or `InBatch` under a batch inside the handler; untracked; `NoWriter`; `Must`; not opaque.
- `runsMany` and `repeatsWithin` count `Handler` as they count `Lambda`.
- A `Binding` node is `Many`, through its `Lambda` frame.

- [ ] **Step 1: Write the failing tests** (list `Reactive.View`, on `Join.build (Fixture.viewFragments ())`):
  - `a yielded lambda is a binding that reads the instance's field`: `Nodes` has a `Binding` on `@bLabel`. The readers of `@vlabel` contain `(<@bLabel binding>, Must)`.
  - `attribute, show, style and from bindings read their signals`: the readers of `@vhidden`, `@vshown`, `@vstyled` and `@vcount` contain the bindings on `@bAttr`, `@bShow`, `@bStyle` and `@bFrom`.
  - `each's items are a binding`: the readers of `@vitems` contain the binding on `@bEach`.
  - `a handler's writes run at top level`: `@vbump` has `Contexts = [TopLevel]`, `Writer = None` and `Targets = [@vcount]`.
  - `the instance is what setup returns`: `@vbump` and `@vlabelw` have `TargetUnknown = false`.
  - `a placed hook reads nothing reactively`: the readers of `@vhooked` are empty, and `Nodes[@vhooked].UnknownReaders = false`.
  - `props come from what the project renders`: `@startWrite` has `Targets = [<the createSignal on @vrender>]` and `TargetUnknown = false`.
  - `a public component's props are unknown`: `@seedWrite` has `TargetUnknown = true`.
  - `a public template's instance is unknown`: `Nodes[<@pubBind binding>].ReadsUnknown = true`, and `Nodes[<@bLabel binding>].ReadsUnknown = false`.
  - `a binding given through a project function is unknown, not missed`: `Nodes[@vspare].UnknownReaders = true`.
  - `a binding is many`: `Nodes[<@bText binding>].Many = true`.
- [ ] **Step 2: Run.** Expected: it fails to compile (`Binding` is not a `NodeKind`).
- [ ] **Step 3: Implement** the model cases, `w.View`, exposure, and the join rules.
- [ ] **Step 4: Run the Reactive suite unfiltered.** Expected: all tests pass; Tasks 1 to 4's tests are unchanged.
- [ ] **Step 5: Commit** `feat(reactive): Ranvier.View bindings, handlers, setup and props in the graph`.

---

### Task 6: Write queries, text and hazards with bindings

**Files**
- Modify: `src/Rfs.Reactive/Queries.fs`, `src/Rfs.Reactive/Hazards.fs`.
- Modify: `tests/Rfs.Reactive.Tests/QueryTests.fs`, `tests/Rfs.Reactive.Tests/HazardTests.fs`.

**Interfaces**
- Consumes: `NodeKind.Binding` (Task 5).
- Produces:
  - `WriteLens` gains `Bindings: Site list`: the bindings the write may run, directly or through computations.
  - `LensText.writeParts: WriteLens -> (string * Site list) list`: the text's segments, each with the sites it links to. `String.concat "" (List.map fst (writeParts l)) = LensText.write l` holds for every `l`.

**Rules**
- **`reach`.** A `Binding` ends a path as an `Effect` does.
- **Memos.** `Memos` are the computations on a path from the targets to an effect or a binding.
- **`Timing`** is `TimingUnknown` when any of these holds; otherwise it is `timingOf` the contexts, as today:
  - `Effects` and `Bindings` are both empty;
  - a path passes an async value.
- **`WakesNothing`** is `Effects`, `Bindings` both empty and not `Unknown`.
- **Exact text**, segments in this order:
  1. `may run N effect(s)`, linking `Effects`, when `Effects` is non-empty or `Bindings` is empty;
  2. `updates N binding(s)`, linking `Bindings`, when `Bindings` is non-empty;
  3. `via N memo(s)`, when `Memos` is non-empty;
  4. `now`, `at end of batch` or `after the current update`, from `Timing`;
  - then ` + unknown` when `Unknown`.
  - The parts are separated by the segment ` · `.
  - `WakesNothing` is the single segment `wakes nothing`.
  - Plural: `1 effect`, `2 effects`; the same for bindings and memos.
- **Hazards.** Every place `Hazards.fs` treats `Effect` as the computation a write wakes treats `Binding` the same: `effectsIn`, H2's double run, and H1's feedback region.
  - H2's message names the computation with `kindWord`: "the binding at line N runs twice".
  - A binding is `Many`, so the existing rules give it `Unknown` where they require a single instance. That is intended.
  - H3 is unchanged: a binding edge is a reader.

- [ ] **Step 1: Write the failing tests.**
  - In `QueryTests.fs`, exact text from hand-built `WriteLens` values:
    - `{ Effects = []; Bindings = [b]; Memos = []; Timing = Now; Unknown = false }` gives `updates 1 binding · now`.
    - `{ Effects = [e]; Bindings = [b1; b2; b3]; Timing = Now }` gives `may run 1 effect · updates 3 bindings · now`.
    - `{ Effects = []; Bindings = [b]; Timing = TimingUnknown; Unknown = true }` gives `updates 1 binding + unknown`.
    - `{ Effects = []; Bindings = []; Unknown = true }` gives `may run 0 effects + unknown`.
    - `{ Effects = [e]; Bindings = [b]; Memos = [m]; Timing = EndOfBatch }` gives `may run 1 effect · updates 1 binding · via 1 memo · at end of batch`.
  - `the parts join to the text`: for each value above, the `writeParts` invariant holds, and the linked segments carry exactly `Effects` and `Bindings`.
  - On the view fixture's graph:
    - `a write a binding reads updates it`: the lens at `@vlabelw` has `Bindings = [<@bLabel binding>]` and `WakesNothing = false`, and its text is `updates 1 binding · now`.
    - `a write only a helper's binding reads is unknown, not dead`: the lens at `@vspareWrite` has `Unknown = true` and `WakesNothing = false`.
    - `no wake lens on a binding`: `wakeLenses` of `Views.fs` has no lens on a `Binding` site.
  - In `HazardTests.fs`:
    - `no dead write on a write a binding reads`: `Hazards.all` of the view graph has no `RVR003` at `@vlabelw` or `@vbump`.
    - `a dead write in a handler is still dead`: `@vhookedWrite` (read only by the untracked hook) has an `RVR003` with verdict `Violated`.
- [ ] **Step 2: Run.** Expected: it fails to compile (`Bindings` is not a field of `WriteLens`).
- [ ] **Step 3: Implement** the rules.
- [ ] **Step 4: Run the Reactive suite unfiltered.** Expected: all pass. Existing exact-text tests keep their strings: with no bindings, the text is unchanged.
- [ ] **Step 5: Commit** `feat(reactive): count the bindings a write updates`.

---

### Task 7: Write hints become inlay hints

**Files**
- Create: `src/Rfs.Server/Features/RanvierHints.fs`, compiled after `Features/InlayHints.fs`.
- Modify: `src/Rfs.Server/Server.fs` (the inlay-hint handler, the hint refresh, the capability), `src/Rfs.Server/Client.fs`, `src/Rfs.Server/Features/CodeLens.fs` (the write lens is no longer sent).
- Modify: `tests/Rfs.Server.Tests/ReactiveServiceTests.fs`, and the test client's initialize capabilities.

**Interfaces**
- Consumes: `Queries.writeLenses` and `LensText.writeParts` (Task 6); `ReactiveService.GraphOf` (`src/Rfs.Server/Reactive.fs:1005`).
- Produces (`module internal Rfs.Server.RanvierHints`, every function `NoInlining`):
  - `hints: service: ReactiveService -> graph: ProjectGraph -> path: string -> lines: string[] -> range: Range -> InlayHint[]`.
  - `hintTexts: service: ReactiveService -> graph: ProjectGraph -> path: string -> (int * string) list`: the (0-based line, text) of each hint, for the refresh comparison.
  - `RanvierClient.WorkspaceInlayHintRefresh()` sends `workspace/inlayHint/refresh`.

**Behaviour** (§5.3)
- **Hint per write.**
  - One hint per write lens whose write ends inside `range`.
  - Position: line `At.EndLine - 1`, character the length of that line's text (CR trimmed).
  - `PaddingLeft = Some true`; `Kind`, `Tooltip` and `TextEdits` are `None`.
  - `Label` is one `InlayHintLabelPart` per segment of `writeParts`. A segment with sites gets the `ranvierCommand` command: the write's uri, the write's start position, and the sites.
  - Several writes on one line give one hint each, in column order.
- **The handler.**
  - `TextDocumentInlayHint` reads `reactive` once.
  - `None` makes the call it makes today, unchanged.
  - `Some service` returns `InlayHints.provide`'s hints, then `RanvierHints.hints` over the `graph.LatestParse` text. The Ranvier hints come whatever `typeAnnotations` and `parameterNames` say; `.fsi` files get none.
- **Refresh.**
  - `canRefreshHints` comes from `p.Capabilities.Workspace.InlayHint.RefreshSupport`, as `canRefreshLenses` does (Server.fs:748-751).
  - The graph thread keeps `hintTexts` as it keeps `lensTitles` (Server.fs:123, 150-165): `onGraph` computes them on the worker and posts them.
  - When they differ, and the client can refresh, the server sends `workspace/inlayHint/refresh`.
  - `withdrawLenses` also empties `hintTexts` and asks for a hint refresh.
- **The write lens goes.** `ranvierTitled` (CodeLens.fs:125-130) lists wake lenses only. `ranvierResolved`'s `ranvierWrite` branch is removed; an unknown kind resolves to the empty command, as today.

- [ ] **Step 1: Write the failing tests** (in `ReactiveServiceTests.fs`, with a helper `hintsOf s path` that sends `textDocument/inlayHint` over the whole file, and a helper `hintAt s path marker`).
  - Convert the write-lens tests:
    - `a write hint shows what it may run`: replaces "a write lens shows what it may run". At `@write2` in ReactiveApp's `Basics.fs`, the label parts join to `may run 1 effect · via 1 memo · at end of batch`. The effects part's command is `fsharp.showReferences`, with one location at `@logEffect`.
    - `a hint with an empty list has no command`: replaces the write half of "a lens with an empty list has a title and no command…". At `@writeD` the hint is `wakes nothing`, and no part has a command.
    - `a hint moves with its write after an edit above it`: replaces "a lens moves with its write after an edit above it", for hints.
  - Keep `no Ranvier lens kinds while off`, and add: `no write lens is sent while on`: no lens of kind `ranvierWrite`.
  - `the hint sits at the end of its line`: at `@write2`, the position's character equals that line's length.
  - `several writes on one line get a hint each`: two hints at the same position, in column order, on the line `@twoWrites`. That line goes in a new function at the end of ReactiveApp's `Basics.fs`: two new signals and one line that writes both. No existing test counts them.
  - `a write a binding reads links its binding`: on the view fixture (`tests/fixtures/ReactiveView`), the hint at `@vlabelw` joins to `updates 1 binding · now`. The bindings part's command has one location, on the `@bLabel` line.
  - `the analysis's hints come whatever the type and parameter hint settings`: with `typeAnnotations` and `parameterNames` both false, the Ranvier hints are there.
  - `with the option off the hints are today's`: with the analysis off, `hintsOf` equals what `InlayHints.provide` gives for the same file and settings, part for part.
  - `the client is asked to refresh hints when a hint changes`: an edit that changes a write's hint gives one more `workspace/inlayHint/refresh`. A client that declares no refresh support gets none.
  - `turning it off asks the client to refresh hints, and the hints are gone`.
- [ ] **Step 2: Run** the new tests. Expected: they fail (no hints, no refresh).
- [ ] **Step 3: Implement** `RanvierHints.fs`, the handler, the refresh, the client method, and the lens change. The test client declares `workspace.inlayHint.refreshSupport` where it declares the code-lens refresh support.
- [ ] **Step 4: Run the Server suite unfiltered**, then the Reactive suite. Expected: all pass.
- [ ] **Step 5: Commit** `feat(server): Ranvier write hints are inlay hints at the end of the line`.

---

### Task 8: Fewer lenses

**Files**
- Modify: `src/Rfs.Server/Features/CodeLens.fs` (`lenses`, CodeLens.fs:144-219).
- Modify: `tests/Rfs.Server.Tests/ReactiveServiceTests.fs`.

**Interfaces**
- Consumes: `ranvierLenses` (CodeLens.fs:138-142), which after Task 7 makes wake lenses only.

**Behaviour** (§5.3, G3 b to d)
- **Suppression.** While `reactive` is `Some`, `lenses` computes the Ranvier lenses first. A navigation declaration whose line (`decl.Range.StartLine - 1`) holds a Ranvier lens gets neither a signature nor a references lens. The set of lines is a `HashSet<int>` built from the lenses' `Range.Start.Line`, so no `Rfs.Reactive` type enters `lenses`' state machine.
- **`replaceCodeLens`.** With `reactive` `Some`, it returns the Ranvier lenses only. With `None`, it returns `[||]`, as today.
- **With the option off,** `lenses` is today's code path, unchanged.

- [ ] **Step 1: Write the failing tests** (on ReactiveApp):
  - `a line with a wake lens has no signature or references lens`: on `@iterReader`'s line in `Calls.fs`, a module-level declaration, the lenses are exactly one, of kind `ranvierWake`.
  - `a named effect's line has only its wake lens`: the same on `@watcher` in `Calls.fs`. This is G3 (d).
  - `other declarations keep their lenses`: a declaration with no Ranvier lens (`@plain` in ReactiveApp's `Basics.fs`, or the nearest plain function) keeps both its signature and its references lens.
  - `replaceCodeLens keeps the Ranvier lenses`: with `FSharp.lineLens.enabled` set to `replaceCodeLens`, the lenses are all `ranvierWake`, and there is at least one.
  - `with the option off replaceCodeLens sends no lens`: the response is empty.
  - `with the option off the lenses are today's`: on `Basics.fs`, the count and kinds of lenses equal those of a run with the option off at the start of this task. Record the expected list in the test as literal data, taken before the change.
- [ ] **Step 2: Run.** Expected: the suppression and `replaceCodeLens` tests fail.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run the Server suite unfiltered.** Expected: all pass.
- [ ] **Step 5: Commit** `feat(server): no signature or references lens on a line with a Ranvier lens`.

---

### Task 9: Runtime check (§6, item 8)

**Files**
- Modify: `tests/fixtures/ReactiveTraced/ReactiveTraced.fsproj` (link `../Reactive/Records.fs`), `tests/fixtures/ReactiveTraced/Run.fs`, `tests/Rfs.Reactive.Tests/SoundnessTests.fs`.
- Only if Task 2's M found a headless mount: create `tests/fixtures/ReactiveViewTraced/`.

**Interfaces**
- Consumes: Task 3's fixture, Task 5's view fixture, Task 2's M.

**G1.**
- `Run.fs` gains a scenario per `Records.fs` function that the module's `do` calls, each in a root of its own (ruling R2 in the SDD constraints: a module's values are first touched inside a root).
- `Records.fs` gains one `let internal runAll () = …` only if the runner cannot reach the private functions any other way. A change to the static graph that this causes is checked by Task 3's tests, which must stay green.

**G2, only with a headless mount.**
- The view traced runner mounts `Views.bar` through it, under Ranvier.Traced (and `Ranvier.View.Traced`, at a version Task 2 found in the cache). It flips each signal once.
- It prints the traced reads of every effect whose create site is in Ranvier.View's `TemplateDom.fs`.
- Without a headless mount, nothing is built here, and Task 10's report states the gap as §6 item 8 words it.

- [ ] **Step 1: Write the failing tests** (in `SoundnessTests.fs`):
  - `the traced run covers Records`: at least one traced edge has its source in `Records.fs`. Expected to fail before Step 3 adds the scenarios.
  - The existing `every traced edge is in the static may graph` now covers the Records edges too, by site.
  - With a headless mount only: `each part effect's traced reads lie within its bindings' static reads`. For each traced part effect, every traced source node is one of:
    - a source of a reader edge into some `Binding` of that template;
    - a node with `Escapes` or `UnknownReaders`.
- [ ] **Step 2: Run.** Expected: `the traced run covers Records` fails.
- [ ] **Step 3: Implement** the scenarios, and the view runner if M allows.
- [ ] **Step 4: Run the Reactive suite unfiltered.** Expected: all pass.
- [ ] **Step 5: Commit** `test(reactive): traced runs cover field-routed edges`.

---

### Task 10: Measurement, documentation and the gate

**Files**
- Create: `results/reactive/records-and-bindings.md`.
- Modify: `README.md` (section "Ranvier analysis (opt-in)", README.md:185-200, and the `RanvierAnalysis` row at README.md:332).

**Interfaces**
- Consumes: everything above.

- [ ] **Step 1: Make the second copy.** Copy `<scratchpad>\astro-rb\asis` (Task 1) to `<scratchpad>\astro-rb\internal`, and change `let app` (App.fs:1351) to `let internal app`.
- [ ] **Step 2: Measure** both copies with the branch's Release build, in the configuration F8 found. Use the scratchpad `lensprobe`, updated to print write hints, wake lenses and hazards.
  - Report §6 items 1 to 5, each with its figure, labelled measured here:
    1. Every write through a `State` field names its target; list each write left with `TargetUnknown`, and its reason.
    2. `togglePlay`'s write to `s.PlayLabel` (App.fs:137) says `updates 1 binding + unknown`, and links to App.fs:1100.
    3. No write a binding reads says `wakes nothing`, and H3 fires on none.
    4. The writes keeping `+ unknown`, grouped by reason, in both copies. The expectation for `internal` is about the 14 writes in public functions. Report the measured count against it; it is not a target.
    5. Every new H1 to H3 warning, judged true or a defect, with the reasoning.
  - Compare the counts with Task 1's probe, and explain each difference.
- [ ] **Step 3: Measure the option off.**
  1. Repeat 019e276's check with `rvsmoke` (`<scratchpad>\t11\rvsmoke`) and `dotnet-dump`.
  2. Expected: after a codeLens, 20 codeLens/resolve, an inlayHint, a hover and a semanticTokens/full, `Rfs.Reactive.dll` is not among the loaded modules.
- [ ] **Step 4: Write `records-and-bindings.md`.**
  - Steps 2 and 3, every figure labelled.
  - Task 2's H and C.
  - G2's runtime result, or the gap.
  - The Review Focus items, each with its test.
- [ ] **Step 5: Update `README.md`.**
  - Write hints are inlay hints at the end of the line, counting effects and bindings.
  - Ranvier.View bindings count for the checked releases, which are named.
  - No signature or references lens on a Ranvier lens's line.
  - `replaceCodeLens` keeps the Ranvier lenses.
  - The Ranvier hints come while the analysis is on, whatever the type and parameter hint settings.
- [ ] **Step 6: The gate.** Build, then run Reactive, Server, Decl, Harness, Checkpoint, Agent and Lsp unfiltered. Record each pass and fail count in the report, measured here.
- [ ] **Step 7: Commit** `docs(reactive): measure records and bindings on AstroShowcase, and the gate`.
