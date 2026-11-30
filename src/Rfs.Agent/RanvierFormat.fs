/// The compact text format for the Ranvier graph, made for agents: one line per item, paths once, flags only when
/// set, violated hazards first, every list bounded. Pure over the wire types in Rfs.GraphProtocol.
module internal Rfs.Agent.RanvierFormat

open System
open System.Collections.Generic

module P = Rfs.GraphProtocol

/// The graph indexed for printing: nodes by id, reads both ways, and how often a label repeats in a file.
type private Index(root: string, g: P.Graph) =
    let nodes = Dictionary<string, P.Node>()
    let sources = Dictionary<string, ResizeArray<string * bool>>()
    let readers = Dictionary<string, ResizeArray<string>>()
    let labels = Dictionary<struct (string * string), int>()

    let rel (path: string) = WorkspaceRoot.relativePath root path

    do
        for n in g.nodes do
            nodes[n.id] <- n
            let key = struct (rel n.at.file, n.label)
            labels[key] <- (match labels.TryGetValue key with | true, c -> c + 1 | _ -> 1)

        for r in g.reads do
            (match sources.TryGetValue r.reader with
             | true, l -> l
             | _ ->
                 let l = ResizeArray()
                 sources[r.reader] <- l
                 l).Add((r.source, r.must))

            (match readers.TryGetValue r.source with
             | true, l -> l
             | _ ->
                 let l = ResizeArray()
                 readers[r.source] <- l
                 l).Add r.reader

    member _.Rel(path: string) = rel path
    member _.Node(id: string) : P.Node option =
        match nodes.TryGetValue id with
        | true, n -> Some n
        | _ -> None

    member _.Sources(id: string) : (string * bool) list =
        match sources.TryGetValue id with
        | true, l -> List.ofSeq l
        | _ -> []

    member _.Readers(id: string) : string list =
        match readers.TryGetValue id with
        | true, l -> List.ofSeq l
        | _ -> []

    /// A reference to a node: its label, with @line when the answer holds another node of that label in the file,
    /// or @path:line when it is in a file other than fromFile. A node the answer does not hold is @path:line, read
    /// from its id; "?" when the id gives no position.
    member _.Handle(fromFile: string option, id: string) : string =
        match nodes.TryGetValue id with
        | false, _ ->
            // Outside the answer: its position from the id, n:<fullpath>:<line>:<col>:<endLine>:<endCol>.
            let parts = id.Split ':'

            if id.StartsWith "n:" && parts.Length >= 6 && Int32.TryParse parts[parts.Length - 4] |> fst then
                let path = String.Join(":", parts[1 .. parts.Length - 5])
                $"@{rel path}:{parts[parts.Length - 4]}"
            else
                "?"
        | true, n ->
            let f = rel n.at.file

            match fromFile with
            | Some ff when ff <> f -> $"{n.label}@{f}:{n.at.line}"
            | _ ->
                match labels.TryGetValue(struct (f, n.label)) with
                | true, c when c > 1 -> $"{n.label}@{n.at.line}"
                | _ -> n.label

let private pos (r: P.Range) = $"{r.line}:{r.column + 1}"

let private order (r: P.Range) = struct (r.line, r.column)

let private isSet (s: string) = not (String.IsNullOrEmpty s)

let private commaList (xs: string list) = String.Join(", ", xs)

let private isComputation (kind: string) = kind <> "signal" && kind <> "editable"

let private wakesIn (ix: Index) (write: P.Write) : string list =
    let seen = HashSet<string>(write.targets)
    let result = ResizeArray<string>()
    let mutable frontier = List.ofArray write.targets

    while not frontier.IsEmpty do
        let next = ResizeArray<string>()

        for s in frontier do
            for r in ix.Readers s do
                if seen.Add r then
                    match ix.Node r with
                    | Some n ->
                        next.Add r

                        if isComputation n.kind then
                            result.Add r
                    | None -> ()

        frontier <- List.ofSeq next

    List.ofSeq result

/// The ids of the computations that run again after a write: those reachable from its targets along reads, in the
/// order they are first reached, signals and editables left out.
let wakes (graph: P.Graph) (write: P.Write) : string list = wakesIn (Index("", graph)) write

let private nodeFlags (n: P.Node) =
    [ if n.many then "many"
      if n.escapes then "escapes"
      if n.unknownReaders then "unseen-readers"
      if n.readsUnknown then "reads-unknown"
      if n.customComparer then "custom-eq"
      if n.createdAtInit then "at-init" ]

