# Ranvier Analysis: Binding and Field Hints, and Hint Display Modes Design

**Date:** 2026-11-29
**Status:** Approved by the owner, 2026-11-30
**Repository:** `ranvier-fsharp`, branch `feat/ranvier-hint-display` (base: a511cab, release 0.1.7)
**Builds on:** `docs/specs/2026-11-27-ranvier-reactive-graph-design.md` (the *base spec*) and
`docs/specs/2026-11-28-ranvier-records-and-view-bindings-design.md` (the *records spec*). Every constraint, invariant
and anti-goal there still holds; this document names only what changes.

---

## 1. Intent & Why

With the analysis on, the owner opened the `Reactive` and `ReactiveView` fixtures as an example and looked at `bar` in
`Views.fs`: eleven binding lines that carry nothing. The graph already knows what each binding reads (11 Binding nodes,
11 reader edges in the 0.1.7 probe), and it already follows signals through record fields (records spec), but the editor
shows none of it. Writes get a hint, memos and effects get a wake lens, and a binding or a field of `State` gets nothing.

The owner wants two new things to see, each only when asked for:

1. **On a binding line:** which signals it reads, and which writes wake it.
2. **On a record field that holds signals:** the same, for the signals stored in that field.

And the owner wants control over how much is on screen: every Ranvier hint and lens kind, old and new, can be always
on, shown only while a key or combo is held, or switched on and off by a key or combo. One more level, "everything",
shows all of it at once, for anyone who wants it. None of the new display is on by default.

The earlier AstroShowcase report ("there's like 2 hints and they all say 0 and unknown") is the reason the new hints
name things rather than count them.

## 2. Goals, Non-Goals & Anti-Goals

### Goals

1. **G1, binding hints.** Each Binding node (a Ranvier.View binding lambda, or a Ranvier 0.2.6 bridge) gets an
   end-of-line inlay hint naming the signals it reads and the writes that wake it (§5.3).
2. **G2, field hints.** Each field of a project record or class whose field set holds a node gets an end-of-line inlay
   hint on its declaration line: where its signals are written, and what reads them (§5.3).
3. **G3, display modes.** Each of five switches (`writes`, `wakes`, `bindings`, `fields`, `everything`) has a mode:
   `off`, `on`, `hold` or `toggle`. Hold and toggle are driven by keys the owner chooses (§5.1, §5.2).
4. **G4, everything.** The `everything` switch, when it shows, shows every kind (whatever its own mode), lists every
   name, spells out why each `+ unknown` is unknown, and adds a hint on each signal's creation line (§5.4).
5. **G5, names.** Signals are named by their `let` name or their field name, writes by the function they sit in plus a
   line number. Up to 3 of each are named, then `+N more`. Each name links to its site (§5.3).

### Non-Goals

- A VS Code extension, or any client code. Ionide stays the client (§3).
- Default keybindings. A language server cannot contribute keybindings; the README gives a snippet to paste (§5.6).
- Keeping toggle state across server restarts.
- Changing the text of today's write hints and wake lenses when `everything` is not showing.
- Hovers, Rider and Visual Studio.

### Anti-Goals (failure even if it works)

- **Clutter by default.** With only `"FSharp.ranvierAnalysis": true`, the editor shows exactly what 0.1.7 shows.
- **A confident wrong answer.** "nothing writes it" or "reads no signal" only when the graph proves it; otherwise
  `+ unknown`, as the base spec requires of every lens.
- **Code that moves while a key is held.** Anything shown by a hold is an end-of-line hint, never a code lens (§5.2).
- **Cost while the analysis is off.** `Rfs.Reactive.dll` is never loaded, the commands do nothing, no timer runs.
- **A hold that flickers or sticks.** The spike (§7, step 1) gates the hold design on the owner's machine.

## 3. Constraints

- **The client is Ionide 8.1.0, unchanged.** Checked in its bundled `fsharp.js`:
  - `synchronize.configurationSection` is `FSharp`, so any `FSharp.*` setting reaches the server through
    `workspace/didChangeConfiguration`, as `FSharp.ranvierAnalysis` does today.
  - vscode-languageclient's `ExecuteCommandFeature` is registered, and it calls `vscode.commands.registerCommand` for
    each command in the server's `executeCommandProvider`. Such a command can be bound in `keybindings.json`, with
    `args`, like any VS Code command.
