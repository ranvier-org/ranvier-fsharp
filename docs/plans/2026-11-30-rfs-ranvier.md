# rfs: the Ranvier analysis and the editor's other features for agents: implementation plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** `rfs check` reports the RVR hazards the editor shows, `rfs ranvier` / `rfs_ranvier` answer the graph questions (PR 1), and rfs gains fix, types, type hierarchy and format (PR 2).

**Architecture:**
- **One analysis.** The rfs daemon's `SemanticEngine` hosts the server's own `ReactiveService` on its `GraphHost` and `Workspace`. It starts the service once a load finds a project that references `Ranvier.dll`, with a 100 ms quiet period and its own cache folder.
- **Following the disk.** After every disk sync the engine calls the service's new `Changed(paths)` with the changed sources.
- **Answers.** A check waits for the service to go idle, then adds each reported project's violated hazards as warnings. The `rfs ranvier` actions answer from `GraphExport` and `RanvierHints`.
- **Loading.** Every function that names an `Rfs.Reactive` type sits in two `NoInlining` modules, so a workspace without Ranvier never loads `Rfs.Reactive.dll`.

**Tech stack:** F# 10, the FCS fork, Expecto, ModelContextProtocol, System.Text.Json (daemon wire) and Newtonsoft (`GraphExport` arguments).

**Spec:** `docs/specs/2026-11-30-rfs-ranvier-and-agent-tools-design.md`

## Global Constraints

- **Default:** the analysis runs for projects whose `-r:` options include `Ranvier.dll`, directly or transitively. This is `ReactivePlan.referencesRanvier`'s test.
- **`RFS_RANVIER`,** read once when the engine is constructed:
  - `on`, or unset: the analysis with its cache;
  - `nocache`: the analysis, with no cache read or written;
  - `off`: no service, and `Rfs.Reactive` is never loaded.
- **Quiet period:** 100 ms in rfs. The server keeps 500 ms through the parameter's default.
- **Wait budget:** 30 s.
- **The notes, verbatim:**
  - `ranvier: the first analysis is under way (<k> of <n> projects built); hazards are not shown yet`
  - `ranvier: the analysis is still running after 30 s; hazards are not shown`
  - `ranvier: <project> has errors; its hazards are shown once they are fixed`, where `<project>` is the project file's name without extension.
- **Hazard lines:** `<relative path>:<line>:<col> warning <RVR00n>: <message on one line>`, with a 1-based line and column.
  - They count in the warnings total, and `--errors-only` hides them.
  - The exit code is unchanged.
  - Every other line of `rfs check` keeps its current shape.
- **Cache folder:** `<workspace root>/.ionide/ranvier/rfs/`, with none under `nocache` or `off`.
- **Assembly loading:**
  - A function whose body names an `Rfs.Reactive` type lives in `RanvierAgent` or `RanvierCommands` and carries `[<MethodImpl(MethodImplOptions.NoInlining)>]`.
  - Its signature names only Rfs.Server, Rfs.Checker, BCL and System.Text.Json types.
  - The engine calls one only while it holds a service.
- **The editor is unchanged.** `Server.fs` passes neither new constructor argument and never calls `Changed`.
- **Tests:** in `tests/Rfs.Agent.Tests`, except Task 1's server test.
  - They run on temporary copies of `tests/fixtures/ReactiveApp` (or `Tiny`), built with `Fixtures.build`.
  - Every path is built with `Path.Combine`, because CI runs on Linux.
  - Each test file is `testSequenced`.
- **Build:** `dotnet build RanvierFSharp.slnx -c Release "-p:FickleFcsDir=C:\wk\ranvier-release\fickle-fsharp\artifacts\bin\FSharp.Compiler.Service\Release\net10.0\"`.
- **Test:** `dotnet run --project tests/<X>.Tests -c Release --no-build "-p:FickleFcsDir=…" -- --filter-test-list <name> --summary`.
  - Take the heavy-test lock first: write a tag to `%TEMP%\rfs-heavy-test.lock` when it is empty, and clear it afterwards.
