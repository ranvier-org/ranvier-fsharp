/// A layered drawing of a Graph: what wakes on the left (or top), what it wakes to the right (or below). Pure and
/// deterministic, so the .NET tests pin what the webview draws.
/// <remarks>
/// Sugiyama-style in four steps: the edges that close a cycle (a feedback write) are reversed, found by a depth-first
/// search in vertex order; each vertex goes one layer past its furthest predecessor; a few barycentre sweeps order each
/// layer to cross fewer edges; then each layer is a column (or row), centred on the widest. Linear in the edges per
/// sweep, so a graph of thousands of vertices lays out in milliseconds.
/// </remarks>
module Ranvier.VSCode.Layout

open System
open System.Collections.Generic
open Ranvier.VSCode.Graph

[<RequireQualifiedAccess>]
type Flow =
    | LeftToRight
    | TopToBottom

type Options =
    { Flow: Flow
      /// Barycentre sweeps, down and up: more cross fewer edges and cost more
      Iterations: int
      /// Between two layers
      LayerGap: float
      /// Between two vertices of a layer
      NodeGap: float
      /// The width a label character takes, for sizing boxes
      CharWidth: float
      MinWidth: float
      MaxWidth: float
      Height: float }

module Options =
    let defaults =
        { Flow = Flow.LeftToRight
          Iterations = 4
          LayerGap = 72.
          NodeGap = 16.
          CharWidth = 7.
          MinWidth = 64.
          MaxWidth = 260.
          Height = 30. }

type Box =
    { Id: string
      X: float
      Y: float
      Width: float
      Height: float
      Layer: int
      Order: int }

type Route =
    { From: string
      To: string
      Kind: EdgeKind
      /// It points against the flow: it closes a cycle, or joins a vertex to one in its own or an earlier layer
      Back: bool
      /// An SVG path, a cubic Bézier from the source's side to the target's
      Path: string
      /// Where the path ends, for the arrow
      EndX: float
      EndY: float }

type Layout =
    { Boxes: Box[]
      ById: IReadOnlyDictionary<string, Box>
      Routes: Route[]
      Width: float
      Height: float
      Layers: int }

/// A box's width for a label: room for its characters and padding, within the minimum and maximum
let widthOf (o: Options) (label: string) : float =
    let text = if isNull label then 0 else label.Length
    min o.MaxWidth (max o.MinWidth (float text * o.CharWidth + 28.))

/// The label as it fits a box of `width`: cut with an ellipsis when too long
let fitLabel (o: Options) (label: string) (width: float) : string =
    if isNull label then
        ""
    else
        let room = int ((width - 28.) / o.CharWidth)

        if label.Length <= room || room < 2 then label else label.Substring(0, room - 1) + "…"

let private num (x: float) : string = string (Math.Round(x, 1))

let empty: Layout =
    { Boxes = [||]
      ById = Dictionary<string, Box>()
      Routes = [||]
      Width = 0.
      Height = 0.
      Layers = 0 }

