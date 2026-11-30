/// The answers of the Ranvier graph commands (Rfs.GraphProtocol), read from the analysis's last graph of each project.
/// Server.fs calls in only while the analysis runs, from methods of their own, so Rfs.Reactive loads only then.
/// <remarks>
/// Each project graph's wire form is made at the first request that reads it and kept with the graph, so a request
/// costs only its scope's selection while nothing changes. The hazard checks are made only for a request that wants
/// them, and shared with the diagnostics.
/// </remarks>
module internal Rfs.Server.GraphExport

open System
open System.Collections.Generic
open System.IO
open System.Runtime.CompilerServices
open Newtonsoft.Json.Linq
open Rfs.Checker
open Rfs.Reactive

module P = Rfs.GraphProtocol

let rangeOf (s: Site) : P.Range =
    {| file = s.File
       line = s.Line
       column = s.Column
       endLine = s.EndLine
       endColumn = s.EndColumn |}

let siteOf (r: P.Range) : Site =
    { File = r.file
      Line = r.line
      Column = r.column
      EndLine = r.endLine
      EndColumn = r.endColumn }

let kindName (kind: NodeKind) : string =
    match kind with
    | Signal -> "signal"
    | Memo -> "memo"
    | Effect -> "effect"
    | AsyncValue -> "async"
    | Boundary -> "boundary"
    | Editable -> "editable"
    | Binding -> "binding"

let private contextName (context: Context) : string =
    match context with
    | TopLevel -> "top level"
    | InBatch -> "batch"
    | InTracked _ -> "tracked"
    | UnknownContext -> "unknown"

let private idOf (s: Site) = P.nodeId (rangeOf s)

let private nodeRefId (r: NodeRef) : string option =
    match r with
    | Node s -> Some(idOf s)
    | _ -> None

/// One project graph in wire form
type ProjectExport =
    { Project: P.Project
      Nodes: P.Node[]
      Reads: P.Read[]
      Writes: P.Write[]
      Fields: P.Field[]
      /// The costliest part, made at the first request that wants it
      Hazards: Lazy<P.Hazard[]> }

let private build (name: string) (path: string) (graph: ReactiveGraph) : ProjectExport =
    let nodes =
        [| for KeyValue(site, info) in graph.Nodes |> Seq.sortBy (fun kv -> Queries.order kv.Key) ->
               {| id = idOf site
                  kind = kindName info.Kind
                  label = info.Label
                  name = info.Name
                  at = rangeOf site
                  project = name
                  many = info.Many
                  escapes = info.Escapes
                  unknownReaders = info.UnknownReaders
                  readsUnknown = info.ReadsUnknown
                  customComparer = info.CustomComparer
                  createdAtInit = info.CreatedAtInit |} |]

    let reads =
        [| for KeyValue(source, readers) in graph.Readers |> Seq.sortBy (fun kv -> Queries.order kv.Key) do
               for reader, certainty in readers |> List.sortBy (fst >> Queries.order) ->
                   {| source = idOf source
                      reader = idOf reader
                      must = (certainty = Must) |} |]

    let writes =
        [| for w in graph.Writes |> List.sortBy (fun w -> Queries.order w.At) ->
               let valueReads, opaque =
                   match w.Value with
                   | Computed(reads, opaque) -> List.choose nodeRefId reads |> Array.ofList, opaque
                   | AlwaysDiffers -> [||], false

               {| id = P.writeId (rangeOf w.At)
                  at = rangeOf w.At
                  project = name
                  targets = w.Targets |> List.map idOf |> Array.ofList
                  targetUnknown = w.TargetUnknown
                  writer =
                   match w.Writer with
                   | Some s -> idOf s
                   | None -> null
                  must = (w.Certainty = Must)
                  contexts = w.Contexts |> List.map contextName |> List.distinct |> Array.ofList
                  mayRepeat = w.MayRepeat
                  mayRunUnseen = w.MayRunUnseen
                  posted = w.Posted
                  readBefore = w.ReadBefore |> List.map idOf |> Array.ofList
                  definition = Option.toObj w.In
                  value =
                   match w.Value with
                   | AlwaysDiffers -> "always differs"
                   | Computed _ -> "computed"
                  valueReads = valueReads
                  valueOpaque = opaque |} |]

    let fields =
        [| for f in graph.Fields ->
               {| id = P.fieldId (rangeOf f.Decl)
                  holder = f.Holder
                  field = f.Field
                  at = rangeOf f.Decl
                  project = name
                  nodes = f.Nodes |> List.map idOf |> Array.ofList
                  unknown = f.Unknown |} |]

    let hazards =
        lazy
            [| for h in HazardCache.all graph ->
                   let verdict, why =
                       match h.Verdict with
                       | Hazards.Verdict.Proven -> "proven", null
                       | Hazards.Verdict.Violated -> "violated", null
                       | Hazards.Verdict.Unknown why -> "unknown", why

                   {| code = h.Code
                      message = h.Message
                      verdict = verdict
                      why = why
                      at = rangeOf h.At
                      write = P.writeId (rangeOf h.At)
                      related = h.Related |> List.map rangeOf |> Array.ofList
                      project = name |} |]

    { Project =
        {| name = name
           path = path
           built = true
           complete = graph.Complete
           nodes = graph.Nodes.Count
           writes = graph.Writes.Length |}
      Nodes = nodes
      Reads = reads
      Writes = writes
      Fields = fields
      Hazards = hazards }

