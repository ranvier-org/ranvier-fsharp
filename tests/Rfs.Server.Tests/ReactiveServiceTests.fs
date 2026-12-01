module Rfs.Server.Tests.ReactiveServiceTests

open System
open System.Diagnostics
open System.IO
open System.Reflection
open System.Runtime.InteropServices
open System.Text.Json.Nodes
open System.Threading.Tasks
open Expecto
open Newtonsoft.Json.Linq
open Rfs.Checker
open Rfs.Lsp
open Rfs.Server
open Rfs.Server.Tests.PublishTests

let private appDir = Path.Combine(Path.GetDirectoryName depsDir, "ReactiveApp")
let private appProject = Path.Combine(appDir, "ReactiveApp.fsproj")
let private basics = Path.Combine(appDir, "Basics.fs")
let private hazards = Path.Combine(appDir, "Hazards.fs")
let private unknowns = Path.Combine(appDir, "Unknowns.fs")
let private counter = Path.Combine(appDir, "Counter.fs")
let private display = Path.Combine(appDir, "Display.fs")
let private friendsDir = Path.Combine(Path.GetDirectoryName depsDir, "ReactiveFriends")
let private friends = Path.Combine(friendsDir, "Friends.fs")

/// The names the operating system gives this process's threads, where it can name them: a managed thread's name is
/// its OS thread description on Windows and its comm on Linux.
module private ThreadNames =
    [<DllImport("kernel32.dll")>]
    extern nativeint OpenThread(int access, bool inheritHandle, int threadId)

    [<DllImport("kernel32.dll")>]
    extern int GetThreadDescription(nativeint thread, nativeint& description)

    [<DllImport("kernel32.dll")>]
    extern nativeint LocalFree(nativeint memory)

    [<DllImport("kernel32.dll")>]
    extern bool CloseHandle(nativeint handle)

    let private queryLimitedInformation = 0x0800

    let private windows () =
        [ for t in Process.GetCurrentProcess().Threads do
              let handle = OpenThread(queryLimitedInformation, false, t.Id)

              if handle <> 0n then
                  try
                      let mutable description = 0n

                      if GetThreadDescription(handle, &description) >= 0 && description <> 0n then
                          try
                              match Marshal.PtrToStringUni description with
                              | null
                              | "" -> ()
                              | name -> yield name
                          finally
                              LocalFree description |> ignore
                  finally
                      CloseHandle handle |> ignore ]

    let private linux () =
        [ for task in Directory.GetDirectories "/proc/self/task" do
              match (try Some(File.ReadAllText(Path.Combine(task, "comm")).Trim()) with _ -> None) with
              | Some name -> yield name
              | None -> () ]

    let current () : string list =
        if OperatingSystem.IsWindows() then windows ()
        elif OperatingSystem.IsLinux() then linux ()
        else []

    let canName = OperatingSystem.IsWindows() || OperatingSystem.IsLinux()

let private workerName = "rfs-reactive"

/// The graph's whole-check hook as the checker holds it (ProjectShared.WholeCheckHook), read off the graph's own field
let private wholeCheckHookOf (graph: ProjectGraph) =
    let field =
        typeof<ProjectGraph>.GetFields(BindingFlags.Instance ||| BindingFlags.NonPublic)
        |> Array.find (fun f -> f.FieldType = typeof<ProjectShared>)

    (field.GetValue graph :?> ProjectShared).WholeCheckHook

let private enable (server: RanvierServer) = server.EnableRanvierAnalysis()

let private idle (reactive: ReactiveService) : Task =
    reactive.Idle().WaitAsync(TimeSpan.FromSeconds 120.)

let private off (server: RanvierServer) =
    server.UpdateConfig(JObject(JProperty("RanvierAnalysis", false)))

let private serviceOf (s: Session) : ReactiveService =
    Expect.wantSome s.Server.Reactive "the option is on, so the service exists"

let private graphOf (s: Session) : ProjectGraph =
    Expect.wantSome (s.Server.Workspace.ProjectOf basics) "ReactiveApp is loaded"

/// An edit that appends `text` at the end of the client's copy of the file
let private append (s: Session) (path: string) (text: string) : Edit =
    let current = s.Lsp.Text path
    let lines = current.Split('\n')
    let last = { Line = lines.Length - 1; Character = lines[lines.Length - 1].Length }
    { Range = { Start = last; End = last }; Text = text }

let private hasRanvierDiagnostic (s: Session) =
    s.Published.ToArray() |> Array.exists (fun (_, _, list) -> list |> List.exists (fun d -> d.Source = "Ranvier"))

/// The Ranvier diagnostics of the last publish of `path`
let private ranvierOf (s: Session) (path: string) : Rfs.Lsp.Diagnostic list =
    match publishesOf s path with
    | [||] -> []
    | all ->
        let _, _, list = Array.last all
        list |> List.filter (fun d -> d.Source = "Ranvier")

/// The node at the member names `path` below `n`; null when one is missing
let private below (path: string list) (n: JsonNode) : JsonNode =
    path |> List.fold (fun (node: JsonNode) key -> if isNull node then null else node[key]) n

let private text (path: string list) (n: JsonNode) : string = (below path n).GetValue<string>()
let private num (path: string list) (n: JsonNode) : int = (below path n).GetValue<int>()

let private openAndSettle (s: Session) (paths: string list) : Task =
    task {
        do! openAll s paths

        for p in paths do
            do! eventually $"%s{Path.GetFileName p} published" (fun () -> hasVersion s p 0)

        do! s.Server.Publisher.Barrier()
        do! idle (serviceOf s)
    }

/// The 0-based line of the client's text of `path` that holds `marker`
let private markerLine (s: Session) (path: string) (marker: string) : int =
    let lines = (s.Lsp.Text path).Split '\n'
    let index = lines |> Array.findIndex (fun l -> l.Contains("// " + marker))
    index

let private lensesOf (s: Session) (path: string) : Task<JsonNode list> =
    task {
        let! result, _ = s.Lsp.Request("textDocument/codeLens", textDocument [ "uri", JsonValue.Create(Paths.toUri path) ])
        return [ for l in result.AsArray() -> l ]
    }

/// The lens of `kind` on the line of `marker`
let private lensAt (s: Session) (path: string) (kind: string) (marker: string) : Task<JsonNode> =
    task {
        let line = markerLine s path marker
        let! lenses = lensesOf s path

        return
            lenses
            |> List.filter (fun l -> text [ "data"; "kind" ] l = kind && num [ "data"; "line" ] l = line)
            |> function
                | [ one ] -> one
                | found -> failtest $"expected one %s{kind} lens at %s{marker}, found %d{found.Length}"
    }

/// The kinds of the lenses on the line of `marker`
let private lensKindsAt (s: Session) (path: string) (marker: string) : Task<string list> =
    task {
        let line = markerLine s path marker
        let! lenses = lensesOf s path
        return [ for l in lenses do if num [ "data"; "line" ] l = line then text [ "data"; "kind" ] l ]
    }

/// How many workspace/codeLens/refresh requests the client has had
let private refreshes (s: Session) : int =
    s.Lsp.ServerRequests
    |> Array.filter (fun r -> text [ "method" ] r = "workspace/codeLens/refresh")
    |> Array.length

/// The refresh count once at least one refresh has come and none for 300 ms since: every refresh the analysis has
/// asked for so far has landed, so a later one is not taken for one still on its way
let private settledRefreshes (s: Session) : Task<int> =
    task {
        let mutable seen = -1
        let mutable quietSince = DateTime.UtcNow

        do!
            eventually "the lens refreshes to stop" (fun () ->
                let now = refreshes s

                if now <> seen then
                    seen <- now
                    quietSince <- DateTime.UtcNow

                now >= 1 && DateTime.UtcNow - quietSince > TimeSpan.FromMilliseconds 300.)

        return seen
    }

let private resolveLens (s: Session) (lens: JsonNode) : Task<JsonNode> =
    task {
        let! result, _ = s.Lsp.Request("codeLens/resolve", lens.DeepClone())
        return result
    }

/// The textDocument/inlayHint answer for the whole of `path`, under whatever settings the server has
let private hintsOf (s: Session) (path: string) : Task<JsonNode list> =
    task {
        let lines = (s.Lsp.Text path).Split '\n'
        let parameters = textDocument [ "uri", JsonValue.Create(Paths.toUri path) ]

        parameters["range"] <-
            JsonNode.Parse $"""{{"start":{{"line":0,"character":0}},"end":{{"line":%d{lines.Length + 1},"character":0}}}}"""

        let! result, _ = s.Lsp.Request("textDocument/inlayHint", parameters)
        return [ for h in result.AsArray() -> h ]
    }

/// The Ranvier hints (the ones whose label is a list of parts) on the line of `marker`, in the order they came
let private hintsAt (s: Session) (path: string) (marker: string) : Task<JsonNode list> =
    task {
        let line = markerLine s path marker
        let! all = hintsOf s path

        return
            all
            |> List.filter (fun h -> num [ "position"; "line" ] h = line && (below [ "label" ] h :? JsonArray))
    }

/// The one Ranvier hint on the line of `marker`
let private hintAt (s: Session) (path: string) (marker: string) : Task<JsonNode> =
    task {
        let! found = hintsAt s path marker

        match found with
        | [ one ] -> return one
        | other -> return failtest $"expected one Ranvier hint at %s{marker}, found %d{other.Length}"
    }

let private partsOf (hint: JsonNode) : JsonNode list =
    [ for p in (below [ "label" ] hint).AsArray() -> p ]

/// The text of a hint: its label parts, joined
let private hintText (hint: JsonNode) : string =
    partsOf hint |> List.map (text [ "value" ]) |> String.concat ""

/// The locations the part of `hint` that starts with `prefix` links to; none when it has no command
let private locationsOf (hint: JsonNode) (prefix: string) : JsonNode list =
    match partsOf hint |> List.filter (fun p -> (text [ "value" ] p).StartsWith prefix) with
    | [ part ] ->
        match below [ "command"; "arguments" ] part with
        | null -> []
        | arguments -> [ for l in arguments.AsArray().[2].AsArray() -> l ]
    | other -> failtest $"expected one part starting with %s{prefix}, found %d{other.Length}"

/// How many workspace/inlayHint/refresh requests the client has had
let private hintRefreshes (s: Session) : int =
    s.Lsp.ServerRequests
    |> Array.filter (fun r -> text [ "method" ] r = "workspace/inlayHint/refresh")
    |> Array.length

/// The hint refresh count once at least one has come and none for 300 ms since
let private settledHintRefreshes (s: Session) : Task<int> =
    task {
        let mutable seen = -1
        let mutable quietSince = DateTime.UtcNow

        do!
            eventually "the hint refreshes to stop" (fun () ->
                let now = hintRefreshes s

                if now <> seen then
                    seen <- now
                    quietSince <- DateTime.UtcNow

                now >= 1 && DateTime.UtcNow - quietSince > TimeSpan.FromMilliseconds 300.)

        return seen
    }

let private viewDir = Path.Combine(Path.GetDirectoryName depsDir, "ReactiveView")
let private viewProject = Path.Combine(viewDir, "ReactiveView.fsproj")
let private views = Path.Combine(viewDir, "Views.fs")

/// Sets FSharp.ranvierHints to `settings`, as workspace/didChangeConfiguration does
let private setHints (server: RanvierServer) (settings: (string * obj) list) =
    let hints = JObject([| for key, value in settings -> JProperty(key, value) :> obj |])
    server.UpdateConfig(JObject(JProperty("RanvierHints", hints)))

/// The switch names as one array argument, or the array as VS Code's `args` passes it: the first argument
let private named (switches: string list) : JsonNode =
    JsonArray([| for n in switches -> JsonValue.Create n :> JsonNode |])

let private asArgs (switches: string list) : JsonNode = JsonArray([| named switches |])

