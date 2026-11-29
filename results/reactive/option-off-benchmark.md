# Option-off benchmark: the language server with `RanvierAnalysis` off, against origin/main

Every figure in this document is **measured here** (this machine: 24 logical cores, Windows 11). Nothing was measured on
any other machine. This document reports facts and their uncertainty. It does not make the shipping decision.

## Summary

With the analysis off (the default), across 2 workloads, 5 request types, the edit loop, cold start and memory:

- **One metric is detectably worse in B, and only on W1: `codeLens/resolve` of the first 10 lenses, +6.3 ms on a 31.1 ms
  median (+20.4%, 95% CI +2.1 to +6.9 ms) in the 6 planned processes.** An unplanned replication of 6 more W1 processes
  per side measured the same thing (+5.9 ms, +18.9%, CI +2.5 to +6.6 ms), and the 12 pooled give +6.1 ms (+19.7%, CI
  +5.2 to +6.5 ms). On W2 the same metric was not detectably different (-1.1 ms, -1.5%, CI -6.1 to +2.8 ms); that CI would contain a
  6 ms step, so W2 neither shows nor excludes it.
- **A later isolation run on W1 did not reproduce that step at a detectable size.** It used 10 processes for each of three
  sides: A, A2 (A plus only the Ranvier 0.2.1 to 0.2.4 bump) and B. B - A was +2.95 ms (+10.6%, CI -1.46 to +6.40 ms),
  A2 - A +1.09 ms and B - A2 +1.86 ms, none detectable. The cause is not established. The slow-mode counts (A 0, A2 1, B 5
  of 10) lean toward the branch's own code rather than the runtime bump, but 10 processes per side cannot support that
  (see "Isolating the codeLens/resolve step").
- **Every other S1, S2, S3 and S4 metric on both workloads has a 95% CI that includes 0** (the only other CIs that
  exclude 0 are listed under "Other detectable differences" and are tiny or incidental).
- **Rfs.Reactive.dll is not loaded** in B with the option off (65 modules on W1, 67 on W2, the module lists of A and B
  identical).
- **Size on disk grows**: the output folder +1.35 MB (+4.1%), the `dotnet pack` of the tool package +0.68 MB (+4.9%). The
  larger part is the Ranvier runtime 0.2.1 to 0.2.4 (`Ranvier.dll` 0.70 MB to 1.69 MB), the smaller `Rfs.Reactive.dll` + `.xml` (0.57 MB).

## What was compared

- **A, the baseline:** `origin/main` at **e08da77**. Local `main` is stale (3b7f149) and was not used.
- **B, the candidate:** branch `worktree-feat+ranvier-reactive-graph` at **9846ced**, with `RanvierAnalysis` off. No
  `RanvierAnalysis` setting was passed to B.
- **Why e08da77:** it is the merge base of `origin/main` and the branch, so all 72 commits after it are the Ranvier work.
- **What B changes on paths every user runs** (from `git diff e08da77..9846ced -- src`), and the scenario that exercises
  each: the server's own Ranvier runtime 0.2.1 to 0.2.4 (every scenario: it is the publish pipeline); the `ranvier` signal
  read in every publish computation (S1 first publish, S3); `WholeCheckHook` in each whole-check (S1 load, S3); the codeLens
  handler's per-request empty `HashSet<int>` and the inlayHint field read (S2); small changes in `Config.fs`,
  `Documents.fs`, `Client.fs`, `Rfs.Lsp/LspClient.fs` and the project files (S1, S5, S6).

## The builds

