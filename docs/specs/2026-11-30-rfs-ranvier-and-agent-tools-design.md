# rfs: the Ranvier analysis and the editor's other features for agents

Status: approved. Branch `feat/rfs-ranvier`, on `main`. The plan is `docs/plans/2026-11-30-rfs-ranvier.md`.

## Why

`rfs` (`Ranvier.FSharp.Agent`) gives agents six operations: check, symbol, references, search, rename and status. The language server `ranvierautocomplete` answers much more, from the same `Rfs.Server` code:

- **The Ranvier analysis.** For projects that reference Ranvier, it builds a reactive graph and checks three hazards on it: RVR001 (a feedback write), RVR002 (an unbatched double wake) and RVR003 (a dead write). An editor shows them as warnings, hints and lenses, and PR 27 adds the graph commands `ranvier.status`, `ranvier.graph` and `ranvier.details`. An agent that edits Ranvier code sees none of it: `rfs check` reports a clean build while the editor shows RVR002.
- **Editor features with no agent form:** quick fixes, inferred-type hints, type hierarchy and Fantomas formatting.

The request: "Increase capability for RFS to utilise full capabilities of ranvierautocomplete including reactive graph hazards et al". You chose the Ranvier analysis plus the agent tools, in two PRs, Ranvier first.

## Goals

- **Hazards in `rfs check`.** After an edit, `rfs check` / `rfs_check` reports the RVR hazards the editor would show for the same code, in the same run.
- **The graph for agents.** An agent can ask which projects are analysed, read a file's or project's graph, ask what one node, write or field does, and read the hints a file shows.
- **The editor's fixes, types, type hierarchy and formatting**, as CLI commands and MCP tools (PR 2).
- **Nothing changes** for a workspace without Ranvier: the same output, the same timings, nothing written to disk.

## Non-goals

- Completion, signature help, colours, semantic tokens, code lenses: an agent reads code, it doesn't type it.
- A raw LSP passthrough.
- The rfs process monitor (`rfs tui`) showing the analysis.
- `rfs why` (`Features/Why.fs`). It answers only in builds with `RANVIER_TRACE`, and the released tool is not one. **My call**: the earlier proposal listed it; it is dropped.

## Anti-goals

- **A stale hazard.** A hazard reported from a graph that predates the edit being checked, or a fixed hazard still reported.
- **A slower check without Ranvier.** A workspace with no Ranvier project must not load `Rfs.Reactive` or wait on anything.
- **A cache shared with the editor's server.** The two would overwrite each other's file on every start (see Cache).
- **Breaking existing output.** `rfs check` lines keep their `path:line:col severity code: message` shape, and the last line keeps its counts, so the parsers agents already use still work.

## Approaches

**What to add** (you chose 1):
1. The Ranvier analysis plus the agent tools, in two PRs.
2. The Ranvier analysis only.
3. A raw passthrough for any LSP request.

**How rfs runs the analysis** (my call: 1):
1. **The server's `ReactiveService` inside the rfs daemon.** The daemon already holds a `GraphHost`, a `Workspace` and every `ProjectGraph`. The service plugs into them as it does in the server, with its cache, its join and its hazards unchanged. Chosen: one implementation, already tested, and the daemon keeps it warm between calls.
2. **Ask a `ranvierautocomplete` process.** Two compilers' worth of memory per workspace, and a second process to start, find and reap.
3. **A one-shot analysis per request.** No warm state, so every call pays the full walk (about 13 s of CPU on AstroShowcase), and a second implementation to keep in step.

## PR 1: the Ranvier analysis

### Turning it on

- **Default: on, for projects with a dependency on Ranvier.** That means projects whose references include `Ranvier.dll`, directly or through another package: the server's own test, `ReactivePlan.referencesRanvier`. **You chose** this over opt-in. In the editor the analysis is opt-in (`FSharp.ranvierAnalysis`).
  - **Why any route:** AstroShowcase gets Ranvier only through `Ranvier.View`, so a test for a direct reference would skip it. `ProjectSpec` also records no package references to test against.
  - **What it covers in ranvier-fsharp:** every project. `Rfs.Checker` references Ranvier without `PrivateAssets`, so it flows to every project that references the checker. PR 1 measures the cost there (measurement 17).