module private Sites =
    open Rfs.Reactive

    /// A one-character site of Views.fs on line 5, at `column`
    let onLine5 (column: int) : Site =
        { File = "Views.fs"
          Line = 5
          Column = column
          EndLine = 5
          EndColumn = column + 1 }

/// Sends workspace/executeCommand with `arguments` (none when null) and returns the answer
let private execute (lsp: LspClient) (command: string) (arguments: JsonNode) : Task<JsonNode> =
    task {
        let parameters = JsonObject()
        parameters["command"] <- JsonValue.Create command

        if not (isNull arguments) then
            parameters["arguments"] <- arguments

        let! result, _ = lsp.Request("workspace/executeCommand", parameters)
        return result
    }

let private flag (path: string list) (n: JsonNode) : bool = (below path n).GetValue<bool>()

/// The ranvier.graph argument, as VS Code passes it: one array holding the request object
let private graphArgsWith (scope: string) (path: string) (maxNodes: int) (noHazards: bool) : JsonNode =
    let request = JsonObject()
    request["scope"] <- JsonValue.Create scope
    request["uri"] <- JsonValue.Create(Paths.toUri path)

    if maxNodes > 0 then
        request["maxNodes"] <- JsonValue.Create maxNodes

    if noHazards then
        request["noHazards"] <- JsonValue.Create true

    JsonArray([| request :> JsonNode |])

let private graphArgs (scope: string) (path: string) (maxNodes: int) : JsonNode = graphArgsWith scope path maxNodes false

/// The ranvier.details argument for the `kind` at `at`, a range as ranvier.graph gives it
let private detailsArgs (kind: string) (at: JsonNode) : JsonNode =
    let request = JsonObject()
    request["kind"] <- JsonValue.Create kind
    request["at"] <- at.DeepClone()
    JsonArray([| request :> JsonNode |])

let private projectNamed (name: string) (status: JsonNode) : JsonNode =
    match [ for p in (below [ "projects" ] status).AsArray() do if text [ "name" ] p = name then yield p ] with
    | [ one ] -> one
    | found -> failtest $"expected one project %s{name}, found %d{found.Length}"

/// The one entry of `member` in a ranvier.graph answer at `path`, on the line of `marker`
let private entryAt (s: Session) (path: string) (marker: string) (memberName: string) (graph: JsonNode) : JsonNode =
    let line = markerLine s path marker + 1

    match
        [ for e in (below [ memberName ] graph).AsArray() do
              if num [ "at"; "line" ] e = line && String.Equals(text [ "at"; "file" ] e, path, StringComparison.OrdinalIgnoreCase) then
                  yield e ]
    with
    | [ one ] -> one
    | found -> failtest $"expected one of %s{memberName} at %s{marker}, found %d{found.Length}"

let private nodeAt (s: Session) (path: string) (marker: string) (graph: JsonNode) = entryAt s path marker "nodes" graph
let private writeAt (s: Session) (path: string) (marker: string) (graph: JsonNode) = entryAt s path marker "writes" graph

