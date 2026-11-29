# Ranvier.View releases: runtime, hot-reload host, headless mount, Ionide client

Research for the design `docs/specs/2026-11-28-ranvier-records-and-view-bindings-design.md` (sections 5.2 and 5.3). Nothing
here is product code. Task 4 fills the **members** column and keys the checked list on the package map below.

Labels: **(measured)** is read or run in this task; **(documentation)** is a package manifest or a doc comment;
**(general knowledge)** is not read here. Unmarked source facts are measured, with commit and file:line.

Sources were read with `git show <commit>:<path>` on local mirror clones that hold every ref of the Ranvier.View and
Ranvier.Css checkouts. Commits are short SHAs. Paths are relative to each repository's root.

## 1. Which package carries which assembly

The view assemblies report `Version=0.0.0.0`, so a release is known only from the package folder
`<nuget-packages>\<package id>\<version>\lib\...` (measured: listing of the cache, each folder holds `lib\net10.0` and
`lib\net8.0` unless noted).

| Assembly | Package id that carries the dll | Candidate versions it carries | Versions the local cache holds (measured) |
|---|---|---|---|
| `Ranvier.View` | `Ranvier.View` | 0.2.0, 0.3.0, 0.4.0, 0.5.0, 0.7.0 | 0.1.0-alpha.3, 0.1.1-alpha.1, 0.1.1, 0.1.44, 0.1.45, 0.1.49 (+rc.1 to rc.5, one `rc.3.local.1`), 0.1.50, 0.1.99-test, 0.2.0, 0.3.0, 0.4.0, 0.5.0, 0.7.0 |
| `Ranvier.View.Dom` | `Ranvier.View.Dom` | 0.2.0, 0.3.0, 0.4.0, 0.5.0, 0.7.0 (each pins `Ranvier.View [same version]` exactly, documentation: nuspec) | the same list as `Ranvier.View` |
| `Ranvier.Css` | **`Ranvier.Css.Core`** (source project `src/Ranvier.Css`). The package `Ranvier.Css` (`src/Ranvier.Css.Package`) is a metapackage from 0.1.1 on: no `lib` folder, it depends on `Ranvier.Css.Core` and `Ranvier.Css.Bindings`. | 0.1.1, 0.2.0, 0.3.0, 0.3.1 (the `Ranvier.Css.Core` version equals the `Ranvier.Css` version) | `ranvier.css.core`: 0.1.1-alpha.4, 0.1.1, 0.2.0, 0.3.0, 0.3.1. `ranvier.css`: 0.1.0-alpha.3 to 0.1.1-alpha.3 carry a dll, 0.1.1-alpha.4, 0.1.1, 0.2.0, 0.3.0, 0.3.1 do not |
| `Ranvier.Css.View` | `Ranvier.Css.View` | 0.1.1, 0.2.0, 0.3.0, 0.3.1, 0.3.2 | 0.1.1-alpha.1, 0.1.1, 0.2.0, 0.3.0, 0.3.1, 0.3.2 |
| `Ranvier.View.WebCore.Hmr` | `Ranvier.View.WebCore.Hmr` (`lib\net10.0` only) | 0.1.3 | 0.1.1, 0.1.2, 0.1.3, 0.1.4, 0.1.5 |

Dependency floors of the carrying packages (documentation: nuspec in the cache):

| Package | Depends on |
|---|---|
| `Ranvier.Css.View` 0.1.1 | `Ranvier.Css.Core` 0.1.1, `Ranvier.View` 0.1.49 |
| `Ranvier.Css.View` 0.2.0 | `Ranvier.Css.Core` 0.2.0, `Ranvier.View` 0.1.49 |
| `Ranvier.Css.View` 0.3.0 | `Ranvier.Css.Core` 0.3.0, `Ranvier.View` 0.3.0 |
| `Ranvier.Css.View` 0.3.1 | `Ranvier.Css.Core` 0.3.0, `Ranvier.View` 0.4.0 |
| `Ranvier.Css.View` 0.3.2 | `Ranvier.Css.Core` 0.3.1, `Ranvier.View` 0.4.0 |
| `Ranvier.View.WebCore.Hmr` 0.1.3 | `Ranvier.View` 0.2.0, `Ranvier.View.Dom` 0.2.0, `Ranvier.View.WebCore.Sdl` 0.2.1, `Ranvier.FSharp.Checker` 0.1.1 |

`ranvier.view.traced` holds 0.1.0-alpha.3, 0.1.1-alpha.1, 0.1.49 (+rc.1 to rc.5), 0.1.50, 0.2.0, 0.3.0, 0.4.0 (measured). It
holds no 0.5.0 or 0.7.0. The other traced packages: `ranvier.view.dom.traced` the same list; `ranvier.css.core.traced` 0.1.1-alpha.4,
0.1.1, 0.2.0, 0.3.0; `ranvier.css.view.traced` 0.2.0, 0.3.1; `ranvier.view.webcore.hmr.traced` 0.1.4, 0.1.5.