let private context (c: string) = if c = "top level" then "top" else c

let private nodeLine (ix: Index) (n: P.Node) =
    let f = ix.Rel n.at.file
    let flags = nodeFlags n

    let reads =
        ix.Sources n.id
        |> List.map (fun (s, must) -> ix.Handle(Some f, s) + (if must then "" else "?"))

    $"{pos n.at} {n.kind} {ix.Handle(None, n.id)}"
    + (if flags.IsEmpty then "" else " " + String.Join(" ", flags))
    + (if reads.IsEmpty then "" else " <- " + commaList reads)

let private writeLine (ix: Index) (w: P.Write) =
    let f = Some(ix.Rel w.at.file)
    let handle id = ix.Handle(f, id)
    let targets = (w.targets |> List.ofArray |> List.map handle) @ (if w.targetUnknown then [ "?" ] else [])

    let fromReads =
        if w.value = "computed" then
            (w.valueReads |> List.ofArray |> List.map handle) @ (if w.valueOpaque then [ "?" ] else [])
        else
            []

    let writer =
        if isSet w.writer && (ix.Node w.writer).IsSome then
            Some(handle w.writer)
        else
            None

    let tags =
        (w.contexts |> List.ofArray |> List.map context)
        @ [ if w.mayRepeat then "repeats"
            if w.mayRunUnseen then "unseen"
            if w.posted then "posted" ]

    let wakeHandles = wakesIn ix w |> List.map handle

    $"{pos w.at} set {commaList targets}"
    + (if fromReads.IsEmpty then "" else " from " + commaList fromReads)
    + (if isSet w.definition then " in " + w.definition else "")
    + (match writer with | Some h -> " by " + h | None -> "")
    + (if tags.IsEmpty then "" else " [" + commaList tags + "]")
    + (if wakeHandles.IsEmpty then "" else " -> " + commaList wakeHandles)

let private fieldLine (ix: Index) (fd: P.Field) =
    let f = Some(ix.Rel fd.at.file)
    let held = (fd.nodes |> List.ofArray |> List.map (fun id -> ix.Handle(f, id))) @ (if fd.unknown then [ "?" ] else [])
    $"{pos fd.at} field {fd.holder}.{fd.field} holds {commaList held}"

let private verdictRank (v: string) =
    match v with
    | "violated" -> 0
    | "unknown" -> 1
    | _ -> 2

/// One section of rows (file, lines): items at two spaces, or grouped under two-space file lines at four. Stops at max.
let private section (out: ResizeArray<string>) (multi: bool) (title: string) (rows: (string * string list) list) (max: int) =
    if not rows.IsEmpty then
        out.Add title
        let mutable last: string = null

        for file, lines in List.truncate max rows do
            if multi && file <> last then
                out.Add("  " + file)
                last <- file

            for l in lines do
                out.Add((if multi then "    " else "  ") + l)

        if rows.Length > max then
            out.Add $"  +{rows.Length - max} more"

let private files (ix: Index) (g: P.Graph) =
    [ for n in g.nodes -> n.at.file
      for w in g.writes -> w.at.file
      for f in g.fields -> f.at.file
      for h in g.hazards -> h.at.file ]
    |> List.map ix.Rel
    |> List.distinct

let private where (g: P.Graph) (fs: string list) (file: string option) =
    let names = g.projects |> Array.map (fun p -> p.name) |> List.ofArray

    let head =
        match file, fs with
        | Some f, _ -> f
        | None, [ f ] -> f
        | None, _ -> g.scope

    if names.IsEmpty then head else $"{head} ({commaList names})"

let private count (g: P.Graph) (verdict: string) =
    g.hazards |> Array.filter (fun h -> h.verdict = verdict) |> Array.length

let private verdicts (g: P.Graph) =
    let v, u, p = count g "violated", count g "unknown", count g "proven"
    $"{v} violated, {u} unknown, {p} proven"

