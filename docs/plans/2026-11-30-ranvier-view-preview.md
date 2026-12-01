# Live preview of Ranvier.View components, project 1: implementation plan

## Core and view state

The design spec's section of the same name lists the core primitives this plan uses and the view-owned state.

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** a "Preview" lens on each Ranvier.View DSL component opens a panel with live controls and a callback log,
and renders the component in a native window. A save hot-reloads the component with its knob values and its own
state kept, and style edits show.

**Architecture:**
- **Part A, Ranvier.View.**
  - A new dual-target package, `Ranvier.View.Preview`, holds the API that generated props files call, the knob
    session a host drives, and the pipe protocol.
  - `Ranvier.View.WebCore.Hmr` gains `Dev.Preview argv`. That mode reloads a named project, evaluates generated
    props files after its last file, keeps state in the common layouts, and talks to the extension over a named pipe.
- **Part B, the server.** Two `workspace/executeCommand` commands find previewable components and generate the props
  file's text.
- **Part C, the extension.** It adds a lens and commands. It writes a harness project under
  `.ionide/ranvier/preview/`, builds and runs it, and draws the panel.
- **Order.** Part A is released before Part C uses it.

**Tech stack:** F# 10, Expecto, FCS fork (`FickleFcsDir`), FSI (`FsiEvaluationSession`), Fickl 0.13.0, esbuild,
Node `net` and `child_process`, `System.IO.Pipes`.

**Spec:** `docs/specs/2026-11-30-ranvier-view-preview-design.md`. Read its "Project 1" section and "Calls I made"
before any task.

## Global Constraints

- **Where.**
  - Part A runs in a worktree of the Ranvier.View clone beside this repository, on branch `feat/view-preview`.
  - Parts B and C run in this repository, on branch `feat/view-preview`.
  - Merging, release PRs, tags and publishing are coordinator steps.
- **Production erasure.** Nothing is added to a user's project. Generated files live only under
  `<workspace root>/.ionide/ranvier/preview/`, and that folder gets a `.gitignore` holding `*`.
- **Previewable.**
  - **Built components.** A value whose type is `Ranvier.View.Template.Component<'props>`, built by
    `Ranvier.View.Dsl.Builders.Component.template`, `.ofMembers` or `.ofClass`. A function whose result is such a
    value also counts.
  - **The `ofMembers` shape.** A type with static `Create: Ranvier.View.Representation.Setup * 'props -> ^T` and
    static `View: Ranvier.View.Template.TemplateView<^T>`.
  - **The `ofClass` shape.** A type with a constructor `(Setup, 'props)` and that static `View`.
  - **Never previewable.** Anything built by `Ranvier.View.Sugar.Builders.*` or `Template.Component.define`.
- **Keys.**
  - A module value's key is `Namespace.Module.name`, as `Reflect.componentsOf` gives it.
  - A type's key is its full name.
  - The generated file is `<key>.fs`, and its module is `RanvierPreview.<key with '.' replaced by '_'>`.
- **Knob paths.**
  - A record field's path is `parent.field`.
  - A union case's fields are under `parent/Case/field`.
  - A function argument's path is `arg:<name>`.
  - The root's fields have no prefix.
- **The pipe protocol.**
  - Version: major 1, minor 0.
  - Each frame is a 4-byte little-endian payload length, then 1 byte of kind (0 for UTF-8 JSON, 1 for binary), then
    the payload. The largest payload is 64 MiB.
  - JSON messages carry `t`.
  - Knob values travel as JSON text in a string field.
- **The pipe.**
  - The name is `ranvier-preview-<16 lowercase hex>`, created with `PipeOptions.CurrentUserOnly`.
  - On Windows, Node connects to `\\.\pipe\<name>`.
  - On Unix, Node connects to `<Path.GetTempPath()>CoreFxPipe_<name>`. That path is general knowledge: Task C3
    checks it.
- **Host exit codes.** 0 when it closes, and 3 when it needs a restart.
- **The harness folder.** `<project file name without extension>-<first 8 hex of SHA-256(UTF-8 of the project
  file's full path as the server gives it)>`.
- **Settings and defaults.**
  - `ranvier.preview.codeLens` = `true`.
  - `ranvier.preview.target` = `"native"`, and the only accepted value is `native`.
  - `ranvier.preview.hostVersion` = `""`.
  - `ranvier.preview.stylesheets` = `[]`.
  - `ranvier.preview.logLimit` = `500`, clamped to 50..5000.
- **Commits.** Conventional Commit scopes use `[a-z0-9._/-]` only. Keep user home paths and email out of committed
  text.
- **Figures.** Every figure in a commit or report is labelled measured here, from documentation, or general knowledge.
- **Ranvier.View rules.**
  - Never hand-edit `<Version>`, which ShipIt owns.
  - A new package needs its `CHANGELOG.md` front matter, its entry in `build.fsx` `Spec.sources`, and its entry in
    `Ranvier.View.slnx`.
- **ranvier-fsharp tests.** Run the Expecto suites unfiltered in Release with `-p:FickleFcsDir=...`, as `AGENTS.md`
  says.

## Review Focus

1. **A project path with spaces or non-ASCII characters.** The harness's `ProjectReference`, the host's argv and the
   folder hash all work. The test is in Task C2, plus an argv case in Task C3.
2. **Two VS Code windows previewing one project.**
   - The second window's harness build fails on locked files.
   - Expected: the panel says "a preview of this project is running in another window" and does not loop on
     restarts.
   - The test is in Task C3.
3. **A generated file that is ahead of the sources.**
   - The props type file is saved, and the regenerated file arrives before the source reload is applied.
   - Expected: the host waits, and evaluates the generated file again after the next applied reload. Status reads
     "waiting for the project to reload", not failed.
   - The test is in Task A7.
4. **A restored knob whose type changed.**
   - A path held an `int` and now holds a `string`.
   - Expected: the decode fails, the knob takes its generated starting value, and nothing throws.
   - The tests are in Task A2 (`Set` and `Restore` reject it) and Task C3 (the restore after a restart goes on).
5. **Rapid saves.** Several saves within a second write the generated file once per distinct text, and the last text
   wins. The test is in Task C4.

---

# Part A: Ranvier.View

All paths in Part A are relative to the Ranvier.View worktree.

### Task A1: `Ranvier.View.Preview` package with the protocol and framing

**Files:**
- Create: `src/Ranvier.View.Preview/Ranvier.View.Preview.fsproj`, `Protocol.fs`, `CHANGELOG.md`, `README.md`
- Modify: `Ranvier.View.slnx` (`/src/` and `/tests/`), `build.fsx` `Spec.sources` (after `Ranvier.View`)
- Test: `tests/Ranvier.View.Preview.Tests/` (Expecto: `ProtocolTests.fs`, `Main.fs`, `.fsproj`), and
  `fable/Ranvier.View.Preview.Tests/` (run with `node --test`, following `fable/Ranvier.View.Anime.Tests`)

