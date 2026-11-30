# Ranvier analysis cache in `.ionide`: implementation plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** a restart with unchanged code has its Ranvier graph, hints and hazards when the project loads, and the graph view opens on its last graph.

**Architecture:**
- **Server:** the server keeps each analysed file's `FileEntry` in `<root>/.ionide/ranvier/<project>.bin`, keyed by a chain of SHA-256s over the project key and the texts of the file and every file before it. On attach, a hit is installed as the file's entry, and the service asks for no check of it. A job's entry gets its key when the texts its result was built from are still current. Entries are written 2 s after a project's last join.
- **Extension:** the extension saves the last graph the view drew to `.ionide/ranvier/view.json`. It shows that graph when the view opens before the server answers.

**Tech stack:** F# 10, FCS fork, Expecto, Fickl 0.13.0 for the extension.

**Spec:** `docs/specs/2026-11-30-ranvier-ionide-cache-design.md`

## Global Constraints

- **Settings:** server config `RanvierCache`, default true, set from VS Code as `FSharp.ranvierCache`. Extension setting `ranvier.graph.cache`, default true.
- **Analysis off, or cache off:** nothing is read or written, and `Rfs.Reactive` stays unloaded with the analysis off.
- **Location:** `<root>/.ionide/ranvier/`. With no LSP root, there is no cache. The folder gets a `.gitignore` holding `*`.
- **Project file name:** `<project file name without extension>-<first 8 hex of SHA-256(full project path + "|" + target framework)>.bin`. Writes go to `<name>.tmp`, then replace `<name>.bin`.
- **Format:** the magic `RVRC`, format version 1, the build key, the project key, then the entries.
- **Build key:** hex of the module version ids of `Rfs.Reactive.dll`, `Rfs.Server.dll` and `FSharp.Compiler.Service.dll`.
- **Misses, never failures:** a missing, unreadable, truncated or other-build file is a miss, logged once per project. An IO failure leaves the analysis as without a cache.
- **Threading:** nothing touches the disk under the service's gate or on the graph thread.

## Review Focus

1. **Fewer files at the next start.** A cache written while a project had more files must miss, or ignore, a file that is gone. A file absent from the cache is offered as today.
2. **Unsaved buffers.** An entry keyed by an open document's unsaved text misses on the next start, when that file's text is read from disk.
3. **Two projects with the same file name in different folders** must not share a cache file.
4. **An edit while the lookup runs.** A hit installed from old texts is replaced by the edited file's job. The lookup must not overwrite an entry a job has already stored.
5. **A reload of the same project** gives a new `ProjectGraph`. It attaches and looks up again, and a pending write for the old graph is dropped.

---

### Task 1: The fragment codec

**Files:**
- Create: `src/Rfs.Reactive/Codec.fs` (after `Model.fs`)
- Modify: `src/Rfs.Reactive/Rfs.Reactive.fsproj`
- Test: `tests/Rfs.Reactive.Tests/CodecTests.fs`, `tests/Rfs.Reactive.Tests/Program.fs`, `.fsproj`

**Interfaces:**
- Produces, in `module Rfs.Reactive.Codec`:
  - `writeFragment: BinaryWriter -> Fragment -> unit`
  - `readFragment: BinaryReader -> Fragment`
  - `writeString: BinaryWriter -> string -> unit` and `readString: BinaryReader -> string`, both null-safe

Every union case gets an explicit byte tag. Lists are written as a count, then the items.

- [ ] **Step 1: Write the failing test.** `CodecTests.tests`: for every fragment of `Fixture.fragments ()` and `Fixture.viewFragments ()`, writing it to a `MemoryStream` and reading it back gives a fragment equal to it. A truncated stream raises `EndOfStreamException`.
- [ ] **Step 2: Run it and see it fail.** `dotnet build tests/Rfs.Reactive.Tests -c Release "-p:FickleFcsDir=..."` fails: `Codec` is not defined.
- [ ] **Step 3: Implement `Codec.fs`.**
- [ ] **Step 4: Run it and see it pass.** `dotnet run --project tests/Rfs.Reactive.Tests -c Release --no-build -- --summary` passes everything.
- [ ] **Step 5: Commit** with `feat(reactive): a binary codec for fragments`.