let private sortedRows (ix: Index) (xs: 'a seq) (at: 'a -> P.Range) (text: 'a -> string list) =
    xs
    |> Seq.sortBy (fun x -> struct (ix.Rel (at x).file, order (at x)))
    |> Seq.map (fun x -> ix.Rel (at x).file, text x)
    |> List.ofSeq

/// The nodes, writes, fields and hazards of `g` that start in the file `rel` (workspace-relative, any case)
let private startingIn (ix: Index) (rel: string) (g: P.Graph) : P.Graph =
    let here (r: P.Range) = String.Equals(ix.Rel r.file, rel, StringComparison.OrdinalIgnoreCase)

    {| protocol = g.protocol
       stamp = g.stamp
       scope = g.scope
       complete = g.complete
       truncated = g.truncated
       totalNodes = g.totalNodes
       projects = g.projects
       nodes = g.nodes |> Array.filter (fun n -> here n.at)
       reads = g.reads
       writes = g.writes |> Array.filter (fun w -> here w.at)
       fields = g.fields |> Array.filter (fun f -> here f.at)
       hazards = g.hazards |> Array.filter (fun h -> here h.at) |}

/// The graph of a scope. With `file`, `g` is the graph of the file's projects: only the items that start in the file
/// are listed and counted, and their handles, reads and wakes come from all of `g`.
let graph (root: string) (g: P.Graph) (file: string option) (max: int) : string =
    let ix = Index(root, g)
    let rel = file |> Option.map ix.Rel
    let shown = match rel with Some f -> startingIn ix f g | None -> g
    let fs = files ix shown
    let multi = fs.Length > 1
    let out = ResizeArray<string>()

    out.Add(
        $"{where shown fs rel}: {shown.nodes.Length} nodes, {shown.writes.Length} writes, {shown.fields.Length} fields; {verdicts shown}"
    )

    let violated =
        shown.hazards
        |> Array.filter (fun h -> h.verdict = "violated")
        |> Array.sortBy (fun h -> struct (ix.Rel h.at.file, order h.at, h.code))
        |> Array.map (fun h -> ix.Rel h.at.file, [ $"{pos h.at} {h.code} {h.message}" ])
        |> List.ofArray

    section out multi "violated:" violated max
    section out multi "nodes:" (sortedRows ix shown.nodes (fun n -> n.at) (fun n -> [ nodeLine ix n ])) max
    section out multi "writes:" (sortedRows ix shown.writes (fun w -> w.at) (fun w -> [ writeLine ix w ])) max
    section out multi "fields:" (sortedRows ix shown.fields (fun f -> f.at) (fun f -> [ fieldLine ix f ])) max

    if g.truncated || g.totalNodes > g.nodes.Length then
        out.Add $"+{g.totalNodes - g.nodes.Length} nodes left out of the scope"

    String.Join("\n", out)

let private checkLines (why: Map<string, string list>) (hs: P.Hazard list) =
    hs
    |> List.sortBy (fun h -> verdictRank h.verdict, h.code)
    |> List.map (fun h ->
        match h.verdict with
        | "violated" -> $"  {h.code} violated: {h.message}"
        | "unknown" -> $"  {h.code} unknown: {if isSet h.why then h.why else h.message}"
        | _ -> $"  {h.code} proven")

/// The most items `items` lists
let itemCap = 20

let items (root: string) (g: P.Graph) (ids: string list) (why: Map<string, string list>) : string =
    let ix = Index(root, g)
    let nodeById = g.nodes |> Array.map (fun n -> n.id, n) |> Map.ofArray
    let writeById = g.writes |> Array.map (fun w -> w.id, w) |> Map.ofArray
    let fieldById = g.fields |> Array.map (fun f -> f.id, f) |> Map.ofArray

    let describe (id: string) : (string * string list) option =
        let neighbours =
            match Map.tryFind id why with
            | Some ls -> ls |> List.map (fun l -> $"  why: {l}")
            | None -> []

        match Map.tryFind id nodeById, Map.tryFind id writeById, Map.tryFind id fieldById with
        | Some n, _, _ ->
            let f = Some(ix.Rel n.at.file)

            let readBy =
                ix.Readers n.id |> List.distinct |> List.filter (fun r -> (ix.Node r).IsSome) |> List.map (fun r -> ix.Handle(f, r))

            let setBy =
                g.writes
                |> Array.filter (fun w -> Array.contains n.id w.targets)
                |> Array.map (fun w ->
                    let at = if ix.Rel w.at.file = ix.Rel n.at.file then pos w.at else $"{ix.Rel w.at.file}:{pos w.at}"
                    at + (if isSet w.definition then " " + w.definition else ""))
                |> List.ofArray

            let lines =
                [ nodeLine ix n
                  if not readBy.IsEmpty then "  read by: " + commaList readBy
                  if not setBy.IsEmpty then "  set by: " + commaList setBy ]
                @ neighbours

            Some(ix.Rel n.at.file, lines)
        | _, Some w, _ ->
            let hs = g.hazards |> Array.filter (fun h -> h.write = w.id) |> List.ofArray
            Some(ix.Rel w.at.file, [ writeLine ix w ] @ checkLines why hs @ neighbours)
        | _, _, Some fd -> Some(ix.Rel fd.at.file, [ fieldLine ix fd ] @ neighbours)
        | _ -> None

    let described = ids |> List.choose describe
    let shown = List.truncate itemCap described
    let out = ResizeArray<string>()

    for file, rows in shown |> List.groupBy fst do
        out.Add file

        for _, lines in rows do
            out.AddRange lines

    if described.Length > itemCap then
        out.Add $"+{described.Length - itemCap} more"

    String.Join("\n", out)

let hazards (root: string) (g: P.Graph) (code: string option) (all: bool) (max: int) : string =
    let ix = Index(root, g)

    let hs =
        g.hazards
        |> Array.filter (fun h -> match code with | Some c -> h.code = c | None -> true)

    let scoped: P.Graph =
        {| protocol = g.protocol
           stamp = g.stamp
           scope = g.scope
           complete = g.complete
           truncated = g.truncated
           totalNodes = g.totalNodes
           projects = g.projects
           nodes = [||]
           reads = [||]
           writes = [||]
           fields = [||]
           hazards = hs |}

    let fs = files ix scoped
    let multi = fs.Length > 1
    let out = ResizeArray<string>()

    out.Add(
        $"hazards {where g fs None}: {verdicts scoped}"
        + (match code with | Some c -> $" ({c} only)" | None -> "")
    )

    let rows (verdict: string) (text: P.Hazard -> string list) =
        hs
        |> Array.filter (fun h -> h.verdict = verdict)
        |> Array.sortBy (fun h -> struct (ix.Rel h.at.file, order h.at, h.code))
        |> Array.map (fun h -> ix.Rel h.at.file, text h)
        |> List.ofArray

    section out multi "violated:" (rows "violated" (fun h -> [ $"{pos h.at} {h.code} {h.message}" ])) max

    section
        out
        multi
        "unknown:"
        (rows "unknown" (fun h ->
            [ $"{pos h.at} {h.code} unknown {h.message}"
              if isSet h.why then "  why: " + h.why ]))
        max

    if all then
        section out multi "proven:" (rows "proven" (fun h -> [ $"{pos h.at} {h.code} proven {h.message}" ])) max

    String.Join("\n", out)

let legend: string =
    "Ranvier reactive graph. Positions are line:col, both 1-based, in the file the item is listed under. A node is "
    + "named by its label; label@line when two nodes in one file share a label; label@File.fs:line for a node in "
    + "another file; @path:line for a node outside this answer; ? for one the graph cannot name. Items: `l:c kind label [flags] [<- reads]` for a node (a "
    + "trailing ? on a read = read on some runs only); `l:c set targets [from reads] [in definition] [by writer] "
    + "[contexts and flags] [-> wakes]` for a write; `l:c field Holder.field holds nodes`; `l:c CODE message` for a "
    + "violated hazard check, `CODE unknown message` for one the graph cannot decide, with its reason on a why: "
    + "line. Under at and find, a write's checks read `CODE violated: message`, `CODE unknown: reason` or `CODE "
    + "proven`; hazards --all adds `l:c CODE proven message`. Node flags: many (the create call may run more than "
    + "once), escapes (a reference reaches code the graph cannot see), unseen-readers (a tracked read may run where "
    + "the graph cannot see), reads-unknown (it reads a node the graph cannot resolve), custom-eq (custom comparer), "
    + "at-init (created at initialisation). Write contexts: top (top level), batch, tracked, unknown; write flags: "
    + "repeats, unseen, posted (through the target's port). by = the computation whose tracked body runs the write; "
    + "in = the definition holding it; from = nodes the "
    + "written value reads; wakes = the computations (memos, effects, bindings, async nodes) that run again after the "
    + "write, directly or through memos. Checks: RVR001 feedback, RVR002 unbatched writes, RVR003 dead write; a "
    + "verdict is violated, unknown or proven."
