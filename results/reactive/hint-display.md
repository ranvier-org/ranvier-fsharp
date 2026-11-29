# Ranvier hint display: the option-off measurement and the gate

Run on 2026-11-30 at abc50d5 (the parent of this commit; docs uncommitted), on branch `feat/ranvier-hint-display`, on the
owner's Windows 11 Pro 10.0.26300 machine, .NET SDK 10.0.404 and runtime 10.0.15 (read from the dumps' module paths), a
Release build against the `fickle-fsharp` fork's compiler service, as the gate builds it (`dotnet build
RanvierFSharp.slnx -c Release -p:FickleFcsDir=<fork>\artifacts\bin\FSharp.Compiler.Service\Release\net10.0\`).
Spec `docs/specs/2026-11-29-ranvier-hint-display-design.md`.

Every figure is labelled: **measured here** (this run), **from documentation** (an earlier result file in the
repository), or **general knowledge**.

## What shipped

Two new opt-in inlay hints from the Ranvier analysis: a binding hint (what a binding reads and what can wake it) and a
field hint (where a field's signals are written and what reads them), with nodes named by module value, field or local
`let`, and write sites by the definition that holds them. The `RanvierHints` setting (`FSharp.ranvierHints`) puts
writes, wakes, bindings, fields and everything each in `off`, `on`, `hold` or `toggle`, with defaults that keep the
display as it was. The server advertises and answers `ranvier.hold` and `ranvier.toggle`, which an owner binds to keys;
`everything` shows every kind, every name, the reasons behind each `+ unknown`, and a hint on each signal's creation
line. The README section "Ranvier analysis (opt-in)" describes all of it.

## Does `Rfs.Reactive.dll` load with the option off?

Measured here. Ruling 10: the test host loads `Rfs.Reactive.dll` itself, so this is measured on the built server.

**Method.** A throwaway scripted client in `<scratchpad>\hintoff\client` (a console project over `Rfs.Lsp`'s
`LspClient`, not in the repository) starts a copy of `src/Ranvier.AutoComplete`'s Release output over stdio, on a
restored copy of `tests/fixtures/ReactiveView`. It sends `initialize` with `{"AutomaticWorkspaceInit":true}` (option
off) and `initialized`, opens `Views.fs`, waits for its `publishDiagnostics`, then sends `workspace/executeCommand`
for `ranvier.hold` with `[["bindings","fields"]]` and for `ranvier.toggle` with `[["everything"]]`, one
`textDocument/inlayHint` over the file and one `textDocument/codeLens`. It pauses 3 to 5 s after each stage, while
`dotnet-dump collect --type Mini -p <server pid>` and `dotnet-dump analyze <dump> -c clrmodules` read the modules. The
control is the same client with `"RanvierAnalysis":true` and `"RanvierHints":{"bindings":"hold","fields":"hold",
"everything":"toggle"}`.

The first run wrote the server's project cache (`obj/rfs-spec.v7.json`) and evaluated the project through MSBuild; later
runs read the cache and load no MSBuild modules. So the off run was repeated after the control, with the cache warm,
for a like-for-like count.

| Run | When | Managed modules | Rfs.Reactive.dll |
|---|---|---|---|
| off, cache cold (first run) | after initialize | 105 | not loaded |
| off, cache cold | Views.fs open and published, 5 s later | 105 | not loaded |
| off, cache cold | after both commands, one inlayHint and one codeLens | 105 | not loaded |
| control: on, cache warm | after initialize | 67 | loaded (mapped 0x96000 B) |
| control: on, cache warm | Views.fs open and published, 5 s later | 67 | loaded |
| control: on, cache warm | after both commands, one inlayHint and one codeLens | 67 | loaded |
| off, cache warm | after initialize | 66 | not loaded |
| off, cache warm | Views.fs open and published, 5 s later | 66 | not loaded |
| off, cache warm | after both commands, one inlayHint and one codeLens | 66 | **not loaded** |

Each count includes one `(Dynamic)` module. The warm off run and the control differ by one module, `Rfs.Reactive.dll`.
The cold run holds every module of the warm one, plus 39 more: MSBuild, NuGet, SDK and SourceLink task assemblies, the
SDK's `FSharp.Build.dll` and `FSharp.Core.dll`, and the runtime assemblies they load.

What the client saw, measured here:

- With the option off, both commands answered `null`. The inlayHint gave 127 hints, none of them Ranvier text (type
  and parameter-name hints only); the codeLens gave 102 lenses; `Views.fs` published 0 diagnostics.
- In the control, both commands answered `null` too, and the toggle showed `everything`: 200 hints, among them
  `written in bump (:40) · read by 2 bindings` on `Count`, `reads Count · woken by bump (:40)` on the `span` binding,
  `reads Hidden · nothing writes it` on the `button` binding, `` + unknown: `Spare` may be read where the graph can't
  see `` on `Spare` and `read by 2 bindings · written in bump (:40)` on `Count`'s creation line; 101 lenses; 4
  diagnostics.

**With hint settings and the option off.** Measured here, on the final fix wave's Release build (dc99bec plus the
wave's changes, uncommitted when it ran), with the cache warm. The same client sends initializationOptions
`{"AutomaticWorkspaceInit":true,"RanvierHints":{"bindings":"hold","everything":"toggle"}}`, so `updateConfig` takes the
hint settings with the analysis off, then the same `ranvier.hold` and `ranvier.toggle` presses, one inlayHint and one
codeLens.

| Run | When | Managed modules | Rfs.Reactive.dll |
|---|---|---|---|
| off with hint settings, cache warm | after initialize | 66 | not loaded |
| off with hint settings, cache warm | Views.fs open and published, 5 s later | 66 | not loaded |
| off with hint settings, cache warm | after both commands, one inlayHint and one codeLens | 66 | **not loaded** |

At each stage its module list is the warm off run's, path for path. After the requests it differs from the control's by
one module, `Rfs.Reactive.dll`. Both commands answered `null`, the inlayHint gave 127 hints, none of them Ranvier text,
the codeLens gave 102 lenses, and `Views.fs` published 0 diagnostics.

## The gate

Measured here, at abc50d5 with this file and the README uncommitted, by `<scratchpad>\gate-017.ps1`: a Release build
of `RanvierFSharp.slnx` (incremental, 0 warnings, 0 errors; the build before the off measurement gave 3 warnings,
FS3511 twice and FS0066, in files this feature did not change), the six light suites one at a time and unfiltered,
then, under the shared heavy-test lock, every `Rfs.Server.Tests` test but one by exact name in four chunks, then
`Rfs.Checker.Tests` unfiltered with a 60-minute limit.

| Suite | Passed | Ignored | Failed | Errored | Time |
|---|---|---|---|---|---|
| Rfs.Reactive.Tests | 323 | 2 | 0 | 0 | 14 s |
| Rfs.Decl.Tests | 245 | 0 | 0 | 0 | 1 min 47 s |
| Rfs.Harness.Tests | 84 | 1 | 0 | 0 | 43 s |
| Rfs.Checkpoint.Tests | 12 | 0 | 0 | 0 | 1 min 7 s |
| Rfs.Agent.Tests | 45 | 0 | 0 | 0 | 1 min 4 s |
| Rfs.Lsp.Tests | 23 | 0 | 0 | 0 | 0.3 s |
| Rfs.Server.Tests, chunk 1 | 215 | 0 | 0 | 0 | 2 min 35 s |
| Rfs.Server.Tests, chunk 2 | 243 | 0 | 0 | 0 | 4 min 58 s |
| Rfs.Server.Tests, chunk 3 | 321 | 0 | 0 | 0 | 4 min 6 s |
| Rfs.Server.Tests, chunk 4 | 44 | 0 | 0 | 0 | 37 s |
| Rfs.Checker.Tests | 446 | 0 | 0 | 0 | 50 min 55 s |

- Server: 823 of the suite's 824 tests ran, all passed. The one left out is `Publish fixes.500 back-to-back edits keep
  the editor's text`, the known Windows test-client deadlock (tracked apart). No chunk stalled.
- The two ignored Reactive tests are `ptestCase`s, pending since the analysis landed (fea74d8): `a type test on a node
  parameter reached through a name is unknown` and `a value read that a computation woken by unseen code writes is not
  proven`.
- The ignored Harness test is `ProjectSpec.loads the corpus projects`, which skips itself when the corpus is not beside
  the checkout, as from this worktree (from documentation: report.md §2).
- Nothing hung, failed or was run again. The Checker suite finished inside its 60-minute limit; it took 40 min 0 s in
  report.md §2 (from documentation), and why this run took longer was not looked into.
- The gate ended `light=exit0, server-chunks=exit0, checker=exit0; lock freed`.
