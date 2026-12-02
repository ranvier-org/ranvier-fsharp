/// The graph as text other tools draw: Mermaid (Markdown previews, GitHub) and Graphviz DOT. Vertices are named v0, v1
/// and on in graph order, so an export is the same for the same graph.
module Ranvier.VSCode.Export

open System.Text
open Ranvier.VSCode.Graph

/// The colour of each kind, the same hues the webview draws
let colour (kind: VertexKind) : string =
    match kind with
    | VertexKind.Signal -> "#4b8bbe"
    | VertexKind.Editable -> "#3f9e8f"
    | VertexKind.Memo -> "#8a6fd1"
    | VertexKind.Effect -> "#d98c3f"
    | VertexKind.AsyncValue -> "#c0607a"
    | VertexKind.Boundary -> "#7a8a99"
    | VertexKind.Binding -> "#5aa05a"
    | VertexKind.Write -> "#c9a227"
    | VertexKind.Field -> "#8d7b68"

let hazardColour = "#e5484d"

let private names (g: Graph) =
    let d = System.Collections.Generic.Dictionary<string, string>()
    g.Vertices |> Array.iteri (fun i v -> d[v.Id] <- $"v{i}")
    d

let private mermaidText (s: string) =
    "\"" + s.Replace("\"", "#quot;") + "\""

let private mermaidShape (kind: VertexKind) (label: string) =
    let t = mermaidText label

    match kind with
    | VertexKind.Signal -> $"([{t}])"
    | VertexKind.Editable -> $">{t}]"
    | VertexKind.Memo -> $"[{t}]"
    | VertexKind.Effect -> "{{" + t + "}}"
    | VertexKind.AsyncValue -> $"[({t})]"
    | VertexKind.Boundary -> $"[[{t}]]"
    | VertexKind.Binding -> $"[/{t}/]"
    | VertexKind.Write -> "{" + t + "}"
    | VertexKind.Field -> $"[\\{t}/]"

let private mermaidArrow (kind: EdgeKind) =
    match kind with
    | EdgeKind.Reads -> "-->"
    | EdgeKind.MayRead -> "-.->"
    | EdgeKind.Writes -> "==>"
    | EdgeKind.Runs -> "-. runs .->"
    | EdgeKind.Holds -> "-. holds .->"

/// Partition vertices into standalone entries and 2+ member source groups (in first-seen order, members in source order)
let private groupedVertices (g: Graph) : Choice<Vertex, string * VertexKind * Vertex[]>[] =
    let counts = System.Collections.Generic.Dictionary<string, int>()

    for v in g.Vertices do
        if v.Group <> "" then
            counts[v.Group] <-
                (match counts.TryGetValue v.Group with
                 | true, c -> c + 1
                 | _ -> 1)

    let buckets = System.Collections.Generic.Dictionary<string, ResizeArray<int * Vertex>>()
    let order = ResizeArray<Choice<Vertex, string>>()

    g.Vertices
    |> Array.iteri (fun i v ->
        let shared =
            v.Group <> ""
            && (match counts.TryGetValue v.Group with
                | true, c -> c >= 2
                | _ -> false)

        if shared then
            match buckets.TryGetValue v.Group with
            | true, b -> b.Add(i, v)
            | _ ->
                buckets[v.Group] <- ResizeArray [ i, v ]
                order.Add(Choice2Of2 v.Group)
        else
            order.Add(Choice1Of2 v))

    [| for item in order ->
           match item with
           | Choice1Of2 v -> Choice1Of2 v
           | Choice2Of2 key ->
               let members =
                   buckets[key]
                   |> Seq.sortBy (fun (i, v) -> v.At.line, v.At.column, i)
                   |> Seq.map snd
                   |> Array.ofSeq

               Choice2Of2(members[0].GroupLabel, members[0].Kind, members) |]

