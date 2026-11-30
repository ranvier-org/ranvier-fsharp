# The Ranvier analysis cache in `.ionide`: startup measured

These figures were measured here on 2026-11-30, at `ee821a2`, on the release build of `ranvierautocomplete` from this branch, after the review's fixes. The full gate passed on the same commit.

- **The project:** a scratchpad copy of AstroShowcase, without `bin`, `obj` and `verification`. It has 20 files, with `App.fs` 18th. Its graph has 43 nodes, 61 writes, 24 fields and 8 hazard checks.
- **The client:** a scratchpad LSP client starts the server with `AutomaticWorkspaceInit` and opens `App.fs`. It waits until the file's symbols answer, which is "project loaded" in the table. With the analysis on, it also waits until `ranvier.status` says the project's graph is built. It then waits until no diagnostics are published for 4 s, and reads the process's CPU time and working set.
- **The machine:** other desktop applications were busy during the runs. The runs below came one after another, but their absolute numbers are higher than in `cost-gate.md`.

## Startup

| Start | Runs | Project loaded | Graph built | CPU once settled | Working set |
| --- | --- | --- | --- | --- | --- |
| Analysis off | 1 | 6.6 s | – | 16.7 s | 429 MB |
| Analysis on, cache empty | 1 | 4.8 s | 17.8 s | 30.0 s | 570 MB |
| Analysis on, cache warm | 3 | 3.4–4.1 s | 7.7–9.7 s | 18.4–20.1 s | 458–527 MB |

- **Startup CPU:** with the analysis off, the server already checks every file before its load ends. The analysis adds about 13 s of CPU to a cold start, and 1.7–3.4 s to a warm one.
- **Graph timing:** a warm graph is built about 9–10 s sooner than a cold one. A traced warm run before the review's fixes, at `19cf8ba`, read the cache and joined the project 0.7 s after the load ended. The load ends after the project's cold check, which runs with the analysis off too.
- **The cache's own cost:** the cache file is 1,619 KB. Before the review's fixes, two cold runs with the cache off took 30.5–31.7 s of CPU, against 30.6 s with an empty cache. That is within the spread of the runs, so an empty cache costs nothing measurable.

## Commands, warm

Each figure is a median over 10 calls, one per run.

| Command | Median |
| --- | --- |
| `ranvier.status` | 0.3–0.5 ms |
| `ranvier.graph`, project scope | 4.8–31 ms; the 31 ms is the first warm run's |

## Not measured

- **Edits after a warm start.** Each edit's job runs as before; `cost-gate.md` covers that path.
- **A project with project references.** No measurement covers the keys of a project that references another. The server tests cover them only through `ProjectGraph.References` with no referenced project.