let private build (o: Options) (g: Graph) : Layout =
    let n = g.Vertices.Length
    let index = Dictionary<string, int>()
    g.Vertices |> Array.iteri (fun i v -> index[v.Id] <- i)

    let edges =
        g.Edges
        |> Array.choose (fun e ->
            match index.TryGetValue e.From, index.TryGetValue e.To with
            | (true, a), (true, b) when a <> b -> Some(a, b, e)
            | _ -> None)

    let outs = Array.init n (fun _ -> ResizeArray<int>())

    for a, b, _ in edges do
        outs[a].Add b

    // 1. The edges that close a cycle, by an iterative depth-first search in vertex order
    let backOf = Array.init n (fun _ -> HashSet<int>())
    let state = Array.zeroCreate<int> n
    let stackNode = Array.zeroCreate<int> n
    let stackNext = Array.zeroCreate<int> n

    for root in 0 .. n - 1 do
        if state[root] = 0 then
            let mutable sp = 0
            stackNode[0] <- root
            stackNext[0] <- 0
            state[root] <- 1

            while sp >= 0 do
                let v = stackNode[sp]
                let i = stackNext[sp]

                if i < outs[v].Count then
                    stackNext[sp] <- i + 1
                    let w = outs[v][i]

                    if state[w] = 1 then
                        backOf[v].Add w |> ignore
                    elif state[w] = 0 then
                        state[w] <- 1
                        sp <- sp + 1
                        stackNode[sp] <- w
                        stackNext[sp] <- 0
                else
                    state[v] <- 2
                    sp <- sp - 1

    let isBack (a: int) (b: int) = backOf[a].Contains b

    // The acyclic edges: a closing edge reversed
    let preds = Array.init n (fun _ -> ResizeArray<int>())
    let succs = Array.init n (fun _ -> ResizeArray<int>())

    for a, b, _ in edges do
        let a, b = if isBack a b then b, a else a, b
        preds[b].Add a
        succs[a].Add b

    // 2. Layers: one past the furthest predecessor, in topological order (Kahn, by vertex order)
    let layer = Array.zeroCreate<int> n
    let indegree = Array.init n (fun v -> preds[v].Count)
    let queue = Queue<int>()

    for v in 0 .. n - 1 do
        if indegree[v] = 0 then
            queue.Enqueue v

    while queue.Count > 0 do
        let v = queue.Dequeue()

        for w in succs[v] do
            layer[w] <- max layer[w] (layer[v] + 1)
            indegree[w] <- indegree[w] - 1

            if indegree[w] = 0 then
                queue.Enqueue w

    let layers = (Array.max layer) + 1
    let members = Array.init layers (fun _ -> ResizeArray<int>())

    for v in 0 .. n - 1 do
        members[layer[v]].Add v

    // 3. Order: barycentre sweeps on positions normalised to each layer's size
    let pos = Array.zeroCreate<float> n

    let place (l: int) =
        let count = float members[l].Count
        members[l] |> Seq.iteri (fun i v -> pos[v] <- (float i + 0.5) / count)

    for l in 0 .. layers - 1 do
        place l

    let sweep (l: int) (neighbours: ResizeArray<int>[]) =
        let keyed =
            members[l]
            |> Seq.mapi (fun i v ->
                let ns = neighbours[v]

                let key =
                    if ns.Count = 0 then
                        pos[v]
                    else
                        (ns |> Seq.sumBy (fun u -> pos[u])) / float ns.Count

                key, i, v)
            |> Seq.sortBy (fun (key, i, _) -> key, i)
            |> Seq.map (fun (_, _, v) -> v)
            |> Array.ofSeq

        members[l].Clear()
        members[l].AddRange keyed
        place l

    for _ in 1 .. max 0 o.Iterations do
        for l in 1 .. layers - 1 do
            sweep l preds

        for l in layers - 2 .. -1 .. 0 do
            sweep l succs

    // 4. Coordinates: each layer a column (or row), centred on the largest
    let widths = g.Vertices |> Array.map (fun v -> widthOf o v.Label)
    let h = o.Height
    let boxes = Array.zeroCreate<Box> n

    match o.Flow with
    | Flow.LeftToRight ->
        let columnWidth = Array.init layers (fun l -> members[l] |> Seq.map (fun v -> widths[v]) |> Seq.max)

        let columnHeight =
            Array.init layers (fun l -> float members[l].Count * h + float (members[l].Count - 1) * o.NodeGap)

        let tallest = Array.max columnHeight
        let mutable x = 0.

        for l in 0 .. layers - 1 do
            let top = (tallest - columnHeight[l]) / 2.

            members[l]
            |> Seq.iteri (fun i v ->
                boxes[v] <-
                    { Id = g.Vertices[v].Id
                      X = x + (columnWidth[l] - widths[v]) / 2.
                      Y = top + float i * (h + o.NodeGap)
                      Width = widths[v]
                      Height = h
                      Layer = l
                      Order = i })

            x <- x + columnWidth[l] + o.LayerGap
    | Flow.TopToBottom ->
        let rowWidth =
            Array.init layers (fun l ->
                (members[l] |> Seq.sumBy (fun v -> widths[v])) + float (members[l].Count - 1) * o.NodeGap)

        let widest = Array.max rowWidth

        for l in 0 .. layers - 1 do
            let mutable x = (widest - rowWidth[l]) / 2.

            members[l]
            |> Seq.iteri (fun i v ->
                boxes[v] <-
                    { Id = g.Vertices[v].Id
                      X = x
                      Y = float l * (h + o.LayerGap)
                      Width = widths[v]
                      Height = h
                      Layer = l
                      Order = i }

                x <- x + widths[v] + o.NodeGap)

    // Routes: forward edges leave a box's far side for the next box's near side; the rest loop round below (or right)
    let routes =
        edges
        |> Array.map (fun (a, b, e) ->
            let s = boxes[a]
            let t = boxes[b]
            let forward = t.Layer > s.Layer

            let path, ex, ey =
                match o.Flow, forward with
                | Flow.LeftToRight, true ->
                    let sx, sy = s.X + s.Width, s.Y + h / 2.
                    let ex, ey = t.X, t.Y + h / 2.
                    let dx = max 24. ((ex - sx) / 2.)
                    $"M{num sx},{num sy} C{num (sx + dx)},{num sy} {num (ex - dx)},{num ey} {num ex},{num ey}", ex, ey
                | Flow.LeftToRight, false ->
                    let sx, sy = s.X + s.Width / 2., s.Y + h
                    let ex, ey = t.X + t.Width / 2., t.Y + h
                    let drop = max sy ey + 28. + abs (ex - sx) * 0.12
                    $"M{num sx},{num sy} C{num sx},{num drop} {num ex},{num drop} {num ex},{num ey}", ex, ey
                | Flow.TopToBottom, true ->
                    let sx, sy = s.X + s.Width / 2., s.Y + h
                    let ex, ey = t.X + t.Width / 2., t.Y
                    let dy = max 20. ((ey - sy) / 2.)
                    $"M{num sx},{num sy} C{num sx},{num (sy + dy)} {num ex},{num (ey - dy)} {num ex},{num ey}", ex, ey
                | Flow.TopToBottom, false ->
                    let sx, sy = s.X + s.Width, s.Y + h / 2.
                    let ex, ey = t.X + t.Width, t.Y + h / 2.
                    let out = max sx ex + 28. + abs (ey - sy) * 0.12
                    $"M{num sx},{num sy} C{num out},{num sy} {num out},{num ey} {num ex},{num ey}", ex, ey

            { From = e.From
              To = e.To
              Kind = e.Kind
              Back = not forward
              Path = path
              EndX = ex
              EndY = ey })

    let byId = Dictionary<string, Box>()

    for b in boxes do
        byId[b.Id] <- b

    let right = boxes |> Array.map (fun b -> b.X + b.Width) |> Array.max
    let bottom = boxes |> Array.map (fun b -> b.Y + b.Height) |> Array.max

    { Boxes = boxes
      ById = byId
      Routes = routes
      // Room for the loops of the backward routes
      Width = right + (if o.Flow = Flow.TopToBottom then 60. else 0.)
      Height = bottom + (if o.Flow = Flow.LeftToRight then 60. else 0.)
      Layers = layers }

/// The layered drawing of `g`; empty for a graph with no vertex
let layered (o: Options) (g: Graph) : Layout =
    if g.Vertices.Length = 0 then empty else build o g