## 2. The checked-list table

Source commit is the commit whose `<Version>` line first sets the release (measured: `git log` over the project file, then
`git show <commit>:<fsproj>`). Runtime result is for the assumptions of design 5.2, read from that commit's source.
**members** is for Task 4.

The runtime of a library on this list is the runtime of the Ranvier.View it runs against. The Ranvier.View rows are read in
full. The Ranvier.Css.View and Ranvier.Css rows cover what each library contributes itself.

| Assembly | Release | Source commit (repository) | Runtime result | members |
|---|---|---|---|---|
| Ranvier.View, Ranvier.View.Dom | 0.2.0 | 2ecd89e (Ranvier.View, 2026-11-16) | **runtime ok** | baseline: view-members/Ranvier.View-0.2.0.txt, Ranvier.View.Dom-0.2.0.txt. **checked** |
| Ranvier.View, Ranvier.View.Dom | 0.3.0 | 86baf3a (Ranvier.View, 2026-11-18) | **runtime ok** | **differs**: role tables same; Ranvier.View `Departures.Seam.Before` (`get_Before`, `set_Before`) changed type (§2.4); Ranvier.View.Dom same. **not checked** |
| Ranvier.View, Ranvier.View.Dom | 0.4.0 | 1b6b320 (Ranvier.View, 2026-11-23) | **runtime ok** | **differs**: role tables same; Ranvier.View `Departures.Seam.Before` (`get_Before`, `set_Before`) changed type (§2.4); Ranvier.View.Dom same. **not checked** |
| Ranvier.View, Ranvier.View.Dom | 0.5.0 | 8690ba2 (Ranvier.View, 2026-11-27) | **runtime ok** | **differs**: role tables same; Ranvier.View `Departures.Seam.Before` (`get_Before`, `set_Before`) changed type (§2.4); Ranvier.View.Dom same. **not checked** |
| Ranvier.View, Ranvier.View.Dom | 0.7.0 | a82fc82 (Ranvier.View, 2026-11-27; same tree as the merge f4082ee) | **runtime ok** | **differs**: role tables same; the `Seam.Before` change of 0.3.0 and 43 new element types `Ranvier.View.Dsl.SvgElements.*` with their constructors (§2.4); Ranvier.View.Dom same. **not checked** |
| Ranvier.Css | 0.1.1 | 54cb13f (Ranvier.Css, 2026-11-14) | **runtime ok** (pure functions) | baseline: view-members/Ranvier.Css-0.1.1.txt. **checked** |
| Ranvier.Css | 0.2.0 | c2c76c7 (Ranvier.Css, 2026-11-19) | **runtime ok** | **same** (table and the whole public surface, 444 lines). **checked** |
| Ranvier.Css | 0.3.0 | 3c0a446 (Ranvier.Css, 2026-11-23) | **runtime ok** | **same** (table and the whole public surface, 444 lines). **checked** |
| Ranvier.Css | 0.3.1 | c2fb26e (Ranvier.Css, 2026-11-26) | **runtime ok** | **same** (table and the whole public surface, 444 lines). **checked** |
| Ranvier.Css.View | 0.1.1 | 4e403b3 (Ranvier.Css, 2026-11-14) | **runtime ok** (funnel at Bindings.fs:34, :44) | baseline: view-members/Ranvier.Css.View-0.1.1.txt. **checked** |
| Ranvier.Css.View | 0.2.0 | c2c76c7 (Ranvier.Css) | **runtime ok** (funnel at Bindings.fs:80, :90) | **differs**: role table same; new type `Ranvier.Css.View.AppliedStyles` (`after`, `count`) (§2.4). **not checked** |
| Ranvier.Css.View | 0.3.0 | 3c0a446 (Ranvier.Css) | **runtime ok** | **differs**: role table same; new type `Ranvier.Css.View.AppliedStyles` (`after`, `count`) (§2.4). **not checked** |
| Ranvier.Css.View | 0.3.1 | 0b7f450 (Ranvier.Css, 2026-11-23) | **runtime ok** | **differs**: role table same; new type `Ranvier.Css.View.AppliedStyles` (`after`, `count`) (§2.4). **not checked** |
| Ranvier.Css.View | 0.3.2 | c2fb26e (Ranvier.Css) | **runtime ok** | **differs**: role table same; new type `Ranvier.Css.View.AppliedStyles` (`after`, `count`) (§2.4). **not checked** |
| Ranvier.View.WebCore.Hmr | 0.1.3 | 2ecd89e (Ranvier.View) | **runtime ok** (H, §3) | evidence: view-members/Ranvier.View.WebCore.Hmr-0.1.3.txt (`Dev.RunWith` 5 `Props true`); no baseline. **checked**, with Ranvier.View 0.2.0 only |