- **Cost** (measured on AstroShowcase for PR 27): about 13 s of extra CPU on a cold start, 2–3 s with a warm cache. The daemon pays it in the background after loading. Each git worktree has its own daemon and cache, so each pays the cold start once.
- **Off switch:** the environment variable `RFS_RANVIER`, read by the daemon when it starts:
  - `on`, or unset: the analysis with its cache;
  - `nocache`: the analysis, with no cache read or written;
  - `off`: no analysis. `Rfs.Reactive` is never loaded.

  The variable follows `RFS_PROJECTS`'s precedent. The daemon takes the environment of whichever command started it, so a change takes effect once the daemon restarts. The README says so.
- **When the service starts.** `SemanticEngine` creates its `ReactiveService` after a load or reload in which some project references Ranvier, then posts `QueueAll` to the graph host, as the server's `startReactive` does. A workspace with no Ranvier project never creates it. A later reload that adds one starts it, and every reload posts `QueueAll` again.
- **The quiet period.** The service waits until no file has been offered for 500 ms before it walks; that suits typing. rfs syncs all its changes at once, so every `rfs check` would pay that wait. **My call**: the quiet period becomes a constructor parameter, defaulting to 500 ms for the server, and rfs passes 100 ms. The measurement below checks the effect.
- **Telling the service a file changed.** The service re-reads a file only when it is offered. An offer comes from a `Checked` event, which fires only when a declaration is re-checked; from the whole-check hook; from `QueueAll`; or from the `watch` effect over the editor's open documents. rfs has no open documents. The file it checks is promoted, so it is checked one declaration at a time and the whole-check hook doesn't fire. An edit that only moves lines, or deletes a declaration, would therefore make no offer, and the old graph would report a hazard at its old line, or after it was fixed.

  **My call**: the service gains one member, `Changed(paths)`. It does for the named files what `queueFiles` does for a whole project: on the graph thread, for each analysed owner, offer the file if its result is settled, else offer it once it settles, which asks for its check. After every disk sync, the engine calls it with the sources that sync found changed or created. The server doesn't call it, so the editor behaves as before. The `rfs ranvier` actions sync too, so they also ask for checks of the changed files: an answer about an edited file needs that check.

### Hazards in `rfs check`

- **Waiting.** After the check's diagnostics are computed, the engine awaits `ReactiveService.Idle()`, so the graph includes this edit.
  - **Not during the first walk.** `Idle()` covers the whole workspace, and the service joins no project until its whole queue is empty (`joins` in `Reactive.fs`). So while any analysed project still has no graph, waiting would mean waiting out the cold walk of every project. **My call**: until every analysed project has its first graph, the check doesn't wait. It reports no hazards, with the line `ranvier: the first analysis is under way (<k> of <n> projects built); hazards are not shown yet`. With a warm cache this lasts only until the load's cache reads join.
  - **Budget:** after that, 30 s. Past it, the report gains the line `ranvier: the analysis is still running after 30 s; hazards are not shown`, and the check is otherwise unchanged.
  - **Skip:** `rfs check --no-ranvier`, or `ranvier: false` in `rfs_check`, skips the wait and the hazards for that call. The analysis keeps running.
- **Which hazards.** Violated ones only, as the editor publishes (`RanvierDiagnostics.ofGraph`), from the same projects whose diagnostics the check reports. When the check reports one file alone (`--no-downstream` with a single owner), only that file's hazards.
- **Projects with errors.** A job that finds an error stores nothing, so such a project's graph mixes old and new code. Its hazards are left out, with the line `ranvier: <project> has errors; its hazards are shown once they are fixed`. **My call**, for the stale-hazard anti-goal.
- **Format.** One line per hazard, the same shape as a compiler warning: `src/App.fs:42:9 warning RVR002: <message on one line>`. They count in the warnings total, and `--errors-only` hides them as it hides warnings.
- **Exit code:** unchanged, since hazards are warnings.

### The `rfs ranvier` commands

The daemon answers a new operation, `ranvier`, with an `action` field. The CLI's subcommands and the single MCP tool `rfs_ranvier` (with an `action` enum) both map onto it.

**Why one MCP tool.** Each tool's schema is sent to the agent in every session, `alwaysLoad` included, so one tool with an action enum costs less than four. `rfs mcp --no-ranvier` leaves it out of the tool list.

**Commands**