let private exports = ConditionalWeakTable<ReactiveGraph, ProjectExport>()

/// The wire form of `graph`, made once
let exportOf (name: string) (path: string) (graph: ReactiveGraph) : ProjectExport =
    exports.GetValue(graph, fun g -> build name path g)

let private projectInfo (workspace: Workspace) (project: ProjectGraph) : string * string =
    match workspace.ProjectFileOf project with
    | Some file -> Path.GetFileNameWithoutExtension file, file
    | None -> "", ""

/// The analysed projects among `projects`: each with its export, or its name and path while its first graph is not
/// built
let private analysed (service: ReactiveService) (workspace: Workspace) (projects: ProjectGraph list) =
    [ for project in projects do
          if service.IsAnalysed project then
              let name, path = projectInfo workspace project

              match service.GraphOf project with
              | ValueSome graph -> yield Choice1Of2(exportOf name path graph)
              | ValueNone -> yield Choice2Of2(name, path) ]

let private unbuilt (name: string, path: string) : P.Project =
    {| name = name
       path = path
       built = false
       complete = false
       nodes = 0
       writes = 0 |}

let status (service: ReactiveService) (workspace: Workspace) (stamp: int) : P.Status =
    {| protocol = P.Version
       stamp = stamp
       projects =
        [| for entry in analysed service workspace workspace.Projects ->
               match entry with
               | Choice1Of2 export -> export.Project
               | Choice2Of2 info -> unbuilt info |] |}

/// The first argument as an object; VS Code passes a command's arguments as one array, so an array's first object too
let private argument (arguments: JToken[] option) : JObject =
    match arguments with
    | Some args when args.Length > 0 ->
        match args[0] with
        | :? JObject as o -> o
        | :? JArray as a when a.Count > 0 && (a[0] :? JObject) -> a[0] :?> JObject
        | _ -> JObject()
    | _ -> JObject()

let private stringAt (o: JObject) (key: string) : string =
    match o[key] with
    | null -> null
    | t when t.Type = JTokenType.String -> t.Value<string>()
    | _ -> null

let private intAt (o: JObject) (key: string) : int =
    match o[key] with
    | null -> 0
    | t when t.Type = JTokenType.Integer ->
        let v = t.Value<int64>()
        if v > int64 Int32.MaxValue then Int32.MaxValue elif v < 0L then 0 else int v
    | _ -> 0