**Interfaces:**
- Produces `module Ranvier.View.Preview.Protocol` in `Protocol.fs`.
  - **No dependencies beyond FSharp.Core.** The extension compiles a copy, so the file must compile alone.
  - **Versions.** `[<Literal>] Major = 1`, `[<Literal>] Minor = 0`, and `version: string = "1.0"`.
  - **Message types.** Anonymous records, as in the spec's message tables:
    - `Hello = {| t; protocol: string; pid: int; project: string; ranvierView: string |}`
    - `Status = {| t; state: string; ms: float; diagnostics: string[]; detail: string |}`
    - `KnobInfo = {| path; label; kind; item; choices: string[]; value: string; readOnly: bool; signal: bool |}`
    - `Knobs = {| t; key: string; items: KnobInfo[]; stylesheets: string[] |}`
    - `Knob = {| t; path; value |}`
    - `Log = {| t; path; args: string[]; at: float |}`
    - `Fault = {| t; message |}`
    - `Open = {| t; key; file |}`
    - `Set = {| t; path; value |}`
    - `Restore = {| t; key; values: {| path: string; value: string |}[] |}`
    - `Reset = {| t |}`
    - `Resize = {| t; width: int; height: int; scale: float |}`
    - `Front = {| t |}`, which raises the native window
    - `Close = {| t |}`
  - **Field values.**
    - `kind` is `int|float|decimal|string|bool|char|choice|option|list|readonly`.
    - `item` is the element kind of an `option` or a `list`, and null otherwise.
    - `state` is `building|ready|applying|applied|failed|waiting|restarting`.
  - **Framing.**
    - `type Frame = Json of string | Binary of byte[]`
    - `Frame.encode: Frame -> byte[]`
    - `type FrameReader() = member Push: chunk: byte[] * offset: int * count: int -> Frame list`. It raises
      `InvalidDataException` (Fable: `failwith`) on a payload over 64 MiB or an unknown kind.
- **The project file.**
  - Shaped like `src/Fable.Ranvier.View.Anime/Fable.Ranvier.View.Anime.fsproj`: `net10.0;net8.0`, PackageId
    `Ranvier.View.Preview`, `.Traced` when `RanvierTrace`, and a `ProjectReference` to `../Ranvier.View`.
  - `InternalsVisibleTo` for `Ranvier.View.Preview.Tests` and `Ranvier.View.WebCore.Hmr`.
- **The `CHANGELOG.md` front matter.**
  - `last_commit_released` is empty.
  - `include: [../../Directory.Build.props]`.
  - `depends_on: [../Ranvier.View/]`.
  - The `<Version>` updater regex, as in `src/Ranvier.View.Anime/CHANGELOG.md`.
  - `pre_release: alpha`.

- [ ] **Step 1: Write the failing tests.** `ProtocolTests.tests`:
  - each `Frame` round-trips through `encode`, then `Push`;
  - three frames split at every byte boundary into two chunks come out whole and in order;
  - a header announcing 64 MiB + 1 raises;
  - kind 7 raises;
  - a JSON text with non-ASCII characters (`"é→"`) round-trips;
  - `System.Text.Json` serialises `Set` as `{"t":"set","path":"count","value":"3"}` and deserialises it back.

  The Fable test runs the frame tests only.
- [ ] **Step 2: Run them and see them fail.** `dotnet test tests/Ranvier.View.Preview.Tests` does not compile:
  `Protocol` is not defined.
- [ ] **Step 3: Implement** the project file, `Protocol.fs`, the `CHANGELOG.md` and a `README.md` that says what the
  package is for and that applications never reference it.
- [ ] **Step 4: Run them and see them pass.** `dotnet test tests/Ranvier.View.Preview.Tests` passes, and so does
  `npm test` in `fable/Ranvier.View.Preview.Tests`. Check that `dotnet fsi build.fsx -- pack` (the form `build.fsx`
  documents) packs `Ranvier.View.Preview` and `Ranvier.View.Preview.Traced`, with `fable/Protocol.fs` inside.
- [ ] **Step 5: Commit** with `feat(preview): the Ranvier.View.Preview package and its pipe protocol`.

### Task A2: Knobs, the preview context and the session

**Files:**
- Create: `src/Ranvier.View.Preview/Knob.fs`, `Preview.fs`, `Session.fs` (after `Protocol.fs`)
- Test: `tests/Ranvier.View.Preview.Tests/SessionTests.fs`, plus the same cases in the Fable test

**Interfaces:**
- Consumes `Ranvier.JournalCodec<'T>` (`{ Name; Version; Encode: 'T -> string; Decode: string -> Result<'T,string> }`).
- Produces `Knob.fs`:
  - `type Knob<'T> = { Kind: string; Item: string; Choices: string[]; Codec: JournalCodec<'T> }`.
  - `module Knob`:
    - `int`, `float`, `decimal`, `string`, `bool` and `char`;
    - `cases: string[] -> Knob<string>`;
    - `option: Knob<'T> -> Knob<'T option>`;
    - `list: Knob<'T> -> Knob<'T list>`;
    - `array: Knob<'T> -> Knob<'T[]>`;
    - `readOnly<'T> : unit -> Knob<'T>`. Its encode is `sprintf "%A"`, and its decode always fails.
  - **Codec text is JSON:** `3`, `"a"`, `true`, `null` for `None`, `[1,2]`.
- Produces `Preview.fs`:
  - `type PreviewView = { Definition: Ranvier.View.Template.TemplateComponent; Props: obj }`.
  - `type PreviewContext`, an abstract class with these members:
    - `Signal<'T>: path: string * knob: Knob<'T> * initial: 'T -> Ranvier.Signal<'T>`
    - `Value<'T>: path: string * knob: Knob<'T> * initial: 'T -> 'T`
    - `Log: path: string * args: obj[] -> unit`
    - `Stylesheet: name: string * css: (unit -> string) -> unit`
  - `type Preview = { Key: string; Build: PreviewContext -> PreviewView }`.
  - `module Preview`:
    - `create: key: string -> build: (PreviewContext -> PreviewView) -> Preview`;
    - `render: Component<'props> -> 'props -> PreviewView`;
    - `renderUntyped: TemplateComponent -> obj -> PreviewView`.
- Produces `Session.fs`, `type PreviewSession(graph: Ranvier.Graph)`, with these members:
  - `Run: Preview -> PreviewView`. It runs `Build` under the session's root owner.
    - A `Signal` path is created once, and a later `Run` returns the same signal.
    - A path whose `'T` changed is created again from `initial`.
  - `Knobs: Protocol.KnobInfo[]`, in first-registration order.
  - `Set: path: string * value: string -> SetResult`, where
    `SetResult = Written | Rebuild | Rejected of reason: string`.
    - A signal knob is written in a batch.
    - A value knob is stored, and the caller must `Run` again and remount.
  - `Restore: (string * string)[] -> unit`. It applies each pair as `Set` does, and skips rejected ones.
  - `Reset: unit -> unit`. It drops every knob and its value.
  - `DrainLog: unit -> Protocol.Log[]`.
  - `KnobChanged: IEvent<string * string>`. It fires when code other than `Set` writes a knob signal.
  - `Stylesheets: (string * (unit -> string))[]`.
  - `Key: string`.

- [ ] **Step 1: Write the failing tests.** `SessionTests.tests`, on a `new Graph()`:
  - Two `Run`s of a preview whose build calls `p.Signal("count", Knob.int, 0)` give the same signal.
  - `Set("count","5")` is `Written`, and the signal reads 5.
  - `Set("label","\"x\"")` on a `Value` knob is `Rebuild`, and the next `Run` sees `"x"`.
  - `Set("count","\"x\"")` is `Rejected`.
  - `Restore [| "count","\"x\""; "label","\"y\"" |]` keeps `count` at its initial value and applies `label`
    (Review Focus 4).
  - A build that switches `count` from `Knob.int` to `Knob.string` gets a new signal holding the new initial value.
  - `Log("onIncrement", [| box 1 |])` drains as one entry with `args = [| "1" |]`.
  - Writing the signal directly fires `KnobChanged ("count","7")`. `Set` does not fire it.
  - The codecs round-trip `Some 3`, `None`, `[1;2]` and `"é"`.
- [ ] **Step 2: Run them and see them fail.**
- [ ] **Step 3: Implement** `Knob.fs`, `Preview.fs` and `Session.fs`.
- [ ] **Step 4: Run them and see them pass,** on .NET and under Fable.
- [ ] **Step 5: Commit** with `feat(preview): knobs, the preview context and the session a host drives`.

### Task A3: Reflection helpers for non-public components

