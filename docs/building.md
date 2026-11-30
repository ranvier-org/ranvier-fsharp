# Building, packing and releasing

How to build ranvier-fsharp from source, pack and verify its NuGet packages and archives, and release them.

## Repository Layout

`ranvier-fsharp` builds against the sibling [`fickle-fsharp`](https://github.com/shayanhabibi/fickle-fsharp) fork (`fickle_decl` branch), which exposes declaration-level checking and non-retaining semantic classification in `FSharp.Compiler.Service.dll` + `FSharp.Core.dll`.

```text
parent-dir/
├── fickle-fsharp/    # https://github.com/shayanhabibi/fickle-fsharp (branch: fickle_decl)
└── ranvier-fsharp/   # https://github.com/ranvier-org/ranvier-fsharp (branch: main)
```

> Override the fork output directory at any time with `-p:FickleFcsDir=/path/to/net10.0/` (or environment variable `FickleFcsDir`).

The VS Code extension in `editors/vscode` builds on its own, without the fork: `npm ci && npm run build && npm test` there. Its [README](../editors/vscode/README.md#building) has the details.

## 1. Clone and Build the FCS Fork

```bash
git clone -b fickle_decl https://github.com/shayanhabibi/fickle-fsharp.git
git clone https://github.com/ranvier-org/ranvier-fsharp.git
cd ranvier-fsharp

# Builds fslex, fsyacc, and FSharp.Compiler.Service targeting net10.0:
pwsh -File build/fork.ps1
```

## 2. Build & Test `ranvier-fsharp`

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

## 3. Pack & Verify All NuGet Packages + Portable Bundles

```powershell
pwsh -File build/pack.ps1
pwsh -File build/verify-packages.ps1 -NupkgDir ./artifacts/nupkg
```

This outputs all 8 `.nupkg` archives in `artifacts/nupkg/` (`Ranvier.FSharp.{Lsp,Projects,Checker,Checker.Traced,Server,Server.Traced}` + `Ranvier.AutoComplete` + `Ranvier.FSharp.Agent`), `artifacts/publish/ranvierautocomplete.dll` (ready for `"FSharp.fsac.netCoreDllPath"` in VS Code), and `artifacts/publish-rfs/rfs.dll`, then verifies them in isolated out-of-repo tool, F#, and C# consumer builds.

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
   The [`.github/workflows/publish.yml`](../.github/workflows/publish.yml) workflow authenticates via NuGet Trusted Publishing (OIDC, `NuGet/login@v1`), builds `fickle-fsharp` + `ranvier-fsharp`, runs isolated consumer smoke tests (`build/verify-packages.ps1`), pushes to NuGet.org, and attaches portable & RID archives (`win-x64`, `linux-x64`, `osx-arm64`) + `.nupkg` files to a GitHub Release.
3. The VS Code extension has its own tag, `vscode-v<version>`, naming `editors/vscode/package.json`'s version. [`.github/workflows/vscode.yml`](../.github/workflows/vscode.yml) builds and tests the tagged commit, publishes the `.vsix` to the Marketplace through its trusted publishing (`vsce publish --oidc`; the publisher `ranvier`'s policy names this repository and `vscode.yml`), and attaches it to a GitHub Release. Release `ranvierautocomplete` first when the extension needs a newer server.

To verify published packages live from `https://api.nuget.org/v3/index.json` in a clean NuGet cache:
```powershell
# Verify the 0.1.0 Ranvier.FSharp.Agent (`rfs`) tool:
pwsh -File build/verify-packages.ps1 -OnlineOnly -AgentOnly -AgentVersion 0.1.0

# Verify the 0.1.1 Ranvier.AutoComplete CLI tool:
pwsh -File build/verify-packages.ps1 -OnlineOnly -ToolOnly -ToolVersion 0.1.1

# Verify the full 8-package library + tool suite:
pwsh -File build/verify-packages.ps1 -OnlineOnly
```
