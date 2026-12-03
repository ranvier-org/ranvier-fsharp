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
| `Ranvier.View` | `Ranvier.View` | 0.2.0, 0.3.0, 0.4.0, 0.5.0, 0.6.0, 0.7.0, 0.8.0, 0.9.0 | 0.1.0-alpha.3, 0.1.1-alpha.1, 0.1.1, 0.1.44, 0.1.45, 0.1.49 (+rc.1 to rc.5, one `rc.3.local.1`), 0.1.50, 0.1.99-test, 0.2.0, 0.3.0, 0.4.0, 0.5.0, 0.6.0 (restored from nuget.org for the 0.1.7 release task), 0.7.0, 0.8.0, 0.9.0 |
| `Ranvier.View.Dom` | `Ranvier.View.Dom` | 0.2.0 to 0.9.0 (each pins `Ranvier.View [same version]` exactly, documentation: nuspec) | the same list as `Ranvier.View` |
| `Ranvier.Css` | **`Ranvier.Css.Core`** (source project `src/Ranvier.Css`). The package `Ranvier.Css` (`src/Ranvier.Css.Package`) is a metapackage from 0.1.1 on: no `lib` folder, it depends on `Ranvier.Css.Core` and `Ranvier.Css.Bindings`. | 0.1.1, 0.2.0, 0.3.0, 0.3.1 (the `Ranvier.Css.Core` version equals the `Ranvier.Css` version) | `ranvier.css.core`: 0.1.1-alpha.4, 0.1.1, 0.2.0, 0.3.0, 0.3.1. `ranvier.css`: 0.1.0-alpha.3 to 0.1.1-alpha.3 carry a dll, 0.1.1-alpha.4, 0.1.1, 0.2.0, 0.3.0, 0.3.1 do not |
| `Ranvier.Css.View` | `Ranvier.Css.View` | 0.1.1, 0.2.0, 0.3.0, 0.3.1, 0.3.2 | 0.1.1-alpha.1, 0.1.1, 0.2.0, 0.3.0, 0.3.1, 0.3.2 |
| `Ranvier.View.WebCore.Hmr` | `Ranvier.View.WebCore.Hmr` (`lib\net10.0` only) | 0.1.3 to 0.1.10, 0.2.0, 0.3.0, 0.4.0, 0.5.0 | 0.1.1 to 0.1.10 (0.1.6, 0.1.7 and 0.1.8 restored from nuget.org for the 0.1.7 release task), 0.2.0, 0.3.0, 0.4.0, 0.5.0 |

Dependency floors of the carrying packages (documentation: nuspec in the cache):

| Package | Depends on |
|---|---|
| `Ranvier.Css.View` 0.1.1 | `Ranvier.Css.Core` 0.1.1, `Ranvier.View` 0.1.49 |
| `Ranvier.Css.View` 0.2.0 | `Ranvier.Css.Core` 0.2.0, `Ranvier.View` 0.1.49 |
| `Ranvier.Css.View` 0.3.0 | `Ranvier.Css.Core` 0.3.0, `Ranvier.View` 0.3.0 |
| `Ranvier.Css.View` 0.3.1 | `Ranvier.Css.Core` 0.3.0, `Ranvier.View` 0.4.0 |
| `Ranvier.Css.View` 0.3.2 | `Ranvier.Css.Core` 0.3.1, `Ranvier.View` 0.4.0 |
| `Ranvier.View.WebCore.Hmr` 0.1.3 | `Ranvier.View` 0.2.0, `Ranvier.View.Dom` 0.2.0, `Ranvier.View.WebCore.Sdl` 0.2.1, `Ranvier.FSharp.Checker` 0.1.1 |
| `Ranvier.View.WebCore.Hmr` 0.1.4 | `Ranvier.View` 0.3.0, `Ranvier.View.Dom` 0.3.0, `Ranvier.View.WebCore.Sdl` 0.2.2, `Ranvier.FSharp.Checker` 0.1.1 |
| `Ranvier.View.WebCore.Hmr` 0.1.5 | `Ranvier.View` 0.4.0, `Ranvier.View.Dom` 0.4.0, `Ranvier.View.WebCore.Sdl` 0.2.3, `Ranvier.FSharp.Checker` 0.1.2 |
| `Ranvier.View.WebCore.Hmr` 0.1.6 | `Ranvier.View` 0.5.0, `Ranvier.View.Dom` 0.5.0, `Ranvier.View.WebCore.Sdl` 0.2.4, `Ranvier.FSharp.Checker` 0.1.2 |
| `Ranvier.View.WebCore.Hmr` 0.1.7 | `Ranvier.View` 0.6.0, `Ranvier.View.Dom` 0.6.0, `Ranvier.View.WebCore.Sdl` 0.2.5, `Ranvier.FSharp.Checker` 0.1.2 |
| `Ranvier.View.WebCore.Hmr` 0.1.8 | `Ranvier.View` 0.7.0, `Ranvier.View.Dom` 0.7.0, `Ranvier.View.WebCore.Sdl` 0.2.6, `Ranvier.FSharp.Checker` 0.1.2 |
| `Ranvier.View.WebCore.Hmr` 0.1.9 | `Ranvier.View` 0.8.0, `Ranvier.View.Dom` 0.8.0, `Ranvier.View.WebCore.Sdl` 0.2.7, `Ranvier.FSharp.Checker` 0.1.2 |
| `Ranvier.View.WebCore.Hmr` 0.1.10 | `Ranvier.View` 0.9.0, `Ranvier.View.Dom` 0.9.0, `Ranvier.View.WebCore.Sdl` 0.2.8, `Ranvier.FSharp.Checker` 0.1.2 |
| `Ranvier.View.WebCore.Hmr` 0.2.0 | `Ranvier.View` 0.9.0, `Ranvier.View.Dom` 0.9.0, `Ranvier.View.Preview` 0.1.0, `Ranvier.View.WebCore.Sdl` 0.3.0, `Ranvier.FSharp.Checker` 0.1.2 |
| `Ranvier.View.WebCore.Hmr` 0.3.0, 0.4.0 | `Ranvier.View` 0.9.0, `Ranvier.View.Dom` 0.9.0, `Ranvier.View.Preview` 0.1.1, `Ranvier.View.WebCore.Sdl` 0.3.0, `Ranvier.FSharp.Checker` 0.1.2 |
| `Ranvier.View.WebCore.Hmr` 0.5.0 | `Ranvier.View` 0.9.0, `Ranvier.View.Dom` 0.9.0, `Ranvier.View.Preview` 0.2.0, `Ranvier.View.WebCore.Sdl` 0.3.0, `Ranvier.FSharp.Checker` 0.1.2 |
| `Ranvier.View` 0.2.0, 0.3.0 / 0.4.0 / 0.5.0 / 0.6.0, 0.7.0 | `Ranvier` 0.2.0 / 0.2.1 / 0.2.3 / 0.2.4; `Fable.Core` 5.3.0 up to 0.5.0, none from 0.6.0; `Ranvier.Dom` 0.1.1 at 0.7.0 |
| `Ranvier.View` 0.8.0, 0.9.0 | `Ranvier` 0.2.7, `Ranvier.Dom` 0.1.2 |

`Ranvier.View.Dom` 0.8.0 and 0.9.0 pin `Ranvier.View [0.8.0]` and `[0.9.0]`. `Ranvier.View` already
depended on `Ranvier.Dom` at 0.7.0, so 0.8.0 raises a floor rather than splitting a package.

