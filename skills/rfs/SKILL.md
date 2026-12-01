---
name: rfs
description: Use when reading, navigating, editing, refactoring, or type-checking F# (.fs, .fsi, .fsproj, .slnx) code, or before running dotnet build, dotnet test, or grep to check F# types, callers, or compiler diagnostics.
license: MIT
---

Use `rfs` as the F# semantic inner loop. Run `dotnet build` and unfiltered `dotnet test` once as the final gate.

## Interfaces
- **MCP (preferred for edits):** `rfs_check`, `rfs_symbol`, `rfs_references`, `rfs_search`, `rfs_rename`, `rfs_status`, `rfs_ranvier` (`action`: `status`, `graph`, `at`, `find`, `hazards`), `rfs_fix`, `rfs_types`, `rfs_format`.
- **CLI (lowest token cost):** `rfs check`, `rfs symbol`, `rfs refs`, `rfs search`, `rfs rename`, `rfs status`, `rfs ranvier`, `rfs fix`, `rfs types`, `rfs format`.

## Addressing
Lines and columns are 1-based. Pass `line` + `symbol` (`--symbol <name>`) instead of counting columns; pass `column` (`--col <n>`) to disambiguate ties on a line.

## Loop
1. Read types (`rfs_symbol`), uses (`rfs_references`), and declarations (`rfs_search`); reserve `grep` for prose, config, and literals.
2. Save `.fs`/`.fsi` edits to disk, then run `rfs_check` — referencing projects re-check in memory.
3. Run `rfs_check` clean before `rfs_references` or `rfs_rename`; preview renames with `apply=false` (`--dry-run`) before `apply=true`.
4. Run an ordinary check after adding a project to a solution or a source file to a project. Call `rfs_status(reload=true)` to force reevaluation after a dependency restore.
5. Pass worktree-local paths (or `--workspace <dir>`) in git worktrees; ask before `rfs daemon kill`.
6. In a project that references Ranvier, `rfs_check` lists reactive hazards as `warning RVR001`, `RVR002` and `RVR003` rows. Read them as findings; `check --no-ranvier` leaves them out for one check. Use `rfs_ranvier` (`at`, `find`, `hazards`) to see the writers, readers and wakes behind one. `RFS_RANVIER=off` turns the analysis off; it is read at daemon start, so ask before `rfs daemon kill`.
7. Apply compiler and analyzer quick fixes with `rfs_fix`: list first, then pass `apply` (`--apply`) with the number or title. It re-checks after writing.
8. Read inferred types of a file or line range with `rfs_types` (`--lines a-b`) instead of hovering each binding.
9. Walk a type's hierarchy with `rfs_references` `mode` `supertypes` or `subtypes` (`rfs refs --supertypes|--subtypes`).
10. Format with `rfs_format` (`rfs format`); `check=true` (`--check`) only reports. It needs Fantomas on the machine.
11. Finish with one clean `dotnet build` and unfiltered `dotnet test`.
