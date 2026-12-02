/// A layered drawing of a Graph: what wakes on the left (or top), what it wakes to the right (or below). Pure and
/// deterministic, so the .NET tests pin what the webview draws.
/// <remarks>
/// Connected components are laid out in source order and stacked cleanly so unrelated subgraphs do not braid across
/// columns. Within each component, Sugiyama-style layering reverses cycle-closing edges by depth-first search, pulls
/// unrooted sources next to their earliest reader, inserts pass-through corridors for multi-layer edges, sweeps
/// source-grouped blocks atomically, and staggers multi-edge ports so neither routes nor arrowheads collide.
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
      /// Between two vertices or groups of a layer
      NodeGap: float
      /// Between two disconnected components
      ComponentGap: float
      /// Padding inside a multi-member group container
      GroupPadding: float
      /// Header height of a multi-member group container
      GroupHeader: float
      /// Between sibling vertices inside one group container
      GroupItemGap: float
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
          ComponentGap = 28.
          GroupPadding = 6.
          GroupHeader = 18.
          GroupItemGap = 5.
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

type GroupBox =
    { Key: string
      Kind: VertexKind
      Label: string
      X: float
      Y: float
      Width: float
      Height: float
      Layer: int
      Members: string[] }

type Route =
    { From: string
      To: string
      Kind: EdgeKind
      /// It points against the flow: it closes a cycle, or joins a vertex to one in its own or an earlier layer
      Back: bool
      /// An SVG path, a cubic Bézier spline from the source's side to the target's
      Path: string
      /// Where the path ends, for the arrow
      EndX: float
      EndY: float }

type Layout =
    { Boxes: Box[]
      Groups: GroupBox[]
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
      Groups = [||]
      ById = Dictionary<string, Box>()
      Routes = [||]
      Width = 0.
      Height = 0.
      Layers = 0 }

let private spreadOffsets (sideSpan: float) (count: int) : float[] =
    if count <= 1 then
        [| 0. |]
    else
        let spread = min (max 0. (sideSpan - 14.)) (float (count - 1) * 5.5)
        let step = spread / float (count - 1)
        Array.init count (fun j -> -spread / 2. + float j * step)

/// Smooth cubic Bézier chain through waypoints `(x0, y0) .. (xk, yk)`
let private splineLR (dxShift: float) (dyShift: float) (pts: (float * float)[]) : string =
    let sb = System.Text.StringBuilder()
    let sx, sy = fst pts[0] + dxShift, snd pts[0] + dyShift
    sb.Append($"M{num sx},{num sy}") |> ignore

    for i in 0 .. pts.Length - 2 do
        let x0, y0 = fst pts[i] + dxShift, snd pts[i] + dyShift
        let x1, y1 = fst pts[i + 1] + dxShift, snd pts[i + 1] + dyShift
        let dx =
            if abs (y1 - y0) < 0.05 then
                max 4. ((x1 - x0) / 3.)
            else
                max 20. ((x1 - x0) / 2.)

        sb.Append($" C{num (x0 + dx)},{num y0} {num (x1 - dx)},{num y1} {num x1},{num y1}") |> ignore

    sb.ToString()

let private splineTB (dxShift: float) (dyShift: float) (pts: (float * float)[]) : string =
    let sb = System.Text.StringBuilder()
    let sx, sy = fst pts[0] + dxShift, snd pts[0] + dyShift
    sb.Append($"M{num sx},{num sy}") |> ignore

    for i in 0 .. pts.Length - 2 do
        let x0, y0 = fst pts[i] + dxShift, snd pts[i] + dyShift
        let x1, y1 = fst pts[i + 1] + dxShift, snd pts[i + 1] + dyShift
        let dy =
            if abs (x1 - x0) < 0.05 then
                max 4. ((y1 - y0) / 3.)
            else
                max 18. ((y1 - y0) / 2.)

        sb.Append($" C{num x0},{num (y0 + dy)} {num x1},{num (y1 - dy)} {num x1},{num y1}") |> ignore

    sb.ToString()

let private formatCubics (dx: float) (dy: float) (sx: float, sy: float) (segs: ((float * float) * (float * float) * (float * float))[]) : string =
    let sb = System.Text.StringBuilder()
    sb.Append($"M{num (sx + dx)},{num (sy + dy)}") |> ignore

    for (c1x, c1y), (c2x, c2y), (ex, ey) in segs do
        sb.Append($" C{num (c1x + dx)},{num (c1y + dy)} {num (c2x + dx)},{num (c2y + dy)} {num (ex + dx)},{num (ey + dy)}") |> ignore

    sb.ToString()

type private PendingRoute =
    { Edge: Edge
      Back: bool
      EndX: float
      EndY: float
      Render: float -> float -> string }

type private SubLayout =
    { Boxes: (int * Box)[]
      Groups: GroupBox[]
      Routes: (int * PendingRoute)[]
      Width: float
      Height: float
      Layers: int }