| CLI | `action` | Answer |
|---|---|---|
| `rfs ranvier status [--json]` | `status` | Whether the analysis is on, running or idle. Each analysed project: built, complete, node and write counts. How many files the cache gave. `--json`: the wire `Status` (`GraphProtocol.fs`). |
| `rfs ranvier graph [<file>] [--project <p>] [--max <n>] [--hazards] [--json]` | `graph` | The graph of a file (with a file), a project (`--project`) or the workspace (neither). Text: the nodes, writes, fields and every hazard check with its verdict. `--hazards` prints the hazards only, `unknown` ones with their reason included. `--json`: the wire `Graph`, exactly what the VS Code extension receives. |
| `rfs ranvier details <file>:<line>[:<col>] [--symbol <name>] [--kind node\|write\|field]` | `details` | What one node, write or field does: the title, every line its hints and lenses show, in full, the links' sites and the reasons. |
| `rfs ranvier hints <file> [--lines <a>-<b>]` | `hints` | Each hint of the file, one per line, as `<line>: <text>`, under the display that shows everything (`HintShown.Everything`), so names and reasons are in full. |

**Shared rules**

- **Before answering**, every action syncs the disk, which offers the changed files, and waits under the same rules as `rfs check`: no wait during the first walk, then `Idle()` with the 30 s budget. An answer given without the wait says the graph may be behind.
- **Analysis off, or no Ranvier project:** each action answers in one line why there is nothing to show. That is not an error.
- **Resolving `details`:** among the graph's nodes, writes and fields, take those whose site starts on the line, then filter by `--kind`, then by `--symbol` (the node's label or name, or the field's name) or `--col` (a column inside the site).
  - One left: its details.
  - Several: an error listing each as `kind label (line:col)`, with the flags that would pick it.
  - None: an error naming the line.
- **Text formats** follow `rfs refs`: relative paths, 1-based `line:col`, one item per line, a count at the end. The exact wording is left to the builder.
- **The graph's stamp:** an `onGraph` callback bumps a counter, which `GraphExport` reports as `stamp`.

### `rfs status`

The text gains one line, for example `ranvier: on; 2 projects analysed (2 built); 18 of 20 files from the cache`, or `ranvier: off (RFS_RANVIER=off)`. `--json` gains a `ranvier` object with the same facts.

### Cache

- **Location:** `<workspace root>/.ionide/ranvier/rfs/`, through the service's `cacheDir`.
- **Why a folder of its own.** The build key includes the module version ids of `Rfs.Server.dll`, `Rfs.Reactive.dll` and FCS. An `rfs` and a `ranvierautocomplete` from different builds, or different versions, would each read the other's file as a miss and overwrite it. **My call**, as in the earlier proposal.
- **Git:** `ReactiveCache.write` puts a `.gitignore` holding `*` in the folder it writes, so nothing under it can be committed.
- **Off** with `RFS_RANVIER=nocache` or `off`.

### Documentation

- **README:** "Core Operations" gains the hazards and the `rfs ranvier` commands. A short "Ranvier analysis in rfs" subsection covers `RFS_RANVIER`, the cost and the cache folder.
- **Other docs:** `skills/rfs/SKILL.md`, `docs/rfs.md` and the CLI help list the new command and tool.

## PR 2: the agent tools

A branch stacked on PR 1, since both touch `Daemon.fs`, `Cli.fs` and `McpServer.fs`.

| CLI | MCP | What it does | Server code |
|---|---|---|---|
| `rfs fix <file>:<line>[:<col>] [--symbol <name>] [--apply <n\|title>]` | `rfs_fix` | Lists the code actions at the position: the quick fixes for each diagnostic on the line, then the refactorings there, numbered, each with its kind and how many edits in which files. `--apply` writes one action's edits, as `rename` does (a BOM kept), then re-checks and prints any errors. Actions that carry only a command, with no edits, are left out. | `CodeActions.provide`, with the line's diagnostics passed as the request's context, converted as the server's publisher converts them |
| `rfs types <file> [--lines <a>-<b>]` | `rfs_types` | The inferred types and parameter names the editor shows as inlay hints, one per line: `<line>:<col> <identifier><label>`, for example `12:9 total: int`. Defaults to the whole file, capped at 300 hints with a `+N more` line. | `InlayHints.provide`, with type annotations and parameter names on |
| `rfs refs <file>:<line> --supertypes\|--subtypes` | `rfs_references` modes `supertypes`, `subtypes` | The type hierarchy at the position, indented by level, up to 5 levels. | `TypeHierarchy.prepare`, `supertypes`, `subtypes` |
| `rfs format <file> [--lines <a>-<b>] [--check]` | `rfs_format` | Formats with Fantomas, as the editor does: the project's local `fantomas` tool, else a global one. It writes the edits and says how many there were. `--check` writes nothing, prints whether the file would change, and exits 1 if it would. No Fantomas: an error saying how to install it. | `Formatting.formatDocument`, `formatRange` |