**Ranvier 0.2.7.** `Ranvier.View` 0.8.0 and 0.9.0 need `Ranvier` 0.2.7 (c65d3e0 in the Ranvier
repository, #443), so a project on them runs the 0.2.7 core. Its public surface differs from 0.2.6's
(measured: FULL listings of both packages, -117/+195 lines). `Signal.update` takes its arguments as
`update f s`; `MemoTable.tryGet`/`TryGet` and the Lookup and Projection `TryGet` return `voption`;
`TryGetExisting` is gone; `ReadOnlySignal<'T>` is new; the computation-expression `Bind` takes a
source `'S` where it took `IReactive<'K>`. The core model (`Extract.fs`, `ApiModel.fs`) was not
re-read against 0.2.7 in this task. That gap is in the core model, not in the view model this file
is about, and it is listed as a follow-up in the change that adds 0.8.0 and 0.9.0.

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
| Ranvier.View, Ranvier.View.Dom | 0.3.0 | 86baf3a (Ranvier.View, 2026-11-18) | **runtime ok** | **differs**: role tables same; Ranvier.View `Departures.Seam.Before` (`get_Before`, `set_Before`) changed type (§2.4); Ranvier.View.Dom same. **checked** (ruling X8: 4a for `Seam.Before`) |
| Ranvier.View, Ranvier.View.Dom | 0.4.0 | 1b6b320 (Ranvier.View, 2026-11-23) | **runtime ok** | **differs**: role tables same; Ranvier.View `Departures.Seam.Before` (`get_Before`, `set_Before`) changed type (§2.4); Ranvier.View.Dom same. **checked** (ruling X8: 4a for `Seam.Before`) |
| Ranvier.View, Ranvier.View.Dom | 0.5.0 | 8690ba2 (Ranvier.View, 2026-11-27) | **runtime ok** | **differs**: role tables same; Ranvier.View `Departures.Seam.Before` (`get_Before`, `set_Before`) changed type (§2.4); Ranvier.View.Dom same. **checked** (ruling X8: 4a for `Seam.Before`) |
| Ranvier.View, Ranvier.View.Dom | 0.6.0 | eb5c51b (Ranvier.View, 2026-11-27) | **runtime ok** | **differs**: role tables same; Ranvier.View `Departures.Seam.Before` as 0.3.0 (§2.4); Ranvier.View.Dom same. **checked** (X8 4a) |
| Ranvier.View, Ranvier.View.Dom | 0.7.0 | a82fc82 (Ranvier.View, 2026-11-27; same tree as the merge f4082ee) | **runtime ok** | **differs**: role tables same; the `Seam.Before` change of 0.3.0 and 43 new element types `Ranvier.View.Dsl.SvgElements.*` with their constructors (§2.4); Ranvier.View.Dom same. **checked** (ruling X8: 4a for `Seam.Before`, 4b for the SVG types) |
| Ranvier.View, Ranvier.View.Dom | 0.8.0 | 4913b1d (Ranvier.View, 2026-11-30) | **runtime ok** | **differs**: role tables same; Ranvier.View's public surface equals 0.7.0's; Ranvier.View.Dom adds `TemplateDom.Compiled.NeedsRetainedState` and `Debug.enable` (§2.4). **checked** (ruling X8: 4a, 4b as 0.7.0; 4a for the two Dom members) |
| Ranvier.View, Ranvier.View.Dom | 0.9.0 | 3146d8c (Ranvier.View, 2026-12-01) | **runtime ok** (the runtime files are the blobs of 0.8.0) | **differs**: Ranvier.View's table adds 1106 lines, the typed SVG attribute members (§2.4); Ranvier.View.Dom as 0.8.0. **checked** (ruling X8: as 0.8.0, and 4d for the SVG attribute members) |
| Ranvier.Css | 0.1.1 | 54cb13f (Ranvier.Css, 2026-11-14) | **runtime ok** (pure functions) | baseline: view-members/Ranvier.Css-0.1.1.txt. **checked** |
| Ranvier.Css | 0.2.0 | c2c76c7 (Ranvier.Css, 2026-11-19) | **runtime ok** | **same** (table and the whole public surface, 444 lines). **checked** |
| Ranvier.Css | 0.3.0 | 3c0a446 (Ranvier.Css, 2026-11-23) | **runtime ok** | **same** (table and the whole public surface, 444 lines). **checked** |
| Ranvier.Css | 0.3.1 | c2fb26e (Ranvier.Css, 2026-11-26) | **runtime ok** | **same** (table and the whole public surface, 444 lines). **checked** |
| Ranvier.Css.View | 0.1.1 | 4e403b3 (Ranvier.Css, 2026-11-14) | **runtime ok** (funnel at Bindings.fs:34, :44) | baseline: view-members/Ranvier.Css.View-0.1.1.txt. **checked** |
| Ranvier.Css.View | 0.2.0 | c2c76c7 (Ranvier.Css) | **runtime ok** (funnel at Bindings.fs:80, :90) | **differs**: role table same; new type `Ranvier.Css.View.AppliedStyles` (`after`, `count`) (§2.4). **checked** (ruling X8: 4b for `AppliedStyles`, 4c for the `record` calls) |
| Ranvier.Css.View | 0.3.0 | 3c0a446 (Ranvier.Css) | **runtime ok** | **differs**: role table same; new type `Ranvier.Css.View.AppliedStyles` (`after`, `count`) (§2.4). **checked** (ruling X8: 4b for `AppliedStyles`, 4c for the `record` calls) |
| Ranvier.Css.View | 0.3.1 | 0b7f450 (Ranvier.Css, 2026-11-23) | **runtime ok** | **differs**: role table same; new type `Ranvier.Css.View.AppliedStyles` (`after`, `count`) (§2.4). **checked** (ruling X8: 4b for `AppliedStyles`, 4c for the `record` calls) |
| Ranvier.Css.View | 0.3.2 | c2fb26e (Ranvier.Css) | **runtime ok** | **differs**: role table same; new type `Ranvier.Css.View.AppliedStyles` (`after`, `count`) (§2.4). **checked** (ruling X8: 4b for `AppliedStyles`, 4c for the `record` calls) |
| Ranvier.View.WebCore.Hmr | 0.1.3 | 2ecd89e (Ranvier.View) | **runtime ok** (H, §3) | evidence: view-members/Ranvier.View.WebCore.Hmr-0.1.3.txt (`Dev.RunWith` 5 `Props true`); the baseline of 0.1.4 to 0.1.10. **checked**, with Ranvier.View 0.2.0 to 0.9.0 |
| Ranvier.View.WebCore.Hmr | 0.1.4 | 86baf3a (Ranvier.View) | **runtime ok** (§3: source blobs identical to 0.1.3) | table same as 0.1.3. **checked**, with Ranvier.View 0.2.0 to 0.9.0 |
| Ranvier.View.WebCore.Hmr | 0.1.5 | 1b6b320 | **runtime ok** (the same) | the same. **checked**, the same |
| Ranvier.View.WebCore.Hmr | 0.1.6 | 8690ba2 | **runtime ok** (the same) | the same. **checked**, the same |
| Ranvier.View.WebCore.Hmr | 0.1.7 | eb5c51b | **runtime ok** (the same) | the same. **checked**, the same |
| Ranvier.View.WebCore.Hmr | 0.1.8 | a82fc82 | **runtime ok** (the same) | the same. **checked**, the same |
| Ranvier.View.WebCore.Hmr | 0.1.9 | 4913b1d | **runtime ok** (the same, §3.2) | the same. **checked**, the same |
| Ranvier.View.WebCore.Hmr | 0.1.10 | 3146d8c | **runtime ok** (the same, §3.2) | the same. **checked**, the same |
| Ranvier.View.WebCore.Hmr | 0.2.0 | f321e4d (Ranvier.View, 2026-12-02, #222) | **runtime ok** (§3.2: `RunWith` and `Run` as at 0.1.3; preview mode added) | **differs**: table same as 0.1.3; `Dev.Preview` and public members outside `Dev` (§2.4). **checked** (ruling X8: 4a, 4e), with Ranvier.View 0.2.0 to 0.9.0 |
| Ranvier.View.WebCore.Hmr | 0.3.0 | 18d8e7c (2026-12-02, #230) | **runtime ok** (the same) | the same, and `Delivery.compileItems`, `DevModule.StartFailedExitCode`. **checked**, the same |
| Ranvier.View.WebCore.Hmr | 0.4.0 | a99b6b4 (2026-12-02, #232) | **runtime ok** (the same) | the same as 0.3.0. **checked**, the same |
| Ranvier.View.WebCore.Hmr | 0.5.0 | 5d9ced7 (2026-12-03, #235) | **runtime ok** (the same) | the same, and `FsiDelivery.LoadAll`. **checked**, the same |

No release is **source not found**, and none is **runtime differs**. 0.6.0 differs from 0.5.0 only by `#if FABLE_COMPILER` guards on
`open Fable.Core`, `[<Erase>]` on `Typed.Modifier` moved under FABLE, the Fable.Core reference removed, and Ranvier 0.2.4.
0.7.0 equals 0.6.0 in every Dom source file, in Template.fs and in Dsl.fs.

Ranvier.View 0.2.0 to 0.7.0, file by file against 0.2.0 (measured: `diff` of the files at each commit):

- `Dsl.fs`, `Generated/HtmlDsl.fs`, `TemplateSugar.fs`: identical in all six.
- `Template.fs` (Ranvier.View): identical from 0.2.0 to 0.3.0. 0.4.0 changes only the server renderer (a leaf fast path, `NestLeaf`,
  `RunLeafWithSetup`, `inlineNext`). 0.6.0 adds `#if FABLE_COMPILER` guards only; 0.7.0 is the same as 0.6.0.
- `Placement.fs` (Ranvier.View.Dom): 0.3.0 changes held-hook storage (`HeldHook` record). 0.4.0 and 0.5.0 are the same as 0.3.0.
  0.6.0 adds `#if FABLE_COMPILER` guards only; 0.7.0 is the same as 0.6.0.
- `TemplateDom.fs` (Ranvier.View.Dom): 0.3.0 and 0.4.0 are refactors: the commit step becomes a hoisted function
  (`commitRender`, `commitIsolated`) passed to `Api.untrack`. 0.5.0 is identical to 0.4.0. 0.6.0 adds guards only; 0.7.0 is
  the same as 0.6.0.
- `Mounting.fs` (Ranvier.View.Dom): 0.3.0 differs by 1941 diff lines. I grepped them for `createEffect`, `createMemo`,
  `untrack`, `batch`, `createProjection`, `runWithOwner` and `ReadSource`: every difference is closure hoisting or
  indentation (for example `Api.untrack bumpVersion`, `Api.untrack applyPayload`). I did not read the whole diff. 0.4.0 changes
  the queued-binding start (`Binding.startQueuedFunc`), which serves the lower Operations layer, not `TemplateView`. 0.5.0 is
  identical to 0.4.0, 0.6.0 adds only the `#if FABLE_COMPILER` guard of `open Fable.Core`, and 0.7.0 is the same blob as 0.6.0.
  The reconcile and arm paths were read by hand at 0.6.0 against 0.2.0 (§2.1, last paragraph).

The other source files of Ranvier.View that 0.7.0 changes against 0.6.0 (measured: blob SHAs of `src/Ranvier.View`, then
`diff`) concern only the SVG tags: Departures.fs (690a3a7d0e) widens the lowercase SVG names that HTML does not also define from 23
to 59 (:626-640), Representation.fs (410346f977) moves its case-sensitive SVG names into a `SvgCaseNames` literal and adds a
Fable-only `acceptSvgNames` (:424-453), SvgSugar.fs (ebd1ccb461) calls `acceptSvgNames` in its Fable-only `do`, and SvgDsl.fs
moves to Generated/SvgDsl.fs with the 43 new types (§2.4, 4b); none of them calls a reactive API or a user function.

Ranvier.View 0.8.0 against 0.7.0 (measured: `git diff --stat f4082ee 4913b1d` over
`src/Ranvier.View` and `src/Ranvier.View.Dom`, then each file's diff):

- `TemplateDom.fs` (372 changed lines) and `Mounting.fs` (535) carry the performance work of #213
  (4d4976f): direct escaping into the server HTML sink, sparse keyed row updates, and the elision of
  per-element state for static leaves. The assumptions of design 5.2 were re-read at 4913b1d (§2.1
  rows). Every `Api.*` count of 0.7.0 holds, except `untrack` in TemplateDom.fs, 6 to 8: the two new
  calls, `commitUntracked` (:1519) and `setUpUntracked` (:1803), are inside `#if FABLE_COMPILER`,
  and the .NET path keeps `Api.untrack commitRender`, `commitIsolated` and the two setups.
- `Template.fs` (122 changed lines): `TemplateComponent` gains an internal `propsOnly` flag and
  `InstanceSetup` (:487, :496-497), which hands a props-only definition the mount's `Setup`
  unchanged instead of `ownSetup identity setup`; the server renderer's setup calls (:1846, :1875,
  :2017) use it. `DslParts.definePropsOnly` (:3544-3553) sets the flag. `classReader` (:2522-2583)
  merges class contributions by token. No new reactive call; the readers stay in the same `Read`
  function.
- `Dsl.fs` (8 changed lines): the eight internal region and row definitions call
  `definePropsOnly (fun x -> ...)` where they called `defineView (fun _ x -> ...)`, with the same
  bodies (:82, :86, :325, :359, :367, :372, :383, :386).
- `Departures.fs`, `Native.fs`: a timer becomes an `Action` that clears it (`Native.startTimer`);
  `Native.attributeSnapshot` is new. `Representation.fs`: escaping hoists `appendEscapedHits`, and
  `Array.map box` is skipped for an `obj array`. `DomEvents.fs`: a Fable `Emit` string. `Debug.fs`
  and `Inspect.fs`: inspection on .NET becomes opt-in (#207, 6950261) through `Debug.enable` (§2.4).
  None of these calls a reactive API or a user function.

Ranvier.View 0.9.0 against 0.8.0 changes, in source, only `Generated/SvgDsl.fs` (+10448/-246 lines:
the typed attribute members, §2.4 4d) and `Generated/Html.coverage.json` (data, not compiled); every
other `.fs` file is the 0.8.0 blob.

The multiset of `Api.*` calls is the same at 2ecd89e and eb5c51b (measured: `grep -o` and a count per name): Mounting.fs
createEffect 8, createEffectNode 1, untrack 24, runWithOwner 5, batch 2 (both `Api.batch (fun () -> owner.Dispose ())`),
createMemo 1, createMemoWithComparer 1, createProjectionOnce 1, createRoot 4, createSignal 4, onCleanup 9, getOwner 8,
flush 1; TemplateDom.fs createEffect 2, untrack 6, runWithOwner 2, onCleanup 6, getOwner 3; Template.fs batch 2.
Placement.fs goes from one hook triple to three.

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
| 0.6.0 (eb5c51b), 0.7.0 (a82fc82) | :1442 | :1461 | :1475 | :1517 | :1537 |
| 0.8.0 (4913b1d), 0.9.0 (3146d8c) | :1538 | :1557 | :1574 (.NET branch of `#if FABLE_COMPILER`) | :1611 | :1634 (the same) |

Regions (`matchWith`, `branch`, `show`, `each`, `forEach`): the condition or items reader runs tracked in `Api.createMemo` and
`Api.createMemoWithComparer` (and, for lists, through `site.ReadSource items.Read` inside the keyed projection). The reconcile
effects are created inside `Api.untrack`. The lines are in `Mounting.fs`:

| Release | `createMemo (fun _ -> read ())` | `createMemoWithComparer sameArm` | reconcile and payload effects under `untrack` | `ReadSource items.Read` | `createProjectionOnce` |
|---|---|---|---|---|---|
| 0.2.0 | :4349 | :4352 | :4358-4362 | :3786 | :4122 |
| 0.3.0 | :4598 | :4601 | :4607-4611 | :3969 | :4352 |
| 0.4.0, 0.5.0 | :4595 | :4598 | :4604-4608 | :3966 | :4349 |
| 0.6.0, 0.7.0 | :4597 | :4600 | :4606-4610 | :3968 | :4351 |
| 0.8.0, 0.9.0 | :4813 | :4816 | :4822-4826 | :4119 | :4566 |

All of these reads sit inside the part effect, a region memo or the projection, as the appendix describes for 0.3.0. They
are not at the call site of a `Dsl` member. A change to any signal read by any lambda of a part re-runs every lambda of that
part (the loop at :1360-1377 in 0.2.0): the lambdas of one part are one reader, which is why the design's binding nodes are
`Many` and tracked.

**Assumption 2: event handlers run as `runWithOwner ... (untrack ...)`, outside any batch.**
Delegated events: `graph.Run (fun () -> Api.runWithOwner owner (fun () -> Api.untrack (fun () ->
handler.Invoke (instance, event))))` at TemplateDom.fs:695-696 (0.2.0), :770-771 (0.3.0, 0.4.0,
0.5.0), :772-773 (0.6.0, 0.7.0), :773-774 (0.8.0, 0.9.0). Direct listeners (`listenDirect`): :1464
(0.2.0), :1544 (0.3.0), :1564 (0.4.0, 0.5.0), :1566 (0.6.0, 0.7.0), :1664 (0.8.0, 0.9.0). `grep`
finds no `Api.batch` in TemplateDom.fs or Placement.fs in any of the eight. The doc comment of
`TagBase.on` says "The handler runs unbatched" (Dsl.fs:179-180, the same text in all eight).
`Graph.Run` itself, from documentation: the doc comment of `GraphExtensions.Graph.Run` in Ranvier
0.2.4's XML docs (the package cache's `ranvier/0.2.4/lib/net10.0/Ranvier.xml`) says it "Activates
the graph, runs `body`, and restores the previous ambient graph". Its code was not read: it is in
the Ranvier core repository, which is not among the mirrors.

**Assumption 3: placed hooks run once, untracked.** `Api.runWithOwner owner (fun () -> Api.createEffect (fun () -> Api.untrack hook))`.
The effect's body is `untrack hook`, so it subscribes to nothing and does not re-run.

| Release | Placement.fs |
|---|---|
| 0.2.0 | :110 (doc at :28: "an untracked core effect created under its instance's owner") |
| 0.3.0, 0.4.0, 0.5.0 | :148, :209, :215 (doc at :43) |
| 0.6.0, 0.7.0, 0.8.0, 0.9.0 | :150, :211, :217 (doc at :45; Placement.fs is one blob at a82fc82, 4913b1d and 3146d8c) |

The hook members (`mounted`, `ref`, `widget`, `lend`, `motion`, `exit`, `reflow`, `both`) are Dsl.fs:186 (`mounted`), :193
(`ref`) and the following members, with the doc "Runs once the element is placed" (Dsl.fs:185).

**Assumption 4: `setup` runs under `untrack` at mount.** `setUp` calls `template.Setup.Invoke` inside `Api.untrack`, and
`setUpChild` does the same for an inlined child's setup and its props reader (`child.Props.Invoke owner`).

| Release | `setUp` | `setUpChild` | call sites of `setUp` |
|---|---|---|---|
| 0.2.0 | TemplateDom.fs:1576 | :1584 | :2081 |
| 0.3.0 | :1659 | :1667 | :2166 |
| 0.4.0, 0.5.0 | :1679 | :1687 | :2186 |
| 0.6.0, 0.7.0 | :1681 | :1689 | :2188 |
| 0.8.0, 0.9.0 | :1812 (.NET branch; the Fable branch calls `setUpUntracked`, `Api.untrack` at :1803) | :1825 (the same) | :2341 |

At 0.8.0 the setup a definition receives is `definition.InstanceSetup (identity, setup)` (:1808,
:1821), which differs from 0.7.0's `ownSetup identity setup` only for the internal props-only
definitions, whose setups ignore it (§2 above).

The root build is also untracked (Mounting.fs:3112 in 0.2.0, :3246 in 0.6.0 and 0.7.0, :3394 in
0.8.0 and 0.9.0: `Api.untrack (fun () -> build context)`), and an arm's remount is (Mounting.fs:4287
in 0.2.0, :4518 in 0.6.0 and 0.7.0, :4733 in 0.8.0 and 0.9.0).

**Run-once members that are not setup.** `Dsl.view`'s reader runs once per instance, untracked (doc,
Template.fs:3172 in 0.2.0 and 0.3.0, :3241 in 0.4.0 and 0.5.0, :3243 in 0.6.0 and 0.7.0, :3315 in
0.8.0 and 0.9.0). The code takes the snapshot once at `items.Invoke owner` (TemplateDom.fs:2240 in
0.2.0, :2329 in 0.3.0, :2349 in 0.4.0 and 0.5.0, :2351 in 0.6.0 and 0.7.0, :2505 in 0.8.0 and
0.9.0). That line has no `untrack` of its own: it relies on the callers above (root build, arm
remount). I did not trace every path to it. `Dsl.render`'s props reader and `Component.template` /
`ofMembers` / `ofClass` setup: "read from the instance, untracked, once per instance" (Dsl.fs:405,
:406, :415-428; Template.fs:3257 and :3263 in 0.2.0 and 0.3.0, :3326 and :3332 in 0.4.0 and 0.5.0,
:3328 and :3334 in 0.6.0 and 0.7.0, :3400 and :3406 in 0.8.0 and 0.9.0). `Element.For` runs at
template build: `member _.For (items, body) = items |> Seq.collect body |> Array.ofSeq`
(HtmlDsl.fs:7123-7124, identical in all eight; doc "the result is static structure",
TemplateSugar.fs:83; HtmlDsl.fs and TemplateSugar.fs are the 0.7.0 blobs at 4913b1d and 3146d8c).

**The reconcile and arm paths, read by hand (the 0.1.7 release task).** Lines are Mounting.fs at eb5c51b, then at 2ecd89e after
the semicolon. `ListRegion` (:3825-4359; :3651-4130) and `ArmRegion` (:4372-4610; :4143-4362) were diffed whole, ignoring
whitespace, and every hunk was read. Both, with `RegionSite`, `sameArm` and `Post`, are the same text at 86baf3a, and Mounting.fs
and Placement.fs at a82fc82 are the same blobs as at eb5c51b, so the reading holds for 0.3.0 to 0.7.0. The helpers they call
behave as at 0.2.0: `MountLifetime.Capture` runs its body inline, with no reactive call (Ranvier.View Lifetime.fs:210-249, the
same file from 86baf3a to a82fc82; :151-174); `RegionSite.ReadSource` and `Settle` (:2024-2106; :1937-2019) and `RegionErrors`
(:658-685; :666-693) are identical; `InPass` (:1798-1805) only adds `withDocumentHost`, which sets the thread's DOM host
(Native.fs:247-281 at eb5c51b) and calls no reactive API. Every user function on these paths runs in the context it ran in at
0.2.0. Tracked, in the region's reader: the list's items reader, through `site.ReadSource items.Read` in the reconcile effect
(:3968; :3786); the arm's reader in `createMemo` (:4597; :4349); key equality in `sameArm`, the comparer of
`createMemoWithComparer` (:1235-1246, :4600; :1234-1243, :4352; 0.3.0 adds an `obj.ReferenceEquals` test before `=`).
Untracked: the key function and the row builder `buildRow` (:3904-3920), which the projection (:4351; :4122) runs, and the
projection is read only under `Api.untrack` (:4016, :4052, :4139, :4281; :3825, :3861, :3937, :4065); the arm's dispose and
mount, with their cleanups, setup and render, inside `Api.untrack` (:4518-4540; :4287-4306); the payload write and its key test, under
`Api.untrack applyPayload` (:4561-4574; :4321-4326; the code before it reads only the array's length and whether the arm signal
is null); placed hooks, started by `passPlacement.Place` and `armPlacement.Place` (:4307, :4482; :4079, :4253) as
`createEffect (untrack hook)` (Placement.fs:150, :211, :217; :110); `Reflow.After`, which `Post` runs in its own effect under
`Api.untrack` or in a queued commit slot (:3781-3814; :3631-3639); error reports, under `Api.untrack` in `RegionErrors.Report`
(:666; :674). Two user calls stay in the reconcile effect's body outside any `untrack`, as at 0.2.0: key equality in the list's
window search (:4061-4070 and `collectMoved` :3881; :3870-3879, :3696), and `Reflow.Before`, which Departures' `before` calls
directly (Departures.fs:522 at eb5c51b, :520 at 86baf3a, :481 at 2ecd89e). 0.3.0 only moves `Before.Invoke` from before
`Capture` (:3742-3746, :4268-4272 in 0.2.0) to after the source read inside it (:3970-3971, :4512-4514), in the same effect. A
pass whose source read is pending or raises calls no user function: the read is the first statement of the `Capture` body
(:3968, :4510), so a raise skips the reflow measurement, `Begin`, the projection and the arm's mount; `Settle` then only reports
(pending: `errors.Report`, :2078-2079) or fails (`errors.Fail`, :2105, or `HydrationFailed`, which only records the error,
:3621-3623), and runs its `settle` callback, the layout and `Place`, only on success (:2106); `measured` stays null, so the
`finally` (:4319-4321, :4555-4557) calls nothing. At 0.2.0 such a pass still ran `Reflow.Before` and posted `After`. So the
assumptions of design 5.2 hold on these paths at 0.3.0 to 0.7.0, which closes risk 1 of the sizing report.

**The same paths at 0.8.0** (Mounting.fs at 4913b1d, the same blob at 3146d8c; read for the 0.8.0
and 0.9.0 task). The sparse keyed row updates of #213 change Mounting.fs by 535 lines. The user
calls on these paths keep their contexts. In the reconcile effect, outside any `untrack` as before:
the items reader through `site.ReadSource items.Read` (:4119), then `Reflow.Before` (:4122, called
at Departures.fs:519), and key equality in the window search (:4212-4221, and `collectMoved` at
:4032). Untracked: the row builder `buildRow` (:4055), which the projection (:4566) runs; the
layout, with the new sparse placement inside its `Api.untrack` (:4290); the arm's dispose and mount
(:4733); the payload write (`Api.untrack applyPayload`, :4789). Tracked, in the arm's reader:
`createMemo` (:4813) and `sameArm` in `createMemoWithComparer` (:4816). The static-leaf elision
clones the skeleton without binding only when the compiled form needs no retained state
(TemplateDom.fs:2361); the setup has run before it (:2341).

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
types. The test `every view member of the fixture's releases classifies as the committed table says` re-derives the files of the
fixture's three releases (Ranvier.View 0.7.0, Ranvier.Css 0.3.1, Ranvier.Css.View 0.3.2) from its references, and
`every checked release's committed table is its baseline's` checks each checked release's file against its baseline's. For
the 0.1.7 release every table was regenerated (after the 0.1.5 `ApiModel` change): each committed table came out the same,
after `.gitattributes`' `eol=lf` (the tool writes CRLF).

- **The surface `classify` covers** (`ViewModel.surface`, ruling X7), and so what each table lists: Ranvier.View entities under
  `Ranvier.View.Dsl.` and `Ranvier.View.Sugar.`; Ranvier.View.Dom none; Ranvier.Css and Ranvier.Css.View whole; Ranvier.View.WebCore.Hmr the
  entity `Ranvier.View.WebCore.Hmr.Dev`. Every other member (`Template.*`, `TemplateParts`, `Typed.*`, the Operations and Backend layers)
  is not classified, and the table's `# surface` header lines say so. A function- or delegate-typed argument that no rule classifies is
  `Unmodelled`, never `Composed` (ruling X6).
- **Role tables.** Every release's table is identical to its baseline's (0.2.0 for Ranvier.View and
  Ranvier.View.Dom: 620 and 0 member lines after the five `# surface` lines; 0.1.1 for Ranvier.Css
  and Ranvier.Css.View: 18 and 3; 0.1.3 for Ranvier.View.WebCore.Hmr: 1), except Ranvier.View
  0.9.0's: the baseline's 625 lines, unchanged and in order, and 1106 added lines, each
  `Ranvier.View.Dsl.SvgElements.<type>.<attribute> 0 Binding false` (4d below). A role that no table
  line shows cannot differ.
- **The whole public surface.** The addendum counts a new member as a difference, and a table lists only members with a
  function-typed parameter, so each release's public types and members (name, parameter and return types, record fields) were also
  compared with the baseline's (scratch files, not committed; measured):

  | Assembly | Release | Difference from the baseline |
  |---|---|---|
  | Ranvier.View | 0.3.0, 0.4.0, 0.5.0, 0.6.0 | `Departures.Seam.Before`, a property of a plumbing record (`get_Before`, `set_Before`): `Func<Node, (unit -> unit) -> unit, unit -> unit>` becomes `Func<Node, Action<unit -> unit, unit -> unit>, Action<bool>>`. Nothing else. |
  | Ranvier.View | 0.7.0 | The same, and 43 new element types in `Ranvier.View.Dsl.SvgElements` (`a'`, `animate`, `animateMotion`, `animateTransform`, `desc`, the `fe*` filter primitives, `filter`, `image`, `marker`, `metadata`, `mpath`, `pattern`, `script'`, `set'`, `style'`, `switch`, `symbol`, `textPath`, `view'`), each with its constructors and no function-typed parameter (Generated/SvgDsl.fs). |
  | Ranvier.View | 0.8.0 | The same as 0.7.0 (4628 lines in this task's listing). The new `Native` and `Inspect` members are internal. |
  | Ranvier.View | 0.9.0 | As 0.8.0, and: one new abstract type ``Ranvier.View.Dsl.SvgElements.SvgPresentationElement`2`` (internal constructor, inheriting the baseline ``SvgElement`2``); 45 SVG element types re-based from ``SvgElement`2`` onto it; 3318 new static members, each returning `Part<_, _>` (553 attributes, six overloads each), declared on the element types or on ``SvgPresentationElement`2`` (Generated/SvgDsl.fs at 3146d8c). 7947 lines. |
  | Ranvier.View.Dom | 0.3.0 to 0.7.0 | None. Its row follows Ranvier.View's, which pins it. |
  | Ranvier.View.Dom | 0.8.0, 0.9.0 | Two additions: the record field `TemplateDom.Compiled.NeedsRetainedState : bool` and the function `Debug.enable : unit -> unit` (3325 lines each). |
  | Ranvier.Css | 0.2.0, 0.3.0, 0.3.1 | None (444 lines each). |
  | Ranvier.Css.View | 0.2.0 to 0.3.2 | One new type, `AppliedStyles`, with `after (int)` and `count (unit)`. |
  | Ranvier.View.WebCore.Hmr | 0.1.4 to 0.1.8 | None (202 lines each). |
  | Ranvier.View.WebCore.Hmr | 0.1.9, 0.1.10 | None (184 lines each in this task's listing, the same count as its 0.1.3 and 0.1.8). |
  | Ranvier.View.WebCore.Hmr | 0.2.0 | 19 additions (203 lines). Inside the surface: `Dev.Preview (string array) : int`. Outside it: `Fine.Engine.Patch` (four arguments), `Props`, `Rebridge`, `Save`, `Restore`, `Forget` and the record `Fine.Saved`; `Remount.Registry.Forget`; `Reflect.previewsOf`; `Delivery.Evaluated.Previews`, `Delivery.CheckerGate.Dependents` (four arguments) and `Uses`, `Delivery.FsiDelivery.Emitted`, `Delivery.declaredNames` and `loadProjectFile`; `Report.Diagnostics`; the module `DevModule` with `RestartExitCode`. |
  | Ranvier.View.WebCore.Hmr | 0.3.0, 0.4.0 | The same, and `Delivery.compileItems` and `DevModule.StartFailedExitCode` (205 lines each). |
  | Ranvier.View.WebCore.Hmr | 0.5.0 | The same as 0.4.0, and `Delivery.FsiDelivery.LoadAll` (206 lines). |

  0.6.0 equals 0.5.0, and 0.7.0 adds to 0.6.0 only the 86 lines of the SVG types, one type line and
  one constructor line each (measured: the FULL listings of the 0.1.7 run). The rows for 0.8.0,
  0.9.0, 0.1.9 and 0.1.10 come from this task's listing (the scratch tool's `full`), which counts
  differently from the 0.1.7 run's: it listed 0.2.0, 0.7.0, Hmr 0.1.3 and 0.1.8 again for the
  comparison, and wrote their committed tables byte for byte.

- **Ruling X8** (it replaces X4's "a release enters only when its column reads **same**"). A release R of a view assembly A
  enters `ViewModel.checkedVersions` when **all** of 1 to 5 hold, each recorded in this file with commit and file:line:

  1. **Source.** R's source commit is found: the commit whose `<Version>` first sets R.
  2. **Runtime.** At that commit the four assumptions of design §5.2 hold, with a §2.1 row each: render and isolated
     `createEffect` read the slots and the commit is untracked; handlers run under `graph.Run (runWithOwner (untrack …))`
     with no `Api.batch` in TemplateDom.fs or Placement.fs; placed hooks run as `createEffect (untrack hook)`; `setUp` and
     `setUpChild` run under `untrack`. For Css.View add the `readAttribute "class"/"style"` funnel; for Hmr add §3's reading
     (`RunWith` index 5 is the props factory, props are host-private, `Transplant.copyInto` writes by reflection).
  3. **Table.** `results/reactive/view-members/A-R.txt`, written by the existing tool, is
     byte-identical to A's baseline table (View and View.Dom 0.2.0; Css and Css.View 0.1.1; Hmr
     0.1.3), or differs from it only by added lines of members that clause 4d admits, each `<key> 0
     Binding false`.
  4. **The rest of the public surface.** Compare R's FULL listing with the baseline's; FULL lists no union cases or
     attributes, so also read the source diff of the declaring files. Every difference must be one of:
     - **(a) Outside the surface and unreachable from it**: the declaring entity is not covered by `ViewModel.surface`; no
       covered member's declared parameter or return type names the changed or added type; neither the type nor its
       members' parameter and return types are or name a view-value type (`isViewValue` and `mentionsViewValue` false).
       Example: `Seam.Before`.
     - **(b) An inert addition inside the surface**: no function- or delegate-typed parameter (adds no table line); its
       declared types name only baseline types; a new type inherits only baseline entities and declares nothing but
       constructors, and a new member returns data (no function, no view-value type); its body calls no reactive API
       (`createSignal`, `createEffect`, `createMemo*`, `createProjection*`, `untrack`, `batch`, `runWithOwner`,
       `Signal.Value` or `Peek`) and runs no user-supplied function; its key does not fall under a `ViewModel.byName`
       entity. Examples: the 43 SVG types; `AppliedStyles.count` and `after`.
     - **(c) A body change of a covered member** that adds no reactive API call and no call of a function argument, and
       moves no existing call of a function argument between tracked and untracked code. Example: `AppliedStyles.record`
       in `CssView.className` and `partsWithInline`.
     - **(d) A typed attribute member of an element type** (added for Ranvier.View 0.9.0): a public
       static member of an element type under `Ranvier.View.Dsl.` that returns `Part<_, _>` and
       whose body is one of the attribute bodies the baseline's HTML element members have:
       `TemplateParts.attribute`, `optionalAttribute`, `readAttribute name (fun instance -> present
       (read instance))`, `readAttribute name read`, or `sourceAttribute`, with or without
       `mapSource present`. Its only function-typed parameter, if any, is the instance reader at
       argument 0, so its table line is `<key> 0 Binding false`, the line of a baseline HTML
       attribute member. Its key does not fall under a `ViewModel.byName` entity. A new declaring
       type may hold such members if it inherits only baseline element types and has no public
       constructor; an existing element type may move onto such a type, as long as it still inherits
       every entity it inherited. Example: the typed SVG attributes.
     - **(e) A tool entry point of the hot-reload host** (added for Hmr 0.2.0): a new member of a
       covered entity whose parameters and result name no view assembly type, no function and no
       delegate, so that `classify` gives it no role and no table line, and which reaches the
       project only from outside it: by loading its built assembly, by reflection, and through files
       the host evaluates. Its documentation must say that the project does not call it itself. Its
       effects on a project are then those of a tool run against the project, recorded in §3 as
       caveats, not those of a call in the project's code. Example: `Dev.Preview`.

     Any other difference keeps R off the list until classified by hand and this ruling is amended.
  5. **Pairing.** An assembly checked against another (Css.View and Hmr name Ranvier.View in their types) is gated by
     `allChecked` on the release of each. `hostViews` grows only after Hmr's reflection targets are re-read at that View
     release: `Component`'s two-parameter constructor, the `TemplateNode` cases, `Setup` and `Program.View`.

  Rulings X6 and X7 are unchanged. The differences above, classified:

  - **4a, `Departures.Seam.Before`** (Ranvier.View 0.3.0 to 0.7.0; ff3ed51, #176, "close cancelled
    reflows"). `Seam` is the public interface of delegate slots behind the exit and reflow hooks;
    its doc warns against setting a slot directly (Departures.fs:12-18 at 2ecd89e), and
    `registerReflow` fills `Before` (:545-547 at 2ecd89e, :603-605 at 86baf3a). Its declaring
    entity, `Ranvier.View.Departures`, is outside `ViewModel.surface` (`covers` takes only
    `Ranvier.View.Dsl.` and `Ranvier.View.Sugar.` entities), no other public member names `Seam`
    (the 0.7.0 FULL listing has only `Departures.seam`; Ranvier.View.Dom names none), and `Seam` is
    not generic, so not a view-value type. `TagBase.reflow`'s argument stays `RunsOnce` (Dsl.fs, the
    same blob in all six), and the `Reflow` record it returns escapes, so `Before` and `After`
    already run at a time and in a context the model does not know. Its runtime effect is in §2.1's
    last paragraph. The same holds at 0.8.0 and 0.9.0, whose FULL listings carry the 0.7.0 `Seam`
    lines unchanged; their Dsl.fs changes only the internal region definitions (§2), and `reflow`
    keeps its `RunsOnce` table line.
  - **4b, the 43 SVG element types** (Ranvier.View 0.7.0 to 0.9.0; 05f4226, #200;
    Generated/SvgDsl.fs at a82fc82; at 0.9.0 those that take presentation attributes inherit
    ``SvgPresentationElement`2``, 4d). Each declares only a private primary constructor and a public
    one taking `Part<_, 'i> array`, inherits ``SvgElement`2``, ``Element`2``, ``TagScope`2`` and
    ``TagBase`2`` (Generated/HtmlDsl.fs and Dsl.fs, the same blobs at 2ecd89e, eb5c51b and a82fc82),
    and calls `Departures.enableSvg ()`, which only fills seam slots under a lock
    (Departures.fs:717-732 at a82fc82). Their members resolve to the baseline entities, so
    `classify` gives the HTML roles (the fixture's `@bSvgAttr` and `@bSvgClick`), and no new key
    falls under a `byName` entity (`view'`, `set'` and `style'` are in
    `Ranvier.View.Dsl.SvgElements`).
  - **4b, `AppliedStyles.count` and `after`** (Ranvier.Css.View 0.2.0 to 0.3.2; 0b74916, #32; Bindings.fs:30-31 and :36-41 at
    c2c76c7, the same file at c2fb26e). They take `unit` and `int`, return the log's length and a `StyleDefinition list`, a
    record of a name and data rules, and lock the log; they read no node, create no effect and run no user function.
  - **4c, `AppliedStyles.record`** (internal, Bindings.fs:23-27), called by `CssView.className` (:49) and `partsWithInline`
    (:65-66) at part-build time, before any reader lambda: it adds a definition to a process-wide log once per class name. It
    calls no reactive API and no function argument, and the readers stay where they were, `readAttribute "class"` at :80 and
    `"style"` at :90 (:34 and :44 at 4e403b3).
  - **4a, `TemplateDom.Compiled.NeedsRetainedState` and `Debug.enable`** (Ranvier.View.Dom 0.8.0 and
    0.9.0; 4d4976f, #213, and 6950261, #207). Ranvier.View.Dom has no entity in `ViewModel.surface`,
    no covered member names `Compiled` or `Debug`, and neither is generic. `NeedsRetainedState` is a
    `bool` field of the compiled form (TemplateDom.fs:465 at 4913b1d); the mount clones a skeleton
    without per-element state only when it is false and the instance is fresh (:2361), after the
    setup has run (:2341). `Debug.enable` sets `Inspect.enabled <- true` (Debug.fs:1034-1039), so
    views mounted afterwards register the inspection probes that 0.7.0 registered on .NET by
    default.
  - **4d, the typed SVG attribute members** (Ranvier.View 0.9.0; Generated/SvgDsl.fs at 3146d8c).
    The 3318 new members are 553 attributes with six overloads each, and each body is one of the six
    of the baseline's HTML members (for example ``button.``type```, Generated/HtmlDsl.fs:7318-7331
    at 3146d8c, a blob unchanged since 2ecd89e): `attribute` (553), `optionalAttribute` (553),
    `readAttribute` with `present` (553), `readAttribute` (553), and `sourceAttribute` with and
    without `mapSource present` (553 each). The two `readAttribute` overloads take `'i -> string`
    and `'i -> string option` at argument 0; they are the 1106 new table lines. The presentation
    attributes are declared once on ``SvgPresentationElement`2`` (SvgDsl.fs:35, `internal`
    constructor), and the 45 element types that take them inherit it (for example `a'` at :1119); it
    inherits ``SvgElement`2``, so those types keep every baseline entity above them. The keys are
    under `Ranvier.View.Dsl.SvgElements`, which `byName` does not name. The fixture `ReactiveView09`
    covers an own member (`circle.r`, ``circle`1``) and an inherited one (`circle.fill`,
    ``SvgPresentationElement`2``); `classify` gives both `Binding false` on `Views.State`, and the
    graph reads their signals (View09Tests).
  - **4a, the Hmr members outside `Dev`** (Hmr 0.2.0 to 0.5.0; f321e4d, 18d8e7c, 5d9ced7).
    `ViewModel.surface` covers only the entity `Ranvier.View.WebCore.Hmr.Dev`, whose members name
    only `string`, `int`, ``Component`1`` and `Window` (FULL at 0.5.0); none names `Fine.Engine`,
    `Fine.Saved`, `Remount.Registry`, `Delivery.*`, `Report` or `DevModule`. No new type is generic,
    so none is a view value: `Engine.Patch` takes a `TemplateComponent`, which is not generic, and
    `Evaluated.Previews` and `previewsOf` hold `Ranvier.View.Preview.Preview` values, from an
    assembly outside the view assemblies. `Engine` and `Registry` have public constructors, but an
    engine a project builds holds only what the project gives it; the host's own engine, registry
    and props are private fields of the internal `DevHost` (Dev.fs:190, :266, :268, :307 at
    5d9ced7).
  - **4e, `Dev.Preview (argv: string array) : int`** (Hmr 0.2.0 to 0.5.0; Dev.fs:4503 at 5d9ced7,
    :3365 at f321e4d). The README says the editor extension writes a harness project whose entry
    point is `Dev.Preview argv`, "so nothing is added to the previewed project" (README.md:40-46 at
    5d9ced7). The host loads the project from `-project <fsproj>` (PreviewMode.fs:200-224) and
    reaches its components by reflection. What it does to the project is in §3.2.

  The checked list is therefore: Ranvier.View and Ranvier.View.Dom 0.2.0 to 0.9.0; Ranvier.Css
  0.1.1, 0.2.0, 0.3.0 and 0.3.1; Ranvier.Css.View 0.1.1 to 0.3.2; Ranvier.View.WebCore.Hmr 0.1.3 to
  0.1.10 and 0.2.0 to 0.5.0, with Ranvier.View 0.2.0 to 0.9.0 (`hostViews`, §3).
- **Hmr 0.1.3** is the baseline of 0.1.4 to 0.5.0. Its table is the evidence for the by-name row:
  `Dev.RunWith`'s sixth argument (index 5, declared `Window -> 'props`) is the props factory; no
  fixture references it.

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
Section 3.1 extends this to 0.1.8.

### 3.1 Hmr 0.1.4 to 0.1.8 (the 0.1.7 release task)

Read with `gh api` from the Ranvier.View repository: `git/trees/<commit>:src/Ranvier.View.WebCore.Hmr` at each commit, and the
files at a82fc82 (measured); the floors are the nuspecs in the package cache (documentation).

| Hmr | Source commit | Built against | nuspec View and Dom floor | Sdl floor | Checker floor |
|---|---|---|---|---|---|
| 0.1.3 | 2ecd89e | View 0.2.0 | 0.2.0 | 0.2.1 | 0.1.1 |
| 0.1.4 | 86baf3a | View 0.3.0 | 0.3.0 | 0.2.2 | 0.1.1 |
| 0.1.5 | 1b6b320 | View 0.4.0 | 0.4.0 | 0.2.3 | 0.1.2 |
| 0.1.6 | 8690ba2 | View 0.5.0 | 0.5.0 | 0.2.4 | 0.1.2 |
| 0.1.7 | eb5c51b | View 0.6.0 | 0.6.0 | 0.2.5 | 0.1.2 |
| 0.1.8 | a82fc82 | View 0.7.0 | 0.7.0 | 0.2.6 | 0.1.2 |

At all six commits the source files have the same blobs: Dev.fs (5626d8cb01), Fine.fs (614c7b3826), Reflect.fs (90ee8e46da),
Transplant.fs (bcad01c697), Remount.fs (1316d1446a), Delivery.fs (e9aae07bfd), Fingerprint.fs (d60289ce1a) and Stamps.fs
(8249a792ed). Only CHANGELOG.md, README.md and the project file differ (`<Version>`, and `RanvierFSharpVersion` 0.1.1 to 0.1.2
from 0.1.5 on). The FULL listings of 0.1.4 to 0.1.8 equal 0.1.3's (202 lines), and so do the tables.

The reading of section 3 holds at a82fc82. `Dev.RunWith` is Dev.fs:1664-1674, the props factory at index 5, and calls `Start`
(:1585-1646). The plain path calls the factory once (:1620) and renders `Component.render root props` (:1622-1624). The dev path
calls it once (:1485) into `DevHost`'s private `props` (:82, :170) and remounts through `Reflect.view` (:204). `Reflect.rebuild`
(Reflect.fs:60-71) takes `Component<'props>`'s two-parameter internal constructor (`(setup: Func<Setup, obj, obj>, root:
TemplateNode)`, Template.fs:2205 at 2ecd89e, :2276 at a82fc82). `Fine.walk` matches the `TemplateNode` cases, whose definition is
the same text at both (Template.fs:227-248 at 2ecd89e, :229-250 at a82fc82). `Setup` (Representation.fs:57) is unchanged.
`module Program`, with `Program.View` (`type View = delegate of Backend -> unit`), is the same text at both
(Representation.fs:1659-1748 at 2ecd89e, :1684-1773 at a82fc82).
`Transplant.copyInto` writes `Signal` fields by reflection (Transplant.fs:40-41, :56-85). Hmr uses no `Departures`, `Seam`, `Dsl`,
SVG or `Typed` symbol, and no `InternalsVisibleTo` grants it access.

**Pairing** (as of the 0.1.7 task; §3.2 widens `hostViews` to 0.9.0). `ViewModel.allChecked` accepts
a call that names Hmr with any Ranvier.View in `hostViews`, 0.2.0 to 0.7.0, whatever the Hmr
release. It deliberately does not check the nuspec floors: it accepts, for example, Hmr 0.1.8 with
Ranvier.View 0.2.0, below that Hmr's floor of 0.7.0, and likewise Ranvier.Css.View 0.3.x with a
Ranvier.View or Ranvier.Css below its floor, or Ranvier.Css.View 0.2.0 with Ranvier.Css 0.1.1, below
its `Ranvier.Css.Core` floor of 0.2.0. That is safe. The host's source is the same in all six
releases; the public surface of Ranvier.View is the same from 0.2.0 to 0.7.0 but for `Seam.Before`
and the SVG types, which neither the host nor Ranvier.Css.View's Bindings.fs and UtilityBindings.fs
name (UtilityBindings.fs is blob 15c0f3b458 at every Css.View release commit: 4e403b3, c2c76c7,
3c0a446, 0b7f450 and c2fb26e), and Ranvier.Css's is the same from 0.1.1 to 0.3.1 (§2.4). So a pair
below a floor runs the same code against the same API as a pair above it. And NuGet refuses such a
pair: a project that references the lower release directly gets the downgrade error NU1605, unless
it suppresses that error. `hostViews` is kept apart from `checkedVersions`, so that a View release
entering the checked list does not widen the host's: it grows only after `Component`'s two-parameter
constructor, the `TemplateNode` cases, `Setup` and `Program.View` are re-read at that release
(ruling X8, clause 5). The pairs off the diagonal, an Hmr with a View other than the one it was
built against, rest on the identical source and View API: none was run.

### 3.2 Hmr 0.1.9 to 0.5.0, and the host with Ranvier.View 0.8.0 and 0.9.0

Read with `git show <commit>:<path>` from the Ranvier.View repository (measured). The reading of
0.2.0 to 0.5.0 was delegated to a sub-agent; its claims used below were checked here against the
source at 5d9ced7 and f321e4d (`RunWith`, the plain and dev paths, `DevMode`, `DevHost`,
`Dev.Preview`, `Reflect.rebuild`, `Fine.walk`). Floors are the nuspecs (documentation, §1).

| Hmr | Source commit | Built against | nuspec View and Dom floor | `Ranvier.View.Preview` floor |
|---|---|---|---|---|
| 0.1.9 | 4913b1d | View 0.8.0 | 0.8.0 | none |
| 0.1.10 | 3146d8c | View 0.9.0 | 0.9.0 | none |
| 0.2.0 | f321e4d | View 0.9.0 | 0.9.0 | 0.1.0 |
| 0.3.0 | 18d8e7c | View 0.9.0 | 0.9.0 | 0.1.1 |
| 0.4.0 | a99b6b4 | View 0.9.0 | 0.9.0 | 0.1.1 |
| 0.5.0 | 5d9ced7 | View 0.9.0 | 0.9.0 | 0.2.0 |

Ranvier.View and Ranvier.View.Dom have no source change from 3146d8c to 5d9ced7 (`git diff --stat`
is empty).

**0.1.9 and 0.1.10.** At 4913b1d and 3146d8c every source file of the host has its 0.1.3 to 0.1.8
blob (Dev.fs 5626d8cb01, Fine.fs 614c7b3826, Reflect.fs 90ee8e46da, Transplant.fs bcad01c697,
Remount.fs 1316d1446a, Delivery.fs e9aae07bfd, Fingerprint.fs d60289ce1a, Stamps.fs 8249a792ed).
Only CHANGELOG.md, README.md and the project file differ. Their FULL listings and tables equal
0.1.8's.

**The reflection targets at View 0.8.0 and 0.9.0.** Template.fs and Representation.fs are one blob
each at 4913b1d and 3146d8c. `Component<'props> internal (setup: Func<Setup, obj, obj>, root:
TemplateNode)` is Template.fs:2288 (:2276 at a82fc82), and its block is the same text. The
`TemplateNode` cases are the same text at :229-250. `Setup` (Representation.fs:57) and `module
Program` with `Program.View` (:1719-1808; :1684-1773 at a82fc82) are the same text. The host also
reads `Setup`, `Root`, `Key`, `Read` and `Items` of `TemplateComponent`, `Slot` and `Region`; 0.8.0
adds to `TemplateComponent` only the internal `propsOnly` and `InstanceSetup` (§2).
`Reflect.rebuild` builds its copy with the two-parameter constructor, so the copy's `propsOnly` is
false. That changes only the `Setup` a props-only definition receives, and every props-only setup
ignores it (`fun _ props -> box (setup (unbox props))`, Template.fs:3550). `hostViews` therefore
takes 0.8.0 and 0.9.0.

**0.2.0 to 0.5.0: what the project's own calls do.**

- `RunWith` still calls `Dev.Start (argv, title, width, height, root, propsOf, true, callerFile)`,
  so the props factory is argument 5 (Dev.fs:3340 at f321e4d, :4265 at 18d8e7c, :4196 at a99b6b4,
  :4473 at 5d9ced7). `Run` is unchanged.
- Without `dev` in argv, the factory is called once and the component is rendered with `Program.run
  (Component.render root props)` (:4429, :4433 at 5d9ced7); owned props are disposed at exit
  (:4450).
- With `dev`, `Start` builds `DevMode.App (root :> TemplateComponent, (fun window -> box (propsOf
  window)), ownsProps, callerFile)` (:4404). `DevMode` and `DevHost` are `type internal` (:183,
  :190); `DevMode.Preview` is built only in `Dev.Preview` (:4528). The factory's result is the
  private `props` (:307), and the host's engine and registry are private too (:266, :268).
- `Reflect.rebuild` (Reflect.fs:81-92) and `Fine.walk` (Fine.fs:120-269) are the same text as at
  3146d8c (:60-71, :119-268). `Transplant.copyInto` still writes through `GetProperty "Value"`
  (Transplant.fs:36-41).
- The host names no Ranvier.View symbol it did not name at 0.1.3 (`TemplateComponent`'s assembly is
  read for a version string, PreviewPipe.fs:73), and no `Departures`, `Seam`, `Dsl`, `SvgElements`
  or `Typed` symbol. Nothing grants it `InternalsVisibleTo`.
- From 0.2.0, `copyInto` also handles class instances: their `Signal` fields by name, compiled `let`
  fields included, and `Signal`-typed readable properties that no field covers. It calls the user's
  getters, inside `try`/`with` (Transplant.fs:85-148 at f321e4d). This applies to the reload
  transplant in App mode too: the §3 caveat, wider.

**0.2.0 to 0.5.0: preview mode.** It is reachable only from `Dev.Preview` (Dev.fs:4503 at 5d9ced7):
`Run` and `RunWith` build only `DevMode.App`. A run of the preview host does three things to a
project that its own runs do not. They are caveats of the same kind as §3's reload transplant:
Debug-only work of a development tool, done by reflection.

1. **It mounts any component, private ones included, with props from outside the project.** The
   editor writes a props file whose `Build` returns the component and its props, and the host
   evaluates it in FSI. A component the props file cannot name in F# is reached through
   `Ranvier.View.Preview.Reflected` (Reflected.fs:15-16 at 5d9ced7). So in a preview run, a private
   component's props and instance are as unknown as a public one's.
2. **It writes signals.** The session writes the knob signals it created itself (`signal.Value <-
   value`, Ranvier.View.Preview Session.fs:167); the props file puts knobs into props. `copyInto`
   writes the fresh instance's signals on a knob change or a props-file re-run (`Engine.Rebridge`,
   `Patch` with props), and after a failed remount (`Engine.Save`/`Restore`, only when `isPreview`).
3. **From 0.5.0, with `-panel`, it forwards the editor's input to the page**
   (PreviewSurface.fs:487). User handlers then run on the runtime's own event path (§2.1, assumption
   2).

From 0.4.0 it also reads Ranvier.Css's applied-style log by reflection, to list styles
(`AppliedStyles.count` and `after`, `Stylesheet.render`; PreviewMode.fs:479-540 at 5d9ced7). That
reads no node and runs no user function.

**Answer for the model.** `Dev.RunWith` and `Dev.Run` mean what they meant at 0.1.3, so H stays
**modelled** for Hmr 0.1.9 to 0.5.0. Its verdicts describe the project's own runs, plain and `dev`.
A preview run adds the outside props and the knob writes above, which the model does not show.

**Pairing.** `hostViews` is one list, 0.2.0 to 0.9.0, for every Hmr release. The source of 0.2.0 to
0.5.0 differs from 0.1.3's, but the pairing rests on something that is the same: the Ranvier.View
symbols the host names, and its reflection targets, which are the same text at every View release
from 0.2.0 to 0.9.0. Hmr 0.1.10 to 0.5.0 have the View floor 0.9.0, so a pair with an older View is
one that NuGet refuses (NU1605), as in §3.1. No pair off the diagonal was run.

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
- H: `Ranvier.View.WebCore.Hmr` 0.1.3 source found. `RunWith` renders the component with the
  factory's result as setup props and keeps neither where other code can reach it. The same holds to
  0.5.0 (§3.2); the preview mode of 0.2.0 on is a tool run against the project, with caveats.
- M: a headless mount exists (`Twin.mount`, `experiments/Ranvier.View.Twin`), source only, not packaged. Traced `ranvier.view` packages exist for 0.2.0, 0.3.0 and 0.4.0.
- C: the client declares and handles `workspace/inlayHint/refresh` and converts a label part's `command` unchanged. The exact `vscode-languageclient` version is not established.