- **VS Code gives no key-up event** to extensions or language clients. A held key arrives as repeated key presses: one
  press, a pause of the OS repeat delay (Windows default about 500 ms, settable from 250 to 1000 ms), then about 30
  presses a second. Hold is built from that (§5.2). A bare modifier combo (Ctrl+Alt alone) does not repeat and cannot be
  a hold key.
- **VS Code's own `editor.inlayHints.enabled`** (`offUnlessPressed`, `onUnlessPressed`) still applies on top, as the
  README says today. A kind in mode `on` therefore also follows VS Code's fixed Ctrl+Alt hold, with no work here.
- **VS Code's press mode starts on Ctrl+Alt alone.** With `onUnlessPressed` or `offUnlessPressed`, any key combo that
  includes Ctrl+Alt hides or shows every inlay hint before its last key arrives. Hold and toggle keys here avoid
  Ctrl+Alt (§5.2).
- **VS Code truncates inlay hints:** `editor.inlayHints.maximumLength` (default 43) cuts the combined hint text of one
  line. Today's longest write hints already pass it. §5.3 says how the new hints live with it.
- **A code lens takes a line of its own;** an inlay hint does not. Showing or hiding lenses moves the code below them.
- **The links use the existing command,** `fsharp.showReferences` (`CodeLens.ranvierCommand`), as the write hints do.
- **Every base-spec invariant:** "may" counts, `+ unknown` for what the graph cannot see, warnings only for proven
  hazards, the reactive worker's thread rules.

## 4. Approaches

The owner chose **A**.

- **A. Keys the owner picks; the server keeps what is shown (chosen).** Each switch has a mode. The server offers
  `ranvier.hold` and `ranvier.toggle`, bound to any keys in `keybindings.json`. Toggle is exact. Hold works from key
  repeat: the server shows on the first press and hides when the presses stop. It costs a short delay on release and
  needs a combo that repeats; it is the only approach with the owner's own keys and with one kind held at a time. It
  works in any editor that can send `workspace/executeCommand`, Neovim included.
- **B. VS Code's own hold.** `"[fsharp]": { "editor.inlayHints.enabled": "offUnlessPressed" }`, with toggle from the
  server. No lag, but the key is always Ctrl+Alt, it holds every F# inlay hint at once (type hints too), and code lenses
  cannot take part. Not chosen, but it keeps working on top of A for kinds in mode `on`.
- **Dropped: a VS Code extension.** Extensions get no key-up event either, so it would not improve hold, and it would
  be one more thing to publish.

## 5. Design

### 5.1 Settings

A new object setting, `RanvierHints` (`"FSharp.ranvierHints"` in VS Code), read by `FSharpConfig` as the other nested
objects are (`LineLens`, `CodeLenses`). An absent key keeps its current value; an unknown key or mode is ignored and
logged once to stderr.

```jsonc
"FSharp.ranvierAnalysis": true,
"FSharp.ranvierHints": {
  "writes": "on",          // off | on | hold | toggle
  "wakes": "on",
  "bindings": "off",
  "fields": "off",
  "everything": "off",
  "holdDelayMs": 700       // how long the first press of a hold lasts before the key starts to repeat
}
```

The values above are the defaults: today's display, and nothing new. `RanvierAnalysis` stays the master switch; while
it is off no Ranvier hint or lens shows, whatever `RanvierHints` says.

The modes:

| Mode | Shown when |
|------|------------|
| `off` | never, unless `everything` is showing |
| `on` | always |
| `hold` | while a `ranvier.hold` for it lasts (§5.2) |
| `toggle` | after an odd number of `ranvier.toggle` presses; starts hidden, and again when its mode changes |

### 5.2 Commands, hold and toggle

The server advertises `executeCommandProvider.commands = [ "ranvier.hold"; "ranvier.toggle" ]` and implements
`workspace/executeCommand` (today `notImplemented`, `Server.fs:1399`).

