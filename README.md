<p align="center">
  <img alt="ranvier: declaration-incremental F# tooling on Ranvier" src="brand/og/home.png">
</p>

# ranvier-fsharp

F# tooling that checks code one declaration at a time, built on [Ranvier](https://github.com/ranvier-org/Ranvier.NET)'s reactive graph and [`fickle-fsharp`](https://github.com/shayanhabibi/fickle-fsharp), a fork of `FSharp.Compiler.Service` with declaration-level checking. An edit inside a function or binding re-checks that declaration, and stops there when its inferred signature is unchanged.

> **Massive Props to the [Ionide](https://ionide.io) Team:** `Ranvier.AutoComplete` would not exist without the talent and dedication of the **[Ionide](https://github.com/ionide)** maintainers and contributors. The language server surface, protocol handling, workspace loading, analyzers, code actions, and editor feature behavior in this repository are largely based on and adapted from their landmark work across **[FsAutoComplete (FSAC)](https://github.com/ionide/FsAutoComplete)**, **[Ionide.LanguageServerProtocol](https://github.com/ionide/LanguageServerProtocol)**, **[Ionide.ProjInfo](https://github.com/ionide/proj-info)**, and **[ionide-vscode-fsharp](https://github.com/ionide/ionide-vscode-fsharp)**. While `ranvier-fsharp` introduces a new declaration-incremental [Ranvier](https://github.com/ranvier-org/Ranvier.NET) checking graph underneath, the rich F# IDE experience it delivers stands squarely on the foundation Ionide built for the F# community. See [Acknowledgements & Attribution](#acknowledgements--attribution) for full credit.

## Building from source

Use `./build.sh --schema` to list commands and `./build.sh build --explain` to inspect the build
plan. Use `./build.sh tui` for the interactive interface or `--json` for structured output.

Use `./build.sh` (or `.\build.cmd` on Windows) for repository commands. The first run publishes
a native runner and later calls reuse it until a Build input changes. See the [build guide](docs/building.md).

## The tools

<table>
<tr>
<td width="50%" valign="top">

[![ranvierautocomplete: an F# language server](brand/og/ranvierautocomplete.png)](docs/ranvierautocomplete.md)

**[`ranvierautocomplete`](docs/ranvierautocomplete.md)**: an F# language server for Ionide, Neovim, Helix, Zed, Emacs and any stdio LSP client, in place of `fsautocomplete`.

[![Ranvier.AutoComplete on NuGet](https://img.shields.io/nuget/v/Ranvier.AutoComplete?label=Ranvier.AutoComplete)](https://www.nuget.org/packages/Ranvier.AutoComplete)

```sh
dotnet tool install -g Ranvier.AutoComplete
```

</td>
<td width="50%" valign="top">

[![Ranvier for F#: the reactive graph in VS Code](brand/og/vscode.png)](editors/vscode/README.md)

**[Ranvier for F#](editors/vscode/README.md)**: a VS Code extension that draws the reactive graph of your Ranvier code: what each write runs, what wakes each effect, and which writes are hazards. It runs alongside Ionide, on `ranvierautocomplete` 0.1.9 or later.

[![Ranvier for F# on the VS Code Marketplace](https://img.shields.io/badge/VS%20Code%20Marketplace-ranvier.ranvier--fsharp-007ACC)](https://marketplace.visualstudio.com/items?itemName=ranvier.ranvier-fsharp)

```sh
code --install-extension ranvier.ranvier-fsharp
```

</td>
</tr>
<tr>
<td width="50%" valign="top">

[![rfs: F# for coding agents](brand/og/rfs.png)](docs/rfs.md)

**[`rfs`](docs/rfs.md)**: type checks, symbols, references and renames for coding agents such as Claude Code, Codex and Cursor, as a CLI and an MCP server over one shared incremental daemon.

[![Ranvier.FSharp.Agent on NuGet](https://img.shields.io/nuget/v/Ranvier.FSharp.Agent?label=Ranvier.FSharp.Agent)](https://www.nuget.org/packages/Ranvier.FSharp.Agent)

```sh
dotnet tool install -g Ranvier.FSharp.Agent
```

</td>
<td width="50%" valign="top">

[![Ranvier.FSharp.*: embed the checker](brand/og/libraries.png)](docs/libraries.md)

**[`Ranvier.FSharp.*`](docs/libraries.md)**: the checker, the language server, MSBuild project loading and the LSP plumbing as NuGet packages, with `.Traced` builds of the checker and the server.

[![Ranvier.FSharp.Server on NuGet](https://img.shields.io/nuget/v/Ranvier.FSharp.Server?label=Ranvier.FSharp.Server)](https://www.nuget.org/packages/Ranvier.FSharp.Server)

```sh
dotnet add package Ranvier.FSharp.Server
```

</td>
</tr>
</table>

## Which one you want

| You want | Use |
| --- | --- |
| F# in Neovim, Helix, Zed, Emacs, or VS Code with Ionide | [`ranvierautocomplete`](docs/ranvierautocomplete.md) |
| To see what your Ranvier code's writes run and wake, and its hazards, in VS Code | [Ranvier for F#](editors/vscode/README.md), with `ranvierautocomplete` as Ionide's server |
| F# type checks, symbols, references and renames for a coding agent | [`rfs`](docs/rfs.md) |
| The checker, or the whole language server, inside your own .NET code | [`Ranvier.FSharp.*`](docs/libraries.md) |

## Why declaration-incremental checking?

Traditional F# language servers re-typecheck entire files (and downstream files) on edits or retain heavy compiler `TcState` / `FSharpCheckFileResults` graphs across open buffers. `ranvier-fsharp` models F# parsing, dependency extraction, declaration-level type-checking, symbol uses, and cross-project signatures as a reactive `Ranvier` computation graph:

- **Declaration-level incremental checking**: Edits inside a function or binding body re-check only the affected declaration (`~1.7–12.6` declarations/edit instead of the whole file) and stop propagation immediately when the inferred signature is unchanged.
- **Zero compiler-object retention at rest**: Diagnostics, hovers, semantic classifications, symbol uses, and signature projections are extracted eagerly into compact immutable records; `FSharpCheckFileResults` are never retained on the heap.
- **Live in-memory cross-project propagation**: Unsaved buffer edits (in LSP) and saved disk edits (in `rfs`) propagate across `ProjectReference` boundaries in memory without rebuilding DLLs on disk.
- **Causal graph inspection (`rfs/why`)**: `.Traced` packages (`Ranvier.FSharp.Checker.Traced`, `Ranvier.FSharp.Server.Traced`) record causal node labels so callers can inspect the exact dependency path from changed inputs to any declaration's check.

## Documentation

- **[`ranvierautocomplete`](docs/ranvierautocomplete.md)**: installing it, setting it up in each editor, and every setting.
  - [Ranvier analysis](docs/ranvier-analysis.md): the opt-in hints, lenses and hazard warnings for code that uses Ranvier, and the graph commands.
  - [Colour swatches](docs/colors.md): which colour literals the server finds, and how the picker writes them back.
  - The preview commands, `ranvier.preview.list` and `ranvier.preview.generate`: a file's or a project's Ranvier.View components, and the generated props file that previews one, with the Ranvier analysis on or off. [Ranvier for F#](editors/vscode/README.md#the-component-preview) runs them.
- **[Ranvier for F#](editors/vscode/README.md)**: the VS Code extension.
- **[`rfs`](docs/rfs.md)**: the agent tool's guide, from installing it to the process monitor.
  - [Agent reference](docs/rfs-agent.md): the short operational reference written for agents.
  - [MCP or the CLI](docs/agent-mcp-vs-stdio.md): the 28-trial study behind choosing between them.
  - Agent skills: [rfs](skills/rfs/SKILL.md) for using it, [setup-rfs](skills/setup-rfs/SKILL.md) for installing it.
- **[`Ranvier.FSharp.*`](docs/libraries.md)**: the packages, embedding them, and the traced builds.
- **[Building, packing and releasing](docs/building.md)**: from the `fickle-fsharp` fork to the release tags.
- **[Banners](brand/README.md)**: how the cards on these pages are drawn.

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