**Files:**
- Create: `src/Ranvier.View.Preview/Reflected.fs` (.NET only: `#if !FABLE_COMPILER`)
- Test: `tests/Ranvier.View.Preview.Tests/ReflectedTests.fs`, with private fixture types inside the test assembly

**Interfaces:**
- Produces `module Ranvier.View.Preview.Reflected`:
  - `mutable resolver: string -> System.Type`. By default it scans the loaded assemblies, newest first, for a type
    whose normalised full name matches. Normalising strips the `FSI_nnnn.` prefix and the `__hmrN` suffix, and turns
    `+` into `.`. Hmr sets its own resolver in Task A6.
  - `value: typeName: string -> property: string -> obj`, a static property, public or not.
  - `call: typeName: string -> name: string -> args: obj[] -> obj`, a module function.
  - `record: typeName: string -> fields: obj[] -> obj`, through `FSharpValue.MakeRecord(..., true)`.
  - `union: typeName: string -> case: string -> fields: obj[] -> obj`, through `MakeUnion(..., true)`.
  - `signal: typeName: string -> initial: obj -> obj`, which calls `Api.createSignal` at that type.
  - `ofMembers: typeName: string -> TemplateComponent` and `ofClass: typeName: string -> TemplateComponent`. These
    build through `Template.Component.define`, with a setup that calls `Create` or the constructor by reflection and
    the static `View`.

- [ ] **Step 1: Write the failing tests.**
  - `value` reads a `let private` component.
  - `record` and `union` build a private record and a private union case, with their fields.
  - `ofMembers` on a private record type mounts through `Template.Component.render` and runs `Create` once.
  - The resolver prefers a type named `FSI_0002.M+T` over `M+T` when both are loaded. Use two `AssemblyBuilder`
    stand-ins, or test the normalising function directly.
- [ ] **Step 2: Run them and see them fail.**
- [ ] **Step 3: Implement** `Reflected.fs`.
- [ ] **Step 4: Run them and see them pass.**
- [ ] **Step 5: Commit** with `feat(preview): reach private components and props through reflection`.

### Task A4: Transplant copies out of class instances

**Files:**
- Modify: `src/Ranvier.View.WebCore.Hmr/Transplant.fs` (`copyInto`, line 56)
- Test: `tests/Ranvier.View.WebCore.Hmr.Tests/TransplantTests.fs` (new; register it in the `.fsproj` before `Main.fs`)

**Interfaces:**
- `copyInto` keeps its signature.
- When either instance is not a record, it copies by name:
  - instance fields and properties of a `Signal<_>` type, public or not;
  - including F#'s compiled backing fields of `let` bindings in a class.
- Records behave as today. A name present on only one side is skipped silently, as today. A value that fails to
  convert is added to `Outcome.Skipped`.

- [ ] **Step 1: Write the failing tests.**
  - Two instances of a class with `let count = Api.createSignal 0` and `member _.Count = count`: after `copyInto`,
    the fresh instance reads the old value, and `Outcome.Copied = 1`.
  - Record-to-record behaves as before.
  - A class whose field changed from `Signal<int>` to `Signal<string>` adds the field to `Skipped`.
- [ ] **Step 2: Run them and see them fail.** `dotnet test tests/Ranvier.View.WebCore.Hmr.Tests --filter Transplant`.
- [ ] **Step 3: Implement it.** Walk `GetFields(Instance ||| Public ||| NonPublic)` on both types. Pair fields by
  name, then pair properties by name.
- [ ] **Step 4: Run them and see them pass.**
- [ ] **Step 5: Commit** with `fix(hmr): carry signals across a reload out of class instances too`.

### Task A5: The bridge takes new props

**Files:**
- Modify: `src/Ranvier.View.WebCore.Hmr/Fine.fs`: `Instance.Props` becomes mutable. Change `Patch`, and add `Rebridge`.
- Test: `tests/Ranvier.View.WebCore.Hmr.Tests/FineTests.fs` (new)

**Interfaces:**
- `Engine.Patch(key: string, definition: TemplateComponent, typesChanged: bool, props: obj voption) : PatchResult`.
  - With `ValueSome p`, every live instance of `key` gets `Props <- p` before the bridge.
  - The bridge then runs when `typesChanged`, when setup changed, or when the props object differs by reference.
  - The old three-argument overload calls it with `ValueNone`.
- `Engine.Rebridge(key: string, props: obj) : PatchResult`. It bridges every live instance of `key` with new props
  and the current definition. It returns `Patched(0,0,0,0,n)`.

- [ ] **Step 1: Write the failing tests.** On a `new Graph()`, mount an instrumented `Component.template` whose setup
  creates `Count = Api.createSignal 0` in a record instance and reads `props.Start`:
  - Write `Count <- 4`, then `Rebridge(key, { Start = 10 })`. The new instance read `Start = 10` in setup, and
    `Count` is still 4.
  - Redefine the props type in a second FSI interaction, then `Patch(..., true, ValueSome newProps)`. No
    `InvalidCastException` is raised, and `Count` is kept. Use `FsiEvaluationSession` as `Delivery.FsiDelivery`
    does, or compile two record types in the test assembly and give the bridge the second.
- [ ] **Step 2: Run them and see them fail.**
- [ ] **Step 3: Implement it.**
- [ ] **Step 4: Run them, and every existing Hmr test, and see them pass.** Run `dotnet test
  tests/Ranvier.View.WebCore.Hmr.Tests` unfiltered.
- [ ] **Step 5: Commit** with `feat(hmr): a bridge can re-run setup with new props`.

### Task A6: Preview mode: a named project, props files and knobs

**Files:**
- Modify: `src/Ranvier.View.WebCore.Hmr/Delivery.fs`. Add `loadProjectFile (fsproj: string) : Project`. Today's
  `loadProject` calls it after finding the project file. A library's `Entry` is `""`.
- Modify: `src/Ranvier.View.WebCore.Hmr/Dev.fs`:
  - `DevHost` takes a mode: `App of root * propsOf * ownsProps * callerFile`, or `Preview of PreviewArgs`.
  - Add `Dev.Preview`.
- Create: `src/Ranvier.View.WebCore.Hmr/PreviewMode.fs` (before `Dev.fs`), holding argv parsing and the knob and
  props-file logic.
- Modify: `Ranvier.View.WebCore.Hmr.fsproj`: a `ProjectReference` to `../Ranvier.View.Preview`.
- Modify: `CHANGELOG.md` front matter: add `../Ranvier.View.Preview/` to `depends_on`.
- Test: create `tests/Ranvier.View.WebCore.Hmr.Tests/preview/`:
  - `lib/PreviewLib.fsproj`, a library with:
    - `Counter.fs`: a `module` file with a `Component.template` value whose props type is in that file;
    - `Members.fs`: an `ofMembers` record type;
    - `ClassComp.fs`: an `ofClass` class;
    - `Spaced.fs`: a `namespace` file with a module holding a component;
    - `Later.fs`: uses `Counter`'s props type;
  - `harness/PreviewHarness.fsproj`: an exe whose `Program.fs` is `Dev.Preview argv`, referencing `PreviewLib` and
    `Ranvier.View.Preview`;
  - `props/*.fs`: hand-written in the generated format of Task B2;
  - `PreviewTests.fs`, and scenarios under `scenarios/preview-*.json`.
- Modify: `tests/.../Host.fs`. Add `Host.runPreview (scenario: string) (key: string)`, which copies `preview/` to
  scratch and starts `PreviewHarness.dll -project <scratch>/lib/PreviewLib.fsproj -props <scratch>/props -open <key>
  -hidden -software -bench <scratch>/<scenario>.json`.

**Interfaces:**
- `static member Dev.Preview(argv: string array) : int`. The flags:
  - `-project <fsproj>` and `-props <dir>`, both required;
  - `-open <key>`;
  - `-pipe <name>`;
  - `-css`;
  - `-size <w>x<h>`, default `480x640`;
  - `-hidden`, `-software`, `-bench <json>` and `-nochecker`, as today.