- **Arguments.** None, or switch names: a string, an array of strings, or VS Code's form of `"args"` (the args value as
  the first argument). `ranvier.hold` acts on the named switches whose mode is `hold`, or on every switch in mode
  `hold` when none is named; `ranvier.toggle` likewise for `toggle`. A named switch in another mode is ignored.
- **The answer** comes at once, with `null`. The command never waits for the graph.
- **Hold timing,** per switch, with the time of each press:
  - a press while the switch is not held shows it and sets its hide time to `holdDelayMs` after the press;
  - a press while it is held (a repeat) sets its hide time to `max(200 ms, 3 × the gap since the previous press)`
    after the press, capped at `holdDelayMs`;
  - at the hide time, with no newer press, the switch hides.

  So a held key hides about 200 ms after release once it has started to repeat, and a quick tap shows for about
  `holdDelayMs`. One timer serves all switches, set to the nearest hide time. The 700 ms and 200 ms come from the
  spike (`results/reactive/hold-spike.md`): first repeats at 489–511 ms, repeat gaps up to 61 ms.
- **Toggle** flips the switch's shown state on each press.
- **Redraw.** When the set of shown switches changes, the server sends `workspace/inlayHint/refresh`, and
  `workspace/codeLens/refresh` when wake lenses are affected, through the existing `askForHints`/`askForLenses`, and
  brings its told sets (`hintTexts`, `lensTitles`, `Server.fs:123-126`) up to date so the graph-driven refresh logic
  keeps working. A press that changes nothing sends nothing; a hold sends two redraws, at the first press and at release.
- **Wakes under a hold.** A wake shows as a code lens, except while it shows only because of a hold (`wakes` held, or
  `everything` held), when it shows as an end-of-line hint with the lens's text. Code never moves under a hold.
- **While the analysis is off** both commands return `null` and change nothing. The display state (modes, toggles,
  hold times) lives in `Rfs.Server`, in a module that names no `Rfs.Reactive` type.

`keybindings.json` for the owner's example, in the README. The keys avoid Ctrl+Alt (§3); the spike confirms they are
free in a default VS Code on Windows, or picks others:

```jsonc
{ "key": "alt+b", "command": "ranvier.hold",   "args": ["bindings", "fields"], "when": "editorLangId == fsharp" },
{ "key": "alt+n", "command": "ranvier.toggle", "args": ["everything"],         "when": "editorLangId == fsharp" }
```

The README says a hold key must repeat (a letter with modifiers, not modifiers alone) and must not include Ctrl+Alt
when `editor.inlayHints.enabled` is `onUnlessPressed` or `offUnlessPressed`. A held toggle key's repeats are ignored:
`ranvier.toggle` flips once per press, where a press is one that comes more than `holdDelayMs` after the previous one.

### 5.3 What the new hints say

Approved with the owner on `Views.fs`:

```fsharp
type State =
    { Count: Signal<int>       ‹ written in bump (:40) · read by 2 bindings ›
      Hidden: Signal<bool>     ‹ never written · read by 1 binding ›
      Spare: Signal<int>       ‹ written in spareWrite (:43) + unknown ›

let private bar: TemplateView<State> =
    div () {
        span () { fun (s: State) -> string s.Count.Value }     ‹ reads Count · woken by bump (:40) ›
        button (button.disabled (fun (s: State) -> s.Hidden.Value)) { "x" }   ‹ reads Hidden · nothing writes it ›
```

**Binding hint**, at the end of the binding's last line. The data is the wake lens's (`Queries.wakeLens`, `Queries.fs:172`; `wakeLenses`,
`Queries.fs:212`, skips bindings today): the writable nodes upstream, the writes that target them, and its unknown rule.

- `reads <signals> · woken by <write sites>`, then ` + unknown` when the wake-lens rule says unknown.
- No write targets the signals: `reads <signals> · nothing writes it`.
- No signal upstream: `reads no signal` (with ` + unknown` when the binding reads something unresolved).