### Task 2: `ProjectGraph.TextsNow`

**Files:**
- Modify: `src/Rfs.Checker/ProjectGraph.fs`, near `FileNow`

**Interfaces:**
- Produces `member internal TextsNow(count: int) : struct (string * int64)[]`. On the graph thread, inside one turn, it gives the latest text and version of each of the first `count` files, in `FilesOf` order, as `ReadFile` reads `Inputs`.

- [ ] **Step 1: Add the member.** The server tests in Task 4 cover it, because a job's key needs it.
- [ ] **Step 2: Check it.** `rfs check src/Rfs.Checker/ProjectGraph.fs --workspace .` is clean.

### Task 3: Cache keys and files

**Files:**
- Create: `src/Rfs.Server/ReactiveCache.fs`, before `Reactive.fs`
- Modify: `src/Rfs.Server/Reactive.fs`: `UnitEntry` and `FileEntry` move to `ReactiveCache.fs` as internal types, and `FileEntry` gains a key field
- Modify: `src/Rfs.Server/Rfs.Server.fsproj`
- Test: `tests/Rfs.Server.Tests/ReactiveCacheTests.fs`, and register it

**Interfaces:**
- Produces, in `module internal Rfs.Server.ReactiveCache`:
  - `UnitEntry` and `FileEntry` as they are today, plus `FileEntry.Key: string voption`, the text key the entry is of;
  - `buildKey: string`;
  - `textHash: string -> string`;
  - `chain: projectKey: string -> files: (string * string)[] -> string[]` (path and text hash of each, in order) giving each file's text key;
  - `projectKey: spec: ProjectSpec -> referenced: (string * string)[] -> string` (each loaded referenced project's file and its sources' key);
  - `fileName: spec: ProjectSpec -> string`;
  - `write: dir: string -> name: string -> projectKey: string -> entries: (string * FileEntry)[] -> unit`, with paths relative to the project folder;
  - `read: dir: string -> name: string -> projectKey: string -> Result<Map<string, FileEntry>, string>`, where `Error` is the reason for the miss.

- [ ] **Step 1: Write the failing tests.**
  - The chain: changing file *i*'s text changes keys *i* and after, and leaves the ones before. Changing the project key changes them all.
  - Writing then reading gives the same entries.
  - Reading misses:
    - with another project key ("project changed");
    - with another build key, written by a test overload;
    - for a truncated file;
    - for a missing file.
  - `write` makes `.gitignore` with `*`.
- [ ] **Step 2: Run them and see them fail.**
- [ ] **Step 3: Implement.** The project key is SHA-256 over:
  - the target framework, and `OtherOptions` in order;
  - for each `-r:` path outside every loaded referenced project's folder, its size and last write ticks, or `missing`;
  - each `referenced` pair, sorted.
- [ ] **Step 4: Run them and see them pass.** `dotnet run --project tests/Rfs.Server.Tests -c Release --no-build -- --filter-test-list ReactiveCache --summary`.
- [ ] **Step 5: Commit.**

### Task 4: The service reads and writes the cache

**Files:**
- Modify: `src/Rfs.Server/Config.fs`: `RanvierCache: bool`, default true, parsed as `RanvierAnalysis` is
- Modify: `src/Rfs.Server/Reactive.fs`:
  - the constructor gains `cacheDir: unit -> string option`;
  - lookup in `queueGraph`;
  - the job keys its entry;
  - writes are debounced after joins;
  - test counters `CacheHits`, `CacheWrites` and `Requested`, the files `queueGraph` asked to settle
- Modify: `src/Rfs.Server/Server.fs`, `startReactive`: `cacheDir` is `rootPath </> ".ionide/ranvier"` while `RanvierCache` is on
- Test: `tests/Rfs.Server.Tests/ReactiveServiceTests.fs`

**Interfaces:**
- Consumes Task 2's `TextsNow`, and Task 3's `chain`, `projectKey`, `read` and `write`.