No release is **source not found**, and none is **runtime differs**. The release 0.6.0 (eb5c51b) is not a candidate and was not read.

Ranvier.View 0.2.0 to 0.7.0, file by file against 0.2.0 (measured: `diff` of the files at each commit):

- `Dsl.fs`, `Generated/HtmlDsl.fs`, `TemplateSugar.fs`: identical in all five.
- `Template.fs` (Ranvier.View): identical from 0.2.0 to 0.3.0. 0.4.0 changes only the server renderer (a leaf fast path, `NestLeaf`,
  `RunLeafWithSetup`, `inlineNext`). 0.7.0 adds `#if FABLE_COMPILER` guards only.
- `Placement.fs` (Ranvier.View.Dom): 0.3.0 changes held-hook storage (`HeldHook` record). 0.4.0 and 0.5.0 are the same as 0.3.0.
  0.7.0 adds `#if FABLE_COMPILER` guards only.
- `TemplateDom.fs` (Ranvier.View.Dom): 0.3.0 and 0.4.0 are refactors: the commit step becomes a hoisted function
  (`commitRender`, `commitIsolated`) passed to `Api.untrack`. 0.5.0 is identical to 0.4.0. 0.7.0 adds guards only.
- `Mounting.fs` (Ranvier.View.Dom): 0.3.0 differs by 1941 diff lines. I grepped them for `createEffect`, `createMemo`,
  `untrack`, `batch`, `createProjection`, `runWithOwner` and `ReadSource`: every difference is closure hoisting or
  indentation (for example `Api.untrack bumpVersion`, `Api.untrack applyPayload`). I did not read the whole diff. 0.4.0 changes
  the queued-binding start (`Binding.startQueuedFunc`), which serves the lower Operations layer, not `TemplateView`.

### 2.1 Runtime facts per release (the four assumptions of design 5.2)

TemplateDom.fs and Placement.fs are in `src/Ranvier.View.Dom`. Dsl.fs and Template.fs are in `src/Ranvier.View`.

**Assumption 1: render and isolated effects run the binding lambdas tracked.** `startRender` creates one `Api.createEffect`
per part. Inside it, `slot.Read.Invoke instance` runs every render slot (tracked). The commit is wrapped in `Api.untrack`.
`startIsolated` does the same for one slot. `bind` starts `startRender` only when `RenderSlots.Length > 0`, and
`startIsolated` once per isolated slot.

| Release | createEffect (render) | `slot.Read.Invoke` | untracked commit | createEffect (isolated) | isolated commit untracked |
|---|---|---|---|---|---|
| 0.2.0 (2ecd89e) | TemplateDom.fs:1346 | :1365 | :1379 | :1409 (Read at :1424) | :1435 |
| 0.3.0 (86baf3a) | :1426 | :1445 | :1459 | :1489 | :1515 |
| 0.4.0 (1b6b320), 0.5.0 (8690ba2) | :1440 | :1459 | :1473 (`Api.untrack commitRender`) | :1515 | :1535 (`Api.untrack commitIsolated`) |
| 0.7.0 (a82fc82) | :1442 | :1461 | :1475 | :1517 | :1537 |

Regions (`matchWith`, `branch`, `show`, `each`, `forEach`): the condition or items reader runs tracked in `Api.createMemo` and
`Api.createMemoWithComparer` (and, for lists, through `site.ReadSource items.Read` inside the keyed projection). The reconcile
effects are created inside `Api.untrack`. The lines are in `Mounting.fs`:

| Release | `createMemo (fun _ -> read ())` | `createMemoWithComparer sameArm` | reconcile and payload effects under `untrack` | `ReadSource items.Read` | `createProjectionOnce` |
|---|---|---|---|---|---|
| 0.2.0 | :4349 | :4352 | :4358-4362 | :3786 | :4122 |
| 0.3.0 | :4598 | :4601 | :4607-4611 | :3969 | :4352 |
| 0.4.0, 0.5.0 | :4595 | :4598 | :4604-4608 | :3966 | :4349 |
| 0.7.0 | :4597 | :4600 | :4606-4610 | :3968 | :4351 |

All of these reads sit inside the part effect, a region memo or the projection, as the appendix describes for 0.3.0. They
are not at the call site of a `Dsl` member. A change to any signal read by any lambda of a part re-runs every lambda of that
part (the loop at :1360-1377 in 0.2.0): the lambdas of one part are one reader, which is why the design's binding nodes are
`Many` and tracked.