**Field hint**, at the end of the field's declaration line, for each field whose field set holds at least one node.
The data: the nodes in the field set (every value the project stores into that field of any value of the type), the
writes that target them, and their direct readers in `ReactiveGraph.Readers`, counted by kind.

- `written in <write sites> · read by <readers>`, then ` + unknown` when the field set may hold values from unseen code
  or the wake-lens or write-hint rules say unknown for its nodes.
- No write: `never written · read by <readers>`. No reader: `… · wakes nothing`, only when the graph proves it; when its
  nodes may have unseen readers and none is known, the read part is left out (`written in spareWrite (:43) + unknown`).
- `holds N signals · ` goes first when the set holds more than one node.
- A field that holds no writable node (only memos) has no written part: `read by <readers>`.
- `<readers>`: `2 bindings`, `1 effect`, `1 memo`, joined with `, `.

**Names**, in the binding and field hints:

- A signal is named by its module value name (`NodeInfo.Name` today), else by its field name when the project stores it
  into a field (`Count`, the first store in source order), else by the local `let` it is created into (`let open' =
  createSignal false` names it `open'`), else as today (`signal at line 83`). The field name wins over a local name
  because bindings read it by the field (`s.Count.Value`). A backing field's `@` is dropped.
- A write site is named by the innermost project definition that holds it, with its line: `bump (:40)`. Module values
  count as definitions, so a write in a handler of `let private controls: TemplateView<State> = …` is
  `controls (:1100)`, and so does the `[<EntryPoint>]` function. Two sites in one definition share the name:
  `bump (:40, :41)`. A site in no definition is its line alone: `:28`. A site in another file adds the file's name:
  `bump (State.fs:40)`.
- Up to 3 names, then `+N more`. Each name links to its site, and `+N more` links to the whole list, through
  `fsharp.showReferences`.

**Truncation** (`editor.inlayHints.maximumLength`, §3):

- Each new hint's tooltip holds its full text, with every name and, under §5.4, the reasons, so hovering a cut hint
  shows all of it.
- Names come before counts and before `+ unknown`, so a cut hint keeps the names.
- The README recommends `"editor.inlayHints.maximumLength": 0` for F# with the new kinds on, and the example workspace
  sets it.

### 5.4 Everything

When the `everything` switch shows:

- every kind shows, whatever its own mode, `off` included;
- every name is listed, with no `+N more`;
- each `+ unknown` becomes `+ unknown: <reasons>`, joined with `; `. The reasons follow the rules that set
  `WriteLens.Unknown` and `WakeLens.Unknown` today (`Queries.fs:143-147`, `:196-200`), one per rule that fired:
  - a target is unnamed: `the target may be a signal the graph can't name`;
  - the graph is incomplete: `part of the project can't be analysed`;
  - a node escapes: `` `lone` is passed to code the graph can't see ``;
  - a node has unseen readers: `` `Spare` may be read where the graph can't see ``;
  - a computation reads something unresolved: `it reads a value the graph can't resolve`;
- each signal's creation line gets a hint: `read by <readers> · written in <write sites>`, with the field-hint rules.

Today's write hints and wake lenses keep their text, apart from the reasons.

### 5.5 The graph and query additions (`Rfs.Reactive`)

- **`Event.FieldDecl of holder: string * field: string * at: Site`.** Extract emits one for each field of each holder
  entity the file declares (`isHolderEntity`, `Extract.fs:243`), whose type can be a node or a holder, at the field's
  `DeclarationLocation`, with `typeKey` as the holder. `Fragment.rebase` moves its site. Anonymous records declare
  nothing and get no field hint.
- **`ReactiveGraph.Fields: FieldInfo list`**, `{ Holder; Field; Decl: Site; Nodes: Site list; Unknown: bool }`. Join
  fills `Nodes` from the field set (`Bound(Field(t, f))`, as `FieldRead` resolves it, `Join.fs:277`). `Unknown` is
  true when the field set itself resolves unknown, or when any read of (T, F) in the project is unseen by the
  `FieldRead` rule (`Join.fs:289-292`: an unknown holder, a holder that is not a project-built T, or a settable field of
  an escaped T). Values of T that outside code builds but the project never reads do not reach any binding the hint
  describes, so they do not make it unknown. On `Views.fs` this leaves `Count` and `Hidden` without `+ unknown`, as
  approved.