[<Tests>]
let tests =
    testSequenced
    <| testList
        "Server.Reactive"
        [ testTask "the option is off by default" {
              Expect.isFalse FSharpConfig.Default.RanvierAnalysis "the key is off by default"

              let! s = startSessionWith appDir [ appProject ] true ignore |> within
              use _ = disposing s
              do! openAll s [ basics ]
              do! eventually "Basics.fs published" (fun () -> hasVersion s basics 0)
              do! s.Server.Publisher.Flushed()

              Expect.isNone s.Server.Reactive "no ReactiveService exists"

              for graph in s.Server.Workspace.Projects do
                  Expect.isNone (wholeCheckHookOf graph) "no whole-check hook is registered, on a project that references Ranvier"

              Expect.isFalse (ThreadNames.current () |> List.contains workerName) "no rfs-reactive thread exists"
          }

          testCase "the flag and the JSON key turn it on"
          <| fun () ->
              let parsed (argv: string[]) =
                  match Rfs.Server.Program.parseArgs argv with
                  | Rfs.Server.Program.CliAction.RunServer(opts, unrecognized) ->
                      Expect.isEmpty unrecognized $"%A{argv} is recognized"
                      opts.RanvierAnalysis
                  | other -> failtest $"expected RunServer, got %A{other}"

              Expect.isFalse Rfs.Server.Program.RunOptions.Default.RanvierAnalysis "the flag is off by default"
              Expect.isTrue (parsed [| "--ranvier-analysis" |]) "--ranvier-analysis turns it on"
              Expect.isTrue (parsed [| "--ranvier-analysis"; "true" |]) "--ranvier-analysis true turns it on"
              Expect.isTrue (parsed [| "--ranvier-analysis=true" |]) "--ranvier-analysis=true turns it on"
              Expect.isFalse (parsed [| "--ranvier-analysis"; "false" |]) "--ranvier-analysis false leaves it off"
              Expect.isFalse (parsed [| "--ranvier-analysis=false" |]) "--ranvier-analysis=false leaves it off"

              Expect.stringContains
                  (Rfs.Server.Program.helpText ())
                  "--ranvier-analysis             Analyse Ranvier reactive graphs (off by default)"
                  "the help lists the flag"

              let nested = FSharpConfig.UpdateFromJson FSharpConfig.Default (JObject.Parse """{"FSharp":{"RanvierAnalysis":true}}""")
              Expect.isTrue nested.RanvierAnalysis "FSharp.RanvierAnalysis turns it on"

              let back = FSharpConfig.UpdateFromJson nested (JObject.Parse """{"RanvierAnalysis":false}""")
              Expect.isFalse back.RanvierAnalysis "RanvierAnalysis false turns it off"

          testTask "turning it on extracts every file of a Ranvier project" {
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              let reactive = serviceOf s
              do! idle reactive

              Expect.isGreaterThan reactive.FragmentCount 0 "fragments were extracted"
              let graph = graphOf s

              match reactive.GraphOf graph with
              | ValueSome g ->
                  let files = g.Nodes.Keys |> Seq.map (fun site -> Path.GetFileName site.File) |> Set.ofSeq

                  for file in [ "Basics.fs"; "Unknowns.fs"; "Calls.fs"; "Hazards.fs" ] do
                      Expect.contains files file $"the project graph has the nodes of %s{file}"
              | ValueNone -> failtest "the project has a graph"

              Expect.isTrue reactive.WorkerAlive "the worker runs"
              Expect.isSome (wholeCheckHookOf graph) "the whole-check hook is registered"

              if ThreadNames.canName then
                  Expect.contains (ThreadNames.current ()) workerName "the worker is named rfs-reactive"
          }

          testTask "a graph's consumer runs on the reactive worker" {
              let! s = startSessionWith appDir [ appProject ] true ignore |> within
              use _ = disposing s
              let threads = Collections.Concurrent.ConcurrentQueue<string>()

              let service =
                  new ReactiveService(
                      s.Server.Host,
                      s.Server.Workspace,
                      s.Server.Documents,
                      (fun _ _ -> threads.Enqueue Threading.Thread.CurrentThread.Name),
                      (fun () -> None)
                  )

              try
                  do! s.Server.Host.Read(fun () -> service.QueueAll())
                  do! idle service
              finally
                  service.Dispose()

              Expect.isNonEmpty threads "a graph was built"
              Expect.all threads (fun name -> name = workerName) "the hazards and the lens titles are read off the graph thread, below normal"
          }

          testTask "Changed offers a promoted file whose edit only moved lines" {
              let! s = startSessionWith appDir [ appProject ] true ignore |> within
              use _ = disposing s
              let original = File.ReadAllText hazards
              let graph = graphOf s

              let service =
                  new ReactiveService(
                      s.Server.Host,
                      s.Server.Workspace,
                      s.Server.Documents,
                      (fun _ _ -> ()),
                      (fun () -> None),
                      quietFor = TimeSpan.FromMilliseconds 100.
                  )

              let w2Lines () =
                  match service.GraphOf graph with
                  | ValueSome g ->
                      RanvierDiagnostics.ofGraph g
                      |> List.filter (fun (file, d) ->
                          d.Code = "RVR002" && String.Equals(Path.GetFullPath file, Path.GetFullPath hazards, StringComparison.OrdinalIgnoreCase))
                      |> List.map (fun (_, d) -> d.Range.Start.Line)
                  | ValueNone -> []

              try
                  do! s.Server.Host.Read(fun () -> service.QueueAll())
                  do! idle service

                  let lines = original.Split '\n'
                  let w2 = lines |> Array.findIndex (fun l -> l.Contains "// @w2")
                  Expect.contains (w2Lines ()) w2 "RVR002 on @w2 before the edit"

                  graph.Promote hazards

                  let moved =
                      Array.concat [ lines[.. 3]; [| "" |]; lines[4..] ] |> String.concat "\n"

                  File.WriteAllText(hazards, moved)
                  do! s.Server.Workspace.FilesChanged [ hazards, Ionide.LanguageServerProtocol.Types.FileChangeType.Changed ]
                  service.Changed [ hazards ]
                  do! idle service

                  let after = w2Lines ()
                  Expect.contains after (w2 + 1) $"RVR002 moved down a line (was %d{w2}, now %A{after})"
                  Expect.isFalse (List.contains w2 after) "none at the old line"
              finally
                  File.WriteAllText(hazards, original)
                  service.Dispose()
          }

          testTask "a project without Ranvier gets no fragments" {
              let! s = startSessionWith depsDir [ depsProject ] true enable |> within
              use _ = disposing s
              let reactive = serviceOf s
              do! idle reactive

              Expect.equal reactive.FragmentCount 0 "no fragments"
              Expect.isTrue reactive.WorkerAlive "the worker runs"

              for graph in s.Server.Workspace.Projects do
                  Expect.isTrue (reactive.GraphOf graph).IsNone "no project graph"
                  Expect.isNone (wholeCheckHookOf graph) "no whole-check hook on a project without Ranvier"
          }

          testTask "a file with an error keeps its last fragments" {
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              let reactive = serviceOf s
              do! openAll s [ basics ]
              do! eventually "Basics.fs published" (fun () -> hasVersion s basics 0)
              do! s.Server.Publisher.Barrier()
              do! idle reactive
              let graph = graphOf s

              let before =
                  match reactive.GraphOf graph with
                  | ValueSome g -> g
                  | ValueNone -> failtest "the project has a graph"

              let fragments = reactive.FragmentCount

              do! s.Lsp.DidChange(basics, 1, append s basics "\nlet broken : int = \"x\"\n")

              do!
                  eventually "the error published" (fun () ->
                      publishesOf s basics |> Array.exists (fun (_, v, list) -> v = Some 1 && not list.IsEmpty))

              do! s.Server.Publisher.Barrier()
              do! idle reactive

              match reactive.GraphOf graph with
              | ValueSome after -> Expect.isTrue (obj.ReferenceEquals(before, after)) "the graph is the same object"
              | ValueNone -> failtest "the graph stays"

              Expect.equal reactive.FragmentCount fragments "the file's fragments stay"

              // Fixed, the file is extracted again: the error is what kept the graph
              do! s.Lsp.DidChange(basics, 2, replace s basics "let broken : int = \"x\"" "let mended : int = 1")
              do! eventually "the fix published" (fun () -> publishesOf s basics |> Array.exists (fun (_, v, list) -> v = Some 2 && list |> List.forall (fun d -> d.Source = "Ranvier")))
              do! s.Server.Publisher.Barrier()
              do! idle reactive

              match reactive.GraphOf graph with
              | ValueSome after -> Expect.isFalse (obj.ReferenceEquals(before, after)) "a new graph once the error is gone"
              | ValueNone -> failtest "the graph stays"
          }

          testTask "a file with no fragments leaves the graph incomplete until it has them" {
              let! s = startSessionWith appDir [ appProject ] true ignore |> within
              use _ = disposing s
              // Display.fs, the only reader of Counter.count, has a type error when the option goes on
              do! openAll s [ counter; display ]
              do! eventually "Display.fs published" (fun () -> hasVersion s display 0)
              do! s.Lsp.DidChange(display, 1, append s display "\nlet broken : int = \"x\"\n")

              do!
                  eventually "the error published" (fun () ->
                      publishesOf s display |> Array.exists (fun (_, v, list) -> v = Some 1 && not list.IsEmpty))

              enable s.Server
              let reactive = serviceOf s
              do! s.Server.Publisher.Barrier()
              do! idle reactive
              do! s.Server.Host.Read ignore
              do! s.Server.Publisher.Flushed()
              let bump = markerLine s counter "@bump"

              Expect.isFalse
                  (ranvierOf s counter |> List.exists (fun d -> d.Code = "RVR003" && d.Range.Start.Line = bump))
                  "no dead write: count's reader is in the file the graph lacks"

              let! hint = hintAt s counter "@bump"
              Expect.stringEnds (hintText hint) " + unknown" "the write hint says the graph may miss readers"

              // Mended, Display.fs is extracted, and the write hint names its effect
              do! s.Lsp.DidChange(display, 2, replace s display "let broken : int = \"x\"" "let mended : int = 1")

              do!
                  eventually "the fix published" (fun () ->
                      publishesOf s display
                      |> Array.exists (fun (_, v, list) -> v = Some 2 && list |> List.forall (fun d -> d.Source = "Ranvier")))

              do! s.Server.Publisher.Barrier()
              do! idle reactive
              let! hint = hintAt s counter "@bump"
              Expect.equal (hintText hint) "may run 1 effect · now" "the write hint, from main"
              let locations = locationsOf hint "may run"

              Expect.equal
                  [ for l in locations -> num [ "range"; "start"; "line" ] l ]
                  [ markerLine s display "@display" ]
                  "the effect in Display.fs"
          }

          testTask "a closed file not settled when the option goes on is extracted once it settles" {
              let! s = startSessionWith appDir [ appProject ] true ignore |> within
              use _ = disposing s
              let graph = graphOf s
              // Display.fs's next check waits at the gate: it is not settled when the option goes on
              let gate = new Threading.ManualResetEventSlim(false)

              graph.OnScopedCheck(fun path ->
                  if path.EndsWith "Display.fs" then
                      gate.Wait(TimeSpan.FromSeconds 60.) |> ignore)

              try
                  do! openAll s [ counter ]
                  do! eventually "Counter.fs published" (fun () -> hasVersion s counter 0)
                  // A new declaration in Counter.fs changes what Display.fs is checked against
                  do! s.Lsp.DidChange(counter, 1, append s counter "\nlet internal extraCount = 1\n")
                  do! eventually "the edit published" (fun () -> hasVersion s counter 1)
                  enable s.Server
                  let reactive = serviceOf s
                  do! s.Server.Publisher.Barrier()
                  do! idle reactive

                  match reactive.GraphOf graph with
                  | ValueSome g -> Expect.isFalse g.Complete "without Display.fs the graph is incomplete"
                  | ValueNone -> ()
              finally
                  gate.Set()

              do!
                  eventually "a complete graph, once Display.fs settles" (fun () ->
                      match (serviceOf s).GraphOf graph with
                      | ValueSome g -> g.Complete
                      | ValueNone -> false)
          }

          testTask "an edit above a unit moves its fragment without walking it" {
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              let reactive = serviceOf s
              do! openAll s [ basics ]
              do! eventually "Basics.fs published" (fun () -> hasVersion s basics 0)
              do! s.Server.Publisher.Barrier()
              do! idle reactive
              let graph = graphOf s

              let basicsLines () =
                  match reactive.GraphOf graph with
                  | ValueSome g ->
                      g,
                      g.Nodes.Keys
                      |> Seq.filter (fun site -> Path.GetFileName site.File = "Basics.fs")
                      |> Seq.map (fun site -> site.Line, site.Column)
                      |> Seq.sort
                      |> List.ofSeq
                  | ValueNone -> failtest "the project has a graph"

              let before, linesBefore = basicsLines ()
              let fragments = reactive.FragmentCount
              Expect.isNonEmpty linesBefore "Basics.fs has nodes"

              // Every walk waits on the gate: the job ends only if it reuses every unit
              let walks = new Threading.ManualResetEventSlim(false)
              reactive.HoldWalks walks
              let top = { Line = 0; Character = 0 }
              do! s.Lsp.DidChange(basics, 1, { Range = { Start = top; End = top }; Text = "\n" })
              do! eventually "the moved file published" (fun () -> hasVersion s basics 1)
              do! s.Server.Publisher.Barrier()
              do! idle reactive
              walks.Set()

              let after, linesAfter = basicsLines ()
              Expect.isFalse (obj.ReferenceEquals(before, after)) "a new graph"
              Expect.equal linesAfter [ for line, column in linesBefore -> line + 1, column ] "each node is one line lower"
              Expect.equal reactive.FragmentCount fragments "the same fragments"
          }

          testTask "a blank line mid-file moves the sites below it without walking them" {
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              let reactive = serviceOf s
              do! openAll s [ basics ]
              do! eventually "Basics.fs published" (fun () -> hasVersion s basics 0)
              do! s.Server.Publisher.Barrier()
              do! idle reactive
              let graph = graphOf s
              // 1-based: the first line of `let untracked () =`, which the blank line moves down
              let moved = 1 + (File.ReadAllLines basics |> Array.findIndex (fun l -> l.StartsWith "let untracked"))

              let sites () =
                  match reactive.GraphOf graph with
                  | ValueSome g ->
                      g,
                      g.Nodes.Keys
                      |> Seq.filter (fun site -> Path.GetFileName site.File = "Basics.fs")
                      |> Seq.map (fun site -> site.Line, site.Column)
                      |> Seq.sort
                      |> List.ofSeq
                  | ValueNone -> failtest "the project has a graph"

              let before, sitesBefore = sites ()
              let fragments = reactive.FragmentCount
              Expect.exists sitesBefore (fun (line, _) -> line < moved) "a node above the blank line"
              Expect.exists sitesBefore (fun (line, _) -> line >= moved) "a node below it"

              // Every walk waits on the gate: the job ends only if it reuses every unit
              let walks = new Threading.ManualResetEventSlim(false)
              reactive.HoldWalks walks
              let at = { Line = moved - 1; Character = 0 }
              do! s.Lsp.DidChange(basics, 1, { Range = { Start = at; End = at }; Text = "\n" })
              do! eventually "the moved file published" (fun () -> hasVersion s basics 1)
              do! s.Server.Publisher.Barrier()
              do! idle reactive
              walks.Set()

              let after, sitesAfter = sites ()
              Expect.isFalse (obj.ReferenceEquals(before, after)) "a new graph"

              Expect.equal
                  sitesAfter
                  [ for line, column in sitesBefore -> (if line >= moved then line + 1 else line), column ]
                  "each node below the blank line is one line lower, each above it where it was"

              Expect.equal reactive.FragmentCount fragments "the same fragments"
          }

          testTask "edits in a burst are joined once, after it" {
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              let reactive = serviceOf s
              let calls = Path.Combine(appDir, "Calls.fs")
              do! openAndSettle s [ basics; calls ]
              let joins = reactive.Joins

              // Each edit's job ends long before the next edit's: well inside the join delay of each other
              do! s.Lsp.DidChange(basics, 1, append s basics "\n// burst one\n")
              do! eventually "the first edit published" (fun () -> hasVersion s basics 1)
              do! s.Lsp.DidChange(calls, 1, append s calls "\n// burst two\n")
              do! eventually "the second edit published" (fun () -> hasVersion s calls 1)
              do! s.Server.Publisher.Barrier()
              do! idle reactive

              Expect.equal (reactive.Joins - joins) 1 "one join for both edits"
          }

          testTask "a change to the module header extracts the file's units again" {
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              let calls = Path.Combine(appDir, "Calls.fs")
              do! openAndSettle s [ calls ]
              let reactive = serviceOf s
              let graph = graphOf s

              let shared () =
                  match reactive.GraphOf graph with
                  | ValueSome g ->
                      let line = 1 + markerLine s calls "@shared"
                      g.Nodes |> Seq.find (fun kv -> Path.GetFileName kv.Key.File = "Calls.fs" && kv.Key.Line = line)
                  | ValueNone -> failtest "the project has a graph"

              Expect.isTrue (shared ()).Value.Escapes "a public module value escapes"

              // Only the header changes: no declaration's text does
              do! s.Lsp.DidChange(calls, 1, replace s calls "module Calls" "module internal Calls")
              do! eventually "the edit published" (fun () -> hasVersion s calls 1)
              do! s.Server.Publisher.Barrier()
              do! idle reactive

              Expect.isFalse (shared ()).Value.Escapes "in an internal module it stays in the assembly"
          }

          testTask "the hook's results of an older result of the same text are not read" {
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              let reactive = serviceOf s
              do! idle reactive
              let graph = graphOf s
              let program = Path.Combine(appDir, "Program.fs")
              let calls = Path.Combine(appDir, "Calls.fs")
              let hook = Expect.wantSome (wholeCheckHookOf graph) "the whole-check hook is registered"

              let read () =
                  graph.ReadFile(
                      program,
                      (fun (view: FileView) -> struct (view.Result, view.Version, view.Result.CheckResultsNotKept)),
                      Threading.CancellationToken.None
                  )

              let! struct (older, olderVersion, olderResults) = read ()

              // Program.fs calls Calls.add: a new declaration in Calls.fs checks the closed Program.fs again, same text
              do! openAll s [ calls ]
              do! eventually "Calls.fs published" (fun () -> hasVersion s calls 0)
              do! s.Lsp.DidChange(calls, 1, append s calls "\nlet extraOne = 1\n")
              do! eventually "the edit published" (fun () -> hasVersion s calls 1)

              let mutable newer = struct (older, olderVersion, olderResults)
              let mutable found = false
              let clock = Stopwatch.StartNew()

              while not found do
                  let! struct (result, version, results) = read ()

                  if not (obj.ReferenceEquals(result, older)) then
                      Expect.equal version olderVersion "Program.fs has the same text version"
                      newer <- struct (result, version, results)
                      found <- true
                  elif clock.Elapsed > TimeSpan.FromSeconds 60. then
                      failtest "Program.fs was not checked again"
                  else
                      do! Task.Delay 50

              do! s.Server.Publisher.Barrier()
              do! idle reactive
              let uses = reactive.SlotUses
              let graphBefore = reactive.GraphOf graph

              // The older result's check results, offered as the hook would offer them: the job reads the newer result
              hook program olderVersion older olderResults
              do! idle reactive
              Expect.equal reactive.SlotUses uses "an older result's entry is not read"

              Expect.isFalse
                  (match graphBefore, reactive.GraphOf graph with
                   | ValueSome a, ValueSome b -> obj.ReferenceEquals(a, b)
                   | _ -> true)
                  "the job ran, on the newer result"

              let struct (current, version, currentResults) = newer
              hook program version current currentResults
              do! idle reactive
              Expect.equal reactive.SlotUses (uses + 1) "the entry of the result read is"
          }

          testTask "the hook's entry of the result a job reads is released when the job ends" {
              let walks = new Threading.ManualResetEventSlim(false)

              let! s =
                  startSessionWith appDir [ appProject ] true (fun server ->
                      server.EnableRanvierAnalysis()
                      server.Reactive.Value.HoldWalks walks)
                  |> within

              use _ = disposing s
              let reactive = serviceOf s
              let graph = graphOf s
              // Attached on the graph thread after the option goes on; Idle cannot tell while the walks are held
              do! eventually "the whole-check hook is registered" (fun () -> (wholeCheckHookOf graph).IsSome)
              let hook = (wholeCheckHookOf graph).Value

              let! struct (result, version, results) =
                  graph.ReadFile(
                      basics,
                      (fun (view: FileView) -> struct (view.Result, view.Version, view.Result.CheckResultsNotKept)),
                      Threading.CancellationToken.None
                  )

              // Closed Basics.fs is the first job: it reads that result, checked again, and waits at its first walk
              do! eventually "the Basics.fs job planned" (fun () -> obj.ReferenceEquals(reactive.RunningResult, box result))
              hook basics version result results
              walks.Set()
              do! idle reactive
              Expect.equal reactive.SlotCount 0 "the entry of the result the job read is gone"

              // The slot still has room: a later entry is stored, and read
              let uses = reactive.SlotUses
              hook basics version result results
              do! idle reactive
              Expect.equal reactive.SlotUses (uses + 1) "a later entry is read"
              Expect.equal reactive.SlotCount 0 "and released"
          }

          testTask "a job that cannot open its file still releases its slot entry" {
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              let reactive = serviceOf s
              do! idle reactive
              let graph = graphOf s
              let hook = Expect.wantSome (wholeCheckHookOf graph) "the whole-check hook is registered"

              let! struct (result, version, results) =
                  graph.ReadFile(
                      basics,
                      (fun (view: FileView) -> struct (view.Result, view.Version, view.Result.CheckResultsNotKept)),
                      Threading.CancellationToken.None
                  )

              // Not a source file of the project: the job's ReadFile throws
              hook (Path.Combine(appDir, "Missing.fs")) version result results
              do! idle reactive
              Expect.equal reactive.SlotCount 0 "the entry is released"
          }

          testTask "an edit of an open file wakes only the open files" {
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              let reactive = serviceOf s
              do! openAll s [ basics ]
              do! eventually "Basics.fs published" (fun () -> hasVersion s basics 0)
              do! s.Server.Publisher.Barrier()
              do! idle reactive
              let runs = reactive.WatchRuns
              let visits = reactive.WatchVisits

              do! s.Lsp.DidChange(basics, 1, append s basics "\n// a comment\n")
              do! eventually "the edit published" (fun () -> hasVersion s basics 1)
              do! s.Server.Publisher.Barrier()
              do! idle reactive
              let runs = reactive.WatchRuns - runs
              let visits = reactive.WatchVisits - visits

              Expect.isGreaterThan runs 0 "the edit ran the effect"
              Expect.isLessThanOrEqual visits runs "each run looks at the one open file, not every file of the project"
          }

          testTask "turning it off drops everything" {
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              let reactive = serviceOf s
              do! idle reactive
              let graph = graphOf s

              Expect.isTrue reactive.WorkerAlive "the worker runs before"
              Expect.isGreaterThan reactive.FragmentCount 0 "fragments before"

              off s.Server

              Expect.isNone s.Server.Reactive "the service is gone"
              Expect.isFalse reactive.WorkerAlive "the worker was joined"
              Expect.equal reactive.FragmentCount 0 "fragments are dropped"
              Expect.isTrue (reactive.GraphOf graph).IsNone "project graphs are dropped"

              for graph in s.Server.Workspace.Projects do
                  Expect.isNone (wholeCheckHookOf graph) "the whole-check hook is cleared"

              Expect.isFalse (ThreadNames.current () |> List.contains workerName) "no rfs-reactive thread is left"
          }

          testTask "toggling while jobs run leaves nothing behind" {
              let! s = startSessionWith appDir [ appProject ] true ignore |> within
              use _ = disposing s
              do! openAll s [ basics ]
              do! eventually "Basics.fs published" (fun () -> hasVersion s basics 0)
              let services = Collections.Generic.List<ReactiveService>()

              let on () =
                  enable s.Server
                  services.Add(serviceOf s)

              on ()
              do! s.Lsp.DidChange(basics, 1, append s basics "\nlet more = 1\n")
              off s.Server
              on ()
              off s.Server

              Expect.isNone s.Server.Reactive "the option is off"
              Expect.equal services.Count 2 "two services were made"

              for service in services do
                  Expect.isFalse service.WorkerAlive "each worker was joined"
                  Expect.equal service.FragmentCount 0 "each service dropped its fragments"

              do! eventually "the edit published" (fun () -> hasVersion s basics 1)
              do! s.Server.Publisher.Flushed()

              for graph in s.Server.Workspace.Projects do
                  Expect.isNone (wholeCheckHookOf graph) "no whole-check hook is left"

              Expect.isFalse (ThreadNames.current () |> List.contains workerName) "no rfs-reactive thread is left"
              Expect.isFalse (hasRanvierDiagnostic s) "no Ranvier-source diagnostic was published"
          }

          testTask "a write hint shows what it may run" {
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              do! openAndSettle s [ basics ]
              let! hint = hintAt s basics "@write2"
              Expect.equal (hintText hint) "may run 1 effect · via 1 memo · at end of batch" "the text"
              let effects = partsOf hint |> List.find (fun p -> (text [ "value" ] p).StartsWith "may run")
              Expect.equal (text [ "command"; "command" ] effects) "fsharp.showReferences" "the command"
              let arguments = (below [ "command"; "arguments" ] effects).AsArray()
              Expect.equal (arguments.[0].GetValue<string>()) (Paths.toUri basics) "the uri"
              let locations = locationsOf hint "may run"
              Expect.equal locations.Length 1 "one effect"
              Expect.equal (num [ "range"; "start"; "line" ] locations.[0]) (markerLine s basics "@logEffect") "at @logEffect"
              Expect.equal (arguments.[1].["line"].GetValue<int>()) (markerLine s basics "@write2") "the write's line"

              Expect.equal
                  (arguments.[1].["character"].GetValue<int>())
                  ((s.Lsp.Text basics).Split('\n').[markerLine s basics "@write2"].IndexOf "count.Value")
                  "the write's start column"

              Expect.equal (partsOf hint |> List.filter (fun p -> not (isNull (below [ "command" ] p)))).Length 1 "only the effects part links"
              Expect.isTrue ((below [ "paddingLeft" ] hint).GetValue<bool>()) "padded on the left"
              Expect.isNull (below [ "kind" ] hint) "no kind"
              Expect.isNull (below [ "textEdits" ] hint) "no text edits"
              Expect.isNull (below [ "tooltip" ] hint) "no tooltip"
          }

          testTask "a hint comes only for a write that ends inside the range" {
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              do! openAndSettle s [ basics ]
              let line = markerLine s basics "@write2"
              let parameters = textDocument [ "uri", JsonValue.Create(Paths.toUri basics) ]

              parameters["range"] <-
                  JsonNode.Parse $"""{{"start":{{"line":%d{line},"character":0}},"end":{{"line":%d{line + 1},"character":0}}}}"""

              let! (answer: JsonNode), _ = s.Lsp.Request("textDocument/inlayHint", parameters)

              let ranvier =
                  [ for (h: JsonNode) in answer.AsArray() do
                        if below [ "label" ] h :? JsonArray then
                            yield h ]

              Expect.equal [ for h in ranvier -> num [ "position"; "line" ] h ] [ line ] "only the hint of the write on that line"
          }

          testTask "the hint sits at the end of its line" {
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              do! openAndSettle s [ basics ]
              let! hint = hintAt s basics "@write2"
              let line = (s.Lsp.Text basics).Split('\n').[markerLine s basics "@write2"].TrimEnd '\r'
              Expect.equal (num [ "position"; "character" ] hint) line.Length "the character is the line's length"
          }

          testTask "several writes on one line get a hint each" {
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              do! openAndSettle s [ basics ]
              let! hints = hintsAt s basics "@twoWrites"
              Expect.equal (hints |> List.map hintText) [ "wakes nothing"; "may run 1 effect" ] "p's write, then q's, in column order"
              let positions = hints |> List.map (fun h -> num [ "position"; "line" ] h, num [ "position"; "character" ] h)
              Expect.equal (List.distinct positions).Length 1 "at one position"
          }

          testTask "no write lens is sent while on" {
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              do! openAndSettle s [ basics ]
              let! lenses = lensesOf s basics
              Expect.isTrue (lenses |> List.exists (fun l -> text [ "data"; "kind" ] l = "ranvierWake")) "the wake lenses are there"

              for l in lenses do
                  Expect.notEqual (text [ "data"; "kind" ] l) "ranvierWrite" "no write lens"
          }

          testTask "a write a binding reads links its binding" {
              let! s = startSessionWith viewDir [ viewProject ] true enable |> within
              use _ = disposing s
              do! openAndSettle s [ views ]
              let! hint = hintAt s views "@vlabelw"
              Expect.equal (hintText hint) "updates 2 bindings · now" "the text"
              let locations = locationsOf hint "updates"
              Expect.equal [ for l in locations -> num [ "range"; "start"; "line" ] l ] [ markerLine s views "@bLabel"; markerLine s views "@bFrom" ] "the two bindings, in site order"
          }

          testTask "the analysis's hints come whatever the type and parameter hint settings" {
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              let hintsOff = JObject(JProperty("TypeAnnotations", false), JProperty("ParameterNames", false))
              let settings = JObject(JProperty("RanvierAnalysis", true), JProperty("InlayHints", hintsOff))
              s.Server.UpdateConfig settings
              Expect.isFalse (s.Server.Config.InlayHints.TypeAnnotations) "the type hints are off"
              do! openAndSettle s [ basics ]
              let! all = hintsOf s basics
              Expect.isNonEmpty all "the Ranvier hints are there"
              Expect.isTrue (all |> List.forall (fun h -> below [ "label" ] h :? JsonArray)) "and no others"
              let! hint = hintAt s basics "@write2"
              Expect.equal (hintText hint) "may run 1 effect · via 1 memo · at end of batch" "the write's"
          }

          testTask "with the option off the hints are today's" {
              let! s = startSessionWith appDir [ appProject ] true ignore |> within
              use _ = disposing s
              do! openAll s [ basics ]
              do! eventually "Basics.fs published" (fun () -> hasVersion s basics 0)
              do! s.Server.Publisher.Barrier()
              let! served = hintsOf s basics
              Expect.isNonEmpty served "today's hints are there"
              let lines = (s.Lsp.Text basics).Split '\n'
              let range: Ionide.LanguageServerProtocol.Types.Range =
                  { Start = { Line = 0u; Character = 0u }
                    End = { Line = uint32 (lines.Length + 1); Character = 0u } }
              let graph = graphOf s

              let! (direct: Ionide.LanguageServerProtocol.Types.InlayHint[] option) = InlayHints.provide (s.Server.Config).InlayHints graph basics range Threading.CancellationToken.None |> within
              let today = Expect.wantSome direct "the provider answers"
              let today = today |> Array.toList

              let todayParts (h: Ionide.LanguageServerProtocol.Types.InlayHint) =
                  match h.Label with
                  | Ionide.LanguageServerProtocol.Types.U2.C1 text -> [ text ]
                  | Ionide.LanguageServerProtocol.Types.U2.C2 parts -> [ for (p: Ionide.LanguageServerProtocol.Types.InlayHintLabelPart) in parts -> p.Value ]

              let servedParts (h: JsonNode) =
                  match below [ "label" ] h with
                  | :? JsonArray as parts -> [ for p in parts -> text [ "value" ] p ]
                  | label -> [ label.GetValue<string>() ]

              Expect.equal (List.length served) (List.length today) "as many hints"

              for served, (today: Ionide.LanguageServerProtocol.Types.InlayHint) in List.zip served today do
                  Expect.equal
                      (num [ "position"; "line" ] served, num [ "position"; "character" ] served)
                      (int today.Position.Line, int today.Position.Character)
                      "the position"

                  Expect.equal (servedParts served) (todayParts today) "the label, part for part"
          }

          testTask "a wake lens lists its write sites" {
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              do! openAndSettle s [ basics ]
              let! lens = lensAt s basics "ranvierWake" "@logEffect"
              let! resolved = resolveLens s lens
              Expect.equal (text [ "command"; "title" ] resolved) "woken by 1 signal · 2 write sites" "the title"
              Expect.equal (text [ "command"; "command" ] resolved) "fsharp.showReferences" "the command"
              let locations = (below [ "command"; "arguments" ] resolved).AsArray().[2].AsArray()
              let lines = [ for l in locations -> num [ "range"; "start"; "line" ] l ] |> List.sort
              let writes = [ markerLine s basics "@write1"; markerLine s basics "@write2" ]
              Expect.equal lines writes "the write sites"
          }

          testTask "a hint with an empty list has no command" {
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              let calls = Path.Combine(appDir, "Calls.fs")
              do! openAndSettle s [ calls ]
              let! write = hintAt s calls "@writeD"
              Expect.equal (hintText write) "wakes nothing" "the write hint"

              for part in partsOf write do
                  Expect.isNull (below [ "command" ] part) "no part has a command"
          }

          testTask "a lens with an empty list has a title and no command, as the references lens does" {
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              let calls = Path.Combine(appDir, "Calls.fs")
              do! openAndSettle s [ calls ]

              let! wake = lensAt s calls "ranvierWake" "@iterReader"
              let! resolvedWake = resolveLens s wake
              Expect.stringContains (text [ "command"; "title" ] resolvedWake) "0 write sites" "the wake lens"
              Expect.equal (text [ "command"; "command" ] resolvedWake) "" "it has no command"
              Expect.isNull (below [ "command"; "arguments" ] resolvedWake) "and no arguments"
          }

          testTask "a line with a wake lens has no signature or references lens" {
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              let calls = Path.Combine(appDir, "Calls.fs")
              do! openAndSettle s [ calls ]
              let! kinds = lensKindsAt s calls "@iterReader"
              Expect.equal kinds [ "ranvierWake" ] "the wake lens, and no other"
          }

          testTask "a named effect's line has only its wake lens" {
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              let calls = Path.Combine(appDir, "Calls.fs")
              do! openAndSettle s [ calls ]
              let! kinds = lensKindsAt s calls "@watcher"
              Expect.equal kinds [ "ranvierWake" ] "the wake lens, and no other"
          }

          testTask "other declarations keep their lenses" {
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              do! openAndSettle s [ basics ]
              let! kinds = lensKindsAt s basics "@plain"
              Expect.equal (List.sort kinds) [ "references"; "signature" ] "the function has both"
          }

          testTask "replaceCodeLens keeps the Ranvier lenses" {
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              do! openAndSettle s [ basics ]
              s.Server.UpdateConfig(JObject(JProperty("LineLens", JObject(JProperty("Enabled", "replaceCodeLens")))))
              let! lenses = lensesOf s basics
              Expect.isNonEmpty lenses "there is at least one"

              for l in lenses do
                  Expect.equal (text [ "data"; "kind" ] l) "ranvierWake" "only Ranvier lenses"
          }

          testTask "with the option off replaceCodeLens sends no lens" {
              let! s = startSessionWith appDir [ appProject ] true ignore |> within
              use _ = disposing s
              do! openAll s [ basics ]
              do! eventually "Basics.fs published" (fun () -> hasVersion s basics 0)
              do! s.Server.Publisher.Barrier()
              s.Server.UpdateConfig(JObject(JProperty("LineLens", JObject(JProperty("Enabled", "replaceCodeLens")))))
              let! lenses = lensesOf s basics
              Expect.isEmpty lenses "no lens"
          }

          testTask "with the option off the lenses are today's" {
              let! s = startSessionWith appDir [ appProject ] true ignore |> within
              use _ = disposing s
              do! openAll s [ basics ]
              do! eventually "Basics.fs published" (fun () -> hasVersion s basics 0)
              do! s.Server.Publisher.Barrier()
              let! lenses = lensesOf s basics
              // Taken with the analysis off, before this change: kind and 0-based line, in the order sent
              let today =
                  [ "signature", 22; "references", 22
                    "signature", 5; "references", 5
                    "signature", 27; "references", 27
                    "signature", 29; "references", 29
                    "signature", 14; "references", 14 ]

              Expect.equal [ for l in lenses -> text [ "data"; "kind" ] l, num [ "data"; "line" ] l ] today "the lenses"
          }

          testTask "no Ranvier lens kinds while off" {
              let! s = startSessionWith appDir [ appProject ] true ignore |> within
              use _ = disposing s
              do! openAll s [ basics ]
              do! eventually "Basics.fs published" (fun () -> hasVersion s basics 0)
              do! s.Server.Publisher.Barrier()
              let! lenses = lensesOf s basics
              Expect.isNonEmpty lenses "the ordinary lenses are there"

              for l in lenses do
                  Expect.isFalse ((text [ "data"; "kind" ] l).StartsWith "ranvier") "no Ranvier kind"
          }

          testTask "a wake lens moves with its effect after an edit above it" {
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              let reactive = serviceOf s
              do! openAndSettle s [ basics ]
              let before = markerLine s basics "@logEffect"
              let! lens = lensAt s basics "ranvierWake" "@logEffect"
              Expect.equal (num [ "data"; "line" ] lens) before "the lens is on the effect"
              // The refreshes after the first graphs, counted once they have all landed
              let! sent = settledRefreshes s
              let one = { Line = 1; Character = 0 }
              do! s.Lsp.DidChange(basics, 1, { Range = { Start = one; End = one }; Text = "\n" })
              do! eventually "the edit published" (fun () -> hasVersion s basics 1)
              do! s.Server.Publisher.Barrier()
              do! idle reactive
              do! eventually "the client was asked to refresh" (fun () -> refreshes s > sent)

              Expect.equal (markerLine s basics "@logEffect") (before + 1) "the effect moved down"
              let! moved = lensAt s basics "ranvierWake" "@logEffect"
              Expect.equal (num [ "data"; "line" ] moved) (before + 1) "the lens moved with it"
          }

          testTask "a hint moves with its write after an edit above it" {
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              let reactive = serviceOf s
              do! openAndSettle s [ basics ]
              let before = markerLine s basics "@write2"
              let! hint = hintAt s basics "@write2"
              Expect.equal (num [ "position"; "line" ] hint) before "the hint is on the write"
              let! sent = settledHintRefreshes s
              let one = { Line = 1; Character = 0 }
              do! s.Lsp.DidChange(basics, 1, { Range = { Start = one; End = one }; Text = "\n" })
              do! eventually "the edit published" (fun () -> hasVersion s basics 1)
              do! s.Server.Publisher.Barrier()
              do! idle reactive
              do! eventually "the client was asked to refresh hints" (fun () -> hintRefreshes s > sent)

              Expect.equal (markerLine s basics "@write2") (before + 1) "the write moved down"
              let! moved = hintAt s basics "@write2"
              Expect.equal (num [ "position"; "line" ] moved) (before + 1) "the hint moved with it"
              Expect.equal (hintText moved) "may run 1 effect · via 1 memo · at end of batch" "and says the same"
          }

          testTask "the client is asked to refresh hints when a hint changes" {
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              let reactive = serviceOf s
              do! openAndSettle s [ basics ]
              let! sent = settledHintRefreshes s
              // The write's effect goes: its hint says it wakes nothing more than the memo
              do! s.Lsp.DidChange(basics, 1, replace s basics "createEffect (fun () -> log.Add doubled.Value) |> ignore" "ignore log")
              do! eventually "the edit published" (fun () -> hasVersion s basics 1)
              do! s.Server.Publisher.Barrier()
              do! idle reactive
              do! eventually "the client was asked to refresh hints" (fun () -> hintRefreshes s = sent + 1)
              let! changed = hintAt s basics "@write2"
              Expect.notEqual (hintText changed) "may run 1 effect · via 1 memo · at end of batch" "the hint changed"
              // A refresh the text does not call for is not sent
              do! Task.Delay 500
              Expect.equal (hintRefreshes s) (sent + 1) "one more, and no more"
          }

          testTask "a client that declares no hint refresh support is sent none" {
              let! s = startSessionDeclaring false appDir [ appProject ] true enable |> within
              use _ = disposing s
              let reactive = serviceOf s
              do! openAndSettle s [ basics ]
              let! sent = settledRefreshes s
              let one = { Line = 1; Character = 0 }
              do! s.Lsp.DidChange(basics, 1, { Range = { Start = one; End = one }; Text = "\n" })
              do! eventually "the edit published" (fun () -> hasVersion s basics 1)
              do! s.Server.Publisher.Barrier()
              do! idle reactive
              // The lens refresh, sent in the same step as a hint refresh would be, has come
              do! eventually "the lens refresh" (fun () -> refreshes s > sent)
              do! s.Server.Host.Read ignore
              off s.Server
              do! eventually "the lens refresh after the off" (fun () -> refreshes s > sent + 1)
              Expect.equal (hintRefreshes s) 0 "no hint refresh"
          }

          testTask "turning it off asks the client to refresh hints, and the hints are gone" {
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              do! openAndSettle s [ basics ]
              let! before = hintsOf s basics
              Expect.isTrue (before |> List.exists (fun h -> below [ "label" ] h :? JsonArray)) "Ranvier hints exist while on"
              let! sent = settledHintRefreshes s
              off s.Server
              do! eventually "the client was asked to refresh hints after the off" (fun () -> hintRefreshes s > sent)
              let! after = hintsOf s basics
              Expect.isFalse (after |> List.exists (fun h -> below [ "label" ] h :? JsonArray)) "no Ranvier hint"
              Expect.isNonEmpty after "the ordinary hints stay"
          }

          testTask "turning it off asks the client to refresh, and the lenses are gone" {
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              do! openAndSettle s [ basics ]
              let! before = lensesOf s basics
              Expect.isTrue (before |> List.exists (fun l -> (text [ "data"; "kind" ] l).StartsWith "ranvier")) "Ranvier lenses exist while on"
              let! sent = settledRefreshes s
              off s.Server
              do! eventually "the client was asked to refresh after the off" (fun () -> refreshes s > sent)
              let! after = lensesOf s basics
              Expect.isNonEmpty after "the ordinary lenses stay"

              for l in after do
                  Expect.isFalse ((text [ "data"; "kind" ] l).StartsWith "ranvier") "no Ranvier kind"
          }

          testTask "a violated hazard is a warning on the write" {
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              do! openAndSettle s [ hazards ]
              do! s.Server.Publisher.Flushed()
              do! eventually "the hazards are published" (fun () -> (ranvierOf s hazards).Length >= 2)
              let found = ranvierOf s hazards

              let at (code: string) (marker: string) =
                  match found |> List.filter (fun d -> d.Code = code && d.Range.Start.Line = markerLine s hazards marker) with
                  | [ d ] -> d
                  | other -> failtest $"expected one %s{code} at %s{marker}, found %d{other.Length}"

              let w2 = at "RVR002" "@w2"
              let dead = at "RVR003" "@deadWrite"
              Expect.equal w2.Severity 2 "a warning"
              Expect.equal w2.Source "Ranvier" "its own source"
              Expect.equal dead.Severity 2 "a warning"
              Expect.equal dead.Source "Ranvier" "its own source"
              Expect.isTrue (found |> List.forall (fun d -> d.Severity = 2)) "only warnings"
          }

          testTask "compiler diagnostics are not held for hazards" {
              let walks = new Threading.ManualResetEventSlim(false)
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              let reactive = serviceOf s
              do! openAndSettle s [ hazards ]
              reactive.HoldWalks walks

              try
                  do! s.Lsp.DidChange(hazards, 1, append s hazards "\nlet brokenOnPurpose : int = \"text\"\n")

                  do!
                      eventually "the compiler's diagnostic is published with the walks held" (fun () ->
                          publishesOf s hazards
                          |> Array.exists (fun (_, v, list) ->
                              v = Some 1 && list |> List.exists (fun d -> d.Source <> "Ranvier" && d.Severity = 1)))
              finally
                  walks.Set()

              do! idle reactive
          }

          testTask "a job that ends after the option is off publishes no hazards" {
              let walks = new Threading.ManualResetEventSlim(false)
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              let reactive = serviceOf s
              do! openAndSettle s [ hazards ]
              do! eventually "the hazards are published" (fun () -> not (ranvierOf s hazards).IsEmpty)
              // The next job parks in its walk; the option goes off, and the job is let go as it does
              reactive.HoldWalks walks
              do! s.Lsp.DidChange(hazards, 1, append s hazards "\n// an edit\n")
              do! eventually "the edit published" (fun () -> hasVersion s hazards 1)
              let turnedOff = Task.Run(fun () -> off s.Server)
              walks.Set()
              do! turnedOff
              do! s.Server.Publisher.Flushed()
              do! s.Server.Host.Read(fun () -> ())
              do! s.Server.Publisher.Flushed()

              let _, _, list = publishesOf s hazards |> Array.last
              Expect.isFalse (list |> List.exists (fun d -> d.Source = "Ranvier")) "no Ranvier diagnostic after the off"
          }

          testTask "unknown verdicts publish nothing" {
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              do! openAndSettle s [ unknowns ]
              do! s.Server.Publisher.Flushed()
              let line = markerLine s unknowns "@writeO"
              Expect.isEmpty (ranvierOf s unknowns |> List.filter (fun d -> d.Range.Start.Line = line)) "nothing at the unknown write"
          }

          testTask "a node a friend assembly may read is not dead" {
              let project = Path.Combine(friendsDir, "ReactiveFriends.fsproj")
              let! s = startSessionWith friendsDir [ project ] true enable |> within
              use _ = disposing s
              do! openAndSettle s [ friends ]
              do! eventually "the hazards are published" (fun () -> not (ranvierOf s friends).IsEmpty)
              let dead = ranvierOf s friends |> List.filter (fun d -> d.Code = "RVR003") |> List.map _.Range.Start.Line

              Expect.contains dead (markerLine s friends "@touchAlone") "a private node nothing reads is dead"

              Expect.isFalse
                  (List.contains (markerLine s friends "@touchShared") dead)
                  "InternalsVisibleTo lets Friend read the internal node"
          }

          testTask "an InternalsVisibleTo attribute in a source file opens the internal functions to friends" {
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              do! openAndSettle s [ hazards ]
              let w2 () = ranvierOf s hazards |> List.exists (fun d -> d.Code = "RVR002" && d.Range.Start.Line = markerLine s hazards "@w2")
              do! eventually "RVR002 on @w2, where main is twoWrites' only caller" w2

              let attribute = "\n[<assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"Friend\")>]\ndo ()\n"
              do! s.Lsp.DidChange(hazards, 1, append s hazards attribute)
              do! eventually "the edit published" (fun () -> hasVersion s hazards 1)
              do! s.Server.Publisher.Barrier()
              do! idle (serviceOf s)
              do! s.Server.Host.Read ignore
              do! s.Server.Publisher.Flushed()

              Expect.isFalse (w2 ()) "Friend may call twoWrites, in a context the graph cannot see"
          }

          testTask "turning it off withdraws hazards" {
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              do! openAndSettle s [ hazards ]
              do! eventually "the hazards are published" (fun () -> not (ranvierOf s hazards).IsEmpty)
              off s.Server
              do! s.Server.Publisher.Flushed()
              let _, _, list = publishesOf s hazards |> Array.last
              Expect.isFalse (list |> List.exists (fun d -> d.Source = "Ranvier")) "the last publish has no Ranvier diagnostic"
          }

          testTask "the commands are advertised" {
              let! (lsp: LspClient), (owner: IDisposable), _ = TestServer.startCapturing ()

              try
                  let parameters = JsonNode.Parse """{"processId":null,"rootUri":null,"capabilities":{}}"""
                  let! (reply: JsonNode), _ = lsp.Request("initialize", parameters) |> within
                  do! lsp.Notify("initialized", JsonObject())
                  let advertised = below [ "capabilities"; "executeCommandProvider"; "commands" ] reply
                  let commands = [ for c in advertised.AsArray() -> c.GetValue<string>() ]
                  Expect.equal
                      commands
                      [ "ranvier.hold"
                        "ranvier.toggle"
                        "ranvier.status"
                        "ranvier.graph"
                        "ranvier.details"
                        "ranvier.preview.list"
                        "ranvier.preview.generate" ]
                      "every command, in that order"

                  // An advertised command is one the server routes: with the analysis off each is answered, with null.
                  // The preview commands answer a list and a generation with it off (PreviewCommandTests); with no file
                  // named and no project loaded they answer null as well.
                  for c in commands do
                      let! answer = execute lsp c null |> within
                      Expect.isNull answer $"%s{c} is answered with null"
              finally
                  owner.Dispose()
          }

          testTask "ranvier.status lists the analysed project, and its stamp grows with each graph" {
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              do! openAndSettle s [ basics ]
              let! status = execute s.Lsp "ranvier.status" null |> within
              Expect.equal (num [ "protocol" ] status) 1 "protocol 1"
              let stamp = num [ "stamp" ] status
              Expect.isGreaterThan stamp 0 "a graph was built"
              let app = projectNamed "ReactiveApp" status
              Expect.isTrue (flag [ "built" ] app) "its graph is built"
              Expect.isGreaterThan (num [ "nodes" ] app) 0 "it has nodes"
              Expect.isTrue (String.Equals(text [ "path" ] app, appProject, StringComparison.OrdinalIgnoreCase)) "its project file"

              do! s.Lsp.DidChange(basics, 1, append s basics "\nlet extra () = createSignal 0 // @extra\n")
              do! eventually "the edit published" (fun () -> hasVersion s basics 1)
              do! s.Server.Publisher.Barrier()
              do! idle (serviceOf s)
              let! after = execute s.Lsp "ranvier.status" null |> within
              Expect.isGreaterThan (num [ "stamp" ] after) stamp "the edit built the graph again"
              Expect.equal (num [ "nodes" ] (projectNamed "ReactiveApp" after)) (num [ "nodes" ] app + 1) "with one more node"
          }

          testTask "ranvier.graph gives a file's nodes, reads and writes" {
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              do! openAndSettle s [ basics ]
              let! graph = execute s.Lsp "ranvier.graph" (graphArgs "file" basics 0) |> within
              Expect.equal (text [ "scope" ] graph) "file" "the file scope"
              Expect.isFalse (flag [ "truncated" ] graph) "not truncated"
              let count = nodeAt s basics "@count" graph
              Expect.equal (text [ "kind" ] count) "signal" "count is a signal"
              Expect.equal (text [ "label" ] count) "count" "named count"
              let doubled = nodeAt s basics "@doubled" graph
              Expect.equal (text [ "kind" ] doubled) "memo" "doubled is a memo"
              let effect = nodeAt s basics "@logEffect" graph
              Expect.equal (text [ "kind" ] effect) "effect" "the effect"

              let reads = [ for r in (below [ "reads" ] graph).AsArray() -> text [ "source" ] r, text [ "reader" ] r, flag [ "must" ] r ]
              Expect.contains reads (text [ "id" ] count, text [ "id" ] doubled, true) "doubled reads count on every run"
              Expect.contains reads (text [ "id" ] doubled, text [ "id" ] effect, true) "the effect reads doubled"
              let s' = nodeAt s basics "@s" graph
              let mayRead = nodeAt s basics "@mayRead" graph
              Expect.contains reads (text [ "id" ] s', text [ "id" ] mayRead, false) "a read on some runs is not a must"

              let write1 = writeAt s basics "@write1" graph
              Expect.equal [ for t in (below [ "targets" ] write1).AsArray() -> t.GetValue<string>() ] [ text [ "id" ] count ] "write1 writes count"
              // counter is public, so the callers of its body are unseen
              Expect.equal [ for c in (below [ "contexts" ] write1).AsArray() -> c.GetValue<string>() ] [ "unknown" ] "in an unseen context"
              let write2 = writeAt s basics "@write2" graph
              Expect.equal [ for c in (below [ "contexts" ] write2).AsArray() -> c.GetValue<string>() ] [ "batch" ] "in a batch"

              for n in (below [ "nodes" ] graph).AsArray() do
                  Expect.isTrue (String.Equals(text [ "at"; "file" ] n, basics, StringComparison.OrdinalIgnoreCase)) "every node of Basics.fs's own graph is in Basics.fs"
          }

          testTask "ranvier.graph keeps at most maxNodes, and only the reads between them" {
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              do! openAndSettle s [ basics ]
              let! graph = execute s.Lsp "ranvier.graph" (graphArgs "file" basics 2) |> within
              Expect.isTrue (flag [ "truncated" ] graph) "truncated"
              let ids = [ for n in (below [ "nodes" ] graph).AsArray() -> text [ "id" ] n ]
              Expect.equal ids.Length 2 "two nodes"
              Expect.isGreaterThan (num [ "totalNodes" ] graph) 2 "of more"

              for r in (below [ "reads" ] graph).AsArray() do
                  Expect.contains ids (text [ "source" ] r) "a read's source is kept"
                  Expect.contains ids (text [ "reader" ] r) "a read's reader is kept"
          }

          testTask "ranvier.graph's violated hazards are the published Ranvier diagnostics" {
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              do! openAndSettle s [ hazards ]
              do! eventually "the hazards are published" (fun () -> not (ranvierOf s hazards).IsEmpty)
              let! graph = execute s.Lsp "ranvier.graph" (graphArgs "file" hazards 0) |> within

              let violated =
                  [ for h in (below [ "hazards" ] graph).AsArray() do
                        if text [ "verdict" ] h = "violated" && String.Equals(text [ "at"; "file" ] h, hazards, StringComparison.OrdinalIgnoreCase) then
                            yield text [ "code" ] h, num [ "at"; "line" ] h - 1 ]
                  |> List.sort

              let published = ranvierOf s hazards |> List.map (fun d -> d.Code, d.Range.Start.Line) |> List.distinct |> List.sort
              Expect.equal violated published "the same codes on the same lines"
              Expect.contains violated ("RVR001", markerLine s hazards "@looper") "the loop's feedback write"

              let! without = execute s.Lsp "ranvier.graph" (graphArgsWith "file" hazards 0 true) |> within
              Expect.equal ((below [ "hazards" ] without).AsArray().Count) 0 "noHazards leaves them out"
          }

          testTask "ranvier.graph gives every hazard check of the file, one per target, with its verdict" {
              let! s = startSessionWith appDir [ appProject ] true enable |> within
              use _ = disposing s
              do! openAndSettle s [ hazards ]
              let! graph = execute s.Lsp "ranvier.graph" (graphArgs "file" hazards 0) |> within

              let built =
                  match (serviceOf s).GraphOf(graphOf s) with
                  | ValueSome g -> g
                  | ValueNone -> failtest "ReactiveApp's graph is built"

              let inHazards (file: string) = String.Equals(file, hazards, StringComparison.OrdinalIgnoreCase)

              let expected =
                  [ for h in Rfs.Reactive.Hazards.all built do
                        if inHazards h.At.File then
                            let verdict =
                                match h.Verdict with
                                | Rfs.Reactive.Hazards.Verdict.Proven -> "proven"
                                | Rfs.Reactive.Hazards.Verdict.Violated -> "violated"
                                | Rfs.Reactive.Hazards.Verdict.Unknown _ -> "unknown"

                            yield h.Code, h.At.Line, h.At.Column, verdict, h.Message ]
                  |> List.distinct
                  |> List.sort

              let given =
                  [ for h in (below [ "hazards" ] graph).AsArray() do
                        if inHazards (text [ "at"; "file" ] h) then
                            yield text [ "code" ] h, num [ "at"; "line" ] h, num [ "at"; "column" ] h, text [ "verdict" ] h, text [ "message" ] h ]
                  |> List.sort

              Expect.isNonEmpty expected "the file has hazard checks"
              Expect.equal given expected "the answer has each check the graph makes"
          }

          testTask "ranvier.details gives the full text of a write and of a signal" {
              // Under everything the write hint is the full text too
              let! s = startSessionWith appDir [ appProject ] true (fun server -> enable server; setHints server [ "everything", "on" ]) |> within
              use _ = disposing s
              do! openAndSettle s [ basics ]
              let! graph = execute s.Lsp "ranvier.graph" (graphArgs "file" basics 0) |> within
              let write1 = writeAt s basics "@write1" graph
              let! details = execute s.Lsp "ranvier.details" (detailsArgs "write" (below [ "at" ] write1)) |> within
              let! hint = hintAt s basics "@write1"
              Expect.equal (text [ "kind" ] details) "write" "a write"
              Expect.equal ((below [ "lines" ] details).AsArray().[0].GetValue<string>()) (hintText hint) "the write hint's text"
              let effectLine = markerLine s basics "@logEffect" + 1
              let linked = [ for l in (below [ "links" ] details).AsArray() do for a in (below [ "at" ] l).AsArray() -> num [ "line" ] a ]
              Expect.contains linked effectLine "a link goes to the effect it runs"

              let count = nodeAt s basics "@count" graph
              let! signal = execute s.Lsp "ranvier.details" (detailsArgs "node" (below [ "at" ] count)) |> within
              Expect.equal (text [ "title" ] signal) "signal count" "titled by kind and label"
              let line = (below [ "lines" ] signal).AsArray().[0].GetValue<string>()
              Expect.stringContains line "read by 1 memo" "read by doubled"
              Expect.stringContains line "written in" "with its writes"

              let! nothing = execute s.Lsp "ranvier.details" (detailsArgs "write" (below [ "at" ] count)) |> within
              Expect.isNull nothing "no write at a signal's create call"
          }

          testTask "by default a binding line has no hint" {
              let! s = startSessionWith viewDir [ viewProject ] true enable |> within
              use _ = disposing s
              do! openAndSettle s [ views ]
              let! atBinding = hintsAt s views "@bText"
              Expect.isEmpty atBinding "no binding hint"
              let! write = hintAt s views "@vbump"
              Expect.equal (hintText write) "updates 2 bindings · now" "the write hint"
              Expect.isNull (below [ "tooltip" ] write) "with no tooltip"
          }

          testTask "bindings on gives binding hints with links and a tooltip" {
              let! s = startSessionWith viewDir [ viewProject ] true (fun server -> enable server; setHints server [ "bindings", "on" ]) |> within
              use _ = disposing s
              do! openAndSettle s [ views ]
              let! hint = hintAt s views "@bText"
              Expect.equal (hintText hint) "reads Count · woken by bump (:40)" "the text"
              Expect.equal (text [ "tooltip" ] hint) "reads Count · woken by bump (:40)" "the tooltip has the text"
              let count = locationsOf hint "Count"
              Expect.equal [ for l in count -> num [ "range"; "start"; "line" ] l ] [ markerLine s views "@vcount" ] "Count links to its signal"
              let bump = locationsOf hint "bump"
              Expect.equal [ for l in bump -> num [ "range"; "start"; "line" ] l ] [ markerLine s views "@vbump" ] "bump links to its write"
              let lineText = (s.Lsp.Text views).Split('\n').[markerLine s views "@bText"].TrimEnd '\r'
              Expect.equal (num [ "position"; "character" ] hint) lineText.Length "at the end of the binding's line"
          }

          testTask "fields on gives field hints" {
              let! s = startSessionWith viewDir [ viewProject ] true (fun server -> enable server; setHints server [ "fields", "on" ]) |> within
              use _ = disposing s
              do! openAndSettle s [ views ]

              for marker, expected in
                  [ "@fCount", "written in bump (:40) · read by 2 bindings"
                    "@fHidden", "never written · read by 1 binding"
                    "@fSpare", "written in spareWrite (:43) + unknown" ] do
                  let! hint = hintAt s views marker
                  Expect.equal (hintText hint) expected $"the hint at %s{marker}"
                  Expect.equal (text [ "tooltip" ] hint) expected $"the tooltip at %s{marker}"

              let! hidden = hintAt s views "@fHidden"
              let readers = locationsOf hidden "1 binding"
              Expect.equal [ for l in readers -> num [ "range"; "start"; "line" ] l ] [ markerLine s views "@bAttr" ] "the reader links to its binding"
          }

          testTask "one line's hints come in order" {
              let! s = startSessionWith viewDir [ viewProject ] true (fun server -> enable server; setHints server [ "bindings", "on" ]) |> within
              use _ = disposing s
              do! openAndSettle s [ views ]
              let! (hints: JsonNode list) = hintsAt s views "@mirrorWrite"
              Expect.equal hints.Length 2 "the write's hint and the binding's"
              Expect.isNull (below [ "tooltip" ] hints.[0]) "the write hint, which has no tooltip, comes first"
              Expect.equal (hintText hints.[1]) "reads Count · woken by bump (:40)" "then the binding hint"
          }

          testCase "hints sort by line, then kind, then column"
          <| fun () ->
              let at = Sites.onLine5
              // Ranks: write 0, binding 1, wake 2, field 3, signal creation 4
              Expect.isLessThan (RanvierHints.hintOrder 4 0 (at 20)) (RanvierHints.hintOrder 4 1 (at 2)) "a write before a binding that starts left of it"
              Expect.isLessThan (RanvierHints.hintOrder 4 3 (at 9)) (RanvierHints.hintOrder 4 4 (at 0)) "a field before a signal creation"
              Expect.isLessThan (RanvierHints.hintOrder 4 1 (at 2)) (RanvierHints.hintOrder 4 1 (at 10)) "within a kind, by column"
              Expect.isLessThan (RanvierHints.hintOrder 3 4 (at 30)) (RanvierHints.hintOrder 4 0 (at 0)) "an earlier line first"

          testTask "under everything a write hint's tooltip holds its text" {
              let! s = startSessionWith viewDir [ viewProject ] true (fun server -> enable server; setHints server [ "everything", "toggle" ]) |> within
              use _ = disposing s
              do! openAndSettle s [ views ]
              let! before = hintAt s views "@vbump"
              Expect.isNull (below [ "tooltip" ] before) "with everything hidden, no tooltip"
              let! sent = settledHintRefreshes s
              let! _ = execute s.Lsp "ranvier.toggle" (named [ "everything" ])
              do! eventually "the toggle's refresh" (fun () -> hintRefreshes s > sent)
              let! write = hintAt s views "@vbump"
              Expect.equal (text [ "tooltip" ] write) (hintText write) "with everything shown, its full text"
          }

          testTask "a toggle shows everything and hides it again" {
              let! s = startSessionWith viewDir [ viewProject ] true (fun server -> enable server; setHints server [ "everything", "toggle" ]) |> within
              use _ = disposing s
              do! openAndSettle s [ views ]
              let! before = hintsAt s views "@bAttr"
              Expect.isEmpty before "hidden until toggled"
              let! sent = settledHintRefreshes s
              let! answer = execute s.Lsp "ranvier.toggle" (named [ "everything" ])
              Expect.isNull answer "answered with null"
              do! eventually "the client was asked to refresh hints" (fun () -> hintRefreshes s > sent)
              let! binding = hintAt s views "@bAttr"
              Expect.equal (hintText binding) "reads Hidden · nothing writes it" "the binding hint shows"
              let! signal = hintAt s views "@vhidden"
              Expect.equal (hintText signal) "read by 1 binding · never written" "and the signal's creation hint"
              do! Task.Delay 800
              let! shownSent = settledHintRefreshes s
              let! _ = execute s.Lsp "ranvier.toggle" (named [ "everything" ])
              do! eventually "the client was asked to refresh hints again" (fun () -> hintRefreshes s > shownSent)
              let! after = hintsAt s views "@bAttr"
              Expect.isEmpty after "hidden again"
          }

          testTask "a held toggle key flips once" {
              let! s =
                  startSessionWith viewDir [ viewProject ] true (fun server ->
                      enable server
                      setHints server [ "everything", "toggle"; "holdDelayMs", 1000 ])
                  |> within

              use _ = disposing s
              do! openAndSettle s [ views ]

              for _ in 1..20 do
                  let! _ = execute s.Lsp "ranvier.toggle" (named [ "everything" ])
                  do! Task.Delay 30

              let! hint = hintAt s views "@bAttr"
              Expect.equal (hintText hint) "reads Hidden · nothing writes it" "the first press flipped it and the 19 repeats did not"
          }

          testTask "a hold shows its switches until the presses stop" {
              let! s =
                  startSessionWith viewDir [ viewProject ] true (fun server ->
                      enable server
                      setHints server [ "bindings", "hold"; "holdDelayMs", 300 ])
                  |> within

              use _ = disposing s
              do! openAndSettle s [ views ]
              let! before = hintsAt s views "@bText"
              Expect.isEmpty before "hidden until held"
              let! sent = settledHintRefreshes s
              let! lensesSent = settledRefreshes s
              // A held key: presses 30 ms apart for 600 ms, and until the first press's refresh has come. The count is
              // taken right after a press once that refresh is in: the hold runs at least 200 ms past it, so the
              // release's refresh is not yet counted.
              let held = Stopwatch.StartNew()
              let mutable shownCount = -1

              while held.ElapsedMilliseconds < 600L || shownCount < 0 do
                  if held.Elapsed > TimeSpan.FromSeconds 60. then
                      failtest "timed out waiting for the hold's refresh"

                  let! _ = execute s.Lsp "ranvier.hold" (asArgs [ "bindings" ])

                  if shownCount < 0 && hintRefreshes s <> sent then
                      shownCount <- hintRefreshes s

                  do! Task.Delay 30

              let! during = hintAt s views "@bText"
              Expect.equal (hintText during) "reads Count · woken by bump (:40)" "shown right after the last press"
              let counted = shownCount
              do! Task.Delay 1000
              do! eventually "the release's refresh" (fun () -> hintRefreshes s > counted)
              let! after = hintsAt s views "@bText"
              Expect.isEmpty after "hidden a second after the last press"
              Expect.isGreaterThanOrEqual (hintRefreshes s) (sent + 2) "the hold's show and its release each asked for hints"
              Expect.equal (refreshes s) lensesSent "a hold of bindings alone asks for no lens refresh"
          }

          testTask "a display dropped before it was told is drawn again" {
              let! s =
                  startSessionWith viewDir [ viewProject ] true (fun server ->
                      enable server
                      setHints server [ "bindings", "hold"; "holdDelayMs", 5000 ])
                  |> within

              use _ = disposing s
              do! openAndSettle s [ views ]
              let! sent = settledHintRefreshes s
              let gate = new Threading.ManualResetEventSlim(false)
              s.Server.HoldRedraws gate

              try
                  // The hold's redraw waits. The client fetches on its own meanwhile, under the held display
                  let! _ = execute s.Lsp "ranvier.hold" (named [ "bindings" ])
                  let! held = hintAt s views "@bText"
                  Expect.equal (hintText held) "reads Count · woken by bump (:40)" "the client has the held hint"
                  // The hold ends before its redraw is told, so that one is dropped; the end's own sets are the ones
                  // told before the hold
                  setHints s.Server [ "bindings", "off" ]
                  Expect.equal (hintRefreshes s) sent "nothing is told while the redraws wait"
              finally
                  s.Server.HoldRedraws null
                  gate.Set()

              do! eventually "the client was asked to refresh hints" (fun () -> hintRefreshes s > sent)
              let! after = hintsAt s views "@bText"
              Expect.isEmpty after "and its fetch has no binding hint"
          }

          testTask "held wakes show as hints and never as lenses" {
              let! s =
                  startSessionWith viewDir [ viewProject ] true (fun server ->
                      enable server
                      setHints server [ "wakes", "hold"; "holdDelayMs", 5000 ])
                  |> within

              use _ = disposing s
              do! openAndSettle s [ views ]
              let isWake (l: JsonNode) = text [ "data"; "kind" ] l = "ranvierWake"
              let! lenses = lensesOf s views
              Expect.isFalse (lenses |> List.exists isWake) "no wake lens before the hold"
              let! _ = execute s.Lsp "ranvier.hold" null
              let! atEffect = hintsAt s views "@mirrorEffect"
              Expect.exists atEffect (fun h -> (hintText h).StartsWith "woken by") "the effect's wake shows as a hint"
              let! held = lensesOf s views
              Expect.isFalse (held |> List.exists isWake) "and not as a lens"
          }

          testTask "a command for a switch in another mode sends nothing" {
              let! s = startSessionWith viewDir [ viewProject ] true (fun server -> enable server; setHints server [ "bindings", "on" ]) |> within
              use _ = disposing s
              do! openAndSettle s [ views ]
              let! hintsBefore = settledHintRefreshes s
              let! lensesBefore = settledRefreshes s
              let! _ = execute s.Lsp "ranvier.toggle" (named [ "bindings" ])
              let! _ = execute s.Lsp "ranvier.hold" (named [ "bindings" ])
              do! Task.Delay 500
              let! hintsAfter = settledHintRefreshes s
              Expect.equal hintsAfter hintsBefore "no hint refresh"
              Expect.equal (refreshes s) lensesBefore "no lens refresh"
              Expect.isFalse s.Server.HasHoldTimer "no hold timer"
              let! hint = hintAt s views "@bText"
              Expect.equal (hintText hint) "reads Count · woken by bump (:40)" "the binding hint still shows"
          }

          testTask "an edit after a toggle keeps the display" {
              let! s = startSessionWith viewDir [ viewProject ] true (fun server -> enable server; setHints server [ "everything", "toggle" ]) |> within
              use _ = disposing s
              let reactive = serviceOf s
              do! openAndSettle s [ views ]
              let! sent = settledHintRefreshes s
              let! _ = execute s.Lsp "ranvier.toggle" (named [ "everything" ])
              do! eventually "the toggle's refresh" (fun () -> hintRefreshes s > sent)
              let! toggled = settledHintRefreshes s
              do! s.Lsp.DidChange(views, 1, append s views "\nlet private appendedSignal = createSignal 0 // @appended\n")
              do! eventually "the edit published" (fun () -> hasVersion s views 1)
              do! s.Server.Publisher.Barrier()
              do! idle reactive
              do! eventually "the client was asked to refresh hints" (fun () -> hintRefreshes s > toggled)
              let! binding = hintAt s views "@bAttr"
              Expect.equal (hintText binding) "reads Hidden · nothing writes it" "everything still shows"
              let! added = hintAt s views "@appended"
              Expect.equal (hintText added) "wakes nothing · never written" "and the new signal has its hint"
          }

          testTask "turning it off during a hold leaves no timer behind" {
              let! s =
                  startSessionWith viewDir [ viewProject ] true (fun server ->
                      enable server
                      setHints server [ "bindings", "hold"; "holdDelayMs", 300 ])
                  |> within

              use _ = disposing s
              do! openAndSettle s [ views ]
              let! _ = execute s.Lsp "ranvier.hold" (named [ "bindings" ])
              Expect.isTrue s.Server.HasHoldTimer "the hold set the timer"
              off s.Server
              Expect.isFalse s.Server.HasHoldTimer "the off disposed it"
              let! settled = settledHintRefreshes s
              do! Task.Delay 1000
              Expect.equal (hintRefreshes s) settled "no refresh after the withdrawal's"
          }

          testTask "with the analysis off the commands change nothing" {
              let! s = startSessionWith viewDir [ viewProject ] true ignore |> within
              use _ = disposing s
              do! openAll s [ views ]
              do! eventually "Views.fs published" (fun () -> hasVersion s views 0)
              do! s.Server.Publisher.Barrier()
              // Modes the commands would act on, were the analysis on
              setHints s.Server [ "bindings", "hold"; "everything", "toggle" ]
              let lensesBefore, hintsBefore = refreshes s, hintRefreshes s
              let! hold = execute s.Lsp "ranvier.hold" null
              let! toggle = execute s.Lsp "ranvier.toggle" (named [ "everything" ])
              Expect.isNull hold "ranvier.hold is answered with null"
              Expect.isNull toggle "ranvier.toggle is answered with null"
              do! Task.Delay 500
              Expect.equal (hintRefreshes s) hintsBefore "no hint refresh"
              Expect.equal (refreshes s) lensesBefore "no lens refresh"
              Expect.isFalse s.Server.HasHoldTimer "no hold timer"
              Expect.isNone s.Server.Reactive "and no analysis"
              // The toggle changed nothing: once the analysis is on, everything is still hidden
              enable s.Server
              do! idle (serviceOf s)
              let! write = hintAt s views "@vbump"
              Expect.equal (hintText write) "updates 2 bindings · now" "the analysis's hints are there"
              let! binding = hintsAt s views "@bAttr"
              Expect.isEmpty binding "but not everything's"
          } ]


/// A new, empty folder for a test's LSP root: the cache goes in its .ionide/ranvier
let private freshRoot () =
    let dir = Path.Combine(Path.GetTempPath(), "rfs-ranvier-cache-" + Guid.NewGuid().ToString "N")
    Directory.CreateDirectory dir |> ignore
    dir

let private cacheFolder (root: string) = Path.Combine(root, ".ionide", "ranvier")

/// The analysis on, with its cache
let private withCache (server: RanvierServer) =
    server.UpdateConfig(JObject(JProperty("RanvierCache", true)))
    enable server

/// ReactiveApp's source files: none is a signature file, so each has an entry
let private sourceFiles =
    File.ReadAllLines appProject |> Array.filter (fun l -> l.Contains "<Compile Include") |> Array.length

/// The project's ranvier.graph answer, as JSON text without its stamp
let private projectGraphText (s: Session) : Task<string> =
    task {
        let! graph = execute s.Lsp "ranvier.graph" (graphArgs "project" hazards 0)
        let answer = graph.AsObject()
        answer.Remove "stamp" |> ignore
        return answer.ToJsonString()
    }

/// The code and line of each Ranvier diagnostic of Hazards.fs's last publish
let private hazardsOn (s: Session) =
    ranvierOf s hazards |> List.map (fun d -> d.Code, d.Range.Start.Line) |> List.sort

/// A session on a fresh root that analyses ReactiveApp with Hazards.fs open until its cache is written: the root, the
/// project graph and Hazards.fs's hazards
let private coldRun () : Task<string * string * (string * int) list> =
    task {
        let root = freshRoot ()
        let folder = cacheFolder root
        let! s = startSessionWith root [ appProject ] true withCache |> within
        use _ = disposing s
        do! openAndSettle s [ hazards ]
        Expect.equal (serviceOf s).CacheHits 0 "nothing to reuse yet"
        do! eventually "the cache written" (fun () -> Directory.Exists folder && Directory.GetFiles(folder, "*.bin").Length = 1)
        let! graph = projectGraphText s
        return root, graph, hazardsOn s
    }

[<Tests>]
let cacheTests =
    testSequenced
    <| testList
        "Server.Reactive.Cache"
        [ testTask "a warm start reuses each file's entry and asks for no check" {
              let! root, cold, coldHazards = coldRun ()
              Expect.equal (File.ReadAllText(Path.Combine(cacheFolder root, ".gitignore"))) "*\n" "the folder ignores itself"
              Expect.isNonEmpty coldHazards "Hazards.fs has hazards"

              let! s = startSessionWith root [ appProject ] true withCache |> within
              use _ = disposing s
              let reactive = serviceOf s
              do! idle reactive
              Expect.equal reactive.CacheHits sourceFiles "every file's entry came from the cache"
              Expect.equal reactive.Requested 0 "no file was asked for"
              Expect.isGreaterThan reactive.Joins 0 "the project was joined"
              let! warm = projectGraphText s
              Expect.equal warm cold "the same project graph"
              do! openAndSettle s [ hazards ]
              Expect.equal (hazardsOn s) coldHazards "the same hazards"
          }

          testTask "a file changed since misses, and so does every file after it" {
              let! root, cold, _ = coldRun ()

              // Hazards.fs, fourth in compile order, opened with another text before the project loads: the graph starts on it
              let! s = startSessionWith root [ appProject ] false withCache |> within
              use _ = disposing s
              do! s.Lsp.DidOpen(hazards, File.ReadAllText hazards + "\n// changed since the cache was written\n")
              do! s.Load()
              let reactive = serviceOf s
              do! idle reactive

              let order = File.ReadAllLines appProject |> Array.filter (fun l -> l.Contains "<Compile Include") |> Array.map (fun l -> l.Split('"')[1])
              let before = order |> Array.findIndex (fun f -> f = "Hazards.fs")
              Expect.equal reactive.CacheHits before "the files before it come from the cache"
              Expect.equal reactive.Requested (sourceFiles - before) "it and the files after it are asked for"
              do! eventually "Hazards.fs published" (fun () -> hasVersion s hazards 0)
              do! s.Server.Publisher.Barrier()
              do! idle reactive
              let! graph = projectGraphText s
              Expect.equal graph cold "the same project graph: a comment at the end moves no node"
          }

          testTask "a damaged cache is a cold start" {
              let! root, cold, _ = coldRun ()
              let file = Directory.GetFiles(cacheFolder root, "*.bin")[0]
              let bytes = File.ReadAllBytes file
              File.WriteAllBytes(file, bytes[.. bytes.Length / 2])

              let! s = startSessionWith root [ appProject ] true withCache |> within
              use _ = disposing s
              let reactive = serviceOf s
              do! idle reactive
              Expect.equal reactive.CacheHits 0 "nothing came from the cache"
              Expect.equal reactive.Requested sourceFiles "every file was asked for"
              let! graph = projectGraphText s
              Expect.equal graph cold "the same project graph"
          }

          testTask "an open file's edit wins over its cached entry" {
              let! root, _, coldHazards = coldRun ()
              Expect.isTrue (coldHazards |> List.exists (fun (code, _) -> code = "RVR002")) "two unbatched writes"

              let! s = startSessionWith root [ appProject ] true withCache |> within
              use _ = disposing s
              do! openAndSettle s [ hazards ]
              Expect.equal (serviceOf s).CacheHits sourceFiles "a warm start"
              do! s.Lsp.DidChange(hazards, 1, replace s hazards "y.Value <- 2 // @w2" "() // @w2")
              do! eventually "the edit published" (fun () -> hasVersion s hazards 1)
              do! s.Server.Publisher.Barrier()
              do! idle (serviceOf s)

              do!
                  eventually "the unbatched writes' hazard gone" (fun () ->
                      not (ranvierOf s hazards |> List.exists (fun d -> d.Code = "RVR002" && d.Range.Start.Line = markerLine s hazards "@w2")))
          }

          testTask "with the cache off nothing is written" {
              let root = freshRoot ()
              let! s = startSessionWith root [ appProject ] true enable |> within
              use _ = disposing s
              let reactive = serviceOf s
              do! openAndSettle s [ hazards ]
              do! Task.Delay 3000
              Expect.equal reactive.CacheWrites 0 "no write"
              Expect.isFalse (Directory.Exists(Path.Combine(root, ".ionide"))) "no .ionide folder"
          } ]