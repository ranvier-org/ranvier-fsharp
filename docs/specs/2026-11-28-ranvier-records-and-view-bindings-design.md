# Ranvier Reactive Graph: Signals in Records and Ranvier.View Bindings Design

**Date:** 2026-11-28
**Status:** Draft, for the owner's approval
**Repository:** `ranvier-fsharp`, branch `worktree-feat+ranvier-reactive-graph` (base: 53a685f)
**Builds on:** `docs/specs/2026-11-27-ranvier-reactive-graph-design.md` (the *base spec*). Every constraint, invariant
and anti-goal there still holds; this document names only what changes.
**Appendix:** `docs/specs/2026-11-28-ranvier-view-binding-api.md` (how Ranvier.View runs user functions, with file:line
citations into the Ranvier.View, Ranvier and Ranvier.Css checkouts).

---

## 1. Intent & Why

The owner opened AstroShowcase (a Ranvier.View 0.2.0 app) with the analysis on and saw lenses that "all say 0 and
unknown". Measured at 53a685f on a copy of AstroShowcase, `App.fs` carries 52 Ranvier lenses: 40 `may run 0 effects +
unknown`, 11 `may run 1 effect + unknown`, and one wake lens. The graph is complete (no opaque fragment). The lenses are
sound, but they say almost nothing, for two reasons:

1. **Signals live in a record.** All 24 signals are created in `setup` (App.fs:437-501) and stored into the `State`
   record (App.fs:873). 33 of the 51 writes go through it (`s.Yaw.Value <- …`), and the analysis cannot name their
   target: a record field read is an unknown value (`Extract.fs:707`), and storing a node into a record is an escape
   (`Extract.fs:682`). The other 18 writes name a signal, but that signal escapes through the record.
2. **The real readers are Ranvier.View bindings.** `button (...) { fun (s: State) -> s.PlayLabel.Value }`
   (App.fs:1100) is a lambda handed to a library the analysis does not model, so it counts as code the graph cannot see.

On the `tests/fixtures/ReactiveApp` project, whose signals are named locals and module values, the same lenses are
concrete (`may run 2 effects`, `wakes nothing`). The owner wants that quality on apps written in AstroShowcase's style:
state in a record, UI in Ranvier.View templates. The owner also found the editor too busy with type, reference and
Ranvier lenses stacked above nearly every line, and asked for less noise.

## 2. Goals, Non-Goals & Anti-Goals

### Goals

1. **G1, signals in fields.** A node stored in a field of a record or class defined in the project is followed by type:
   reading `x.F`, where `x` has type `T`, gives every node the project stores into field `F` of any `T`. This covers the
   trip through Ranvier.View (which hands `State` back to bindings) and through `box`/`:?>`
   (`props.Session.State <- box state`, App.fs:963; `props.Session.State :?> State`, Harness.fs:388).
2. **G2, view bindings are readers.** A function Ranvier.View runs to fill in the page (text, attributes, properties,
   `show`/`matchWith`/`branch` conditions, `each`/`forEach` items, and `styles { }` conditions) is a reader in the graph.
   A write's hint counts the bindings it reaches: `updates 2 bindings`, and the hint links to them.
3. **G3, less noise** (owner: "I like the rest of your ideas too"):
   - (a) A write's hint moves from a lens above the line to an inlay hint at the end of the line.
   - (b) On a line that carries a Ranvier lens, the server sends no signature or references lens.
   - (c) With `FSharp.lineLens.enabled` set to `replaceCodeLens`, the server drops only its signature and references
     lenses and keeps the Ranvier lenses. Today it drops every lens (`CodeLens.fs:153`), and the owner's VS Code
     settings have a toggle that sets that value.
   - (d) A named effect's empty `unit | 0 References` lens goes away. Its line carries a wake lens, so (b) covers it.
4. **G4, soundness first, unchanged.** Every new answer is an over-approximation. Where the analysis cannot see, it says
   `+ unknown`; it never gives a confident wrong verdict.

### Later goals (the design must leave room)

- **Ranvier.View labels itself** (the base spec's "attributes that packages built on Ranvier put on their functions").
  Its code generator would mark each parameter as a binding, a handler or a run-once function, and the analysis would
  read the marks by attribute name. Owner: "labels later". When a version carries the marks, they replace that version's
  entry in the checked-version list (section 5.2); the classification rules stay as the fallback for older versions.
- **A VS Code extension of our own** for styled hints, cursor-following highlights and a graph panel (owner: "Standard
  first"). Ionide 8.1.0 exports only project-loaded events and build/debug commands to other extensions, not its
  language-client connection, so such an extension needs its own channel to the server. Nothing in this design may make
  the graph unreachable for it later; it commits to no format now.

### Non-Goals

- Hints on the binding lambdas themselves (view code is where the screen is busiest).
- Highlighting a signal's readers and writers at the cursor, or listing them in hovers.
- Ranvier.View's one-render-effect-per-template-part grouping (appendix section 2). Each binding is its own reader in
  the graph. A warning that needs the grouping (two unbatched writes that re-run one part through two different
  bindings) is missed, never wrong.
- Union cases other than `option`, collections (arrays, lists, `ResizeArray`, dictionaries), function-typed fields, and
  closures stored in fields. A node stored there escapes, as today.
- Ranvier.View's lower-level Operations/Backend layer (`Program.bind`, the generated `*Reactive` helpers in
  `Ranvier.View.Dom`), whose readers take `unit`, not the instance. Ranvier.D5.View's inner closures.
- Any optimisation suggestion (base spec non-goal), such as marking slots `isolated`.

### Anti-Goals

- **Any cost with the option off.** With `FSharp.ranvierAnalysis` off, every lens, inlay hint and diagnostic is exactly
  what it is today, and no code path loads `Rfs.Reactive.dll` (the guarantee of commit 019e276 extends to the new
  inlay-hint path).
- **`wakes nothing` on a write a binding reads**, or any other verdict the new readers contradict.
- Any delay to the features the base spec protects.

## 3. Constraints (facts this design relies on)

- **Ranvier.View versions.** AstroShowcase references `Ranvier.View` and `Ranvier.View.Dom` 0.2.0 as packages. The
  checkout is 0.3.0; its authoring files (`Dsl.fs`, `Template.fs`, `TemplateSugar.fs`, `Typed.fs`,
  `Representation.fs`, `Generated/HtmlDsl.fs`) are byte-identical to 0.2.0 (commit 2ecd89e), and the runtime effect
  structure is the same. Ranvier.Css and Ranvier.Css.View 0.1.1 are not yet checked against their source.
- **How Ranvier.View runs user functions** (appendix): bindings are stored at template build time and called with the
  component's instance inside one `createEffect` per template part, re-running whenever a signal they read changes;
  event handlers run later, untracked and unbatched (`graph.Run (runWithOwner owner (untrack …))`); placed hooks,
  `setup`, `render`'s props and `view` run once, untracked; `Element.For` unrolls when the template is built. About 500
  generated overloads reduce to the `TemplateParts.read*`/`source*` and `DslParts.matchWith/branch/each` functions.
- **Ranvier.View is generic in the instance and props types** (`'inst`, `'props`). It hands those values only to
  functions the user gave it.
- **Public means open**, as in the base spec: an exe's public symbols may be used by another assembly
  (`Definition.Public`), and internal ones too when the project has `InternalsVisibleTo` (`Join.buildWith`).
- **Today's walk** follows nodes through lets, parameters, tuples and options (`Extract.fs:674-680`); `Join` unions
  every `Bind` of one key (`Join.fs:150-153`); a lambda handed to unmodelled code is walked under a `Lambda` frame and
  its result escapes (`Extract.fs:977-985`).
- **Inlay hints today** return nothing when both `FSharp.inlayHints.typeAnnotations` and `parameterNames` are off
  (`InlayHints.fs:121`), which is the owner's setting. The server sends `workspace/codeLens/refresh` when Ranvier lens
  titles change (`Server.fs:160-202`) but never `workspace/inlayHint/refresh`.

## 4. Approaches (chosen by the owner)

**Records.**
- **R1, by type (chosen).** `x.F` means every node stored into `F` of any `T`, wherever `x` came from. It survives
  Ranvier.View and `box`. Two `T` values built with different nodes share one answer; AstroShowcase builds one `State`.
- R2, follow each record value as tuples are followed. More exact when a type is built several times, but it loses
  the trail inside Ranvier.View and through `box`, which is where AstroShowcase needs it.

**Ranvier.View.**
- **V1, by lambda shape, for checked versions only (chosen).** The type of the parameter a lambda is passed to decides
  binding, handler or run-once, plus a short list of named members. Versions not on the checked list stay unknown.
- V2, a list of every member: exact, but about 500 generated overloads per release.
- V3, Ranvier.View marks its own parameters: most robust; needs a Ranvier.View release and AstroShowcase to upgrade.
  Owner: "R1 + V1 now, labels later".

**Presentation.**
- **Standard language-server features through Ionide (chosen):** inlay hints, code lenses, link commands.
- A VS Code extension of our own: later (section 2).

## 5. Design

### 5.1 Fields followed by type (G1)

- **Holder types.** A record, anonymous record or class defined in the project is a *holder* when one of its fields can
  hold a node: its type can be a node (the existing `canBeNode` rule: a node type, `obj`, a type parameter) or is itself
  a holder, transitively. A class's fields include `let` fields, `val` fields and the backing fields of `member val`
  auto-properties (Session.State in AstroShowcase is one: `Host.fs:11-30`).
- **Field sets.** For each holder type `T` and field `F`, the field set is the union of every value the project stores
  into `F` of any `T`: record construction, a `{ x with … }` copy, a field assignment, an auto-property setter, a class
  constructor's field initialiser. The set is flow-insensitive: a read sees every store, whatever the order.
- **Holder values.** An expression that builds a holder (a record or anonymous-record construction, a call to a project
  class constructor) yields a *holder value* of `T`, followed through lets, parameters, returns, tuples, options and
  `box`/`unbox`/casts the way node references are followed today.
- **Reading a field.** `x.F`, with `x` of holder type `T`, resolves to the field set of `(T, F)`, plus unknown when `x`
  may be a value from code the graph cannot see (its reference resolves to unknown, as a public function's parameter
  does). A read that resolves to more than one node is `May`.
- **Writing through a field.** `x.F.Value <- v` targets the read's resolution; `TargetUnknown` when it includes unknown.
- **Escape is per type.** When a holder value reaches code the graph cannot see (the existing escape rule), every node
  in its type's field sets escapes, and so does every holder value stored in them, transitively. A holder stored into a
  field of another holder escapes only when that holder does. An escaped node keeps the reader edges the graph sees
  (`Join.fs:3-5`): its writes still count those effects and bindings, and add `+ unknown`.
- **Interface calls on a sealed project type** resolve to that type's own member: `use props` disposes through
  `IDisposable`, but `Props` is a record, so the call is `Props.Dispose` and the value does not escape there
  (builder-check call).
- **Public stays open** (owner, 2026-11-28: "Stay strict"). An exe's public symbols remain usable by another assembly,
  as in the base spec; there is no closed-exe rule.
- **Expected effect on AstroShowcase as it is.** `app` is public (App.fs:1351) and `setup` stores the state in
  `props.Session.State`, a public `obj` property of a public class (App.fs:963, Host.fs:28-29). Another assembly could
  render `app` with its own props and read the state back, so `State` escapes and all 24 signals with it. `s.Yaw` in a
  private template's handler still names `yaw`, and every write counts the effects and bindings the graph sees, but
  every write keeps `+ unknown` and H3 cannot fire.
- **With `app` made internal** (the owner's code change, not this design's), the state no longer escapes, provided the
  hot-reload host is modelled (section 5.2). A write inside a public function (`goTo`, `zoomBy`, `togglePlay`,
  `cycleTrail`, `cycleGraphics`: 14 of App.fs's 51 writes by a rough text count) keeps `+ unknown`, because `s` may be
  a `State` another assembly built. Making `State` internal too removes it.

### 5.2 Ranvier.View bindings (G2)

- **Scope.** Calls to members of the assemblies `Ranvier.View`, `Ranvier.View.Dom` and `Ranvier.Css.View` (and
  `Ranvier.Css` for `'inst -> bool` style conditions such as AstroShowcase's `Styles.btnWhen`, Styles.fs:408), at a
  version on a checked list kept in the API model. A call into another version behaves as today (unmodelled).