/// A Mermaid flowchart, left to right (or top down with `topDown`)
let mermaid (topDown: bool) (g: Graph) : string =
    let name = names g
    let sb = StringBuilder()
    sb.Append(if topDown then "flowchart TD" else "flowchart LR").Append('\n') |> ignore

    let mutable gi = 0

    for entry in groupedVertices g do
        match entry with
        | Choice1Of2 v ->
            sb.Append("  ").Append(name[v.Id]).Append(mermaidShape v.Kind v.Label).Append(":::").Append(VertexKind.name v.Kind).Append('\n')
            |> ignore
        | Choice2Of2(label, _, members) ->
            sb.Append($"  subgraph g{gi}[{mermaidText label}]\n") |> ignore
            gi <- gi + 1

            for v in members do
                sb.Append("    ").Append(name[v.Id]).Append(mermaidShape v.Kind v.MemberLabel).Append(":::").Append(VertexKind.name v.Kind).Append('\n')
                |> ignore

            sb.Append("  end\n") |> ignore

    for e in g.Edges do
        sb.Append("  ").Append(name[e.From]).Append(' ').Append(mermaidArrow e.Kind).Append(' ').Append(name[e.To]).Append('\n')
        |> ignore

    for k in VertexKind.all do
        if g.Vertices |> Array.exists (fun v -> v.Kind = k) then
            sb.Append($"  classDef {VertexKind.name k} fill:{colour k},stroke:{colour k},color:#ffffff").Append('\n') |> ignore

    let flagged = g.Vertices |> Array.filter _.Hazard

    if flagged.Length > 0 then
        sb.Append($"  classDef hazard stroke:{hazardColour},stroke-width:3px").Append('\n') |> ignore

        for v in flagged do
            sb.Append("  class ").Append(name[v.Id]).Append(" hazard").Append('\n') |> ignore

    sb.ToString()

let private dotText (s: string) =
    "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\""

let private dotShape (kind: VertexKind) =
    match kind with
    | VertexKind.Signal -> "ellipse"
    | VertexKind.Editable -> "ellipse"
    | VertexKind.Memo -> "box"
    | VertexKind.Effect -> "hexagon"
    | VertexKind.AsyncValue -> "cylinder"
    | VertexKind.Boundary -> "box3d"
    | VertexKind.Binding -> "parallelogram"
    | VertexKind.Write -> "diamond"
    | VertexKind.Field -> "folder"

let private dotEdge (kind: EdgeKind) =
    match kind with
    | EdgeKind.Reads -> ""
    | EdgeKind.MayRead -> " [style=dashed]"
    | EdgeKind.Writes -> " [penwidth=2 color=\"#c9a227\"]"
    | EdgeKind.Runs -> " [style=dotted label=\"runs\"]"
    | EdgeKind.Holds -> " [style=dotted label=\"holds\" arrowhead=none]"

/// A Graphviz digraph, each vertex's tooltip its file and line
let dot (topDown: bool) (g: Graph) : string =
    let name = names g
    let sb = StringBuilder()
    sb.Append("digraph ranvier {\n") |> ignore
    sb.Append(if topDown then "  rankdir=TB;\n" else "  rankdir=LR;\n") |> ignore
    sb.Append("  node [style=filled fontcolor=white fontname=\"sans-serif\" fontsize=10];\n") |> ignore

    let emitVertex (indent: string) (label: string) (v: Vertex) =
        let border = if v.Hazard then $" color=\"{hazardColour}\" penwidth=3" else ""

        sb
            .Append(indent)
            .Append(name[v.Id])
            .Append(" [label=")
            .Append(dotText label)
            .Append(" shape=")
            .Append(dotShape v.Kind)
            .Append($" fillcolor=\"{colour v.Kind}\"")
            .Append(border)
            .Append(" tooltip=")
            .Append(dotText $"{fileName v.At.file}:{v.At.line}")
            .Append("];\n")
        |> ignore

    let mutable ci = 0

    for entry in groupedVertices g do
        match entry with
        | Choice1Of2 v -> emitVertex "  " v.Label v
        | Choice2Of2(label, kind, members) ->
            sb
                .Append($"  subgraph cluster_{ci} {{\n")
                .Append($"    label={dotText label};\n")
                .Append($"    style=\"rounded,dashed\";\n")
                .Append($"    color=\"{colour kind}\";\n")
                .Append("    fontname=\"sans-serif\"; fontsize=10;\n")
            |> ignore

            ci <- ci + 1

            for v in members do
                emitVertex "    " v.MemberLabel v

            sb.Append("  }\n") |> ignore

    for e in g.Edges do
        sb.Append("  ").Append(name[e.From]).Append(" -> ").Append(name[e.To]).Append(dotEdge e.Kind).Append(";\n") |> ignore

    sb.Append("}\n") |> ignore
    sb.ToString()

/// One line counting the graph: its vertices by kind, its edges, and its violated hazards
let summary (g: Graph) : string =
    let kinds =
        counts g
        |> List.map (fun (k, n) -> if n = 1 then $"1 {VertexKind.noun k}" else $"{n} {VertexKind.plural k}")

    let reads = g.Edges |> Array.filter (fun e -> e.Kind = EdgeKind.Reads || e.Kind = EdgeKind.MayRead) |> Array.length
    let hazards = (violated g).Length

    [ yield! kinds
      if reads > 0 then yield (if reads = 1 then "1 read" else $"{reads} reads")
      if hazards > 0 then yield (if hazards = 1 then "1 hazard" else $"{hazards} hazards") ]
    |> function
        | [] -> "no reactive nodes"
        | parts -> String.concat " · " parts
