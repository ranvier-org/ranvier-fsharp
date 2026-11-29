# Ranvier Analysis: Binding and Field Hints, and Hint Display Modes Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** With the Ranvier analysis on, binding lines and signal fields can show which signals they read and which writes wake them, and every Ranvier hint and lens kind can be always on, held, or toggled by keys the owner binds. With only `"FSharp.ranvierAnalysis": true`, the editor shows exactly what 0.1.7 shows.

**Architecture:**
- **Graph (`Rfs.Reactive`).** Extract emits field declarations and local names. Join gives each node a `Label`, each write the definition it sits `In`, and the graph a `Fields` list. `Queries` gains binding, field and signal hints, a `Why` list on every lens, and text with a detail level.
- **Display state (`Rfs.Server`).** A pure module, `HintDisplay`, holds the modes, toggles and hold times, with the clock passed in. It names no `Rfs.Reactive` type. The server keeps one value of it, answers `ranvier.hold` and `ranvier.toggle`, runs one timer for hold expiry, and asks the client to redraw when what shows changes.
- **Presentation.** `RanvierHints.hints` and `CodeLens.lenses` take a `HintShown` and give only the kinds that show, in one order on a line, with full text in each new hint's tooltip.

**Tech Stack:** F# / .NET 10, the fickle-fsharp FCS fork, Ionide.LanguageServerProtocol 0.7.0, Expecto 11.1.1. No new package reference.

**Spec:** `docs/specs/2026-11-29-ranvier-hint-display-design.md` (the *design*), approved 2026-11-30. It builds on `docs/specs/2026-11-27-ranvier-reactive-graph-design.md` and `docs/specs/2026-11-28-ranvier-records-and-view-bindings-design.md`, whose constraints all still hold. Read the design before any task. Section numbers below (§5.2 and so on) are the design's.

## Global Constraints

**Defaults.** With `RanvierAnalysis` on and no `RanvierHints` key, every hint, lens, tooltip and refresh is what it is at a511cab. Every existing `Server.Reactive` test passes unchanged.

**Option off.** Unchanged from the base plan:
- No code path loads `Rfs.Reactive.dll`, no timer runs, and both commands answer `null` and change nothing.
- Server code that names an `Rfs.Reactive` type lives in a `[<MethodImpl(MethodImplOptions.NoInlining)>]` function called only while the analysis runs. No `task`/`async` state machine on a default path names one.
- `HintDisplay.fs` names no `Rfs.Reactive` type.