- **Commits:**
  - Conventional commits, with scopes from `[a-z0-9._/-]` only: `feat(agent)`, `feat(server)`, `docs(agent)`, `test(agent)`.
  - Commit with `git commit -F <file>`, ending in `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
  - No version edits.
- **Tool count:** seven MCP tools after PR 1, ten after PR 2.

## Review Focus

1. **A check right after a reload.** Every graph is replaced, so the first-walk rule applies again. The check returns, and never reports the old graph's hazards. *Test in Task 3.*
2. **A source file linked into two projects.** Each hazard is printed once. *Test in Task 3, on `RanvierAgent.distinct`.*
3. **`rfs status --reload` while a walk is held.** After the release, the hazards appear and each project shows once in `rfs ranvier status`. *Test in Task 4.*
4. **The daemon's idle shutdown during a walk.** Disposing the engine while a walk is held returns within 10 s. *Test in Task 2.*
5. **An analysed project that references another.** The warm start's cache keys for the referencing project hit. *Checked by measurement 17 on ranvier-fsharp, where most projects reference `Rfs.Checker`. A fixture of its own is left for later.*

## Before Task 1

- Rebase onto `origin/main`, if this hasn't been done.
- Open the issue: `gh issue create -R ranvier-org/ranvier-fsharp`, titled "rfs: report Ranvier hazards and answer graph questions". The PR body says `Closes #<n>`.

---

## PR 1: the Ranvier analysis

### Task 1: The service's quiet period, `Changed`, and a shared Ranvier test

**Files:**
- Create: `src/Rfs.Server/RanvierReference.fs`, before `Reactive.fs` in `Rfs.Server.fsproj`
- Modify: `src/Rfs.Server/Reactive.fs`: `ReactivePlan.referencesRanvier`, the `ReactiveService` constructor, a new member
- Test: `tests/Rfs.Server.Tests/ReactiveServiceTests.fs`

**Interfaces:**
- Produces:
  - `module internal Rfs.Server.RanvierReference`, with `ofGraph: ProjectGraph -> bool`. It holds today's body of `ReactivePlan.referencesRanvier`, which now calls it. The file names no `Rfs.Reactive` type and holds no module-level value, so calling it loads nothing.
  - `ReactiveService(host, workspace, documents, onGraph, cacheDir, ?quietFor: TimeSpan)`, defaulting to 500 ms. `quietFor` replaces the `let` at `Reactive.fs:408`.
  - `member internal Changed(paths: string list) : unit`. Any thread. It posts to the graph thread, and does nothing once the service is disposed. For each path that is not a signature file, and for each graph in `workspace.OwnersNow path` that is attached:
    - if `TrySettledDiagnostics` gives a result, `offer graph path (identityOf graph path)`;
    - else `offerWhenSettled graph path`.

- [ ] **Step 1: Write the failing test.** Test `"Changed offers a promoted file whose edit only moved lines"`:
  1. Start a session on `appDir` with the analysis off.
  2. Build a service directly, as `"a graph's consumer runs on the reactive worker"` does, with `quietFor = TimeSpan.FromMilliseconds 100.`.
  3. `QueueAll`, then `idle`.
  4. Note the RVR002 line at `@w2` from `RanvierDiagnostics.ofGraph`.
  5. `graph.Promote hazardsPath`.
  6. Write the file back with a blank line inserted after line 4, then call `Workspace.FilesChanged [hazardsPath, FileChangeType.Changed]` and `service.Changed [hazardsPath]`, then `idle`.
  7. Expect the RVR002 hazard at the old line + 1, and none at the old line.
- [ ] **Step 2: Run it and see it fail.** The build fails: `Changed` and `quietFor` are not defined.
- [ ] **Step 3: Implement** `RanvierReference.fs`, the constructor parameter and `Changed`.
- [ ] **Step 4: Run it and see it pass.** Run the `ReactiveService` tests: `--filter-test-list ReactiveService`. All pass, the earlier ones unchanged.
- [ ] **Step 5: Commit** with `feat(server): a quiet-period parameter and Changed on the Ranvier service`.

### Task 2: The engine starts and stops the analysis

**Files:**
- Create: `src/Rfs.Agent/RanvierAnalysis.fs`, after `WorkspaceFiles.fs` in `Rfs.Agent.fsproj`
- Modify: `src/Rfs.Agent/SemanticEngine.fs`
- Test: create `tests/Rfs.Agent.Tests/ReactiveWorkspace.fs` (helpers) and `tests/Rfs.Agent.Tests/RanvierTests.fs`, registered in that order before `Program.fs`

