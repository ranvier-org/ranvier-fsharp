/// The wire format of the Ranvier graph commands the server answers through workspace/executeCommand: ranvier.status,
/// ranvier.graph and ranvier.details. With the analysis off each is answered with null.
/// <remarks>
/// One file, compiled into the server, which serializes these values with Newtonsoft, and into the VS Code extension,
/// where fickl compiles each anonymous record to the plain object VS Code parses from the answer. So the types hold
/// anonymous records, arrays, strings, ints and bools only, a string may be null, and nothing is an option. A reader
/// treats a missing field as its default: a new field does not bump Version, a changed or removed one does.
/// </remarks>
module Rfs.GraphProtocol

/// The version of this format, in every answer's protocol field.
[<Literal>]
let Version = 1

/// Answers Status: the stamp and each analysed project's counts. Cheap: it builds nothing.
[<Literal>]
let StatusCommand = "ranvier.status"

/// Answers Graph for one GraphRequest argument.
[<Literal>]
let GraphCommand = "ranvier.graph"

/// Answers Details for one DetailsRequest argument; null when nothing of that kind is at the range.
[<Literal>]
let DetailsCommand = "ranvier.details"

/// A source range: 1-based lines, 0-based columns, as FCS gives them. File is the full path.
type Range =
    {| file: string
       line: int
       column: int
       endLine: int
       endColumn: int |}

/// A project the analysis has a graph for, or is waiting to build one for (built false).
type Project =
    {| name: string
       path: string
       built: bool
       // No fragment of it is opaque.
       complete: bool
       nodes: int
       writes: int |}

type Status =
    {| protocol: int
       // Grows each time the analysis builds a project's graph or a project loads: an unchanged stamp is an unchanged answer.
       stamp: int
       projects: Project[] |}

/// A reactive node, at its create call.
type Node =
    {| id: string
       // "signal", "memo", "effect", "async", "boundary", "editable" or "binding".
       kind: string
       // The name the hints show for it.
       label: string
       // The name diagnostics show for it.
       name: string
       at: Range
       project: string
       // The create call may run more than once, so the node stands for many instances.
       many: bool
       // A reference to it reaches code the graph cannot see.
       escapes: bool
       // A tracked read of it may run where the graph cannot see.
       unknownReaders: bool
       // The computation reads a node the graph cannot resolve.
       readsUnknown: bool
       customComparer: bool
       createdAtInit: bool |}

/// A tracked read: the computation reader reads source on every run (must) or on some runs.
type Read =
    {| source: string
       reader: string
       must: bool |}

/// A signal write, at its assignment or call.
type Write =
    {| id: string
       at: Range
       project: string
       // Node ids it may write; with targetUnknown, also nodes the graph cannot name.
       targets: string[]
       targetUnknown: bool
       // The computation whose tracked body runs it: a node id, or null.
       writer: string
       must: bool
       // "top level", "batch", "tracked", "unknown": every context it may run in.
       contexts: string[]
       mayRepeat: bool
       mayRunUnseen: bool
       // Through the target's port (Signal.Post, SignalPort).
       posted: bool
       // Node ids the writer reads before the write on every run.
       readBefore: string[]
       // The innermost definition holding the write, or null.
       definition: string
       // "always differs" or "computed".
       value: string
       // With "computed": the node ids the written value reads.
       valueReads: string[]
       valueOpaque: bool |}

/// A field of a project type that holds reactive nodes.
type Field =
    {| id: string
       holder: string
       field: string
       at: Range
       project: string
       nodes: string[]
       unknown: bool |}

/// A hazard check on a write: RVR001, RVR002 or RVR003.
type Hazard =
    {| code: string
       message: string
       // "violated", "proven" or "unknown". Only violated ones are published as diagnostics.
       verdict: string
       // With "unknown": why the graph cannot tell.
       why: string
       at: Range
       // The write's id.
       write: string
       related: Range[]
       project: string |}

type Graph =
    {| protocol: int
       stamp: int
       // "file", "project" or "workspace".
       scope: string
       // Every project in it is complete.
       complete: bool
       // maxNodes left nodes out: totalNodes were in scope.
       truncated: bool
       totalNodes: int
       projects: Project[]
       nodes: Node[]
       reads: Read[]
       writes: Write[]
       fields: Field[]
       hazards: Hazard[] |}

/// The ranvier.graph argument. Every field may be missing.
type GraphRequest =
    {| // "file" (the default), "project" or "workspace".
       scope: string
       // The document the file and project scopes are of.
       uri: string
       // At most this many nodes; 0 or missing: 2000.
       maxNodes: int
       // Leave out the hazard checks, which cost the most.
       noHazards: bool |}

/// The ranvier.details argument.
type DetailsRequest =
    {| // "node", "write" or "field".
       kind: string
       at: Range |}

/// A part of a details line that goes somewhere.
type Link = {| label: string; at: Range[] |}

type Details =
    {| protocol: int
       kind: string
       at: Range
       title: string
       // The texts the hints and lenses show for it, every name and reason spelled out.
       lines: string[]
       // The named parts of lines, with where each goes.
       links: Link[]
       // The reasons behind + unknown.
       why: string[] |}

/// The default and the ceiling of GraphRequest.maxNodes.
[<Literal>]
let DefaultMaxNodes = 2000

/// The id of the node created at a range.
let nodeId (r: Range) : string =
    "n:" + r.file + ":" + string r.line + ":" + string r.column + ":" + string r.endLine + ":" + string r.endColumn

/// The id of the write at a range.
let writeId (r: Range) : string =
    "w:" + r.file + ":" + string r.line + ":" + string r.column + ":" + string r.endLine + ":" + string r.endColumn

/// The id of the field declared at a range.
let fieldId (r: Range) : string =
    "f:" + r.file + ":" + string r.line + ":" + string r.column + ":" + string r.endLine + ":" + string r.endColumn
