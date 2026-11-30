# The Ranvier analysis inside the `rfs` daemon, measured

Every figure below is **measured here** on 2026-11-30 and 2026-12-01 at `96f4dc3`, on the release build of `rfs` (0.1.9) from this branch. The machine has 24 logical cores and runs Windows 11; other desktop applications were not controlled, so absolute numbers carry the spread each table shows. Each run used a fresh `RFS_STATE_DIR` and a fresh daemon, and stopped only that daemon by its PID. Nothing ran against the working tree: all runs used scratch copies.

- **On and off:** "on" is the default (`RFS_RANVIER` unset or `on`), "off" is `RFS_RANVIER=off`. Both ran the same `rfs.exe`.
- **AstroShowcase copy:** one project, 20 files, `App.fs` 18th, no `bin`, `obj`, `verification` or `scratch`. Its graph has 43 nodes and 61 writes.
- **ranvier-fsharp copy:** this branch's tracked `src`, `tests` and `build`, with the solution file and the root props, built once in Debug so that the project references' reference assemblies are on disk (without that the loader fails 16 of 18 projects). 18 projects load, 214 files; the analysis covers 10 of them (157 files).
- **Cache:** `.ionide/ranvier/rfs` in the copy. A cold start deletes it first. A warm start keeps what the previous run wrote. The service writes a project's cache file 2 s after that project's last join, so a daemon stopped sooner leaves none (a first pass of measurement 16 did that, found 0 hits in its warm runs, and was discarded).

## Measurement 15: `rfs check App.fs` after a one-line edit (AstroShowcase)

Run: a fresh daemon, one `rfs check App.fs` to load, a wait until `rfs ranvier status` said the project was built (on only), 8 s idle, then five times: change the font size in line 368 (`Plot.text ... baseline 11.N "start"`), run `rfs check App.fs`, wait 4 s. Timed: the whole `rfs.exe` process (wall) and the `in Nms` the daemon reports in the summary. With the analysis on, the check waits until the analysis is idle again, so both include it. No run printed the first-walk note. Two rounds, alternating off, on, on with 500 ms.

| Case | Round | Wall median | Wall slowest | Daemon median | Daemon slowest |
| --- | --- | --- | --- | --- | --- |
| off | 1 | 184 ms | 353 ms | 84 ms | 238 ms |
| off | 2 | 236 ms | 540 ms | 110 ms | 296 ms |
| on, quiet period 100 ms (as committed) | 1 | 563 ms | 664 ms | 461 ms | 575 ms |
| on, quiet period 100 ms (as committed) | 2 | 639 ms | 933 ms | 536 ms | 809 ms |
| on, quiet period 500 ms (not committed) | 1 | 974 ms | 1,142 ms | 854 ms | 1,004 ms |
| on, quiet period 500 ms (not committed) | 2 | 986 ms | 1,185 ms | 890 ms | 1,066 ms |

- **What the analysis adds:** about 380–400 ms of wall time to the median check, over 184 and 236 ms with it off.
- **The quiet period:** daemon time rises by 393 and 354 ms when it goes from 100 to 500 ms, which is the 400 ms of the change. Each extra 100 ms of quiet period therefore adds about 90-100 ms to a check. The quiet period at 100 ms is a quarter of the 380-400 ms the analysis adds; what these runs do not explain is the other three quarters.
- **Variant:** the 500 ms rows ran a copy of the tracked sources with `quietFor` in `SemanticEngine.fs` changed from 100 to 500 ms, built in a scratch folder. It is not committed.
- **First edit:** the first of the five was the slowest in 5 of the 6 rows (on, round 2: 933 ms against a 639 ms median).

## Measurement 16: a cold daemon start to the first complete check (AstroShowcase)

