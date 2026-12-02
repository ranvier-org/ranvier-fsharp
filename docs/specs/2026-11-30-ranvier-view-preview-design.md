# Live preview of Ranvier.View components

Status: design, for approval. Branch `docs/view-preview-design`.

This document covers five projects. It fixes the pieces, the protocol between them, where each lands and in what order.
Project 1 is designed in full. Projects 2 to 5 are outlined, and each gets its own design pass before it is built.

## Core and view state

**Core primitives used:**

- **`Graph` and `graph.Run`:** the session and the host run everything on the graph's thread.
- **`createRoot`, `runWithOwner` and `Owner.Dispose`:** one root per preview session, one scope per signal knob, and one scope per run, disposed after the next run succeeds.
- **`createSignal`:** a signal knob's value.
- **`createEffect` with `untrack`:** watches a signal knob for writes by the component.
- **`batch` and `flush`:** a host write to a signal knob.
- **`JournalCodec<'T>`:** a knob's text form, chosen so project 3 can hand the same codec to `Journal.key`.
- **`fine`'s bridge:** re-runs setup under the instance's owner.

**View-owned state:**

- **The knob registry** in `PreviewSession`: path to signal, codec, owner and stored text. Its nearest core primitive is `Journal.key` (Ranvier `Journal.fs`), also a keyed registry of signal and codec. The core lacks what the registry needs: reading a key's current encoded value; writing by key outside a replay; a notification for writes that didn't come from the host; working on a graph without a journal; value knobs, which aren't signals; and reusing a signal across runs after a codec-compatibility check. Project 3 builds on `Journal.key`, or extends the core, rather than keeping two registries.
- **Agreement:** given by the user on 2026-12-01, with the Ranvier.View pull request (ranvier-org/Ranvier.View#221).
- **Value-knob stored text and pending restores:** plain values, not reactive state.
- **The callback log**, capped at 5000 entries: a drain queue for the editor.
- **The stylesheet list** of the last run.
- **In the Hmr preview host:** the previews by key, the last good mount, the held-reload flags and the saved engine cells. These are mount bookkeeping over `fine`'s existing engine.

## Why

You want previews like the React and Solid preview extensions for Ranvier.View DSL components: a VS Code panel that
renders one component, hot-reloads edits (style edits included) and keeps the component's state. You don't want to
write or maintain preview code, and nothing of the preview may reach a production build.

Two targets, chosen by a setting: native (WebCore) and browser (Fickl to JS).

## Goals

- **Preview any DSL component** from a lens on its declaration, with props generated from its props type.
- **Hot reload with state kept.** A save shows in the preview with the knob values and the component's own state kept.
- **Style edits** show too.
- **Live controls** for the generated props, and a log of the callbacks the component calls.
- **Captured props** (project 4). Pick a live instance of a running app, and preview it with its real props. This
  covers props that can't be generated, such as handles and services.
- **State across restarts** (project 3) of the host, the webview and VS Code.
- **Both targets.** Native ships first, and browser comes last.

## Non-goals

- **The raw API.** `Template.Component.define`, the obsolete `TemplateSugar` (`Ranvier.View.Sugar.Builders`) and raw
  `Program.View` are not previewable. Only AI writes those, and AI doesn't need previews.
- **Hand-written preview code** such as stories, fixtures or override files.
- **A component gallery or a visual test runner.**
- **Previews in editors other than VS Code.** The server's commands are plain LSP `workspace/executeCommand` and could
  serve other editors, but only VS Code is built.

## Anti-goals

- **Preview code in a production build.** Nothing is added to the user's project. Generated files and the harness
  live under `.ionide/`, which no project includes.
- **A preview that lies.** The preview never shows a stale render as current. A failed compile is shown as failed,
  over the last good render.
- **Blocking the user's own build.** A running preview must not lock the user's `bin/` outputs.
- **A host that disagrees with the app.** The preview runtime always comes from the same Ranvier.View release as
  the user's project.

## Decided earlier

These came from you before this design started. They are restated here so the builder has them in one place.

**What is previewable.** Only `Ranvier.View.Dsl` counts:

- **The `ofMembers` shape.** A type with static `Create: Setup * 'props -> ^T` and static `View: TemplateView<^T>`.
- **The `ofClass` shape.** A type with a constructor taking `Setup * 'props` and a static `View`.
- **Built components.** A declaration whose value, or whose function's result, is a `Component<'props>` built with
  `Component.template`, `Component.ofMembers` or `Component.ofClass` (`Ranvier.View/src/Ranvier.View/Dsl.fs:411-428`).

The DSL's `Component<'props>` is an alias of the raw type, so a component is identified by the call that built it,
not by its type. SRTP resolves only at compile time, so the preview emits `Component.ofMembers<T, P> ()` into compiled
code: FSI for native, and a generated entry file for Fickl.

**Props are generated, and can be captured.**

- **Generated.** The language server generates props from the props type in the typed tree. They go into an F# file
  outside the sources, which no project includes. The file is regenerated when the props type changes.
- **Values.**

  | Type | Starting value | Control |
  |---|---|---|
  | a signal | `Api.createSignal` with a starting value | live, bound to the signal |
  | a primitive | its zero value | yes |
  | a record | built field by field | one per field |
  | a union | its first case | a case picker |
  | an option | `None` | a toggle |
  | a list | empty | add and remove |
  | a unit-returning callback | logs to the panel | none |

- **Capture.** Run the app under the dev host, pick a live instance, choose "Preview this", and the preview renders
  it with its real props.

**State.** A journal-backed LRU memory-and-disk cache persists preview state, keyed by component and field path.
Restores in Ranvier's input journal and in Ranvier.Persistence (`IStateStore`) need keys and codecs, and an unkeyed
write is recorded as `NonReplayable`. Signals the preview generates can be keyed by the host.

**Browser.** On each save, Vite swaps only the changed modules, then remounts with state carried over in memory. On a
full restart, state comes from the LRU snapshot. Fickl builds Debug in `--watch` and Release otherwise.

**Native.** It reuses `Ranvier.View.WebCore.Hmr`'s `fine` strategy. In the panel it needs a windowless dev-host mode,
frames streamed to a webview canvas, and input forwarded to the host. A native window beside the editor works today.

## Approaches

Four questions were open when this design started. Each lists its options, and the one you picked is marked
**(chosen)**.

**1. Which target ships first**

1. **Native first (chosen).** `fine` already reloads with state kept, behind a compile-error gate. What the dev host
   lacks is plumbing: a channel to the extension and a windowless mode.
2. **Browser first.** The webview already runs Ranvier.View.Dom, so no frames would need streaming. But this needs:
   - a Vite plugin;
   - state carried across a remount, which nothing in Ranvier.View.Dom does;
   - Fickl's per-save compile time, which nobody has measured.
3. **Both after the shared core, in parallel.** This finishes soonest, but builds two hosts on a protocol nothing has
   tested.

**2. Where the preview host runtime lives**

1. **In Ranvier.View (chosen).**
   - The native preview is a mode of `Ranvier.View.WebCore.Hmr`, which owns the `fine` engine and the live-instance
     registry. Its `DevHost` is `internal`.
   - A new dual-target package, `Ranvier.View.Preview`, holds the API that generated files call and the protocol.
   - The browser host comes later, in that repository.
   - These release with the Ranvier.View cohort, so the host matches the user's Ranvier.View.
2. **In ranvier-fsharp, shipped with the extension.** One repository and one release. But the host must load
   whichever Ranvier.View the user's project uses: the server already tracks which Hmr release pairs with which View
   release (`src/Rfs.Reactive/ViewModel.fs:79`). Capture must run inside the app's process anyway.
3. **A new repository.** It gets its own cadence, but has the same version coupling as option 1 without access to
   Hmr's internals.

**3. How capture finds an instance**

1. **Click to pick in the running app (chosen, with option 3).** Hovering outlines the nearest component instance.
   A click picks it.
2. **A tree of live instances in the panel.** It finds hidden instances too, but it is harder to tell which one is
   which.
3. **From the editor (chosen, with option 1).** A lens on a component's declaration lists its live instances.

**4. The panel**

1. **One panel (chosen).** The component, a props sidebar, a log drawer and a toolbar.
2. **The component alone in the panel**, with controls and log in a side bar view. The component gets more room, but
   there are two places to look.

Two more questions came out of the builder check.

**5. Which components keep their own state on a save in project 1**

Today `fine` keeps a component's own state in one layout only:

- a `Component.template` value;
- in a file that starts with `module`;
- with its props type in another file.

Three things break other layouts:

- **The props.** A props type in the component's own file is redefined on every save. The bridge then re-runs setup
  with the old props object (`Fine.fs:500`), and the cast fails.
- **Class instances.** The transplant copies signals only between two F# records (`Transplant.fs:58-62`), so an
  `ofClass` component loses its state with no warning.
- **Namespace files and component functions.** A file that starts with `namespace` is evaluated whole
  (`Delivery.fs:368`). A function that returns a component has no name the host can follow (`Reflect.fs:34`).

The options:

1. **Only what `fine` does today.** Everything else remounts, and the panel says so.
2. **Option 1, plus fixes for the common layouts (chosen).**
   - The bridge takes new props.
   - The transplant copies out of class instances.
   - The preview does not restart for files it doesn't reach.
   - Files that start with `namespace`, and functions that return components, still remount with a note until
     project 1b.
3. **Every shape keeps state in project 1.** This is the most new `fine` work, all of it before the ranvier-fsharp
   side can start.

**6. Page CSS that the app builds in F#**

`ranvier-css-compile` extracts only `styles { }` applications. AstroShowcase's background, text colour and font are
`Rule.style` values that the app writes into its own `<style>` element (`AstroShowcase/Styles.fs:527-549`). A preview
never runs the app's shell.

1. **Out of scope.** CSS files only.
2. **A setting that names F# values (chosen).** `ranvier.preview.stylesheets` also takes a value or function that
   returns CSS text, such as `AstroShowcase.Styles.sheet`. It costs one settings line per app and no code.
3. **Discovered automatically.** The server takes every module-level Ranvier.Css rule list. This may pull in sheets
   that don't belong.

## The projects and their order

| # | Project | Lands in | Needs |
|---|---|---|---|
| 1 | Generated-props preview, rendered in a native window, with controls and log in the panel | Ranvier.View (`Ranvier.View.Preview`, `Ranvier.View.WebCore.Hmr`), ranvier-fsharp (server, extension) | — |
| 1b | State kept for components in files that start with `namespace`, and for functions that return components | Ranvier.View (`Ranvier.View.WebCore.Hmr`) | 1; any time after it |
| 2 | Frames in the panel: a windowless host, frames to a canvas, input back | Ranvier.View (`Ranvier.View.WebCore.Hmr`, maybe `Ranvier.View.WebCore`), ranvier-fsharp (extension) | 1 |
| 3 | State across restarts: an LRU snapshot store | Ranvier.Persistence (the LRU `IStateStore`), Ranvier.View (`Ranvier.View.Preview`), ranvier-fsharp (extension) | 1 |
| 4 | Capture from a running app | Ranvier.View (`Ranvier.View.WebCore.Hmr`, `Ranvier.View.Dom`), ranvier-fsharp (extension) | 2 |
| 5 | Browser target | Ranvier.View (a browser host package and a Vite plugin), ranvier-fsharp (extension), maybe Fickl | 1, 3 |

Within each project, the Ranvier.View side is merged and released first, through ShipIt as `RELEASE-RUNBOOK.md`
says. The ranvier-fsharp side then references the released packages. Merging, tagging and publishing are
coordinator steps.

`Ranvier.View.Preview` is a new package id. Before its first release, check in `RELEASE-RUNBOOK.md` that the
repository's publish workflow and its NuGet Trusted Publishing policy cover a new id.

## The pieces

```
VS Code extension (ranvier-fsharp/editors/vscode)
  ├─ lens "Preview"          ── ranvier.preview.* commands ──▶  language server (ranvier-fsharp/src/Rfs.Server)
  ├─ writes .ionide/ranvier/preview/<project>/                     finds components, generates props text
  ├─ builds and runs the harness
  └─ preview panel (webview, Ranvier.View.Dom) ◀── pipe ──▶ preview host process
                                                              harness exe (generated)
                                                              └─ Ranvier.View.WebCore.Hmr, preview mode
                                                                 ├─ reloads the user's project (fine)
                                                                 ├─ evaluates the generated props file (FSI)
                                                                 └─ Ranvier.View.Preview (knobs, log, protocol)
```

**The preview protocol** connects the host and the extension. It is defined in `Ranvier.View.Preview`, and the
extension compiles the same source with Fickl, as it does `GraphProtocol.fs` today.

- **Transport.** A named pipe created with `PipeOptions.CurrentUserOnly`. Its name is random, and the extension passes
  it as `-pipe <name>`. On Unix .NET backs a named pipe with a Unix domain socket, and Node's `net.connect` reaches
  both kinds.
- **Framing.**
  - Each message is a 4-byte little-endian length, then a 1-byte kind, then the payload.
  - Kind 0 is a UTF-8 JSON object, and kind 1 is binary. Project 2 uses binary for frames.
  - Framing is fixed now so that project 2 does not change it.
- **Shapes.** JSON messages are anonymous records of strings, numbers, booleans and arrays, with a `t` field naming
  the message and a `protocol` version in `hello`. A missing field means its default. A new field does not bump the
  version, and a changed or removed one does. The rules are those of `GraphProtocol.fs`.
- **Versions (my call).** Version skew is the normal case. One extension previews projects on different Ranvier.View
  releases, and each host comes from its project's release.
  - The version is `major.minor`. A minor bump only adds optional fields or messages, which the other side ignores.
  - The extension accepts any host with its own major version. Otherwise the panel names what to update: the
    extension, or the project's Ranvier.View.
  - A major bump in Ranvier.View is followed by an extension release, a coordinator step.
- **The protocol's source (my call).**
  - It is one dependency-free file in `Ranvier.View.Preview`.
  - The extension keeps a copy in `Ranvier.VSCode.Core`, with a header naming the release it came from. This keeps
    Ranvier.View out of the extension core's references.
  - A test in the extension's core suite fails when the copy differs from that release's file in the restored
    package.

**Messages in project 1**

| From the host | Carries |
|---|---|
| `hello` | protocol version, process id, project path, Ranvier.View version |
| `status` | `building`, `ready`, `applying`, `applied` (with milliseconds), `failed` (with diagnostics: file, range, severity, message), `restarting` |
| `knobs` | the knob list, sent after each mount: path, label, kind, value, choices, read-only |
| `knob` | one knob's new value, when the component writes a signal it was given |
| `log` | callback path, arguments as text, time |
| `fault` | a runtime failure in setup, mount or a binding, with its text |

| From the extension | Carries |
|---|---|
| `open` | component key and props file to mount, replacing the current one |
| `set` | path and value |
| `restore` | every knob value, sent after a host restart |
| `reset` | drop the component's state and the knob values, then remount |
| `resize` | width and height in CSS pixels, and device scale |
| `close` | stop the host |

## Project 1: generated-props preview in a native window

### What the user sees

- **A lens.** "▶ Preview" appears above each previewable declaration. It is controlled by `ranvier.preview.codeLens`,
  which is on by default.
- **Commands.**
  - **Ranvier: Preview the Component at the Cursor**.
  - **Ranvier: Preview a Component…**, a quick pick of the project's components.
- **The panel.** It opens beside the editor, and the component renders in its own native window:

  ```
  ┌ Counter · Generated ─────────── Native (window) ▾  375×812 ▾  ⟲ state  ↻ host ┐
  │                                           │ Props                             │
  │   Rendering in its own window             │ count   [ 3      ] ±   (signal)   │
  │   [ Bring to front ]                      │ label   [ Clicks ]                │
  │                                           │ mode    ( Compact ▾ )             │
  │   applied in 96 ms                        │ limit   ☐ Some                    │
  ├───────────────────────────────────────────┴───────────────────────────────────┤
  │ Log   12:01:03.120  onIncrement ()   ×3                         [clear] [⏸]  │
  └───────────────────────────────────────────────────────────────────────────────┘
  ```

  - **The status line** shows building, applied with its time, or failed with the first diagnostic. A failure links
    to its source. The window keeps the last good render.
  - **The props sidebar** has one control per knob. A signal's control writes the signal. A plain field's control
    rebuilds the props and remounts.
  - **The log drawer** lists each callback call with its arguments and time. Repeated identical calls fold into a
    count. It can be cleared and paused.
  - **The toolbar.**
    - The props source. It shows only "Generated" until project 4.
    - The target. It shows only "Native (window)" until project 2.
    - Viewport presets, which resize the window.
    - Reset state.
    - Restart the host.
- **Components that need captured props.** When a props value can't be generated, the lens reads "Preview: needs
  captured props". Clicking it says which field and why, for example "Engine: an interface".

### The language server

A new feature, `src/Rfs.Server/Features/Preview.fs`, with a wire file `src/Rfs.Server/PreviewProtocol.fs` that the
extension's core links, as it links `GraphProtocol.fs`. It works whether `FSharp.ranvierAnalysis` is on or off. It
does work only when asked, on the file's check results.

**Finding components**

- **Built components.** A module-level `let` whose value, or whose function's result, has type
  `Ranvier.View.Template.Component<'props>`. The call that builds it must resolve to
  `Ranvier.View.Dsl.Builders.Component.template`, `.ofMembers` or `.ofClass`, under any `let`s and sequentials in the
  body. The member keys are those `src/Rfs.Reactive/ViewModel.fs:208-223` already uses. The `Ranvier.View.Sugar.Builders`
  spellings are excluded.
- **Component types.** A type that fits the `ofMembers` shape or the `ofClass` shape. It is found from its members, with
  no call needed.
- **Excluded.** Generic declarations whose type parameters are still open are listed with the reason "generic", and
  are not offered.
- **Keys.**
  - A module value's key is `Namespace.Module.name`, the name the host's `Reflect.componentsOf` gives it.
  - A type's key is its full name.
  - For a function, its parameters are generated by the same rules as props. Their knobs are under `arg:<name>`.

**Generating props**

- **The rules.** The value rules above apply recursively, by path. A record field's path is `parent.field`. A union
  case's fields are under `parent/Case/field`.
- **Recursive types.** The first case of a union whose fields don't recurse is used. An option starts as `None` and a
  list starts empty, so neither recurses.
- **Callbacks.**
  - A unit-returning callback logs its path and its arguments as text.
  - **My call:** a callback that returns a value also logs, and returns the generated zero value of its result type.
- **Signals.** A `Signal<'T>` becomes a knob signal. **My call:** an `Editable<'T>` is created over a knob signal.
  Another reactive node type that Ranvier can build from a signal is built over one. Any other type is unbuildable.
- **Unbuildable values.** These are interfaces, abstract classes, classes, delegates, handles and open type
  parameters. The component is listed as needing captured props, with each such path and its reason.
- **Controls.** These kinds get controls: `int`, `float`, `decimal`, `string`, `bool`, `char`, enums, unions, options
  and lists. Any other knob value is shown read-only as `%A` text.
- **Accessibility.**
  - The generated file names public types and values directly.
  - **My call: private and internal components are previewable.** For those, the generated file reaches the
    component value and builds the props through reflection: `BindingFlags.NonPublic`, as `Reflect.componentsOf`
    does, and `FSharpValue.MakeRecord` and `MakeUnion` with private representation allowed.
  - The builder chooses the exact mechanism and must test it under FSI.

**Commands**

| Command | Argument | Answer |
|---|---|---|
| `ranvier.preview.list` | `{ uri; scope: "file" \| "project" }` | each component: key, label, shape, range, props type name, whether props can be generated, and the paths that can't with their reasons |
| `ranvier.preview.generate` | `{ uri; key; stylesheets: string[] }` | the generated file's text and a hash of it, or the reason it can't be generated; `stylesheets` are the setting's F# names, and each one that doesn't resolve comes back with its reason |

**My call:** the server returns text and does not write files. The extension owns the preview folder, and the server
stays free of preview state.

### The generated folder

The root is `<workspace root>/.ionide/ranvier/preview/`, beside the analysis cache. It holds:

- `.gitignore`, holding `*`, written when the folder is made.
- `<project name>-<8 hex of the SHA-256 of the project file's full path>/`, one folder per previewed project, holding:
  - **Isolation files.** An empty `Directory.Build.props` and `Directory.Build.targets`, and a
    `Directory.Packages.props` that sets `ManagePackageVersionsCentrally` to false. MSBuild stops its upward search at
    these, so the user's repo-level props don't reach the harness. Those props still apply to the user's project
    itself.
  - **`Preview.Host.fsproj`.** An exe for the user project's .NET target framework. It has a `ProjectReference` to
    the user's project, and package references to `Ranvier.View.WebCore.Hmr` and `Ranvier.View.Preview`.
  - **`Program.fs`.** `[<EntryPoint>] let main argv = Ranvier.View.WebCore.Hmr.Dev.Preview argv`.
  - **`props/<key>.fs`.** One generated file per previewed component.

**The host package version (my call).**

- If the user's project already references `Ranvier.View.WebCore.Hmr`, the harness uses the same version.
- Otherwise it uses the newest Hmr release built against the project's resolved Ranvier.View.
- `ranvier.preview.hostVersion` overrides both. The builder chooses how the extension learns the pairing: a table
  shipped with it, or NuGet's metadata.

**Not locking the user's build.** The harness copies the user's assembly into its own output folder, as a
`ProjectReference` does by default. It also copies the rest of that project's output folder (see Styles below). The
host loads everything from there, so the user's `bin/` stays writable.

**A generated props file** (a sketch; the builder settles the names):

```fsharp
// Generated by Ranvier for F# from MyApp.Widgets.CounterProps. Rewritten when that type changes.
module RanvierPreview.MyApp_Widgets_counter

open Ranvier.View.Preview

let preview =
    Preview.create "MyApp.Widgets.counter" (fun p ->
        let props: MyApp.Widgets.CounterProps =
            { Count = p.Signal("count", Knob.int, 0)
              Label = p.Value("label", Knob.string, "")
              Mode = p.Value("mode", Knob.cases [ "Compact", MyApp.Widgets.Compact; "Full", MyApp.Widgets.Full ], MyApp.Widgets.Compact)
              Limit = p.Value("limit", Knob.option Knob.int, None)
              OnIncrement = fun () -> p.Log("onIncrement", [||]) }

        Preview.render MyApp.Widgets.counter props)
```

- `p.Signal` creates the signal once, in the preview's root owner, outside the mount. A remount or a hot reload
  keeps it.
- `p.Value` reads the knob's current value. Changing it re-runs the function and remounts.
- For a component type, the last line is `Preview.render (Component.ofMembers<MyApp.Widgets.Counter, MyApp.Widgets.CounterProps> ()) props`.

### `Ranvier.View.Preview` (new package, in Ranvier.View)

- **Targets.** Dual-target: .NET, plus Fable sources in the package, as Ranvier.Persistence ships them. It depends on
  `Ranvier` and `Ranvier.View` only: no WebCore and no Dom.
- **Contents.**
  - `Preview.create`, the `PreviewContext` (`Signal`, `Value`, `Log`), `Knob` kinds and `Preview.render`.
  - A knob registry that a host reads and writes by path.
  - A log sink that a host drains.
  - The protocol's message types and framing.
- **No rendering.** It does not render. A host mounts what `Preview.render` returns.

### `Ranvier.View.WebCore.Hmr`: preview mode

A new public entry, `Dev.Preview argv`, beside `Dev.Run` and `Dev.RunWith`. It reuses `DevHost` and adds these.

1. **A named project.**
   - `-project <fsproj>` names the project to reload. Today the project is found above the file that called
     `Dev.Run` (`Delivery.loadProject callerFile`, `Delivery.fs:60`), which here would be the harness.
   - Sources and references come from that project, and stamps come from its assembly.
   - The project may be a library.
2. **Props files.**
   - `-props <dir>`. Each file in the directory is evaluated in FSI after the project's baseline.
   - Each one is delivered as if it came after the project's last file. It is evaluated again when it changes, and
     after any applied reload. That way it never holds a stale `Component.ofMembers<T, P> ()` over a type the reload
     replaced.
3. **The root.**
   - The mounted root is what the open props file's `preview` renders.
   - `open` switches to another component without a restart.
   - Plain-knob changes remount through `fine`'s bridge, which re-runs setup and copies the component's own signal
     values by field name.
4. **Keeping state in the common layouts** (decision 5).
   - **New props on a bridge.** `fine`'s bridge re-runs setup with the instance's original props (`Fine.fs:500`).
     The preview gives it the props that the re-evaluated generated file built instead. That covers a props type
     redefined by the reload, and a plain-knob change.
   - **Transplant from classes.** `Transplant.copyInto` also copies signal-typed fields and properties, by name,
     between two class instances. Today it copies only between two records (`Transplant.fs:58-62`). This serves
     `ofClass` types, and `ofMembers` types that are classes.
   - **Restarts only for files the preview reaches.** Today, a type edit that later files depend on forces a restart
     (`Dev.fs:660-676`). In preview mode, the reached files are evaluated again in order. A reached file is one the
     component's file or the generated file depends on, directly or not. The other files are left stale, since
     nothing in the preview runs them. The builder confirms the reached set from the checker's dependency walk
     (`Delivery.fs:595-674`).
   - **Not kept in project 1.** Components in files that start with `namespace` (`Delivery.fs:368` parses only a
     single named module), and functions that return components, which `Reflect.componentsOf` can't name. These
     remount with the component's own state reset, and the panel says why. Project 1b covers them.
5. **The pipe.** The pipe server, the protocol above, the knob registry and the log.
   - The gate's failures go out as `status failed` with their diagnostics.
   - When `fine` decides on a restart, the host sends `restarting` and exits with a distinct code.
6. **The window.**
   - A visible SDL window, titled `Preview · <label>`, sized by `resize`. Project 2 replaces it.
   - **My call:** the window keeps the last good render while a compile is failing.
7. **Styles.**
   - **Extracted CSS.**
     - If the project references `Ranvier.Css.Bindings`, the host runs `ranvier-css-compile` on the project at start.
     - It runs it again after each applied reload of a file holding a `styles { }` application, and replaces the
       extracted CSS in the preview document.
     - This is what AstroShowcase does today (`AstroShowcase/Styles.fs:557-620`).
     - The extractor must come from the project's own Ranvier.Css release
       (`Ranvier.Css/docs/content/view/css-build.md`). The host uses the project's tool manifest when there is one,
       and the global tool otherwise.
   - **Named stylesheets** (decision 6). `ranvier.preview.stylesheets` lists entries, applied in order before the
     extracted CSS. Each entry is either:
     - a CSS file, relative to the workspace; or
     - the full name of an F# value of type `string`, or a function of type `unit -> string`, that gives CSS text,
       such as `AstroShowcase.Styles.sheet`.
   - **How named stylesheets are evaluated.**
     - The generated file calls each named stylesheet, through reflection when it is not public, as for components.
     - So the host evaluates them again after every applied reload, and an edit to one shows.
     - A name that doesn't resolve, or that throws, is shown in the panel's status, and the preview goes on without
       it.
   - **A known trap.** A named function that reads a file beside the app's assembly, as `AstroShowcase.Styles.sheet`
     reads `app.css`, runs from the harness's output folder.
     - A `ProjectReference` copies assemblies and declared content, but not a file a target writes after the build,
       such as AstroShowcase's `ExtractCss`.
     - So after the user project builds, the harness copies that project's whole output folder into its own, without
       overwriting the harness's own files.

### The extension

- **The host manager.**
  - It writes the harness folder and the props file.
  - It runs `dotnet build` on the harness, with the output in the Ranvier output channel and the progress in the panel.
  - It starts `dotnet <harness>.dll -project … -props … -pipe …` and connects.
  - It runs one host per project. A preview of another component in the same project sends `open`, without a restart.
  - Closing the panel sends `close`, and kills the host after 2 seconds.
  - On exit with the restart code, it rebuilds, restarts and sends `restore`.
  - On any other exit, the panel shows the host's last output and offers a restart.
- **Regeneration.**
  - While a preview is open, each save of an F# file in its project asks `ranvier.preview.generate` again.
  - The file is written only when the text changed. The host's watcher picks the change up.
- **Knob values** are kept in the extension, per component key, in memory. They survive a host restart, but not
  project 3's restarts.
- **The panel** is a Ranvier.View.Dom component in the webview project, built into a second bundle,
  `dist/preview.js`.
- **Settings.**

  | Setting | Default | |
  |---|---|---|
  | `ranvier.preview.codeLens` | `true` | The "Preview" lens. |
  | `ranvier.preview.target` | `native` | `native`. `browser` is added by project 5. |
  | `ranvier.preview.hostVersion` | `""` | Overrides the Hmr version the harness uses. |
  | `ranvier.preview.stylesheets` | `[]` | Stylesheets for every preview: CSS files relative to the workspace, or full names of F# values or `unit -> string` functions that give CSS text. |
  | `ranvier.preview.logLimit` | `500` | Log entries kept. |

### Errors

- **A compile error** in the user's code: `status failed` with diagnostics. The last good render stays, and the next
  save is tried again (`fine`'s gate).
- **An error in the generated file.** It means the props type changed between generation and evaluation. The
  extension regenerates once. If the error stays, the panel shows it as a generator bug, with the file's path.
- **A runtime fault** in setup or mount: `fault`. The panel shows it, and the window shows nothing for that mount.
- **A failed harness build**: the panel shows the build's errors. The host is not started.
- **The pipe closes** without `restarting`: the panel says the host stopped, and offers a restart.

### Testing

- **The server.** Expecto tests in `tests/Rfs.Server.Tests`:
  - Discovery on fixtures for each shape, the function case, the exclusions (`Ranvier.View.Sugar`,
    `Template.Component.define`) and generic declarations.
  - Generation golden files for each value rule, and for the reasons a value can't be generated.
  - Every golden file type-checks against its fixture.
- **`Ranvier.View.Preview`.** Unit tests for the knob registry, the log and the framing, on .NET and under Fable.
- **The preview mode.** Tests beside `tests/Ranvier.View.WebCore.Hmr.Tests`, using the hidden window and its scenario
  files. They cover a library fixture:
  - a knob `set` changes the rendered text;
  - a template edit keeps a counter's value for each of these:
    - a `Component.template` value;
    - an `ofMembers` record type;
    - an `ofClass` type;
    - a props type in the component's own file;
  - a type edit that a later, unreached file depends on applies without a restart;
  - a component in a `namespace` file remounts and reports "state reset";
  - a props-type edit plus regeneration remounts;
  - a compile error keeps the last render;
  - a style edit changes a computed style;
  - an edit to a named stylesheet function changes a computed style.
- **The extension.** The existing harnesses: the host against a stand-in `vscode` module, and the panel in jsdom.
- **End to end.** One manual run in VS Code on a small component in a scratch copy of a real project.

### Done

On a fixture project:

- the lens shows on exactly the DSL components;
- "Preview" opens the panel and the window;
- the controls change the component, and the callbacks log;
- a template save updates the window with the knob values and the component's own state kept;
- this holds for `Component.template` values, for `ofMembers` and `ofClass` types, and with the props type in the
  component's own file;
- a component in a `namespace` file says in the panel that its state was reset;
- a style edit shows, and so does an edit to a named stylesheet;
- a compile error shows in the panel while the window keeps its last render;
- a props-type change regenerates and remounts.

Report each timing with its label: what was run and what was timed. `fine` alone takes about 80 to 130 ms per
template edit (from documentation: `Ranvier.View/src/Ranvier.View.WebCore.Hmr/README.md:42`). The pipe and the
extension add to that.

## Project 2 in outline: frames in the panel

- **A windowless dev host.** `DevHost` depends on `Window` throughout today: `Step`, `Title`, `Close` and `Host`.
  `-hidden` is still an SDL window. Put the surface behind an abstraction, with an SDL window or a bare `WebCoreHost`
  behind it. `WebCoreHost` runs without a window already (`Ranvier.View/src/Ranvier.View.WebCore/Host.fs:374`).
- **Frames.**
  - After a full paint, the host paints `DirtyRect` with `PaintDirty` (`Host.fs:979, 995`) at the panel's device
    scale (`SetDeviceScale`).
  - Each rect is sent as a binary message over the pipe.
  - The extension posts it to the webview as an `ArrayBuffer`, and the webview draws it on a canvas.
  - Only the latest rect union is kept while the webview is behind.
- **Input.** Canvas pointer, wheel and key events go to `Mouse`, `Wheel`, `Key` and `Type`. Focus goes to
  `rv_host_set_focused`. Resizes resize the host.
- **Threading.** Every WebCore host and SDL window in a process shares one native thread
  (`Ranvier.View/src/Ranvier.View.WebCore/Host.fs:15-45`), and every `rv_host_*` call must run on it.
- **Open for its design.**
  - Copy count and bandwidth. As general knowledge, not measured: a full 1600×1200 RGBA frame is about 7.7 MB.
  - A direct WebSocket from the host to the webview, which would skip the extension host.
  - Cursor shapes, IME and the clipboard.

## Project 3 in outline: state across restarts

- **What is kept.**
  - Knob values, under `preview/<component key>/<path>`.
  - On native, the component's own signal values, by instance path and field name, read the way `Transplant.fs`
    copies them.
- **The store.** A new LRU `IStateStore` in Ranvier.Persistence, with memory in front of disk and limits on entries
  and bytes. It implements `LoadMany`, `SaveMany`, `DeleteMany` and `Clear`
  (`Ranvier.Persistence/src/Ranvier.Persistence/Types.fs:18-26`). It lives under `.ionide/ranvier/preview/state/`.
- **The journal.**
  - Knob signals are registered with `Journal.key` and a codec, so their writes replay.
  - The component's own unkeyed writes are `NonReplayable`, and are restored from the snapshot instead.
  - A `PersistSession` serves one graph (`Persist.fs:454-458`). The design must say which graph owns the preview's
    session across remounts.
- **Open for its design.**
  - Codecs for arbitrary `'T`.
  - How often to snapshot.
  - Keys that include a hash of the props type, so a changed type starts fresh.
  - What the browser target stores, since `FileStateStore` is .NET only.

## Project 4 in outline: capture

- **Attaching.**
  - Under `dotnet run -- dev`, the app's dev host opens the same pipe protocol.
  - It writes a discovery file to a per-user folder: `<temp>/ranvier-dev-hosts/<pid>.json`, holding the pid, the
    project path and the pipe name.
  - **Ranvier: Attach to a Running App** lists those hosts.
- **Picking.**
  - "Pick an instance" puts the app window in inspect mode. Hovering outlines the instance under the pointer.
  - A click resolves the node to its instance through Ranvier.View.Dom's probes (`Inspect.enclosingInstanceOf`, now
    `internal`), then to its definition, then to its key through `Reflect.componentsOf`, then to its props through
    `fine`'s live instance (`Fine.Instance.Props`, `Fine.fs:17-27`).
  - An instance is remembered as its component key and its `InstancePath`, so it is found again after a reload.
- **The lens.** It reads "Preview a live instance (n)" on a declaration with live instances in an attached app.
- **Previewing.**
  - A second, windowless `WebCoreHost` in the app's process mounts the same definition with the same props object.
    It streams as in project 2.
  - Signals inside captured props are shared with the app, so a change in the preview shows in the app too.
  - Signals in the props get controls. Other values show their type name.
- **Open for its design.**
  - Instances with unit props, which `fine` does not track (`Fine.fs:354`).
  - Sharing the app's one native thread.
  - The app closing during a preview.
  - Making `Inspect` reachable from Hmr.

## Project 5 in outline: browser

- **A generated entry project.** It lives under `.ionide/ranvier/preview/<project>/web/`, uses `Fickl.Sdk` and
  references the user's project. It is compiled with `fickl --watch`, which builds Debug. Debug emits `typeIdSymbol`,
  so equality survives a re-evaluated module.
- **Fickl today.**
  - One JS module per F# file.
  - `--watch` rewrites only the changed files.
  - `--runWatch` runs a command after each compile.
  - It emits no `import.meta.hot`.
- **A Vite plugin**, in Ranvier.View.
  - It reads each cycle's changed modules and sends one custom HMR event.
  - The browser host re-imports the changed modules under new URLs and rebuilds the component.
  - It remounts, keeping the knob signals (they are owned outside the mount) and copying the component's own signals
    by property name.
  - It replaces the shared `examples/page-build.mjs` way of working, which is a full rebuild and a full reload.
- **The webview** shows the Vite page in an iframe, through `asExternalUri`. On a full reload, state comes from
  project 3's snapshot.
- **Open for its design.**
  - Fickl's per-save compile time, which has not been measured.
  - Whether Fickl should emit `import.meta.hot` stubs.
  - The CSS extraction per save.
  - Reflection for private components under Fable.

## Constraints found in the code

- **The dev host reloads one project**, the one above the caller's file (`Delivery.fs:60`).
  - It runs in the app's process and has no channel to anything outside: stdout and the window title only.
  - `DevHost` is `internal`.
  - Its flags are its only options (`Dev.fs:82-158`).
- **Components have no names at runtime** (`Ranvier.View/src/Ranvier.View/Template.fs:475-492`). The host names
  module values by reflection.
- **Ranvier.Css styles are static CSS** extracted by a tool from typed trees. At runtime it inserts no rules, and the
  tool must match the app's Ranvier.Css release.
- **Nothing in Ranvier.View.Dom keeps state across a remount.** `Transplant.fs` copies signals with .NET reflection,
  which does not run under Fable.
- **Generated code in another assembly can't name** private or internal declarations.
- **The extension's conventions.**
  - F# compiled with Fickl, with Xantham bindings.
  - Ranvier.View.Dom webviews.
  - Server calls go through Ionide with `workspace/executeCommand`.
  - Wire files hold only anonymous records of primitives.

## Calls I made

These are mine, not yours. Each is marked "My call" where it appears.

- A value-returning callback logs and returns a zero value.
- An `Editable<'T>` and other buildable node types in props are built over a knob signal.
- Private and internal components are previewable, through reflection in the generated file.
- The server returns generated text, and the extension writes the files.
- The harness's Hmr version rule.
- The window keeps the last good render while a compile fails.
- A plain-field knob remounts, and `fine`'s bridge keeps the component's own state.
- Named stylesheets are applied before the extracted CSS, and a failing one is skipped with a note.
- The pipe transport and the length-prefixed framing.
- Protocol versions (`major.minor`, accept the same major) and a checked copy of the protocol file in the extension.
- One host per project, and `open` to switch components.
- Captured props share their signals with the app (project 4).
- The specs folder: `docs/specs/`, where this repository keeps its designs.

## Left to the builder

- The names in `Ranvier.View.Preview` and the exact message fields.
- The reflection mechanism for non-public components, provided it is tested under FSI.
- How the extension learns the Hmr and Ranvier.View pairing.
- Control widgets and layout details within the sketch.
- Whether to reuse `Rfs.Reactive`'s walker for discovery. It must still work with the analysis off.