- **The checked list** (builder-check call). It covers every release from the one AstroShowcase uses (Ranvier.View and
  Ranvier.View.Dom 0.2.0) to the newest published (0.7.0, 2026-11-27, in the local package cache; also 0.3.0, 0.4.0,
  0.5.0), and the Ranvier.Css/Ranvier.Css.View releases in the same span (0.1.1 through 0.3.2). A version enters the list
  only after two checks: a mechanical comparison of its public member signatures against 0.2.0's classified table, and a
  read of its runtime for the effect structure the rules assume (bindings tracked and re-run, handlers untracked and
  unbatched, hooks and setup once). A version that differs stays off the list until its differences are classified.
  None of these versions carries binding labels yet (the builder check read 0.7.0's XML docs).
- **Classifying a lambda argument** by the type of the parameter it is passed to, where `'inst` is the template's
  instance type:
  - *Binding:* `'inst -> T` where `T` is not a function type (text, attribute, property, `Source` accessors made by
    `Dsl.from`, region conditions, `each`/`forEach` items). It runs many times, tracked.
  - *Handler:* `'inst -> 'event -> unit` (`on*`, `TagBase.on`). It runs later, untracked, outside any batch and tracked
    body: its writes are in the `TopLevel` context.
  - *Run once, untracked,* by member name: the placed hooks (`mounted`, `ref`, `widget`, `lend`, `motion`, `exit`,
    `reflow`, `both`), `Dsl.view`, `Dsl.render`/`renderOf` props, `Component.template`/`ofMembers`/`ofClass` setup, and
    `Element.For` (which runs at the call, when the template is built).
  - Anything else in scope: unmodelled, as today.
- **Binding nodes.** Each binding lambda is a computation node of a new kind, `Binding`, at the lambda's site: `Many`
  (one per mounted instance), its body under a `Tracked(site, true)` frame. Its tracked reads give reader edges as an
  effect's do. A binding that writes a node is a writer like any computation, and the hazards apply to it.
- **The instance.** A binding's, handler's or hook's instance parameter of type `T` resolves to the instances of `T`:
  the union of the values returned by the `setup` functions of components over `T`. It also includes unknown when a
  template over `T` (a `TemplateView<T>`) can be reached from code the graph cannot see (a public template value, one
  returned by a public function, or one that escapes). A reachable `Component<'props>` does not count: it hides its
  instance, and outside code reaches only its props (builder-check call). In AstroShowcase every `TemplateView<State>` is private and composed into
  `app`, whose instance comes from `setup`, so the instance is the `State` built at App.fs:873.
- **Values handed to Ranvier.View do not escape** when they are passed at an instance or props position (`'inst`,
  `'props`): `Component.render app props` gives `props` to `setup`'s props parameter, and `setup`'s result becomes the
  instance. This is a claim about the checked versions (Ranvier.View is generic in both and hands them only to user
  functions), recorded with the version list.
- **The hot-reload host.** In Debug, AstroShowcase's `main` passes `app` and `propsOf` to
  `Ranvier.View.WebCore.Hmr.Dev.RunWith` (Program.fs:76-80; package 0.1.3, Debug only). The component and the props
  factory's result are props positions there too, on the same checked-list terms: the plan's research confirms from
  the package's source what the host does with them, and a version it has not confirmed stays unmodelled.
- **Hint text.** A write's hint counts the effects and the bindings it reaches, through memos too:
  - `may run N effects` when N > 0 or when no binding is reached; `updates N bindings` when N > 0; `via N memos`, the
    timing, `+ unknown` and `wakes nothing` as today (`Queries.fs:219-250`). Example: `may run 1 effect · updates 3
    bindings · now`; `updates 1 binding + unknown`.
  - The bindings part links to the binding sites with the command the references lens uses (`fsharp.showReferences`,
    `CodeLens.fs:492-501`).
  - `wakes nothing` (and the H3 dead-write diagnostic) requires no binding reached.
- **Hazards.** Bindings take part in H1-H3 as computations. The first plan task counts the new warnings on AstroShowcase
  and reports each as true or a defect before the work finishes.

### 5.3 Hints and noise (G3)

All of this applies only with the analysis on; with it off, the server's lenses and hints are today's.

- **Write hints are inlay hints** at the end of the write's last line, with the text of section 5.2; the write lens is
  no longer sent. Several writes on one line: the builder decides (one hint per write, in order, is the default).
- **Wake lenses stay code lenses** on effects and memos.
- **One gate.** Ranvier inlay hints are produced whenever the analysis is on, whatever
  `FSharp.inlayHints.typeAnnotations` and `parameterNames` say. VS Code's own `editor.inlayHints.enabled` still applies,
  including `offUnlessPressed`.
- **Refresh.** When a file's Ranvier hints change, the server sends `workspace/inlayHint/refresh`, as it sends
  `workspace/codeLens/refresh` for lens titles today, and only when the client declares refresh support.
- **Lens suppression.** On a line that carries a Ranvier lens, no signature or references lens; with `replaceCodeLens`,
  the Ranvier lenses only.
- **To verify early:** that Ionide 8.1.0's client passes inlay-hint label-part commands and the refresh request
  through to VS Code.

## 6. Success Criteria

Measured at the end on a scratchpad copy of AstroShowcase (never the original) and on the fixtures:

1. Every App.fs write through a `State` field names its target; `TargetUnknown` remains only where the holder may come
   from unseen code.
2. `togglePlay`'s write to `s.PlayLabel` (App.fs:137) says `updates 1 binding` (with `+ unknown`, since `togglePlay` is
   public) and links to App.fs:1100.