- `Dev.RestartExitCode = 3`, a public literal.
- The props files:
  - Each `*.fs` in `-props` is evaluated with `FsiDelivery.Load` after the project's baseline. Its `Preview` value
    is found by reflection: a module-level property of type `Ranvier.View.Preview.Preview`, beside `componentsOf`.
  - The root comes from `PreviewSession.Run(preview)`. It is registered with `engine.Instrument` under the preview's
    `Key`, and mounted like `mountDefinition`.
  - `Reflected.resolver` is set to resolve through FSI's newest interaction.
- New bench ops:
  - `{ "op": "knob", "path": ..., "value": ... }` goes through the same code as the pipe's `set`.
  - `{ "op": "open", "key": ... }` switches the component.
- **Value-knob changes.** `Rebuild` re-runs `session.Run` and calls `engine.Rebridge(key, view.Props)`. This needs
  Task A5.

- [ ] **Step 1: Write the failing tests.** In `PreviewTests.fs`, each one runs a scenario and calls
  `expectAllPassed`:
  - `preview-knobs.json` opens `PreviewLib.Counter.counter`:
    - `expect #label` is `"Clicks: 0"`;
    - knob `count` = `5`, then `expect` `"Clicks: 5"`;
    - knob `label` = `"\"Taps\""` remounts, and `expect` `"Taps: 5"`.
  - `preview-open.json` opens the counter, then switches to `PreviewLib.Members.Board` and expects its text, with no
    restart.
- [ ] **Step 2: Run them and see them fail.**
- [ ] **Step 3: Implement it.** `Run()` creates the window from `-size`. `remount` mounts from the session. The
  watcher covers the project folder and the props folder.
- [ ] **Step 4: Run them, and every Hmr test, and see them pass.**
- [ ] **Step 5: Commit** with `feat(hmr): Dev.Preview mounts one component from a generated props file`.

### Task A7: Preview mode: reload rules that keep state

**Files:**
- Modify: `src/Ranvier.View.WebCore.Hmr/Dev.fs` (`deliverFine`, `processBatch`) and `PreviewMode.fs`
- Test: `PreviewTests.fs`, plus new scenarios

**Interfaces:**
- **After every applied reload, in preview mode:**
  - The open props file is evaluated again.
  - `session.Run` builds new props.
  - Each patched key goes through `engine.Patch(..., ValueSome view.Props)` for the preview root's key.
- **Which stale files are evaluated.**
  - A file after the open component's file in compile order is never reached.
  - So only the stale dependents at or before that file are evaluated whole, in compile order.
  - The rest stay stale, with no restart.
  - `restart` is still used when an FSI evaluation fails where the checker found no error. The host then exits with
    `Dev.RestartExitCode` after it reports.
- **Components that can't keep state.** When the open component's file has no single named module
  (`Delivery.declarations` returns `None`), the report detail includes `state reset: <file> starts with a
  namespace`. Shapes that `Reflect.componentsOf` can't name get `state reset: a function's result`.
- **A props file that fails to evaluate** (Review Focus 3).
  - The status is `waiting`, with detail `waiting for the project to reload`.
  - The file is tried again after the next applied reload.
  - It becomes `failed` only when the project has no pending edit.

- [ ] **Step 1: Write the failing tests.** Each is a scenario:
  - `preview-state-template.json`. Click `#inc` three times, edit the template text in `Counter.fs` (where the props
    type also lives), and `expect` `"Clicks: 3"` with new text.
  - `preview-state-members.json` and `preview-state-class.json` do the same for `Members.fs` and `ClassComp.fs`.
  - `preview-later.json` edits the props type in `Counter.fs`, which `Later.fs` uses. The step reports `patch` or
    `fallback-remount`, not `restart`, and the state is kept where the shape allows.
  - `preview-namespace.json` edits `Spaced.fs`. The detail contains `state reset`.
  - `preview-ahead.json`:
    - It edits `props/PreviewLib.Counter.counter.fs` to read a field `Extra` that is not yet in the props type. The
      step expects `contains: "waiting"`.
    - It then adds `Extra` to `Counter.fs`. The step expects the new field's effect.
- [ ] **Step 2: Run them and see them fail.**
- [ ] **Step 3: Implement it.**
- [ ] **Step 4: Run them, and every Hmr test, and see them pass.**
- [ ] **Step 5: Commit** with `feat(hmr): preview reloads keep state for props in the same file, classes and unreached files`.

### Task A8: Preview mode: the pipe

**Files:**
- Create: `src/Ranvier.View.WebCore.Hmr/PreviewPipe.fs`, after `PreviewMode.fs`
- Modify: `Dev.fs`, to publish into the pipe from `publish` and the UI loop
- Test: `tests/.../PreviewPipeTests.fs`, which starts the harness with `-pipe` and talks to it through
  `NamedPipeClientStream`

**Interfaces:**
- `type PreviewPipe(name: string, onMessage: Protocol.Frame -> unit)`, with these members:
  - `Send: Protocol.Frame -> unit`, thread-safe, queued and written on its own thread;
  - `Connected: bool`;
  - `Dispose`.
  - It is one server stream with `PipeOptions.CurrentUserOnly ||| Asynchronous`. It serves one client at a time and
    accepts a new client after a disconnect.
- **When the host sends.**
  - `hello` on connect.
  - `status` from each `publish`: `applied` with `TotalMs`, `failed` with the gate's `Errors` as `diagnostics`,
    `waiting`, and `restarting`.
  - `knobs` after each mount or `open`.
  - `knob` from `KnobChanged`.
  - `log`, drained after each frame step.
  - `fault` from mount and setup failures (`window.Host.Report`).
- **Incoming messages are queued to the UI thread.**
  - `set` behaves as the `knob` bench op.
  - `open` loads and mounts a key.
  - `restore` calls `session.Restore`, then rebuilds when any value knob changed.
  - `reset` calls `session.Reset`, then remounts fresh.
  - `resize` resizes the window.
  - `front` raises the window.
    - Use the raise call of `src/Ranvier.View.WebCore.Sdl/Window.fs`.
    - If it has none, add `member Raise: unit -> unit` (`SDL_RaiseWindow`) there in this task, with a line in that
      package's changelog-driven commit.
  - `close` ends the loop.

- [ ] **Step 1: Write the failing tests.**
  - Connect, then read `hello`, whose `protocol` is `"1.0"`, then `knobs` for the counter.
  - Send `set count 5`, and receive `knob count 5` or a following `knobs` showing 5.
  - Edit `Counter.fs` in scratch, and receive `status applied`.
  - Edit in an error, and receive `status failed` whose `diagnostics` contain `Counter.fs(`.
  - Send `close`, and the process exits 0 within 5 s.
  - Force a restart (the `restart` scenario's edit to a reached type that FSI can't evaluate), and the process exits
    3 after `status restarting`.
- [ ] **Step 2: Run them and see them fail.**
- [ ] **Step 3: Implement it.**
- [ ] **Step 4: Run them, and every Hmr test, and see them pass.**
- [ ] **Step 5: Commit** with `feat(hmr): the preview host talks to its editor over a named pipe`.

### Task A9: Preview mode: styles

**Files:**
- Modify: `PreviewMode.fs` and `Dev.fs` (mount and post-reload)
- Test: `tests/.../preview/csstool/CssStub.fsproj`, a tiny exe that writes `--output/<--single>` from a file named in
  an environment variable. Also new scenarios.

**Interfaces:**
- **With `-css`.** After the first mount, and after each applied reload whose files contain `styles {` or `styles{`:
  - The host runs `dotnet ranvier-css-compile --project <fsproj> --output <harness dir>/obj/preview-css --single
    app.css --no-content-hash --configuration Debug`, in the project's folder.
  - `RANVIER_PREVIEW_CSS_TOOL` replaces `dotnet ranvier-css-compile` with a command line.
  - The result replaces the text of a `<style id="ranvier-preview-extracted">`.