Two detached worktrees under `<scratchpad>\bench\` (`A` at e08da77, `B` at 9846ced), nothing edited in either. Each built
with the same command:

    dotnet build RanvierFSharp.slnx -c Release "-p:FickleFcsDir=<fickle-fsharp>\artifacts\bin\FSharp.Compiler.Service\Release\net10.0\" -nologo

- A: 0 errors, 3 warnings. B: 0 errors, 3 warnings. The two sets are the same (FS0066 and FS3511 in `Rfs.Server.Tests`).
- **Server benchmarked:** the host users run, `src\Ranvier.AutoComplete\bin\Release\net10.0\ranvierautocomplete.exe`
  (the `Ranvier.AutoComplete` dotnet tool, command `ranvierautocomplete`), the same host in A and in B.
- Both servers were started with the working directory set to the workload folder and `AutomaticWorkspaceInit: true` as the
  only initialization option.
- `dotnet pack` of `Ranvier.AutoComplete` (for S6) rebuilt that project once in each tree after the measurements of the first 6
  processes had been taken; its outputs are the same assemblies. The 6 replication processes of W1 ran after that pack.

## The client

One benchmark client, `rvbench`, built once (F#, on the `Rfs.Lsp` `LspClient` of B) in `<scratchpad>\bench\client\`, and pointed
at either server by its executable path. Source: `<scratchpad>\bench\client\Program.fs`. Orchestrator:
`<scratchpad>\bench\run-bench.ps1`. Analysis (numpy bootstrap): `<scratchpad>\bench\analyze.py`.

- **Timing:** `LspClient` stamps each frame with `Stopwatch` ticks when the frame is fully read; a request's latency is
  send to the response's receive stamp. An edit's latency is the stamp before `didChange` to the stamp of the first
  `publishDiagnostics` of that file carrying that document version.
- **Memory and CPU:** working set and private bytes of the server process from the OS, after `Process.Refresh`.
- **GC heap, allocation and GC counts:** EventPipe `System.Runtime` counters at a 1 s interval, read in the client with
  `Microsoft.Diagnostics.NETCore.Client` and `TraceEvent` (`dotnet-counters` is not installed). `gc-heap-size` is the last
  tick before the reading; `alloc-rate` ticks are summed (they are per-interval byte counts); `gen-N-gc-count` ticks are
  summed (they are per-interval counts). The counter session starts after the `initialize` response (about 0.4 s into
  the process), so the S1 allocation and GC counts exclude that first 0.4 s. The S2+S3 window opens on a counter tick and
  closes on the first tick after the last edit, so its edges are within +/-1 s.
- **Other-process CPU sampler:** once a second, in the client, the CPU time of every process that is neither the client nor
  its descendant (the server and what it spawns are descendants), through `GetProcessTimes`.
- **Fixed positions:** for each workload the client derives, from the opened file's text alone (so both sides get the
  same ones): 10 hover positions (the identifier of 10 evenly spaced `let` lines), one completion position (just after the
  `.` of the median `List.`/`Array.`/`Seq.`/`String.`/`Map.`/`Option.` use), and one edit site.
- **Edit site:** one character inside a function body: the multi-digit integer literal of the median candidate line, to
  which `0` is appended (odd versions) and from which it is removed (even versions), so each version type-checks and the 60
  edits end on the original text. W1: `vb <- vb * 10 + ...` (`10` to `100`). W2: `for i in 0 .. max 1 (n / 32) .. n - 1 do`
  (`32` to `320`). Every published version of every process had 0 error diagnostics. Nothing is written to disk by the client.

## The workloads (copies only)

- **W1, a project with no Ranvier: BAREWire (the .NET build), 29 compiled F# files, 5,997 non-blank lines, only FSharp.Core.**
  Chosen because it is a real, medium, plain F# library with no package dependency beyond FSharp.Core, so it restores and
  loads identically under both servers; this repository's own libraries need the local FCS build. It was copied from a
  vendored source tree on disk without its `bin`/`obj` and without the Fable and Fidelity project variants, then restored
  (`dotnet restore`). The opened file is its largest compiled file, `Platform/Description.fs` (608 non-blank lines, 32 KB).
- **W2, a Ranvier app with the option off: AstroShowcase, 20 files, 9,430 non-blank lines, Ranvier.View 0.2.0.** A copy of
  the earlier measurement copy, with its `verification/` and `scratch/` folders removed (they hold three more `.fsproj`
  files the server tried to load, and failed on) and re-restored in the new location. The opened file is its largest,
  `PagesAstro.fs` (1,475 non-blank lines, 89 KB). The analysis is off, so the Ranvier use of the app is not analysed.
- **Project spec cache:** the server caches a project spec at `obj/rfs-spec.v7.json`, with the same name in A and B. A first
  unrecorded run created it for each workload, and a priming run of each side per workload preceded the measured runs, so
  every measured process read a warm cache. What those timings include is a warm spec cache, not a cold project evaluation.

## Method

- **36 server processes were measured: 6 per side per workload as planned (24), plus 12 unplanned W1 processes (below), interleaved A, B, A, B, ...**
  (W1 first, then W2), the same client binary and workload copy, the same scenario order in every process. After the 6
  planned W1 processes and the 6 planned W2 processes, **6 more W1 processes per side were run** (processes 6 to 11,
  interleaved the same way) because W1's one detectable result was a surprise. They are reported separately and pooled, not folded
  into the planned tables. W2 has 6 per side only.
- **Per process:** S1 (process start to `initialize` response; to the first `publishDiagnostics` of the opened file; the workspace
  load finishing; then quiet = no server notification for 5 s once the workspace load has finished; working set, private bytes,
  GC heap), S2 (20 warm-up and 100 timed requests each of `codeLens`, `codeLens/resolve` of the first 10 lenses (a sample is
  the sum of the 10 resolves), `inlayHint` of the whole file, `hover` rotating over the 10 positions, `semanticTokens/full`,
  `completion`), S3 (60 `didChange` edits, each waiting for its version's publish), S4 (after a quiet period: working set,
  private bytes, GC heap, process CPU seconds, and the counters over S2+S3), S5 (a Mini dump after S3 of process 0 of each side and
  workload, `dotnet-dump analyze -c clrmodules`).
- **Statistics:** per process, the median of each S2/S3 metric; across the processes of a side, the median of those medians;
  B - A is the difference of the two medians; **the 95% CI is a bootstrap over processes (each side resampled with
  replacement, 10,000 draws, percentile interval)**, absolute and relative to A. "Detectable" means the CI excludes 0. The pooled p95 is
  the 95th percentile of every sample of a side. With 6 processes per side a bootstrap CI is only as good as the 6
  values it resamples: treat it as an indication, not as a precise bound.
- **Noise control:** the heavy-test lock file was created with the content `benchmark` before measuring (after waiting for other
  sessions' locks to clear) and deleted at the end of each measuring block. **No run was discarded.** The
  discard rule as written (other processes averaging more than 1 core) could not apply as written: this machine's always-on
  background applications (a desktop shell, a sync agent, the editor hosting this session, an `rfs` daemon of another
  session) alone averaged 3.2 to 4.0 cores over every run (the all-process row, `NOISE other_cores_mean`). The sampler therefore applied the
  rule to the processes that stand for other sessions' builds and tests (`dotnet`, `msbuild`, `testhost`, `vbcscompiler`,
  `fsc`, `csc`, `rfs`, `ranvierautocomplete`, `git`, `node`, `cargo`, `rustc`, `link`, `cl`, `python`, `pwsh`, `powershell`); over
  all 36 runs it averaged at most 0.10 cores (the `NOISE other_build_cores_mean` rows). Both are in the tables.

## Results

Units are per row. "n (A/B)" is the number of server processes. "A p95 / B p95" is the pooled p95 of all samples.
Rows of S1 that are single values per process have no pooled p95.

### Planned processes (6 per side per workload)

**W1**

| Scenario | Metric | n (A/B) | A median | B median | B - A | B - A, relative | 95% CI of B - A | 95% CI relative | detectable | A p95 (pooled) | B p95 (pooled) |
|---|---|---|---|---|---|---|---|---|---|---|---|
| S1 | cpu_seconds | 6/6 | 4.55 s | 4.67 s | 0.12 s | +2.6% | [-0.47, 0.46] s | [-9.5%, +10.2%] | no |  |  |
| S1 | final_diagnostic_count | 6/6 | 0 n | 0 n | 0 n | n/a | [0, 0] n | n/a | no |  |  |
| S1 | final_error_count | 6/6 | 0 n | 0 n | 0 n | n/a | [0, 0] n | n/a | no |  |  |
| S1 | first_publish_diagnostic_count | 6/6 | 0 n | 0 n | 0 n | n/a | [0, 0] n | n/a | no |  |  |
| S1 | first_publish_from_didOpen_ms | 6/6 | 21.95 ms | 22.67 ms | 0.72 ms | +3.3% | [-0.51, 1.49] ms | [-2.2%, +7.0%] | no |  |  |
| S1 | first_publish_from_process_start_ms | 6/6 | 479.4 ms | 463.1 ms | -16.32 ms | -3.4% | [-36.70, 13.51] ms | [-7.4%, +3.0%] | no |  |  |
| S1 | init_request_latency_ms | 6/6 | 414.9 ms | 397.5 ms | -17.39 ms | -4.2% | [-36.22, 14.50] ms | [-8.6%, +3.8%] | no |  |  |
| S1 | init_response_from_process_start_ms | 6/6 | 441.8 ms | 424.2 ms | -17.67 ms | -4.0% | [-35.56, 12.81] ms | [-7.8%, +3.1%] | no |  |  |
| S1 | last_publish_from_didOpen_ms | 6/6 | 1923.3 ms | 1957.6 ms | 34.37 ms | +1.8% | [-33.88, 60.60] ms | [-1.7%, +3.2%] | no |  |  |
| S1 | lens_count | 6/6 | 156 n | 156 n | 0 n | +0.0% | [0, 0] n | [+0.0%, +0.0%] | no |  |  |
| S1 | private_bytes_mb | 6/6 | 115.1 MB | 115.1 MB | 0.01 MB | +0.0% | [-1.73, 1.45] MB | [-1.5%, +1.3%] | no |  |  |
| S1 | publishes_before_quiet | 6/6 | 3 n | 3 n | 0 n | +0.0% | [0, 0] n | [+0.0%, +0.0%] | no |  |  |
| S1 | quiet_from_process_start_ms | 6/6 | 7635.5 ms | 7637.2 ms | 1.72 ms | +0.0% | [-100.2, 105.7] ms | [-1.3%, +1.4%] | no |  |  |
| S1 | thread_count | 6/6 | 41 n | 41 n | 0 n | +0.0% | [0, 0] n | [+0.0%, +0.0%] | no |  |  |
| S1 | working_set_mb | 6/6 | 203.9 MB | 204.8 MB | 0.89 MB | +0.4% | [-3.00, 4.53] MB | [-1.4%, +2.2%] | no |  |  |
| S1 | workspace_loaded_from_process_start_ms | 6/6 | 2452.1 ms | 2457.9 ms | 5.83 ms | +0.2% | [-47.80, 46.49] ms | [-1.9%, +1.9%] | no |  |  |
| S2 | codeLens | 6/6 | 7.61 ms | 7.78 ms | 0.17 ms | +2.3% | [-0.01, 0.42] ms | [-0.2%, +5.6%] | no | 9.79 | 10.12 |
| S2 | codeLensResolve10 | 6/6 | 31.09 ms | 37.42 ms | 6.33 ms | +20.4% | [2.14, 6.94] ms | [+6.4%, +22.7%] | **yes** | 92.82 | 102.9 |
| S2 | completion | 6/6 | 2.21 ms | 2.20 ms | -0.01 ms | -0.4% | [-0.13, 0.21] ms | [-5.8%, +10.7%] | no | 3.49 | 3.57 |
| S2 | hover | 6/6 | 7.14 ms | 6.94 ms | -0.20 ms | -2.9% | [-0.66, 0.53] ms | [-9.0%, +7.7%] | no | 11.03 | 10.93 |
| S2 | inlayHint | 6/6 | 14.67 ms | 14.26 ms | -0.41 ms | -2.8% | [-1.38, 0.68] ms | [-8.9%, +4.7%] | no | 18.19 | 18.66 |
| S2 | semanticTokens | 6/6 | 3.27 ms | 3.25 ms | -0.02 ms | -0.5% | [-0.24, 0.11] ms | [-7.2%, +3.4%] | no | 26.54 | 26.60 |
| S3 | edit_to_publish | 6/6 | 51.88 ms | 51.80 ms | -0.08 ms | -0.1% | [-4.32, 3.77] ms | [-8.3%, +7.7%] | no | 81.57 | 84.32 |
| S4 | alloc_mb_S1_(from_session_start) | 6/6 | 575.9 MB | 576.4 MB | 0.46 MB | +0.1% | [0.27, 0.61] MB | [+0.0%, +0.1%] | **yes** |  |  |
| S4 | alloc_mb_S2 | 6/6 | 16951.4 MB | 16864.9 MB | -86.46 MB | -0.5% | [-193.3, 87.28] MB | [-1.1%, +0.5%] | no |  |  |
| S4 | alloc_mb_S2+S3 | 6/6 | 19849.3 MB | 19996.0 MB | 146.6 MB | +0.7% | [-366.8, 732.8] MB | [-1.8%, +3.8%] | no |  |  |
| S4 | alloc_mb_S3 | 6/6 | 4110.8 MB | 4663.0 MB | 552.2 MB | +13.4% | [-109.1, 1400.2] MB | [-2.6%, +43.6%] | no |  |  |
| S4 | cpu_seconds_after_S3 | 6/6 | 27.59 s | 28.93 s | 1.34 s | +4.9% | [-0.29, 2.64] s | [-1.0%, +9.6%] | no |  |  |
| S4 | gc_heap_mb_after_S3 | 6/6 | 89.83 MB | 95.06 MB | 5.23 MB | +5.8% | [-16.47, 14.62] MB | [-14.8%, +18.1%] | no |  |  |
| S4 | gc_heap_mb_at_S1_quiet | 6/6 | 65.85 MB | 66.85 MB | 1.00 MB | +1.5% | [-1.49, 2.40] MB | [-2.2%, +3.6%] | no |  |  |
| S4 | gen0_gcs_S1_(from_session_start) | 6/6 | 39 n | 39 n | 0 n | +0.0% | [0, 0] n | [+0.0%, +0.0%] | no |  |  |
| S4 | gen0_gcs_S2+S3 | 6/6 | 1248 n | 1258 n | 10 n | +0.8% | [-23, 46] n | [-1.8%, +3.8%] | no |  |  |
| S4 | gen1_gcs_S1_(from_session_start) | 6/6 | 13 n | 14 n | 1 n | +7.7% | [-0, 2] n | [-3.3%, +11.5%] | no |  |  |
| S4 | gen1_gcs_S2+S3 | 6/6 | 74 n | 76 n | 3 n | +4.1% | [-11, 9] n | [-12.6%, +12.6%] | no |  |  |
| S4 | gen2_gcs_S1_(from_session_start) | 6/6 | 4 n | 4 n | 0 n | +0.0% | [0, 0] n | [+0.0%, +0.0%] | no |  |  |
| S4 | gen2_gcs_S2+S3 | 6/6 | 5 n | 6 n | 1 n | +20.0% | [0, 1] n | [+9.1%, +20.0%] | **yes** |  |  |
| S4 | private_bytes_mb_after_S3 | 6/6 | 168.6 MB | 166.0 MB | -2.66 MB | -1.6% | [-8.76, 2.48] MB | [-5.1%, +1.5%] | no |  |  |
| S4 | thread_count_after_S3 | 6/6 | 40 n | 37 n | -2 n | -6.3% | [-3, -0] n | [-7.7%, -1.3%] | **yes** |  |  |
| S4 | working_set_mb_after_S3 | 6/6 | 283.7 MB | 281.7 MB | -2.09 MB | -0.7% | [-7.74, 3.85] MB | [-2.7%, +1.4%] | no |  |  |
| NOISE | other_build_cores_max_1s | 6/6 | 0.50 cores | 0.14 cores | -0.36 cores | -71.7% | [-0.66, 0.14] cores | [-89.1%, +65.8%] | no |  |  |
| NOISE | other_build_cores_mean | 6/6 | 0.03 cores | 0.01 cores | -0.02 cores | -58.4% | [-0.05, 0.03] cores | [-82.9%, +112.5%] | no |  |  |
| NOISE | other_cores_max_1s | 6/6 | 4.42 cores | 5.00 cores | 0.58 cores | +13.1% | [-0.43, 1.06] cores | [-8.0%, +23.8%] | no |  |  |
| NOISE | other_cores_mean | 6/6 | 3.57 cores | 3.60 cores | 0.03 cores | +0.7% | [-0.18, 0.26] cores | [-4.9%, +7.4%] | no |  |  |
| NOISE | other_samples | 6/6 | 28 n | 29 n | 1 n | +3.6% | [0, 2] n | [+1.8%, +5.5%] | **yes** |  |  |


**W2**

| Scenario | Metric | n (A/B) | A median | B median | B - A | B - A, relative | 95% CI of B - A | 95% CI relative | detectable | A p95 (pooled) | B p95 (pooled) |
|---|---|---|---|---|---|---|---|---|---|---|---|
| S1 | cpu_seconds | 6/6 | 15.99 s | 15.84 s | -0.16 s | -1.0% | [-0.49, 0.61] s | [-3.0%, +3.8%] | no |  |  |
| S1 | final_diagnostic_count | 6/6 | 2 n | 2 n | 0 n | +0.0% | [0, 0] n | [+0.0%, +0.0%] | no |  |  |
| S1 | final_error_count | 6/6 | 0 n | 0 n | 0 n | n/a | [0, 0] n | n/a | no |  |  |
| S1 | first_publish_diagnostic_count | 6/6 | 0 n | 0 n | 0 n | n/a | [0, 0] n | n/a | no |  |  |
| S1 | first_publish_from_didOpen_ms | 6/6 | 35.17 ms | 35.73 ms | 0.56 ms | +1.6% | [-0.26, 3.65] ms | [-0.7%, +10.4%] | no |  |  |
| S1 | first_publish_from_process_start_ms | 6/6 | 472.6 ms | 470.9 ms | -1.71 ms | -0.4% | [-21.52, 47.76] ms | [-4.5%, +10.2%] | no |  |  |
| S1 | init_request_latency_ms | 6/6 | 393.4 ms | 392.5 ms | -0.86 ms | -0.2% | [-21.57, 42.62] ms | [-5.3%, +10.8%] | no |  |  |
| S1 | init_response_from_process_start_ms | 6/6 | 421.3 ms | 419.5 ms | -1.82 ms | -0.4% | [-21.32, 41.31] ms | [-5.0%, +9.8%] | no |  |  |
| S1 | last_publish_from_didOpen_ms | 6/6 | 5970.1 ms | 5976.1 ms | 6.02 ms | +0.1% | [-124.7, 136.1] ms | [-2.1%, +2.3%] | no |  |  |
| S1 | lens_count | 6/6 | 248 n | 248 n | 0 n | +0.0% | [0, 0] n | [+0.0%, +0.0%] | no |  |  |
| S1 | private_bytes_mb | 6/6 | 397.8 MB | 389.3 MB | -8.51 MB | -2.1% | [-16.80, 11.49] MB | [-4.2%, +3.0%] | no |  |  |
| S1 | publishes_before_quiet | 6/6 | 3 n | 3 n | 0 n | +0.0% | [0, 0] n | [+0.0%, +0.0%] | no |  |  |
| S1 | quiet_from_process_start_ms | 6/6 | 11673.8 ms | 11719.1 ms | 45.31 ms | +0.4% | [-125.5, 165.3] ms | [-1.1%, +1.4%] | no |  |  |
| S1 | thread_count | 6/6 | 41 n | 41 n | 0 n | +0.0% | [0, 0] n | [+0.0%, +0.0%] | no |  |  |
| S1 | working_set_mb | 6/6 | 499.5 MB | 491.7 MB | -7.80 MB | -1.6% | [-15.84, 11.56] MB | [-3.2%, +2.4%] | no |  |  |
| S1 | workspace_loaded_from_process_start_ms | 6/6 | 6484.1 ms | 6528.4 ms | 44.32 ms | +0.7% | [-94.44, 131.0] ms | [-1.4%, +2.0%] | no |  |  |
| S2 | codeLens | 6/6 | 3.82 ms | 3.56 ms | -0.27 ms | -7.0% | [-1.34, 0.34] ms | [-27.6%, +9.3%] | no | 10.41 | 10.55 |
| S2 | codeLensResolve10 | 6/6 | 73.48 ms | 72.40 ms | -1.08 ms | -1.5% | [-6.06, 2.77] ms | [-7.7%, +3.9%] | no | 83.69 | 82.14 |
| S2 | completion | 6/6 | 4.26 ms | 4.22 ms | -0.03 ms | -0.8% | [-0.50, 0.26] ms | [-11.4%, +6.3%] | no | 6.61 | 6.18 |
| S2 | hover | 6/6 | 25.66 ms | 25.32 ms | -0.35 ms | -1.3% | [-1.07, 0.71] ms | [-4.2%, +2.9%] | no | 40.24 | 38.90 |
| S2 | inlayHint | 6/6 | 294.1 ms | 293.8 ms | -0.24 ms | -0.1% | [-5.11, 5.02] ms | [-1.7%, +1.7%] | no | 316.0 | 319.4 |
| S2 | semanticTokens | 6/6 | 24.76 ms | 25.29 ms | 0.53 ms | +2.1% | [-3.54, 5.45] ms | [-13.4%, +23.5%] | no | 75.72 | 75.52 |
| S3 | edit_to_publish | 6/6 | 102.9 ms | 102.5 ms | -0.33 ms | -0.3% | [-2.58, 2.14] ms | [-2.5%, +2.1%] | no | 129.0 | 129.2 |
| S4 | alloc_mb_S1_(from_session_start) | 6/6 | 2535.1 MB | 2538.5 MB | 3.42 MB | +0.1% | [-3.68, 7.57] MB | [-0.1%, +0.3%] | no |  |  |
| S4 | alloc_mb_S2 | 6/6 | 60411.2 MB | 60427.3 MB | 16.18 MB | +0.0% | [-133.7, 189.8] MB | [-0.2%, +0.3%] | no |  |  |
| S4 | alloc_mb_S2+S3 | 6/6 | 66298.2 MB | 66380.5 MB | 82.34 MB | +0.1% | [-404.0, 393.4] MB | [-0.6%, +0.6%] | no |  |  |
| S4 | alloc_mb_S3 | 6/6 | 6205.9 MB | 6273.1 MB | 67.19 MB | +1.1% | [-254.0, 292.2] MB | [-4.1%, +4.7%] | no |  |  |
| S4 | cpu_seconds_after_S3 | 6/6 | 91.17 s | 91.59 s | 0.41 s | +0.5% | [-0.75, 1.35] s | [-0.8%, +1.5%] | no |  |  |
| S4 | gc_heap_mb_after_S3 | 6/6 | 418.0 MB | 376.7 MB | -41.26 MB | -9.9% | [-116.6, 60.42] MB | [-24.2%, +14.6%] | no |  |  |
| S4 | gc_heap_mb_at_S1_quiet | 6/6 | 330.5 MB | 327.1 MB | -3.37 MB | -1.0% | [-16.39, 16.57] MB | [-4.8%, +5.2%] | no |  |  |
| S4 | gen0_gcs_S1_(from_session_start) | 6/6 | 159 n | 159 n | 0 n | +0.0% | [-2, 1] n | [-1.3%, +0.6%] | no |  |  |
| S4 | gen0_gcs_S2+S3 | 6/6 | 4143 n | 4148 n | 4 n | +0.1% | [-26, 24] n | [-0.6%, +0.6%] | no |  |  |
| S4 | gen1_gcs_S1_(from_session_start) | 6/6 | 56 n | 56 n | 0 n | +0.9% | [-2, 4] n | [-3.5%, +6.4%] | no |  |  |
| S4 | gen1_gcs_S2+S3 | 6/6 | 368 n | 374 n | 6 n | +1.6% | [-43, 64] n | [-11.2%, +18.1%] | no |  |  |
| S4 | gen2_gcs_S1_(from_session_start) | 6/6 | 8 n | 8 n | 0 n | +0.0% | [-2, 2] n | [-25.0%, +33.3%] | no |  |  |
| S4 | gen2_gcs_S2+S3 | 6/6 | 6 n | 6 n | 0 n | +0.0% | [0, 0] n | [+0.0%, +9.1%] | no |  |  |
| S4 | private_bytes_mb_after_S3 | 6/6 | 600.8 MB | 598.5 MB | -2.34 MB | -0.4% | [-32.75, 12.78] MB | [-5.5%, +2.1%] | no |  |  |
| S4 | thread_count_after_S3 | 6/6 | 34 n | 33 n | -0 n | -1.5% | [-1, 0] n | [-2.9%, +0.0%] | no |  |  |
| S4 | working_set_mb_after_S3 | 6/6 | 725.3 MB | 723.4 MB | -1.88 MB | -0.3% | [-33.12, 12.49] MB | [-4.6%, +1.7%] | no |  |  |
| NOISE | other_build_cores_max_1s | 6/6 | 0.12 cores | 0.08 cores | -0.04 cores | -31.3% | [-0.09, 0.03] cores | [-52.3%, +40.0%] | no |  |  |
| NOISE | other_build_cores_mean | 6/6 | 0.01 cores | 0.01 cores | 0.00 cores | +12.3% | [-0.00, 0.00] cores | [-36.1%, +49.0%] | no |  |  |
| NOISE | other_cores_max_1s | 6/6 | 4.45 cores | 4.64 cores | 0.19 cores | +4.2% | [-0.20, 0.79] cores | [-4.2%, +17.7%] | no |  |  |
| NOISE | other_cores_mean | 6/6 | 3.34 cores | 3.32 cores | -0.02 cores | -0.5% | [-0.14, 0.14] cores | [-4.2%, +4.2%] | no |  |  |
| NOISE | other_samples | 6/6 | 80 n | 80 n | 0 n | +0.0% | [-0, 1] n | [-0.6%, +1.3%] | no |  |  |

### W1 replication (processes 6 to 11, 6 per side, unplanned) and the 12 pooled

The 6 replication processes alone, W1:

**W1**

| Scenario | Metric | n (A/B) | A median | B median | B - A | B - A, relative | 95% CI of B - A | 95% CI relative | detectable | A p95 (pooled) | B p95 (pooled) |
|---|---|---|---|---|---|---|---|---|---|---|---|
| S1 | cpu_seconds | 6/6 | 4.48 s | 4.51 s | 0.02 s | +0.5% | [-0.33, 0.20] s | [-7.0%, +4.6%] | no |  |  |
| S1 | final_diagnostic_count | 6/6 | 0 n | 0 n | 0 n | n/a | [0, 0] n | n/a | no |  |  |
| S1 | final_error_count | 6/6 | 0 n | 0 n | 0 n | n/a | [0, 0] n | n/a | no |  |  |
| S1 | first_publish_diagnostic_count | 6/6 | 0 n | 0 n | 0 n | n/a | [0, 0] n | n/a | no |  |  |
| S1 | first_publish_from_didOpen_ms | 6/6 | 21.20 ms | 22.06 ms | 0.86 ms | +4.1% | [-0.26, 2.64] ms | [-1.2%, +13.0%] | no |  |  |
| S1 | first_publish_from_process_start_ms | 6/6 | 454.3 ms | 471.0 ms | 16.72 ms | +3.7% | [-14.11, 45.56] ms | [-3.1%, +10.0%] | no |  |  |
| S1 | init_request_latency_ms | 6/6 | 387.5 ms | 407.1 ms | 19.62 ms | +5.1% | [-12.71, 44.89] ms | [-3.2%, +11.6%] | no |  |  |
| S1 | init_response_from_process_start_ms | 6/6 | 413.9 ms | 433.8 ms | 19.87 ms | +4.8% | [-11.34, 47.19] ms | [-2.6%, +11.4%] | no |  |  |
| S1 | last_publish_from_didOpen_ms | 6/6 | 1913.6 ms | 1901.3 ms | -12.27 ms | -0.6% | [-43.60, 24.27] ms | [-2.3%, +1.3%] | no |  |  |
| S1 | lens_count | 6/6 | 156 n | 156 n | 0 n | +0.0% | [0, 0] n | [+0.0%, +0.0%] | no |  |  |
| S1 | private_bytes_mb | 6/6 | 115.5 MB | 115.2 MB | -0.30 MB | -0.3% | [-1.08, 0.79] MB | [-0.9%, +0.7%] | no |  |  |
| S1 | publishes_before_quiet | 6/6 | 3 n | 3 n | 0 n | +0.0% | [0, 0] n | [+0.0%, +0.0%] | no |  |  |
| S1 | quiet_from_process_start_ms | 6/6 | 7571.1 ms | 7577.2 ms | 6.04 ms | +0.1% | [-97.61, 98.89] ms | [-1.3%, +1.3%] | no |  |  |
| S1 | thread_count | 6/6 | 41 n | 41 n | 0 n | +0.0% | [0, 0] n | [+0.0%, +0.0%] | no |  |  |
| S1 | working_set_mb | 6/6 | 204.0 MB | 204.7 MB | 0.67 MB | +0.3% | [0.23, 1.22] MB | [+0.1%, +0.6%] | **yes** |  |  |
| S1 | workspace_loaded_from_process_start_ms | 6/6 | 2416.2 ms | 2404.1 ms | -12.15 ms | -0.5% | [-47.91, 51.06] ms | [-2.0%, +2.1%] | no |  |  |
| S2 | codeLens | 6/6 | 7.77 ms | 7.77 ms | -0.01 ms | -0.1% | [-0.45, 0.39] ms | [-5.6%, +5.2%] | no | 9.83 | 9.82 |
| S2 | codeLensResolve10 | 6/6 | 31.33 ms | 37.26 ms | 5.93 ms | +18.9% | [2.49, 6.60] ms | [+7.9%, +21.6%] | **yes** | 88.07 | 96.35 |
| S2 | completion | 6/6 | 2.13 ms | 2.05 ms | -0.08 ms | -3.9% | [-0.26, 0.09] ms | [-12.1%, +4.3%] | no | 3.30 | 3.34 |
| S2 | hover | 6/6 | 6.66 ms | 6.67 ms | 0.00 ms | +0.1% | [-0.63, 0.76] ms | [-8.8%, +11.9%] | no | 10.32 | 10.68 |
| S2 | inlayHint | 6/6 | 14.45 ms | 13.94 ms | -0.51 ms | -3.6% | [-1.50, 0.66] ms | [-10.3%, +4.7%] | no | 18.11 | 17.94 |
| S2 | semanticTokens | 6/6 | 3.18 ms | 3.34 ms | 0.16 ms | +5.2% | [-0.06, 0.28] ms | [-1.7%, +8.9%] | no | 25.87 | 26.93 |
| S3 | edit_to_publish | 6/6 | 51.48 ms | 50.65 ms | -0.84 ms | -1.6% | [-2.24, 1.28] ms | [-4.3%, +2.6%] | no | 81.89 | 80.52 |
| S4 | alloc_mb_S1_(from_session_start) | 6/6 | 575.9 MB | 576.3 MB | 0.44 MB | +0.1% | [0.21, 0.81] MB | [+0.0%, +0.1%] | **yes** |  |  |
| S4 | alloc_mb_S2 | 6/6 | 17028.8 MB | 17056.8 MB | 28.00 MB | +0.2% | [-75.85, 133.0] MB | [-0.4%, +0.8%] | no |  |  |
| S4 | alloc_mb_S2+S3 | 6/6 | 19805.1 MB | 19844.2 MB | 39.02 MB | +0.2% | [-555.6, 701.1] MB | [-2.8%, +3.6%] | no |  |  |
| S4 | alloc_mb_S3 | 6/6 | 3550.4 MB | 3281.6 MB | -268.8 MB | -7.6% | [-1616.2, 1003.2] MB | [-36.0%, +35.0%] | no |  |  |
| S4 | cpu_seconds_after_S3 | 6/6 | 27.74 s | 28.57 s | 0.83 s | +3.0% | [-0.18, 1.38] s | [-0.6%, +5.0%] | no |  |  |
| S4 | gc_heap_mb_after_S3 | 6/6 | 87.89 MB | 93.39 MB | 5.50 MB | +6.3% | [-12.44, 14.89] MB | [-11.9%, +18.3%] | no |  |  |
| S4 | gc_heap_mb_at_S1_quiet | 6/6 | 66.76 MB | 66.22 MB | -0.54 MB | -0.8% | [-1.48, 0.60] MB | [-2.2%, +0.9%] | no |  |  |
| S4 | gen0_gcs_S1_(from_session_start) | 6/6 | 39 n | 39 n | 0 n | +0.0% | [0, 0] n | [+0.0%, +0.0%] | no |  |  |
| S4 | gen0_gcs_S2+S3 | 6/6 | 1246 n | 1249 n | 2 n | +0.2% | [-36, 44] n | [-2.8%, +3.6%] | no |  |  |
| S4 | gen1_gcs_S1_(from_session_start) | 6/6 | 14 n | 13 n | -2 n | -10.3% | [-2, 0] n | [-13.3%, +0.0%] | no |  |  |
| S4 | gen1_gcs_S2+S3 | 6/6 | 77 n | 76 n | -1 n | -1.3% | [-10, 16] n | [-12.3%, +22.3%] | no |  |  |
| S4 | gen2_gcs_S1_(from_session_start) | 6/6 | 4 n | 4 n | 0 n | +0.0% | [0, 0] n | [+0.0%, +0.0%] | no |  |  |
| S4 | gen2_gcs_S2+S3 | 6/6 | 6 n | 6 n | 0 n | +0.0% | [-1, 1] n | [-16.7%, +20.0%] | no |  |  |
| S4 | private_bytes_mb_after_S3 | 6/6 | 169.8 MB | 168.5 MB | -1.29 MB | -0.8% | [-10.90, 3.46] MB | [-6.2%, +2.1%] | no |  |  |
| S4 | thread_count_after_S3 | 6/6 | 40 n | 40 n | 0 n | +0.0% | [-2, 1] n | [-3.8%, +2.6%] | no |  |  |
| S4 | working_set_mb_after_S3 | 6/6 | 285.0 MB | 284.1 MB | -0.92 MB | -0.3% | [-9.62, 4.64] MB | [-3.3%, +1.7%] | no |  |  |
| NOISE | other_build_cores_max_1s | 6/6 | 0.11 cores | 0.08 cores | -0.03 cores | -26.3% | [-0.40, 0.26] cores | [-83.4%, +231.9%] | no |  |  |
| NOISE | other_build_cores_mean | 6/6 | 0.01 cores | 0.01 cores | -0.00 cores | -10.6% | [-0.01, 0.01] cores | [-61.7%, +83.0%] | no |  |  |
| NOISE | other_cores_max_1s | 6/6 | 4.29 cores | 4.26 cores | -0.02 cores | -0.5% | [-0.46, 0.41] cores | [-9.7%, +9.5%] | no |  |  |
| NOISE | other_cores_mean | 6/6 | 3.28 cores | 3.28 cores | -0.00 cores | -0.0% | [-0.07, 0.08] cores | [-2.2%, +2.4%] | no |  |  |
| NOISE | other_samples | 6/6 | 28 n | 28 n | 0 n | +0.0% | [-0, 1] n | [-1.8%, +3.7%] | no |  |  |

The 12 processes pooled, W1 only (the W2 block of the pooled file equals the planned W2 table and is not repeated):

**W1**

| Scenario | Metric | n (A/B) | A median | B median | B - A | B - A, relative | 95% CI of B - A | 95% CI relative | detectable | A p95 (pooled) | B p95 (pooled) |
|---|---|---|---|---|---|---|---|---|---|---|---|
| S1 | cpu_seconds | 12/12 | 4.52 s | 4.54 s | 0.02 s | +0.5% | [-0.20, 0.22] s | [-4.4%, +4.9%] | no |  |  |
| S1 | final_diagnostic_count | 12/12 | 0 n | 0 n | 0 n | n/a | [0, 0] n | n/a | no |  |  |
| S1 | final_error_count | 12/12 | 0 n | 0 n | 0 n | n/a | [0, 0] n | n/a | no |  |  |
| S1 | first_publish_diagnostic_count | 12/12 | 0 n | 0 n | 0 n | n/a | [0, 0] n | n/a | no |  |  |
| S1 | first_publish_from_didOpen_ms | 12/12 | 21.76 ms | 22.55 ms | 0.79 ms | +3.6% | [-0.27, 1.82] ms | [-1.3%, +8.6%] | no |  |  |
| S1 | first_publish_from_process_start_ms | 12/12 | 461.8 ms | 467.8 ms | 6.04 ms | +1.3% | [-18.64, 19.35] ms | [-3.9%, +4.2%] | no |  |  |
| S1 | init_request_latency_ms | 12/12 | 391.0 ms | 401.9 ms | 10.86 ms | +2.8% | [-20.37, 21.55] ms | [-5.0%, +5.6%] | no |  |  |
| S1 | init_response_from_process_start_ms | 12/12 | 418.5 ms | 429.0 ms | 10.46 ms | +2.5% | [-19.41, 20.17] ms | [-4.4%, +4.9%] | no |  |  |
| S1 | last_publish_from_didOpen_ms | 12/12 | 1916.2 ms | 1919.5 ms | 3.31 ms | +0.2% | [-31.75, 41.47] ms | [-1.6%, +2.2%] | no |  |  |
| S1 | lens_count | 12/12 | 156 n | 156 n | 0 n | +0.0% | [0, 0] n | [+0.0%, +0.0%] | no |  |  |
| S1 | private_bytes_mb | 12/12 | 115.3 MB | 115.1 MB | -0.19 MB | -0.2% | [-0.84, 0.90] MB | [-0.7%, +0.8%] | no |  |  |
| S1 | publishes_before_quiet | 12/12 | 3 n | 3 n | 0 n | +0.0% | [0, 0] n | [+0.0%, +0.0%] | no |  |  |
| S1 | quiet_from_process_start_ms | 12/12 | 7598.4 ms | 7615.5 ms | 17.13 ms | +0.2% | [-87.82, 93.82] ms | [-1.1%, +1.2%] | no |  |  |
| S1 | thread_count | 12/12 | 41 n | 41 n | 0 n | +0.0% | [0, 0] n | [+0.0%, +0.0%] | no |  |  |
| S1 | working_set_mb | 12/12 | 204.0 MB | 204.7 MB | 0.75 MB | +0.4% | [0.45, 1.19] MB | [+0.2%, +0.6%] | **yes** |  |  |
| S1 | workspace_loaded_from_process_start_ms | 12/12 | 2431.7 ms | 2428.3 ms | -3.37 ms | -0.1% | [-36.69, 46.47] ms | [-1.5%, +1.9%] | no |  |  |
| S2 | codeLens | 12/12 | 7.62 ms | 7.78 ms | 0.16 ms | +2.1% | [-0.06, 0.31] ms | [-0.8%, +4.1%] | no | 9.82 | 10.01 |
| S2 | codeLensResolve10 | 12/12 | 31.19 ms | 37.33 ms | 6.14 ms | +19.7% | [5.16, 6.54] ms | [+16.4%, +21.2%] | **yes** | 90.07 | 100.9 |
| S2 | completion | 12/12 | 2.16 ms | 2.15 ms | -0.01 ms | -0.6% | [-0.14, 0.10] ms | [-6.6%, +4.6%] | no | 3.36 | 3.42 |
| S2 | hover | 12/12 | 6.95 ms | 6.80 ms | -0.16 ms | -2.3% | [-0.57, 0.47] ms | [-7.8%, +7.2%] | no | 10.69 | 10.86 |
| S2 | inlayHint | 12/12 | 14.45 ms | 14.21 ms | -0.25 ms | -1.7% | [-1.05, 0.32] ms | [-7.1%, +2.3%] | no | 18.15 | 18.12 |
| S2 | semanticTokens | 12/12 | 3.24 ms | 3.33 ms | 0.09 ms | +2.8% | [-0.09, 0.17] ms | [-2.8%, +5.4%] | no | 26.08 | 26.76 |
| S3 | edit_to_publish | 12/12 | 51.57 ms | 51.05 ms | -0.52 ms | -1.0% | [-2.18, 1.32] ms | [-4.2%, +2.6%] | no | 81.87 | 83.50 |
| S4 | alloc_mb_S1_(from_session_start) | 12/12 | 575.9 MB | 576.4 MB | 0.45 MB | +0.1% | [0.33, 0.61] MB | [+0.1%, +0.1%] | **yes** |  |  |
| S4 | alloc_mb_S2 | 12/12 | 16970.4 MB | 17017.8 MB | 47.44 MB | +0.3% | [-124.0, 114.4] MB | [-0.7%, +0.7%] | no |  |  |
| S4 | alloc_mb_S2+S3 | 12/12 | 19849.3 MB | 19967.2 MB | 117.9 MB | +0.6% | [-319.8, 644.7] MB | [-1.6%, +3.3%] | no |  |  |
| S4 | alloc_mb_S3 | 12/12 | 4110.8 MB | 4044.3 MB | -66.46 MB | -1.6% | [-829.2, 1314.1] MB | [-20.2%, +44.4%] | no |  |  |
| S4 | cpu_seconds_after_S3 | 12/12 | 27.67 s | 28.57 s | 0.90 s | +3.2% | [0.45, 1.62] s | [+1.6%, +5.9%] | **yes** |  |  |
| S4 | gc_heap_mb_after_S3 | 12/12 | 89.35 MB | 94.57 MB | 5.22 MB | +5.8% | [-2.83, 11.57] MB | [-2.9%, +13.7%] | no |  |  |
| S4 | gc_heap_mb_at_S1_quiet | 12/12 | 66.28 MB | 66.31 MB | 0.04 MB | +0.1% | [-1.18, 1.25] MB | [-1.7%, +1.9%] | no |  |  |
| S4 | gen0_gcs_S1_(from_session_start) | 12/12 | 39 n | 39 n | 0 n | +0.0% | [0, 0] n | [+0.0%, +0.0%] | no |  |  |
| S4 | gen0_gcs_S2+S3 | 12/12 | 1248 n | 1257 n | 8 n | +0.7% | [-20, 41] n | [-1.6%, +3.3%] | no |  |  |
| S4 | gen1_gcs_S1_(from_session_start) | 12/12 | 13 n | 13 n | 0 n | +0.0% | [-2, 1] n | [-13.3%, +7.7%] | no |  |  |
| S4 | gen1_gcs_S2+S3 | 12/12 | 74 n | 76 n | 2 n | +2.7% | [-6, 6] n | [-6.7%, +7.7%] | no |  |  |
| S4 | gen2_gcs_S1_(from_session_start) | 12/12 | 4 n | 4 n | 0 n | +0.0% | [0, 0] n | [+0.0%, +0.0%] | no |  |  |
| S4 | gen2_gcs_S2+S3 | 12/12 | 5 n | 6 n | 1 n | +20.0% | [0, 1] n | [+0.0%, +20.0%] | no |  |  |
| S4 | private_bytes_mb_after_S3 | 12/12 | 169.3 MB | 168.0 MB | -1.30 MB | -0.8% | [-7.47, 1.55] MB | [-4.3%, +0.9%] | no |  |  |
| S4 | thread_count_after_S3 | 12/12 | 40 n | 38 n | -2 n | -3.8% | [-3, 0] n | [-7.5%, +1.3%] | no |  |  |
| S4 | working_set_mb_after_S3 | 12/12 | 284.4 MB | 283.0 MB | -1.36 MB | -0.5% | [-6.39, 3.04] MB | [-2.2%, +1.1%] | no |  |  |
| NOISE | other_build_cores_max_1s | 12/12 | 0.27 cores | 0.09 cores | -0.18 cores | -67.1% | [-0.61, 0.07] cores | [-87.3%, +63.6%] | no |  |  |
| NOISE | other_build_cores_mean | 12/12 | 0.02 cores | 0.01 cores | -0.01 cores | -41.0% | [-0.02, 0.00] cores | [-70.5%, +34.3%] | no |  |  |
| NOISE | other_cores_max_1s | 12/12 | 4.37 cores | 4.58 cores | 0.21 cores | +4.9% | [-0.22, 0.70] cores | [-4.6%, +16.2%] | no |  |  |
| NOISE | other_cores_mean | 12/12 | 3.44 cores | 3.41 cores | -0.03 cores | -0.8% | [-0.22, 0.24] cores | [-6.3%, +7.2%] | no |  |  |
| NOISE | other_samples | 12/12 | 28 n | 28 n | 0 n | +1.8% | [0, 2] n | [+0.0%, +5.5%] | no |  |  |

### Other detectable differences, and what they are

- `S1 alloc_mb_S1` (W1, planned): +0.46 MB on 575.9 MB (+0.1%, CI +0.27 to +0.61): a real but tiny allocation difference.
- `S4 gen2_gcs_S2+S3` (W1, planned): 5 vs 6 gen2 collections: a count of whole numbers over a handful of collections; the 12-process pool is not flagged.
- `S4 thread_count_after_S3` (W1, planned): A 40, B 37 threads. A thread count after the load, not a latency; not in the pooled set.
- `NOISE other_samples`: the number of 1 s sampler samples (29 vs 28): the run lasted 1 s longer in B, a consequence of the run, not of the machine.
- `S1 working_set_mb` (W1, replication and 12 pooled): +0.67 to +0.75 MB on 204 MB (+0.3% to +0.4%).
- `S4 cpu_seconds_after_S3` (W1, 12 pooled): +0.90 s on 27.7 s (+3.2%, CI +0.45 to +1.62 s). It points the same way as the `codeLens/resolve` result and is
  not detectable in the 6 planned or the 6 replication processes taken alone.

### The `codeLens/resolve` result in detail

The sample is the time to resolve the first 10 lenses of the W1 file, in order, in one process. The per-process medians
(W1, 12 processes per side; ms):

- A: 31.2, 36.5, 30.5, 33.0, 30.6, 31.0, 31.2, 31.5, 30.2, 31.1, 31.7, 31.6
- B: 37.5, 37.9, 36.6, 37.6, 32.1, 37.7, 37.4, 37.3, 36.7, 37.6, 37.4, 31.0

The distribution is bimodal across processes: a process is either at about 31 ms or at about 37 ms (the minimum shifts from about 25 ms
to about 30 ms with it). 1 of 12 A processes is in the slower mode, and 10 of 12 B processes are. So the data say the slower mode is far more common
in B, not that every B process is slower. The cause is not established here. The `resolve` function itself reads nearly the
same in A and B; the difference may sit under it (the Ranvier runtime 0.2.4 that the reference counting runs on, or the
server's start-up work) and was not investigated. W2's `resolve` of the first 10 lenses is about 73 ms in both sides, and its CI is
-6.1 to +2.8 ms, so W2 neither shows nor excludes the same step.

## S5, modules loaded after S3

`dotnet-dump collect --type Mini`, then `clrmodules`, in process 0 of each side and workload, after the measurements:

| Workload | A modules | B modules | `Rfs.Reactive.dll` in B | Difference between the module lists |
|---|---|---|---|---|
| W1 | 65 | 65 | **absent** | none |
| W2 | 67 | 67 | **absent** | none |

(Raw listings: `<scratchpad>\bench\data\s5_*.clrmodules.txt`.) The server's output folder in B does contain `Rfs.Reactive.dll`; it
is copied beside the server and not loaded while the option is off.

## S6, size on disk

| | A | B | B - A |
|---|---|---|---|
| Server output folder (`Ranvier.AutoComplete\bin\Release\net10.0`, before `dotnet pack`) | 32.81 MB, 81 files | 34.16 MB, 82 files | +1.35 MB (+4.1%), +1 file |
| `dotnet pack` of `Ranvier.AutoComplete` (`.nupkg`, 0.1.4) | 13.96 MB, 88 entries | 14.65 MB, 89 entries | +0.68 MB (+4.9%), +1 entry |
| `Rfs.Reactive.dll` + `Rfs.Reactive.xml` | none | 474,624 B + 93,444 B = 568,068 B in all (0.54 MB) | |

Largest changes inside the package, uncompressed: `Ranvier.dll` 701,952 B to 1,686,016 B (+984,064 B), `Rfs.Reactive.dll` +474,624 B,
`Rfs.Server.dll` +94,720 B, `Rfs.Reactive.xml` +93,444 B, `Rfs.Server.xml` +16,920 B; `Fable.Core.dll` (256,512 B) is no longer in B's package.

## What went wrong, and what was done instead

- **The brief's discard threshold (more than 1 core of other processes) could not be applied to all processes.** The machine's
  always-on background applications use 3.2 to 4.0 cores by themselves in every run. The rule was applied to build and test
  tool processes (list under "Method"); no run exceeded 0.10 cores of those, so none was discarded. The all-process figure
  is reported for every workload (`NOISE other_cores_mean`: W1 A 3.57 / B 3.60 cores, W2 A 3.34 / B 3.32 cores). The other
  sessions of this machine were therefore not the only competing load, and the figures carry that background (the same on both sides, interleaved).
- **The first fixed-position edit site (a string literal) did not exist in W1**; the edit site is an integer literal in both workloads.
- **The first client versions failed and were rebuilt:** a P/Invoke keyword, then the EventPipe counter payload (the
  `TraceEvent` payload dictionary of `System.Runtime` counters is read from the event's JSON text), then W2's project load
  (it found three more `.fsproj` files under `verification/`, and a stale project spec cache copied from the old folder made the
  file belong to no project), then the quiet period (a 5 s silence during W2's project load looked like "quiet": the quiet
  period now starts only once the workspace load has finished). None of those runs is in the data.
- **The server publishes diagnostics for a newly opened file at once, empty (0 diagnostics, 20 to 41 ms), and nothing
  more on its own until requests or edits arrive on W2.** The brief's "first `publishDiagnostics`" is therefore that first
  empty publish. The row `last_publish_from_didOpen_ms` (the last publish before quiet) and `workspace_loaded_from_process_start_ms` are given as well.
- **The unplanned W1 replication** was added after the planned runs showed the `codeLens/resolve` difference. It was
  not part of the brief, and it is labelled everywhere.
- **No `dotnet-counters`:** EventPipe counters were read in the client instead (S4 above).
- **Wait for the lock:** other sessions held the lock file for about 1 h 45 min before it could be taken. Once taken, it was held continuously through the builds, the
  client's debugging runs and the first measuring block, and deleted as that block ended; the replication block took it again and deleted it.
- **Not measured:** the option on (outside this question), a cold project load (the spec cache was warm), any machine other than this one,
  the dotnet-trace GC profile.

Raw data, one CSV per scenario with one row per sample (side, workload, process index): `<scratchpad>\bench\data\s1.csv`,
`s2.csv`, `s3.csv`, `s4.csv`, `s4_ticks.csv` (every counter tick and phase mark); per-run folders under `data\runs\`; the build logs
`data\build-A.log`, `data\build-B.log`; the orchestrator log `data\orchestrator.log`.


## Isolating the codeLens/resolve step (A, A2, B)

Every figure in this section is **measured here** (this machine, W1 only, the same `rvbench` binary, the same W1 copy with its warm
spec cache, the same per-process scenario order S1, S2, S3, S4). Question: does the Ranvier runtime bump 0.2.1 to 0.2.4 cause the W1
`codeLens/resolve` step of the first section?

**The three sides.**
- **A** = e08da77, unchanged.
- **A2** = e08da77 plus one edit in a throwaway detached worktree, not committed: in `Directory.Packages.props`, `Ranvier` and
  `Ranvier.Traced` from 0.2.1 to 0.2.4 and nothing else (the same change as commit 9d81eac).
- **B** = 9846ced with the option off, unchanged.
- All three were built with the same Release command as before: 0 errors and 3 warnings each (the same three as before).

**Proof that A2 runs the 0.2.4 runtime** (SHA-256 of the server output folder's `Ranvier.dll`, first 12 hex digits; full values in
`<scratchpad>\bench\data\iso\ranvier-dll-hashes.txt`): A `C09C20DF0C68`, A2 `126E9612F49C`, B `126E9612F49C`. A2 and B are
byte-identical, A differs.

**Runs.** One unrecorded priming process per side, then 10 processes per side (30 recorded), rotating A, A2, B on even process
indices and B, A2, A on odd ones, so order position is balanced. No run was discarded. Build/test-tool processes averaged at most 0.026
cores over any run; the all-process figure was 2.10 to 2.36 cores per run (medians A 2.20, A2 2.18, B 2.23), lower than in the first section
(3.2 to 4.0), so this machine was quieter and the absolute latencies below are lower than before (A's resolve median is 27.9 ms here against 31.1 ms).
Raw CSVs: `<scratchpad>\bench\data\iso\` (`s1.csv`, `s2.csv`, `s3.csv`, `s4.csv`, `s4_ticks.csv`, per-run folders under `runs\`).
Statistics as before: per-process medians, median of medians per side, bootstrap 95% CI over processes (10,000 draws); "detectable"
means the CI excludes 0.

**Every S2 and S3 metric (W1, 10 processes per side; differences are the difference of the medians of medians):**

| Metric | A median | A2 median | B median | A2 - A (95% CI) | B - A2 (95% CI) | B - A (95% CI) | pooled p95 A / A2 / B |
|---|---|---|---|---|---|---|---|
| codeLensResolve10 | 27.88 ms | 28.97 ms | 30.83 ms | +1.09 ms (+3.9%) [-1.24, +3.08] no | +1.86 ms (+6.4%) [-2.43, +5.66] no | +2.95 ms (+10.6%) [-1.46, +6.40] no | 99.05 / 87.15 / 102.66 |
| codeLens | 6.09 ms | 6.18 ms | 6.10 ms | +0.10 ms (+1.6%) [-0.12, +0.78] no | -0.09 ms (-1.4%) [-0.76, +0.26] no | +0.01 ms (+0.1%) [-0.29, +0.34] no | 8.50 / 9.33 / 8.60 |
| inlayHint | 12.36 ms | 11.99 ms | 11.97 ms | -0.37 ms (-3.0%) [-0.91, +0.26] no | -0.02 ms (-0.2%) [-0.72, +0.49] no | -0.39 ms (-3.2%) [-0.92, -0.15] **detectable** | 18.64 / 18.00 / 18.22 |
| hover | 6.74 ms | 6.36 ms | 6.90 ms | -0.37 ms (-5.6%) [-0.67, +0.12] no | +0.54 ms (+8.5%) [-0.37, +0.89] no | +0.17 ms (+2.5%) [-0.56, +0.43] no | 10.18 / 10.02 / 10.24 |
| semanticTokens | 3.04 ms | 3.02 ms | 2.95 ms | -0.02 ms (-0.5%) [-0.29, +0.18] no | -0.07 ms (-2.3%) [-0.25, +0.17] no | -0.08 ms (-2.8%) [-0.32, +0.11] no | 20.12 / 19.91 / 20.41 |
| completion | 1.97 ms | 1.97 ms | 2.00 ms | -0.00 ms (-0.1%) [-0.07, +0.05] no | +0.02 ms (+1.2%) [-0.12, +0.14] no | +0.02 ms (+1.1%) [-0.13, +0.14] no | 3.14 / 3.27 / 3.19 |
| edit_to_publish | 49.36 ms | 48.38 ms | 49.49 ms | -0.98 ms (-2.0%) [-8.02, +2.39] no | +1.11 ms (+2.3%) [-1.39, +8.02] no | +0.13 ms (+0.3%) [-1.62, +3.73] no | 74.19 / 70.06 / 80.63 |

**Resolve per-process medians (ms), in process order 0 to 9:**
- A: 31.2, 27.5, 27.5, 26.4, 28.3, 27.4, 27.4, 29.2, 30.7, 29.5
- A2: 30.1, 28.5, 34.9, 27.4, 29.3, 27.7, 30.7, 28.7, 25.5, 31.3
- B: 33.9, 33.9, 35.9, 27.5, 27.1, 28.5, 33.8, 28.0, 27.1, 33.2

**Modes.** The two modes of the first section (about 31 ms and about 37 ms, split at 34 ms) did not stay at those values: this run's
processes sit at about 25 to 31 ms or at about 33 to 36 ms. The threshold used here is **32.5 ms**, the gap between 31.3 ms (highest low value)
and 33.2 ms (lowest high value); it was chosen after seeing the data. Slow mode (at or above 32.5 ms): **A 0 of 10, A2 1 of 10, B 5 of 10.**
(At the old 34 ms split the counts would be 0, 1 and 1, with two B processes at 33.9 ms.) Fisher exact, two-sided: A against B p = 0.033, A2 against B p = 0.14, A against A2 p = 1.0.
Those counts are a post-hoc description, not a test chosen in advance.

**Conclusion, by the stated rule: neither is clear.**
- A2 - A for resolve is +1.09 ms (+3.9%), 95% CI [-1.24, +3.08] ms: not detectable.
- B - A2 is +1.86 ms (+6.4%), CI [-2.43, +5.66] ms: not detectable.
- B - A is +2.95 ms (+10.6%), CI [-1.46, +6.40] ms: not detectable, and smaller than the +6.1 ms (+19.7%) of the first section.
- So this run does not show that the runtime bump causes the step (A2 is not detectably above A, and 9 of 10 A2 processes are in the fast mode), and it
  does not show that the branch's own code does (B - A2 is not detectable). The point estimates and the slow-mode counts lean toward the branch's own
  code (A2 with 0.2.4 behaves like A; B differs from A2), but 10 processes per side cannot support that, and the first section's effect
  was not reproduced at its size. The cause remains not established.
- The only detectable row elsewhere is B - A for `inlayHint`: -0.39 ms (-3.2%), CI [-0.92, -0.15]: B faster by a fraction of a millisecond,
  with A2 - A and B - A2 not detectable.
- No bisecting or further investigation was done.