**Assumption 2: event handlers run as `runWithOwner ... (untrack ...)`, outside any batch.** Delegated events:
`graph.Run (fun () -> Api.runWithOwner owner (fun () -> Api.untrack (fun () -> handler.Invoke (instance, event))))` at
TemplateDom.fs:695-696 (0.2.0), :770-771 (0.3.0, 0.4.0, 0.5.0), :772-773 (0.7.0). Direct listeners (`listenDirect`): :1464
(0.2.0), :1544 (0.3.0), :1564 (0.4.0, 0.5.0), :1566 (0.7.0). `grep` finds no `Api.batch` in TemplateDom.fs or Placement.fs in
any of the five. The doc comment of `TagBase.on` says "The handler runs unbatched" (Dsl.fs:179-180, identical in all five).
`Graph.Run` itself, from documentation: the doc comment of `GraphExtensions.Graph.Run` in Ranvier 0.2.4's XML docs (the
package cache's `ranvier/0.2.4/lib/net10.0/Ranvier.xml`) says it "Activates the graph, runs `body`, and restores the
previous ambient graph". Its code was not read: it is in the Ranvier core repository, which is not among the mirrors.

**Assumption 3: placed hooks run once, untracked.** `Api.runWithOwner owner (fun () -> Api.createEffect (fun () -> Api.untrack hook))`.
The effect's body is `untrack hook`, so it subscribes to nothing and does not re-run.

| Release | Placement.fs |
|---|---|
| 0.2.0 | :110 (doc at :28: "an untracked core effect created under its instance's owner") |
| 0.3.0, 0.4.0, 0.5.0 | :148, :209, :215 (doc at :43) |
| 0.7.0 | :150, :211, :217 (doc at :45) |

The hook members (`mounted`, `ref`, `widget`, `lend`, `motion`, `exit`, `reflow`, `both`) are Dsl.fs:186 (`mounted`), :193
(`ref`) and the following members, with the doc "Runs once the element is placed" (Dsl.fs:185).

**Assumption 4: `setup` runs under `untrack` at mount.** `setUp` calls `template.Setup.Invoke` inside `Api.untrack`, and
`setUpChild` does the same for an inlined child's setup and its props reader (`child.Props.Invoke owner`).

| Release | `setUp` | `setUpChild` | call sites of `setUp` |
|---|---|---|---|
| 0.2.0 | TemplateDom.fs:1576 | :1584 | :2081 |
| 0.3.0 | :1659 | :1667 | :2166 |
| 0.4.0, 0.5.0 | :1679 | :1687 | :2186 |
| 0.7.0 | :1681 | :1689 | :2188 |

The root build is also untracked (Mounting.fs:3112 in 0.2.0: `Api.untrack (fun () -> build context)`), and an arm's remount is
(Mounting.fs:4287 in 0.2.0).

**Run-once members that are not setup.** `Dsl.view`'s reader runs once per instance, untracked (doc, Template.fs:3172 in 0.2.0
and 0.3.0, :3241 in 0.4.0 and 0.5.0, :3243 in 0.7.0). The code takes the snapshot once at `items.Invoke owner`
(TemplateDom.fs:2240 in 0.2.0, :2329 in 0.3.0, :2349 in 0.4.0 and 0.5.0, :2351 in 0.7.0). That line has no `untrack` of its own: it
relies on the callers above (root build, arm remount). I did not trace every path to it. `Dsl.render`'s props reader and
`Component.template` / `ofMembers` / `ofClass` setup: "read from the instance, untracked, once per instance" (Dsl.fs:405, :406,
:415-428; Template.fs:3257 and :3263 in 0.2.0 and 0.3.0, :3326 and :3332 in 0.4.0 and 0.5.0, :3328 and :3334 in 0.7.0).
`Element.For` runs at template build: `member _.For (items, body) = items |> Seq.collect body |> Array.ofSeq`
(HtmlDsl.fs:7123-7124, identical in all five; doc "the result is static structure", TemplateSugar.fs:83).

### 2.2 Ranvier.Css.View: the `readAttribute "class"` and `"style"` funnel

`src/Ranvier.Css.View/Bindings.fs`, function `partsWithInline`:

| Release | commit | `TemplateParts.readAttribute "class" (fun instance -> Some (classes instance))` | `TemplateParts.readAttribute "style" (fun instance -> ...)` |
|---|---|---|---|
| 0.1.1 | 4e403b3 | :34, only when `Style.hasApplicationConditions` holds for some style (:36-41 else a static `TemplateParts.attribute "class"`) | :44 |
| 0.2.0, 0.3.0, 0.3.1, 0.3.2 | c2c76c7, 3c0a446, 0b7f450, c2fb26e | :80 (else :82-86 static) | :90 |

The file is identical in the last four (`diff` is empty). From 0.2.0 it adds an `AppliedStyles` log (`#if !FABLE_COMPILER`), which
touches no reader. The lambdas are the user's `classes instance`, which calls `Style.classNames instance` for each style, and
`Style.variableDeclarations instance` for the style attribute. So a `styles { }` part is a tracked reader of `"style"` even when it
looks static, and of `"class"` when a style has application conditions. The older helpers `className`, `variables` and `inlineStyle`
(Bindings.fs:10-18 in 0.1.1) go through `attrs.attribute (name, read)`, the funnel the appendix names.