let private boolAt (o: JObject) (key: string) : bool =
    match o[key] with
    | null -> false
    | t when t.Type = JTokenType.Boolean -> t.Value<bool>()
    | _ -> false

let private rangeAt (o: JObject) (key: string) : P.Range option =
    match o[key] with
    | :? JObject as r when not (isNull (stringAt r "file")) ->
        Some
            {| file = Path.GetFullPath(stringAt r "file")
               line = intAt r "line"
               column = intAt r "column"
               endLine = intAt r "endLine"
               endColumn = intAt r "endColumn" |}
    | _ -> None

let private sameFile (a: string) (b: string) =
    String.Equals(a, b, StringComparison.OrdinalIgnoreCase)

let private empty (stamp: int) (scope: string) : P.Graph =
    {| protocol = P.Version
       stamp = stamp
       scope = scope
       complete = true
       truncated = false
       totalNodes = 0
       projects = [||]
       nodes = [||]
       reads = [||]
       writes = [||]
       fields = [||]
       hazards = [||] |}

/// The graph a GraphRequest asks for, from each project's last graph. A node, read, write or field in more than one
/// project (a linked source file) is given once.
let graph (service: ReactiveService) (workspace: Workspace) (stamp: int) (arguments: JToken[] option) : P.Graph =
    let request = argument arguments

    let scope =
        match stringAt request "scope" with
        | "project"
        | "workspace" as s -> s
        | _ -> "file"

    let path =
        match stringAt request "uri" with
        | null
        | "" -> None
        | uri -> Some(Paths.ofUri uri)

    let maxNodes =
        match intAt request "maxNodes" with
        | n when n <= 0 || n > P.DefaultMaxNodes -> P.DefaultMaxNodes
        | n -> n

    let projects =
        match scope, path with
        | "workspace", _ -> workspace.Projects
        | _, Some p -> workspace.OwnersOf p
        | _, None -> []

    if path.IsNone && scope <> "workspace" then
        empty stamp scope
    else

        let entries = analysed service workspace projects
        let exported = entries |> List.choose (function Choice1Of2 e -> Some e | Choice2Of2 _ -> None)

        let distinctBy (key: 'T -> string) (items: seq<'T>) : 'T[] =
            let seen = HashSet<string>(StringComparer.Ordinal)
            [| for item in items do if seen.Add(key item) then yield item |]

        let allNodes = exported |> Seq.collect _.Nodes |> distinctBy _.id
        let allReads = exported |> Seq.collect _.Reads |> distinctBy (fun r -> r.source + "\u0000" + r.reader)
        let allWrites = exported |> Seq.collect _.Writes |> distinctBy _.id
        let allFields = exported |> Seq.collect _.Fields |> distinctBy _.id

        let inScope (r: P.Range) =
            match scope, path with
            | "file", Some p -> sameFile r.file p
            | _ -> true

        // The file scope: the file's nodes, writes and fields, then one step out: what reads or is read by its nodes, what
        // its writes write and run in, and the writes elsewhere to its nodes with the computations they run in
        let seeds = allNodes |> Array.filter (fun n -> inScope n.at)
        let seedIds = HashSet<string>(seeds |> Seq.map _.id, StringComparer.Ordinal)

        let writesInScope =
            if scope = "file" then
                allWrites
                |> Array.filter (fun w -> inScope w.at || w.targets |> Array.exists seedIds.Contains)
            else
                allWrites

        let degree = Dictionary<string, int>(StringComparer.Ordinal)

        let bump (id: string) =
            if not (isNull id) then
                degree[id] <- (match degree.TryGetValue id with
                               | true, n -> n + 1
                               | _ -> 1)

        for r in allReads do
            bump r.source
            bump r.reader

        for w in allWrites do
            for t in w.targets do
                bump t

            bump w.writer

        let candidates =
            if scope = "file" then
                let near = HashSet<string>(StringComparer.Ordinal)

                for r in allReads do
                    if seedIds.Contains r.source then near.Add r.reader |> ignore
                    if seedIds.Contains r.reader then near.Add r.source |> ignore

                for w in writesInScope do
                    for t in w.targets do
                        near.Add t |> ignore

                    if not (isNull w.writer) then
                        near.Add w.writer |> ignore

                near.ExceptWith seedIds

                let neighbours = allNodes |> Array.filter (fun n -> near.Contains n.id)
                Array.append seeds neighbours
            else
                allNodes

        let degreeOf (id: string) =
            match degree.TryGetValue id with
            | true, n -> n
            | _ -> 0

        let truncated = candidates.Length > maxNodes

        let kept =
            if not truncated then
                candidates
            else
                // The scope's own nodes first, then the best connected, then source order
                candidates
                |> Array.mapi (fun i n -> n, i)
                |> Array.sortBy (fun (n, i) -> (if seedIds.Contains n.id && scope = "file" then 0 else 1), -(degreeOf n.id), i)
                |> Array.truncate maxNodes
                |> Array.sortBy snd
                |> Array.map fst

        let keptIds = HashSet<string>(kept |> Seq.map _.id, StringComparer.Ordinal)

        let writes =
            writesInScope
            |> Array.filter (fun w ->
                not truncated
                || inScope w.at && scope = "file"
                || w.targets |> Array.exists keptIds.Contains
                || (not (isNull w.writer) && keptIds.Contains w.writer))

        let writeIds = HashSet<string>(writes |> Seq.map _.id, StringComparer.Ordinal)

        let fields =
            allFields
            |> Array.filter (fun f -> (scope = "file" && inScope f.at) || f.nodes |> Array.exists keptIds.Contains)

        let hazards =
            if boolAt request "noHazards" then
                [||]
            else
                exported
                |> Seq.collect _.Hazards.Value
                |> Seq.filter (fun h -> writeIds.Contains h.write)
                // One check per target: a write of two targets has two of one code, with their own verdicts
                |> distinctBy (fun h -> h.code + "\u0000" + h.write + "\u0000" + h.verdict + "\u0000" + h.message)

        let projectsOut =
            [| for entry in entries ->
                   match entry with
                   | Choice1Of2 e -> e.Project
                   | Choice2Of2 info -> unbuilt info |]

        {| protocol = P.Version
           stamp = stamp
           scope = scope
           complete = projectsOut |> Array.forall _.complete
           truncated = truncated
           totalNodes = candidates.Length
           projects = projectsOut
           nodes = kept
           reads = allReads |> Array.filter (fun r -> keptIds.Contains r.source && keptIds.Contains r.reader)
           writes = writes
           fields = fields
           hazards = hazards |}