/// Lays out one connected component (`compVerts` in ascending global vertex order, `compEdges` as `(globalEdgeIdx, localA, localB, edge)`)
let private buildComponent
    (o: Options)
    (g: Graph)
    (compIdx: int)
    (compVerts: int[])
    (compEdges: (int * int * int * Edge)[])
    : SubLayout =
    let m = compVerts.Length
    let outs = Array.init m (fun _ -> ResizeArray<int>())

    for _, a, b, _ in compEdges do
        outs[a].Add b

    // 1. Cycle-closing edges by iterative DFS in vertex order
    let backOf = Array.init m (fun _ -> HashSet<int>())
    let state = Array.zeroCreate<int> m
    let stackNode = Array.zeroCreate<int> m
    let stackNext = Array.zeroCreate<int> m

    for root in 0 .. m - 1 do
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

    let dagPreds = Array.init m (fun _ -> ResizeArray<int>())
    let dagSuccs = Array.init m (fun _ -> ResizeArray<int>())

    for _, a, b, _ in compEdges do
        let u, w = if isBack a b then b, a else a, b
        dagPreds[w].Add u
        dagSuccs[u].Add w

    // 2. Layers: longest path from sources, then pull unrooted sources forward next to their earliest reader
    let realLayer = Array.zeroCreate<int> m
    let indegree = Array.init m (fun v -> dagPreds[v].Count)
    let queue = Queue<int>()

    for v in 0 .. m - 1 do
        if indegree[v] = 0 then
            queue.Enqueue v

    while queue.Count > 0 do
        let v = queue.Dequeue()

        for w in dagSuccs[v] do
            realLayer[w] <- max realLayer[w] (realLayer[v] + 1)
            indegree[w] <- indegree[w] - 1

            if indegree[w] = 0 then
                queue.Enqueue w

    for v in 0 .. m - 1 do
        if dagPreds[v].Count = 0 && dagSuccs[v].Count > 0 then
            let earliest = dagSuccs[v] |> Seq.map (fun w -> realLayer[w]) |> Seq.min
            realLayer[v] <- earliest - 1

    // Keep members of the same multi-member group in one layer when doing so violates no forward edge
    let groupBuckets = Dictionary<string, ResizeArray<int>>()

    for v in 0 .. m - 1 do
        let grp = g.Vertices[compVerts[v]].Group

        if grp <> "" then
            match groupBuckets.TryGetValue grp with
            | true, b -> b.Add v
            | _ -> groupBuckets[grp] <- ResizeArray [ v ]

    for KeyValue(_, bucket) in groupBuckets do
        if bucket.Count >= 2 then
            let targetL = bucket |> Seq.map (fun v -> realLayer[v]) |> Seq.max

            let canAlign =
                bucket
                |> Seq.forall (fun v ->
                    dagSuccs[v] |> Seq.forall (fun w -> realLayer[w] > targetL)
                    && dagPreds[v] |> Seq.forall (fun u -> realLayer[u] < targetL))

            if canAlign then
                for v in bucket do
                    realLayer[v] <- targetL

    let layers = (Array.max realLayer) + 1

    // Insert virtual pass-through waypoints on forward edges that span > 1 layer so routes never cut intermediate boxes
    let dummyLayers = ResizeArray<int>()
    let edgeWaypoints = Array.create compEdges.Length ([||]: int[])

    for ei in 0 .. compEdges.Length - 1 do
        let _, a, b, _ = compEdges[ei]

        if not (isBack a b) && realLayer[b] - realLayer[a] > 1 then
            let span = realLayer[b] - realLayer[a] - 1
            let wps = Array.zeroCreate<int> span

            for s in 1 .. span do
                let dIdx = m + dummyLayers.Count
                dummyLayers.Add(realLayer[a] + s)
                wps[s - 1] <- dIdx

            edgeWaypoints[ei] <- wps

    let totalVerts = m + dummyLayers.Count
    let allLayer = Array.init totalVerts (fun v -> if v < m then realLayer[v] else dummyLayers[v - m])
    let preds = Array.init totalVerts (fun _ -> ResizeArray<int>())
    let succs = Array.init totalVerts (fun _ -> ResizeArray<int>())

    for ei in 0 .. compEdges.Length - 1 do
        let _, a, b, _ = compEdges[ei]
        let u, w = if isBack a b then b, a else a, b
        let wps = edgeWaypoints[ei]

        if wps.Length = 0 || isBack a b then
            preds[w].Add u
            succs[u].Add w
        else
            let mutable prev = u

            for d in wps do
                preds[d].Add prev
                succs[prev].Add d
                prev <- d

            preds[w].Add prev
            succs[prev].Add w

    let members = Array.init layers (fun _ -> ResizeArray<int>())

    for v in 0 .. totalVerts - 1 do
        members[allLayer[v]].Add v

    // 3. Order: source-grouped real vertices move as one contiguous block in source-line order
    let fileKey (gv: int) =
        let f = g.Vertices[gv].At.file
        if isNull f then "" else f.ToLowerInvariant()

    let sourceOrder (v: int) =
        if v < m then
            let gv = compVerts[v]
            let at = g.Vertices[gv].At
            0, fileKey gv, at.line, at.column, gv
        else
            1, "", Int32.MaxValue, v, v

    let blocks =
        Array.init layers (fun l ->
            let counts = Dictionary<string, int>()

            for v in members[l] do
                if v < m then
                    let grp = g.Vertices[compVerts[v]].Group

                    if grp <> "" then
                        counts[grp] <-
                            (match counts.TryGetValue grp with
                             | true, c -> c + 1
                             | _ -> 1)

            let byGroup = Dictionary<string, ResizeArray<int>>()
            let raw = ResizeArray<string * ResizeArray<int>>()

            for v in members[l] do
                if v < m then
                    let grp = g.Vertices[compVerts[v]].Group

                    let shared =
                        grp <> ""
                        && (match counts.TryGetValue grp with
                            | true, c -> c >= 2
                            | _ -> false)

                    if shared then
                        match byGroup.TryGetValue grp with
                        | true, bucket -> bucket.Add v
                        | _ ->
                            let bucket = ResizeArray [ v ]
                            byGroup[grp] <- bucket
                            raw.Add(grp, bucket)
                    else
                        raw.Add("", ResizeArray [ v ])
                else
                    raw.Add("", ResizeArray [ v ])

            let formed =
                raw
                |> Seq.mapi (fun bi (_, bucket) ->
                    let arr = bucket |> Seq.sortBy sourceOrder |> Array.ofSeq
                    sourceOrder arr[0], bi, arr)
                |> Seq.sortBy (fun (src, bi, _) -> src, bi)
                |> Seq.map (fun (_, _, arr) -> arr)
                |> Array.ofSeq

            members[l].Clear()

            for b in formed do
                members[l].AddRange b

            ResizeArray<int[]> formed)

    let pos = Array.zeroCreate<float> totalVerts

    let place (l: int) =
        let count = float (max 1 members[l].Count)
        members[l] |> Seq.iteri (fun i v -> pos[v] <- (float i + 0.5) / count)

    for l in 0 .. layers - 1 do
        place l

    let sweep (l: int) (neighbours: ResizeArray<int>[]) =
        let keyed =
            blocks[l]
            |> Seq.mapi (fun bi block ->
                let mutable sum = 0.
                let mutable cnt = 0

                for v in block do
                    for u in neighbours[v] do
                        sum <- sum + pos[u]
                        cnt <- cnt + 1

                let rawKey =
                    if cnt = 0 then
                        (block |> Array.sumBy (fun v -> pos[v])) / float block.Length
                    else
                        sum / float cnt

                Math.Round(rawKey, 9), bi, block)
            |> Seq.sortBy (fun (key, bi, _) -> key, bi)
            |> Seq.map (fun (_, _, block) -> block)
            |> Array.ofSeq

        blocks[l].Clear()
        blocks[l].AddRange keyed
        members[l].Clear()

        for b in keyed do
            members[l].AddRange b

        place l

    for _ in 1 .. max 0 o.Iterations do
        for l in 1 .. layers - 1 do
            sweep l preds

        for l in layers - 2 .. -1 .. 0 do
            sweep l succs

    // 4. Coordinates: real blocks, multi-member groups, and pass-through corridors
    let h = o.Height
    let corridorSpan = 10.
    let boxes = Array.zeroCreate<Box> m
    let groups = ResizeArray<GroupBox>()
    let dummySpan = Array.zeroCreate<float * float * float> dummyLayers.Count // LR: (colLeft, colRight, y); TB: (yTop, yBottom, x)
    let colSpan = Array.zeroCreate<float * float> layers

    match o.Flow with
    | Flow.LeftToRight ->
        let blockMetrics =
            Array.init layers (fun l ->
                blocks[l]
                |> Seq.map (fun b ->
                    if b.Length = 1 && b[0] >= m then
                        0., 0., corridorSpan
                    elif b.Length = 1 then
                        let w = widthOf o g.Vertices[compVerts[b[0]]].Label
                        w, w, h
                    else
                        let v0 = g.Vertices[compVerts[b[0]]]
                        let headerW = widthOf o v0.GroupLabel
                        let innerW =
                            max
                                (max o.MinWidth (headerW - 2. * o.GroupPadding))
                                (b |> Array.map (fun v -> widthOf o g.Vertices[compVerts[v]].MemberLabel) |> Array.max)
                        let gw = innerW + 2. * o.GroupPadding
                        let gh = o.GroupHeader + float b.Length * h + float (b.Length - 1) * o.GroupItemGap + o.GroupPadding
                        innerW, gw, gh)
                |> Array.ofSeq)

        let columnWidth =
            Array.init layers (fun l -> blockMetrics[l] |> Array.fold (fun acc (_, gw, _) -> max acc gw) o.MinWidth)

        let columnHeight =
            Array.init layers (fun l ->
                let bm = blockMetrics[l]
                (bm |> Array.sumBy (fun (_, _, gh) -> gh)) + float (max 0 (bm.Length - 1)) * o.NodeGap)

        let tallest = Array.max columnHeight
        let mutable x = 0.

        for l in 0 .. layers - 1 do
            colSpan[l] <- (x, x + columnWidth[l])
            let mutable y = (tallest - columnHeight[l]) / 2.
            let mutable order = 0

            for bi in 0 .. blocks[l].Count - 1 do
                let b = blocks[l][bi]
                let innerW, gw, gh = blockMetrics[l][bi]

                if b.Length = 1 && b[0] >= m then
                    dummySpan[b[0] - m] <- (x, x + columnWidth[l], y + corridorSpan / 2.)
                elif b.Length = 1 then
                    let v = b[0]
                    let gv = compVerts[v]
                    let bx = x + (columnWidth[l] - gw) / 2.

                    boxes[v] <-
                        { Id = g.Vertices[gv].Id
                          X = bx
                          Y = y
                          Width = gw
                          Height = h
                          Layer = l
                          Order = order }

                    order <- order + 1
                else
                    let v0 = g.Vertices[compVerts[b[0]]]
                    let bx = x + (columnWidth[l] - gw) / 2.

                    groups.Add
                        { Key = $"c{compIdx}:{l}:{v0.Group}"
                          Kind = v0.Kind
                          Label = v0.GroupLabel
                          X = bx
                          Y = y
                          Width = gw
                          Height = gh
                          Layer = l
                          Members = b |> Array.map (fun v -> g.Vertices[compVerts[v]].Id) }

                    for j in 0 .. b.Length - 1 do
                        let v = b[j]
                        let gv = compVerts[v]

                        boxes[v] <-
                            { Id = g.Vertices[gv].Id
                              X = bx + o.GroupPadding
                              Y = y + o.GroupHeader + float j * (h + o.GroupItemGap)
                              Width = innerW
                              Height = h
                              Layer = l
                              Order = order }

                        order <- order + 1

                y <- y + gh + o.NodeGap

            x <- x + columnWidth[l] + o.LayerGap
    | Flow.TopToBottom ->
        let blockMetrics =
            Array.init layers (fun l ->
                blocks[l]
                |> Seq.map (fun b ->
                    if b.Length = 1 && b[0] >= m then
                        corridorSpan, corridorSpan, 0.
                    elif b.Length = 1 then
                        let w = widthOf o g.Vertices[compVerts[b[0]]].Label
                        w, w, h
                    else
                        let v0 = g.Vertices[compVerts[b[0]]]
                        let headerW = widthOf o v0.GroupLabel
                        let itemsW =
                            (b |> Array.sumBy (fun v -> widthOf o g.Vertices[compVerts[v]].MemberLabel))
                            + float (b.Length - 1) * o.GroupItemGap
                        let gw = max headerW (itemsW + 2. * o.GroupPadding)
                        let gh = o.GroupHeader + h + o.GroupPadding
                        itemsW, gw, gh)
                |> Array.ofSeq)

        let rowWidth =
            Array.init layers (fun l ->
                let bm = blockMetrics[l]
                (bm |> Array.sumBy (fun (_, gw, _) -> gw)) + float (max 0 (bm.Length - 1)) * o.NodeGap)

        let rowHasGroup = Array.init layers (fun l -> blocks[l] |> Seq.exists (fun b -> b.Length >= 2))
        let widest = Array.max rowWidth
        let mutable y = 0.

        for l in 0 .. layers - 1 do
            let mutable x = (widest - rowWidth[l]) / 2.
            let hasGroup = rowHasGroup[l]
            let boxY = if hasGroup then y + o.GroupHeader else y
            let rowH = if hasGroup then o.GroupHeader + h + o.GroupPadding else h
            colSpan[l] <- (y, y + rowH)
            let mutable order = 0

            for bi in 0 .. blocks[l].Count - 1 do
                let b = blocks[l][bi]
                let itemsW, gw, gh = blockMetrics[l][bi]

                if b.Length = 1 && b[0] >= m then
                    dummySpan[b[0] - m] <- (y, y + rowH, x + corridorSpan / 2.)
                elif b.Length = 1 then
                    let v = b[0]
                    let gv = compVerts[v]

                    boxes[v] <-
                        { Id = g.Vertices[gv].Id
                          X = x
                          Y = boxY
                          Width = gw
                          Height = h
                          Layer = l
                          Order = order }

                    order <- order + 1
                else
                    let v0 = g.Vertices[compVerts[b[0]]]

                    groups.Add
                        { Key = $"c{compIdx}:{l}:{v0.Group}"
                          Kind = v0.Kind
                          Label = v0.GroupLabel
                          X = x
                          Y = y
                          Width = gw
                          Height = gh
                          Layer = l
                          Members = b |> Array.map (fun v -> g.Vertices[compVerts[v]].Id) }

                    let mutable mx = x + (gw - itemsW) / 2.

                    for j in 0 .. b.Length - 1 do
                        let v = b[j]
                        let gv = compVerts[v]
                        let mw = widthOf o g.Vertices[gv].MemberLabel

                        boxes[v] <-
                            { Id = g.Vertices[gv].Id
                              X = mx
                              Y = boxY
                              Width = mw
                              Height = h
                              Layer = l
                              Order = order }

                        mx <- mx + mw + o.GroupItemGap
                        order <- order + 1

                x <- x + gw + o.NodeGap

            y <- y + rowH + o.LayerGap

    // 5. Stagger connection ports along box sides so fan-in and fan-out arrowheads do not collide
    let outPortOffset = Array.zeroCreate<float> compEdges.Length
    let inPortOffset = Array.zeroCreate<float> compEdges.Length
    let outFwd = Array.init m (fun _ -> ResizeArray<int * float>())
    let inFwd = Array.init m (fun _ -> ResizeArray<int * float>())
    let outBack = Array.init m (fun _ -> ResizeArray<int * float>())
    let inBack = Array.init m (fun _ -> ResizeArray<int * float>())

    for ei in 0 .. compEdges.Length - 1 do
        let _, a, b, _ = compEdges[ei]
        let s = boxes[a]
        let t = boxes[b]
        let forward = t.Layer > s.Layer && not (isBack a b)
        let wps = edgeWaypoints[ei]

        if forward then
            let firstCross =
                if wps.Length > 0 then
                    let _, _, c = dummySpan[wps[0] - m]
                    c
                elif o.Flow = Flow.LeftToRight then
                    t.Y + h / 2.
                else
                    t.X + t.Width / 2.

            let lastCross =
                if wps.Length > 0 then
                    let _, _, c = dummySpan[wps[wps.Length - 1] - m]
                    c
                elif o.Flow = Flow.LeftToRight then
                    s.Y + h / 2.
                else
                    s.X + s.Width / 2.

            outFwd[a].Add(ei, firstCross)
            inFwd[b].Add(ei, lastCross)
        else
            let crossA = if o.Flow = Flow.LeftToRight then t.X + t.Width / 2. else t.Y + h / 2.
            let crossB = if o.Flow = Flow.LeftToRight then s.X + s.Width / 2. else s.Y + h / 2.
            outBack[a].Add(ei, crossA)
            inBack[b].Add(ei, crossB)

    for v in 0 .. m - 1 do
        let sideSpan = if o.Flow = Flow.LeftToRight then h else boxes[v].Width

        if outFwd[v].Count > 1 then
            let sorted = outFwd[v] |> Seq.sortBy (fun (ei, c) -> Math.Round(c, 3), ei) |> Array.ofSeq
            let offs = spreadOffsets sideSpan sorted.Length
            sorted |> Array.iteri (fun j (ei, _) -> outPortOffset[ei] <- offs[j])

        if inFwd[v].Count > 1 then
            let sorted = inFwd[v] |> Seq.sortBy (fun (ei, c) -> Math.Round(c, 3), ei) |> Array.ofSeq
            let offs = spreadOffsets sideSpan sorted.Length
            sorted |> Array.iteri (fun j (ei, _) -> inPortOffset[ei] <- offs[j])

        let backSpan = if o.Flow = Flow.LeftToRight then boxes[v].Width else h

        if outBack[v].Count > 1 then
            let sorted = outBack[v] |> Seq.sortBy (fun (ei, c) -> Math.Round(c, 3), ei) |> Array.ofSeq
            let offs = spreadOffsets backSpan sorted.Length
            sorted |> Array.iteri (fun j (ei, _) -> outPortOffset[ei] <- offs[j])

        if inBack[v].Count > 1 then
            let sorted = inBack[v] |> Seq.sortBy (fun (ei, c) -> Math.Round(c, 3), ei) |> Array.ofSeq
            let offs = spreadOffsets backSpan sorted.Length
            sorted |> Array.iteri (fun j (ei, _) -> inPortOffset[ei] <- offs[j])

    // 6. Routes: forward edges follow pass-through corridors; back-edges clear all spanned column obstacles
    let mutable maxRouteRight = 0.
    let mutable maxRouteBottom = 0.
    let mutable backChannel = 0

    let routes =
        compEdges
        |> Array.mapi (fun ei (globalEi, a, b, e) ->
            let s = boxes[a]
            let t = boxes[b]
            let forward = t.Layer > s.Layer && not (isBack a b)
            let wps = edgeWaypoints[ei]
            let outOff = outPortOffset[ei]
            let inOff = inPortOffset[ei]

            let render, ex, ey =
                match o.Flow, forward with
                | Flow.LeftToRight, true ->
                    let sx, sy = s.X + s.Width, s.Y + h / 2. + outOff
                    let ex, ey = t.X, t.Y + h / 2. + inOff

                    if wps.Length = 0 then
                        let dx = max 24. ((ex - sx) / 2.)
                        let segs = [| ((sx + dx, sy), (ex - dx, ey), (ex, ey)) |]
                        (fun ox oy -> formatCubics ox oy (sx, sy) segs), ex, ey
                    else
                        let pts = ResizeArray<float * float>(2 + wps.Length * 2)
                        pts.Add(sx, sy)

                        for d in wps do
                            let cLeft, cRight, wy = dummySpan[d - m]
                            pts.Add(cLeft, wy)
                            pts.Add(cRight, wy)

                        pts.Add(ex, ey)
                        let arr = pts.ToArray()
                        (fun ox oy -> splineLR ox oy arr), ex, ey
                | Flow.LeftToRight, false ->
                    let lo, hi = min s.Layer t.Layer, max s.Layer t.Layer
                    let mutable obstacleBottom = max (s.Y + h) (t.Y + h)

                    for bBox in boxes do
                        if bBox.Layer >= lo && bBox.Layer <= hi then
                            obstacleBottom <- max obstacleBottom (bBox.Y + bBox.Height)

                    for grp in groups do
                        if grp.Layer >= lo && grp.Layer <= hi then
                            obstacleBottom <- max obstacleBottom (grp.Y + grp.Height)

                    let hasBelowS = boxes |> Array.exists (fun x -> x.Layer = s.Layer && x.Y > s.Y)
                    let hasBelowT = boxes |> Array.exists (fun x -> x.Layer = t.Layer && x.Y > t.Y)
                    let lane = float backChannel * 14.
                    backChannel <- backChannel + 1
                    let apexY = obstacleBottom + 20. + lane
                    maxRouteBottom <- max maxRouteBottom (apexY + 6.)

                    if not hasBelowS && not hasBelowT then
                        let sx, sy = s.X + s.Width / 2. + outOff, s.Y + h
                        let ex, ey = t.X + t.Width / 2. + inOff, t.Y + h
                        let cy = (apexY - 0.125 * (sy + ey)) / 0.75
                        let segs = [| ((sx, cy), (ex, cy), (ex, ey)) |]
                        (fun ox oy -> formatCubics ox oy (sx, sy) segs), ex, ey
                    else
                        // Detour via the inter-column gaps so no box below s or t in their columns is crossed
                        let sRight = snd colSpan[s.Layer] + 14. + lane * 0.4
                        let tLeft = max 0. (fst colSpan[t.Layer] - 14. - lane * 0.4)
                        let sx, sy = s.X + s.Width, s.Y + h - 5.
                        let ex, ey = t.X, t.Y + h - 5.
                        maxRouteRight <- max maxRouteRight (sRight + 6.)
                        let midX = (sRight + tLeft) / 2.
                        let segs =
                            [| ((sRight, sy), (sRight, apexY), (midX, apexY))
                               ((tLeft, apexY), (tLeft, ey), (ex, ey)) |]
                        (fun ox oy -> formatCubics ox oy (sx, sy) segs), ex, ey
                | Flow.TopToBottom, true ->
                    let sx, sy = s.X + s.Width / 2. + outOff, s.Y + h
                    let ex, ey = t.X + t.Width / 2. + inOff, t.Y

                    if wps.Length = 0 then
                        let dy = max 20. ((ey - sy) / 2.)
                        let segs = [| ((sx, sy + dy), (ex, ey - dy), (ex, ey)) |]
                        (fun ox oy -> formatCubics ox oy (sx, sy) segs), ex, ey
                    else
                        let pts = ResizeArray<float * float>(2 + wps.Length * 2)
                        pts.Add(sx, sy)

                        for d in wps do
                            let rTop, rBottom, wx = dummySpan[d - m]
                            pts.Add(wx, rTop)
                            pts.Add(wx, rBottom)

                        pts.Add(ex, ey)
                        let arr = pts.ToArray()
                        (fun ox oy -> splineTB ox oy arr), ex, ey
                | Flow.TopToBottom, false ->
                    let lo, hi = min s.Layer t.Layer, max s.Layer t.Layer
                    let mutable obstacleRight = max (s.X + s.Width) (t.X + t.Width)

                    for bBox in boxes do
                        if bBox.Layer >= lo && bBox.Layer <= hi then
                            obstacleRight <- max obstacleRight (bBox.X + bBox.Width)

                    for grp in groups do
                        if grp.Layer >= lo && grp.Layer <= hi then
                            obstacleRight <- max obstacleRight (grp.X + grp.Width)

                    let hasRightS = boxes |> Array.exists (fun x -> x.Layer = s.Layer && x.X > s.X)
                    let hasRightT = boxes |> Array.exists (fun x -> x.Layer = t.Layer && x.X > t.X)
                    let lane = float backChannel * 14.
                    backChannel <- backChannel + 1
                    let apexX = obstacleRight + 20. + lane
                    maxRouteRight <- max maxRouteRight (apexX + 6.)

                    if not hasRightS && not hasRightT then
                        let sx, sy = s.X + s.Width, s.Y + h / 2. + outOff
                        let ex, ey = t.X + t.Width, t.Y + h / 2. + inOff
                        let cx = (apexX - 0.125 * (sx + ex)) / 0.75
                        let segs = [| ((cx, sy), (cx, ey), (ex, ey)) |]
                        (fun ox oy -> formatCubics ox oy (sx, sy) segs), ex, ey
                    else
                        let sBottom = snd colSpan[s.Layer] + 14. + lane * 0.4
                        let tTop = max 0. (fst colSpan[t.Layer] - 14. - lane * 0.4)
                        let sx, sy = s.X + s.Width - 6., s.Y + h
                        let ex, ey = t.X + t.Width - 6., t.Y
                        maxRouteBottom <- max maxRouteBottom (sBottom + 6.)
                        let midY = (sBottom + tTop) / 2.
                        let segs =
                            [| ((sx, sBottom), (apexX, sBottom), (apexX, midY))
                               ((apexX, tTop), (ex, tTop), (ex, ey)) |]
                        (fun ox oy -> formatCubics ox oy (sx, sy) segs), ex, ey

            globalEi,
            { Edge = e
              Back = not forward
              EndX = ex
              EndY = ey
              Render = render })

    let groups = groups.ToArray()
    let boxRight = boxes |> Array.map (fun b -> b.X + b.Width) |> Array.max
    let boxBottom = boxes |> Array.map (fun b -> b.Y + b.Height) |> Array.max
    let right = max maxRouteRight (if groups.Length = 0 then boxRight else max boxRight (groups |> Array.map (fun g -> g.X + g.Width) |> Array.max))
    let bottom = max maxRouteBottom (if groups.Length = 0 then boxBottom else max boxBottom (groups |> Array.map (fun g -> g.Y + g.Height) |> Array.max))

    { Boxes = Array.init m (fun v -> compVerts[v], boxes[v])
      Groups = groups
      Routes = routes
      Width = right
      Height = bottom
      Layers = layers }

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

    // Partition into weakly connected components (linking members of shared 2+ groups into the same component)
    let adj = Array.init n (fun _ -> ResizeArray<int>())

    for a, b, _ in edges do
        adj[a].Add b
        adj[b].Add a

    let byGroup = Dictionary<string, int>()

    for i in 0 .. n - 1 do
        let grp = g.Vertices[i].Group

        if grp <> "" then
            match byGroup.TryGetValue grp with
            | true, prev ->
                adj[prev].Add i
                adj[i].Add prev
            | _ -> byGroup[grp] <- i

    let compOf = Array.create n -1
    let rawComps = ResizeArray<int[]>()

    for root in 0 .. n - 1 do
        if compOf[root] < 0 then
            let cid = rawComps.Count
            let q = Queue<int>()
            let vs = ResizeArray<int>()
            compOf[root] <- cid
            q.Enqueue root

            while q.Count > 0 do
                let u = q.Dequeue()
                vs.Add u

                for w in adj[u] do
                    if compOf[w] < 0 then
                        compOf[w] <- cid
                        q.Enqueue w

            let arr = vs.ToArray()
            Array.sortInPlace arr
            rawComps.Add arr

    let compEdgesBuckets = Array.init rawComps.Count (fun _ -> ResizeArray<int * int * int * Edge>())
    let localIndex = Array.zeroCreate<int> n

    for cid in 0 .. rawComps.Count - 1 do
        rawComps[cid] |> Array.iteri (fun li gv -> localIndex[gv] <- li)

    edges
    |> Array.iteri (fun ei (a, b, e) ->
        let cid = compOf[a]
        compEdgesBuckets[cid].Add(ei, localIndex[a], localIndex[b], e))

    let sourceKey (gv: int) =
        let at = g.Vertices[gv].At
        let f = if isNull at.file then "" else at.file.ToLowerInvariant()
        f, at.line, at.column, gv

    let orderedCids =
        [| 0 .. rawComps.Count - 1 |]
        |> Array.sortBy (fun cid -> rawComps[cid] |> Array.map sourceKey |> Array.min)

    let subs =
        orderedCids
        |> Array.mapi (fun orderIdx cid ->
            buildComponent o g orderIdx rawComps[cid] (compEdgesBuckets[cid].ToArray()))

    // Stack component bands in reading order; wrap into balanced columns/rows when many components would form a tall/wide strip
    let boxes = Array.zeroCreate<Box> n
    let allGroups = ResizeArray<GroupBox>()
    let routes = Array.zeroCreate<Route> edges.Length
    let maxLayers = subs |> Array.map _.Layers |> Array.max
    let layerOrderOffset = Array.zeroCreate<int> maxLayers
    let subPlacements = Array.zeroCreate<float * float> subs.Length
    let mutable totalWidth = 0.
    let mutable totalHeight = 0.

    match o.Flow with
    | Flow.LeftToRight ->
        let singleH = (subs |> Array.sumBy _.Height) + float (max 0 (subs.Length - 1)) * o.ComponentGap
        let maxW = subs |> Array.map _.Width |> Array.max
        let maxH = subs |> Array.map _.Height |> Array.max

        if subs.Length >= 6 && singleH > max 1100. (maxW * 1.8) then
            let colGap = o.ComponentGap * 1.6
            let area = subs |> Array.sumBy (fun s -> (s.Width + colGap) * (s.Height + o.ComponentGap))
            let targetH = max maxH (Math.Sqrt(area / 0.95))
            let mutable cx = 0.
            let mutable cy = 0.
            let mutable cw = 0.

            for i in 0 .. subs.Length - 1 do
                let sub = subs[i]

                if cy > 0. && cy + sub.Height > targetH then
                    cx <- cx + cw + colGap
                    cy <- 0.
                    cw <- 0.

                subPlacements[i] <- (cx, cy)
                cw <- max cw sub.Width
                totalWidth <- max totalWidth (cx + sub.Width)
                totalHeight <- max totalHeight (cy + sub.Height)
                cy <- cy + sub.Height + o.ComponentGap
        else
            let mutable cy = 0.

            for i in 0 .. subs.Length - 1 do
                let sub = subs[i]
                subPlacements[i] <- (0., cy)
                totalWidth <- max totalWidth sub.Width
                totalHeight <- cy + sub.Height
                cy <- totalHeight + o.ComponentGap
    | Flow.TopToBottom ->
        let singleW = (subs |> Array.sumBy _.Width) + float (max 0 (subs.Length - 1)) * o.ComponentGap
        let maxW = subs |> Array.map _.Width |> Array.max
        let maxH = subs |> Array.map _.Height |> Array.max

        if subs.Length >= 6 && singleW > max 1200. (maxH * 2.0) then
            let rowGap = o.ComponentGap * 1.6
            let area = subs |> Array.sumBy (fun s -> (s.Width + o.ComponentGap) * (s.Height + rowGap))
            let targetW = max maxW (Math.Sqrt(area * 1.35))
            let mutable rx = 0.
            let mutable ry = 0.
            let mutable rh = 0.

            for i in 0 .. subs.Length - 1 do
                let sub = subs[i]

                if rx > 0. && rx + sub.Width > targetW then
                    ry <- ry + rh + rowGap
                    rx <- 0.
                    rh <- 0.

                subPlacements[i] <- (rx, ry)
                rh <- max rh sub.Height
                totalWidth <- max totalWidth (rx + sub.Width)
                totalHeight <- max totalHeight (ry + sub.Height)
                rx <- rx + sub.Width + o.ComponentGap
        else
            let mutable rx = 0.

            for i in 0 .. subs.Length - 1 do
                let sub = subs[i]
                subPlacements[i] <- (rx, 0.)
                totalWidth <- rx + sub.Width
                totalHeight <- max totalHeight sub.Height
                rx <- totalWidth + o.ComponentGap

    for idx in 0 .. subs.Length - 1 do
        let sub = subs[idx]
        let dx, dy = subPlacements[idx]
        let layerCounts = Array.zeroCreate<int> sub.Layers

        for gv, b in sub.Boxes do
            layerCounts[b.Layer] <- layerCounts[b.Layer] + 1

            boxes[gv] <-
                { b with
                    X = b.X + dx
                    Y = b.Y + dy
                    Order = b.Order + layerOrderOffset[b.Layer] }

        for l in 0 .. sub.Layers - 1 do
            layerOrderOffset[l] <- layerOrderOffset[l] + layerCounts[l]

        for grp in sub.Groups do
            allGroups.Add
                { grp with
                    X = grp.X + dx
                    Y = grp.Y + dy }

        for ei, r in sub.Routes do
            routes[ei] <-
                { From = r.Edge.From
                  To = r.Edge.To
                  Kind = r.Edge.Kind
                  Back = r.Back
                  Path = r.Render dx dy
                  EndX = r.EndX + dx
                  EndY = r.EndY + dy }

    let byId = Dictionary<string, Box>()

    for b in boxes do
        byId[b.Id] <- b

    { Boxes = boxes
      Groups = allGroups.ToArray()
      ById = byId
      Routes = routes
      Width = totalWidth + 8.
      Height = totalHeight + 8.
      Layers = maxLayers }

/// The layered drawing of `g`; empty for a graph with no vertex
let layered (o: Options) (g: Graph) : Layout =
    if g.Vertices.Length = 0 then empty else build o g