### 2.3 Ranvier.Css: the condition is called directly

`Style.activeConditions` calls the user's `read instance` as a plain function: `active[index] <- enabled && read instance`
(Styles.fs:211 in 0.1.1, :212 in 0.2.0 and 0.3.0, :309 in 0.3.1). `classNames` (:221, :221, :221, :318) and `variableDeclarations`
(:230, :230, :230, :327) call it. The project has no reference to Ranvier.View or to the core's `Api` (`Ranvier.Css.fsproj` has no
ProjectReference, no `Ranvier` PackageReference; no `createEffect`, `createMemo` or `untrack` occurs in `src/Ranvier.Css`). A condition
therefore runs wherever its caller runs: in the tracked `readAttribute` lambda above, or in other code that calls `Style.classNames`.

### 2.4 Members: how the column was filled (Task 4)

Each release was loaded through `Rfs.Checker` as a one-file project that references only its package (restored from the
package cache, `<nuget-packages>`), and the assembly read from `check.ProjectContext.GetReferencedAssemblies()`; the version
was read from the folder of the loaded file, as `ViewModel.versionOf` reads it, and agreed with the release in every case
(measured). `results/reactive/view-members/<assembly>-<version>.txt` holds one line `<key> <index> <role>` per public member
with a function-typed (or delegate-typed) parameter, sorted: the role is what `ViewModel` gives that argument by its declared
types. The test `every 0.2.0 view member classifies as the committed table says` re-derives the three baseline files from the
fixture's references.

- **The surface `classify` covers** (`ViewModel.surface`, ruling X7), and so what each table lists: Ranvier.View entities under
  `Ranvier.View.Dsl.` and `Ranvier.View.Sugar.`; Ranvier.View.Dom none; Ranvier.Css and Ranvier.Css.View whole; Ranvier.View.WebCore.Hmr the
  entity `Ranvier.View.WebCore.Hmr.Dev`. Every other member (`Template.*`, `TemplateParts`, `Typed.*`, the Operations and Backend layers)
  is not classified, and the table's `# surface` header lines say so. A function- or delegate-typed argument that no rule classifies is
  `Unmodelled`, never `Composed` (ruling X6).
- **Role tables.** Every release's table is identical to its baseline's (0.2.0 for Ranvier.View and Ranvier.View.Dom: 1295 and
  1093 lines; 0.1.1 for Ranvier.Css and Ranvier.Css.View: 18 and 3 lines). A role that no table line shows cannot differ.
- **The whole public surface.** The addendum counts a new member as a difference, and a table lists only members with a
  function-typed parameter, so each release's public types and members (name, parameter and return types, record fields) were also
  compared with the baseline's (scratch files, not committed; measured):

  | Assembly | Release | Difference from the baseline |
  |---|---|---|
  | Ranvier.View | 0.3.0, 0.4.0, 0.5.0 | `Departures.Seam.Before`, a property of a plumbing record (`get_Before`, `set_Before`): `Func<Node, (unit -> unit) -> unit, unit -> unit>` becomes `Func<Node, Action<unit -> unit, unit -> unit>, Action<bool>>`. Nothing else. |
  | Ranvier.View | 0.7.0 | The same, and 43 new element types in `Ranvier.View.Dsl.SvgElements` (`a'`, `animate`, `animateMotion`, `animateTransform`, `desc`, the `fe*` filter primitives, `filter`, `image`, `marker`, `metadata`, `mpath`, `pattern`, `script'`, `set'`, `style'`, `switch`, `symbol`, `textPath`, `view'`), each with its constructors and no function-typed parameter (Generated/SvgDsl.fs). |
  | Ranvier.View.Dom | 0.3.0 to 0.7.0 | None. Its row follows Ranvier.View's, which pins it. |
  | Ranvier.Css | 0.2.0, 0.3.0, 0.3.1 | None (444 lines each). |
  | Ranvier.Css.View | 0.2.0 to 0.3.2 | One new type, `AppliedStyles`, with `after (int)` and `count (unit)`. |

  The new members are listed here, not classified by hand. A release enters `checkedVersions` only when its column reads **same**
  (or **baseline**) and its runtime is ok, so the list is: Ranvier.View and Ranvier.View.Dom 0.2.0; Ranvier.Css 0.1.1, 0.2.0,
  0.3.0 and 0.3.1; Ranvier.Css.View 0.1.1; Ranvier.View.WebCore.Hmr 0.1.3 (with Ranvier.View 0.2.0 only: its source was read
  against that release).
- **Hmr 0.1.3** has no baseline. Its table is the evidence for the by-name row: `Dev.RunWith`'s sixth argument (index 5, declared
  `Window -> 'props`) is the props factory; no fixture references it.

### 2.5 Ranvier.Css builders: `Delay` runs its thunk now, `For` runs its body in a loop (Task 5, ruling T5-1a)