- **Named stylesheets.** `session.Stylesheets` are called after each `Run`, in order, into
  `<style id="ranvier-preview-named">`, which comes before the extracted one.
- **Failures.** An exception from a named stylesheet becomes `status` detail `stylesheet <name>: <message>`. A failed
  extractor becomes `status` detail `ranvier-css-compile exited with <code>`. The preview goes on.

- [ ] **Step 1: Write the failing tests.**
  - `preview-css.json`, with the stub tool: the first `expect` reads the computed `color` of `#label` as the stub's
    first CSS. Edit `Counter.fs`, swap the stub's output file, and the color changes.
  - `preview-named-css.json`: the props file registers `p.Stylesheet("PreviewLib.Theme.sheet", ...)`. Edit
    `Theme.fs` to change its background, and the computed `background-color` of `body` changes.
  - A stylesheet that throws leaves the component rendered, and the detail contains `stylesheet`.
- [ ] **Step 2: Run them and see them fail.**
- [ ] **Step 3: Implement it.**
- [ ] **Step 4: Run them, and every Hmr test, and see them pass.**
- [ ] **Step 5: Commit** with `feat(hmr): preview styles from ranvier-css-compile and named stylesheets`.

### Task A10: Docs, then the Part A gate

**Files:**
- Modify: `src/Ranvier.View.WebCore.Hmr/README.md`: a "Preview mode" section with the flags, the exit codes, the
  layouts that keep state and the ones that reset.
- Modify: `src/Ranvier.View.Preview/README.md`, with the API.
- Modify: `docs/research/native-hmr.md`, a short note: the preview's new-props bridge and class transplant.

- [ ] **Step 1: Write the docs.**
- [ ] **Step 2: The gate.**
  - A clean `dotnet build Ranvier.View.slnx -c Release`.
  - `dotnet test` for `tests/Ranvier.View.Preview.Tests` and `tests/Ranvier.View.WebCore.Hmr.Tests`, unfiltered.
  - The Fable test.
  - The repository's CI script for the View group, as `CONTRIBUTOR.md` names it.
  - Report timings with labels. Time an `applied` template edit from the scenario's report rows, and compare it
    with `fine`'s documented 80–130 ms (from documentation: `README.md:42`).
- [ ] **Step 3: Commit** with `docs(hmr): preview mode`. Push the branch, and open a PR titled `feat(preview): live
  component preview host (Ranvier.View.Preview, Hmr preview mode)`. Report the PR.

### Coordinator: release Part A

- [ ] Check the diff and CI, then squash-merge the PR (`RELEASE-RUNBOOK.md`, "ShipIt repositories").
- [ ] Before the first push of the new id, confirm in `RELEASE-RUNBOOK.md` and on nuget.org that
  `Ranvier.View.Preview` and `.Traced` can be pushed by the repository's trusted-publishing policy.
- [ ] Merge the `release/main` PR, and keep its title.
- [ ] Wait for `publish` and `verify-published`. Then confirm each id and version on
  `https://api.nuget.org/v3-flatcontainer/<lowercase-id>/index.json`:
  - `ranvier.view.preview`, `ranvier.view.preview.traced`;
  - `ranvier.view.webcore.hmr`, `ranvier.view.webcore.hmr.traced`;
  - the `ranvier.view` they pin.
- [ ] Record the released trio: Ranvier.View, Hmr and Preview versions. Task C2 needs it.

---

# Part B: the server (ranvier-fsharp)

### Task B1: The wire file, the fixture and discovery

**Files:**
- Create: `src/Rfs.Server/PreviewProtocol.fs`, after `GraphProtocol.fs` in `Rfs.Server.fsproj:17`
- Create: `src/Rfs.Server/Features/PreviewFind.fs`, after `Features/Why.fs`
- Create: `tests/fixtures/PreviewView/`. Copy `tests/fixtures/ReactiveView`'s `.fsproj`, `Directory.Packages.props`
  and package versions, then add these files:
  - `Shapes.fs`, with `// @marker` comments:
    - a `Component.template` value;
    - a function `card (title: string) : Component<CardProps>`;
    - an `ofMembers` record type;
    - an `ofClass` class;
    - a `let private` component;
    - a generic `listView<'T>`;
    - a `Ranvier.View.Sugar.Builders.Component.template` value, using the obsolete API with a warning suppressed;
    - a `Template.Component.define` value;
    - a plain `int` value named like a component.
  - `Program.fs`.
- Test: `tests/Rfs.Server.Tests/PreviewFindTests.fs`, registered before `Program.fs`

**Interfaces:**
- Produces `module Rfs.PreviewProtocol`:
  - `[<Literal>] Version = 1`, `ListCommand = "ranvier.preview.list"`, `GenerateCommand = "ranvier.preview.generate"`.
  - `Missing = {| path: string; typeName: string; reason: string |}`.
  - `Component = {| key; label; shape: string; at: Rfs.GraphProtocol.Range; propsType: string; generatable: bool;
    missing: Missing[]; reason: string |}`.
    - `shape` is `value|function|members|class`.
    - `reason` is null, or `"generic"`.
  - `Project = {| path; name; targetFramework; ranvierView: string; hmr: string; cssBindings: bool |}`.
    - `ranvierView` is `"<package id>/<version>"`.
    - `hmr` is the same form, or null.
  - `ListRequest = {| uri; scope |}` and `ListAnswer = {| protocol: int; project: Project; components: Component[] |}`.
  - `GenerateRequest = {| uri; key; stylesheets: string[] |}`.
  - `GenerateAnswer = {| protocol; key; text; hash; reason; stylesheets: {| name: string; reason: string |}[] |}`.
- Produces `module internal Rfs.Server.Features.PreviewFind`:
  - `type Found = { Key: string; Label: string; Shape: string; Range: range; Props: FSharpType option; Args:
    (string * FSharpType) list; Symbol: FSharpSymbol; Accessible: bool; Reason: string option }`.
    - `Props` is `None` for unit props.
    - `Accessible` is false when the symbol or its props type is private or internal.
  - `find: results: FSharpCheckFileResults -> Found list`.
    - **Values and functions.** From `results.ImplementationFile` declarations whose result type is
      `Ranvier.View.Template.Component<_>`, and whose body, under `Let` and `Sequential`, ends in a call whose member
      key is one of the three `Ranvier.View.Dsl.Builders.Component` keys that `src/Rfs.Reactive/ViewModel.fs:219-223`
      lists.
    - **Types.** From the file's entities, matched by member shape.
  - `projectOf: options: FSharpProjectOptions -> Rfs.PreviewProtocol.Project`. It reads the package id and version
    from the reference paths `.../<id>/<version>/lib/...`, as `ViewModel.fs` does, for `Ranvier.View(.Traced)`,
    `Ranvier.View.WebCore.Hmr(.Traced)` and `Ranvier.Css.Bindings`.

- [ ] **Step 1: Write the failing tests.** `PreviewFindTests.tests` loads the fixture with
  `Rfs.Reactive.Tests`-style `ensureRestoredAt` and `ProjectGraph.Create`, then:
  - `find` on `Shapes.fs` gives exactly these keys:
    - `PreviewView.Shapes.counter`, with shape `value`;
    - `PreviewView.Shapes.card`, with shape `function` and `Args = ["title", string]`;
    - `PreviewView.Shapes.Board`, with shape `members`;
    - `PreviewView.Shapes.Panel`, with shape `class`;
    - `PreviewView.Shapes.secret`, with shape `value` and `Accessible = false`;
    - `PreviewView.Shapes.listView`, with `Reason = Some "generic"`.
  - The Sugar value, the `define` value and the plain `int` are absent.
  - `projectOf` gives `ranvierView = "Ranvier.View/0.7.0"`, `hmr = null` and `cssBindings = true`.
