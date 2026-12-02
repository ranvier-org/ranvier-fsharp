/// The reactive graph as the extension draws and searches it: the ranvier.graph answer decoded into vertices and edges.
/// Pure F#, compiled by .NET for the tests and by Fickl for the extension and the webview, so it uses no .NET-only API
/// and sorts with an index tie-break (a .NET sort is not stable, a JavaScript one is).
module Ranvier.VSCode.Graph

open System.Collections.Generic

module P = Rfs.GraphProtocol

/// What a vertex stands for: a reactive node of one kind, a write site, or a field that holds nodes
[<RequireQualifiedAccess>]
type VertexKind =
    | Signal
    | Memo
    | Effect
    | AsyncValue
    | Boundary
    | Editable
    | Binding
    | Write
    | Field

module VertexKind =
    let all =
        [ VertexKind.Signal
          VertexKind.Memo
          VertexKind.Effect
          VertexKind.AsyncValue
          VertexKind.Boundary
          VertexKind.Editable
          VertexKind.Binding
          VertexKind.Write
          VertexKind.Field ]

    /// The protocol's name for a node kind; a write and a field are "write" and "field"
    let name (kind: VertexKind) : string =
        match kind with
        | VertexKind.Signal -> "signal"
        | VertexKind.Memo -> "memo"
        | VertexKind.Effect -> "effect"
        | VertexKind.AsyncValue -> "async"
        | VertexKind.Boundary -> "boundary"
        | VertexKind.Editable -> "editable"
        | VertexKind.Binding -> "binding"
        | VertexKind.Write -> "write"
        | VertexKind.Field -> "field"

    let ofName (text: string) : VertexKind option =
        all |> List.tryFind (fun k -> name k = text)

    /// How a person names it in a sentence
    let noun (kind: VertexKind) : string =
        match kind with
        | VertexKind.AsyncValue -> "async value"
        | VertexKind.Write -> "write"
        | other -> name other

    let plural (kind: VertexKind) : string =
        match kind with
        | VertexKind.Boundary -> "boundaries"
        | other -> noun other + "s"

    /// A writable node: what a write can target
    let isWritable (kind: VertexKind) =
        kind = VertexKind.Signal || kind = VertexKind.Editable

    /// A computation: what a tracked read can wake
    let isComputation (kind: VertexKind) =
        match kind with
        | VertexKind.Memo
        | VertexKind.Effect
        | VertexKind.AsyncValue
        | VertexKind.Boundary
        | VertexKind.Binding -> true
        | _ -> false

[<RequireQualifiedAccess>]
type EdgeKind =
    /// A tracked read on every run: the source wakes the reader
    | Reads
    /// A tracked read on some runs only
    | MayRead
    /// A write site writes its target
    | Writes
    /// A computation's tracked body runs the write site
    | Runs
    /// A field holds the node
    | Holds

type Vertex =
    { Id: string
      Kind: VertexKind
      Label: string
      /// Compact label inside a multi-member group container (e.g. ":22 → width" under "resize")
      MemberLabel: string
      /// Shared key for source-grouped vertices (writes of one definition or adjacent top-level lines; fields of one holder), or ""
      Group: string
      /// Heading shown on a multi-member group container, or ""
      GroupLabel: string
      At: P.Range
      Project: string
      /// Short notes on what the graph cannot see or proves about it, in display order
      Flags: string list
      /// A violated hazard check is reported on it
      Hazard: bool
      /// The graph cannot see all of it: it escapes, has unseen readers, reads something unresolved, or writes a target
      /// the graph cannot name
      Unknown: bool }

let edgeKindName (kind: EdgeKind) : string =
    match kind with
    | EdgeKind.Reads -> "reads"
    | EdgeKind.MayRead -> "may read"
    | EdgeKind.Writes -> "writes"
    | EdgeKind.Runs -> "runs"
    | EdgeKind.Holds -> "holds"

type Edge =
    { From: string
      To: string
      Kind: EdgeKind }