Read with `git show <commit>:<path>` from the Ranvier.Css mirror, at the commits of section 2 (measured). Every builder's `Delay`
is `member _.Delay(read: unit -> ...) = read ()`: the thunk runs during the builder's own call chain, so its role is `Now`.
Every `For` is `items |> Seq.collect body |> Seq.toList`, or for the utility builder `items |> Seq.collect (fun item -> (body item).Nodes)`:
the body runs once per item, there, so its role is `AtBuild`. The item sequence (argument 0) stays `Unmodelled`.

| Member (`src/Ranvier.Css/...`) | 0.1.1 (54cb13f) | 0.2.0 (c2c76c7) | 0.3.0 (3c0a446) | 0.3.1 (c2fb26e) |
|---|---|---|---|---|
| `DeclarationBuilder.Delay` (Styles.fs) | :261 | :262 | :262 | :359 |
| `DeclarationBuilder.For` (Styles.fs) | :264-265 | :265-266 | :265-266 | :362-363 |
| `StyledBuilder.Delay` (Styles.fs) | :289 | :290 | :290 | :387 |
| `StyledBuilder.For` (Styles.fs) | :292-293 | :293-294 | :293-294 | :390-391 |
| `StylesheetBuilder.Delay` (Styles.fs) | :313 | :314 | :314 | :411 |
| `StylesheetBuilder.For` (Styles.fs) | :316-317 | :317-318 | :317-318 | :414-415 |
| `UtilityBuilderBase.Delay`, both overloads (Utilities.fs) | :113, :115 | :113, :115 | :113, :115 | :113, :115 |
| `UtilityBuilderBase.For`, both overloads (Utilities.fs) | :118-123, :126-131 | the same | the same | the same |

- `UtilityBuilderBase` is the base of `UtilityBuilder` (Utilities.fs:134 in all four), so its members serve `utility { }`, the condition
  builders and Ranvier.Css.View's `styles { }`. The typed tree names the base's members (records-probe F7: 351 `UtilityBuilderBase.Delay`
  calls in AstroShowcase).
- Ranvier.Css.View 0.1.1 has no builder member with a function-typed parameter of its own (its table lists only the `CssView` readers).
- No checked release does something else, so no release leaves `checkedVersions`. The regenerated tables for Ranvier.Css 0.1.1 to 0.3.1
  change in these rows only (`Unmodelled` becomes `Now` or `AtBuild`), and every release's table still equals 0.1.1's.

## 3. H: the hot-reload host (`Ranvier.View.WebCore.Hmr` 0.1.3)