- [ ] **Step 2: Run them and see them fail.**
- [ ] **Step 3: Implement it.**
- [ ] **Step 4: Run them and see them pass.** `dotnet run --project tests/Rfs.Server.Tests -c Release -- --filter
  "Preview find"` passes, and so does the unfiltered gate in Task C6.
- [ ] **Step 5: Commit** with `feat(server): find previewable Ranvier.View DSL components`.

### Task B2: Generating the props file

Needs the Part A release: the type-check uses the released `Ranvier.View.Preview`.

**Files:**
- Create: `src/Rfs.Server/Features/PreviewGenerate.fs`, after `PreviewFind.fs`
- Modify: `tests/fixtures/PreviewView/PreviewView.fsproj`:
  - set its `Ranvier.View` to the released trio's version;
  - add `PackageReference Ranvier.View.Preview` at that version;
  - add `Props.fs`, holding a record with every value kind: a signal, the primitives, a nested record, a union with
    and without fields, a recursive union, an option, a list, unit and value-returning callbacks, an `Editable`, an
    interface, a class and a generic parameter.
- Test: `tests/Rfs.Server.Tests/PreviewGenerateTests.fs`, with golden files in `tests/Rfs.Server.Tests/preview-golden/`

**Interfaces:**
- Consumes `PreviewFind.Found`.
- Produces `module internal Rfs.Server.Features.PreviewGenerate`:
  - `type Generated = Text of text: string | Unbuildable of Rfs.PreviewProtocol.Missing[]`.
  - `generate: found: PreviewFind.Found -> stylesheets: (string * FSharpMemberOrFunctionOrValue option) list -> Generated`.
  - `hash: string -> string`, the first 16 hex of SHA-256.
- **The text format.**
  - It is exactly the spec's sketch.
  - The first line is `// Generated by Ranvier for F# from <props type>. Rewritten when that type changes.`
  - Then `module RanvierPreview.<mangled key>`, then `open Ranvier.View.Preview`, then `let preview: Preview =
    Preview.create "<key>" (fun p -> ...)`.
  - Stylesheet calls come first in the function: `p.Stylesheet("<name>", fun () -> <name> ())` for a function, and
    `fun () -> <name>` for a value.
- **The value rules** are the spec's table. The spec's "my call" rows apply:
  - a value-returning callback logs and returns the zero value;
  - an `Editable<'T>` is `Api.createEditable (fun _ -> (p.Signal(...)).Value)`;
  - any other reactive type is unbuildable.
- **A recursive union** takes the first case whose fields don't contain the union itself, except under an option or
  a list.
- **Non-public types.** When `Accessible` is false, the file uses `Reflected.*` from Task A3 and `Preview.renderUntyped`.
  Every type in the generated text is then written as a string full name.

- [ ] **Step 1: Write the failing tests.**
  - For each fixture component, `generate` equals its golden file. Golden files are compared with line endings
    normalised, and `RANVIER_UPDATE_GOLDEN=1` rewrites them.
  - Every generated text type-checks with zero errors as the last file of the fixture's `ProjectGraph`, with
    `SourceFiles` overridden as `withSingleProject` does.
  - The interface, class and generic fields come back as `Unbuildable`, with `reason` text naming the kind.
  - An unresolved stylesheet name gets `reason = "not found"`.
- [ ] **Step 2: Run them and see them fail.**
- [ ] **Step 3: Implement it.**
- [ ] **Step 4: Run them and see them pass.**
- [ ] **Step 5: Commit** with `feat(server): generate preview props from the props type`.

### Task B3: The commands

**Files:**
- Create: `src/Rfs.Server/Features/Preview.fs`, after `PreviewGenerate.fs`
- Modify: `src/Rfs.Server/Server.fs`:
  - `WorkspaceExecuteCommand` (line 1601): match the two commands **before** the `reactive` gate at line 1602, so
    they answer with the analysis off;
  - the capabilities list at lines 1050-1058: append the two commands.
- Modify: `tests/Rfs.Server.Tests/ReactiveServiceTests.fs:1424-1444`, the capabilities test. The new commands answer
  `ListAnswer` and `GenerateAnswer` with the analysis off, not null.
- Test: `tests/Rfs.Server.Tests/PreviewCommandTests.fs`

**Interfaces:**
- `Preview.list: graph -> path -> scope -> ct -> Task<ListAnswer option>` and `Preview.generate: graph -> path ->
  GenerateRequest -> ct -> Task<GenerateAnswer option>`. Both read through `reading`/`readingItem`
  (`Server.fs:531-599`), with `if view.Whole then CheckResultsNotKept else CheckResults`.
- **Scope.** `scope = "project"` lists every file of the owning project, in compile order.
- **Arguments.** They are parsed as `GraphExport`'s helpers do: the first argument is a `JObject`.

- [ ] **Step 1: Write the failing tests.** Start a session on `tests/fixtures/PreviewView` with `{ "RanvierAnalysis":
  false }`, then:
  - `ranvier.preview.list` on `Shapes.fs` answers its components and project.
  - `ranvier.preview.generate` on `PreviewView.Shapes.counter` answers the golden text and its hash.
  - An unknown key answers `reason = "no such component"`.
  - The capabilities test lists the two new commands last.
- [ ] **Step 2: Run them and see them fail.**
- [ ] **Step 3: Implement it.**
- [ ] **Step 4: Run them and see them pass.**
- [ ] **Step 5: Commit** with `feat(server): ranvier.preview.list and ranvier.preview.generate`.

---

# Part C: the extension (ranvier-fsharp/editors/vscode)

All paths in Part C are relative to `editors/vscode`.

### Task C1: The wire copies and the panel's messages

**Files:**
- Create: `src/Ranvier.VSCode.Core/PreviewWire.fs`, a copy of the released `Ranvier.View.Preview` `Protocol.fs`.
  Its first line is `// Copied from Ranvier.View.Preview <version>, Protocol.fs. Do not edit; copy again on a
  protocol change.`
- Modify: `src/Ranvier.VSCode.Core/Ranvier.VSCode.Core.fsproj`:
  - link `..\..\..\..\src\Rfs.Server\PreviewProtocol.fs` after `GraphProtocol.fs`;
  - add `PreviewWire.fs` and `PreviewMessages.fs`.
- Create: `src/Ranvier.VSCode.Core/PreviewMessages.fs`
- Test: `tests/Ranvier.VSCode.Core.Tests/PreviewTests.fs`, and register it in `all`
- Modify: `tests/Ranvier.VSCode.Core.Tests/*.fsproj`: add `PackageReference Ranvier.View.Preview` at the released
  version, with `ExcludeAssets="all"` and `GeneratePathProperty="true"`.

**Interfaces:**
- `PreviewMessages.fs`, in `module Ranvier.VSCode.PreviewMessages`, uses anonymous records like `Messages.fs`.
  - **`ToPanel` tags:**
    - `component`: key, label, target, missing;
    - `host`: `building|starting|running|stopped|failed`, with output lines;
    - `status`, `knobs`, `knob`, `log` and `fault`, each carrying the pipe message's fields.
  - **`FromPanel` tags:**
    - `ready`;
    - `set`: path, value;
    - `reset`;
    - `restart`;
    - `resize`: width, height, scale;
    - `front`;
    - `reveal`: file, line, column;
    - `clearLog`.
  - Constructors `toPanel tag` and `fromPanel tag`.
- `PreviewWire.diagnosticAt: string -> (string * int * int) option` parses the `path(line,col):` prefix of a
  diagnostic.