**Interfaces:**
- Produces, in `RanvierAnalysis.fs`:
  - `[<RequireQualifiedAccess>] type internal RanvierMode = On | NoCache | Off`.
  - `module internal RanvierMode`:
    - `parse: string -> RanvierMode`. It trims and ignores case. `"off"` gives Off, `"nocache"` gives NoCache, and anything else, null included, gives On.
    - `fromEnvironment: unit -> RanvierMode`.
    - `name: RanvierMode -> string`, giving `"on"`, `"nocache"` or `"off"`.
  - `type internal HazardLine = { Path: string; Line: int; Column: int; Code: string; Message: string }`: a full path, with a 1-based line and column.
  - `module internal RanvierAgent`, every function `NoInlining`:
    - `start: GraphHost -> Workspace -> Documents -> onGraph: (unit -> unit) -> cacheDir: (unit -> string option) -> quietFor: TimeSpan -> ReactiveService`. It constructs the service, adapting `onGraph` to `ProjectGraph -> ReactiveGraph -> unit`. It does not post `QueueAll`.
    - `firstGraphs: ReactiveService -> Workspace -> struct (int * int)`: `(built, total)`, where `total` counts `workspace.Projects` that satisfy `RanvierReference.ofGraph`, and `built` counts those whose `GraphOf` has a graph.
- Produces, on `SemanticEngine`:
  - The constructor: `SemanticEngine(workspaceRoot: string, ?explicitProjects: string list, ?ranvier: RanvierMode)`, defaulting to `RanvierMode.fromEnvironment ()`.
  - `member _.RanvierMode: RanvierMode`.
  - `member internal _.Ranvier: ReactiveService option`, for tests and Tasks 3–4.
  - `member internal _.HoldWalks(gate: ManualResetEventSlim) : unit`. It is kept and passed to `service.HoldWalks` when the service starts, or at once if one exists.
  - `member internal _.FirstGraphs: struct (int * int)`: `RanvierAgent.firstGraphs` while a service exists, else `(0, 0)`.
- Behaviour:
  - **Documents:** the engine makes one `Documents(host)` for the service. No document is ever opened in it, so the service's `watch` effect finds nothing.
  - **After every load and reload** in `loadCoreAsync`, when the mode is not Off:
    - with no service and some project satisfying `RanvierReference.ofGraph`: start one (`cacheDir` is `.ionide/ranvier/rfs` under On, `None` under NoCache), apply any held gate, then post `QueueAll`;
    - with a service: post `QueueAll`.
  - **Constructor:** `workspace.OnLoaded` calls `service.Loaded graph` while a service exists, and bumps the stamp either way.
  - **`onGraph`** bumps the same stamp (`Interlocked`).
  - **`syncDiskCoreAsync`** gathers the `.fs`/`.fsi` files it found changed or created, the `added` sources included. After promoting, it calls `service.Changed` with them when that list is non-empty.
  - **`Dispose`** disposes the service first.

- [ ] **Step 1: Write the helpers.** In `ReactiveWorkspace.fs`:
  - `copyReactiveApp: unit -> string`: the fixture without `bin`/`obj`, plus the repo's `global.json` and a `.git` folder, as `copyMultiTemp` does.
  - `copyTiny: unit -> string`.
  - `markerLine: path: string -> marker: string -> int`: the 1-based line that holds `// <marker>`.
  - `hazardLines: text: string -> code: string -> int list`: the lines of every `warning <code>:` row.
  - `untilBuilt: SemanticEngine -> Task`: polls `engine.FirstGraphs` every 200 ms until `built = total` and `total > 0`, failing after 120 s.
- [ ] **Step 2: Write the failing tests.**
  - `RanvierMode.parse` maps `null`, `""`, `"on"`, `" OFF "`, `"nocache"` and `"bogus"` as the constraints say.
  - On a ReactiveApp copy under `NoCache`, `EnsureLoadedAsync` leaves `Ranvier` set.
  - On a Tiny copy, `Ranvier` is None, and no `.ionide` folder exists after a check.
  - On a ReactiveApp copy under `Off`, `Ranvier` is None, and no `.ionide` folder exists after a check.
  - **Review Focus 4:** with `HoldWalks` set before the load, and `untilBuilt` not awaited, `Dispose` returns within 10 s. Release the gate in `finally`.
- [ ] **Step 3: Run them and see them fail** to build.
- [ ] **Step 4: Implement.**
- [ ] **Step 5: Run them and see them pass.** Run `--filter-test-list Ranvier`, then the whole `SemanticEngine` list, which must be unchanged.
- [ ] **Step 6: Commit** with `feat(agent): the daemon runs the Ranvier analysis for projects that reference Ranvier`.