**Lookup.** `queueGraph` attaches the graph, then runs a task:
1. Read the cache file on the pool.
2. `host.Read` the texts of the graph and of each loaded referenced graph.
3. Compute the keys.
4. Under the gate, store each hit for a path that has no entry yet, and add the graph to `unjoined`.
5. `host.Post` the rest of `queueGraph`'s loop for the misses only, and start a drain when there were hits, so the join runs.

On a miss of the whole file, it falls back to today's loop.

**The job's key.** `openFile` asks `ReadFile` for `inputs`. After the units, `host.Read(TextsNow inputs.Length)`; when every version equals `Inputs`, the entry's key is `chain`'s last key over those texts, else `ValueNone`.

**Write.** After a drain's joins, each joined graph's write is scheduled 2 s later, cancelling the last. The write snapshots, under the gate, the entries with a key, then writes off the gate.

- [ ] **Step 1: Write the failing tests**, each with an LSP root in a new temp folder and `ReactiveApp` loaded:
  - `a warm start reuses every file`:
    - Session A (analysis on) opens `Hazards.fs`, idles, and waits until `<root>/.ionide/ranvier/*.bin` exists.
    - Session B (same root, analysis on) loads and idles. Its `CacheHits` equals the project's implementation files, and `Requested` is 0.
    - B's `ranvier.graph` project answer, without `stamp`, equals A's.
    - B publishes the same Ranvier diagnostics on `Hazards.fs`.
  - `a corrupt cache is a cold start`: truncate the file, start C. Its `CacheHits` is 0, and its graph answer equals A's.
  - `an open file's edit wins over its cached entry`: B opens `Hazards.fs`, wraps `@w1` and `@w2` in `batch`, and its RVR002 at `@w2` goes.
  - `the cache is off`: with `RanvierCache` false, no `.ionide` folder is made.
- [ ] **Step 2: Run them and see them fail.**
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run the reactive server tests.** `--filter-test-list Reactive` passes, the existing 71 tests and the new ones.
- [ ] **Step 5: Commit.** `feat(server): the Ranvier analysis caches each file's fragments in .ionide`.

### Task 5: The view's saved graph

**Files:**
- Modify the extension: `package.json` (`ranvier.graph.cache`, and `FSharp.ranvierCache` beside `FSharp.ranvierAnalysis`), `Settings.fs`, the panel (save and load), `Messages.fs` (a `saved` time on the graph message), and the webview `App.fs` (the note), plus `README.md` and `CHANGELOG.md`
- Test: `tests/host/run.mjs` and `tests/webview/run.mjs`

**Behaviour:**
- **Save:** when the panel receives a graph with a new stamp, `view.json` is written 2 s later through `vscode.workspace.fs`, in the `.ionide/ranvier` folder of the workspace folder holding the file.
- **Load:** when the panel opens, it reads `view.json`. If that holds the same scope and uri, the panel posts it with its `saved` time before asking the server.
- **The note:** the webview shows "Saved at HH:MM; waiting for the analysis…" while the graph it shows came from the file.

- [ ] **Step 1: Write the failing tests.**
  - Host: after a graph, the fake fs holds `view.json` with the scope and stamp. A new panel posts the saved graph first, with its `saved` time.
  - Webview: a graph message with `saved` shows the note, and the next graph without `saved` clears it.
- [ ] **Step 2: Run them and see them fail.** `npm run build`, then `npm test`.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run them and see them pass.** All three suites pass.
- [ ] **Step 5: Commit.** `feat(vscode): the graph view opens on its last graph, saved in .ionide`.

### Task 6: Measure, gate and install

- [ ] **Measure:** AstroShowcase (scratchpad copy) cold, then warm. Record the time from initialize to a built graph, the CPU once settled, and the cache file's size.
- [ ] **Gate:**
  - the solution's Release build;
  - `Rfs.Reactive.Tests` and `Rfs.Server.Tests`, unfiltered;
  - the extension's `npm test` and `npm run package`.
- [ ] **Review:** a fresh reviewer on the whole branch since `adddde5`.
- [ ] **Install:**
  - republish the server for the example to a new folder, and point the example's settings at it;
  - install the `.vsix` into the `ionide` profile.