**Names and values** (exact, from the design)
- Setting `RanvierHints` (`"FSharp.ranvierHints"`), an object with keys `writes`, `wakes`, `bindings`, `fields`, `everything`, `holdDelayMs`. Keys and modes are read case-insensitively.
- Modes `off`, `on`, `hold`, `toggle`. Defaults: writes `on`, wakes `on`, bindings `off`, fields `off`, everything `off`, holdDelayMs `700`.
- Commands `ranvier.hold` and `ranvier.toggle`, advertised in `executeCommandProvider.commands` in that order.
- Hold: a first press holds until `holdDelayMs` after it; a repeat holds until `min(holdDelayMs, max(200, 3 × gap))` after it (200 from Task 1's spike; the design first had 150).
- Toggle: a press flips only when it comes more than `holdDelayMs` after the previous `ranvier.toggle` arrival for that switch.
- Order of hints on one line: write, binding, wake, field, signal creation; then by column.

**Text** (exact; Task 5 owns it)
- Binding: `reads <signals> · woken by <write sites>`, `reads <signals> · nothing writes it`, `reads no signal`.
- Field: `written in <write sites> · read by <readers>`, `never written · read by <readers>`, `holds N signals · ` first, `· wakes nothing`, readers as `2 bindings, 1 effect`.
- Signal creation (everything only): `read by <readers> · written in <write sites>`.
- Unknown suffix ` + unknown`; under everything ` + unknown: <reasons>` joined with `; `. The reasons are the five strings in §5.4, word for word.
- Write hint and wake lens text is unchanged unless everything shows.

**Links.** Every linked part carries `fsharp.showReferences` with the argument shape `CodeLens.ranvierCommand` builds.

**Model.** No type in `Rfs.Reactive.Model` holds an FCS object; the test `the model holds no compiler objects` guards the new cases. Every record construction of a changed type, in `src` and `tests`, gets the new field.

**Builds and tests**
- `$fcs = 'C:\wk\ranvier-release\fickle-fsharp\artifacts\bin\FSharp.Compiler.Service\Release\net10.0\'`.
- Build: `dotnet build RanvierFSharp.slnx -c Release "-p:FickleFcsDir=$fcs"`.
- Run a suite: `dotnet run --project <tests/X/X.fsproj> -c Release --no-build "-p:FickleFcsDir=$fcs"`, with `-- --filter-test-case "<name>"` while working.
- Before any build or test run, take the heavy-test lock `%TEMP%\rfs-heavy-test.lock`: empty means free, `benchmark` means wait. Release it after.
- The unfiltered Server suite hangs in `PublishFixTests` on Windows (known, tracked apart). Run it with `<scratchpad>\server-chunks.ps1`. A hung chunk is re-run once and reported; it never counts as a pass.
- Each task ends with its suites unfiltered. Task 7 runs the full gate, `<scratchpad>\gate-017.ps1`.

**Repository rules**
- Work only in this worktree, on branch `feat/ranvier-hint-display`. Commit with `git commit -F <file>` and the trailer `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
- Never `git stash`. Never push, merge, tag, publish or open a PR.
- Committed files name no path under a user profile; write `<scratchpad>`.
- Tests find lines by `// @marker`. Add a marker only at the end of an existing line, or on a line appended at a file's end.
- Label every figure as measured here, from documentation, or general knowledge.
- Never drive a GUI. Anything that needs keys pressed in VS Code is the owner's, through the controller.

## Plan Rulings

The design leaves these to the builder (§7) or does not pin them. Each is a call, recorded so a reviewer can check it.

1. **`WriteInfo.In` from spans.** Each `Definition` gains `Span: Site`, the range of its body. Join names a write by the `Name` of the innermost definition in the same file whose span holds the write's `At`. Module values and the entry point are definitions already, so this covers code under `ModuleInit` and `EntryPoint` without a frame change. A constructor's definition is named after its type.
2. **Local names by a new event,** `Named of node: Site * name: string`, emitted by `Walker.BindLocal` when the bound flow is a node. Join keeps the first name per node.
3. **Field-set reason.** A field whose `FieldInfo.Unknown` is true adds the reason ``` `<Field>` may hold a signal from code the graph can't see ```. §5.4 lists no reason for it.
4. **Withheld claims.** `nothing writes it` and `never written` show only when the hint has no unknown; otherwise that part is left out. With more than one signal, the binding text says `nothing writes them`.
5. **`holds N signals`** when every node of the field is a signal or an editable; `holds N nodes` otherwise.
6. **`+N more`** follows the third name after a space (`a, b, c +2 more`). A site in another file carries its file name on each site (`bump (State.fs:40, State.fs:41)`).
7. **Hint anchors.** A binding, write or signal-creation hint sits at the end of its site's last line; a wake hint at the end of the computation's first line (where its lens sits); a field hint at the end of its declaration's line.
8. **Arguments.** Every string argument is a switch name, and every array argument contributes its strings. No name at all means every switch in the command's mode. An unknown name is dropped.
9. **Told sets after a display change.** The server computes the new lens titles and hint texts off the graph thread, then posts them to `refreshLenses`/`refreshHints`. `onGraph` records the `HintShown` it computed with, and its post skips both refreshes when the display has moved on since; the display change's own post covers it.
10. **The off test is a measurement.** The test host loads `Rfs.Reactive.dll` itself, so no in-process test can see whether the server would. Task 7 measures it with `dotnet-dump` and `clrmodules`, as results/reactive/report.md §5 did.
11. **`signalHints`** covers `Signal` nodes only. Editables keep their wake lens.
12. **`unknownWhy`** (§5.5) is the `Why` list each lens and hint carries, computed beside its `Unknown`.

## Review Focus

These are the inputs the design implies that the main-path tests miss. Each has a test in its owning task.

1. **A late repeat under load.** One repeat arrives later than the ones before it, but within 3 × the previous gap.
   - Expected: the switch stays shown; no flicker.
   - Test: Task 2, `a late repeat within three gaps keeps the hold`.
2. **A toggle key held down.** Repeats every 33 ms for two seconds.
   - Expected: one flip.
   - Tests: Task 2, `a held toggle key flips once`; Task 6, `a held toggle key flips once`.
3. **The analysis turned off during a hold.**
   - Expected: the withdrawal's refreshes, and nothing after them from the hold timer.
   - Test: Task 6, `turning it off during a hold leaves no timer behind`.
4. **A graph rebuild right after a toggle.**
   - Expected: an edit after `ranvier.toggle ["everything"]` keeps everything showing, and the client is asked to refresh when the hints change.
   - Test: Task 6, `an edit after a toggle keeps the display`.
5. **More names than fit.** A binding woken by writes in five definitions, in two files.
   - Expected: three names, `+2 more` linked to all five; the tooltip lists all five; the other file's sites carry its name.
   - Test: Task 5, `names past three become +N more, and the tooltip has them all`.

---

### Task 1: Hold spike on the owner's machine

This is the design's §7 step 1. It writes no product code. It gates Task 2's timing constants.

**Files**
- Create: `results/reactive/hold-spike.md`.
- The spike build stays in the scratchpad (`<scratchpad>\holdspike\`), uncommitted.

**Interfaces**
- Produces: S1 first-repeat delay (ms), S2 repeat interval (ms, median and max), S3 whether `alt+b` and `alt+n` reach the server, S4 whether a held toggle key repeats, S5 `editor.inlayHints.maximumLength`'s default in the installed VS Code.

- [ ] **Step 1: Make the spike build.**
  - `git worktree add --detach <scratchpad>\holdspike\src HEAD`.
  - In that copy only: advertise `ExecuteCommandProvider = Some { Commands = [| "ranvier.hold"; "ranvier.toggle" |]; WorkDoneProgress = None }`, and make `WorkspaceExecuteCommand` append `<Environment.TickCount64> <command> <arguments as JSON>` to `<scratchpad>\holdspike\arrivals.log` and answer `null`.
  - Build `src/Rfs.AutoComplete` into `<scratchpad>\holdspike\server\`.
- [ ] **Step 2: Point the example workspace at it.** Copy `<scratchpad>\example017\Ranvier-0.1.7-example.code-workspace` to `<scratchpad>\holdspike\spike.code-workspace`, with `FSharp.fsac.netCoreDllPath` set to the spike server's `ranvierautocomplete.dll`. Open it with `code.cmd`.
- [ ] **Step 3: The owner presses keys.** The controller asks the owner to add these two entries to their own `keybindings.json`, focus `Views.fs`, and then: tap `alt+b` once; hold `alt+b` for about two seconds; tap `alt+n` once; hold `alt+n` for about two seconds; remove the two entries.

```jsonc
{ "key": "alt+b", "command": "ranvier.hold",   "args": ["bindings", "fields"], "when": "editorLangId == fsharp" },
{ "key": "alt+n", "command": "ranvier.toggle", "args": ["everything"],         "when": "editorLangId == fsharp" }
```

- [ ] **Step 4: Read the log** into S1 to S4. Read S5 by searching the installed VS Code's `resources\app\out` for `editor.inlayHints.maximumLength` and its `default`.
- [ ] **Step 5: Write `hold-spike.md`.** S1 to S5, measured here, with the raw gaps. Then a section **Constants**: keep 700 ms and 150 ms when S1 < 650 ms and S2 max < 50 ms; otherwise propose `holdDelayMs = S1 + 200` and a floor of `3 × S2 max`, for the controller to rule on before Task 2. If S3 fails for a key, propose another key that avoids Ctrl+Alt.
- [ ] **Step 6: Remove the spike worktree** (`git worktree remove --force <scratchpad>\holdspike\src`, `git worktree prune`).
- [ ] **Step 7: Commit** `docs(reactive): measure key repeat for the hint hold`.

---

### Task 2: Settings and the display state

**Files**
- Modify: `src/Rfs.Server/Config.fs`.
- Create: `src/Rfs.Server/HintDisplay.fs`, compiled after `Config.fs` in `Rfs.Server.fsproj`.
- Create: `tests/Rfs.Server.Tests/HintDisplayTests.fs`, compiled before `ReactiveServiceTests.fs`, with test list `Server.HintDisplay`.

**Interfaces**
- Consumes: Task 1's constants.
- Produces (`Config.fs`):

```fsharp
type HintMode = Off | On | Hold | Toggle
type HintSwitch = Writes | Wakes | Bindings | Fields | Everything

type RanvierHintsConfig =
    { Writes: HintMode; Wakes: HintMode; Bindings: HintMode; Fields: HintMode; Everything: HintMode; HoldDelayMs: int }
    static member Default: RanvierHintsConfig
    member Mode: HintSwitch -> HintMode

// FSharpConfig gains RanvierHints: RanvierHintsConfig, read by ApplyObject from the "RanvierHints" object.
```

- Produces (`HintDisplay.fs`, `module Rfs.Server.HintDisplay`):

```fsharp
/// What shows now. Everything implies Writes, Bindings and Fields, and the signal-creation hints and full text.
type HintShown =
    { Writes: bool; WakeLenses: bool; WakeHints: bool; Bindings: bool; Fields: bool; Everything: bool }

type HintDisplay   // immutable: the config, the toggled switches, each held switch's hide time and last press time,
                   // each switch's last toggle arrival

val initial: RanvierHintsConfig -> HintDisplay
/// A switch whose mode changed loses its toggle, hold and press times.
val configure: RanvierHintsConfig -> HintDisplay -> HintDisplay
/// now in ms. names None: every switch in mode Hold; Some ns: those of ns in mode Hold.
val hold: now: int64 -> names: HintSwitch list option -> HintDisplay -> HintDisplay
val toggle: now: int64 -> names: HintSwitch list option -> HintDisplay -> HintDisplay
/// Drops every hold whose hide time is <= now.
val expire: now: int64 -> HintDisplay -> HintDisplay
val nextExpiry: HintDisplay -> int64 option
val shown: HintDisplay -> HintShown
/// Ruling 8, over ExecuteCommandParams.Arguments.
val targets: arguments: Newtonsoft.Json.Linq.JToken[] option -> HintSwitch list option
```

- `shown`: a switch is *steady* when its mode is `On`, or `Toggle` and toggled; *held* when its mode is `Hold` and it has a hide time. `Writes = steady/held Writes || steady/held Everything`, the same for `Bindings` and `Fields`. `WakeLenses = steady Wakes || steady Everything`. `WakeHints = not WakeLenses && (held Wakes || held Everything)`. `Everything = steady/held Everything`.
- Unknown keys and modes in the config object are ignored and written once per process to stderr as `[ranvierautocomplete] FSharp.ranvierHints: ignored <key>: <value>`. A `holdDelayMs` that is not a positive integer is ignored the same way.

- [ ] **Step 1: Write the failing tests** in `HintDisplayTests.fs` (times in ms, `cfg` = `RanvierHintsConfig.Default` with the overrides named):
  - `the defaults are today's display`: `shown (initial Default)` = `{ Writes = true; WakeLenses = true; WakeHints = false; Bindings = false; Fields = false; Everything = false }`, and `Default.HoldDelayMs = 700`.
  - `the setting parses, case-insensitively`: `UpdateFromJson Default {"FSharp":{"ranvierHints":{"Bindings":"HOLD","holdDelayMs":400}}}` gives `Bindings = Hold`, `HoldDelayMs = 400`, the rest default.
  - `an absent key keeps its value, an unknown key or mode is ignored`: after `{"RanvierHints":{"bindings":"on"}}` then `{"RanvierHints":{"fields":"sometimes","colour":"on"}}`, `Bindings = On`, `Fields = Off`.
  - `a first press holds for the hold delay`: bindings `Hold`; `hold 1000 None` → `Bindings` shown; `expire 1699` → shown; `expire 1700` → hidden; `nextExpiry` after the press = `Some 1700`.
  - `repeats hold until three gaps after the last`: presses at 1000, 1500, 1533, 1566; `nextExpiry` = `Some(1566 + 200)` (3 × 33 = 99 < 200); `expire 1765` shown, `expire 1766` hidden.
  - `a late repeat within three gaps keeps the hold` (Review Focus 1): presses at 1000, 1500, 1580, 1660; `expire 1889` → still shown (the 200 ms floor alone would have hidden it at 1860); a press at 1890 (gap 230 < 3 × 80) → `nextExpiry = Some 2580`.
  - `a repeat's hold is capped at the hold delay`: presses at 1000 and 1400 (gap 400, 3 × 400 = 1200); `nextExpiry = Some 2100`.
  - `a toggle flips on a press and back on the next`: everything `Toggle`; `toggle 1000 None` → `Everything`; `toggle 2000 None` → not.
  - `a held toggle key flips once` (Review Focus 2): everything `Toggle`; toggles at 1000 then every 33 ms to 3000 → `Everything` shown; a toggle at 3800 → hidden.
  - `a command acts only on switches in its mode`: bindings `On`, fields `Hold`; `toggle 1000 (Some [Bindings])` and `hold 1000 (Some [Bindings])` leave `shown` unchanged; `hold 1000 (Some [Fields; Bindings])` shows `Fields`.
  - `a mode change clears that switch's state`: everything `Toggle`, toggled on; `configure` with everything `On` then `Toggle` → `Everything` hidden.
  - `a held wake shows as hints, a steady one as lenses`: wakes `Hold`: `WakeLenses = false`, `WakeHints = false`; after `hold 1000 None`: `WakeLenses = false`, `WakeHints = true`. Wakes `On`, everything `Hold` held: `WakeLenses = true`, `WakeHints = false`.
  - `everything shows every kind, off ones included`: everything `On`, bindings and fields `Off` → `Writes`, `Bindings`, `Fields`, `Everything`, `WakeLenses` all true.
  - `arguments arrive in three shapes`: `targets None = None`; `targets (Some [||]) = None`; `targets (Some [| JValue "fields" |]) = Some [Fields]`; `targets (Some [| JArray("bindings","FIELDS") |]) = Some [Bindings; Fields]`; `targets (Some [| JValue "bindings"; JValue "nope" |]) = Some [Bindings]`; `targets (Some [| JObject() |]) = None`.
- [ ] **Step 2: Run them** with `--filter-test-case "Server.HintDisplay"`. Expected: they do not compile (no `HintDisplay`).
- [ ] **Step 3: Implement** the types and `ApplyObject`'s `RanvierHints` read in `Config.fs`, and `HintDisplay.fs`. One record per state; `Map`s keyed by `HintSwitch`.
- [ ] **Step 4: Run** `Server.HintDisplay` and `SemanticTokensAndConfig.ConfigUnit`. Expected: pass.
- [ ] **Step 5: Commit** `feat(server): hint display modes, the RanvierHints setting and its state`.

---

### Task 3: Labels and the definitions writes sit in

**Files**
- Modify: `src/Rfs.Reactive/Model.fs`, `src/Rfs.Reactive/Extract.fs`, `src/Rfs.Reactive/Join.fs`, and every test file that builds a `Definition`, `NodeInfo` or `WriteInfo` (`JoinTests.fs` at least).
- Modify: `tests/fixtures/Reactive/Records.fs` (append the local-name case).
- Test: `tests/Rfs.Reactive.Tests/ViewTests.fs`, `RecordTests.fs`, `JoinTests.fs`, `ExtractTests.fs`.

**Interfaces**
- Produces (`Model.fs`):

```fsharp
type Event =
    | …                               // every existing case, unchanged
    /// A local let binds the create at node: its name, for NodeInfo.Label.
    | Named of node: Site * name: string

type Definition = { …; /// The declaration's body: a write inside it sits in this definition. Span: Site }

type NodeInfo =
    { …
      /// The name hints show (design §5.3 Names): the module value, else the field it is first stored into (source
      /// order, without a backing field's @), else the local let, else Name. Name itself is unchanged.
      Label: string }

type WriteInfo = { …; /// The innermost definition whose Span holds At (ruling 1). In: string option }
```

- `Fragment.rebase` moves `Named`'s site and each `Definition.Span`.

- [ ] **Step 1: Append to `Records.fs`:**

```fsharp
let private localOnly () =
    let open' = createSignal false // @rlocal
    createEffect (fun () -> ignore open'.Value) |> ignore // @rlocalRead
```

- [ ] **Step 2: Write the failing tests.**
  - ViewTests `a node is labelled by the field it is stored into`: `(infoOf (nodeAt "vcount")).Label = "Count"`, and its `Name` is still `"signal at line 29"`.
  - ViewTests `a module value's node is labelled by the value`: `@mirror` → `"mirror"`.
  - RecordTests `a local let names its node when no field does`: `@rlocal` → `"open'"`; `@rcount` → `"Count"` (the field wins over `count`).
  - RecordTests `a backing field's @ is dropped`: `@sbox` → `"SB"`.
  - JoinTests `a node with no name keeps its kind and line`: a synthetic fragment with one `Create` at line 5 and no binds → `Label = "signal at line 5"`.
  - ViewTests `a write is in the function that holds it`: `(writeAt "vbump").In = Some "bump"`; `(writeAt "startWrite").In = Some "setup"`.
  - ViewTests `a write in a template value's handler is in the value`: `(writeAt "hiddenWrite").In = Some "hiddenBar"`.
  - JoinTests `a write in no definition is in none`: a synthetic fragment whose only definition's `Span` does not hold the write's `At` → `In = None`.
  - ExtractTests `rebase moves a local name and a definition's span`: rebase a fragment by +3; the `Named` site and the `Span` move by 3.
- [ ] **Step 3: Run them.** Expected: they do not compile.
- [ ] **Step 4: Implement.**
  - `Extract`: `Define` sets `Span` to the body's extent (its range joined with every same-file subexpression's: FCS gives a `Let` only its binding's range, so `body.Range` alone misses the rest of a let-led body), and for a constructor `Name` from `v.DeclaringEntity`'s `DisplayName`. `BindLocal` emits `Named(n, v.DisplayName)` for each `Node n` in the flow.
  - `Join`: labels in the order of the `Label` doc comment. The field source is the `Store` events sorted by their `at` (file, line, column), each value resolved with `p.Resolve`. `In` comes from the definitions of the write's file (ruling 1).
- [ ] **Step 5: Run** the Reactive suite unfiltered. Expected: all pass, `the model holds no compiler objects` included.
- [ ] **Step 6: Commit** `feat(reactive): label nodes and name the definition each write sits in`.

---

### Task 4: Fields

**Files**
- Modify: `src/Rfs.Reactive/Model.fs`, `Extract.fs`, `Join.fs`.
- Modify: `tests/fixtures/ReactiveView/Views.fs`: append ` // @fCount` to line 14, ` // @fHidden` to line 17, ` // @fSpare` to line 18, and ` // @rowBind` to line 48.
- Test: `tests/Rfs.Reactive.Tests/ViewTests.fs`, `RecordTests.fs`, `ExtractTests.fs`.

**Interfaces**
- Produces (`Model.fs`):

```fsharp
type Event =
    | …
    /// A field of a holder entity the file declares, whose type can be a node or a holder.
    | FieldDecl of holder: string * field: string * at: Site

type FieldInfo =
    { Holder: string
      /// The field set's key, as Store names it (a backing field keeps its @).
      Field: string
      Decl: Site
      /// The nodes in the field set (Bound(Field(Holder, Field))), sorted.
      Nodes: Site list
      /// The field set resolves unknown, or a read of (Holder, Field) somewhere in the project was unseen by the
      /// FieldRead rule (Join.fs ResolveIn: unknown holder, holder not a project-built Holder, settable and escaped).
      Unknown: bool }

type ReactiveGraph = { …; /// Every FieldDecl with at least one node, sorted by Decl. Fields: FieldInfo list }
```

- `Fragment.rebase` moves `FieldDecl`'s site.

- [ ] **Step 1: Write the failing tests.**
  - ViewTests `a field lists the nodes stored into it`: the `FieldInfo` with `Holder = "Views.State"`, `Field = "Count"` has `Decl.Line = viewLine "fCount"`, `Nodes = [ nodeAt "vcount" ]`, `Unknown = false`; `Hidden` the same with `@fHidden`/`@vhidden`.
  - ViewTests `a field read through code the graph can't see is unknown`: `Spare` (`@fSpare`) has `Unknown = true` (read in `helper`'s lambda, `@bHelper`).
  - ViewTests `a field that holds no node has no FieldInfo`: none for `Views.Item`.
  - RecordTests `a class's auto-property is a field`: the `FieldInfo` whose `Decl` is on the `@sbox` line has `Nodes = [ node at @sbox ]`.
  - RecordTests `an anonymous record declares no field`: no `FieldInfo` whose `Holder` starts with `{|`.
  - ExtractTests `rebase moves a field declaration`.
- [ ] **Step 2: Run them.** Expected: they do not compile.
- [ ] **Step 3: Implement.**
  - `Extract`: a `Walker` member `FieldsOf(e: FSharpEntity)`, called from `extract`'s `Entity(e, subs)` case before `level subs`, emits `FieldDecl(e.FullName, f.Name, site f.DeclarationLocation)` for each `f` in `e.FSharpFields` with `holderField f = Some _`, when `isHolderEntity e`.
  - `Join`: `Project` records each `(t, f)` for which `ResolveIn`'s `FieldRead` case found `unseen`. After the build, one `FieldInfo` per `FieldDecl` with nonempty `Nodes`.
- [ ] **Step 4: Run** the Reactive suite unfiltered. Expected: all pass.
- [ ] **Step 5: Commit** `feat(reactive): list each holder field's nodes and whether unseen code reads it`.

---

### Task 5: The hint queries and their text

**Files**
- Modify: `src/Rfs.Reactive/Queries.fs`.
- Create: `tests/Rfs.Reactive.Tests/HintTests.fs`, compiled after `QueryTests.fs`, with test list `Reactive.Hints`.

**Interfaces**
- Consumes: `NodeInfo.Label`, `WriteInfo.In`, `ReactiveGraph.Fields`.
- Produces (`Queries.fs`):

```fsharp
type WriteLens = { …; /// One reason per unknown rule that fired (design §5.4), in rule order; empty iff not Unknown. Why: string list }
type WakeLens  = { …; Why: string list }

/// The writes of one definition in one file, or one write in no definition.
type WriteGroup = { In: string option; File: string; Sites: Site list }

type BindingHint = { At: Site; Reads: (string * Site) list; Writes: WriteGroup list; Why: string list }
type FieldHint =
    { Info: FieldInfo; Writes: WriteGroup list; Readers: (NodeKind * Site) list; NotRead: bool; Why: string list }
type SignalHint = { At: Site; Writes: WriteGroup list; Readers: (NodeKind * Site) list; NotRead: bool; Why: string list }

/// One per Binding node created in file, in source order. Reads and Why come from the binding's wake lens.
val bindingHints: ReactiveGraph -> file: string -> BindingHint list
/// One per FieldInfo declared in file, in Decl order.
val fieldHints: ReactiveGraph -> file: string -> FieldHint list
/// One per Signal node created in file (ruling 11).
val signalHints: ReactiveGraph -> file: string -> SignalHint list

module LensText =
    type Detail = { AllNames: bool; Reasons: bool }
    val short: Detail          // { AllNames = false; Reasons = false }
    val full: Detail           // { AllNames = true; Reasons = true }
    val writePartsWith: Detail -> WriteLens -> (string * Site list) list   // writeParts = writePartsWith short
    val wakeWith: Detail -> WakeLens -> string                            // wake = wakeWith short
    /// file: the hint's own file; a site in another file carries its file name.
    val bindingParts: Detail -> file: string -> BindingHint -> (string * Site list) list
    val fieldParts: Detail -> file: string -> FieldHint -> (string * Site list) list
    val signalParts: Detail -> file: string -> SignalHint -> (string * Site list) list
    val text: (string * Site list) list -> string
```

- The reasons, rule by rule (strings from §5.4, plus ruling 3):
  - a write's `TargetUnknown`, or a reached site with no `NodeInfo`: `the target may be a signal the graph can't name`;
  - `not graph.Complete`: `part of the project can't be analysed`;
  - a node that `Escapes`: ``` `<Label>` is passed to code the graph can't see ```;
  - a node with `UnknownReaders`: ``` `<Label>` may be read where the graph can't see ```;
  - a computation with `ReadsUnknown`: `it reads a value the graph can't resolve`;
  - a field with `Unknown`: ``` `<Field without @>` may hold a signal from code the graph can't see ```.
- A field or signal hint is unknown when its field is `Unknown`, the graph is not complete, or a node `Escapes` or has `UnknownReaders`. `NotRead` = no readers and not unknown.

- [ ] **Step 1: Write the failing tests** on the view fixture (`Join.build (Fixture.viewFragments ())`), each `text (… short "Views.fs" …)` unless named:
  - `a binding names what it reads and what wakes it`: `@bText` → `reads Count · woken by bump (:40)`.
  - `a binding nothing writes says so`: `@bAttr` → `reads Hidden · nothing writes it`.
  - `a binding that reads no signal says so`: `@rowBind` → `reads no signal`.
  - `an unknown binding withholds nothing writes it`: `@pubBind` ends with ` + unknown` and does not contain `nothing writes`.
  - `a field names its writes and counts its readers`: `@fCount` → `written in bump (:40) · read by 2 bindings`; `@fHidden` → `never written · read by 1 binding`; `@fSpare` → `written in spareWrite (:43) + unknown`.
  - `everything spells out the reasons`: `@fSpare` under `full` contains ``` + unknown: `Spare` may be read where the graph can't see ``` and ``` `Spare` may hold a signal from code the graph can't see ```; the write lens at `@poke` under `full` ends with ``` `lone` is passed to code the graph can't see ```.
  - `a signal's creation line reads as a field does`: the signal hint at `@vhidden` → `read by 1 binding · never written`.
  - `the links go to the sites`: in `bindingParts short` of `@bText`, the part `Count` lists `[ nodeAt "vcount" ]` and `bump (:40)` lists the write at `@vbump`.
  - `every unknown has a reason`: for every write lens and wake lens of every file of both fixtures, `Unknown = not Why.IsEmpty`.
  - `today's text is unchanged`: for every write lens and wake lens of both fixtures, `writeParts = writePartsWith short` and `wake = wakeWith short`; and every existing `QueryTests` case passes unedited.
  - `names past three become +N more, and the tooltip has them all` (Review Focus 5): a hand-built `BindingHint` with one read and five groups (`a` to `e`, `e` in `State.fs` at lines 40 and 41) gives, under `short`, `reads X · woken by a (:1), b (:2), c (:3) +2 more`, the `+2 more` part listing all six sites; under `{ AllNames = true; Reasons = false }` it ends `d (:4), e (State.fs:40, State.fs:41)`.
  - `sites in no definition stand alone`: a group with `In = None` and one site at line 28 reads `:28`.
- [ ] **Step 2: Run** `Reactive.Hints`. Expected: they do not compile.
- [ ] **Step 3: Implement.** `Why` is computed beside `Unknown` in `writeLens` and `wakeLens`, by the same tests, so the two cannot disagree. Groups are ordered by their first site.
- [ ] **Step 4: Run** the Reactive suite unfiltered. Expected: all pass.
- [ ] **Step 5: Commit** `feat(reactive): binding, field and signal hints, and the reasons behind unknown`.

---

### Task 6: The server: commands, modes and the new hints

**Files**
- Modify: `src/Rfs.Server/Server.fs`, `src/Rfs.Server/Features/RanvierHints.fs`, `src/Rfs.Server/Features/CodeLens.fs`.
- Test: `tests/Rfs.Server.Tests/ReactiveServiceTests.fs` (new cases in `Server.Reactive`).

**Interfaces**
- Consumes: Task 2's `HintDisplay` and `HintShown`; Task 5's queries and `LensText`.
- Produces:

```fsharp
// RanvierHints.fs, both NoInlining
val hints: ReactiveService -> ProjectGraph -> path: string -> lines: string[] -> Range -> HintShown -> InlayHint[]
val hintTexts: ReactiveService -> ProjectGraph -> path: string -> HintShown -> (int * string) list
// CodeLens.fs
val ranvierTitles: ReactiveService -> ProjectGraph -> path: string -> HintShown -> (int * string) list
val lenses: FSharpConfig -> ReactiveService option -> HintShown -> ProjectGraph -> path: string -> CancellationToken -> Task<CodeLens[] option>
val resolve: References.Scope -> (string -> ProjectGraph list) -> ReactiveService option -> full: bool -> CodeLens -> CancellationToken -> Task<CodeLens>
```

- `hints`: write hints when `Writes` (with `writePartsWith (if Everything then full else short)`); binding hints when `Bindings`; wake hints when `WakeHints`; field hints when `Fields`; signal hints when `Everything`. Each new hint's `Tooltip = Some(U2.C1 (text (parts { AllNames = true; Reasons = shown.Everything })))`; write hints keep `Tooltip = None`. Sorted by line, then kind in the order of Global Constraints, then column.
- `ranvierTitled` gives the wake lenses only when `WakeLenses`. `Server.fs`'s `lensTitlesOf` and `hintTextsOf` take the `HintShown` too, so the told sets count only what shows.
- Server:
  - `InitializeResult.Capabilities.ExecuteCommandProvider = Some { Commands = [| "ranvier.hold"; "ranvier.toggle" |]; WorkDoneProgress = None }`.
  - The display lives in `let mutable display` under `displayGate`; `shown` is read with `Volatile.Read`. `updateConfig` calls `HintDisplay.configure` when `RanvierHints` changed.
  - `WorkspaceExecuteCommand`: with no `ReactiveService`, answer `null`. Otherwise, under `displayGate`: `expire now`, then `hold`/`toggle now (targets p.Arguments)`; when `shown` changed, start the redraw (ruling 9); set the one `System.Threading.Timer` (created on the first hold) to `nextExpiry`. Answer `null` at once.
  - The timer's callback: `expire now`, redraw if `shown` changed, reset to `nextExpiry`. `switchReactive` off disposes the timer and resets the display to `initial config.RanvierHints`.
  - `now` is `Environment.TickCount64`.

- [ ] **Step 1: Write the failing tests** (view fixture, `startSessionWith viewDir [ viewProject ] true enable`, `openAndSettle s [ views ]`; config through `s.Server.UpdateConfig(JObject(JProperty("RanvierHints", …)))`; commands through `s.Lsp.Request("workspace/executeCommand", …)`):
  - `the commands are advertised`: the initialize result's `capabilities.executeCommandProvider.commands` = `["ranvier.hold"; "ranvier.toggle"]`.
  - `by default a binding line has no hint`: `hintsAt s views "@bText"` is empty, and `hintAt s views "@vbump"` is the write hint.
  - `bindings on gives binding hints with links and a tooltip`: `bindings: "on"`; `hintText` at `@bText` = `reads Count · woken by bump (:40)`; its tooltip the same; `locationsOf hint "Count"` points at the `@vcount` line.
  - `fields on gives field hints`: `fields: "on"`; `@fCount`, `@fHidden`, `@fSpare` as in Task 5.
  - `one line's hints come in order`: `bindings: "on"`; at `@mirrorWrite` the write hint comes before the binding hint.
  - `a toggle shows everything and hides it again`: `everything: "toggle"`; `ranvier.toggle ["everything"]` → the hint refresh count rises; `@bAttr` = `reads Hidden · nothing writes it`; a signal hint at `@vhidden`; after 800 ms, `ranvier.toggle ["everything"]` → refresh, and `@bAttr` has no hint.
  - `a held toggle key flips once` (Review Focus 2): `everything: "toggle"`, `holdDelayMs: 300`; 20 toggles 30 ms apart → `@bAttr` has its hint.
  - `a hold shows its switches until the presses stop`: `bindings: "hold"`, `holdDelayMs: 300`; holds every 30 ms for 600 ms → right after the last, `@bText` has its hint; 1 s after the last → a refresh came and `@bText` has none.
  - `held wakes show as hints and never as lenses`: `wakes: "hold"`; no `ranvierWake` lens in `lensesOf s views`; after one hold, a hint starting `woken by` on the `@mirrorEffect` line, and still no `ranvierWake` lens.
  - `a command for a switch in another mode sends nothing`: `bindings: "on"`; after `ranvier.toggle ["bindings"]` and `ranvier.hold ["bindings"]`, `settledHintRefreshes` is what it was before.
  - `an edit after a toggle keeps the display` (Review Focus 4): toggle everything on; append a line to `Views.fs`; once settled, `@bAttr` still has its hint.
  - `turning it off during a hold leaves no timer behind` (Review Focus 3): `bindings: "hold"`, `holdDelayMs: 300`; one hold; turn the analysis off; once the refreshes settle, wait 1 s: the count has not moved.
  - `with the analysis off the commands change nothing`: no `enable`; both commands answer `null` and the client gets no refresh.
- [ ] **Step 2: Run them.** Expected: fail (no commands, no new hints).
- [ ] **Step 3: Implement** as in the Interfaces block. `onGraph` takes the `shown` it computes with (ruling 9).
- [ ] **Step 4: Run** `Server.Reactive` and `Server.HintDisplay` unfiltered, then the Server suite through `server-chunks.ps1`. Expected: all pass; every pre-existing `Server.Reactive` case unchanged.
- [ ] **Step 5: Commit** `feat(server): ranvier.hold and ranvier.toggle, and binding, field and signal hints`.

---

### Task 7: Docs, the off measurement and the final gate

**Files**
- Modify: `README.md` (the section "Ranvier analysis (opt-in)" and the configuration table).
- Create: `results/reactive/hint-display.md`.

- [ ] **Step 1: README.**
  - In "Ranvier analysis (opt-in)": the binding and field hints with the `Views.fs` examples of §5.3; the five switches and four modes; `everything`; the two commands and their arguments; the `keybindings.json` snippet of §5.2 with Task 1's keys; that a hold key must repeat (a letter with modifiers) and must not include Ctrl+Alt when `editor.inlayHints.enabled` is `onUnlessPressed` or `offUnlessPressed`; that a held toggle key flips once; and the recommendation `"editor.inlayHints.maximumLength": 0` for F#.
  - The configuration table gains a `RanvierHints` row: `object`, default `{ writes: on, wakes: on, bindings: off, fields: off, everything: off, holdDelayMs: 700 }`.
- [ ] **Step 2: The off measurement** (ruling 10). The built server, the option off, a scripted client on a copy of the view fixture in `<scratchpad>\hintoff\`: initialize, open `Views.fs`, wait for publish, send both commands, one `textDocument/inlayHint` and one `textDocument/codeLens`. Then `dotnet-dump collect --type Mini` and `clrmodules`. Expected: `Rfs.Reactive.dll` not loaded. Record the module counts, measured here.
- [ ] **Step 3: The full gate.** `<scratchpad>\gate-017.ps1` (Reactive, Server in chunks, Decl, Harness, Checkpoint, Agent, Lsp, unfiltered). Record each suite's count in `hint-display.md`, measured here.
- [ ] **Step 4: Rebuild the example** for the owner, uncommitted: copy the built server to `<scratchpad>\example017\server\`, and add to both `.code-workspace` files `"editor.inlayHints.maximumLength": 0` and `"FSharp.ranvierHints": { "bindings": "hold", "fields": "hold", "everything": "toggle" }`.
- [ ] **Step 5: Commit** `docs: binding and field hints, and the hint display modes`.