### Task 3: Hazards in `rfs check`

**Files:**
- Modify: `src/Rfs.Agent/RanvierAnalysis.fs`, `SemanticEngine.fs`, `Daemon.fs` (`check`), `Cli.fs` (`check`), `McpServer.fs` (the `rfs_check` schema)
- Test: `tests/Rfs.Agent.Tests/RanvierTests.fs`

**Interfaces:**
- Consumes `RanvierAgent.firstGraphs` and `ReactiveService.Idle()`.
- Produces, in `RanvierAgent`:
  - `hazards: ReactiveService -> ProjectGraph -> HazardLine list`: `RanvierDiagnostics.ofGraph` of the project's graph, `[]` with none. Each is converted with line = `Start.Line + 1` and column = `Start.Character + 1`.
  - `distinct: HazardLine list -> HazardLine list`, keyed on the full path (ignoring case), line, column and code. It is pure.
- Produces `[<RequireQualifiedAccess>] type internal AnalysisState = Ready | FirstWalk of built: int * total: int | StillRunning`.
- Changes the engine:
  - `CheckAsync` and `CheckDetailedAsync` gain a last parameter `?ranvier: bool`, default true.
  - Each target branch of `CheckDetailedAsync` now yields `(ProjectGraph * FSharpDiagnostic[]) list`, plus the single file when one file is reported alone. One shared tail formats them.
  - `formatDiagnostics` gains `(hazards: HazardLine list) (notes: string list)`:
    - hazard rows sort with the warnings by path, line and column, and obey `maxSevRank`;
    - notes print after the diagnostics and before any `project-load-failed` line, only when `maxSevRank >= 1`.
- Wait rule, in a private `awaitAnalysis`. It runs only when `ranvier` is true, a service exists, and a reported project satisfies `RanvierReference.ofGraph`:
  - `built < total` gives `FirstWalk`, with no wait;
  - else `Task.WhenAny(service.Idle(), Task.Delay(30 s, ct))` gives `Ready`, or `StillRunning` if the delay wins.