- [ ] **Step 1: Write the failing tests.**
  - The copy check: `PreviewWire.fs`, from its second line on, equals the package's `fable/Protocol.fs` under
    `$(PkgRanvier_View_Preview)`, with line endings normalised.
  - `diagnosticAt "C:\\a b\\Counter.fs(12,5): error FS0001: x"` is `Some ("C:\\a b\\Counter.fs", 12, 5)`.
  - The frame round-trip tests from Task A1, run on the copy.
- [ ] **Step 2: Run them and see them fail.** `npm run test:core`.
- [ ] **Step 3: Implement it.**
- [ ] **Step 4: Run them and see them pass.** `npm run test:core`.
- [ ] **Step 5: Commit** with `feat(vscode): the preview wire, its checked copy and the panel's messages`.

### Task C2: The harness writer

**Files:**
- Create: `src/Ranvier.VSCode/PreviewHarness.fs`, before `Extension.fs`
- Create: `media/preview-hosts.json`, holding one row from the released trio:
  `{ "Ranvier.View/<v>": { "hmr": "<v>", "preview": "<v>" } }`
- Modify: `src/Ranvier.VSCode/Ranvier.VSCode.fsproj` and `package.json` `files`/`.vscodeignore`, so that
  `media/preview-hosts.json` is shipped
- Test: `tests/host/preview-harness.test.mjs`, run from `tests/host/run.mjs`

**Interfaces:**
- `PreviewHarness.folderName: projectPath: string -> string`. It is the global constraint's name.
- `module PP = Rfs.PreviewProtocol` in each Part C file that uses it. `P` stays `Rfs.GraphProtocol`.
- `PreviewHarness.hostVersions: project: PP.Project -> setting: string -> table: obj -> Result<{| hmr: string;
  preview: string; traced: bool |}, string>`, applied in this order:
  1. `setting` when it is not empty;
  2. else `project.hmr`'s version, with the preview version from the table row of `project.ranvierView`;
  3. else the table row.
  - With no row, the error is `no preview host is known for <ranvierView>; set ranvier.preview.hostVersion`.
  - `traced` is true when `ranvierView` starts with `Ranvier.View.Traced/`.
- `PreviewHarness.write: root: Uri -> project: PP.Project -> versions -> JS.Promise<Uri>`. It writes, only where the
  text differs:
  - `.ionide/ranvier/preview/.gitignore` = `*\n`;
  - `<folder>/Directory.Build.props` and `Directory.Build.targets` = `<Project />`;
  - `<folder>/Directory.Packages.props`, setting `ManagePackageVersionsCentrally` to `false`;
  - `<folder>/Preview.Host.fsproj`;
  - `<folder>/Program.fs`.
  - It returns the folder.
- **`Preview.Host.fsproj`.**
  - `OutputType Exe`, with `TargetFramework` = `project.targetFramework`.
  - A `ProjectReference` to `project.path`.
  - `PackageReference`s to `Ranvier.View.WebCore.Hmr[.Traced]` and `Ranvier.View.Preview[.Traced]` at the chosen
    versions.
  - A target `CopyProjectOutput`, after `Build`. It copies every file of the referenced project's `$(OutDir)` into
    this project's `$(OutDir)`, skipping existing files, so `app.css` and files like it are there (spec, "A known
    trap").
- `PreviewHarness.writeProps: folder: Uri -> key: string -> text: string -> JS.Promise<bool>`. It writes
  `props/<key>.fs`, and is true when it wrote.
- **The workspace peek.** The server's peek already skips `.ionide` (`src/Rfs.Server/Config.fs:279`), so
  `Preview.Host.fsproj` is never loaded as a workspace project. Task C6's end-to-end run checks this.

- [ ] **Step 1: Write the failing tests.** On the fake `workspace.fs`:
  - `write` for `C:\\src\\My App é\\App.fsproj` (Review Focus 1) gives the folder
    `App-<8 hex>` under `/src/.ionide/ranvier/preview/`.
  - The `ProjectReference` holds the path unchanged, XML-escaped.
  - A second `write` writes nothing.
  - `hostVersions` covers the setting, the project's own Hmr, the table row, a traced project and the error with no
    row.
  - `writeProps` with the same text twice is `true`, then `false`.
- [ ] **Step 2: Run them and see them fail.** `npm run build && npm run test:host`.
- [ ] **Step 3: Implement it.**
- [ ] **Step 4: Run them and see them pass.**
- [ ] **Step 5: Commit** with `feat(vscode): write the preview harness under .ionide/ranvier/preview`.

### Task C3: The host manager

**Files:**
- Create: `src/Ranvier.VSCode/Node.fs`: minimal bindings, with `emitJsExpr` over `require("child_process")` and
  `require("net")`. Only `spawn`, a child's `stdout`/`stderr`/`on("exit")`/`kill`, `net.connect` and a socket's
  `write`/`on("data")`/`on("close")`/`destroy` are needed.
- Create: `src/Ranvier.VSCode/PreviewHost.fs`, after `PreviewHarness.fs`
- Test: `tests/host/preview-host.test.mjs`, and `tests/host/fake-preview-host.mjs`, a Node pipe server that speaks
  frames. `run.mjs` makes `child_process.spawn` start it through the `Module._load` hook.

**Interfaces:**
- `type PreviewHost`, one per project path. It keeps a map of the live hosts.
  - `start: folder: Uri -> project: PP.Project -> key: string -> propsFile: string -> css: bool -> JS.Promise<unit>`:
    1. `dotnet build <folder>/Preview.Host.fsproj -c Debug -nologo`, streaming its output to the Ranvier output
       channel and to `host` messages.
    2. `dotnet <folder>/bin/Debug/<tfm>/Preview.Host.dll -project "<path>" -props "<folder>/props" -open <key> -pipe
       <name> [-css]`.
    3. Connect to the pipe, retrying every 200 ms for 30 s.
  - `send: Frame -> unit`.
  - `onMessage: IEvent<Frame>`, `onState: IEvent<string>`.
  - `stop: unit -> JS.Promise<unit>`. It sends `close`, then kills the process after 2 s.
- **Knob memory.** The values seen per key, from `knob`, `knobs` and the panel's `set`, are kept and sent as
  `restore` after a restart.
- **Protocol versions.**
  - A `hello` whose major version is not `PreviewWire.Major` sets the state to `failed`, and the host is stopped.
  - The text names what to update:
    - `this extension is too old for the project's Ranvier.View (protocol <v>); update Ranvier for F#` when the
      host's major is higher;
    - `the project's Ranvier.View is too old for this extension (protocol <v>)` when it is lower.
- **Exits.**
  - Exit code 3 rebuilds and restarts, and sends `restore` after `hello`.
  - Any other exit sets the state to `stopped` and keeps the last 50 output lines.
  - A build that fails, with output containing `MSB3027` or `MSB3021` and `Preview.Host`, sets the state to
    `failed`, with `a preview of this project is running in another window` (Review Focus 2). It does not retry.

- [ ] **Step 1: Write the failing tests.** With the fake host:
  - `start` spawns `dotnet build`, then the host with the exact argv. The project path holds a space and is passed
    as one argument.
  - `hello` and `knobs` arrive as `onMessage` events.
  - The fake exits 3. Then a second spawn happens, and its first received message after `hello` is `restore` with
    the remembered values. The fake rejects one value, and the restore goes on (Review Focus 4).
  - A fake build that prints `MSB3027 ... Preview.Host.dll` and exits 1 gives `failed` with the other-window text,
    and no second build.
  - `stop` sends `close`, and kills the process after 2 s when it lingers.
  - A fake whose `hello` says `protocol: "2.0"` gives `failed` with the "too old for the project's Ranvier.View"
    text, and the process is stopped.
  - On Linux CI, the fake listens on `<os.tmpdir()>/CoreFxPipe_<name>`, and the connection succeeds. This checks the
    global constraint's Unix path. Mark the test skipped on Windows.