Run: `rfs check App.fs` from a state with no daemon, repeated every 250 ms or so until the output has no "first analysis is under way" note. Timed: from before the first command until that last check returned; each poll is one `rfs.exe` process, so the figure has about 0.3 s of resolution. Three runs per row, in this order. Warm runs keep the cache the last cold run wrote (20 of 20 files from the cache).

| Start | Runs | First check returned (load done) | First complete check | Checks needed |
| --- | --- | --- | --- | --- |
| off | 3 | 5.81, 5.83, 5.82 s | 5.81, 5.83, 5.82 s (median 5.82 s) | 1 |
| on, cache empty | 3 | 5.86, 5.38, 5.82 s | 12.95, 12.15, 13.00 s (median 12.95 s) | 20–21 |
| on, cache warm | 3 | 5.23, 5.73, 5.86 s | 5.96, 6.46, 6.58 s (median 6.46 s) | 3 |

- **Cold, on:** the first complete check comes about 7 s after the load: 12.95 s against off's 5.82 s, a median 7.1 s later.
- **Warm, on:** 0.7 s after the load (0.72-0.73 s in each run). The cost over off is about 0.6 s (median 6.46 against 5.82 s).
- **An earlier pass:** two cold on runs on a busier machine took 15.9 and 16.1 s, and an off run 6.9 and 8.5 s. The ratio was similar.

## Measurement 17: starts on the ranvier-fsharp copy

Run: a fresh daemon from `rfs status`. "Load" is the time until that command returned. "All built" is the time, from the same start, until every project that `rfs ranvier status` lists says `built`, polled every second. "CPU over 10 s" is the daemon process's `TotalProcessorTime` 10 s apart, starting 5 s after the last project was built (after the load, for off). "Working set" is `WorkingSet64` at the end of that window. "CPU since start" is `TotalProcessorTime` at the end of the window. Two runs per row; both are listed.

| Start | Load | All built | CPU over 10 s | CPU since start | Working set |
| --- | --- | --- | --- | --- | --- |
| off | 50.1 s, 36.4 s | – | 0.02 s, 0 s | 76.4 s, 65.0 s | 1,745 MB, 1,822 MB |
| on, cache empty | 43.0 s, 33.6 s | 69.8 s, 56.7 s | 0 s, 0 s | 102.1 s, 91.1 s | 1,822 MB, 2,073 MB |
| on, cache warm | 35.0 s, 34.9 s | 38.6 s, 38.5 s | 0 s, 0 s | 67.6 s, 65.0 s | 1,865 MB, 1,870 MB |

- **Cold, on:** the graphs are built 23.1–26.8 s after the load, and the process spends about 26 s more CPU than off (102.1 and 91.1 s against 76.4 and 65.0 s).
- **Warm, on:** the graphs are built 3.6 s after the load, and the CPU since start is within the spread of the off runs (67.6 and 65.0 s against 76.4 and 65.0 s).
- **Settled:** once built, the daemon uses no CPU with the analysis on or off.
- **Working set:** the on runs span 1,822–2,073 MB (mean 1,908 MB) and the off runs 1,745–1,822 MB (mean 1,784 MB); every on run is at or above every off run, by 124 MB on the means. Two off runs differ by 77 MB, so with two runs per row this does not show whether the analysis adds memory. The largest, 2,073 MB, came with the second cold run; the two warm runs are 1,865 and 1,870 MB.
- **Load spread:** the first run of each pair loaded slower than its pair (off 50.1 against 36.4 s, on 43.0 against 33.6 s). Compare within a pair, not across.

### Cache hits per project (Review Focus 5)

`rfs status --json` has no per-project hit count. Its `ranvier` object has `cacheHits` and `files` only, with each project's `built`, `complete`, `nodes` and `writes`. The warm start reported `cacheHits` 157 and `files` 157, and every one of the 10 analysed projects was `built`. The cache folder held one file per analysed project (10 files, about 10.5 MB in all, the largest about 3.2 MB for `Rfs.Server.Tests`). So every file of every analysed project was a hit; a split by project is not reported.

