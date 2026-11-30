# Ranvier analysis cache in `.ionide`

Status: design, for approval. Branch `feat/vscode-extension`.

## Why

The figures below were measured on 2026-11-30 on a scratchpad copy of AstroShowcase: 20 files, with `App.fs` 18th in compile order.

- **Startup cost.** With `FSharp.ranvierAnalysis` on, the graph, hints and hazards arrive about 10.5 s after the project loads. Startup takes about 10 s more CPU than with the analysis off.
- **Where the CPU goes.** A thread-time trace of both startups puts about a third of the extra in checks the analysis asks for. `ReactiveService.queueGraph` calls `TrySettledDiagnostics` on every file of the project, `Harness.fs` and `Program.fs` included. The other two thirds are the analysis's own walk: `GetAllUsesOfAllSymbolsInFile` and `Extract.extract`.
- **Not the cost.** Whole-file checks are the same with the analysis off and on. The join and the hazard checks are under a tenth of a percent of thread time.
- **Unchanged code, same cost.** A restart pays all of this again for code that has not changed. The graph view shows nothing until it is paid.

## Goals

- **A restart with unchanged code** has its hints, hazards and graph when the project loads. It checks and walks no file except those the editor opens.
- **After a change** between sessions, only the changed file and the files after it in compile order are analysed again.
- **No stale answer.** A cached entry is used only when every input a fresh analysis would read is the same.
- **The graph view** opens on the last graph it drew, marked as saved, until the server answers.

## Non-goals

- Persisting FCS check results.
- Sharing a cache between machines, or committing one.
- Caching the joined graph or the hazard checks. They are cheap to rebuild from the fragments.

## Anti-goals

- **A hit that differs** from what a fresh analysis gives.
- **A slower startup** when the cache is missing, cold or unreadable.
- **Files outside `.ionide/`.** Nothing is written in the user's tree except under it.

## Approaches

1. **Key like the in-memory reuse.** The key is `envStamp` plus the unit's text, as `ReactivePlan.reuse` does today. That key needs the file's check results, so every file is still checked before the lookup. It saves only the walk, and the graph still waits for every check.
2. **Key on texts known before checking** (chosen). The key covers the file's text, every file before it, the project's options and references, and the analysis build. A hit skips both the check and the walk.
3. **The extension's last graph only.** The view shows something at once, but no work is saved.

You chose both 2 and 3.

## The server's cache

**Settings and location**

- **Setting:** `FSharp.ranvierCache` (server config `RanvierCache`), default on.
- **Analysis off:** nothing is read or written, and `Rfs.Reactive` stays unloaded as today.
- **Cache off:** nothing is read or written.
- **Location:** `<root>/.ionide/ranvier/`, where `<root>` is the LSP root path. With no root, there is no cache.
- **Files:** one per analysed project, `<project name>-<8 hex of the SHA-256 of its project file's full path>.bin`.
- **Ignore file:** a `.gitignore` holding `*` is written when the folder is made, so the cache can't be committed even where `.ionide/` isn't ignored.

**Format**

- **Encoding:** binary, written with `BinaryWriter`.
- **Header:** the magic `RVRC`, a format version, then the build key.
- **Body:** the project key, then one entry per file.
- **Each entry holds:**
  - the file's path relative to the project folder;
  - its text key;
  - its `FileEntry`: `Stamp`, `Friends`, and `Units`. Each unit holds its `DeclarationKey` or none, its `Text`, and its `Fragment` or none.
- **The codec:** it lives in `Rfs.Reactive` beside the model. It is written by hand over `Model.fs`'s records and unions, plus `DeclarationKey`.

**Keys**

- **Build key:** the module version ids of `Rfs.Reactive.dll`, `Rfs.Server.dll` and `FSharp.Compiler.Service.dll`. A different build makes the whole file a miss.
- **Project key:** SHA-256 over:
  - the target framework, and `OtherOptions` in order;
  - each `-r:` file's size and last write time;
  - for each referenced project the workspace loaded, the text key of its last file, so the referenced project's own texts and options count;
  - for a referenced project the workspace did not load, its output's size and time.