- [ ] **Step 2: Run them and see them fail.**
- [ ] **Step 3: Implement it.**
- [ ] **Step 4: Run them and see them pass.**
- [ ] **Step 5: Commit** with `feat(vscode): build, run and talk to the preview host`.

### Task C4: Lens, commands, settings and regeneration

**Files:**
- Modify: `src/Ranvier.VSCode/Client.fs`, adding `previewList` and `previewGenerate`
- Modify: `src/Ranvier.VSCode/Providers.fs`, adding `previewLenses`
- Modify: `src/Ranvier.VSCode/Settings.fs`, adding `Preview*` fields
- Modify: `src/Ranvier.VSCode/Extension.fs`, for the registrations
- Modify: `package.json`, for the commands, configuration and an `editor/context` entry
- Create: `src/Ranvier.VSCode/Preview.fs`, which ties the lens, the harness, the host and the panel together
- Test: `tests/host/run.mjs` (the contributed-equals-registered check covers the new commands) and
  `tests/host/preview.test.mjs`

**Interfaces:**
- **Commands.**
  - `ranvier.preview.show`, with arguments `[uri, key]`, or none: then the component at the cursor.
  - `ranvier.preview.pick`: a quick pick of `scope = "project"`.
  - `ranvier.preview.restart`.
  - `ranvier.preview.resetState`.
  - `ranvier.preview.needsCapture`, with arguments `[uri, key]`: an information message listing `missing`.
- **The lens.**
  - It shows `▶ Preview` on each generatable component.
  - It shows `Preview: needs captured props` on each one with `missing`.
  - It shows `Preview: generic components are not previewable` when `reason = "generic"`.
  - It is gated on `ranvier.preview.codeLens`, and does not depend on the analysis switch.
- **Regeneration.**
  - While a preview is open, each save of an F# file whose project is the preview's asks `previewGenerate` again.
  - It writes through `writeProps` only when the hash changed.
  - Saves are coalesced. A request already in flight makes the next one wait, and only the latest save's answer is
    written (Review Focus 5).
- **Stylesheets.** `ranvier.preview.stylesheets` entries ending in `.css` go to the panel. The others go to
  `previewGenerate` as names.
- **A generated file that fails.**
  - A `status failed` whose diagnostics name a file under the harness's `props/` folder asks `previewGenerate` once
    more, and writes the answer.
  - If the next `status` still fails on that file, the panel shows `the generated props file does not compile; this
    is a bug in Ranvier for F#`, with the file's path, and the extension stops asking.
  - A `waiting` status is not a failure.
- **`package.json`.** It contributes the five commands, and the five settings of the Global Constraints.
  `ranvier.preview.target` has `"enum": ["native"]`.

- [ ] **Step 1: Write the failing tests.** With the stub server's `ranvier.preview.list` and `generate`:
  - The lens titles and arguments match the stub's components.
  - `ranvier.preview.show` writes the harness and the props file, and starts the fake host.
  - Three saves 50 ms apart, where the stub answers each after 100 ms with a different text, end with one write per
    distinct answer the extension asked for, and the file holds the last text.
  - Turning off `ranvier.preview.codeLens` fires `onDidChangeCodeLenses`, and the lens list becomes empty.
  - A fake host's `status failed` naming `props/<key>.fs` triggers exactly one more `generate`. A second failure
    shows the generator-bug text.
- [ ] **Step 2: Run them and see them fail.**
- [ ] **Step 3: Implement it.**
- [ ] **Step 4: Run them and see them pass.** `npm test`.
- [ ] **Step 5: Commit** with `feat(vscode): a Preview lens and commands for Ranvier.View components`.

### Task C5: The preview panel

**Files:**
- Create: `src/Ranvier.VSCode/PreviewPanel.fs`, shaped like `GraphPanel.fs`, with view type `ranvier.preview`
- Create: `src/Ranvier.VSCode.Webview/PreviewApp.fs` and `PreviewMain.fs`, after `Main.fs` in the webview fsproj
- Modify: `scripts/bundle.mjs`, a third build from `fickl-out/PreviewMain.js` to `dist/preview.js`, with the same
  `eval` check
- Modify: `.vscodeignore`, to allow `dist/preview.js`
- Test: `tests/webview/preview.test.mjs`, run from `tests/webview/run.mjs` on `dist/preview.js`

**Interfaces:**
- **The panel's layout** is the spec's sketch:
  - a toolbar: label, "Generated", "Native (window)", a viewport preset (`375×812`, `768×1024`, `1280×800`), reset
    state, restart host;
  - a placeholder with "Bring to front";
  - a status line;
  - the props sidebar;
  - the log drawer.
- **Control per knob kind.**

  | Kind | Control |
  |---|---|
  | `int`, `float`, `decimal` | number input |
  | `string`, `char` | text input |
  | `bool` | checkbox |
  | `choice` | select |
  | `option` | a checkbox plus the item's control |
  | `list` | rows of the item's control, with add and remove |
  | `readonly` | text |

  Each edit posts `set` with the JSON text. Text inputs post on change, not on each key.
- **The log.** It keeps `ranvier.preview.logLimit` entries. Identical consecutive entries fold into `×n`. It can be
  paused and cleared.
- **The status line.** A `failed` diagnostic is a link that posts `reveal` with `diagnosticAt`'s result.

- [ ] **Step 1: Write the failing tests.** In jsdom:
  - `knobs` with one item of each kind renders one control each.
  - Changing the number input posts `{tag:"set", path:"count", value:"5"}`.
  - Three identical `log` messages show one row with `×3`.
  - `status failed` with `C:\\a\\Counter.fs(3,4): error ...` renders a link, and clicking it posts `reveal`.
  - `host failed` shows its text and a restart button.
- [ ] **Step 2: Run them and see them fail.** `npm run build && npm run test:webview`.
- [ ] **Step 3: Implement it.**
- [ ] **Step 4: Run them and see them pass.**
- [ ] **Step 5: Commit** with `feat(vscode): the preview panel, with controls and a callback log`.

### Task C6: Docs, end to end, and the gate

**Files:**
- Modify: `editors/vscode/README.md`, adding a "Preview" row to "What it adds", the settings, and the requirements:
  the released Hmr/Preview pairing and `.NET` for native.
- Modify: `editors/vscode/CHANGELOG.md`.
- Modify: `README.md` at the repository root, a line for the two server commands.

- [ ] **Step 1: Write the docs.**
- [ ] **Step 2: End to end, by hand.**
  - Use a scratch copy of a small project on the released Ranvier.View, with a `Component.template` counter whose
    props type is in its own file.
  - In VS Code with the built extension and server:
    - the lens shows, and the panel and window open;
    - the knobs work, and the callbacks log;
    - a template save keeps the count;
    - a `styles { }` edit shows;
    - a compile error shows in the panel while the window keeps its render.
  - Record the time from save to `applied`, labelled measured here.
- [ ] **Step 3: The gate.**
  - A clean `dotnet build RanvierFSharp.slnx -c Release -p:FickleFcsDir=...`.
  - Every Expecto suite in `AGENTS.md`, unfiltered, in Release, one at a time. Report the counts, and compare them
    with the counts before this branch.
  - `npm ci && npm run build && npm test` in `editors/vscode`.
- [ ] **Step 4: Commit** with `docs(vscode): the component preview`. Push the branch, and open a PR titled
  `feat(vscode): live preview of Ranvier.View components (project 1)`. Report the PR.

### Coordinator: release Part C

- [ ] Check the diff and CI, then merge.
- [ ] Release `Ranvier.AutoComplete` with the new commands, following `RELEASE-RUNBOOK.md` "ranvier-fsharp" (a
  libraries-and-tool dispatch).
- [ ] Release the extension with its own tag flow, once `ci/vscode-publish` is on `main`.
