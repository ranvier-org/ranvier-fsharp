<!-- This page is also the README on nuget.org of every Ranvier.FSharp.* library, which resolves no relative paths: keep its links and images absolute. -->

<img alt="Ranvier.FSharp.*: embed the checker" src="https://raw.githubusercontent.com/ranvier-org/ranvier-fsharp/main/brand/og/libraries.png">

# The `Ranvier.FSharp.*` libraries

The layers under [`ranvierautocomplete`](https://github.com/ranvier-org/ranvier-fsharp/blob/main/docs/ranvierautocomplete.md) and [`rfs`](https://github.com/ranvier-org/ranvier-fsharp/blob/main/docs/rfs.md), as NuGet packages: the declaration-incremental checker, the language server, MSBuild project loading and the LSP plumbing. Embed the checker to type-check F# from your own code, or run the whole server in-process.

Part of [ranvier-fsharp](https://github.com/ranvier-org/ranvier-fsharp), with the [`ranvierautocomplete`](https://github.com/ranvier-org/ranvier-fsharp/blob/main/docs/ranvierautocomplete.md) language server, the [Ranvier for F#](https://github.com/ranvier-org/ranvier-fsharp/blob/main/editors/vscode/README.md) VS Code extension and the [`rfs`](https://github.com/ranvier-org/ranvier-fsharp/blob/main/docs/rfs.md) agent tool.

## Packages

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

## Tracing: causal graph inspection (`rfs/why`)

- **Untraced packages / Release builds** (`Ranvier.FSharp.Checker`, `Ranvier.FSharp.Server`, `Ranvier.AutoComplete`, `Ranvier.FSharp.Agent`) link the untraced `Ranvier` package for zero tracing overhead.
- **Traced packages / Debug builds** (`Ranvier.FSharp.Checker.Traced`, `Ranvier.FSharp.Server.Traced`, or `-c Debug` / `-p:RanvierTrace=true`) link `Ranvier.Traced` and enable the custom **`rfs/why`** JSON-RPC request (`{"textDocument": {"uri": "file:///..."}, "position": {"line": 4, "character": 5}}`), returning the exact causal chain from changed input signals to the declaration's last check.

---

## Acknowledgements

ranvier-fsharp builds on the work of the [Ionide](https://ionide.io) maintainers and contributors. Its language server surface, protocol handling, workspace loading, analyzers and code actions are largely based on and adapted from [FsAutoComplete (FSAC)](https://github.com/ionide/FsAutoComplete) (Apache-2.0), with [Ionide.LanguageServerProtocol](https://github.com/ionide/LanguageServerProtocol), [Ionide.ProjInfo](https://github.com/ionide/proj-info) and [ionide-vscode-fsharp](https://github.com/ionide/ionide-vscode-fsharp) (MIT). The full credits are in the repository's [Acknowledgements & Attribution](https://github.com/ranvier-org/ranvier-fsharp#acknowledgements--attribution), and the upstream notices in [THIRD-PARTY-NOTICES.md](https://github.com/ranvier-org/ranvier-fsharp/blob/main/THIRD-PARTY-NOTICES.md), which every package carries.

## License

[MIT](https://github.com/ranvier-org/ranvier-fsharp/blob/main/LICENSE), copyright (c) 2026 Shayan Habibi.