### A check after an edit on this copy

Run: as measurement 15, on the warm copy, five times: change the number in `let quietFor = TimeSpan.FromMilliseconds 10N.` in `src/Rfs.Agent/SemanticEngine.fs`, then `rfs check src/Rfs.Agent/SemanticEngine.fs`. The check covers 2 projects (Rfs.Agent and Rfs.Agent.Tests, 25 files). Timed as in measurement 15.

| Case | Wall median | Wall slowest | Daemon median | Daemon slowest |
| --- | --- | --- | --- | --- |
| off | 442 ms | 590 ms | 316 ms | 383 ms |
| on | 788 ms | 1,647 ms | 678 ms | 1,506 ms |

The on case's first check was its slowest (1,647 ms); the other four ran 701–794 ms.

## Is on by default a poor trade on ranvier-fsharp?

Costs, all against the same baseline: off, or the same on daemon's own load. **Per check after an edit:** the analysis makes the check slower, and every check pays it. On the ranvier-fsharp copy the median is 788 against 442 ms (78 % slower, +346 ms), with a 1,647 ms slowest on the first check; on AstroShowcase it is 563 against 184 ms (about 3 times, +379 ms) and 639 against 236 ms in round 2. **Warm start:** all projects built 3.6 s after that run's own load, with no extra CPU beyond the spread of the off runs. **Cold start:** all projects built 23.1-26.8 s after that run's own load, with about 26 s more CPU than off (102.1 and 91.1 s against 76.4 and 65.0 s). **Settled:** no CPU. **Working set:** means 1,908 MB on against 1,784 MB off at n=2; not shown to differ, given 77 MB between two off runs.

The verdict stands: default-on is an acceptable trade on ranvier-fsharp, but only because each check stays under a second in the median (788 ms) and the cold cost is paid once per `.ionide`. A user who runs many checks a minute and does not read hazards pays 346 ms on each for nothing, and should set `RFS_RANVIER=off`. If sub-second checks at the slowest edit matter (1,647 ms here), the verdict would change.

What these figures do not say is whether the hazards the analysis reports on ranvier-fsharp are of use; they measure cost only. Where the extra 346 ms per check is not wanted, `RFS_RANVIER=off` removes the analysis and `rfs check --no-ranvier` skips the wait for it (from reading `SemanticEngine.fs`: the flag skips the hazard report, and the report is where the check waits). The latter was not timed.

## Is `Rfs.Reactive.dll` loaded?

Run, on the final build at `96f4dc3`: the built `rfs.exe`, a fresh daemon per case with its own state folder, a copy of a test fixture as the workspace, one `rfs check`, 3 s, then `(Get-Process -Id <pid>).Modules` filtered to `Rfs.*`, with the pid from `rfs status`.

| Case | `RFS_RANVIER` | `Rfs.Reactive.dll` loaded | Other `Rfs.*` modules |
| --- | --- | --- | --- |
| ReactiveApp fixture | off | no | rfs, Rfs.Server, Rfs.Checker, Rfs.Projects |
| Tiny fixture (no Ranvier reference) | on | no | rfs, Rfs.Server, Rfs.Checker, Rfs.Projects |
| ReactiveApp fixture | on | yes | the same four, and Rfs.Reactive |

It is loaded only where the analysis is on and a loaded project references Ranvier, as at `71cc383`.

## Not measured

- **Edits with many open files, or a change that reaches many projects:** `cost-gate.md` covers the server's edit path. The daemon figures here are single-file edits.
- **The 500 ms quiet period on ranvier-fsharp.** It ran on AstroShowcase only.
- **Memory of the analysis alone.** The working set above is the whole daemon; two identical off runs differ by 77 MB (1,745 against 1,822 MB), so a difference of that size between on and off is not shown.
- **Runs beyond the counts given:** two on ranvier-fsharp, three on a cold AstroShowcase start and five per edit case, so a median of two is a mean.