3. No write that a binding reads says `wakes nothing`, and H3 fires on none.
4. The writes keeping `+ unknown` are reported with a reason for each group, on two copies: AstroShowcase as it is
   (expected: all of them, through the public `app` and `Session.State`) and a copy with `app` made internal (expected:
   about the 14 writes in public functions; the text count is the expectation to check, not a target). Both are
   measured in the configuration the server analyses, with the hot-reload host modelled if it is Debug.
5. The new H1-H3 warnings on AstroShowcase are counted and each is judged true or a defect.
6. With the option off: no `Rfs.Reactive.dll` load, and lenses and inlay hints identical to today's (tests).
7. The existing suites stay green at the gate in the SDD workspace's constraints (Reactive, Server, Decl, Harness,
   Checkpoint, Agent, Lsp).
8. **Runtime check** (builder-check call). G1 extends the base spec's traced fixtures (section 9 there): field-routed
   edges are matched by site like any other. G2 cannot be matched by site, because a binding's runtime reader is
   Ranvier.View's render effect for the whole template part (TemplateDom.fs:1440), not the user's lambda. The plan first
   looks for a headless mount in Ranvier.View's own tests. If one exists, a traced run checks that each part effect's
   traced reads lie within the union of its bindings' static reads. If none exists, G2 rests on static fixtures and the
   AstroShowcase measurement, and the gap is stated in the final report.

## 7. Left to the Builder

- The new `NodeRef`/`SymbolKey` cases for holder values, field sets and instances, and how holder flows sit beside
  `Tup` and `Fn` in the walk.
- Generic holder types (one field set per generic definition is the default), struct records, and anonymous-record
  identity (by field names and types).
- The member table for section 5.2, built from the appendix and confirmed against the 0.2.0 package's metadata.
- **A measurement probe first**, as the base plan's Task 4 did: on AstroShowcase and `ReactiveApp`, list every escape
  point of a holder value and every store shape still unresolved, before the extraction changes land.
- Hint position details, tooltip text, and the order of several hints on one line.