type Graph =
    { Vertices: Vertex[]
      Edges: Edge[]
      /// Every vertex by id
      ById: IReadOnlyDictionary<string, Vertex>
      Hazards: P.Hazard[]
      Complete: bool
      Truncated: bool
      TotalNodes: int
      Stamp: int
      Scope: string
      /// Each vertex's incoming edges, with the vertex at the other end, in edge order; built with the graph, so a
      /// vertex's neighbours cost a lookup rather than a pass over every edge
      Up: IReadOnlyDictionary<string, (EdgeKind * Vertex) list>
      /// Each vertex's outgoing edges, likewise
      Down: IReadOnlyDictionary<string, (EdgeKind * Vertex) list> }

/// What a decoded graph shows besides the nodes and their reads
type Shown = { Writes: bool; Fields: bool }

module Shown =
    let all = { Writes = true; Fields = true }
    let nodesOnly = { Writes = false; Fields = false }

/// An array the wire may leave out or send as null
let private items (a: 'T[]) : 'T[] = if isNull (box a) then [||] else a

let private isSet (s: string) = not (isNull s) && s <> ""

/// The incoming and outgoing edges of each vertex, in one pass over the edges; an edge whose other end is not a vertex
/// is left out
let private adjacency (edges: Edge[]) (byId: IReadOnlyDictionary<string, Vertex>) =
    let up = Dictionary<string, (EdgeKind * Vertex) list>()
    let down = Dictionary<string, (EdgeKind * Vertex) list>()

    let push (d: Dictionary<string, (EdgeKind * Vertex) list>) (key: string) (item: EdgeKind * Vertex) =
        d[key] <- item :: (match d.TryGetValue key with
                           | true, l -> l
                           | _ -> [])

    // Backwards, so each list, built by consing, ends up in edge order
    for i in edges.Length - 1 .. -1 .. 0 do
        let e = edges[i]

        match byId.TryGetValue e.From with
        | true, source -> push up e.To (e.Kind, source)
        | _ -> ()

        match byId.TryGetValue e.To with
        | true, target -> push down e.From (e.Kind, target)
        | _ -> ()

    up :> IReadOnlyDictionary<_, _>, down :> IReadOnlyDictionary<_, _>

/// The part of a path after its last separator
let fileName (path: string) : string =
    if isNull path then
        ""
    else
        let i = max (path.LastIndexOf '/') (path.LastIndexOf '\\')
        if i >= 0 then path.Substring(i + 1) else path

let private nodeFlags (n: P.Node) =
    [ if n.many then "many instances"
      if n.escapes then "escapes"
      if n.unknownReaders then "unseen readers"
      if n.readsUnknown then "reads unknown"
      if n.customComparer then "custom comparer"
      if n.createdAtInit then "created at init" ]

let private writeFlags (w: P.Write) =
    [ if not w.must then "may not run"
      if w.mayRepeat then "may repeat"
      if w.mayRunUnseen then "may run unseen"
      if w.posted then "posted"
      if w.targetUnknown then "unknown target" ]

/// The write's label: its definition, else its line
let writeLabel (w: P.Write) : string =
    if isSet w.definition then $"{w.definition} :{w.at.line}" else $"write :{w.at.line}"

/// Compact label for a write inside a group box whose header already names the definition or line range
let private writeMemberLabel (byId: IReadOnlyDictionary<string, Vertex>) (sameLineGroup: bool) (w: P.Write) : string =
    let known =
        items w.targets
        |> Array.choose (fun id ->
            match byId.TryGetValue id with
            | true, v -> Some v.Label
            | _ -> None)

    let loc = if sameLineGroup then $":{w.at.line}:{w.at.column}" else $":{w.at.line}"

    match known.Length with
    | 1 -> $":{w.at.line} → {known[0]}"
    | k when k > 1 -> $":{w.at.line} → {known[0]} +{k - 1}"
    | _ when w.targetUnknown -> $"{loc} → ?"
    | _ -> loc

/// Assigns group keys and headers to writes: by (file, writer, definition) when named, else by contiguous top-level source lines
let private writeGroups (writes: P.Write[]) : (string * string * bool)[] =
    let result = Array.create writes.Length ("", "", false)
    let unnamed = ResizeArray<int * string * string * P.Write>()

    for i in 0 .. writes.Length - 1 do
        let w = writes[i]
        let fk = if isNull w.at.file then "" else w.at.file.ToLowerInvariant()
        let wk = if isSet w.writer then w.writer else ""

        if isSet w.definition then
            result[i] <- ($"w\u0000{fk}\u0000{wk}\u0000d:{w.definition}", w.definition, false)
        else
            unnamed.Add(i, fk, wk, w)

    let sortedUnnamed =
        unnamed
        |> Seq.sortBy (fun (i, fk, wk, w) -> fk, wk, w.at.line, w.at.column, i)
        |> Array.ofSeq

    let mutable k = 0

    while k < sortedUnnamed.Length do
        let i0, fk0, wk0, w0 = sortedUnnamed[k]
        let startLine = w0.at.line
        let mutable endLine = max w0.at.line w0.at.endLine
        let mutable j = k + 1

        while j < sortedUnnamed.Length && (
            let _, fk, wk, w = sortedUnnamed[j]
            fk = fk0 && wk = wk0 && w.at.line <= endLine + 1) do
            let _, _, _, w = sortedUnnamed[j]
            endLine <- max endLine (max w.at.line w.at.endLine)
            j <- j + 1

        if j - k >= 2 then
            let sameLine = startLine = endLine
            let key = $"w\u0000{fk0}\u0000{wk0}\u0000l:{startLine}"
            let header = if sameLine then $"writes :{startLine}" else $"writes :{startLine}–{endLine}"

            for m in k .. j - 1 do
                let idx, _, _, _ = sortedUnnamed[m]
                result[idx] <- (key, header, sameLine)
        else
            result[i0] <- ("", "", false)

        k <- j

    result

/// Decodes a ranvier.graph answer. Edges whose ends were left out (truncation, or a write elsewhere) are dropped.
let ofWire (shown: Shown) (g: P.Graph) : Graph =
    let hazards = items g.hazards
    let violatedWrites = HashSet<string>()

    for h in hazards do
        if h.verdict = "violated" && isSet h.write then
            violatedWrites.Add h.write |> ignore

    let vertices = ResizeArray<Vertex>()
    let byId = Dictionary<string, Vertex>()

    let add (v: Vertex) =
        if not (byId.ContainsKey v.Id) then
            byId[v.Id] <- v
            vertices.Add v

    for n in items g.nodes do
        match VertexKind.ofName n.kind with
        | Some kind ->
            let label = if isSet n.label then n.label else n.name

            add
                { Id = n.id
                  Kind = kind
                  Label = label
                  MemberLabel = label
                  Group = ""
                  GroupLabel = ""
                  At = n.at
                  Project = n.project
                  Flags = nodeFlags n
                  Hazard = false
                  Unknown = n.escapes || n.unknownReaders || n.readsUnknown }
        | None -> ()

    let writes = items g.writes

    if shown.Writes then
        let groups = writeGroups writes

        for i in 0 .. writes.Length - 1 do
            let w = writes[i]
            let groupKey, groupLabel, sameLine = groups[i]
            let label = writeLabel w

            add
                { Id = w.id
                  Kind = VertexKind.Write
                  Label = label
                  MemberLabel = writeMemberLabel byId sameLine w
                  Group = groupKey
                  GroupLabel = groupLabel
                  At = w.at
                  Project = w.project
                  Flags = writeFlags w
                  Hazard = violatedWrites.Contains w.id
                  Unknown = w.targetUnknown || w.mayRunUnseen }

    let fields = items g.fields

    if shown.Fields then
        for f in fields do
            let label = $"{f.holder}.{f.field}"
            let hasHolder = isSet f.holder
            let pKey = if isNull f.project then "" else f.project

            add
                { Id = f.id
                  Kind = VertexKind.Field
                  Label = label
                  MemberLabel = if hasHolder && isSet f.field then $".{f.field}" else label
                  Group = if hasHolder then $"f\u0000{pKey}\u0000{f.holder}" else ""
                  GroupLabel = if hasHolder then f.holder else ""
                  At = f.at
                  Project = f.project
                  Flags = [ if f.unknown then "unknown contents" ]
                  Hazard = false
                  Unknown = f.unknown }

    let edges = ResizeArray<Edge>()
    let seen = HashSet<string>()

    let edge (from: string) (to': string) (kind: EdgeKind) =
        if isSet from && isSet to' && from <> to' && byId.ContainsKey from && byId.ContainsKey to' then
            let key = from + "\u0000" + to' + "\u0000" + edgeKindName kind

            if seen.Add key then
                edges.Add { From = from; To = to'; Kind = kind }

    for r in items g.reads do
        edge r.source r.reader (if r.must then EdgeKind.Reads else EdgeKind.MayRead)

    if shown.Writes then
        for w in writes do
            for t in items w.targets do
                edge w.id t EdgeKind.Writes

            edge w.writer w.id EdgeKind.Runs

    if shown.Fields then
        for f in fields do
            for n in items f.nodes do
                edge f.id n EdgeKind.Holds

    let edges = edges.ToArray()
    let up, down = adjacency edges byId

    { Vertices = vertices.ToArray()
      Edges = edges
      ById = byId
      Hazards = hazards
      Complete = g.complete
      Truncated = g.truncated
      TotalNodes = g.totalNodes
      Stamp = g.stamp
      Scope = if isSet g.scope then g.scope else "file"
      Up = up
      Down = down }

/// An empty graph, for before the first answer
let empty: Graph =
    { Vertices = [||]
      Edges = [||]
      ById = Dictionary<string, Vertex>()
      Hazards = [||]
      Complete = true
      Truncated = false
      TotalNodes = 0
      Stamp = 0
      Scope = "file"
      Up = Dictionary<string, (EdgeKind * Vertex) list>()
      Down = Dictionary<string, (EdgeKind * Vertex) list>() }

let private edgesAt (d: IReadOnlyDictionary<string, (EdgeKind * Vertex) list>) (id: string) =
    match d.TryGetValue id with
    | true, l -> l
    | _ -> []

[<RequireQualifiedAccess>]
type Direction =
    /// Towards what wakes it: sources, writes, writers
    | Upstream
    /// Towards what it wakes
    | Downstream
    | Both

/// The ids within `depth` edges of `start` in `direction`, `start` included; a negative depth has no limit
let neighbourhood (g: Graph) (direction: Direction) (depth: int) (start: string) : HashSet<string> =
    let found = HashSet<string>()

    if g.ById.ContainsKey start then
        let mutable frontier = [ start ]
        let mutable step = 0
        found.Add start |> ignore

        let next (id: string) =
            [ if direction <> Direction.Downstream then
                  for _, v in edgesAt g.Up id do
                      yield v.Id
              if direction <> Direction.Upstream then
                  for _, v in edgesAt g.Down id do
                      yield v.Id ]

        while not frontier.IsEmpty && (depth < 0 || step < depth) do
            frontier <- [ for id in frontier do for n in next id do if found.Add n then yield n ]
            step <- step + 1

    found

/// The graph restricted to `keep`, edges between kept vertices only
let restrict (g: Graph) (keep: HashSet<string>) : Graph =
    let vertices = g.Vertices |> Array.filter (fun v -> keep.Contains v.Id)
    let byId = Dictionary<string, Vertex>()

    for v in vertices do
        byId[v.Id] <- v

    let edges = g.Edges |> Array.filter (fun e -> keep.Contains e.From && keep.Contains e.To)
    let up, down = adjacency edges byId

    { g with
        Vertices = vertices
        Edges = edges
        ById = byId
        Up = up
        Down = down }

/// Whether the vertex's label, kind or file name holds `text`, ignoring case; any vertex for empty text
let matches (text: string) (v: Vertex) : bool =
    if isNull text || text.Trim() = "" then
        true
    else
        let t = text.Trim().ToLowerInvariant()

        v.Label.ToLowerInvariant().Contains t
        || (VertexKind.name v.Kind).Contains t
        || (fileName v.At.file).ToLowerInvariant().Contains t

/// The vertices of the kinds in `kinds` whose text matches, and the edges between them
let filter (g: Graph) (kinds: Set<VertexKind>) (text: string) : Graph =
    let keep = HashSet<string>()

    for v in g.Vertices do
        if kinds.Contains v.Kind && matches text v then
            keep.Add v.Id |> ignore

    restrict g keep

/// Whether two paths name one file: compared ignoring case, as Windows paths are (VS Code lowers the drive letter, FCS
/// raises it)
let sameFile (a: string) (b: string) =
    not (isNull a) && not (isNull b) && a.ToLowerInvariant() = b.ToLowerInvariant()

let private contains (r: P.Range) (line: int) (column: int) =
    (r.line < line || (r.line = line && r.column <= column))
    && (r.endLine > line || (r.endLine = line && r.endColumn >= column))

/// The vertex at a 1-based line and 0-based column of a file: the innermost one whose range holds it, else the first on
/// the line
let vertexAt (g: Graph) (file: string) (line: int) (column: int) : Vertex option =
    let inFile = g.Vertices |> Array.filter (fun v -> sameFile v.At.file file)

    let span (v: Vertex) =
        (v.At.endLine - v.At.line) * 100000 + (v.At.endColumn - v.At.column)

    match
        inFile
        |> Array.indexed
        |> Array.filter (fun (_, v) -> contains v.At line column)
        |> Array.sortBy (fun (i, v) -> span v, i)
    with
    | [||] ->
        inFile
        |> Array.indexed
        |> Array.filter (fun (_, v) -> v.At.line = line)
        |> Array.sortBy (fun (i, v) -> v.At.column, i)
        |> Array.tryHead
        |> Option.map snd
    | found -> Some(snd found[0])

/// The vertices of a file, in source order
let inFile (g: Graph) (file: string) : Vertex[] =
    g.Vertices
    |> Array.indexed
    |> Array.filter (fun (_, v) -> sameFile v.At.file file)
    |> Array.sortBy (fun (i, v) -> v.At.line, v.At.column, i)
    |> Array.map snd

/// The direct neighbours of a vertex, each with the edge's kind, in edge order
let around (g: Graph) (id: string) : (EdgeKind * Vertex) list * (EdgeKind * Vertex) list =
    edgesAt g.Up id, edgesAt g.Down id

/// How many edges a vertex has, in and out
let degree (g: Graph) (id: string) : int =
    (edgesAt g.Up id).Length + (edgesAt g.Down id).Length

/// An edge's name from one end's side: from the target's (upstream: what leads to it) or the source's
let edgeName (upstream: bool) (kind: EdgeKind) : string =
    match upstream, kind with
    | true, EdgeKind.Reads -> "reads"
    | true, EdgeKind.MayRead -> "may read"
    | true, EdgeKind.Writes -> "written by"
    | true, EdgeKind.Runs -> "run by"
    | true, EdgeKind.Holds -> "held by"
    | false, EdgeKind.Reads -> "read by"
    | false, EdgeKind.MayRead -> "may be read by"
    | false, EdgeKind.Writes -> "writes"
    | false, EdgeKind.Runs -> "runs"
    | false, EdgeKind.Holds -> "holds"

/// How many vertices of each kind, in VertexKind.all order, kinds with none left out
let counts (g: Graph) : (VertexKind * int) list =
    [ for k in VertexKind.all do
          let n = g.Vertices |> Array.filter (fun v -> v.Kind = k) |> Array.length
          if n > 0 then yield k, n ]

/// The violated hazard checks, in source order
let violated (g: Graph) : P.Hazard[] =
    g.Hazards
    |> Array.indexed
    |> Array.filter (fun (_, h) -> h.verdict = "violated")
    |> Array.sortBy (fun (i, h) -> h.at.file, h.at.line, h.at.column, i)
    |> Array.map snd
