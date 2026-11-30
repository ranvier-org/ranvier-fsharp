# `rfs` — Agent Operational Reference

`rfs` is a persistent declaration-incremental F# compiler daemon exposed as MCP tools (`rfs_*`) and CLI commands (`rfs <cmd>`).

## Loop Discipline

1. Use `rfs` as the inner loop for reading types, finding references, renaming symbols, and checking compiler errors after edits.
2. Save edited files to disk before calling `rfs` (the daemon reads disk files by stamp/hash, not unsaved editor buffers).
3. Reserve `grep`/text search for non-F# files, comments, and string literals.
4. Run `dotnet build` and unfiltered `dotnet test` once as the final acceptance gate (and whenever running compiled tests/binaries is required).

## Addressing Symbols

- All `line` and `column` values are **1-based**.
- Pass `line` + `symbol` (`--symbol <name>`) instead of counting character columns; the resolver searches ±5 lines for the identifier or operator.
- If `symbol` appears multiple times on the same line, add `column` (`--col <n>`) to pick the nearest match.

## Operations

| Task | MCP Tool & Args | CLI Equivalent | Notes / Defaults |
| :--- | :--- | :--- | :--- |
| Type-check after edits | `rfs_check(file?, project?, severity?, downstream?, ranvier?)` | `rfs check [<file\|proj>] [--errors-only\|--all] [--no-downstream] [--no-ranvier] [--fail-on-error]` | Default `severity="warning"`, `downstream=true`, `ranvier=true`. In a project that references Ranvier, violated hazards appear as `warning RVR00n` rows; `ranvier=false` / `--no-ranvier` leaves them out. CLI exits `1` on errors only with `--fail-on-error`, and always when a project failed to load. |
| Type signature & definition | `rfs_symbol(file, line, symbol?, column?)` | `rfs symbol <file> <line> [--symbol <name>] [--col <n>]` | Returns inferred type, XML doc, definition, type definition, implementations. |
| References & callers | `rfs_references(file, line, symbol?, column?, mode?, maxResults?)` | `rfs refs <file> <line> [--symbol <name>] [--uses-only\|--incoming\|--outgoing\|--supertypes\|--subtypes] [--max <n>]` | `mode` ∈ `all` (default), `uses`, `incoming`, `outgoing`, `supertypes`, `subtypes`. The last two walk the type hierarchy up or down, 5 levels. Run after `check` has 0 upstream errors. |
| Outline or workspace search | `rfs_search(query?, file?, maxResults?)` | `rfs search [<query>] [--file <f>] [--max <n>]` | Set `file` for syntax outline; omit `file` to search all loaded projects. |
| Semantic rename | `rfs_rename(file, line, newName, symbol?, column?, apply?)` | `rfs rename <file> <line> [<old>] <newName> [--symbol <name>] [--dry-run]` | Default `apply=true` (CLI) / MCP. Preview first with `apply=false` / `--dry-run`. |
| Code actions (quick fixes) | `rfs_fix(file, line, column?, symbol?, apply?)` | `rfs fix <file>:<line> [--symbol <name>] [--apply <n\|title>]` | Without `apply` it lists numbered actions; with it, the edits are written and the compiler errors re-checked. |
| Inferred types of a file | `rfs_types(file, lines?)` | `rfs types <file> [--lines <a>-<b>]` | One row per binding or parameter, at most 300. `lines` is `"10-40"`. |
| Format with Fantomas | `rfs_format(file, lines?, check?)` | `rfs format <file> [--lines <a>-<b>] [--check]` | Writes to disk; `check=true` / `--check` only reports and the CLI exits `1` if the file would change. Needs `dotnet tool install fantomas`. |
| Daemon / workspace health | `rfs_status(reload?)` | `rfs status [--reload] [--json]` | Ordinary requests pick up changes to solution membership, explicit compile items, and files matched by project-local compile globs. Use `--reload` to force project reevaluation after restoring dependencies. |
| Ranvier reactive graph | `rfs_ranvier(action, file?, project?, line?, column?, name?, max?, code?, all?)` | `rfs ranvier status\|graph\|at\|find\|hazards ...` | `action` is `status`, `graph`, `at`, `find` or `hazards`. Text output. `RFS_RANVIER=on\|nocache\|off` is read at daemon start. |
| Reap stale processes | — | `rfs daemon reap` | Safely cleans dead leases and orphaned MCP processes; ask user before `rfs daemon kill`. |
| List every rfs / ranvierautocomplete process | — | `rfs top --once [--json] [--clean]` | Read-only unless `--clean`, which removes only dead records and stdio servers whose client exited. `rfs tui` is the interactive view for people; agents use `--once`. |

## Mandatory Guardrails

- **Read the last line of `check`**: `N errors, M warnings (…)` covers every project. `incomplete: K project(s) failed to load; …` means the diagnostics cover only the projects that loaded: read the `project-load-failed <project>: <cause>` lines above it, fix the cause, then `rfs_status(reload=true)`. A workspace without F# projects is an error.
- **Check before `references`/`rename`**: Upstream parse or type errors can suppress symbol resolution and yield incomplete reference sets. Fix errors shown by `check` first.
- **Fresh checkout with `failed > 0`**: If `status` reports failed project loads (missing `project.assets.json`), run `dotnet restore` (or one `dotnet build`) and then `rfs_status(reload=true)`.
- **Git worktrees**: Each git worktree is an isolated daemon boundary. Pass file paths inside the active worktree (or `--workspace <worktree-root>`).
- **Mismatched daemon binaries**: Binary stamp mismatches replace old daemons automatically; never `kill` another session's daemon unless instructed by the user.