- **Text key of file *i*:** a chain over `GeneratedFiles`, then `SourceFiles`, in compile order, signature files included:
  - `k(-1)` = the project key;
  - `k(i)` = SHA-256(`k(i-1)`, the file's path, SHA-256 of its text).
- **Which text:** the one the checker reads, meaning the open document's for an open file, else the file on disk.
- **Deliberately conservative:** a change in any earlier file misses every later file, even where FCS's file dependencies would not need it.

**Load**

This happens on the graph thread, in `queueGraph`, before it offers anything.

1. Read the project's file on the pool. A file that is missing, corrupt or from another build is a miss, logged once.
2. Compute each file's text key from its current text.
3. For each file whose key matches, put its `FileEntry` in the service's `files[graph]`. Don't offer it, and don't call `TrySettledDiagnostics` on it.
4. Queue the other files as today.
5. Join. When every file hits, the graph is ready without a check.

**Afterwards**

- **A cached file that is checked later,** for example when it is opened, runs a job as today. The job's plan compares `envStamp` with the cached entry's `Stamp`, and reuses the units whose text is unchanged.
- **Changes during the session** go through the usual jobs. The cache only matters at startup.

**Write**

- **What gets written:** a file's entry, once a job stores it from a result whose inputs are still current. The job asks `ReadFile` for `FileView.Inputs`, and `ProjectGraph.FilesNow` must answer `Same` for each input. The text key is computed from those texts.
- **What is skipped:** a file with no entry or with errors.
- **When:** 2 s after a project's last join. The service writes `<name>.tmp`, then replaces the project's file. The write runs on the pool, never under the service's gate.
- **Failures:** an IO failure is logged once per project, and the analysis runs as it would without a cache.

## The extension's cache

- **Location:** `<workspace folder>/.ionide/ranvier/view.json`, using the folder that holds the graph's file. It holds the last graph the view drew: scope, workspace-relative uri, stamp, the time it was saved, and the wire `Graph`.
- **When it's written:** when the view receives a graph with a new stamp, debounced by 2 s.
- **When it's read:** when the view opens, if the server has not answered yet. It is drawn at once with the note "Saved at 16:42; the analysis is starting…", and the live answer replaces it when it arrives.
  - With no server, or with the analysis off, the note says so and the saved graph stays.
  - A saved graph for another scope or file is not shown.
- **Setting:** `ranvier.graph.cache`, default on.

## Tests

**Server**

1. **Codec:** every fragment of the `ReactiveApp` and `ReactiveView` fixtures is written, read back and compared structurally equal, along with each `FileEntry` around it.
2. **Restart with nothing changed:** a server on `ReactiveApp` with the analysis on writes the cache. A second server with that cache:
   - has a project graph equal to the first's;
   - publishes the same Ranvier diagnostics;
   - calls `TrySettledDiagnostics` on no file except the open one. A test hook counts the calls.
3. **One file changed on disk between runs:** that file and the files after it miss. The graph equals a run without a cache.
4. **Everything misses** when a define changes, a reference's time changes, or the build key differs.
5. **A corrupt or truncated file** is a miss with no crash. The graph equals a run without a cache.
6. **With `RanvierCache` false,** no `.ionide/ranvier` folder is made.

**Extension**

7. **`view.json`** is written after a graph and drawn when the view opens before the server answers. The live answer replaces it, and a saved graph for another scope is not shown.

**Measurement**

8. **AstroShowcase restart** with the cache warm, against cold. Measure the time from initialize to a built graph, and the CPU once settled.

## Changes after review

An independent review of the first build found four defects. Each is fixed, and each fix has a test where one can show it.

**The lookup ran on the graph thread.**
- *Cause:* `GraphHost.Read`, called on that thread, runs inline, as Ranvier's `DispatchAsync` does.
- *Effect:* the file read, the keys and the join all ran on the graph thread.
- *Fix:* the read now starts on the pool.

**A key could name inputs its result did not read.**
- *The old key:* it read the referenced projects and assemblies at the moment it was computed.
- *The new rule:* a job's key is now made only when all of these hold in the same graph turn:
  - its file's text and every earlier text are at the versions the result read (`FileView.Inputs`);
  - the graph has not restarted since (`FileView.Generation`);
  - the projects it references are settled on the assemblies its context holds (`ProjectGraph.ReferencesCurrentNow`).
- *Assemblies:* each `-r:` assembly's size and time are now read once per graph. The checker reads no assembly again during a session. If an assembly was written after the graph was made (`ProjectGraph.CreatedUtc`), nothing is cached for that graph.

**Referenced projects were resolved by guessing.**
- *The old rule:* a project was matched by its file name, and another framework's graph was taken when this one's was missing. That graph's whole folder was then left out of the key.
- *The new rule:* `ProjectGraph.References` and its closure are exactly the projects the checker reads in memory. Their `-r:` paths come from `ProjectSpec.referencePath`.

**The view replaced its saved graph with an empty answer.**
- *Cause:* while a project loads, the server answers with no node and an unbuilt project. The view took that as live, and saved it over `view.json`.
- *Fix:* such an answer is now neither drawn over the saved graph nor saved. The view asks the server's status again every 2 s until the stamp moves.

**Smaller fixes**
- The codec refuses a count longer than the rest of the file, and nesting deeper than 64 levels.
- A write checks again that the cache is still on and the graph still loaded.
- A replaced graph is dropped before a reload's graph is queued.
- The view's saved graph is matched by the answer object, not by its stamp.

## Left to the builder

- **How to count checks in tests:** a hook on the service or on the workspace.
- **The codec's layout:** tags and lengths, as long as the format version guards it.
- **Where the extension keeps the debounce timer,** and how the note is worded beyond the sense given here.