Source: the Ranvier.View repository, `src/Ranvier.View.WebCore.Hmr`, version `0.1.3` at 2ecd89e (`Ranvier.View.WebCore.Hmr.fsproj`,
`<PackageId>Ranvier.View.WebCore.Hmr</PackageId>`, `<Version>0.1.3</Version>`, release note "Experimental development tool. JIT only;
reference it from Debug builds"). It references the Ranvier.View, Ranvier.View.Dom and Ranvier.View.WebCore.Sdl projects. Source found.

`Dev.RunWith (argv, title, width, height, root: Component<'props>, propsOf: Window -> 'props, callerFile)` is Dev.fs:1664-1674
and calls `Dev.Start (argv, title, width, height, root, propsOf, true, callerFile)`. (`Dev.Run`, :1649-1659, passes `fun _ -> props`
and `false`.) `Start` (:1585-1646) has two paths.

**Without `dev` among `argv`** (Dev.fs:1599-1646): the plain app, as `Window.run`.
- The factory is called once: `let props = propsOf window` (:1620), after the window exists.
- The component is rendered with the factory's result: `Program.run (Component.render root props) context.Backend` inside
  `Mounting.mount graph None ... container None` (:1622-1624).
- `props` is a local of `Start`. It is kept for the life of the loop and, if it is an `IDisposable` and `ownsProps` (true for
  `RunWith`), disposed after unmount and before the window (:1640-1644). Nothing else holds it.

**With `dev`** (:1596-1597): `DevHost(argv, title, width, height, root, (fun window -> box (propsOf window)), ownsProps, callerFile).Run()`.
- `DevHost` is `type internal` (Dev.fs:82). `Run` finds the root among the entry assembly's module-level `TemplateComponent`
  values by reference (`Reflect.componentsOf`, Reflect.fs:34-51, `obj.ReferenceEquals (d, root)`, Dev.fs:1457), or registers it as `"<root>"`
  in the host's registry (:1461).
- The factory is called once with the window: `props <- propsOf window` (:1485). `props` is a private `let mutable props: obj`
  (:170) of the internal class. Each remount mounts `Reflect.view definition props` (:204), `fun backend -> backend.Template (definition, props)`
  (Reflect.fs:73-74). The props reach the component's `setup` as its props argument.
- The component rendered is not always `root` itself. The default strategy (`Fine`, Dev.fs:90-94) mounts an instrumented copy built by
  `Fine.Instrument` (Dev.fs:215): `Reflect.rebuild` creates another `Component` of the same type with a wrapped setup
  (`setup'`, Fine.fs:343-372). The wrapper calls the original setup with the same props (`runScoped c.Setup context props transplant`, :352) and records
  `{ Inst = inst; Props = props; ... }` in the host's per-key `Cells.Live` table (:356-364). The other strategies use `remounter.Prepare`.
  So the host keeps the props and the setup's instance in internal tables (host-private), where no user code reaches them.
- The instance is also written by the host through reflection: `Transplant.copyInto` (Transplant.fs:56-85) copies each record field of type
  `Signal<_>` from the old instance to the new one by field name, with `signalType.GetProperty("Value", inst).SetValue` (Transplant.fs:40-41). This
  is a write to signals that no source expression shows. It happens only under `dev` and only after a reload.
- In `Fine` mode the host also calls every slot reader, event handler, region items and child-props reader "through a swappable
  cell" (Fine.fs:1-8): a `Signal<obj>` read wraps each user lambda. So under `dev` the user lambdas still run tracked in the part
  effect, plus a read of the host's cell signal.

**Answer for the model.** `RunWith` renders its component with the factory's result as props, and passes that props value
only to the component's `setup` (a props position). It keeps the component and the props in host-private (internal) state, which no
other code reaches, and disposes the props at exit. No other code receives either. This matches design 5.2's
"props positions" claim for 0.1.3. Two caveats, both measured: under `dev` the host writes `Signal` fields of the instance by
reflection (an unmodelled writer, in Debug only), and `Reflect.rebuild` finds a two-parameter `Component` constructor by reflection
(Reflect.fs:59-71), so 0.1.3 against a Ranvier.View other than the 0.2.0 it was built against is not shown to work. The package
requires `Ranvier.View` 0.2.0 or higher (documentation: nuspec). I did not read the Hmr source at any other version.

H is therefore **modelled**: `RunWith`'s component and props-factory arguments are props positions on the checked-list terms, at 0.1.3 only.

## 4. M: a headless mount

**Found.** `experiments/Ranvier.View.Twin` (a DOM double: `TwinHost`, `Twin.mount`) and `experiments/Ranvier.View.Testing`,
with the tests in `tests/Ranvier.View.Twin.Tests` (an Expecto executable). Present at 2ecd89e (0.2.0) and at a82fc82 (0.7.0)
with identical `Session.fs` (diff empty).

How a test mounts a template:
- `Twin.mount (definition: Component<'props>) (props: 'props) : Session` (`experiments/Ranvier.View.Twin/Session.fs:178`) calls
  `mountWith TwinMount.defaults definition props` (:175-176) which calls `Mounting.mountWith mode graph None session.Report element.Native None build`
  (:168) with `build = fun context -> Program.run (Component.render definition props) context.Backend`. This is the real `Mounting` and
  `TemplateDom` runtime over a `TwinHost` document, with a `ManualDispatcher` graph (Session.fs:49-51) and, by default, synchronous commits.
- There is no `TemplateView`-level entry: a `TemplateView<'inst>` is mounted as the view of a `Component`. `Twin.mountView` (:159) takes a
  `Mounting.BuildContext -> unit`.
- A `Dsl` template is mounted this way in `docs/samples/view/TwinChecks.fs:9`: `use session = Twin.mount counter { Start = 0; Label = "Clicks" }`
  with `counter = Component.ofMembers<Counter, _> ()` (docs/samples/view/Counter.fs:30) and a `static member View = div ... { fun c -> string c.Count.Value }`.
  The test project also compiles the `Dsl` fixtures under `examples/Fable.Ranvier.Playground/tests` (for example `DepartureChecks.fs`,
  `PendingRegionChecks.fs`, which `open Ranvier.View.Dsl`). `tests/Ranvier.View.Twin.Tests/TwinHarness.fs` is the conformance harness.
  `Fixtures.fs` there uses the older `Component.define` builder; `Twin.mount counter 1` is called with it in `DumpTests.fs:115`.
- The Twin project is `IsPackable false` (Ranvier.View.Twin.fsproj) and has `ProjectReference`s to `src/Ranvier.View`,
  `src/Ranvier.View.Dom` and the core `Ranvier` (package or project, per `UseLocalRanvier`). It is not a NuGet package, and the local package cache
  holds no `ranvier.view.twin`, `ranvier.view.testing` or similar. A traced run through it needs the Ranvier.View source built (not the cached assemblies), at the
  release's commit. That was not tried here, and the checkouts must not be built.

`ranvier.view.traced` versions in the local package cache (measured): 0.1.0-alpha.3, 0.1.1-alpha.1, 0.1.49, 0.1.49-rc.1, 0.1.49-rc.2,
0.1.49-rc.3, 0.1.49-rc.4, 0.1.49-rc.5, 0.1.50, 0.2.0, 0.3.0, 0.4.0. Of the candidates: 0.2.0, 0.3.0 and 0.4.0. None for 0.5.0 or 0.7.0.

## 5. C: the Ionide client (extension 8.1.0)

Read as files from the installed extension, `fsharp.js` (one bundle, 271 lines; its sources are in `fsharp.js.map`). No VS Code was launched.

**`vscode-languageclient` version.** The bundle does not carry a version string (a search for a version constant found none, and the
source map lists `node_modules/vscode-languageclient/lib/...` files without a `package.json`). What the bundle holds: `InlayHintsFeature`, `InlayHintRefreshRequest`,
`DiagnosticFeature`, `NotebookDocumentSyncFeature`, and no `textDocument/inlineCompletion` or `workspace/textDocumentContent`. By
general knowledge that is the 9.x line; the exact patch version is **not established here**. The extension's own changelog (8.0.1) says its error
handler "answered in the format of an older vscode-languageclient", and package.json requires VS Code `^1.100.0` (measured).

**Refresh.** In `fsharp.js` line 66, class `InlayHintsFeature`:
- `fillClientCapabilities` sets `textDocument.inlayHint.dynamicRegistration = true`,
  `resolveSupport = { properties: ["tooltip","textEdits","label.tooltip","label.location","label.command"] }` and
  `workspace.inlayHint.refreshSupport = true`. The client therefore **declares** refresh support.
- `initialize` registers `this._client.onRequest(InlayHintRefreshRequest.type, async () => { for (let e of this.getAllProviders()) e.onDidChangeInlayHints.fire() })`.
  `InlayHintRefreshRequest.method` is `workspace/inlayHint/refresh` (line 55). So the client **handles** the request and fires `onDidChangeInlayHints`
  on every inlay-hint provider, which makes VS Code ask `textDocument/inlayHint` again.
- The same file handles `workspace/codeLens/refresh` as `CodeLensRefreshRequest.type, async () => { for ... e.onDidChangeCodeLensEmitter.fire() }`.

**Label-part commands.** Line 55, the protocol-to-code converter: `asInlayHint` builds the label as
`typeof e.label == "string" ? e.label : await i.map(e.label, V, t)`, where `V` is `asInlayHintLabelPart`:
`let n = new vscode.InlayHintLabelPart(e.value); ... e.command !== void 0 && (n.command = Ae(e.command))`. `Ae` is `asCommand`:
`{ title: e.title, command: e.command, arguments: e.arguments }`, passed through unchanged. So the client **passes a label part's `command`
through** to VS Code as the part's `command`. It does not run the command itself: running a label part's command on click is VS Code's own behaviour
(general knowledge, not read here). The client has no `middleware` for inlay hints (the only `provideInlayHints` in the library code is `o.provideInlayHints ? ... : a(e,t,r)`, a default pass-through; the
extension's own code has no `middleware` entry).

**The command a label part would run.** Ionide registers `fsharp.showReferences` (line 245): its handler is a three-argument function
`(uri: string, position: { line, character }, locations: [{ uri, range: { start, end } }])` that calls
`vscode.commands.executeCommand("editor.action.showReferences", Uri.parse(uri), new Position(line, character), locations)`. This matches the argument
shape `ranvierCommand` builds (`src/Rfs.Server/Features/CodeLens.fs:493-502`: `[| uri; { line; character }; [ locations ] |]`).

**Edge, not tested.** `ranvierCommand` returns `{ Title = title; Command = ""; Arguments = None }` when there are no sites. The label-part converter
sets `command` whenever the JSON `command` is defined, so such a part would reach VS Code with an empty command id. What VS Code does with it is not established here.

**What this does not show.** It shows what the client code does, not what a running VS Code does: that a label part's command runs on click, that the refresh
re-requests hints, and that `editor.inlayHints.enabled` gates them are general knowledge, unmeasured here. The setting `FSharp.inlayHints.typeAnnotations`
and `parameterNames` are read by Ionide's own FSAC settings (package.json:707-727), not by this client feature.

## 6. Summary for the plan

- Runtime: **runtime ok** for every candidate release of Ranvier.View, Ranvier.View.Dom, Ranvier.Css and Ranvier.Css.View. No release is
  **runtime differs** or **source not found**.
- H: `Ranvier.View.WebCore.Hmr` 0.1.3 source found. `RunWith` renders the component with the factory's result as setup props and keeps neither
  where other code can reach it.
- M: a headless mount exists (`Twin.mount`, `experiments/Ranvier.View.Twin`), source only, not packaged. Traced `ranvier.view` packages exist for 0.2.0, 0.3.0 and 0.4.0.
- C: the client declares and handles `workspace/inlayHint/refresh` and converts a label part's `command` unchanged. The exact `vscode-languageclient` version is not established.