- Under `Ready`, for each reported project that satisfies `RanvierReference.ofGraph`:
  - with an error among its diagnostics: a note instead of its hazards (in the one-file case, the file's errors decide);
  - otherwise its hazards, filtered to the one file when one is reported.
  Then `distinct`.
- Wiring:
  - The daemon reads `"ranvier"` (default true).
  - The CLI's `check` takes `--no-ranvier`.
  - `rfs_check`'s schema gains `"ranvier":{"type":"boolean","description":"Report Ranvier hazards (default true)"}`.

- [ ] **Step 1: Write the failing tests.** Run them on a ReactiveApp copy under `NoCache`, after `untilBuilt`. Check `Hazards.fs` with `downstream = false`.
  - **Design test 1:**
    - RVR002 is at `markerLine "@w2"` and RVR003 at `markerLine "@deadWrite"`.
    - After a blank line is written after line 4: RVR002 is at the old line + 1 and not at the old line.
    - After the `@deadWrite` line is deleted: one RVR003 fewer.
    - The summary's warning count includes the hazard rows.
  - **Design test 1a:** on a fresh copy, `HoldWalks` is set before the load. The check returns within 10 s, holds the first-walk note with `0 of 1`, and no RVR row. Release the gate, `untilBuilt`, and the next check shows RVR002.
  - **Design test 2:** with `ranvier = false`, no RVR row and no `ranvier:` note. With `"error"` severity, no RVR row and no note, yet the warning count still includes the hazards.
  - **Design test 3:** after `let broken: int = "x"` is appended to `Program.fs`, a workspace check holds the has-errors note for `ReactiveApp` and no RVR row.
  - **Design test 4:** on two Tiny copies, an `On` engine's check text equals an `Off` engine's, once the `in <n>ms` of the last line is replaced by a placeholder in both.
  - **Review Focus 1:** `StatusText(true, 0)`, which reloads first, then a check at once. It returns within 35 s. Either it holds the first-walk note, or every RVR002 row is at the current `@w2` line.
  - **Review Focus 2:** `distinct` keeps one of two lines that differ only in the path's case.
- [ ] **Step 2: Run them and see them fail.**
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run them and see them pass,** then run the `SemanticEngine` and `CheckReport` lists.
- [ ] **Step 5: Commit** with `feat(agent): rfs check reports the Ranvier hazards`.

### Task 4: The `ranvier` daemon op and the `rfs status` line

**Files:**
- Create: `src/Rfs.Agent/RanvierCommands.fs`, after `RanvierAnalysis.fs`
- Modify: `src/Rfs.Agent/SemanticEngine.fs`, `Daemon.fs`
- Test: `tests/Rfs.Agent.Tests/RanvierTests.fs`

**Interfaces:**
- Produces, in `RanvierCommands.fs`:
  - `type internal GraphQuery = { File: string option; Project: string option; MaxNodes: int option; HazardsOnly: bool; Json: bool }`
  - `type internal DetailsQuery = { File: string; Line: int; Column: int option; Symbol: string option; Kind: string option }`
  - `module internal RanvierCommands`, every function `NoInlining`:
    - `counts: ReactiveService -> Workspace -> struct (int * int * int * int)`: analysed projects, those built, `CacheHits`, and the analysed projects' implementation files.
    - `statusJson: ReactiveService -> Workspace -> stamp: int -> JsonObject`: the wire `Status`, re-parsed into System.Text.Json.
    - `statusText: ReactiveService -> Workspace -> stamp: int -> string`: one line per project, `  <name>: built|not built, complete|incomplete, <n> nodes, <w> writes`.
    - `graph: ReactiveService -> Workspace -> stamp: int -> GraphQuery -> Result<string, string>`.
    - `details: ReactiveService -> Workspace -> stamp: int -> DetailsQuery -> Result<string, string>`.
    - `hints: ReactiveService -> Workspace -> path: string -> lines: (int * int) option -> Result<string, string>`.
- Produces, on `SemanticEngine`, each a `Task<Result<string, string>>` that takes the lock, syncs with the focus file, then applies the check's wait rule. Under `FirstWalk` or `StillRunning` the answer starts with `ranvier: the graph may be behind (<reason>)`.
  - `RanvierStatusAsync(json: bool, ct)`
  - `RanvierGraphAsync(query: GraphQuery, ct)`
  - `RanvierDetailsAsync(query: DetailsQuery, ct)`
  - `RanvierHintsAsync(file: string, lines: (int * int) option, ct)`

  The engine answers without calling `RanvierCommands` in two cases:
  - Mode Off: `Ok "ranvier: off (RFS_RANVIER=off); nothing to show"`.
  - No service: `Ok "ranvier: no loaded project references Ranvier; nothing to show"`.
- `StatusJson` gains `"ranvier"`: `{ mode, analysed: bool, stamp, projects (as statusJson), cacheHits, files }`. With no service, it holds `mode` and `analysed: false` only.
- `StatusText` gains one line before `incremental:`:
  - `ranvier: <mode>; <a> projects analysed (<b> built); <h> of <f> files from the cache`;
  - `ranvier: on; no loaded project references Ranvier`;
  - `ranvier: off (RFS_RANVIER=off)`.

  `nocache` prints its mode and leaves out the cache clause.
- The daemon op `"ranvier"` reads `action` (`status|graph|details|hints`), `file`, `project`, `line`, `column`, `symbol`, `kind`, `maxNodes`, `hazardsOnly`, `json`, `startLine` and `endLine`. A missing or unknown action, or a missing argument, gives `ok: false`, with an error that names what is missing.
- Rules the functions follow:
  - **`graph`:**
    - **Request:** a Newtonsoft `JObject` for `GraphExport.graph`. A file gives scope `file`, with `uri = Paths.toUri`. `--project` gives scope `project`, with the uri of that project's first source file. Neither gives `workspace`.
    - **`maxNodes`:** the query's value, else 200 for text and 2000 for JSON. *Ruling: text for an agent stays short; JSON keeps the extension's default.*
    - **JSON:** `GraphExport.answer … "ranvier.graph"`, serialized with `Formatting.None`.
    - **Text:** sections `nodes`, `writes`, `fields` and `hazards`, one item per line, with relative paths and 1-based `line:col` (protocol columns + 1). It ends with `<n> nodes, <w> writes, <f> fields, <h> hazards (<v> violated)`, and adds a `+<k> nodes left out; pass --max` line when truncated.
    - **`HazardsOnly`:** the hazards section alone, with `unknown` ones and their `why`.
  - **`details`:**
    - **Candidates:** from the file's `GraphExport.graph` at 2000 nodes, the nodes, writes and fields whose `at.line` is the line.
    - **Filters:** by `Kind`. Then by `Symbol`, which equals a node's label or name, or a field's `field`. Or by `Column`, inside the range.
    - **One match:** `GraphExport.details` for it. Print the title, its lines, each link as `<label>: <path>:<line>:<col>, …`, then `why:` lines.
    - **Several:** an `Error` listing `kind label (line:col)`, each with the flags that pick it.
    - **None:** `Error "nothing of the Ranvier graph starts on line <n> of <path>"`.
  - **`hints`:** under `HintShown` with every field true, `RanvierHints.hintTexts` of the file's first analysed owner. Each hint prints as `<line+1>: <label>`, and its tooltip's lines follow, indented four spaces, when the tooltip says more. Hints outside `lines` are left out.

- [ ] **Step 1: Write the failing tests.** Run them on one ReactiveApp copy, after `untilBuilt`.
  - **Design test 5:** `RanvierGraphAsync { File = Hazards.fs; Json = true }` parses with `protocol = 1` and `scope = "file"`, and holds a `violated` RVR002 hazard whose `at.line` is `markerLine "@w2"`. With `Project = "ReactiveApp"` the scope is `project`.
  - **Design test 6:**
    - `@w2`'s line with `Kind = write` gives an `Ok` whose text holds `write in twoWrites` and `RVR002`.
    - `@settler`'s line alone gives an `Error` listing a node and a write. With `Kind = node`, `Ok`.
    - Line 3 gives the none `Error`.
  - **Design test 7:** the `<n>:` header lines of `RanvierHintsAsync Hazards.fs` equal `hintTexts`' `(line + 1, label)` pairs, in order.
  - **Design test 8:** on a copy under `On`, after `untilBuilt`:
    - within 15 s a `.bin` exists under `.ionide/ranvier/rfs`, with a `.gitignore` holding `*`;
    - after disposal, a second engine on the same copy reaches `untilBuilt` with `CacheHits > 0`.
  - **Status:** `StatusText` holds `ranvier: on; 1 projects analysed (1 built)`. `StatusJson`'s `ranvier.projects` has one entry.
  - **Review Focus 3:**
    1. `HoldWalks`, then `StatusJson(reloadFirst = true)`, then release.
    2. `untilBuilt`, then a check shows RVR002.
    3. `RanvierStatusAsync(json = true)` lists `ReactiveApp` once.
  - **Daemon:** `DaemonDispatch.executeAsync` with `{"op":"ranvier","action":"bogus"}` gives `ok: false`.
- [ ] **Step 2: Run them and see them fail.**
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run them and see them pass.**
- [ ] **Step 5: Commit** with `feat(agent): the ranvier daemon op for status, graph, details and hints`.

### Task 5: `rfs ranvier` and `rfs_ranvier`

**Files:**
- Modify: `src/Rfs.Agent/Cli.fs`, `McpServer.fs`
- Test: `tests/Rfs.Agent.Tests/McpServerTests.fs`, `PositionResolverTests.fs` (the CLI list)

**Interfaces:**
- Produces `Cli.ranvierRequest: string list -> Result<JsonObject, string>`, the daemon request for the words after `ranvier`:
  - `status [--json]`
  - `graph [<file>] [--project <p>] [--max <n>] [--hazards] [--json]`
  - `details <file>:<line>[:<col>] [--symbol <name>] [--col <n>] [--kind node|write|field]`
  - `hints <file> [--lines <a>-<b>]`

  A missing action, an unknown one, `details` without a line, or a bad `--lines` gives an `Error` that names the usage line.
- Changes:
  - `McpServerHost.createOptions` gains `(ranvier: bool)` after `alwaysLoad`, and `runAsync` gains it too. While it is true, the tool list adds `rfs_ranvier`.
  - `rfs mcp --no-ranvier` passes false.
  - The help text lists the new command, `check --no-ranvier` and `mcp --no-ranvier`.
- The `rfs_ranvier` schema:
  - `action` is required, an enum of `status|graph|details|hints`;
  - the other properties are `file`, `project`, `line`, `column`, `symbol`, `kind` (`node|write|field`), `maxNodes`, `hazardsOnly`, `json`, `startLine` and `endLine`;
  - description: "Ranvier reactive graph of projects that reference Ranvier: status, a file/project/workspace graph with RVR hazard verdicts, details of the node/write/field on a 1-based line, or a file's Ranvier hints."

- [ ] **Step 1: Write the failing tests.**
  - **Design test 9:** `createOptions dispatch true true` lists `rfs_ranvier` and seven tools. With `ranvier = false`, six, and no `rfs_ranvier`.
  - **Design test 10:**
    - `graph src/App.fs --max 50 --hazards --json` gives `op ranvier`, `action graph`, `file`, `maxNodes 50`, `hazardsOnly true` and `json true`.
    - `details App.fs:12:5 --kind write` gives line 12, column 5, kind write.
    - `hints App.fs --lines 10-20` gives `startLine 10`, `endLine 20`.
    - `details App.fs`, `frobnicate`, `[]` and `hints App.fs --lines 20` are each an `Error`.
- [ ] **Step 2: Run them and see them fail.**
- [ ] **Step 3: Implement,** and update the existing `createOptions` calls.
- [ ] **Step 4: Run them and see them pass:** `McpServerHost`, then `PositionResolver & Cli`.
- [ ] **Step 5: Commit** with `feat(agent): rfs ranvier and the rfs_ranvier MCP tool`.

### Task 6: Documentation

**Files:** `README.md` ("Core Operations", and a new `#### Ranvier analysis in rfs` after it), `skills/rfs/SKILL.md`, `docs/rfs.md`

- [ ] **Step 1: Write.**
  - **"Core Operations":** gains the hazards in `check` and the four `rfs ranvier` actions.
  - **The new subsection covers:**
    - when the analysis runs: projects that reference Ranvier, directly or transitively;
    - `RFS_RANVIER` and its three values, read when the daemon starts, so a change needs `rfs daemon kill`;
    - the cost, *from documentation: PR 27's AstroShowcase figures*;
    - the cache folder and its `.gitignore`;
    - `--no-ranvier`.
  - **`SKILL.md` and `docs/rfs.md`:** list `rfs_ranvier`, `check --no-ranvier`, and the hazard rows.
- [ ] **Step 2: Check** that every flag named in the docs is in `Cli.helpText`.
- [ ] **Step 3: Commit** with `docs(agent): the Ranvier analysis in rfs`.

### Task 7: Measurements

**Files:** create `results/reactive/rfs.md`. The scripts live in the session scratchpad, not the repo.

Run the built `src/Rfs.Agent/bin/Release/net10.0/rfs.exe` with `RFS_STATE_DIR` set to a scratch folder, against scratchpad copies only. Stop only the daemons these runs started, and only by their PID.

- [ ] **Step 1: Measurement 15.** On an AstroShowcase copy, run `rfs check App.fs` after a one-line edit, five runs each with `RFS_RANVIER` on and off. Report the median and the slowest.
  - **Quiet period:** run the on case again with a temporary local build that passes 500 ms, which is not committed.
- [ ] **Step 2: Measurement 16.** On the same copy, time a cold daemon start to its first complete check, on and off. The check is complete when the first-walk note is gone.
- [ ] **Step 3: Measurement 17.** On a ranvier-fsharp copy, take a cold start and a warm start, each on and off. Report:
  - the time until `rfs ranvier status --json` shows every project built;
  - the daemon's CPU over 10 s once settled;
  - its working set.

  For Review Focus 5, report the warm start's cache hits per project.
- [ ] **Step 4: Write `results/reactive/rfs.md`.**
  - **Labels:** each figure is labelled *measured here*, with what was run and timed.
  - **The default:** if the figures make on-by-default a poor trade on ranvier-fsharp, say so plainly.
- [ ] **Step 5: Commit** with `docs(results): the Ranvier analysis in rfs, measured`.

### Task 8: PR 1

- [ ] **Step 1: The final gate.**
  - Build the solution.
  - Run `Rfs.Agent.Tests` and `Rfs.Server.Tests` unfiltered, under the heavy-test lock.
  - `rfs check --fail-on-error` on the worktree is clean.
- [ ] **Step 2: Push** `feat/rfs-ranvier`, and confirm with `git ls-remote origin feat/rfs-ranvier`.
- [ ] **Step 3: Open the PR against `main`.**
  - **Title:** `feat(agent): Ranvier hazards in rfs check, and rfs ranvier`.
  - **Body:** the summary, the measurements table from Task 7, `Closes #<n>`, and the Claude Code line.
- [ ] **Step 4: Bind and watch.** Call `mcp__ccd_pr__get_status`, or `bind_pr`. Run `gh pr checks <pr> -R ranvier-org/ranvier-fsharp --watch` in the background.

---

## PR 2: the agent tools

Branch `feat/rfs-agent-tools` from `feat/rfs-ranvier`'s tip, with its own issue. Each command is a `SemanticEngine` member returning `Task<Result<string, string>>`, a daemon op of the same name, a CLI command and an MCP tool, like `rename`.

### Task 9: `rfs fix` / `rfs_fix`

- **Edits:** extract `RenameAsync`'s write-and-recheck block into a private `applyEdits: Map<string, TextEdit list> -> Task<string>`. It keeps the BOM and returns the edit summary and any errors. `RenameAsync` and `FixAsync` both use it.
- **Diagnostics:** make `CodeActions.fcsDiagToLsp` internal, and convert the line's diagnostics with it. *Ruling: that is the converter whose codes `CodeActions` matches on. The publisher's `toLsp` is a closure inside `Publisher`, and maps the same FCS codes.*
- **Signature:** `FixAsync(file, line, column: int option, symbol: string option, apply: string option, ct)`.
  - **The request:** `CodeActions.provide` with `FSharpConfig.Default`, with the three analyzer switches on. The range is the line, or the position. The context holds the line's diagnostics.
  - **What is kept:** `CodeAction`s with an `Edit`. Command-only ones are dropped.
  - **Listing:** `<n>. [<kind>] <title>: <k> edit(s) in <files>`.
  - **`apply`:** a 1-based index, or a title matched ignoring case.
- **Test 11:** on a Multi copy, an unused `open System.Text` inserted into `App/Use.fs` is listed as an action whose title holds `unused`. Applying it removes the line, and the re-check has 0 errors.
- **Commit** with `feat(agent): rfs fix lists and applies code actions`.

### Task 10: `rfs types` / `rfs_types`

- **Signature:** `TypesAsync(file, lines: (int * int) option, ct)`. It calls `InlayHints.provide { TypeAnnotations = true; ParameterNames = true; DisableLongTooltip = false }` over the lines, or the whole file.
- **Rows:** a type hint prints `<line>:<col> <identifier><label>`, where the identifier is the word ending at the hint. A parameter hint prints `<line>:<col> <label>`.
- **Cap:** 300 rows, then `+<n> more`.
- **Test 12:** a Multi copy whose `Lib.fs` gains `let total = 1 + 2` gives a row matching `^\d+:\d+ total: int$`.
- **Commit** with `feat(agent): rfs types lists inferred types`.

### Task 11: `rfs refs --supertypes|--subtypes`

- **Modes:** `ReferencesAsync` takes `supertypes` and `subtypes`.
  - **The walk:** `TypeHierarchy.prepare`, then `supertypes` or `subtypes`, recursively to 5 levels. Each type prints once, indented two spaces a level, as `<kind> <name> (<path>:<line>:<col>)`.
  - **Wiring:** the CLI flags, and the `rfs_references` mode enum.
- **Test 13:** `Lib.fs` gains `type IShape = abstract Area: float` and a `Square` that implements it. `--subtypes` on `IShape` lists `Square`, and `--supertypes` on `Square` lists `IShape`.
- **Commit** with `feat(agent): type hierarchy in rfs refs`.

### Task 12: `rfs format` / `rfs_format`

- **Signature:** `FormatAsync(file, lines: (int * int) option, check: bool, ct)`, through `Formatting.formatDocument` or `formatRange` with the default runner, at 4 spaces.
- **Results:**
  - **Written:** `formatted <path>: <n> edit(s)`.
  - **`--check`:** `<path> would change` or `<path> is formatted`. The CLI exits 1 on a change.
  - **No Fantomas:** an `Error` naming `dotnet tool install fantomas`. Read `Formatting.fs` for how a missing tool is reported.
- **Test 14:** `format --check` on a file with `let  x=1` says it would change, and leaves the bytes unchanged. Skip it when no Fantomas resolves, as `Formatting` resolves one.
- **Commit** with `feat(agent): rfs format`.

### Task 13: PR 2

- **Docs:** the same three files.
- **Final gate:** as in Task 8.
- **The PR** goes against `main`, noting that it is stacked on PR 1 until that PR merges, then rebased with `git rebase --onto origin/main <PR 1 tip>`.