**Why the hierarchy is a mode.** It joins `rfs_references` as two modes, not a tool of its own, so it adds no schema.

**Tool count.** PR 2 adds `rfs_fix`, `rfs_types` and `rfs_format`. With `rfs_ranvier` that makes ten tools, up from six.

**Docs:** the same three places as in PR 1.

## Tests

**PR 1** (in `tests/Rfs.Agent.Tests`, on temporary copies of `tests/fixtures/ReactiveApp`, built with `Fixtures.build`):

1. **A violated hazard appears in `CheckDetailedAsync`,** and follows the file on disk:
   - a file with a known RVR001 or RVR002 shows it with its code and the right line;
   - after a blank line is inserted above it, the next check shows it one line lower;
   - after the declaration holding it is deleted, or the fix is saved, the next check doesn't show it.

   The last two are the edits that publish no `Checked` event, so they test `Changed`.
1a. **During the first walk,** a check returns without waiting and says the analysis is under way.
2. **Opting out.**
   - With `ranvier = false` there are no hazard lines and no wait.
   - With `RFS_RANVIER=off` no service is created and `Rfs.Reactive` is not loaded. A test hook on the engine reports it.
3. **A project with an error** gets the skip line instead of hazards.
4. **No Ranvier project** (the `Tiny` fixture): the check text equals today's, and no `.ionide` folder is created.
5. **`rfs ranvier graph --json`** parses as protocol 1 and equals `GraphExport.graph` for the same request.
6. **`details` resolution:** one match, several (the error lists them), and none.
7. **`hints`** lists the lines of `RanvierHints.hintTexts` under the everything display.
8. **The cache:** a second engine on the same copy gets cache hits (`CacheHits` above 0), and the files are under `.ionide/ranvier/rfs`.
9. **MCP:** the tool list has `rfs_ranvier`, and `--no-ranvier` removes it.
10. **CLI:** `ranvier` subcommand parsing, as the existing CLI tests do.

**PR 2:**

11. `fix` lists a quick fix for an unused `open` and applies it, and the re-check is clean.
12. `types` lists a let binding's inferred type.
13. `refs --supertypes` and `--subtypes` on a small class hierarchy.
14. `format --check` on an unformatted file says it would change, and writes nothing. This test is skipped when no Fantomas is installed.

**Measurement** (PR 1, on a scratchpad copy of AstroShowcase):

15. `rfs check App.fs` after a one-line edit, with `RFS_RANVIER` on and off, five runs each. Report the median and the slowest, and the effect of the 100 ms quiet period against 500 ms.
16. A cold daemon start to its first complete check, with the analysis on and off.

On a scratchpad copy of ranvier-fsharp, where every project is analysed:

17. A cold and a warm daemon start, with the analysis on and off. Report the time until every project has its first graph, the CPU once settled, and the working set. If the figures make the default a poor trade there, the PR says so, so the default can be revisited.

## Review focus

Inputs no test above covers that are most likely to bite:

1. **A Ranvier project referencing another analysed project.** The cache keys for referenced projects are still unmeasured from PR 27, and rfs now writes those keys by default.
2. **A source file linked into two projects.** Its hazards must be reported once, as `GraphExport` already dedupes.
3. **A check right after a reload.** A reload replaces every project's graph, so the first-walk rule applies again until the cache reads join. The check must neither hang nor report the replaced graph's hazards.
4. **`rfs status --reload` while a walk is running.** The service sees the reload's new graphs and drops the old ones.
5. **The daemon's idle shutdown during a walk.** The service is disposed with the engine, and the worker stops within its 5 s.

## Left to the builder

- **The exact text layout** of `rfs ranvier graph`, `status` and `details`, within the rules above.
- **How the engine signals in tests** whether it created the service.
- **Where the `onGraph` stamp counter lives,** and whether `rfs status --json`'s `ranvier` object reuses `GraphProtocol.Status`.
- **The code action rendering** in `rfs fix`, beyond index, kind, title and edit counts.
