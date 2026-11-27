# The server's own Ranvier moves to 0.2.4

`Ranvier` and `Ranvier.Traced` go from 0.2.1 to 0.2.4 in `Directory.Packages.props`. `Ranvier.Terminal` and `Ranvier.Terminal.Traced` stay at 0.1.3, the newest on nuget.org (measured here, 2026-11-27). Ranvier 0.2.4 was built from ranvier-org/Ranvier commit `74a347974b49447b2947bb2f0cf67a165c4c1e9c` (from the task brief). Every figure below was measured here on 2026-11-27 unless it says otherwise.

## Binary compatibility (measured here)

`Ranvier.Terminal` 0.1.3 reaches `Ranvier` through `Ranvier.Terminal.View` 0.1.3, which was compiled against 0.2.1, and `Rfs.Agent` runs it on 0.2.4. The check decodes every TypeRef and MemberRef whose resolution scope is the assembly `Ranvier`, and looks each one up in 0.2.4's `Ranvier.dll` by full type name, member name and decoded signature (return type, parameter types, generic arity, instance or static; not the name alone). A member is also searched along the base-type chain inside `Ranvier`. A type that exists but is not public or nested-public counts as unresolved. The script is `bincompat.fsx`, run with `dotnet fsi`; it is kept outside the repo.

| Package set | Assemblies in `lib/net10.0` | TypeRefs checked | MemberRefs checked | Unresolved |
|---|---|---|---|---|
| plain: Terminal, Terminal.View, Terminal.Core, Terminal.Components, Terminal.Css, against `ranvier` 0.2.4 | 5 | 16 | 70 | 0 |
| `.Traced`, the same five, against `ranvier.traced` 0.2.4 | 5 | 16 | 70 | 0 |

Per assembly (the same in both sets): Terminal 7 TypeRefs and 13 MemberRefs; Terminal.View 8 and 56; Terminal.Components 1 and 1; Terminal.Core and Terminal.Css reference no `Ranvier` types.

Controls, to show the check can fail: checking Terminal.View against `Ranvier.Terminal.Core.dll` instead of `Ranvier.dll` reports 64 unresolved; checking `Ranvier.dll` against itself reports 0 references and 0 unresolved.

## Build (measured here)

Command: `dotnet build RanvierFSharp.slnx -c Release -p:FickleFcsDir=...`

| Build | Result | Warnings | Errors |
|---|---|---|---|
| HEAD before the edit | succeeded, 42 s | 3 | 0 |
| after the bump | succeeded, 43 s | 3, the same three | 0 |
| `src/Rfs.Checker` with `-p:RanvierTrace=true` | succeeded, 12 s | 0 | 0 |
| `src/Rfs.Agent` with `-p:RanvierTrace=true` | succeeded, 16 s | 1, the first below | 0 |

The three warnings, before and after: FS3511 at `src/Rfs.Server/Workspace.fs(684,9)`, FS0066 at `tests/Rfs.Server.Tests/PublishFixTests.fs(257,35)`, FS3511 at `tests/Rfs.Server.Tests/ReferencesIndexTests.fs(381,23)`. No new warnings. `Rfs.Agent`'s output `Ranvier.dll` is byte-identical to the 0.2.4 package's.

## Code changes

No product code changed. 0.2.4 builds as is. One test changed:

`tests/Rfs.Server.Tests/CodeActionsAndFormattingTests.fs`, `assertNoCompilerRetention`. The walker follows every object field except Ranvier's own graph edges, which it skips by field name (`sources`, `observers`, `scope`, ...). 0.2.4 moved a memo's edges from `Memo<T>` onto its node under new names, found by listing `Ranvier.dll`'s instance fields: `Node.SourcesField`, `Node.ScopeField`, `MemoNode.Observers`. With the old names only, the walker crossed those edges into other memos and reported `FSharp.Compiler.Declarations.FileResult` as retained by the Publisher. The change adds those three names to the skip list, the same edges the old names skipped. It does not change what the test forbids (any `FSharp.Compiler*`, `FileView`, `TextView` or `FileCheck` object reachable through the Publisher's own values) and changes no product behaviour.

## Suites, unfiltered, one at a time (measured here)

| Suite | Result | Elapsed |
|---|---|---|
| Rfs.Reactive.Tests | 61/61 | 5.0 s |
| Rfs.Decl.Tests | 245/245 | 1 min 51 s |
| Rfs.Checkpoint.Tests | 12/12 | 54 s |
| Rfs.Harness.Tests | 84 passed, 1 ignored, 0 failed | 42 s |
| Rfs.Agent.Tests | 44/44 | 1 min 08 s |
| Rfs.Lsp.Tests | 23/23 | 1.1 s |
| Rfs.Server.Tests | 747/747 | 10 min 43 s |
| Rfs.Checker.Tests | 444/444 | 42 min 32 s |

Rfs.Checker.Tests ran 42:32 against the 51:09 baseline; the machine's load differed. Rfs.Server.Tests ran 10:43 against the 11:39 baseline. The first seven rows ran against the build before the test edit; the test edit changes only `Rfs.Server.Tests`, so the other suites were not re-run for it. Rfs.Server.Tests and Rfs.Checker.Tests in the table are from the final runs, after the test edit.

## Failures on the way, and how each was classified

First unfiltered Rfs.Server.Tests run (before the test edit): it stopped making progress at the 16:52 mark and was killed at about 38 min against the 11:39 baseline. A stack dump showed the process in `PublishFixTests`' deliberate CPU burners test (`500 back-to-back edits keep the editor's text`) at about 19 of 24 cores, with the graph thread idle. That test passes alone in 3 s at HEAD. Classified as load-dependent, not the bump: other sessions were building and running scripts on the machine at the time, and the next full run finished in 10:53 without the hang. Not reproduced, not fixed.

Second unfiltered Rfs.Server.Tests run at HEAD (with the bump, before the test edit): 744 passed, 0 failed, 3 errored.

| Test | At parent (0.2.1) | At HEAD (0.2.4), alone | Classification |
|---|---|---|---|
| `Task7.PublisherTagsAndAnalyzers ... zero compiler retention` | passes | fails: Publisher retains `FileResult` | caused by the bump; the walker's field names. Fixed as above; passes after |
| `Task7.ReviewRegressions.Finding 2: Open B.fs updates FSAC0001 ...` | passes | fails, the same message | caused by the bump; same fix; passes after |
| `References.cancelling ends the request during the scan, with a read held` | passes | passes | flaky under load, not the bump (passed in isolation at both commits and in both later full runs); not fixed |

The parent run used a detached worktree at `HEAD~` (3838733, whose code is the same as HEAD's before the edit; HEAD only added docs commits), built with the same command, with `Ranvier` 0.2.1 in its `project.assets.json`. It was removed afterwards with `git worktree remove --force` and `git worktree prune`.

Final Rfs.Server.Tests run after the test edit: 747/747, 0 errored.
