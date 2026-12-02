<!-- This page is also Ranvier.AutoComplete's README on nuget.org, which resolves no relative paths: keep its links and images absolute. -->

<img alt="ranvierautocomplete: an F# language server" src="https://raw.githubusercontent.com/ranvier-org/ranvier-fsharp/main/brand/og/ranvierautocomplete.png">

# `ranvierautocomplete`

`ranvierautocomplete`, the `Ranvier.AutoComplete` .NET tool, is a demand-driven, declaration-incremental F# language server built on [Ranvier](https://github.com/ranvier-org/Ranvier) and [`fickle-fsharp`](https://github.com/shayanhabibi/fickle-fsharp) (`FSharp.Compiler.Service`). It is a drop-in replacement for `fsautocomplete` (FSAC) in **Ionide for VS Code**, **Neovim**, **Helix**, **Zed**, **Emacs**, and any stdio LSP client.

Part of [ranvier-fsharp](https://github.com/ranvier-org/ranvier-fsharp), with the [Ranvier for F#](https://github.com/ranvier-org/ranvier-fsharp/blob/main/editors/vscode/README.md) VS Code extension, the [`rfs`](https://github.com/ranvier-org/ranvier-fsharp/blob/main/docs/rfs.md) agent tool and the [`Ranvier.FSharp.*`](https://github.com/ranvier-org/ranvier-fsharp/blob/main/docs/libraries.md) libraries.

## Why Ranvier.AutoComplete?

Traditional F# language servers re-typecheck entire files (and downstream files) on edits or retain heavy compiler `TcState` / `FSharpCheckFileResults` graphs across open buffers. `ranvierautocomplete` models F# parsing, dependency extraction, declaration-level type-checking, symbol uses, and cross-project signatures as a reactive [Ranvier](https://github.com/ranvier-org/Ranvier) computation graph:

- **Declaration-level incremental checking**: Edits inside a function or binding body re-check only the affected declaration (`~1.7â€“12.6` declarations/edit instead of the whole file) and stop propagation immediately when the inferred signature is unchanged.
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

## Standalone scripts

Open a single `.fsx` directly in an Ionide window configured to use `ranvierautocomplete`. The server resolves the script's SDK references, `#load` files and `#r "nuget: …"` packages and checks the editor buffer. Hover over a function to see its inferred signature, or type a dot after a type or value for member completion. You can use this workflow with no folder open. The first check may wait for a package restore.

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

### Option A â€” Install as a `.NET` Global Tool (Recommended for Neovim, Helix, Zed, Emacs, CLI)

From NuGet.org:
```bash
dotnet tool install -g Ranvier.AutoComplete
```

Or from a locally packed `.nupkg` (see [Building & Packing from Source](https://github.com/ranvier-org/ranvier-fsharp/blob/main/docs/building.md)):
```bash
dotnet tool install -g Ranvier.AutoComplete --add-source ./artifacts/nupkg
```

Verify installation:
```bash
ranvierautocomplete --version
```

### Option B â€” Portable Bundle (Recommended for VS Code Ionide `netCoreDllPath`)

Ionide for VS Code overrides FSAC via `FSharp.fsac.netCoreDllPath`, which expects the full path to `ranvierautocomplete.dll`. Either download `ranvierautocomplete-portable-net10.0.zip` from GitHub Releases and extract it to a permanent folder, or produce `./artifacts/publish/ranvierautocomplete.dll` locally with:

```powershell
pwsh -File build/pack.ps1
```

### Option C â€” Embed It as a Library

The server is also the `Ranvier.FSharp.Server` NuGet package, to run in-process from your own .NET code: see [the `Ranvier.FSharp.*` libraries](https://github.com/ranvier-org/ranvier-fsharp/blob/main/docs/libraries.md).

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
4. Check the **F#** output channel (`View -> Output -> F#`) â€” Ionide passes its standard FSAC CLI flags (`-v`, `--adaptive-lsp-server-enabled`, `--project-graph-enabled`, `--use-fcs-transparent-compiler`, `--state-directory`, etc.), all of which `ranvierautocomplete` accepts seamlessly.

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

VS Code draws a swatch beside each colour the server finds, and opens its colour picker on it; a picked colour is written back in the literal's own spelling (case, digit count, `#` or not, `uy`/`f` suffixes, byte or `[0, 1]` scale). Colours are read from the parse tree alone, so they appear while a project is still loading, and in an open file no loaded project holds. Every source is on by default except unprefixed strings; `"editor.colorDecorators": false` hides all swatches in VS Code. Every rule, with an example for each colour space, is in [docs/colors.md](https://github.com/ranvier-org/ranvier-fsharp/blob/main/docs/colors.md).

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

Record fields match in any case (`r`, `R`, `Red`, `RED`), in records, anonymous records and `struct {| ... |}`. Integer channels are always 0â€“255; `floatScale` decides floats, and a picked colour is written back on the same scale.

A name containing `argb` or `rgba` (`Color.FromArgb`, `let argbAccent = 0x80FBBF24`) overrides `hexByteOrder` for the literal it names. Constructors, tuples and 8-digit hex integers need a name containing `color`, `colour` or `rgb`; names for other colour spaces (`hsl`, `lab`, `cmyk`, ...) are left out.

#### Ranvier analysis (opt-in)

For code that uses the Ranvier reactive library, the server can read the graph the code builds from the compiler's typed tree, without running it: hints on each signal write, lenses on each effect and memo, and `Ranvier` warnings for proven hazards. It is off by default; turn it on with `"FSharp.ranvierAnalysis": true` or `--ranvier-analysis`. Everything it shows, its settings, its cache and the graph commands are in [Ranvier analysis](https://github.com/ranvier-org/ranvier-fsharp/blob/main/docs/ranvier-analysis.md), and the [Ranvier for F#](https://github.com/ranvier-org/ranvier-fsharp/blob/main/editors/vscode/README.md) VS Code extension draws its graph.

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
| `RanvierAnalysis` | `bool` | `false` | Ranvier reactive-graph write hints (inlay hints), wake lenses and `Ranvier` hazard warnings for projects that reference `Ranvier.dll` (also available via `--ranvier-analysis` CLI flag); see [Ranvier analysis (opt-in)](https://github.com/ranvier-org/ranvier-fsharp/blob/main/docs/ranvier-analysis.md) |
| `RanvierHints` | `object` | `{ writes: on, wakes: on, bindings: off, fields: off, everything: off, holdDelayMs: 700 }` | Which Ranvier hints and lenses show: each of `writes`, `wakes`, `bindings`, `fields` and `everything` is `off`, `on`, `hold` or `toggle`, the last two driven by the `ranvier.hold` and `ranvier.toggle` commands; see [Which Ranvier hints show](https://github.com/ranvier-org/ranvier-fsharp/blob/main/docs/ranvier-analysis.md#which-ranvier-hints-show) |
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
| `Colors.Enabled` | `bool` | `true` | Colour swatches (`textDocument/documentColor`) and picker write-back (`textDocument/colorPresentation`); see [docs/colors.md](https://github.com/ranvier-org/ranvier-fsharp/blob/main/docs/colors.md) |
| `Colors.Strings` | `bool` | `true` | `"#rgb"`, `"#rgba"`, `"#rrggbb"` and `"#rrggbbaa"` strings |
| `Colors.StringsWithoutHash` | `bool` | `false` | Also `"rrggbb"` and `"rrggbbaa"` strings without `#` |
| `Colors.HexIntegers` | `bool` | `true` | `0xRRGGBB` integers; 8-digit ones only under a name containing `color`, `colour` or `rgb` |
| `Colors.HexByteOrder` | `string` | `"rgba"` | Alpha position in 8-digit hex: `"rgba"` (CSS) or `"argb"` (.NET, WPF, Skia) |
| `Colors.Members` | `bool` | `true` | Named colours under a `Color`, `Colors`, `Colour`, `Colours` or `Palette` qualifier |
| `Colors.Records` | `bool` | `true` | Records with R, G, B or Red, Green, Blue fields, and optional alpha |
| `Colors.Constructors` | `bool` | `true` | Calls with 3 or 4 numeric literals to a name containing `color`, `colour` or `rgb` |
| `Colors.Tuples` | `bool` | `true` | Tuples of 3 or 4 numeric literals bound to, or passed as, such a name |
| `Colors.FloatScale` | `string` | `"auto"` | RGB float channels: `"auto"`, `"normalized"` (`[0, 1]`) or `"byte"` (0â€“255) |
| `Colors.Hover` | `bool` | `true` | A colour in the hover of a colour literal and of a value bound to one |
| `Colors.Spaces` | `bool` | `true` | HSL, HSV/HSB, Lab, LCH/HCL, OKLab, OKLCH and CMYK from names and record fields |
| `Colors.HueUnit` | `string` | `"auto"` | Hue unit: `"auto"` (turns for an HSL/HSV hue when every channel is <= 1), `"degrees"` or `"turns"` |

---

## Acknowledgements

ranvier-fsharp builds on the work of the [Ionide](https://ionide.io) maintainers and contributors. Its language server surface, protocol handling, workspace loading, analyzers and code actions are largely based on and adapted from [FsAutoComplete (FSAC)](https://github.com/ionide/FsAutoComplete) (Apache-2.0), with [Ionide.LanguageServerProtocol](https://github.com/ionide/LanguageServerProtocol), [Ionide.ProjInfo](https://github.com/ionide/proj-info) and [ionide-vscode-fsharp](https://github.com/ionide/ionide-vscode-fsharp) (MIT). The full credits are in the repository's [Acknowledgements & Attribution](https://github.com/ranvier-org/ranvier-fsharp#acknowledgements--attribution), and the upstream notices in [THIRD-PARTY-NOTICES.md](https://github.com/ranvier-org/ranvier-fsharp/blob/main/THIRD-PARTY-NOTICES.md), which every package carries.

## License

[MIT](https://github.com/ranvier-org/ranvier-fsharp/blob/main/LICENSE), copyright (c) 2026 Shayan Habibi.
