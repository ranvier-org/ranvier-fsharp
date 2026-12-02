/// Wire values for the tests, built the way the server's answer reads
module Ranvier.VSCode.Core.Tests.Wire

module P = Rfs.GraphProtocol

let file = "/src/App.fs"

let range (line: int) (column: int) : P.Range =
    {| file = file
       line = line
       column = column
       endLine = line
       endColumn = column + 10 |}

let node (kind: string) (label: string) (line: int) : P.Node =
    let at = range line 4

    {| id = P.nodeId at
       kind = kind
       label = label
       name = label
       at = at
       project = "App"
       many = false
       escapes = false
       unknownReaders = false
       readsUnknown = false
       customComparer = false
       createdAtInit = false |}

let read (source: P.Node) (reader: P.Node) (must: bool) : P.Read =
    {| source = source.id
       reader = reader.id
       must = must |}

let writeIn (definition: string) (line: int) (targets: P.Node list) (writer: P.Node option) : P.Write =
    let at = range line 4

    {| id = P.writeId at
       at = at
       project = "App"
       targets = targets |> List.map _.id |> Array.ofList
       targetUnknown = false
       writer =
        match writer with
        | Some w -> w.id
        | None -> null
       must = true
       contexts = [| "top level" |]
       mayRepeat = false
       mayRunUnseen = false
       posted = false
       readBefore = [||]
       definition = definition
       value = "always differs"
       valueReads = [||]
       valueOpaque = false |}

let write (line: int) (targets: P.Node list) (writer: P.Node option) : P.Write =
    writeIn "bump" line targets writer

let field (line: int) (nodes: P.Node list) : P.Field =
    let at = range line 4

    {| id = P.fieldId at
       holder = "Model"
       field = "Count"
       at = at
       project = "App"
       nodes = nodes |> List.map _.id |> Array.ofList
       unknown = false |}

let hazard (w: P.Write) (verdict: string) : P.Hazard =
    {| code = "RVR002"
       message = "two writes"
       verdict = verdict
       why = null
       at = w.at
       write = w.id
       related = [||]
       project = "App" |}

let graph (nodes: P.Node list) (reads: P.Read list) (writes: P.Write list) (fields: P.Field list) (hazards: P.Hazard list) : P.Graph =
    {| protocol = 1
       stamp = 7
       scope = "file"
       complete = true
       truncated = false
       totalNodes = nodes.Length
       projects = [||]
       nodes = Array.ofList nodes
       reads = Array.ofList reads
       writes = Array.ofList writes
       fields = Array.ofList fields
       hazards = Array.ofList hazards |}

/// count -> doubled -> log, a write to count from top level, and a field holding count
let count = node "signal" "count" 6
let doubled = node "memo" "doubled" 7
let log = node "effect" "log" 9
let write1 = write 10 [ count ] None
let model = field 3 [ count ]

let basic: P.Graph =
    graph [ count; doubled; log ] [ read count doubled true; read doubled log false ] [ write1 ] [ model ] []
