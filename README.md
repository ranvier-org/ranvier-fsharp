# Ranvier.AutoComplete (`ranvierautocomplete`) & `Ranvier.FSharp.Agent` (`rfs`)

Demand-driven, declaration-incremental F# Language Server Protocol (LSP) server (`ranvierautocomplete`) and AI coding agent CLI/MCP semantic analysis tool (`rfs`) built on [Ranvier](https://github.com/ranvier-org/Ranvier) and [`fickle-fsharp`](https://github.com/shayanhabibi/fickle-fsharp) (`FSharp.Compiler.Service`).

`ranvierautocomplete` is a drop-in replacement for `fsautocomplete` (FSAC) in **Ionide for VS Code**, **Neovim**, **Helix**, **Zed**, **Emacs**, and any stdio LSP client. `rfs` (`Ranvier.FSharp.Agent`) brings the same incremental F# compiler graph to **Claude Code**, **Codex**, **Cursor**, and CLI agent workflows over a persistent daemon with automatic stale-process reaping.

> **Massive Props to the [Ionide](https://ionide.io) Team:** `Ranvier.AutoComplete` would not exist without the talent and dedication of the **[Ionide](https://github.com/ionide)** maintainers and contributors. The language server surface, protocol handling, workspace loading, analyzers, code actions, and editor feature behavior in this repository are largely based on and adapted from their landmark work across **[FsAutoComplete (FSAC)](https://github.com/ionide/FsAutoComplete)**, **[Ionide.LanguageServerProtocol](https://github.com/ionide/LanguageServerProtocol)**, **[Ionide.ProjInfo](https://github.com/ionide/proj-info)**, and **[ionide-vscode-fsharp](https://github.com/ionide/ionide-vscode-fsharp)**. While `ranvier-fsharp` introduces a new declaration-incremental [Ranvier](https://github.com/ranvier-org/Ranvier) checking graph underneath, the rich F# IDE experience it delivers stands squarely on the foundation Ionide built for the F# community. See [Acknowledgements & Attribution](#acknowledgements--attribution) for full credit.

## Why Ranvier.AutoComplete?

Traditional F# language servers re-typecheck entire files (and downstream files) on edits or retain heavy compiler `TcState` / `FSharpCheckFileResults` graphs across open buffers. `ranvierautocomplete` models F# parsing, dependency extraction, declaration-level type-checking, symbol uses, and cross-project signatures as a reactive [Ranvier](https://github.com/ranvier-org/Ranvier) computation graph:

- **Declaration-level incremental checking**: Edits inside a function or binding body re-check only the affected declaration (`~1.7–12.6` declarations/edit instead of the whole file) and stop propagation immediately when the inferred signature is unchanged.
- **Zero compiler-object retention at rest**: Diagnostics, hovers, semantic classifications, symbol uses, and signature projections are extracted eagerly into compact immutable records; `FSharpCheckFileResults` are never retained on the heap.
- **Live in-memory cross-project propagation**: Unsaved buffer edits propagate across `ProjectReference` boundaries in memory without rebuilding DLLs on disk.
- **Full LSP & Ionide protocol parity**: Semantic highlighting (`full`, `full/delta`, `range`), hover, completion (+ auto-open namespace edits), go-to definition / declaration / type definition / implementation, find references, rename (`prepareRename`), signature help, inlay hints, code lenses, inline/pipeline hints, colour swatches with picker write-back (RGB, HSL, HSV, Lab, LCH, OKLab, OKLCH and CMYK), document & workspace symbols, call & type hierarchy, folding & selection ranges, 12 quick-fix/refactoring families, Fantomas formatting, `.slnx` / `.sln` workspace loading, MSBuild glob items (`Compile` / `None` / `Content`), F# analyzers, and Ionide `fsharp/*` custom endpoints.

### Benchmark Highlights (`ranvierautocomplete` vs FSAC)

Measured on identical multi-project corpora (`results/server-final/`):

| Scenario | Metric | `fsac-core-bg` | `fsac-core-tc` | `ranvierautocomplete` |
| --- | --- | ---: | ---: | ---: |
| `mid-body` | Edit p50 / p95 (ms) | 87.5 / 291.1 | 74.9 / 261.0 | **41.3 / 104.5** |
| `mid-body` | Peak Working Set (MB) | 762.7 | 811.8 | **422.8** |
| `mid-crossproject` | Edit p50 / p95 (ms) | 74.4 / 312.8 | 41.6 / 308.2 | **32.2 / 74.4** |
| `mid-references` | `textDocument/references` p50 (ms) | 65.3 | 103.5 | **7.6** |
| `small-references` | `textDocument/references` p50 (ms) | 64.6 | 28.2 | **5.5** |
| `mid-openmany` | Peak Working Set (MB) | 3,120.4 | 706.2 | **441.4** |
| `large-cold` | Peak Working Set (MB) | 1,036.2 | 1,035.3 | **636.9** |

---

## Prerequisites

1. **`.NET 10.0` SDK (`10.0.x`)**:
   `ranvierautocomplete` runs on `.NET 10` and loads MSBuild in-process from an installed `.NET 10` SDK via `MSBuildLocator` (automatically pinning a `.NET 10` SDK in `%TEMP%/rfs-sdk` even if you also have `.NET 8`, `.NET 9`, or `.NET 11` preview SDKs installed). Verify at least one `10.0.*` SDK is installed:
   ```bash
   dotnet --list-sdks
   ```
2. **Fantomas (optional, for document/range formatting)**:
   `textDocument/formatting` and `textDocument/rangeFormatting` invoke `fantomas` (either via a workspace `.config/dotnet-tools.json` local tool or a global tool on `PATH`):
   ```bash
   dotnet tool install -g fantomas
   ```

---

## Installation

### Option A — Install as a `.NET` Global Tool (Recommended for Neovim, Helix, Zed, Emacs, CLI)

From NuGet.org:
```bash
dotnet tool install -g Ranvier.AutoComplete
```

Or from a locally packed `.nupkg` (see [Building & Packing from Source](#building--packing-from-source)):
```bash
dotnet tool install -g Ranvier.AutoComplete --add-source ./artifacts/nupkg
```

Verify installation:
```bash
ranvierautocomplete --version
```

### Option B — Portable Bundle (Recommended for VS Code Ionide `netCoreDllPath`)

Ionide for VS Code overrides FSAC via `FSharp.fsac.netCoreDllPath`, which expects the full path to `ranvierautocomplete.dll`. Either download `ranvierautocomplete-portable-net10.0.zip` from GitHub Releases and extract it to a permanent folder, or produce `./artifacts/publish/ranvierautocomplete.dll` locally with:

```powershell
pwsh -File build/pack.ps1
```

### Option C — Consume as `.NET` Libraries from NuGet

All layers of `ranvier-fsharp` are published as composable `net10.0` NuGet packages (in both zero-overhead untraced and `.Traced` variants):

| Package | Assembly / Namespace | Description |
| --- | --- | --- |
| `Ranvier.AutoComplete` | `ranvierautocomplete` (`.NET` Tool) | Drop-in `stdio` F# LSP server CLI executable for Ionide and LSP editors |
| `Ranvier.FSharp.Agent` | `rfs` (`.NET` Tool) | Semantic F# CLI + MCP server backed by a shared incremental daemon and stale-process reaper |
| `Ranvier.FSharp.Lsp` | `Rfs.Lsp` | Framing (`JsonRpc`), UTF-16 incremental buffer (`Document`), and `LspClient` |
| `Ranvier.FSharp.Projects` | `Rfs.Projects` | MSBuild `ProjectSpec` evaluation (`MSBuildLocator`), `.sln`/`.slnx` workspace discovery, `Glob`, and bundled `fickle-fsharp` `FSharp.Compiler.Service` |
| `Ranvier.FSharp.Checker` | `Rfs.Checker` | Demand-driven declaration-incremental F# type-checking graph (`GraphHost`, `ProjectGraph`) built on `Ranvier` |
| `Ranvier.FSharp.Checker.Traced` | `Rfs.Checker` | Traced build of `Ranvier.FSharp.Checker` with causal node labels (`ProjectGraph.Why`), built on `Ranvier.Traced` |
| `Ranvier.FSharp.Server` | `Rfs.Server` | Embeddable in-process F# LSP server (`Server.run` / `Server.runWith` / `RanvierServer`) |
| `Ranvier.FSharp.Server.Traced` | `Rfs.Server` | Traced build of `Ranvier.FSharp.Server` with `rfs/why` causal inspection enabled |

```bash
# Embed the reactive F# type-checking graph directly:
dotnet add package Ranvier.FSharp.Checker --prerelease

# Or embed the full in-process LSP server (untraced or traced):
dotnet add package Ranvier.FSharp.Server --prerelease
# dotnet add package Ranvier.FSharp.Server.Traced --prerelease
```

> `Ranvier.FSharp.Projects` bundles the declaration-incremental `fickle-fsharp` `FSharp.Compiler.Service.dll` directly in `lib/net10.0/`, and `Ranvier.FSharp.Server` (`.Traced`) includes transitive MSBuild `.targets` so `MSBuildLocator` works out of the box without manual `StringTools` exclusions.

---

## Editor Setup

### 1. VS Code (Ionide for F#)

1. Install the [Ionide for F#](https://marketplace.visualstudio.com/items?itemName=Ionide.Ionide-fsharp) extension (`Ionide.Ionide-fsharp`).
2. Point `FSharp.fsac.netCoreDllPath` in your User or Workspace `settings.json` to `ranvierautocomplete.dll`:

   - **If using the portable bundle (`build/pack.ps1` or release zip):**
     ```jsonc
     {
       // Windows example:
       "FSharp.fsac.netCoreDllPath": "C:\\tools\\ranvierautocomplete\\ranvierautocomplete.dll",
       // macOS / Linux example:
       // "FSharp.fsac.netCoreDllPath": "/opt/ranvierautocomplete/ranvierautocomplete.dll",

       // Ensure VS Code semantic highlighting is enabled for F#:
       "editor.semanticHighlighting.enabled": true
     }
     ```
   - **If installed via `dotnet tool install -g Ranvier.AutoComplete`:**
     Point `FSharp.fsac.netCoreDllPath` to the DLL inside the `.NET` tool store:
     - Windows: `%USERPROFILE%\.dotnet\tools\.store\ranvier.autocomplete\<version>\ranvier.autocomplete\<version>\tools\net10.0\any\ranvierautocomplete.dll`
     - Linux / macOS: `~/.dotnet/tools/.store/ranvier.autocomplete/<version>/ranvier.autocomplete/<version>/tools/net10.0/any/ranvierautocomplete.dll`

3. Run **`Developer: Reload Window`** (or **`F#: Restart Language Server`**) from the Command Palette (`Ctrl+Shift+P` / `Cmd+Shift+P`).
4. Check the **F#** output channel (`View -> Output -> F#`) — Ionide passes its standard FSAC CLI flags (`-v`, `--adaptive-lsp-server-enabled`, `--project-graph-enabled`, `--use-fcs-transparent-compiler`, `--state-directory`, etc.), all of which `ranvierautocomplete` accepts seamlessly.

#### Recommended Optional Ionide Settings (`settings.json`)

```jsonc
{
  "FSharp.fsac.netCoreDllPath": "C:\\tools\\ranvierautocomplete\\ranvierautocomplete.dll",
  "editor.semanticHighlighting.enabled": true,
  "FSharp.keywordsAutocomplete": true,
  "FSharp.resolveNamespaces": true,
  "FSharp.unusedOpensAnalyzer": true,
  "FSharp.unusedDeclarationsAnalyzer": true,
  "FSharp.simplifyNameAnalyzer": true,
  "FSharp.unnecessaryParenthesesAnalyzer": true,
  "FSharp.inlayHints.typeAnnotations": true,
  "FSharp.inlayHints.parameterNames": true,
  "FSharp.codeLenses.signature.enabled": true,
  "FSharp.codeLenses.references.enabled": true,
  "FSharp.pipelineHints.enabled": true,
  // Optional: publish diagnostics for unopened files on project load (default false):
  "FSharp.workspaceDiagnostics": false
}
```

> **Closed-file & downstream diagnostics:** By default (`"FSharp.workspaceDiagnostics": false`), live typing updates diagnostics for open editors only, closing a tab retains any real on-disk problems in the Problems panel (discarding unsaved buffer-only errors), and saving a file (`Ctrl+S` / `Cmd+S`) or external disk changes settles and publishes downstream breaks across closed files in the same and referencing projects. Set `"FSharp.workspaceDiagnostics": true` (or pass `--workspace-diagnostics` on the CLI) to also publish diagnostics for unopened files immediately on cold project load.

#### Colour swatches (`textDocument/documentColor`)

VS Code draws a swatch beside each colour the server finds, and opens its colour picker on it; a picked colour is written back in the literal's own spelling (case, digit count, `#` or not, `uy`/`f` suffixes, byte or `[0, 1]` scale). Colours are read from the parse tree alone, so they appear while a project is still loading, and in an open file no loaded project holds. Every source is on by default except unprefixed strings; `"editor.colorDecorators": false` hides all swatches in VS Code. Every rule, with an example for each colour space, is in [docs/colors.md](docs/colors.md).

```jsonc
{
  "FSharp.colors.enabled": true,
  "FSharp.colors.strings": true,            // "#rgb", "#rgba", "#rrggbb", "#rrggbbaa"
  "FSharp.colors.stringsWithoutHash": false, // also "rrggbb" and "rrggbbaa"; the picker keeps them without '#'
  "FSharp.colors.hexIntegers": true,        // 0xfbbf24 anywhere; 8 digits only under a colour name
  "FSharp.colors.hexByteOrder": "rgba",     // "rgba" (CSS, RgbaColor.fromHex) or "argb" (.NET, WPF, Skia)
  "FSharp.colors.members": true,            // Palette.red, Colors.RebeccaPurple, Css.Color.rebeccapurple
  "FSharp.colors.records": true,            // { R = 251uy; G = 191uy; B = 36uy }, {| Red = 0.5; ...; Alpha = 1.0 |}
  "FSharp.colors.constructors": true,       // RgbaColor(0.2f, 0.4f, 0.6f, 1.0f), Color.FromArgb(128, 255, 0, 0)
  "FSharp.colors.tuples": true,             // let accentColor = (251, 191, 36)
  "FSharp.colors.floatScale": "auto",       // float channels: "auto" ([0, 1] when all are <= 1, else 0-255), "normalized" or "byte"
  "FSharp.colors.hover": true,              // a swatch in the hover of a colour literal and of any use of a value bound to one
  "FSharp.colors.spaces": true,             // HSL, HSV/HSB, Lab, LCH/HCL, OKLab, OKLCH and CMYK from names and record fields
  "FSharp.colors.hueUnit": "auto"           // "auto" (an HSL/HSV hue is in turns when every channel is <= 1, as in Unity), "degrees" or "turns" for every hue
}
```

Other colour spaces are read when a name or a record's fields say so, and the picker writes a colour back in that space. A space counts only as a whole word of a name (`SKColor.FromHsl`, `Color.HSVToRGB`, `HclColor`, `OkLch`), so `batchClient` is not HCL and `labelColor` is not Lab; the first colour word decides (`HSVToRGB` takes HSV, `RgbToHsl` takes RGB), and channels follow the name's letters (`hcl` is H, C, L). Records match by fields: `{ H; S; L }`, `{ Hue; Saturation; Lightness }`, `{ H; S; V|B }`, `{ L; C; H }` and Ranvier.D5's `HclColor`, `{ L; A; B }` and Ranvier.D5's `LabColor`, `{ C; M; Y; K }`, each with optional alpha; a name with `ok` around a Lab or LCH record makes it OKLab or OKLCH. Lab and LCH are CIE Lab under D50, as in CSS Color 4 and Ranvier.D5; a colour outside sRGB is clipped for the swatch, and a picked grey keeps its hue literal.

Hovering a colour literal, or a value whose declaration binds a colour (`let accent = "#fbbf24"`, then `accent` anywhere), adds the colour to the tooltip: a swatch for clients that allow `<span>` in markdown (`general.markdown.allowedTags`, which Ionide sets), else its hex and `rgb(...)` as text. A declaration binds a colour when its body is one, a literal holding one, or a one-argument call such as `hex "#e3c58a"`.

Record fields match in any case (`r`, `R`, `Red`, `RED`), in records, anonymous records and `struct {| ... |}`. Integer channels are always 0–255; `floatScale` decides floats, and a picked colour is written back on the same scale.

A name containing `argb` or `rgba` (`Color.FromArgb`, `let argbAccent = 0x80FBBF24`) overrides `hexByteOrder` for the literal it names. Constructors, tuples and 8-digit hex integers need a name containing `color`, `colour` or `rgb`; names for other colour spaces (`hsl`, `lab`, `cmyk`, ...) are left out.

#### Ranvier analysis (opt-in)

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
  - `Get`, `TryGet`, `TryGetExisting`, `MemoTable.get`, `MemoTable.tryGet` and the `MemoTable.at`/`tryAt` descriptors read it, each as a "may" read, since a key's slot reads only what the body reads for that key and compares what it computes;
  - a table's read of itself through `let rec` adds nothing, and `let! k = memoTable.key` followed by `return` runs the return untracked, as Ranvier does.

  A `memoTable` without a budget does not compile, and the builder's members called by hand stay unknown.
- Ranvier 0.2.6's ports and bridges are modelled:
  - a `SignalPort` is its signal. `CreatePort`, `Signal.createPort`, `SignalPort.signal` and `port.Signal` all name the signal, and a port in a field or a parameter is followed as a signal is. `ResolvePort` and `bridge target` name the signal only when `target` is typed as a `Signal` or a `SignalPort`: a class of yours may implement `ISignalTarget` with a `ResolvePort` of its own, so through any other static type they stay unknown. That includes a real signal passed through an `ISignalTarget` or generic `#ISignalTarget` parameter, which then counts as escaping;
  - `Post`, `Signal.post` and `SignalPort.post` are writes, with the hint, the lens, `RVR001` and `RVR003` of a write of `Value`. Off the graph's thread a post is queued and may flush with later writes, and the analysis cannot see the thread, so it never warns `RVR002` on a pair that includes a post;
  - `bindSignalTo`, `bindMemoTo`, `SignalPort.bindSignal` and `SignalPort.bindMemo` make a binding, as Ranvier does, that reads the source and posts its value to the target. A write that reaches one counts it among the bindings it updates, and a bridge has no code lens. A memo's bridge posts only some of the time, as does `bridge target { }`, an effect that reads its `let!` sources, runs a `return` after a `let!` untracked, and posts what its body returns. `node` and `comparer` are modelled.

  A `bridge` with `debounce`, `throttle`, `throttleFirst`, `throttleLast` or `clock` stays unknown, as `memo` and `effect` with them do. So do the builder's members and its runtime (`Ranvier.Internal.BridgeRunner`) called by hand.
- Ranvier.View bindings (the lambdas of a template that read signals), handlers, setup functions and props are modelled for these releases only:
  - Ranvier.View and Ranvier.View.Dom 0.2.0 to 0.7.0;
  - Ranvier.Css 0.1.1, 0.2.0, 0.3.0 and 0.3.1;
  - Ranvier.Css.View 0.1.1 to 0.3.2;
  - Ranvier.View.WebCore.Hmr 0.1.3 to 0.1.8, together with Ranvier.View 0.2.0 to 0.7.0.

  Any other release is unmodelled: the graph says unknown for what it would have seen, never a confident verdict.
- Warnings under the source `Ranvier`, only for a proven hazard: `RVR001`, a feedback write that may never settle; `RVR002`, two unbatched writes that wake the same effect or binding twice; `RVR003`, a write to a node no tracked code reads, so it wakes nothing.
- The analysis runs once edits have paused for half a second, below normal priority, so the lenses and warnings follow an edit by about that much.
- Known limits, where the analysis may be confidently wrong:
  - It assumes the program's nodes share one Ranvier `Graph`: a read of another `Graph`'s node inside a computation is modelled as a dependency on it on every run, though at run time a node reports reads only to its own `Graph`. A bridge to another `Graph`'s signal is modelled the same way, as a dependency inside one graph: its hint says `after the current update`, though the target's readers run on the target graph's next drain.
  - A `Post` is hinted as a write of `Value` is, `now` at top level for example. A post made off the graph's thread runs on the graph's next drain instead, and so does, under `ThreadAffinity.Serialised`, any post made outside the graph, a top-level one included.
  - Under the hot-reload host's `dev` path (Ranvier.View.WebCore.Hmr 0.1.3 to 0.1.8), the host moves an instance's `Signal` fields between reloads by reflection. A verdict after a hot reload may differ from the running app.
  - A Ranvier.View lambda or function value inside a generic project helper, one over a type parameter such as `'instance`, gets an instance whose type the analysis cannot name. When it passes that instance on to code the graph cannot see, the signals in the instance are not marked as reachable by that code.
  - In Ranvier.View 0.2.0 to 0.7.0 a `Component<'props>` has a public `Setup` and `Root` (from `TemplateComponent`). For a public component, the analysis counts outside props and outside instances. It does not count outside code that runs the setup itself and keeps the instances it builds, or that runs the template's bindings and handlers itself, in a context of its own.

##### Which Ranvier hints show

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

##### The analysis's cache (`.ionide/ranvier`)

While the analysis is on, the server keeps what it found in each analysed file in `.ionide/ranvier` under the workspace root, one file per project. At the next start, a file is neither checked nor analysed again when all of these are as they were when it was analysed:
- its text, and the text of every file before it;
- the project's options and references;
- the server's build.

So with unchanged code, the hints, lenses, hazards and graph come when the project loads. A changed file is analysed again, and so is every file after it.

The folder holds a `.gitignore`, so its files are never committed. Turn the cache off with the `RanvierCache` key (`"FSharp.ranvierCache": false`). With the cache off, or the analysis off, nothing is read or written.

What a type provider reads at compile time, such as a sample file or a database schema, is not part of the key. After changing one, delete `.ionide/ranvier`.

##### The graph commands (`ranvier.status`, `ranvier.graph`, `ranvier.details`)

The server also gives the analysis's graph to an editor, through three `workspace/executeCommand` commands. A client such as Ionide registers each advertised command as an editor command, so an extension can run them without a connection of its own. With the analysis off, each one answers `null`.

| Command | Argument | Answer |
| --- | --- | --- |
| `ranvier.status` | none | The stamp, which grows with each graph the analysis builds, and each analysed project's name, project file and node and write counts. It builds nothing, so it is cheap to ask again. |
| `ranvier.graph` | `{ scope, uri, maxNodes, noHazards }`, each optional | The nodes (kind, label, range and what the graph cannot see about each), tracked reads (with whether each happens on every run), writes (targets, the computation that runs each, contexts, value), fields that hold nodes, and hazard checks with their verdicts. `scope`: `"file"` (the default) covers `uri`'s file and the nodes one step from it; `"project"` and `"workspace"` widen it. At most `maxNodes` nodes (default and ceiling 2000); past it, `truncated` and `totalNodes` say how many were in scope. |
| `ranvier.details` | `{ kind, at }`: `"node"`, `"write"` or `"field"`, and a range from `ranvier.graph` | The full text the hints and lenses show for it, every name and reason spelled out, with each named part's sites; `null` when nothing of that kind is there. |

`src/Rfs.Server/GraphProtocol.fs` defines the answers' shape. Each project graph's answer is made at the first request for it and kept with the graph, and the hazard checks are shared with the diagnostics.

##### The Ranvier for F# extension

[`editors/vscode`](editors/vscode/README.md) is a VS Code extension, written in F#, that draws these answers. It adds:
- an interactive graph view, laid out from what wakes to what is woken;
- an Explorer tree;
- a status bar item;
- hazard actions and a hazard picker;
- details at the cursor;
- controls for `FSharp.ranvierHints`.

Anything that costs more than a request when used sits behind a setting, or runs only while its view shows. Fickl compiles the extension, and its VS Code bindings are generated by Xantham.

---

### 2. Neovim

> **Important for non-Ionide clients:** Generic LSP clients do not send Ionide's custom `fsharp/workspacePeek` + `fsharp/workspaceLoad` handshake. Pass `"AutomaticWorkspaceInit": true` in `init_options` so `ranvierautocomplete` automatically discovers and loads `.slnx`, `.sln`, or `.fsproj` files under your workspace root on startup!

#### Neovim 0.11+ (`vim.lsp.config`)

```lua
vim.lsp.config('fsautocomplete', {
  cmd = { 'ranvierautocomplete' },
  filetypes = { 'fsharp' },
  root_markers = { '*.slnx', '*.sln', '*.fsproj', '.git' },
  init_options = {
    AutomaticWorkspaceInit = true,
  },
  settings = {
    FSharp = {
      keywordsAutocomplete = true,
      resolveNamespaces = true,
      unusedOpensAnalyzer = true,
      unusedDeclarationsAnalyzer = true,
      simplifyNameAnalyzer = true,
      unnecessaryParenthesesAnalyzer = true,
      inlayHints = {
        typeAnnotations = true,
        parameterNames = true,
      },
    },
  },
})
vim.lsp.enable('fsautocomplete')
```

#### Neovim (`nvim-lspconfig`)

```lua
local lspconfig = require('lspconfig')

lspconfig.fsautocomplete.setup({
  cmd = { 'ranvierautocomplete' },
  init_options = {
    AutomaticWorkspaceInit = true,
  },
  settings = {
    FSharp = {
      keywordsAutocomplete = true,
      resolveNamespaces = true,
      unusedOpensAnalyzer = true,
      unusedDeclarationsAnalyzer = true,
    },
  },
})
```

#### Neovim (`Ionide-vim`)

```lua
vim.g['fsharp#fsautocomplete_command'] = { 'ranvierautocomplete' }
```

---

### 3. Helix (`~/.config/helix/languages.toml`)

```toml
[language-server.fsautocomplete]
command = "ranvierautocomplete"
config = { AutomaticWorkspaceInit = true, FSharp = { keywordsAutocomplete = true, resolveNamespaces = true, unusedOpensAnalyzer = true, unusedDeclarationsAnalyzer = true } }

[[language]]
name = "fsharp"
language-servers = ["fsautocomplete"]
auto-format = false
```

---

### 4. Emacs (`eglot` / `lsp-mode`)

#### `eglot`

```elisp
(with-eval-after-load 'eglot
  (add-to-list 'eglot-server-programs
               '(fsharp-mode . ("ranvierautocomplete"
                                :initializationOptions
                                (:AutomaticWorkspaceInit t
                                 :KeywordsAutocomplete t
                                 :ResolveNamespaces t
                                 :UnusedOpensAnalyzer t
                                 :UnusedDeclarationsAnalyzer t)))))
```

#### `lsp-mode`

```elisp
(with-eval-after-load 'lsp-fsharp
  (setq lsp-fsharp-server-install-dir nil)
  (setq lsp-clients-fsharp-server-command '("ranvierautocomplete")))
```

---

### 5. Zed / Sublime LSP / Generic LSP Clients

Launch `ranvierautocomplete` over `stdio` (no flags required, or `--logfile <path>` for file logging) with initialization options:

```json
{
  "AutomaticWorkspaceInit": true,
  "KeywordsAutocomplete": true,
  "ResolveNamespaces": true,
  "UnusedOpensAnalyzer": true,
  "UnusedDeclarationsAnalyzer": true,
  "SimplifyNameAnalyzer": true,
  "UnnecessaryParenthesesAnalyzer": true
}
```

---

## Configuration Reference (`FSharp.*`)

All settings can be passed either in LSP `initializeParams.initializationOptions` or dynamically via `workspace/didChangeConfiguration` / `workspace/configuration` (top-level or nested under `"FSharp"`):

| Setting | Type | Default | Description |
| --- | --- | --- | --- |
| `AutomaticWorkspaceInit` | `bool` | `false` | Automatically discover and load `.slnx` / `.sln` / `.fsproj` at `rootUri` on `initialized` (set `true` for non-Ionide editors) |
| `WorkspaceDiagnostics` | `bool` | `false` | Publish compiler diagnostics for unopened files across all loaded projects on load/reload (also available via `--workspace-diagnostics` CLI flag); live typing remains open-file-only until save |
| `RanvierAnalysis` | `bool` | `false` | Ranvier reactive-graph write hints (inlay hints), wake lenses and `Ranvier` hazard warnings for projects that reference `Ranvier.dll` (also available via `--ranvier-analysis` CLI flag); see [Ranvier analysis (opt-in)](#ranvier-analysis-opt-in) |
| `RanvierHints` | `object` | `{ writes: on, wakes: on, bindings: off, fields: off, everything: off, holdDelayMs: 700 }` | Which Ranvier hints and lenses show: each of `writes`, `wakes`, `bindings`, `fields` and `everything` is `off`, `on`, `hold` or `toggle`, the last two driven by the `ranvier.hold` and `ranvier.toggle` commands; see [Which Ranvier hints show](#which-ranvier-hints-show) |
| `WorkspaceModePeekDeepLevel` | `int` | `2` | Directory recursion depth when scanning for solutions/projects |
| `ExcludeProjectDirectories` | `string[]` | `[".git", "node_modules", ".ionide"]` | Directory names skipped during workspace discovery |
| `KeywordsAutocomplete` | `bool` | `false` | Include F# language keywords in completion lists |
| `ResolveNamespaces` | `bool` | `false` | Offer unopened module/namespace completions with automatic `open` insertion |
| `IndentationSize` | `int` | `4` | Indentation width used by code-generation code actions and formatting fallback |
| `UnusedOpensAnalyzer` | `bool` | `false` | Report unused `open` declarations (`FSAC0001` / `Unnecessary` tag) |
| `UnusedDeclarationsAnalyzer` | `bool` | `false` | Report unused bindings and parameters (`FSAC0003` / `Unnecessary` tag) |
| `SimplifyNameAnalyzer` | `bool` | `false` | Report redundant qualified prefixes (`FSAC0002` / `Unnecessary` tag) |
| `UnnecessaryParenthesesAnalyzer` | `bool` | `true` | Report unnecessary parentheses (`FSAC0004` / `Unnecessary` tag) |
| `UnionCaseStubGeneration` | `bool` | `false` | Enable `Generate union pattern match case` code actions |
| `RecordStubGeneration` | `bool` | `false` | Enable `Generate record stubs` code actions |
| `InterfaceStubGeneration` | `bool` | `false` | Enable `Implement interface` stub generation code actions |
| `AbstractClassStubGeneration` | `bool` | `true` | Enable `Implement abstract class` stub generation code actions |
| `InlayHints.TypeAnnotations` | `bool` | `true` | Show inferred type annotation inlay hints |
| `InlayHints.ParameterNames` | `bool` | `true` | Show parameter name inlay hints at call sites |
| `CodeLenses.Signature.Enabled` | `bool` | `true` | Show inferred signature CodeLenses above top-level bindings |
| `CodeLenses.References.Enabled` | `bool` | `true` | Show reference count CodeLenses |
| `PipelineHints.Enabled` / `InlineValues.Enabled` | `bool` | `true` | Provide inferred stage types along `\|>` pipelines |
| `LineLens.Enabled` | `string` | `"never"` | Ionide LineLens mode (`"never"`, `"replaceCodeLens"`, `"always"`) |
| `Colors.Enabled` | `bool` | `true` | Colour swatches (`textDocument/documentColor`) and picker write-back (`textDocument/colorPresentation`); see [docs/colors.md](docs/colors.md) |
| `Colors.Strings` | `bool` | `true` | `"#rgb"`, `"#rgba"`, `"#rrggbb"` and `"#rrggbbaa"` strings |
| `Colors.StringsWithoutHash` | `bool` | `false` | Also `"rrggbb"` and `"rrggbbaa"` strings without `#` |
| `Colors.HexIntegers` | `bool` | `true` | `0xRRGGBB` integers; 8-digit ones only under a name containing `color`, `colour` or `rgb` |
| `Colors.HexByteOrder` | `string` | `"rgba"` | Alpha position in 8-digit hex: `"rgba"` (CSS) or `"argb"` (.NET, WPF, Skia) |
| `Colors.Members` | `bool` | `true` | Named colours under a `Color`, `Colors`, `Colour`, `Colours` or `Palette` qualifier |
| `Colors.Records` | `bool` | `true` | Records with R, G, B or Red, Green, Blue fields, and optional alpha |
| `Colors.Constructors` | `bool` | `true` | Calls with 3 or 4 numeric literals to a name containing `color`, `colour` or `rgb` |
| `Colors.Tuples` | `bool` | `true` | Tuples of 3 or 4 numeric literals bound to, or passed as, such a name |
| `Colors.FloatScale` | `string` | `"auto"` | RGB float channels: `"auto"`, `"normalized"` (`[0, 1]`) or `"byte"` (0–255) |
| `Colors.Hover` | `bool` | `true` | A colour in the hover of a colour literal and of a value bound to one |
| `Colors.Spaces` | `bool` | `true` | HSL, HSV/HSB, Lab, LCH/HCL, OKLab, OKLCH and CMYK from names and record fields |
| `Colors.HueUnit` | `string` | `"auto"` | Hue unit: `"auto"` (turns for an HSL/HSV hue when every channel is <= 1), `"degrees"` or `"turns"` |

---

## AI Coding Agents — `Ranvier.FSharp.Agent` (`rfs`)

`Ranvier.FSharp.Agent` provides both a `stdio` MCP server (`rfs mcp`) and a low-overhead CLI (`rfs <cmd>`) sharing one per-workspace incremental compiler daemon (`ProjectGraph`) with deterministic stale-process reaping.

### Install & Connect

```bash
# Global .NET tool (requires .NET 10 SDK)
dotnet tool install -g Ranvier.FSharp.Agent
rfs --version
```

Add to `.mcp.json` (use `["mcp", "--no-always-load"]` on small or mixed-language repos):

```json
{
  "mcpServers": {
    "rfs": {
      "command": "rfs",
      "args": ["mcp"]
    }
  }
}
```

### Core Operations

- **Diagnostics (`rfs check` / `rfs_check`)**: Incremental file, project, or downstream errors/warnings from disk. In a project that references Ranvier, violated reactive hazards (`RVR001` feedback, `RVR002` unbatched writes, `RVR003` dead write) appear as `<path>:<line>:<col> warning RVR00n: <message>`. `--no-ranvier` turns them off for one check.
- **Type & Definition (`rfs symbol` / `rfs_symbol`)**: Inferred signature, XML doc, definition, type definition, and implementations (1-based `line` + `--symbol <name>`).
- **References & Calls (`rfs refs` / `rfs_references`)**: Workspace-wide uses and incoming/outgoing call hierarchy.
- **Search & Outline (`rfs search` / `rfs_search`)**: File outline or cross-project symbol search.
- **Semantic Rename (`rfs rename` / `rfs_rename`)**: Cross-project rename (`--dry-run` preview or apply + immediate re-check).
- **Ranvier reactive graph (`rfs ranvier` / `rfs_ranvier`)**: Five actions: `status`, `graph [<file>] [--project <p>] [--max <n>]`, `at <file>:<line>[:<col>]`, `find <name> [<file>] [--project <p>]` and `hazards [<file>] [--project <p>] [--code <RVR00n>] [--all]`. The output is text, not JSON; see [the format study](docs/research/2026-11-30-ranvier-graph-format-study.md) for why. Sample:

  ```text
  $ rfs ranvier at Hazards.fs:16
  Hazards.fs
  16:5 set y in twoWrites [top] -> effect at line 13
    RVR002 violated: Unbatched writes: if `x` and `y` both change, the effect at line 13 runs twice and sees the state in between. Wrap the writes in `batch`.

  $ rfs ranvier find loop
  Hazards.fs
  6:20 signal loop at-init
    read by: effect at line 7
    set by: 7:46 looper
  ```
- **Workspace & Daemon Control (`rfs status` / `rfs_status`, `rfs daemon status|reap|kill`)**: Health, RAM, Ranvier counters, and safe stale-process reaping. With the analysis on, `rfs status` adds a line such as `ranvier: on; 1 projects analysed (1 built); 0 of 7 files from the cache`.
- **Process Monitor (`rfs tui`, also `rfs monitor` / `rfs top`)**: A live terminal view of every `rfs` and `ranvierautocomplete` process, with automatic cleanup of the ones nothing can use any more. See below.

#### Ranvier analysis in rfs

- **When it runs:** for a project whose references include `Ranvier.dll`, directly or transitively. Other projects are not analysed.
- **Why text:** the output is lines, one fact per line, with a legend; see [the format study](docs/research/2026-11-30-ranvier-graph-format-study.md).
- **Hazards in `check`:** a violated check is a warning, so `--errors-only` hides it and the exit code does not change. `rfs check --no-ranvier` leaves them out of one check. `rfs mcp --no-ranvier` leaves the `rfs_ranvier` tool out (seven MCP tools with it, six without).
- **Notes `check` may print:**
  - `ranvier: the first analysis is under way (<k> of <n> projects built); hazards are not shown yet`
  - `ranvier: the analysis is still running after 30 s; hazards are not shown`
  - `ranvier: <project> has errors; its hazards are shown once they are fixed`
- **`RFS_RANVIER`:** `on` (default), `nocache` (analyse, but do not read or write the cache) or `off` (no analysis). The daemon reads it when it starts, so a change needs `rfs daemon kill`; ask the user first.
- **Cost (from documentation: `results/reactive/cache.md`):** timed there is the startup of the `ranvierautocomplete` LSP server on a copy of AstroShowcase, measured at `ee821a2`; the `rfs` daemon was not timed. With the analysis on, a cold start used about 13 s more CPU and a warm one 1.7 to 3.4 s more. The working set was 570 MB with an empty cache against 429 MB with the analysis off. The daemon runs the same analysis, so it probably costs about the same (inference, not measured). Its own figures are in `results/reactive/rfs.md`. Edit latency in the LSP server is compared in `results/reactive/cost-gate.md`.
- **Cache:** `<workspace>/.ionide/ranvier/rfs/`, with a `.gitignore` holding `*`, so it is never committed. Delete the folder to start cold.

### Process Monitor (`rfs tui` · `rfs monitor` · `rfs top`)

Agents start `rfs` daemons, `rfs mcp` servers and `ranvierautocomplete` language servers, and each one can hold hundreds of megabytes. When an agent session ends without stopping them, they stay behind. `rfs tui` shows all of them live: kind, PID, parent, CPU, memory, I/O, idle time, uptime and workspace. A details pane shows the selected process's command line and log tail, plus a daemon's loaded projects and files. `rfs monitor` and `rfs top` are the same command.

```text
 rfs monitor  3 running · 1.1G · CPU 0.4% · 1 flagged · 1 to clean   │ auto-clean on · every 1s · sample 30 ms
╭─┤processes 3├─────────────────────────────────────────────────────────────────────────┤sort state ↓├───╮
│KIND   PID    PARENT              CPU%  MEM    IDLE   STATE                   ↓WORKSPACE                │
│lsp    20412  4410 exited         0.0   310M   ≥41m   clean: parent gone       —                        │
│mcp    18800  claude 17020        0.0   95M    ≥3m    check: older rfs build   work\repo-two            │
│daemon 21044  detached            0.2   702M   12s    ok                       work\repo-one            │
```

The example is illustrative. **Auto-clean** acts only on certain findings, and checks each one again just before acting:

- a record or lease in the state directory (`%LOCALAPPDATA%\ranvier-fsharp`, or `$RFS_STATE_DIR`) whose process exited, or whose PID another process now holds. The record is deleted; that other process is never touched.
- an `rfs mcp` or `ranvierautocomplete` whose client exited. Both talk over stdin/stdout, so nothing can reach them again; they are stopped.
- a temp file left behind by an interrupted record write.

**Flagged** rows (yellow) are judgment calls left to you: a daemon or MCP server started from a different rfs build, a daemon still running a minute past its own idle timeout, a record not refreshed in four heartbeat intervals, or (on Linux) a server re-parented to init. `k` stops the selected process: a daemon gets its `shutdown` request, then a kill after 5 s. `c` stops every flagged process. Both ask first. `a` or `--no-auto-clean` turns auto-clean off.

Watching keeps nothing alive. A daemon does not count the monitor's pings, or the `monitor` request that reads its counters, as use, so its idle clock keeps running (daemons from rfs 0.1.4 on). The monitor reads counters only from daemons built from its own rfs, because older daemons would count the request.

| Key | Action |
| :--- | :--- |
| ↑ ↓ PgUp PgDn Home End, mouse | Select a process |
| `s` / `r` / click a heading | Sort / reverse |
| `k` | Stop the selected process |
| `c` | Stop every flagged process |
| `a` | Auto-clean on / off |
| `/` | Filter by kind, PID, state, parent, workspace or command line |
| `+` / `-` | Poll interval, 250–10000 ms (default 1000; `--interval-ms`) |
| `p` or Space / `u` | Pause / sample now |
| `?` / `q` or Ctrl+C | Help / quit |

Scripts and agents cannot drive a terminal UI, so use one snapshot instead:

```bash
rfs top --once            # one table, ASCII only
rfs top --once --json     # one JSON snapshot
rfs top --once --clean    # apply auto-clean too, and print what it removed
```

With redirected input or output, `rfs tui` prints one snapshot. `rfs tui --render=120x36` draws one frame of live data as text, with auto-clean off, to check the layout without a terminal. Windows and Linux report parents, command lines and I/O. macOS reports neither parents nor I/O, so nothing is stopped automatically there. Linux re-parents orphans to init, so an orphaned stdio server is flagged rather than stopped.

### Benchmark Summary: Competing Weightings vs. `no-tool` (`claude --model haiku`, 28 Trials)

Using $V(w_T, w_C) = 100 \cdot Q \cdot (30\text{s}/T)^{w_T} \cdot (\$0.006/C)^{w_C}$ with conservative timeout imputation on the 14-project baseline `dotnet build` timeout (`240.12 s`):

| Arm (Warm, Full 6-Cell Suite) | Total Time (`no-tool` ratio) | Total Cost (`no-tool` ratio) | Time-Weighted $V_{80T}$ (`no-tool` ratio) | Cost-Weighted $V_{80C}$ (`no-tool` ratio) |
| :--- | :---: | :---: | :---: | :---: |
| `baseline-no-rfs` (`no-tool`) | `389.91s (1.00x)` | `$0.03973* (1.00x)` | `52.51 (1.00x)` | `78.70 (1.00x)` |
| `stdio-daemon` (`rfs` CLI) | `215.27s (0.55x)` | `$0.04167 (1.05x)` | `82.76 (1.58x)` | **`84.40 (1.07x)` (#1)** |
| `mcp-daemon-always` (`rfs mcp`) | **`195.08s (0.50x)`** | `$0.05018 (1.26x)` | **`86.07 (1.64x)` (#1)** | `74.02 (0.94x)` |
| `mcp-daemon-deferred` (`--no-always-load`) | `234.88s (0.60x)` | `$0.04414 (1.11x)` | `77.13 (1.47x)` | `80.07 (1.02x)` |

On large multi-project edit loops (`ranvier-fsharp`, 14 projects), `rfs mcp` cuts warm edit-check-fix time to **`37.46 s` (`4.17x` $V_{80T}$)** vs. the `240.12 s` baseline timeout, while `rfs` CLI wins Cost-Weighted valuation on both large read-only analysis (**`1.33x` $V_{80C}$**, `0.74x` USD cost) and large edit loops (**`1.27x` $V_{80C}$**, `0.30x` time).

- Full operator guide: [docs/rfs.md](docs/rfs.md)
- Purely agent-relevant operational spec: [docs/rfs-agent.md](docs/rfs-agent.md)
- Full 28-trial methodology & ratio matrices: [docs/agent-mcp-vs-stdio.md](docs/agent-mcp-vs-stdio.md)
- Agent skills: [skills/rfs/SKILL.md](skills/rfs/SKILL.md) (usage) · [skills/setup-rfs/SKILL.md](skills/setup-rfs/SKILL.md) (setup)

---

## Building & Packing from Source

### Repository Layout

`ranvier-fsharp` builds against the sibling [`fickle-fsharp`](https://github.com/shayanhabibi/fickle-fsharp) fork (`fickle_decl` branch), which exposes declaration-level checking and non-retaining semantic classification in `FSharp.Compiler.Service.dll` + `FSharp.Core.dll`.

```text
parent-dir/
├── fickle-fsharp/    # https://github.com/shayanhabibi/fickle-fsharp (branch: fickle_decl)
└── ranvier-fsharp/   # https://github.com/ranvier-org/ranvier-fsharp (branch: main)
```

> Override the fork output directory at any time with `-p:FickleFcsDir=/path/to/net10.0/` (or environment variable `FickleFcsDir`).

The VS Code extension in `editors/vscode` builds on its own, without the fork: `npm ci && npm run build && npm test` there. Its [README](editors/vscode/README.md#building) has the details.

### 1. Clone and Build the FCS Fork

```bash
git clone -b fickle_decl https://github.com/shayanhabibi/fickle-fsharp.git
git clone https://github.com/ranvier-org/ranvier-fsharp.git
cd ranvier-fsharp

# Builds fslex, fsyacc, and FSharp.Compiler.Service targeting net10.0:
pwsh -File build/fork.ps1
```

### 2. Build & Test `ranvier-fsharp`

```bash
dotnet build RanvierFSharp.slnx -c Release

# Run the test suites:
dotnet run --project tests/Rfs.Lsp.Tests -c Release --no-build
dotnet run --project tests/Rfs.Harness.Tests -c Release --no-build
dotnet run --project tests/Rfs.Checkpoint.Tests -c Release --no-build
dotnet run --project tests/Rfs.Decl.Tests -c Release --no-build
dotnet run --project tests/Rfs.Checker.Tests -c Release --no-build
dotnet run --project tests/Rfs.Server.Tests -c Release --no-build
dotnet run --project tests/Rfs.Agent.Tests -c Release --no-build
```

### 3. Pack & Verify All NuGet Packages + Portable Bundles

```powershell
pwsh -File build/pack.ps1
pwsh -File build/verify-packages.ps1 -NupkgDir ./artifacts/nupkg
```

This outputs all 8 `.nupkg` archives in `artifacts/nupkg/` (`Ranvier.FSharp.{Lsp,Projects,Checker,Checker.Traced,Server,Server.Traced}` + `Ranvier.AutoComplete` + `Ranvier.FSharp.Agent`), `artifacts/publish/ranvierautocomplete.dll` (ready for `"FSharp.fsac.netCoreDllPath"` in VS Code), and `artifacts/publish-rfs/rfs.dll`, then verifies them in isolated out-of-repo tool, F#, and C# consumer builds.

---

## Debugging & Causal Graph Inspection (`rfs/why`)

- **Untraced packages / Release builds** (`Ranvier.FSharp.Checker`, `Ranvier.FSharp.Server`, `Ranvier.AutoComplete`, `Ranvier.FSharp.Agent`) link the untraced `Ranvier` package for zero tracing overhead.
- **Traced packages / Debug builds** (`Ranvier.FSharp.Checker.Traced`, `Ranvier.FSharp.Server.Traced`, or `-c Debug` / `-p:RanvierTrace=true`) link `Ranvier.Traced` and enable the custom **`rfs/why`** JSON-RPC request (`{"textDocument": {"uri": "file:///..."}, "position": {"line": 4, "character": 5}}`), returning the exact causal chain from changed input signals to the declaration's last check.

---

## Publishing & Releases

1. Ensure `shayanhabibi/fickle-fsharp` has the latest `fickle_decl` branch pushed:
   ```bash
   git -C ../fickle-fsharp push origin fickle_decl
   ```
2. Push `main` and tag either a standalone `Ranvier.AutoComplete` release (`ranvierautocomplete-v0.1.1`), a standalone `Ranvier.FSharp.Agent` release (`rfs-v0.1.0`), or a full workspace suite release (`v0.1.0`):
   ```bash
   git push -u origin main

   # Release Ranvier.FSharp.Agent (`rfs`) CLI/MCP tool + standalone archives:
   git tag rfs-v0.1.0
   git push origin rfs-v0.1.0

   # Or release Ranvier.AutoComplete CLI tool + standalone archives:
   # git tag ranvierautocomplete-v0.1.1
   # git push origin ranvierautocomplete-v0.1.1

   # Or release all 8 NuGet packages (libraries + both CLI tools):
   # git tag v0.1.0
   # git push origin v0.1.0
   ```
   The [`.github/workflows/publish.yml`](.github/workflows/publish.yml) workflow authenticates via NuGet Trusted Publishing (OIDC, `NuGet/login@v1`), builds `fickle-fsharp` + `ranvier-fsharp`, runs isolated consumer smoke tests (`build/verify-packages.ps1`), pushes to NuGet.org, and attaches portable & RID archives (`win-x64`, `linux-x64`, `osx-arm64`) + `.nupkg` files to a GitHub Release.

To verify published packages live from `https://api.nuget.org/v3/index.json` in a clean NuGet cache:
```powershell
# Verify the 0.1.0 Ranvier.FSharp.Agent (`rfs`) tool:
pwsh -File build/verify-packages.ps1 -OnlineOnly -AgentOnly -AgentVersion 0.1.0

# Verify the 0.1.1 Ranvier.AutoComplete CLI tool:
pwsh -File build/verify-packages.ps1 -OnlineOnly -ToolOnly -ToolVersion 0.1.1

# Verify the full 8-package library + tool suite:
pwsh -File build/verify-packages.ps1 -OnlineOnly
```

---

## Acknowledgements & Attribution

`ranvier-fsharp` stands on the shoulders of the **[Ionide](https://ionide.io)** team ([github.com/ionide](https://github.com/ionide)), without whom this project simply would not be possible. Over more than a decade of open-source stewardship, the Ionide maintainers and contributors designed, refined, and maintained the modern cross-editor F# developer experience — and the code in this repository is largely based on their talented work:

- **[FsAutoComplete (FSAC)](https://github.com/ionide/FsAutoComplete)** *(Apache-2.0 — Tomas Petricek, Ben Winkel, Igor Siguta, Robin Neatherway, Dave Thomas, Krzysztof Cieślak, Chet Husk, Jimmy Byrd, Florian Verdonck, and all FSAC contributors)*: `Ranvier.FSharp.Server` draws heavily on FSAC's architecture, protocol conventions, and feature semantics — including hover & signature formatting, completion & auto-open namespace edits, semantic token mapping, inlay hints, code lenses, pipeline/inline value hints, navigation & rename rules, built-in `FSAC0001`–`FSAC0004` analyzers, quick fixes & stub-generation code actions, and the custom `fsharp/*` (`workspacePeek`, `workspaceLoad`, `project`, `lineLens`, `pipelineHint`, `documentation*`) protocol surface.
- **[Ionide.LanguageServerProtocol](https://github.com/ionide/LanguageServerProtocol)** *(MIT — Krzysztof Cieślak & Ionide contributors)*: Provides the strongly typed LSP protocol types and serialization contracts used across `Ranvier.FSharp.Server`.
- **[Ionide.ProjInfo](https://github.com/ionide/proj-info)** *(MIT — Enrico Sada, Chet Husk & Ionide contributors)*: Powers MSBuild SDK discovery (`MSBuildLocator`), design-time F# project evaluation, and `.sln` inspection in `Ranvier.FSharp.Projects`.
- **[ionide-vscode-fsharp](https://github.com/ionide/ionide-vscode-fsharp)** *(MIT — Krzysztof Cieślak, Chet Husk, Jimmy Byrd & Ionide contributors)*: The flagship F# extension for VS Code whose `FSharp.fsac.netCoreDllPath` integration makes `ranvierautocomplete` a seamless drop-in experience.

Special thanks as well to:
- **The F# Compiler & `FSharp.Compiler.Service` Team** ([dotnet/fsharp](https://github.com/dotnet/fsharp), `.NET Foundation` and contributors), upon which [`fickle-fsharp`](https://github.com/shayanhabibi/fickle-fsharp) builds declaration-level incremental type-checking.
- **[Fantomas](https://github.com/fsprojects/fantomas)** *(Florian Verdonck, Dave Thomas & fsprojects contributors)* for F# source formatting.

Full upstream copyright and license notices are included in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) (distributed in every NuGet package and release archive).

## License

[MIT](LICENSE) — Copyright (c) 2026 Shayan Habibi. See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for third-party attribution and Apache-2.0 / MIT notices for adapted upstream components.