- **`NodeInfo.Label: string`**, the name the hints show (§5.3 Names). `NodeInfo.Name` keeps its meaning, so diagnostic
  text does not change. Extract records the local `let` name on the create it binds.
- **`WriteInfo.In: string option`**, the name of the innermost project definition that holds the write (§5.3 Names).
  Extract records the enclosing module value for code walked under `ModuleInit` (`Extract.fs:3087-3090`), which has no
  `Body` frame, and the entry point's name.
- **Queries:** `bindingHints`, `fieldHints` and `signalHints` (for §5.4), each per file in source order, and an
  `unknownWhy` for writes, wakes, bindings and fields. `LensText` gains their text, with a `full` flag for §5.4.

### 5.6 Server and docs (`Rfs.Server`, README)

- `RanvierHints.hints` adds the binding, field and (under §5.4) signal hints, and wake hints under a hold, for the
  switches that show; the code lens handler drops the wake lenses unless `wakes` shows as lenses. `hintTextsOf` and
  `lensTitlesOf` count only what shows.
- The ordering on one line: write, binding, wake, field, signal creation.
- The README section "Ranvier analysis (opt-in)" describes the new hints, the modes, the commands and the snippet in
  §5.2; the configuration table gains `RanvierHints`.

## 6. Decided by the Owner, and Calls Made Here

**Decided by the owner:**

- A binding line, or a signal field of a record, shows which signals it reads and which writes wake it.
- The playback in §5.3 and §5.4 ("Looks right"): names rather than counts, a field covers every signal stored in it and
  says what reads them, unknowns stay honest, both new kinds off by default, and what `everything` shows.
- Approach A: the owner's own keys, a mode per switch, hold built from key repeat.

**Calls made here (the owner can overturn any):**

- Wakes show as end-of-line hints while only a hold shows them, so code does not move.
- The setting is one object, `FSharp.ranvierHints`; its defaults are today's display.
- The hold timing in §5.2: `holdDelayMs` = 700 and a 200 ms repeat floor, fixed from the spike's numbers.
- Toggles start hidden and are not kept across restarts.
- `everything` shows kinds that are `off` too.
- Field hints cover class fields as well as record fields (the same holder rule as the records spec).
- `NodeInfo.Label` is added rather than changing `NodeInfo.Name`, so hazard messages keep their wording.
- Up to 3 names before `+N more`; write sites grouped by definition.
- Local `let` signals are named, and a field name wins over a local name.
- Writes in module values (template values' handlers) and in the entry point are named by them.
- A field hint is unknown by the reads of that field in the project, not by whether its type is public (§5.5).
- Truncation: full text in each new hint's tooltip, names first, and a README recommendation of
  `editor.inlayHints.maximumLength: 0`.
- Example keys `alt+b` (hold) and `alt+n` (toggle), avoiding Ctrl+Alt; a held toggle key flips once.

## 7. Left to the Builder

1. **Spike first, on the owner's machine:** a throwaway server build that logs each `ranvier.hold` arrival with a
   timestamp. Hold `alt+b` in VS Code with Ionide and read the gaps: the first repeat's delay and the repeat
   interval. Confirm the commands appear in Ionide's command list. The timing in §5.2 is fixed from those numbers.
2. How the display change reaches the graph thread (post to it, or reset the told sets and refresh at once), keeping
   the `hintTexts`/`lensTitles` thread rules.
3. The JSON shapes `workspace/executeCommand` arguments arrive in, beyond the three in §5.2, if any.
4. Test names and fixtures: `Views.fs` and `Records.fs` already cover the cases in §5.3. The display state is a pure
   module with an injected clock, so its rules are unit tests; the server tests drive `ranvier.toggle` and
   `ranvier.hold` through the test client and check the refresh requests and the hints returned. The off test checks
   that `Rfs.Reactive.dll` stays unloaded after both commands.
