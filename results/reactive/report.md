# Ranvier analysis: packaging, cost gate and smoke test

The release gate for the opt-in Ranvier reactive-graph analysis (spec `docs/specs/2026-11-27-ranvier-reactive-graph-design.md`).
Branch head 96a238f, run on 2026-11-28 on an AMD Ryzen 9 9900X (12 cores / 24 threads, 62 GB, Windows 11 Pro
10.0.26300), .NET SDK 10.0.404, fork `fickle-fsharp` at 8874711312.

Every figure is labelled: **measured here** (this run), **from documentation** (an earlier result file or doc in the
repository), or **general knowledge**. The final fix wave added to §5, added §8 (both measured here, on 2026-11-28, at
the commits they name) and renumbered the list of what is not measured to §9.

## 1. Packaging

Measured here.

- `pwsh -NoProfile -File build/pack.ps1 -Configuration Release -ForkDir C:\wk\ranvier-release\fickle-fsharp` failed at
  96a238f. `dotnet pack src/Rfs.Server --no-build` stopped with NETSDK1085 ("The 'NoBuild' property was set to true but
  the 'Build' target was invoked"): the `PackRfsReactive` target depended on `ResolveReferences`, which builds the project
  references. CI's `packages` job and `publish.yml` run the same pack.ps1.
- `src/Rfs.Server/Rfs.Server.fsproj` now packs `Rfs.Reactive.dll` and `Rfs.Reactive.xml` as `None` items into
  `lib/$(TargetFramework)`, the way `Rfs.Projects.fsproj` packs `FSharp.Compiler.Service.dll`. The pack then succeeds
  (52 s) and gives the 8 packages.
- `Ranvier.FSharp.Server` and `.Traced`: `lib/net10.0` holds `Rfs.Reactive.dll` (343,552 B), `Rfs.Reactive.xml`
  (50,995 B), `Rfs.Server.dll` and `Rfs.Server.xml`. The nuspec names no Rfs.Reactive dependency: Ranvier.FSharp.Checker
  (or `.Traced`) [0.1.4], FSharp.Core 10.0.100, Ionide.LanguageServerProtocol 0.7.0, MessagePack 2.5.307.
- `Ranvier.AutoComplete` and `Ranvier.FSharp.Agent`: `tools/net10.0/any/Rfs.Reactive.dll` and `.xml` are present.
- `pwsh -NoProfile -File build/verify-packages.ps1 -NupkgDir ./artifacts/nupkg` passed (all 8 inspected; tool,
  agent, untraced, traced and C# consumer smoke tests OK; 31 s). The new assertions are `ExtraLibs = @('Rfs.Reactive.dll')`
  for `Ranvier.FSharp.Server` and `.Traced`, and `tools/net10.0/any/Rfs.Reactive.dll` for both tool packages.
- Each new assertion fails when its file is missing. A copy of the packages with that one entry deleted gives exit 1
  and, in turn: "Ranvier.FSharp.Server missing bundled lib/net10.0/Rfs.Reactive.dll", the same for `.Traced`,
  "Ranvier.AutoComplete missing Rfs.Reactive.dll" and "Ranvier.FSharp.Agent missing Rfs.Reactive.dll".

## 2. Suites, unfiltered, Release

Measured here, after the cost gate, one suite at a time, each with
`dotnet run --project tests/<suite>/<suite>.fsproj -c Release --no-build "-p:FickleFcsDir=..." -- --summary` on the
untraced Release build of the branch (`dotnet build RanvierFSharp.slnx -c Release --no-incremental`, 3 warnings, the
same three as before the branch). `Rfs.Agent.Tests` ran with `RFS_STATE_DIR` in the scratchpad; no `rfs` process was
left after it, or after any suite.

| Suite | Passed | Ignored | Failed | Errored | Time |
|---|---|---|---|---|---|
| Rfs.Decl.Tests | 245 | 0 | 0 | 0 | 1 min 22 s |
| Rfs.Lsp.Tests | 23 | 0 | 0 | 0 | 0.3 s |
| Rfs.Harness.Tests | 84 | 1 | 0 | 0 | 37 s |
| Rfs.Checkpoint.Tests | 12 | 0 | 0 | 0 | 47 s |
| Rfs.Reactive.Tests | 140 | 0 | 0 | 0 | 6 s |
| Rfs.Agent.Tests | 44 | 0 | 0 | 0 | 1 min 1 s |
| Rfs.Checker.Tests | 446 | 0 | 0 | 0 | 40 min 0 s |
| Rfs.Server.Tests | 771 | 0 | 0 | 0 | 9 min 25 s |

- The ignored Harness test is `ProjectSpec.loads the corpus projects`, which skips itself when the corpus is not at
  `../ranvier-fsharp-corpus` from the checkout, as from this worktree.
- The Server suite ran unfiltered to the end. The known `Publish fixes` client deadlock did not happen, and no
  load-sensitive test failed, so nothing was run again.

## 3. Cost gate

### How it was run

Measured here. The ranvier part of `build/final-run.ps1 -Small` (all 17 `small` and `mid` scenarios, the 5 core `large`
scenarios, then the body scenarios again), with the option off, at three commits, then with the option on at the head.
The runs went back to back, from 03:38 to 04:41, with no build or test beside them:

| Point | Server | Results | Time |
|---|---|---|---|
| `off-e08da77` | e08da77, where the branch started (Ranvier 0.2.1) | `off-e08da77/` | 16.0 min |
| `off-bump` | e08da77 with 9d81eac cherry-picked (Ranvier 0.2.4 alone), as 229310d | `off-bump/` | 15.8 min |
| `off-head` | 96a238f, `ranvier` (option off) | `off-head/` | 15.6 min |
| `on-head` | 96a238f, `ranvier-reactive` (`"RanvierAnalysis": true`) | `on-head/` | 15.8 min |

What differs from `final-run.ps1`, and why:

- One `rfs-harness` (the branch's Release build) drives every point, so only the server differs. The harness's only
  change since e08da77 is the `codeLens.refreshSupport` capability.
- The corpus is passed in (`C:\Users\shaya\RiderProjects\ranvier-fsharp-corpus`), and results go to
  `results/reactive/<point>/`: from this worktree final-run.ps1 would find no corpus, and it would skip every run, as
  `results/server-final/` already holds results.
- The builds ran before the first timing, with `-p:FickleFcsDir`: e08da77 and the bump in detached scratchpad worktrees
  (since removed), the head as the solution build.
- FSAC's Step 2, the large probe and the FSAC compares are left out. FSAC is not under test, and final-run.ps1 would skip
  Step 2 anyway, since every FSAC result exists.
- The second pass also repeats `small-requests`, `mid-requests` and `large-requests`, after the three body scenarios, so
  request latencies have a measured spread.

Every run exited 0. Oracle diffs were 0 and failed steps 0 in every run. Publishes/edit and decls/edit are identical at
all four points in every scenario.

### Noise

From documentation, the brief's definition: the spread of `results/server-final/repeat/`, the November run
`docs/server-results.md` reports, as the largest |first run − repeat| over small-, mid- and large-body. Measured here:
the same spread between each of the four points and its own repeat (body and requests scenarios).

| Metric | From documentation (3 pairs) | Measured here (12 to 24 pairs) |
|---|---|---|
| Edit p50 | 8.7 ms (20.2%) | 2.5 ms (7.5%) |
| Edit p95 | 8.0 ms (13.3%) | 21.9 ms (32.0%) |
| Cold | 1,997 ms (33.1%) | 3,821 ms (43.1%) |
| Peak working set | 3.8 MB (1.4%) | 45.9 MB (8.9%) |
| Allocated | 28.7 MB (1.0%) | 239.1 MB (4.3%) |
| Hover p50 | no repeat | 6.1 ms (50.9%) |
| Completion p50 | no repeat | 2.3 ms (36.7%) |
| Definition p50 | no repeat | 0.7 ms (23.1%) |

The documented spread, from three pairs, is narrower than the spread measured today for edit p95, cold start and both
memory figures. By it, the bump alone (no product code) "rises beyond noise" 12 times, and the option-off repeats of
two points differ by more than it twice. The verdicts below therefore give both. Every scenario, metric and mark is in
`cost-gate.md`; the `rfs-harness compare` outputs are `compare-*.md`.

### Verdicts

Measured here. Deltas are the later point minus the earlier, over the 22 scenarios.

| Comparison | Edit p50 (diagnostics) | Edit p95 | Hover p50 | Beyond the documented spread | Beyond the spread measured here |
|---|---|---|---|---|---|
| Bump vs e08da77 (the bump's own cost) | −3.1 to +2.2 ms | −22.7 to +11.7 ms | −2.6 to +2.5 ms | 12: edit p95 ×4, cold ×1, peak ×6, alloc ×1 | 0 |
| HEAD-off vs bump (the feature's default-path cost) | −2.1 to +1.6 ms | −43.6 to +5.0 ms | −1.7 to +1.9 ms | 9: cold ×1, peak ×6, alloc ×2 | 0 |
| HEAD-on vs HEAD-off (Step 4) | −2.4 to +1.8 ms | −7.1 to +79.0 ms | −1.3 to +0.3 ms | 8: edit p95 ×2, cold ×3, peak ×3 | 3: edit p95 on mid-body (+28.0) and mid-crossproject (+79.0), definition p50 on mid-requests (+0.9) |

- **The bump's own cost:** none beyond the measured spread. No edit p50 or hover rise beyond either spread.
- **The feature with the option off:** no edit p50, edit p95, hover, completion, definition or references rise beyond
  either spread. The marks against the documented spread are cold start (large-references +3.5 s), peak working set
  (+6.6 to +42.9 MB) and allocation (large-references +121.7 MB, small-cold +33.4 MB). Each is within the spread
  measured here, and the same metrics swing as much between the bump and e08da77.
- **The option on, on corpora that do not reference Ranvier:** edit p50 and hover show no rise beyond either spread.
  Two edit p95 values rose beyond both, so both scenarios ran three more times, off and on alternating
  (`recheck/`, table in `cost-gate.md`):
  - mid-crossproject's p95 is its slowest of 10 edits, the first. It was 145.7 ms with the option on against 66.6 ms
    off. In the rechecks it was 76.7, 68.6 and 67.8 ms on, against 66.4, 68.5 and 72.4 ms off.
  - mid-body's p95 is its second slowest of 20 edits. It was 96.2 ms on against 68.2 ms off; the other option-off runs
    gave 79.6 to 98.5 ms, and the rechecks gave 90.5, 89.5 and 76.5 ms on against 93.4, 96.2 and 98.5 ms off.
  - Definition p50 on mid-requests was 3.3 ms on, against 2.3 to 3.1 ms in every option-off run and repeat.

  Neither edit p95 rise came back in the rechecks.
- **Semantic tokens:** not measured. No scenario requests them, and `rfs-harness` has no semantic-tokens step.

## 4. Smoke test on AstroShowcase

Measured here.

- **Client:** `rvsmoke`, a scratchpad console program on `Rfs.Lsp`'s `LspClient` (the client `rfs-harness` drives
  servers with). It runs the branch's Release `ranvierautocomplete.exe` with
  `{"AutomaticWorkspaceInit": true, "RanvierAnalysis": true}`.
- **Workspace:** a scratchpad copy of `C:\wk\ranvier-release\AstroShowcase`, whose sources are byte-identical to the
  original, which was not touched. The copy was restored earlier (Task 8) and loads: App.fs checks with 0 compiler
  diagnostics. Log: `smoke-astroshowcase.txt`.
- **Analysis:** the first Ranvier lens on App.fs came 9.8 s after didOpen. App.fs has 152 lenses, 52 of them Ranvier
  lenses.
- **RVR002 on App.fs:706-715:** none. App.fs gets no `Ranvier` diagnostic at all. Spec §6.6 expects unknown, which
  publishes nothing.
- **Lenses on `yaw`, `pitch` and `dist`:** every write of the three has the write lens "may run 1 effect + unknown",
  with one location. The writes are at 708:24, 709:24 and 710:24 (the landing branch), at 713:24, 714:24 and 715:24 (the
  glide), and at 719:36 (the spin, `yaw` only). The effect at 856 that reads all three shows
  "woken by 12 signals · 11 write sites + unknown", with 11 locations.
- **Save → lens refresh:**
  - The edit: insert or delete a comment line at line 700, inside `tick` above those writes, six times, alternating. Each
    time the client writes the file to disk and sends didChange and then didSave, 0.7 to 2.3 ms apart.
  - Timed from didSave to the server's `workspace/codeLens/refresh` request: 418.2, 234.8, 199.6, 356.6, 191.3 and
    196.2 ms (nearest-rank median 199.6 ms).
  - Timed from didSave to the answer of the client's next `textDocument/codeLens`, which shows the write lenses moved
    one line: 431.5, 250.3, 203.4, 359.2, 203.6 and 203.5 ms.
  - didChange to App.fs's compiler publish, the same edits: 206.5, 125.1, 113.1, 277.3, 112.4 and 119.4 ms with the
    option on, against 350.9, 144.9, 116.6, 122.1, 116.9 and 122.0 ms with it off.

## 5. Does `Rfs.Reactive.dll` load with the option off?

Measured here. The same client and copy, the option off. The modules are read with `dotnet-dump collect --type Mini`
and `clrmodules`.

| When | Managed modules | Rfs.Reactive.dll |
|---|---|---|
| after initialize | 57 | not loaded |
| App.fs open and published, 5 s later | 65 | not loaded |
| after one `textDocument/codeLens` on App.fs | 66 | **loaded**: the only new module (mapped 0x5A000 B) |
| after codeLens/resolve, hover and semanticTokens/full | 66 | loaded |
| control, the option on, after the smoke test | 66 | loaded |

With the option off, the first codeLens request loads `Rfs.Reactive.dll`. No Ranvier lens is returned (0 of 100 lenses).

**Final fix wave, measured here** (same client, copy and method, on 2026-11-28). `CodeLens.lenses` and `resolve` no
longer name an `Rfs.Reactive` type: their Ranvier parts are `NoInlining` functions called only while the option is on.

| When, option off | Managed modules | Rfs.Reactive.dll |
|---|---|---|
| after initialize | 57 | not loaded |
| App.fs open and published, 5 s later | 65 | not loaded |
| after one `textDocument/codeLens` on App.fs (100 lenses) | 65 | **not loaded** |
| after 20 codeLens/resolve, a hover and semanticTokens/full | 65 | not loaded |
| control: the wave's head with the old `CodeLens.fs`, after one codeLens | 66 | loaded (mapped 0x5C000 B) |

## 6. Spec §6.4.4: the setup reads of an open file

Measured here, with `rvprobe`, a scratchpad probe. It loads the AstroShowcase copy through Rfs.Checker, sets the text of
the file and promotes it, so the file is checked by declaration as an open file is. It then runs a job's reads as
`ReactiveService` makes them: the server's own private `ReactivePlan.plan` and `ReactivePlan.extract`, called by
reflection, each in a `ProjectGraph.ReadFile` of its own, which holds the file's check lock. Pass 1 pays the JIT; passes
2 to 4 each follow an appended comment line, so each reads a new result. Log: `setup-reads-and-env.txt`.

The largest Ranvier file available is PagesAstro.fs (1,729 lines, 149 units, 92 walked). In ms:

| Pass | First build of the kept CheckResults | Plan | Plan read held | Uses read | Walk p50 | Walk p95 | Slowest walk |
|---|---|---|---|---|---|---|---|
| 1 (JIT) | 26.25 | 18.04 | 44.58 | 4.87 | 0.61 | 8.88 | 66.04 |
| 2 | 11.87 | 1.55 | 13.42 | 3.70 | 0.52 | 6.82 | 14.75 |
| 3 | 8.20 | 1.19 | 9.40 | 1.29 | 0.52 | 4.87 | 24.42 |
| 4 | 8.11 | 1.19 | 9.30 | 4.58 | 0.54 | 6.91 | 13.89 |

- The walk columns are over all 149 units. Over the 92 units actually walked, p50 is 0.84 to 1.07 ms and p95 is 7.81 to
  10.10 ms (passes 2 to 4).
- On PagesAstro.fs after the JIT, the plan read holds the lock 9.3 to 13.4 ms. That is longer than the file's median
  and p95 declaration walk, and shorter than its slowest. Most of it is the first build of the kept CheckResults, 8.1 to
  11.9 ms. The FCS fork documents that build as done on first read, holding the file's check lock (from documentation:
  `FileResult.CheckResults`). Without it, the plan is 1.2 to 1.6 ms.
- The uses read, 1.3 to 4.6 ms, is below the file's p95 walk in each pass.
- App.fs (1,393 lines): plan read held 4.4 to 5.4 ms; uses 0.9 to 2.7 ms; walk p95 2.6 to 4.3 ms; slowest 14.7 to
  23.5 ms.
- Pages.fs (1,451 lines): plan read held 8.9 to 14.8 ms, longer than its slowest walk in passes 2 and 3 (7.5 and
  9.1 ms); uses 1.3 ms; walk p95 3.9 to 4.8 ms.

## 7. The join's Env size and memory

Measured here, same probe, over the fragments of all 20 AstroShowcase files, the largest Ranvier project available.

- **Fragments:** 491, from 19 files, with 5,214 events: 3,194 calls, 1,298 escapes, 364 binds, 143 lambda arguments,
  124 reads, 66 writes and 25 creates. There are 564 definitions, and no fragment is opaque.
- **Envs** (Join's private `Project`, after the fixpoints `Join.build` runs): 482 of the 564 functions have Envs, 1,135
  Envs in all. Per function the median is 2, the p95 4 and the maximum 5. 24 lambdas have run Envs, 73 in all, at most 5.
- **The join's working state** (Envs, parameters, definitions, binds and events) after the fixpoint is 715.4 KB
  (GC.GetTotalMemory delta).
- **`Join.build`:** 165.8 ms median of 5 runs after the JIT (max 203.7 ms; 212.2 ms with the JIT). It allocates
  201.05 MB per build. The fixpoint alone takes 158.5 ms.
- **The ReactiveGraph it keeps:** 20.1 KB, with 25 nodes, 61 writes and 12 reader edges.

## 8. Edit loop on AstroShowcase, option on and off (final fix wave)

Measured here, on 2026-11-28, same machine, with no other agent, build or test running beside the timed runs.

- **Client:** `rvloop`, a scratchpad console program on `Rfs.Lsp`'s `LspClient` (as `rvsmoke`), with `Rfs.Harness`'s
  `MetricsCollector` (EventPipe `GCAllocationTick`, so allocation is approximate) and the server process's CPU time.
  Its source, the driver script, the per-edit CSVs of every set below and the module and smoke logs are in
  `final-wave/`.
- **Workspace:** the scratchpad copy of AstroShowcase (sources byte-identical to the original, which was not touched).
  Edits stay in the client: nothing is saved, and App.fs on disk was compared equal after every run.
- **The loop:** App.fs open, then a warm-up (option on: the first Ranvier lens, then 8 s with no lens refresh; option
  off: 15 s), 5 unmeasured edits, then N measured edits. Each edit toggles a literal in `tick`'s body
  (`exp (-6.0 * dt)` to `-6.5` and back), inside the unit that writes `yaw`, `pitch` and `dist`, so that unit is walked
  again. Per edit: didChange to the first `publishDiagnostics` of that version (publish), then a hover on `yaw`
  (`yaw.Value <- toYaw`) sent as soon as it lands (hover), then a pause. Per run, over the measured edits: allocation,
  gen-2 GCs, peak working set and CPU time. Runs alternate on, off, on, off, on, off.

### With a job and a join after every edit (the branch before this change, 019e276)

40 edits per run, 200 ms pause. Times in ms.

| Run | Option | Publish p50 | Publish p95 | Hover p50 | Hover p95 | Allocated | Gen 2 | Peak WS | CPU |
|---|---|---|---|---|---|---|---|---|---|
| 1 | on | 99.8 | 113.1 | 32.5 | 43.4 | 14,671 MB | 2 | 708 MB | 14.9 s |
| 2 | off | 101.4 | 134.9 | 23.0 | 31.2 | 6,199 MB | 1 | 649 MB | 10.8 s |
| 3 | on | 98.2 | 112.5 | 31.9 | 42.5 | 14,668 MB | 2 | 711 MB | 13.5 s |
| 4 | off | 103.5 | 135.1 | 21.9 | 34.0 | 6,203 MB | 1 | 647 MB | 11.0 s |
| 5 | on | 103.4 | 123.2 | 35.0 | 49.1 | 14,670 MB | 2 | 714 MB | 14.7 s |
| 6 | off | 102.0 | 132.2 | 21.1 | 30.4 | 6,197 MB | 1 | 649 MB | 10.6 s |

- Spread between the off runs: publish p50 2.1, p95 2.9; hover p50 1.9, p95 3.6.
- Diagnostics are not delayed: every option-on publish p50 and p95 lies inside or below the off runs'.
- Hover is: p50 8.9 to 12.0 ms and p95 8.5 to 15.1 ms above the slowest off run, beyond the spread. The option adds
  about 212 MB of allocation per edit, the size of one `Join.build` (§7).

### Decision, and what was tried

The rule (the final-wave brief): when the option delays diagnostics or hover beyond the spread between the off runs,
coalesce the joins and measure again. Three shapes were measured, the same loop each time.

| Shape | Option-on hover p50 | Off hover p50 | Option-on publish p50 | Off publish p50 |
|---|---|---|---|---|
| A. The join waits until the queue has been empty 500 ms; offers do not end the wait (2 sessions) | 20.5-21.0 | 20.7-22.5 | 102.6-104.0 | 100.3-102.3 |
| B. As A, but an offer ends the wait and its job runs at once | 28.4-30.1 | 20.4-23.3 | 98.7-101.0 | 100.9-102.5 |
| C. Jobs and joins wait until no file has been offered for 500 ms, each offer restarting the wait | 19.5-20.5 | 20.3-21.8 | 99.4-102.2 | 99.9-102.4 |

- **A** takes the joins out of the loop and hover is back at the off level, but a job offered during the wait runs
  when the wait ends, into the next edit's check, which then waits for the job's read of App.fs: publish p50 is 0.3 to
  3.5 ms above the slowest off run of the same session.
- **B** shows what the per-edit job costs on its own: its reads of App.fs under the file's lock (the plan with the
  first build of the kept `CheckResults`, the symbol uses, the walk) right after the publish, where the hover meets
  them.
- **C** is what the branch does now (f33807c). 500 ms is chosen from this loop: an edit's job ended about 0.3 s
  before the next edit's job was offered (publish about 100 ms, hover about 20 ms, then the 200 ms pause), so a wait
  shorter than that would still run the analysis between the edits of a burst.

### Now (f33807c): jobs and joins once edits are quiet for 500 ms

40 edits per run, 200 ms pause:

| Run | Option | Publish p50 | Publish p95 | Hover p50 | Hover p95 | Allocated | Gen 2 | Peak WS | CPU |
|---|---|---|---|---|---|---|---|---|---|
| 1 | on | 100.6 | 107.9 | 19.5 | 26.6 | 6,185 MB | 0 | 696 MB | 9.3 s |
| 2 | off | 102.4 | 130.7 | 20.3 | 29.3 | 6,200 MB | 1 | 640 MB | 10.5 s |
| 3 | on | 102.2 | 113.5 | 19.9 | 27.6 | 6,185 MB | 1 | 709 MB | 8.5 s |
| 4 | off | 101.2 | 126.0 | 21.8 | 30.7 | 6,197 MB | 1 | 649 MB | 9.8 s |
| 5 | on | 99.4 | 123.7 | 20.5 | 29.3 | 6,399 MB | 2 | 705 MB | 9.2 s |
| 6 | off | 99.9 | 130.3 | 21.7 | 33.0 | 6,199 MB | 1 | 650 MB | 10.3 s |

20 edits per run, 1 s pause, so the analysis runs between the edits:

| Run | Option | Publish p50 | Publish p95 | Hover p50 | Hover p95 | Allocated | Gen 2 | Peak WS | CPU |
|---|---|---|---|---|---|---|---|---|---|
| 1 | on | 98.8 | 105.7 | 19.1 | 24.5 | 7,331 MB | 0 | 651 MB | 6.6 s |
| 2 | off | 99.7 | 109.6 | 19.2 | 22.2 | 3,093 MB | 0 | 631 MB | 4.4 s |
| 3 | on | 98.2 | 104.7 | 20.4 | 23.7 | 7,333 MB | 0 | 648 MB | 6.2 s |
| 4 | off | 99.8 | 106.8 | 19.5 | 23.3 | 3,093 MB | 0 | 582 MB | 4.1 s |
| 5 | on | 97.3 | 104.7 | 20.2 | 23.3 | 7,331 MB | 0 | 652 MB | 6.1 s |
| 6 | off | 101.9 | 110.9 | 19.9 | 24.1 | 3,093 MB | 0 | 646 MB | 4.3 s |

- 200 ms pause: no option-on publish or hover figure is above the slowest off run. The analysis does not run during
  the burst, so allocation is the off runs' (run 5's extra 0.2 GB is one pass of the analysis).
- 1 s pause: every edit is extracted and joined (212 MB more allocated per edit, about 0.1 s more CPU). Publish is not
  delayed; hover p50 is within 0.5 ms and p95 within 0.4 ms of the slowest off run, against off spreads of 0.7 and
  1.9 ms.
- The cost is freshness. With `rvsmoke smoke` (the Task 11 client and edits, §4), didSave to `workspace/codeLens/refresh`
  took 835.8, 889.3, 727.7, 728.9, 728.1 and 744.3 ms, against 191.3 to 418.2 ms before (§4). The lenses and their
  texts are as §4 reports, and App.fs still gets no `Ranvier` diagnostic.
- One loop, one project, one machine: a larger Ranvier app, other edit rhythms, or requests sent later after an edit
  (when the analysis may be running) were not measured.

## 9. Still not measured

- The memory kept by fragments, and by the unit texts each file's entry keeps for reuse.
- The cost of interprocedural summaries, and of the join, on a Ranvier app larger than AstroShowcase.
- Semantic-token latency with the option on. No benchmark scenario requests semantic tokens; with the option off the
  only figure is one sample (`smoke-astroshowcase.txt`, and 179.3 ms in the final wave's module check, §5).
- Linux and macOS: every figure in this report is from Windows 11.