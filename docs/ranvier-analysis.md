# Ranvier analysis (opt-in)

A feature of the [`ranvierautocomplete`](ranvierautocomplete.md) language server. The [Ranvier for F#](../editors/vscode/README.md) VS Code extension draws the graph it finds.

For code that uses the Ranvier reactive library, the server can read the graph the code builds from the compiler's typed tree, without running it. It is off by default. While it is off the server starts no worker thread, extracts nothing, and adds no lenses, inlay hints or diagnostics. Turn it on with the `RanvierAnalysis` key (`"FSharp.ranvierAnalysis": true` in VS Code) or the `--ranvier-analysis` CLI flag. The key can be switched while the server runs. Only projects with a `Ranvier.dll` reference are analysed.

- On each signal write, an inlay hint at the end of the write's last line shows what the write may run, for example `may run 2 effects · updates 3 bindings · via 3 memos · at end of batch`, or `wakes nothing`. Clicking the effects part or the bindings part lists them.
  - The hint counts effects, and as bindings both Ranvier.View bindings and Ranvier's bridges (below).
  - The Ranvier hints come while the analysis is on, whatever `FSharp.inlayHints.typeAnnotations` and `FSharp.inlayHints.parameterNames` say. VS Code's own `editor.inlayHints.enabled` still applies.
- On each effect and memo, a code lens shows what can wake it, for example `woken by 3 signals · 7 write sites`. Clicking it lists the write sites.
  - A line that carries a Ranvier lens gets no signature or references lens.
  - With `"FSharp.lineLens.enabled": "replaceCodeLens"`, the Ranvier lenses are kept.
- Either text ends in `+ unknown` when part of the path runs through code the graph cannot see, such as a library without Ranvier attributes.
- Two more kinds, off by default (see [Which Ranvier hints show](#which-ranvier-hints-show)): on each binding, a hint at the end of its last line says what it reads and what can wake it; on each record or class field that holds a node, a hint at the end of its line says where it is written and what reads it. On the test fixture `tests/fixtures/ReactiveView/Views.fs` (hints shown in `‹ ›`):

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

  A signal is named by its module value, else the field it is stored into, else the local `let` it is created into. A write site is named by the definition that holds it, with its line. Up to three names show, then `+N more`; each name links to its site.
- Signals held in record and class fields are followed by the field's type. A write through `s.Count` names the signal stored in that field of that type, and says `+ unknown` where the record may come from code the graph cannot see, for example a public function's parameter.
- Ranvier 0.2.5's `MemoTable` is modelled, `memoTable { }` included. A table is one memo node for all its keys:
  - its compute body, `weigh` and `stampOf` are its reads, and `onCycle` runs untracked;
  - `Get`, `TryGet`, `TryGetExisting`, `MemoTable.get`, `MemoTable.tryGet` and the
    `MemoTable.at`/`tryAt` descriptors read it, and so do 0.2.7's `TryRead`, `TryGetValue` and
    `MemoTable.tryRead`. Each is a "may" read, since a key's slot reads only what the body reads
    for that key and compares what it computes;
  - a table's read of itself through `let rec` adds nothing, and `let! k = memoTable.key` followed by `return` runs the return untracked, as Ranvier does.

  A `memoTable` without a budget does not compile, and the builder's members called by hand stay unknown.
- Ranvier 0.2.6's ports and bridges are modelled:
  - a `SignalPort` is its signal. `CreatePort`, `Signal.createPort`, `SignalPort.signal` and `port.Signal` all name the signal, and a port in a field or a parameter is followed as a signal is. `ResolvePort` and `bridge target` name the signal only when `target` is typed as a `Signal` or a `SignalPort`: a class of yours may implement `ISignalTarget` with a `ResolvePort` of its own, so through any other static type they stay unknown. That includes a real signal passed through an `ISignalTarget` or generic `#ISignalTarget` parameter, which then counts as escaping;
  - `Post`, `Signal.post` and `SignalPort.post` are writes, with the hint, the lens, `RVR001` and `RVR003` of a write of `Value`. Off the graph's thread a post is queued and may flush with later writes, and the analysis cannot see the thread, so it never warns `RVR002` on a pair that includes a post;
  - `bindSignalTo`, `bindMemoTo`, `SignalPort.bindSignal` and `SignalPort.bindMemo` make a binding, as Ranvier does, that reads the source and posts its value to the target. A write that reaches one counts it among the bindings it updates, and a bridge has no code lens. A memo's bridge posts only some of the time, as does `bridge target { }`, an effect that reads its `let!` sources, runs a `return` after a `let!` untracked, and posts what its body returns. `node` and `comparer` are modelled.

  A `bridge` with `debounce`, `throttle`, `throttleFirst`, `throttleLast` or `clock` stays unknown, as `memo` and `effect` with them do. So do the builder's members and its runtime (`Ranvier.Internal.BridgeRunner`) called by hand.
- Ranvier.View bindings (the lambdas of a template that read signals), handlers, setup functions and props are modelled for these releases only:
  - Ranvier.View and Ranvier.View.Dom 0.2.0 to 0.9.0, the typed SVG attribute members of 0.9.0 (`circle.r`, `circle.fill`) included;
  - Ranvier.Css 0.1.1, 0.2.0, 0.3.0 and 0.3.1;
  - Ranvier.Css.View 0.1.1 to 0.3.2;
  - Ranvier.View.WebCore.Hmr 0.1.3 to 0.1.10 and 0.2.0 to 0.5.0, together with Ranvier.View 0.2.0 to 0.9.0.

  Any other release is unmodelled: the graph says unknown for what it would have seen, never a confident verdict.

  Ranvier.View 0.8.0 and 0.9.0 need Ranvier 0.2.7, which is modelled (next item).
- Ranvier's own API is modelled at 0.2.6 and 0.2.7, in one table: the same code gets the same
  verdict in a project on either release. Each change 0.2.7 makes is read as its 0.2.6
  counterpart:

  | At 0.2.7 | Read as |
  |---|---|
  | `Signal.update f s`, the function first | 0.2.6's `Signal.update s f`: the write's target is the argument typed `Signal` |
  | `TryGet`, `MemoTable.tryGet` and `TryGetValue`, which give a `voption` | 0.2.6's `TryGetExisting`: a "may" read of the table |
  | `TryRead` and `MemoTable.tryRead`, which give a `Reading` | 0.2.6's `TryGet` and `MemoTable.tryGet`: a "may" read of the table |
  | `let!` of any source, not only one typed `IReactive` | a read of the source, in every node builder, `row` and `memoTable` included |
  | `and!` of two sources of different kinds (a `MergedPair`), and the `RowPair` and `TablePair` carriers | a read of both sources, as 0.2.6's `MergedReactive`, `RowInput` and `TableInput` |
  | `asyncMemo`'s `comparer`, `createAsyncWithComparer` and `createAsyncOnWithComparer` | a custom comparer, as `memo`'s `comparer` |
  | an `asyncMemo` header, now held in an `AsyncOpts` | run at `Run`, in the caller, when it sets a policy or a comparer; in the node when it sets neither |
  | `ReadOnlySignal`: `s.AsReadOnly()` and `Signal.readOnly s` | the signal it views: `Value`, `TryValue`, `ReadOnlySignal.get` and `tryRead` read it, and `Peek` and `ReadOnlySignal.peek` do not |
- Warnings under the source `Ranvier`, only for a proven hazard: `RVR001`, a feedback write that may never settle; `RVR002`, two unbatched writes that wake the same effect or binding twice; `RVR003`, a write to a node no tracked code reads, so it wakes nothing.
- The analysis runs once edits have paused for half a second, below normal priority, so the lenses and warnings follow an edit by about that much.
- Known limits, where the analysis may be confidently wrong:
  - It assumes the program's nodes share one Ranvier `Graph`: a read of another `Graph`'s node inside a computation is modelled as a dependency on it on every run, though at run time a node reports reads only to its own `Graph`. A bridge to another `Graph`'s signal is modelled the same way, as a dependency inside one graph: its hint says `after the current update`, though the target's readers run on the target graph's next drain.
  - A `Post` is hinted as a write of `Value` is, `now` at top level for example. A post made off the graph's thread runs on the graph's next drain instead, and so does, under `ThreadAffinity.Serialised`, any post made outside the graph, a top-level one included.
  - Under the hot-reload host's `dev` path (Ranvier.View.WebCore.Hmr 0.1.3 to 0.5.0), the host moves an instance's `Signal` fields between reloads by reflection. A verdict after a hot reload may differ from the running app.
  - The preview host of Ranvier.View.WebCore.Hmr 0.2.0 to 0.5.0 (`Dev.Preview`, run from a harness project the editor writes) mounts any component of the project, a private one included, with props built by a props file outside the project, and writes the knob signals it puts into those props. The verdicts describe the project's own runs, not a preview run: in a preview, a private component's props are as unknown as a public one's.
  - A Ranvier.View lambda or function value inside a generic project helper, one over a type parameter such as `'instance`, gets an instance whose type the analysis cannot name. When it passes that instance on to code the graph cannot see, the signals in the instance are not marked as reachable by that code.
  - In Ranvier.View 0.2.0 to 0.9.0 a `Component<'props>` has a public `Setup` and `Root` (from `TemplateComponent`). For a public component, the analysis counts outside props and outside instances. It does not count outside code that runs the setup itself and keeps the instances it builds, or that runs the template's bindings and handlers itself, in a context of its own.

## Which Ranvier hints show

The `RanvierHints` key (`"FSharp.ranvierHints"`) puts each kind, and `everything`, in a mode. These are the defaults, which show the write hints and wake lenses and nothing new:

```jsonc
"FSharp.ranvierHints": {
  "writes": "on",       // the write hints
  "wakes": "on",        // the wake lenses
  "bindings": "off",    // the binding hints
  "fields": "off",      // the field hints
  "everything": "off",  // every kind, in full
  "holdDelayMs": 700
}
```

| Mode | Shows |
|------|-------|
| `off` | never, unless `everything` shows |
| `on` | always |
| `hold` | while a `ranvier.hold` key for it is held |
| `toggle` | after an odd number of `ranvier.toggle` presses; hidden at first, and again when its mode changes |

- `RanvierAnalysis` stays the master switch: while it is off, no Ranvier hint or lens shows, and switching it off also clears every toggle and hold. Keys and modes are case-insensitive; an unknown key or mode is ignored and logged once.
- While `everything` shows, every kind shows whatever its mode, every name is listed with no `+N more`, each `+ unknown` gives its reasons (``+ unknown: `Spare` may be read where the graph can't see``), and each signal's creation line gets a hint (`read by 2 bindings · written in bump (:40)`).
- The commands `ranvier.hold` and `ranvier.toggle` act on the switches in their mode: with no argument on all of them, else on the switch named by a string or an array of strings (VS Code passes `"args"` this way). A named switch in another mode is ignored. Both answer `null` at once, and do nothing while the analysis is off.
- A hold shows on the first press, and a held key's repeats keep it. Once the key repeats, it hides at least 200 ms after the last repeat (three repeat intervals), at most `holdDelayMs`; after a quick tap, `holdDelayMs` after it. `holdDelayMs` is at least 250: a lower value is raised to 250 and logged once. So a hold key must repeat: a letter with modifiers, not modifiers alone. With `editor.inlayHints.enabled` set to `onUnlessPressed` or `offUnlessPressed`, it must not include Ctrl+Alt, which then flips VS Code's inlay hints while held.
- Wakes shown by a hold come as end-of-line hints with the lens's text, never as code lenses, so the code does not move.
- A held toggle key flips once: a press within `holdDelayMs` of the previous one is ignored.
- VS Code cuts a line's inlay hints at `editor.inlayHints.maximumLength` characters (43 by default in VS Code 1.148.0). The tooltip of each binding, field and signal hint holds its text with every name; for F# with these kinds on, set `"editor.inlayHints.maximumLength": 0`, no limit.

In VS Code (checked with 1.148.0 and Ionide 8.1.0 on Windows), `keybindings.json`:

```jsonc
{ "key": "alt+b", "command": "ranvier.hold",   "args": ["bindings", "fields"], "when": "editorLangId == fsharp" },
{ "key": "alt+n", "command": "ranvier.toggle", "args": ["everything"],         "when": "editorLangId == fsharp" }
```

with `settings.json`:

```jsonc
{
  "FSharp.ranvierAnalysis": true,
  "FSharp.ranvierHints": { "bindings": "hold", "fields": "hold", "everything": "toggle" },
  "[fsharp]": { "editor.inlayHints.maximumLength": 0 }
}
```

## The analysis's cache (`.ionide/ranvier`)

While the analysis is on, the server keeps what it found in each analysed file in `.ionide/ranvier` under the workspace root, one file per project. At the next start, a file is neither checked nor analysed again when all of these are as they were when it was analysed:
- its text, and the text of every file before it;
- the project's options and references;
- the server's build.

So with unchanged code, the hints, lenses, hazards and graph come when the project loads. A changed file is analysed again, and so is every file after it.

The folder holds a `.gitignore`, so its files are never committed. Turn the cache off with the `RanvierCache` key (`"FSharp.ranvierCache": false`). With the cache off, or the analysis off, nothing is read or written.

What a type provider reads at compile time, such as a sample file or a database schema, is not part of the key. After changing one, delete `.ionide/ranvier`.

## The graph commands (`ranvier.status`, `ranvier.graph`, `ranvier.details`)

The server also gives the analysis's graph to an editor, through three `workspace/executeCommand` commands. A client such as Ionide registers each advertised command as an editor command, so an extension can run them without a connection of its own. With the analysis off, each one answers `null`.

| Command | Argument | Answer |
| --- | --- | --- |
| `ranvier.status` | none | The stamp, which grows with each graph the analysis builds, and each analysed project's name, project file and node and write counts. It builds nothing, so it is cheap to ask again. |
| `ranvier.graph` | `{ scope, uri, maxNodes, noHazards }`, each optional | The nodes (kind, label, range and what the graph cannot see about each), tracked reads (with whether each happens on every run), writes (targets, the computation that runs each, contexts, value), fields that hold nodes, and hazard checks with their verdicts. `scope`: `"file"` (the default) covers `uri`'s file and the nodes one step from it; `"project"` and `"workspace"` widen it. At most `maxNodes` nodes (default and ceiling 2000); past it, `truncated` and `totalNodes` say how many were in scope. |
| `ranvier.details` | `{ kind, at }`: `"node"`, `"write"` or `"field"`, and a range from `ranvier.graph` | The full text the hints and lenses show for it, every name and reason spelled out, with each named part's sites; `null` when nothing of that kind is there. |

`src/Rfs.Server/GraphProtocol.fs` defines the answers' shape. Each project graph's answer is made at the first request for it and kept with the graph, and the hazard checks are shared with the diagnostics.

## The Ranvier for F# extension

[`editors/vscode`](../editors/vscode/README.md) is a VS Code extension, written in F#, that draws these answers. It adds:
- an interactive graph view, laid out from what wakes to what is woken;
- an Explorer tree;
- a status bar item;
- hazard actions and a hazard picker;
- details at the cursor;
- controls for `FSharp.ranvierHints`.

Anything that costs more than a request when used sits behind a setting, or runs only while its view shows. Fickl compiles the extension, and its VS Code bindings are generated by Xantham. Install it from the VS Code Marketplace as `ranvier.ranvier-fsharp`.
