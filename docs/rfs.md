<!-- This page is also Ranvier.FSharp.Agent's README on nuget.org, which resolves no relative paths: keep its links and images absolute. -->

<img alt="rfs: F# for coding agents" src="https://raw.githubusercontent.com/ranvier-org/ranvier-fsharp/main/brand/og/rfs.png">

# `Ranvier.FSharp.Agent` (`rfs`) — Full Documentation

`Ranvier.FSharp.Agent` installs the `rfs` CLI tool and Model Context Protocol (MCP) server for AI coding agents working in F# repositories. Both interfaces share a single persistent, declaration-incremental workspace daemon built on [`Ranvier.FSharp.Checker`](https://github.com/ranvier-org/ranvier-fsharp/blob/main/docs/libraries.md) (`ProjectGraph`) with automatic stale-process reaping.

Part of [ranvier-fsharp](https://github.com/ranvier-org/ranvier-fsharp), with the [`ranvierautocomplete`](https://github.com/ranvier-org/ranvier-fsharp/blob/main/docs/ranvierautocomplete.md) language server, the [Ranvier for F#](https://github.com/ranvier-org/ranvier-fsharp/blob/main/editors/vscode/README.md) VS Code extension and the [`Ranvier.FSharp.*`](https://github.com/ranvier-org/ranvier-fsharp/blob/main/docs/libraries.md) libraries.

---

## 1. Architecture Overview

- **Dual frontend, one compiler daemon**:
  - `rfs <command>` (Stdio CLI) spawns a short-lived client that connects to the workspace daemon over a Named Pipe (`\\.\pipe\rfs-daemon-...` on Windows) or Unix domain socket (`rfs-daemon-...` on Linux/macOS), auto-starting the daemon on first call if none is alive.
  - `rfs mcp` speaks MCP JSON-RPC (`2025-11-25` via `ModelContextProtocol.Core`) over stdio, pre-warms the same workspace daemon asynchronously without blocking `initialize`, and registers `10` semantic tools (`rfs_check`, `rfs_symbol`, `rfs_references`, `rfs_search`, `rfs_rename`, `rfs_status`, `rfs_ranvier`, `rfs_fix`, `rfs_types`, `rfs_format`; `--no-ranvier` leaves out `rfs_ranvier`).
- **Declaration-incremental engine**:
  - Edits inside a function or binding body re-check only the affected declaration when the inferred signature is unchanged, propagating cross-project signature updates in memory without disk DLL rebuilds.
  - Files touched by `check`, `symbol`, `refs`, `rename`, `fix`, `types`, or `format` are synced from disk by timestamp, length, and content hash and promoted to declaration-level checking (`maxPromotedPerProject = 24`).
- **Deterministic stale-process reaping**:
  - Every running daemon and MCP bridge registers its PID, `ProcessStartTimeUtc`, parent PID/start time, workspace root hash, binary stamp, and last activity timestamp under `RFS_STATE_DIR`.
  - Both PID and process start time are checked before signaling so recycled OS PIDs are never killed (`RecycledPidCleaned`).
  - Stale processes whose `rfs.dll` timestamp/size changed (`BinaryStampMismatch`), whose MCP parent died (`OrphanedMcpParent`), or whose idle TTL expired (`IdleTimeoutExpired`) are cleaned automatically.

---

## 2. Prerequisites & Installation

### Prerequisites

- **`.NET 10.0` SDK (`10.0.x`)**: `rfs` hosts MSBuild in-process via `MSBuildLocator` to evaluate `.fsproj` and `.slnx`/`.sln` graphs, with an SDK of the daemon's own runtime major version. When `dotnet --version` in the workspace selects an SDK of a newer major version and that runtime is installed, the daemon starts on the newest installed runtime (`DOTNET_ROLL_FORWARD=LatestMajor`), so a `net11.0` project loads with the 11.x SDK. A `DOTNET_ROLL_FORWARD` you set yourself is left to decide. Verify:
  ```bash
  dotnet --list-sdks
  ```
- **Initial restore / build (fresh checkouts)**: Ensure NuGet assets (`obj/project.assets.json`) exist by running `dotnet restore` (or one initial `dotnet build`) before expecting `0` project-load failures.

### Install as a `.NET` Global Tool (Recommended)

From NuGet.org:
```bash
dotnet tool install -g Ranvier.FSharp.Agent
```

Verify:
```bash
rfs --version
```

### Install as a Repo-Local `.NET` Tool

```bash
dotnet new tool-manifest   # skip if .config/dotnet-tools.json already exists
dotnet tool install Ranvier.FSharp.Agent
dotnet rfs --version
```

### Standalone Release Archives & Local Pack

Prebuilt framework-dependent archives are attached to GitHub Releases (`rfs-portable-net10.0.zip`, `rfs-win-x64-net10.0.zip`, `rfs-linux-x64-net10.0.zip`, `rfs-osx-arm64-net10.0.zip`). From source:
```powershell
pwsh -File build/pack.ps1 -Configuration Release -AgentOnly
dotnet tool install -g Ranvier.FSharp.Agent --add-source ./artifacts/nupkg
```

### Agent Skills & Minimal Agent Instructions

- Model-invoked F# usage skill (`<200` words): [skills/rfs/SKILL.md](https://github.com/ranvier-org/ranvier-fsharp/blob/main/skills/rfs/SKILL.md)
- Guided setup skill (`<300` words): [skills/setup-rfs/SKILL.md](https://github.com/ranvier-org/ranvier-fsharp/blob/main/skills/setup-rfs/SKILL.md)
- Purely agent-relevant operational reference (no marketing or benchmark prose): [docs/rfs-agent.md](https://github.com/ranvier-org/ranvier-fsharp/blob/main/docs/rfs-agent.md)

---

## 3. Choosing Integration Mode: Competing Weightings Benchmark

Across a `28`-trial benchmark using `claude --model haiku` across Small (`QuestPDF.FSharp`, `5` projects), Medium (`SageTUI`, `9` projects), and Large (`ranvier-fsharp`, `14` projects) F# repositories on Workflow A (read-only type/reference analysis) and Workflow B (`edit -> check -> fix` cycles), we evaluate two competing objectives via a dimensionless Cobb-Douglas score (with reference constants $T_0 = 30\text{ s/task}$, $C_0 = \$0.006\text{/task}$, which cancel identically in every ratio against `no-tool`):

$$
V(w_T, w_C) = 100 \cdot Q \cdot \left(\frac{T_0}{T}\right)^{w_T} \cdot \left(\frac{C_0}{C}\right)^{w_C}
$$

- **Time-Weighted ($V_{80T}$)**: `80%` weight on wall-clock time ($w_T = 0.80$), `20%` weight on USD cost ($w_C = 0.20$).
- **Cost-Weighted ($V_{80C}$)**: `20%` weight on wall-clock time ($w_T = 0.20$), `80%` weight on USD cost ($w_C = 0.80$).
- **Timeout lower bound (`*`)**: On `ranvier-fsharp` Workflow B, `baseline-no-rfs` hit the `240.12 s` timeout without emitting usage JSON; cost and tokens are imputed conservatively as the minimum observed on `ranvier-fsharp` B (`$0.00800` / `325,888` tokens), so all Workflow B and suite-wide ratios vs. `no-tool` are conservative lower bounds.

### Full 6-Cell Suite Totals (Warm vs. `no-tool`)

| Arm | Mean Score | Total Time | Total Tokens | Total Cost (USD) | $V_{80T}$ (vs. `no-tool`) | $V_{80C}$ (vs. `no-tool`) |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: |
| `baseline-no-rfs` (`no-tool`) | `0.994 (1.00x)` | `389.91s (1.00x)` | `1,297,269* (1.00x)` | `$0.03973* (1.00x)` | `52.51 (1.00x)` | `78.70 (1.00x)` |
| `stdio-daemon` (`rfs` CLI) | `0.983 (0.99x)` | `215.27s (0.55x)` | **`1,143,324 (0.88x)`** | `$0.04167 (1.05x)` | `82.76 (1.58x)` | **`84.40 (1.07x)` (#1)** |
| `mcp-daemon-always` (`rfs mcp`) | `0.981 (0.99x)` | **`195.08s (0.50x)`** | `1,443,785 (1.11x)` | `$0.05018 (1.26x)` | **`86.07 (1.64x)` (#1)** | `74.02 (0.94x)` |
| `mcp-daemon-deferred` (`--no-always-load`) | **`0.994 (1.00x)`** | `234.88s (0.60x)` | `1,406,807 (1.08x)` | `$0.04414 (1.11x)` | `77.13 (1.47x)` | `80.07 (1.02x)` |

### Workflow Subtotals & Large-Repo (`ranvier-fsharp`) Highlights

| Slice | Arm | Time (vs. `no-tool`) | Cost (vs. `no-tool`) | $V_{80T}$ (vs. `no-tool`) | $V_{80C}$ (vs. `no-tool`) |
| :--- | :--- | :---: | :---: | :---: | :---: |
| **Workflow B Subtotal** (`3` repos, warm) | `stdio-daemon` | `165.21s (0.49x)` | `$0.02392 (1.03x)` | `58.11 (1.75x)` | **`70.55 (1.12x)` (#1)** |
| **Workflow B Subtotal** (`3` repos, warm) | `mcp-daemon-always` | **`137.55s (0.41x)`** | `$0.02680 (1.16x)` | **`65.77 (1.98x)` (#1)** | `66.81 (1.06x)` |
| **Large Read-Only** (`ranvier-fsharp` A, warm) | `stdio-daemon` | **`17.87s (0.79x)`** | **`$0.00594 (0.74x)`** | **`146.14 (1.28x)` (#1)** | **`107.76 (1.33x)` (#1)** |
| **Large Edit Loop** (`ranvier-fsharp` B, warm) | `mcp-daemon-always` | **`37.46s (0.16x)`** | `$0.01065 (1.33x)` | **`74.64 (4.17x)` (#1)** | `60.45 (1.15x)` |
| **Large Edit Loop** (`ranvier-fsharp` B, warm) | `stdio-daemon` | `71.90s (0.30x)` | **`$0.00800 (1.00x)`** | `46.91 (2.62x)` | **`66.68 (1.27x)` (#1)** |
| **Large Edit Loop** (`ranvier-fsharp` B, cold) | `mcp-daemon-always` | **`38.85s (0.16x)`** | `$0.01308 (1.63x)` | **`69.58 (3.89x)` (#1)** | `50.90 (0.97x)` |

### Practical Mode Selection

- **Interactive F# coding / Time-Weighted (`rfs mcp`)**: Sets `anthropic/alwaysLoad: true` on all tools (`~761` schema tokens measured for the first `6`, before `rfs_ranvier`) so smaller/faster models immediately use `rfs_check` instead of spawning `dotnet build`.
- **Small or mixed-language repos (`rfs mcp --no-always-load`)**: Omits `anthropic/alwaysLoad` so MCP clients using deferred tool search only pull `rfs_*` schemas when F# tasks occur (`1.09x` $V_{80T}$ on `QuestPDF.FSharp` A, `1.18x` $V_{80C}$ on `QuestPDF.FSharp` B).
- **Automated swarms / Cost-Weighted (`rfs` CLI)**: `0` MCP schema tokens on non-F# turns and lowest token cost (`0.88x` total tokens overall, `1.28x` $V_{80T}$ / `1.33x` $V_{80C}$ on large read-only analysis, `1.27x` $V_{80C}$ on large edit loops).

Full per-trial measurements and latency breakdowns are in [docs/agent-mcp-vs-stdio.md](https://github.com/ranvier-org/ranvier-fsharp/blob/main/docs/agent-mcp-vs-stdio.md).

---

## 4. MCP Client Configuration

### Global Tool (`.mcp.json`)

```json
{
  "mcpServers": {
    "rfs": {
      "command": "rfs",
      "args": ["mcp"]
    }
  }
}
```

### Deferred Tool-Search Mode (Small / Mixed-Language Repos)

```json
{
  "mcpServers": {
    "rfs": {
      "command": "rfs",
      "args": ["mcp", "--no-always-load"]
    }
  }
}
```

### Repo-Local Tool (`.config/dotnet-tools.json`)

```json
{
  "mcpServers": {
    "rfs": {
      "command": "dotnet",
      "args": ["tool", "run", "rfs", "--", "mcp"]
    }
  }
}
```

---

## 5. CLI Command Reference

Global option accepted before or between arguments: `--workspace <dir>` / `-w <dir>` / `--workspace=<dir>`.
All file line/column arguments are **1-based** and can be written either as `<file> <line> ...` or inline as `<file>:<line>[:<col>]` (Windows drive colons like `C:\...` are handled safely).

| Command | Syntax & Flags | Behavior |
| :--- | :--- | :--- |
| `check` | `rfs check [<file-or-project>] [--file <f>] [--project <name>] [--errors-only \| --all] [--no-downstream] [--no-ranvier] [--fail-on-error]` | Incremental compiler diagnostics from disk; checks referencing projects unless `--no-downstream` is passed. Default severity is `warning` (`error` + `warning`). Exits `1` on errors when `--fail-on-error` is passed, and `1` with or without it when a project of the workspace failed to load or the workspace has no F# project. In a project that references Ranvier, violated hazards are added as `<path>:<line>:<col> warning RVR00n: <message>` rows; they count as warnings, `--errors-only` hides them, and `--no-ranvier` turns them off for this check. |
| `symbol` | `rfs symbol <file>[:<line>[:<col>]] [<line>] [<symbol-or-col>] [--symbol <name>] [--col <n>]` | Returns qualified symbol name, resolved 1-based location, inferred type signature, XML doc summary, definition, type definition, and implementations. |
| `refs` | `rfs refs <file>[:<line>[:<col>]] [<line>] [<symbol-or-col>] [--symbol <name>] [--col <n>] [--uses-only \| --incoming \| --outgoing \| --supertypes \| --subtypes] [--max <n>]` | Alias: `references`. Workspace-wide uses, call hierarchy or type hierarchy (`mode`: `all`, `uses`, `incoming`, `outgoing`, `supertypes`, `subtypes`; default `max` = `100`). `--supertypes` and `--subtypes` walk up or down from the type at the position, up to 5 levels, one row per type as `<kind> <name> (<path>:<line>:<col>)` indented by level, then a summary line; a symbol that is not a type is an error. |
| `search` | `rfs search [<query>] [--file <file>] [--max <n>]` | With `--file`, returns hierarchical file outline (optionally filtered by `query`); otherwise searches workspace symbols across loaded projects (`max` = `50`). |
| `rename` | `rfs rename <file>[:<line>[:<col>]] [<line>] [<old-symbol>] <new-name> [--symbol <name>] [--col <n>] [--dry-run \| --apply]` | Semantically renames a symbol across loaded projects, applying edits to disk by default (use `--dry-run` to preview edits without writing) and reporting post-rename error count. |
| `fix` | `rfs fix <file>:<line>[:<col>] [--symbol <name>] [--apply <n\|title>]` | Lists the code actions (quick fixes, unused-open removal) offered on the line, or at the position when a column or `--symbol` is given, as `<n>. [<kind>] <title>: <k> edit(s) in <files>`. `--apply` takes the number or the exact title (case-insensitive), writes the edits to disk and re-checks; an unknown selection is an error that names the available actions. |
| `types` | `rfs types <file> [--lines <a>-<b>]` | Inferred types and parameter names of a file, as the editor shows them in inlay hints: `<line>:<col> <name>: <type>` per binding (the position is the name's start, so it feeds `rfs symbol`) and `<line>:<col> <param> =` per argument, at most 300 rows (then `+<n> more`). `--lines` takes a 1-based inclusive range. Signature files (`.fsi`) give no hints. |
| `format` | `rfs format <file> [--lines <a>-<b>] [--check]` | Formats the file, or the line range, with Fantomas, using the file's `.editorconfig` (four spaces when there is none), and writes it to disk (`formatted <path>: <n> edit(s)`). A `--lines` range that starts past the end of the file is an error naming the file's line count. A Fantomas run that takes more than 60 s ends the command with an error. If the file changes on disk while rfs works, nothing is written and the command asks you to run it again (`fix` does the same). `--check` only reports `<path> would change` or `<path> is formatted` and exits `1` when the file would change. Needs Fantomas (`dotnet tool install fantomas`); a missing Fantomas and a Fantomas failure give the same error, and a retry after installing Fantomas finds it without restarting the daemon. |
| `status` | `rfs status [--reload \| -r] [--json]` | Reports workspace ID, daemon PID, uptime, working set MB, loaded/failed project count, source file count, promoted files, a `ranvier:` line (`on`, `nocache` or `off`, projects analysed and built, files from the cache), and Ranvier counters. `--reload` forces full workspace reload. |
| `ranvier` | `rfs ranvier status` \| `graph [<file>] [--project <p>] [--max <n>]` \| `at <file>:<line>[:<col>]` \| `find <name> [<file>] [--project <p>]` \| `hazards [<file>] [--project <p>] [--code <RVR00n>] [--all]` | The reactive graph of projects that reference Ranvier, as text (see [the format study](research/2026-11-30-ranvier-graph-format-study.md)). `hazards` lists violated and unknown checks, each unknown with its reason; `--all` adds proven ones. |
| `mcp` | `rfs mcp [--workspace <dir>] [--no-always-load] [--no-ranvier]` | Runs the MCP stdio server over newline-delimited JSON-RPC. |
| `daemon` | `rfs daemon status` \| `reap [--force] [--include-lsp]` \| `kill [--all]` \| `run [--idle-timeout <sec>] [--foreground]` | Inspects leases/processes, reaps stale/orphaned records, shuts down one workspace daemon or all daemons (`--all`), or runs the daemon process directly. |
| Meta | `rfs --version`, `rfs --help`, `rfs help` | Prints installed `Ranvier.FSharp.Agent` version or CLI usage. |

### The Ranvier analysis

- **When it runs:** for a project whose references include `Ranvier.dll`, directly or transitively. Other projects are not analysed. `RFS_RANVIER` (see Environment Variables) turns it off.
- **Notes `check` may print:**
  - `ranvier: the first analysis is under way (<k> of <n> projects built); hazards are not shown yet`
  - `ranvier: the analysis is still running after 30 s; hazards are not shown`
  - `ranvier: <project> has errors; its hazards are shown once they are fixed`
- **Why text:** `rfs ranvier` prints lines, one fact per line, with a legend in its usage and in the `rfs_ranvier` description; see [the format study](research/2026-11-30-ranvier-graph-format-study.md). Sample:

  ```text
  $ rfs ranvier at Hazards.fs:16
  Hazards.fs
  16:5 set y in twoWrites [top] -> effect at line 13
    RVR002 violated: Unbatched writes: if `x` and `y` both change, the effect at line 13 runs twice and sees the state in between. Wrap the writes in `batch`.

  $ rfs ranvier find loop
  Hazards.fs
  6:20 signal loop at-init
    read by: effect at line 7
    set by: 7:46 looper
  ```
- **Cost:** the daemon's own figures are in `results/reactive/rfs.md` (measured there). The LSP server's startup cost is in `results/reactive/cache.md`, and its edit latency in `results/reactive/cost-gate.md`.

---

## 6. MCP Tool Reference

All 10 MCP tools auto-sync changed files from disk and reuse the persistent workspace daemon.

| MCP Tool | Required Params | Optional Params & Defaults | Output |
| :--- | :--- | :--- | :--- |
| `rfs_check` | *(none)* | `file`, `project`, `severity` (`"warning"`, or `"error"` / `"all"`), `downstream` (`true`), `ranvier` (`true`; `false` leaves out the Ranvier hazards and skips the wait for the analysis) | Sorted diagnostics `relPath:line:col severity code: message` + summary line: `N errors, M warnings (checked P project(s), F file(s) in Tms; rechecked D declaration(s) and K file(s), the rest unchanged)`. When a project failed to load, a `project-load-failed <project>: <cause>` line per project and the summary `incomplete: K project(s) failed to load; N errors, M warnings in the rest (...)`. |
| `rfs_symbol` | `file`, `line` | `column` (1-based), `symbol` (identifier/operator name; scans ±5 lines, disambiguates ties by closest `column` or first match) | `symbol`, `type`, optional `doc`, `definition`, `typeDefinition`, `implementations`. |
| `rfs_references` | `file`, `line` | `column`, `symbol`, `mode` (`"all"`, `"uses"`, `"incoming"`, `"outgoing"`, `"supertypes"`, `"subtypes"`), `maxResults` (`100`, max `500`) | Grouped cross-project uses and/or incoming/outgoing calls with line snippets; `supertypes` and `subtypes` give the type hierarchy to 5 levels, one indented row per type. |
| `rfs_search` | *(none)* | `query`, `file`, `maxResults` (`50`, max `500`) | Hierarchical syntax outline (if `file` is given) or workspace-wide symbol search. |
| `rfs_rename` | `file`, `line`, `newName` | `column`, `symbol`, `apply` (`true`; set `false` for dry-run preview) | Touched file count, edited locations, and immediate post-rename diagnostic summary. |
| `rfs_fix` | `file`, `line` | `column`, `symbol`, `apply` (string: the number or title of a listed action; omit to list) | Numbered code actions with kind, title and edit count; with `apply`, the edits are written to disk and the compiler errors re-checked. |
| `rfs_types` | `file` | `lines` (`"10-40"`, 1-based inclusive; whole file when omitted) | One row per inferred type or parameter name, at most 300. |
| `rfs_format` | `file` | `lines`, `check` (`false`; `true` reports without writing) | `formatted <path>: <n> edit(s)`, or with `check` `<path> would change` / `<path> is formatted`. Needs Fantomas. |
| `rfs_status` | *(none)* | `reload` (`false`) | Workspace root/ID, daemon PID/RAM, project load status, `ProjectGraph` counters, and a `ranvier:` line (`on`, `nocache` or `off`, projects analysed, files from the cache). |
| `rfs_ranvier` | `action` (`status`, `graph`, `at`, `find`, `hazards`) | `file` (required for `at`), `project`, `line`, `column`, `name` (`find`), `max` (`graph`), `code` (`hazards`), `all` (`hazards`) | Text lines, one fact per line, with a legend; see [the format study](research/2026-11-30-ranvier-graph-format-study.md). |

---

## 7. Daemon Lifecycle, Workspace Routing & Environment Variables

### Workspace Resolution

When `--workspace` is omitted, `rfs` walks upward from the target file (or working directory) stopping at the `.git` file or directory boundary:
- Prefers the outermost directory inside the git repo containing `*.slnx` or `*.sln`.
- Otherwise falls back to the `.git` root (so every `git worktree` gets its own isolated workspace ID and daemon).
- Outside a git repository, falls back to the outermost `.fsproj` directory or the starting directory.

Override auto-discovery with a semicolon- or comma-separated list of project paths in `RFS_PROJECTS` when needed.

### Environment Variables

| Variable | Default | Purpose |
| :--- | :--- | :--- |
| `RFS_STATE_DIR` | `%LOCALAPPDATA%\ranvier-fsharp\rfs-agent` (Windows) or `$XDG_RUNTIME_DIR` / `/tmp/ranvier-fsharp/rfs-agent-<uid>` | Directory storing daemon leases, process records, and lock files. Override in CI or tests to isolate daemons. |
| `RFS_IDLE_TIMEOUT_SECONDS` | `1800` (`30` minutes) | Seconds without CLI/MCP activity or active MCP leases before the daemon exits cleanly. |
| `RFS_PROJECTS` | *(unset)* | Explicit `;`- or `,`-delimited list of `.fsproj` paths to load instead of `WorkspacePeek`. |
| `RFS_RANVIER` | `on` | `on`, `nocache` (no cache read or write) or `off` (no analysis). Read when the daemon starts, so a change needs `rfs daemon kill` (ask the user first). The analysis runs only for projects whose references include `Ranvier.dll`; its cache is `<workspace>/.ionide/ranvier/rfs/`, with a `.gitignore` holding `*`. |

---

## 8. Process Monitor (`rfs tui` · `rfs monitor` · `rfs top`)

Agents start `rfs` daemons, `rfs mcp` servers and `ranvierautocomplete` language servers, and each one can hold hundreds of megabytes. When an agent session ends without stopping them, they stay behind. `rfs tui` shows all of them live: kind, PID, parent, CPU, memory, I/O, idle time, uptime and workspace. A details pane shows the selected process's command line and log tail, plus a daemon's loaded projects and files. `rfs monitor` and `rfs top` are the same command.

```text
 rfs monitor  3 running · 1.1G · CPU 0.4% · 1 flagged · 1 to clean   │ auto-clean on · every 1s · sample 30 ms
╭─┤processes 3├─────────────────────────────────────────────────────────────────────────┤sort state ↓├───╮
│KIND   PID    PARENT              CPU%  MEM    IDLE   STATE                   ↓WORKSPACE                │
│lsp    20412  4410 exited         0.0   310M   ≥41m   clean: parent gone       —                        │
│mcp    18800  claude 17020        0.0   95M    ≥3m    check: older rfs build   work\repo-two            │
│daemon 21044  detached            0.2   702M   12s    ok                       work\repo-one            │
```

The example is illustrative. **Auto-clean** acts only on certain findings, and checks each one again just before acting:

- a record or lease in the state directory (`%LOCALAPPDATA%\ranvier-fsharp`, or `$RFS_STATE_DIR`) whose process exited, or whose PID another process now holds. The record is deleted; that other process is never touched.
- an `rfs mcp` or `ranvierautocomplete` whose client exited. Both talk over stdin/stdout, so nothing can reach them again; they are stopped.
- a temp file left behind by an interrupted record write.

**Flagged** rows (yellow) are judgment calls left to you: a daemon or MCP server started from a different rfs build, a daemon still running a minute past its own idle timeout, a record not refreshed in four heartbeat intervals, or (on Linux) a server re-parented to init. `k` stops the selected process: a daemon gets its `shutdown` request, then a kill after 5 s. `c` stops every flagged process. Both ask first. `a` or `--no-auto-clean` turns auto-clean off.

Watching keeps nothing alive. A daemon does not count the monitor's pings, or the `monitor` request that reads its counters, as use, so its idle clock keeps running (daemons from rfs 0.1.4 on). The monitor reads counters only from daemons built from its own rfs, because older daemons would count the request.

| Key | Action |
| :--- | :--- |
| ↑ ↓ PgUp PgDn Home End, mouse | Select a process |
| `s` / `r` / click a heading | Sort / reverse |
| `k` | Stop the selected process |
| `c` | Stop every flagged process |
| `a` | Auto-clean on / off |
| `/` | Filter by kind, PID, state, parent, workspace or command line |
| `+` / `-` | Poll interval, 250–10000 ms (default 1000; `--interval-ms`) |
| `p` or Space / `u` | Pause / sample now |
| `?` / `q` or Ctrl+C | Help / quit |

Scripts and agents cannot drive a terminal UI, so use one snapshot instead:

```bash
rfs top --once            # one table, ASCII only
rfs top --once --json     # one JSON snapshot
rfs top --once --clean    # apply auto-clean too, and print what it removed
```

With redirected input or output, `rfs tui` prints one snapshot. `rfs tui --render=120x36` draws one frame of live data as text, with auto-clean off, to check the layout without a terminal. Windows and Linux report parents, command lines and I/O. macOS reports neither parents nor I/O, so nothing is stopped automatically there. Linux re-parents orphans to init, so an orphaned stdio server is flagged rather than stopped.

---

## 9. Troubleshooting

- **`projects: 0 loaded, N failed` on a fresh clone**: Run `dotnet restore` (or one initial `dotnet build`), then run `rfs status --reload`.
- **Newly added `.fs` file or NuGet package is not recognized**: Call `rfs status --reload` (`rfs_status(reload=true)`) after saving `.fsproj` or `Directory.Packages.props`.
- **Wrong worktree analyzed**: Ensure file paths point inside the active git worktree or pass `--workspace <worktree-root>`.
- **Multiple or stale daemons after an abrupt kill**: Run `rfs daemon status` to inspect active leases and `rfs daemon reap` to clean dead leases and orphaned MCP processes safely without disturbing unrelated live processes.
- **Upgrading `Ranvier.FSharp.Agent`**: Run `dotnet tool update -g Ranvier.FSharp.Agent`. Running daemons built from an older `rfs.dll` are automatically replaced on the next command via binary-stamp mismatch detection.

---

## Acknowledgements

ranvier-fsharp builds on the work of the [Ionide](https://ionide.io) maintainers and contributors. Its language server surface, protocol handling, workspace loading, analyzers and code actions are largely based on and adapted from [FsAutoComplete (FSAC)](https://github.com/ionide/FsAutoComplete) (Apache-2.0), with [Ionide.LanguageServerProtocol](https://github.com/ionide/LanguageServerProtocol), [Ionide.ProjInfo](https://github.com/ionide/proj-info) and [ionide-vscode-fsharp](https://github.com/ionide/ionide-vscode-fsharp) (MIT). The full credits are in the repository's [Acknowledgements & Attribution](https://github.com/ranvier-org/ranvier-fsharp#acknowledgements--attribution), and the upstream notices in [THIRD-PARTY-NOTICES.md](https://github.com/ranvier-org/ranvier-fsharp/blob/main/THIRD-PARTY-NOTICES.md), which every package carries.

## License

[MIT](https://github.com/ranvier-org/ranvier-fsharp/blob/main/LICENSE), copyright (c) 2026 Shayan Habibi.