let private linksOf (parts: (string * Site list) list) : P.Link[] =
    [| for label, sites in parts do
           if not sites.IsEmpty then
               yield
                   {| label = label.Trim()
                      at = sites |> List.map rangeOf |> Array.ofList |} |]

let private detailsOf
    (kind: string)
    (site: Site)
    (title: string)
    (lines: string list)
    (links: P.Link[])
    (why: string list)
    : P.Details =
    {| protocol = P.Version
       kind = kind
       at = rangeOf site
       title = title
       lines = Array.ofList lines
       links = links
       why = Array.ofList why |}

let private hazardLines (graph: ReactiveGraph) (site: Site) : string list =
    [ for h in HazardCache.all graph do
          if h.At = site then
              match h.Verdict with
              | Hazards.Verdict.Violated -> yield $"{h.Code}: {h.Message}"
              | Hazards.Verdict.Proven -> yield $"{h.Code}: proven safe"
              | Hazards.Verdict.Unknown why -> yield $"{h.Code}: the graph cannot tell ({why})" ]

let private detailsIn (graph: ReactiveGraph) (kind: string) (site: Site) : P.Details option =
    let file = site.File
    let full = Queries.LensText.full

    match kind with
    | "write" ->
        Queries.writeLenses graph file
        |> List.tryFind (fun l -> l.At = site)
        |> Option.map (fun lens ->
            let parts = Queries.LensText.writePartsWith full lens
            let definition = graph.Writes |> List.tryFind (fun w -> w.At = site) |> Option.bind _.In

            let title =
                match definition with
                | Some d -> $"write in {d}"
                | None -> $"write at line {site.Line}"

            detailsOf kind site title (Queries.LensText.text parts :: hazardLines graph site) (linksOf parts) lens.Why)
    | "field" ->
        Queries.fieldHints graph file
        |> List.tryFind (fun h -> h.Info.Decl = site)
        |> Option.map (fun hint ->
            let parts = Queries.LensText.fieldParts full file hint
            detailsOf kind site $"field {hint.Info.Holder}.{hint.Info.Field}" [ Queries.LensText.text parts ] (linksOf parts) hint.Why)
    | "node" ->
        match graph.Nodes.TryGetValue site with
        | true, info ->
            let title = $"{kindName info.Kind} {info.Label}"

            match info.Kind with
            | Signal
            | Editable ->
                let parts, why =
                    match Queries.signalHints graph file |> List.tryFind (fun h -> h.At = site) with
                    | Some hint -> Queries.LensText.signalParts full file hint, hint.Why
                    | None -> [], []

                Some(detailsOf kind site title [ if not parts.IsEmpty then Queries.LensText.text parts ] (linksOf parts) why)
            | Binding ->
                let parts, why =
                    match Queries.bindingHints graph file |> List.tryFind (fun h -> h.At = site) with
                    | Some hint -> Queries.LensText.bindingParts full file hint, hint.Why
                    | None -> [], []

                Some(detailsOf kind site title [ if not parts.IsEmpty then Queries.LensText.text parts ] (linksOf parts) why)
            | Memo
            | Effect
            | AsyncValue
            | Boundary ->
                match Queries.wakeLenses graph file |> List.tryFind (fun l -> l.At = site) with
                | Some lens ->
                    let links =
                        [| if not lens.Signals.IsEmpty then
                               yield
                                   {| label = "signals"
                                      at = lens.Signals |> List.map rangeOf |> Array.ofList |}
                           if not lens.WriteSites.IsEmpty then
                               yield
                                   {| label = "write sites"
                                      at = lens.WriteSites |> List.map rangeOf |> Array.ofList |} |]

                    Some(detailsOf kind site title [ Queries.LensText.wakeWith full lens ] links lens.Why)
                | None -> Some(detailsOf kind site title [] [||] [])
        | _ -> None
    | _ -> None

/// What the hints and lenses say of the node, write or field at a DetailsRequest's range, every name and reason spelled
/// out; None when the analysed graphs of the file's projects have nothing of that kind there
let details (service: ReactiveService) (workspace: Workspace) (arguments: JToken[] option) : P.Details option =
    let request = argument arguments

    match stringAt request "kind", rangeAt request "at" with
    | null, _
    | _, None -> None
    | kind, Some at ->
        let site = siteOf at

        workspace.OwnersOf at.file
        |> List.tryPick (fun project ->
            if service.IsAnalysed project then
                match service.GraphOf project with
                | ValueSome graph -> detailsIn graph kind site
                | ValueNone -> None
            else
                None)

/// The answer to one of the graph commands; null for any other command
let answer (service: ReactiveService) (workspace: Workspace) (stamp: int) (command: string) (arguments: JToken[] option) : JToken =
    match command with
    | P.StatusCommand -> JToken.FromObject(status service workspace stamp)
    | P.GraphCommand -> JToken.FromObject(graph service workspace stamp arguments)
    | P.DetailsCommand ->
        match details service workspace arguments with
        | Some d -> JToken.FromObject d
        | None -> JValue.CreateNull()
    | _ -> null
