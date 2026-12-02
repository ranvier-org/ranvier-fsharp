/// The graph view: a Ranvier.View component. Signals hold what the host posted and what the person chose; memos derive
/// the decoded graph, what is shown, its layout and the rows drawn, so a change recomputes only what reads it.
module Ranvier.VSCode.Webview.App

open System
open System.Collections.Generic
open Fable.Core
open Fable.Core.JsInterop
open global.Ranvier
open Ranvier.View
open Ranvier.View.Dsl
open Ranvier.VSCode
open Ranvier.VSCode.Graph
open Ranvier.VSCode.Messages

module P = Rfs.GraphProtocol

/// The pan and zoom: the drawing is moved by X, Y and scaled by K
type ViewBox = { X: float; Y: float; K: float }

type Drag =
    { StartX: float
      StartY: float
      Origin: ViewBox
      mutable Moved: bool }

/// The signals: what the host posted and what the person chose
type Shared =
    { Wire: Signal<P.Graph option>
      /// When the graph drawn was saved (Messages.ToView.saved), 0 for the server's answer
      Saved: Signal<float>
      Options: Signal<ViewOptions>
      Selected: Signal<string>
      Search: Signal<string>
      Hidden: Signal<Set<VertexKind>>
      /// The vertex the view is focused on, or null for the whole graph
      Focus: Signal<string>
      Depth: Signal<int>
      ShowAll: Signal<bool>
      ViewBox: Signal<ViewBox>
      /// A move the view animates: a fit or a jump to a vertex, not a drag or a wheel turn
      Smooth: Signal<bool>
      Details: Signal<Map<string, P.Details>>
      Busy: Signal<bool>
      Error: Signal<string>
      Canvas: NodeRef<Ranvier.Dom.HTMLDivElement>
      SearchBox: NodeRef<Ranvier.Dom.HTMLInputElement>
      mutable Drag: Drag option
      mutable FitNext: bool }

type NodeRow =
    { Box: Layout.Box
      Vertex: Vertex
      Label: string
      Neighbours: HashSet<string>
      S: Shared }

type GroupRow =
    { Group: Layout.GroupBox
      Label: string
      Members: HashSet<string>
      Neighbours: HashSet<string>
      Hazard: bool
      S: Shared }

type EdgeRow =
    { Key: string
      Route: Layout.Route
      S: Shared }

type LinkRow =
    { Key: string
      Edge: string
      Vertex: Vertex
      S: Shared }

type NoteRow =
    { Text: string
      /// "showAll", "unfocus" or null: the button the note offers
      Action: string
      S: Shared }

type HazardRow =
    { Hazard: P.Hazard
      /// What a click selects: the write, else (writes not drawn) its first drawn target; null opens the source
      Target: string
      S: Shared }

type KindRow =
    { Kind: VertexKind
      Count: int
      S: Shared }

type DetailRow = { Key: string; Text: string; Muted: bool }

/// The selected vertex, as the side panel shows it
type Info =
    { Vertex: Vertex
      Siblings: LinkRow[]
      Up: LinkRow[]
      Down: LinkRow[]
      Lines: DetailRow[] }

type App =
    { S: Shared
      Decoded: Memo<Graph>
      Shown: Memo<Graph * NoteRow[]>
      Drawn: Memo<Layout.Layout>
      Groups: Memo<GroupRow[]>
      Nodes: Memo<NodeRow[]>
      Edges: Memo<EdgeRow[]>
      Info: Memo<Info option>
      Hazards: Memo<HazardRow[]>
      Kinds: Memo<KindRow[]> }

let private defaultOptions: ViewOptions =
    {| flow = "LR"
       iterations = 4
       showWrites = true
       showFields = false
       renderLimit = 600
       animate = true |}

let private layoutOptions (o: ViewOptions) : Layout.Options =
    { Layout.Options.defaults with
        Flow = (if o.flow = "TB" then Layout.Flow.TopToBottom else Layout.Flow.LeftToRight)
        Iterations = o.iterations }

let private num (x: float) = string (Math.Round(x, 1))

let private kindOfVertex (v: Vertex) =
    match v.Kind with
    | VertexKind.Write -> "write"
    | VertexKind.Field -> "field"
    | _ -> "node"

// The view's moves

let private canvasSize (s: Shared) : float * float =
    match s.Canvas.Current with
    | Some el -> float el.clientWidth, float el.clientHeight
    | None -> 800., 600.

let private moveTo (s: Shared) (smooth: bool) (box: ViewBox) =
    s.Smooth.Value <- smooth && s.Options.Value.animate
    s.ViewBox.Value <- box

/// Scales and centres the whole drawing in the canvas
let fit (s: Shared) (layout: Layout.Layout) =
    if layout.Boxes.Length > 0 then
        let w, h = canvasSize s
        let k = min 1.4 (min ((w - 32.) / max 1. layout.Width) ((h - 32.) / max 1. layout.Height)) |> max 0.08
        moveTo s true { X = (w - layout.Width * k) / 2.; Y = (h - layout.Height * k) / 2.; K = k }

/// Brings a vertex to the middle of the canvas, keeping the zoom (at least 0.8)
let centre (s: Shared) (layout: Layout.Layout) (id: string) =
    match layout.ById.TryGetValue id with
    | true, b ->
        let w, h = canvasSize s
        let k = max 0.8 s.ViewBox.Value.K
        moveTo s true { X = w / 2. - (b.X + b.Width / 2.) * k; Y = h / 2. - (b.Y + b.Height / 2.) * k; K = k }
    | _ -> ()

let private zoomAt (s: Shared) (factor: float) (px: float) (py: float) =
    let v = s.ViewBox.Value
    let k = v.K * factor |> max 0.08 |> min 4.
    let ratio = k / v.K
    moveTo s false { X = px - (px - v.X) * ratio; Y = py - (py - v.Y) * ratio; K = k }

// What is shown

/// The graph after the kind and text filters, the focus, and the render limit, with the notes that say what was left out
let private shown (s: Shared) (decoded: Graph) : Graph * NoteRow[] =
    let wire = s.Wire.Value
    let notes = ResizeArray<NoteRow>()
    let note text action = notes.Add { Text = text; Action = action; S = s }

    match s.Saved.Value with
    | saved when saved > 0. ->
        let at: string = emitJsExpr saved "new Date($0).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })"
        // With an error (no server, the analysis off) the error says why no answer comes
        if isNull s.Error.Value then
            note $"Saved at {at}: waiting for the analysis…" null
        else
            note $"Saved at {at}." null
    | _ -> ()
    let visible = VertexKind.all |> List.filter (fun k -> not (s.Hidden.Value.Contains k)) |> Set.ofList
    let filtered = Graph.filter decoded visible s.Search.Value

    let focused =
        match s.Focus.Value with
        | null -> filtered
        | id when filtered.ById.ContainsKey id ->
            let depth = s.Depth.Value
            note $"Focused on {filtered.ById[id].Label}, {depth} step{(if depth = 1 then String.Empty else string 's')} out." "unfocus"
            restrict filtered (neighbourhood filtered Direction.Both depth id)
        | _ -> filtered

    let limit = s.Options.Value.renderLimit

    let limited =
        if focused.Vertices.Length > limit && not s.ShowAll.Value && isNull s.Focus.Value then
            let start =
                match violated focused |> Array.tryFind (fun h -> focused.ById.ContainsKey h.write) with
                | Some h -> h.write
                | None ->
                    focused.Vertices
                    |> Array.maxBy (fun v -> degree focused v.Id)
                    |> _.Id

            let near = restrict focused (neighbourhood focused Direction.Both 2 start)
            note $"{focused.Vertices.Length} vertices are past the render limit (ranvier.graph.renderLimit): showing those near {focused.ById[start].Label}." "showAll"
            near
        else
            focused

    match wire with
    | Some w when w.truncated ->
        note $"The server left out {w.totalNodes - w.nodes.Length} of {w.totalNodes} nodes (ranvier.graph.maxNodes)." null
    | _ -> ()

    if not decoded.Complete then
        note "Part of the code cannot be analysed, so some edges may be missing: a vertex marked ? may wake or be woken by more." null

    if decoded.Vertices.Length > 0 && limited.Vertices.Length = 0 then
        note "Nothing matches the filters." null

    limited, notes.ToArray()

let create (_: Setup) (): App =
    let saved = Host.saved ()

    let s =
        { Wire = createSignal None
          Saved = createSignal 0.
          Options = createSignal defaultOptions
          Selected = createSignal (saved |> Option.map _.selected |> Option.defaultValue null)
          Search = createSignal (saved |> Option.bind (fun x -> Option.ofObj x.search) |> Option.defaultValue "")
          Hidden =
            createSignal (
                match saved with
                | Some x when not (isNull x.hidden) -> x.hidden |> Array.choose VertexKind.ofName |> Set.ofArray
                | _ -> Set.empty
            )
          Focus = createSignal null
          Depth = createSignal 2
          ShowAll = createSignal false
          ViewBox = createSignal { X = 16.; Y = 16.; K = 1. }
          Smooth = createSignal false
          Details = createSignal Map.empty
          Busy = createSignal false
          Error = createSignal null
          Canvas = NodeRef.create ()
          SearchBox = NodeRef.create ()
          Drag = None
          FitNext = true }

    let decoded =
        createMemo (fun _ ->
            match s.Wire.Value with
            | Some w ->
                let o = s.Options.Value
                ofWire { Writes = o.showWrites; Fields = o.showFields } w
            | None -> Graph.empty)

    let shownMemo = createMemo (fun _ -> shown s decoded.Value)
    let drawn = createMemo (fun _ -> Layout.layered (layoutOptions s.Options.Value) (fst shownMemo.Value))

    let nodes =
        createMemo (fun _ ->
            let g = fst shownMemo.Value
            let layout = drawn.Value
            let o = layoutOptions s.Options.Value
            let near = Dictionary<string, HashSet<string>>()
            let inGroup = HashSet<string>()

            for grp in layout.Groups do
                for id in grp.Members do
                    inGroup.Add id |> ignore

            let add a b =
                match near.TryGetValue a with
                | true, set -> set.Add b |> ignore
                | _ -> near[a] <- HashSet [ b ]

            for e in g.Edges do
                add e.From e.To
                add e.To e.From

            [| for b in layout.Boxes ->
                   let v = g.ById[b.Id]
                   let rawLabel = if inGroup.Contains v.Id then v.MemberLabel else v.Label

                   { Box = b
                     Vertex = v
                     Label = Layout.fitLabel o rawLabel b.Width
                     Neighbours =
                       match near.TryGetValue v.Id with
                       | true, set -> set
                       | _ -> HashSet()
                     S = s } |])

    let groups =
        createMemo (fun _ ->
            let g = fst shownMemo.Value
            let layout = drawn.Value
            let o = layoutOptions s.Options.Value
            let near = Dictionary<string, HashSet<string>>()

            let add a b =
                match near.TryGetValue a with
                | true, set -> set.Add b |> ignore
                | _ -> near[a] <- HashSet [ b ]

            for e in g.Edges do
                add e.From e.To
                add e.To e.From

            [| for grp in layout.Groups ->
                   let memberSet = HashSet<string>(grp.Members)
                   let groupNear = HashSet<string>()
                   let mutable hazard = false

                   for id in grp.Members do
                       match g.ById.TryGetValue id with
                       | true, v when v.Hazard -> hazard <- true
                       | _ -> ()

                       match near.TryGetValue id with
                       | true, ns ->
                           for n in ns do
                               groupNear.Add n |> ignore
                       | _ -> ()

                   { Group = grp
                     Label = Layout.fitLabel o grp.Label grp.Width
                     Members = memberSet
                     Neighbours = groupNear
                     Hazard = hazard
                     S = s } |])

    let edges =
        createMemo (fun _ ->
            [| for r in drawn.Value.Routes ->
                   { Key = r.From + "\u0000" + r.To + "\u0000" + edgeKindName r.Kind
                     Route = r
                     S = s } |])

    let info =
        createMemo (fun _ ->
            let g = decoded.Value

            match s.Selected.Value with
            | null -> None
            | id ->
                match g.ById.TryGetValue id with
                | true, v ->
                    let up, down = around g id

                    let links (upstream: bool) (edges: (EdgeKind * Vertex) list) =
                        [| for i, (kind, n) in List.indexed edges ->
                               { Key = string i + n.Id
                                 Edge = edgeName upstream kind
                                 Vertex = n
                                 S = s } |]

                    let lines =
                        match s.Details.Value.TryFind id with
                        | Some d when not (isNull (box d)) ->
                            [| for i, l in Array.indexed (if isNull d.lines then [||] else d.lines) -> { Key = $"l{i}"; Text = l; Muted = false }
                               for i, w in Array.indexed (if isNull d.why then [||] else d.why) -> { Key = $"w{i}"; Text = "? " + w; Muted = true } |]
                        | Some _ -> [| { Key = "none"; Text = "The server has nothing more on it."; Muted = true } |]
                        | None -> [| { Key = "loading"; Text = "Asking the server…"; Muted = true } |]

                    let siblings =
                        if v.Group = "" then
                            [||]
                        else
                            g.Vertices
                            |> Array.filter (fun sVertex -> sVertex.Group = v.Group && sVertex.Id <> v.Id)
                            |> Array.sortBy (fun sVertex -> sVertex.At.line, sVertex.At.column)
                            |> Array.mapi (fun i sVertex ->
                                { Key = $"sib{i}{sVertex.Id}"
                                  Edge = $":{sVertex.At.line}"
                                  Vertex = sVertex
                                  S = s })

                    Some
                        { Vertex = v
                          Siblings = siblings
                          Up = links true up
                          Down = links false down
                          Lines = lines }
                | _ -> None)

    let hazards =
        createMemo (fun _ ->
            let g = decoded.Value

            let writes =
                match s.Wire.Value with
                | Some w when not (isNull w.writes) -> w.writes
                | _ -> [||]

            [| for h in violated g ->
                   let target =
                       if g.ById.ContainsKey h.write then
                           h.write
                       else
                           writes
                           |> Array.tryFind (fun w -> w.id = h.write)
                           |> Option.bind (fun w -> (if isNull w.targets then [||] else w.targets) |> Array.tryFind g.ById.ContainsKey)
                           |> Option.toObj

                   { Hazard = h; Target = target; S = s } |])

    let kinds =
        createMemo (fun _ ->
            let counts = counts decoded.Value |> dict

            [| for k in VertexKind.all do
                   match counts.TryGetValue k with
                   | true, n -> yield { Kind = k; Count = n; S = s }
                   | _ -> () |])

    // The details of the selected vertex are asked for once per stamp: a rebuilt graph may say something new of it
    let asked = HashSet<string>()
    let askedStamp = ref -1

    createEffect (fun () ->
        match s.Selected.Value with
        | null -> ()
        | id ->
            let g = decoded.Value

            if g.Stamp <> askedStamp.Value then
                asked.Clear()
                askedStamp.Value <- g.Stamp

            match g.ById.TryGetValue id with
            | true, v ->
                if asked.Add id then
                    Host.requestDetails id (kindOfVertex v) v.At
            | _ -> ())
    |> ignore

    // Kept across a reload of the webview
    createEffect (fun () ->
        Host.save
            {| selected = s.Selected.Value
               search = s.Search.Value
               hidden = s.Hidden.Value |> Set.toArray |> Array.map VertexKind.name |})
    |> ignore

    // A new graph is fitted to the canvas once it is laid out
    createEffect (fun () ->
        let layout = drawn.Value

        if s.FitNext && layout.Boxes.Length > 0 then
            s.FitNext <- false

            match s.Selected.Value with
            | null -> fit s layout
            | id when layout.ById.ContainsKey id -> centre s layout id
            | _ -> fit s layout)
    |> ignore

    let app =
        { S = s
          Decoded = decoded
          Shown = shownMemo
          Drawn = drawn
          Groups = groups
          Nodes = nodes
          Edges = edges
          Info = info
          Hazards = hazards
          Kinds = kinds }

    // The host's messages arrive outside the graph's own callbacks, so each runs with the setup's graph active
    let ambient = Graph.TryCurrent

    Host.listen (fun message ->
        use _ =
            match ambient with
            | ValueSome graph -> graph.Activate()
            | ValueNone -> { new IDisposable with member _.Dispose() = () }

        match message.tag with
        | "graph" when not (isNull (box message.graph)) ->
            let previous = s.Wire.Value
            let before = decoded.Value

            batch (fun () ->
                // A new view (another file, scope or project) is fitted and drawn from its defaults; a refresh of the
                // same view keeps where it is
                if message.fit || previous.IsNone then
                    s.FitNext <- true
                    s.ShowAll.Value <- false
                    s.Focus.Value <- null

                // Details are of a stamp's graph
                match previous with
                | Some p when p.stamp = message.graph.stamp -> ()
                | _ -> s.Details.Value <- Map.empty

                s.Error.Value <- null
                s.Wire.Value <- Some message.graph
                // A message without it is the server's answer
                s.Saved.Value <- emitJsExpr message "($0.saved || 0)"

                if not (isNull (box message.options)) then
                    s.Options.Value <- message.options)

            // An id holds its vertex's range, so an edit above a selected vertex changes its id: the selection and the
            // focus follow it, by kind, label and file, to the nearest line; else they clear
            let after = decoded.Value

            let follow (id: string) : string =
                if isNull id || after.ById.ContainsKey id then
                    id
                else
                    match before.ById.TryGetValue id with
                    | true, old ->
                        after.Vertices
                        |> Array.indexed
                        |> Array.filter (fun (_, v) -> v.Kind = old.Kind && v.Label = old.Label && sameFile v.At.file old.At.file)
                        |> Array.sortBy (fun (i, v) -> abs (v.At.line - old.At.line), i)
                        |> Array.tryHead
                        |> Option.map (fun (_, v) -> v.Id)
                        |> Option.toObj
                    | _ -> null

            batch (fun () ->
                if not (isNull message.select) then
                    s.Selected.Value <- message.select
                    s.FitNext <- true
                else
                    s.Selected.Value <- follow s.Selected.Value

                s.Focus.Value <- follow s.Focus.Value)
        | "select" when not (isNull message.select) ->
            s.Selected.Value <- message.select

            if not (drawn.Value.ById.ContainsKey message.select) then
                // Out of the drawing (filtered or past the limit): focus on it
                batch (fun () ->
                    s.Hidden.Value <- Set.empty
                    s.Search.Value <- ""
                    s.Focus.Value <- message.select)

            centre s drawn.Value message.select
        | "details" when not (isNull message.id) ->
            s.Details.Value <- s.Details.Value.Add(message.id, message.details)
        | "busy" -> s.Busy.Value <- message.busy
        | "error" -> s.Error.Value <- message.message
        | _ -> ())

    app

// The drawing

let private nodeClass (row: NodeRow) =
    let selected = row.S.Selected.Value
    let kind = VertexKind.name row.Vertex.Kind

    String.concat
        " "
        [ "node"
          "kind-" + kind
          if row.Vertex.Id = selected then "selected"
          elif not (isNull selected) && row.Neighbours.Contains selected then "near"
          elif not (isNull selected) then "far"
          if row.Vertex.Hazard then "hazard"
          if row.Vertex.Unknown then "unknown" ]

let private edgeClass (row: EdgeRow) =
    let selected = row.S.Selected.Value

    String.concat
        " "
        [ "edge"
          "edge-" + (edgeKindName row.Route.Kind).Replace(" ", "-")
          if row.Route.Back then "back"
          if not (isNull selected) then
              if row.Route.From = selected || row.Route.To = selected then "near" else "far" ]

let private radius (kind: VertexKind) =
    match kind with
    | VertexKind.Signal
    | VertexKind.Editable -> "15"
    | VertexKind.Write -> "3"
    | VertexKind.Effect -> "0"
    | _ -> "6"

let private nodeTitle (row: NodeRow) =
    let v = row.Vertex
    let flags = if v.Flags.IsEmpty then "" else "\n" + String.concat " · " v.Flags
    $"{VertexKind.noun v.Kind} {v.Label}\n{fileName v.At.file}:{v.At.line}{flags}\nClick to select, double-click to open."

let private nodeView: TemplateView<unit -> NodeRow> =
    g (
        g.className (fun (row: unit -> NodeRow) -> nodeClass (row ())),
        g.attribute ("transform", fun (row: unit -> NodeRow) -> let b = (row ()).Box in Some $"translate({num b.X},{num b.Y})"),
        g.data ("id", fun (row: unit -> NodeRow) -> Some (row ()).Vertex.Id),
        g.onClick (fun (row: unit -> NodeRow) _ ->
            let r = row ()
            r.S.Selected.Value <- r.Vertex.Id),
        g.onDblclick (fun (row: unit -> NodeRow) _ -> Host.reveal (row ()).Vertex.At)
    ) {
        rect (
            rect.attribute ("width", fun (row: unit -> NodeRow) -> Some(num (row ()).Box.Width)),
            rect.attribute ("height", fun (row: unit -> NodeRow) -> Some(num (row ()).Box.Height)),
            rect.attribute ("rx", fun (row: unit -> NodeRow) -> Some(radius (row ()).Vertex.Kind))
        ) {
            ()
        }

        text' (
            text'.attribute ("x", fun (row: unit -> NodeRow) -> Some(num ((row ()).Box.Width / 2.))),
            text'.attribute ("y", fun (row: unit -> NodeRow) -> Some(num ((row ()).Box.Height / 2. + 4.))),
            text'.attribute ("text-anchor", "middle")
        ) {
            fun (row: unit -> NodeRow) -> (row ()).Label
        }

        title' () { fun (row: unit -> NodeRow) -> nodeTitle (row ()) }
    }

let private groupClass (row: GroupRow) =
    let selected = row.S.Selected.Value
    let kind = VertexKind.name row.Group.Kind

    String.concat
        " "
        [ "group"
          "kind-" + kind
          if not (isNull selected) then
              if row.Members.Contains selected then "active"
              elif row.Neighbours.Contains selected then "near"
              else "far"
          if row.Hazard then "hazard" ]

let private groupView: TemplateView<unit -> GroupRow> =
    g (
        g.className (fun (row: unit -> GroupRow) -> groupClass (row ())),
        g.attribute ("transform", fun (row: unit -> GroupRow) -> let b = (row ()).Group in Some $"translate({num b.X},{num b.Y})"),
        g.data ("group", fun (row: unit -> GroupRow) -> Some (row ()).Group.Label)
    ) {
        rect (
            rect.attribute ("width", fun (row: unit -> GroupRow) -> Some(num (row ()).Group.Width)),
            rect.attribute ("height", fun (row: unit -> GroupRow) -> Some(num (row ()).Group.Height)),
            rect.attribute ("rx", "6")
        ) {
            ()
        }

        text' (
            text'.attribute ("x", "8"),
            text'.attribute ("y", "13")
        ) {
            fun (row: unit -> GroupRow) -> (row ()).Label
        }
    }

let private edgeMarker (r: Layout.Route) =
    if r.Back then "url(#arrow-back)"
    elif r.Kind = EdgeKind.Writes then "url(#arrow-write)"
    else "url(#arrow)"

let private edgeView: TemplateView<unit -> EdgeRow> =
    path (
        path.className (fun (row: unit -> EdgeRow) -> edgeClass (row ())),
        path.attribute ("d", fun (row: unit -> EdgeRow) -> Some (row ()).Route.Path),
        path.attribute ("marker-end", fun (row: unit -> EdgeRow) -> Some(edgeMarker (row ()).Route))
    ) {
        ()
    }

let private canvas: TemplateView<App> =
    div (
        div.className "canvas",
        div.ref (fun (a: App) -> a.S.Canvas),
        div.onWheel (fun (a: App) e ->
            e.preventDefault ()

            match a.S.Canvas.Current with
            | Some el ->
                let rect = el.getBoundingClientRect ()
                zoomAt a.S (Math.Exp(-e.deltaY * 0.0015)) (e.clientX - rect.left) (e.clientY - rect.top)
            | None -> ()),
        div.onPointerdown (fun (a: App) e ->
            let onNode: obj = e.target?closest (".node")

            if isNull onNode && e.button = 0s then
                a.S.Drag <-
                    Some
                        { StartX = e.clientX
                          StartY = e.clientY
                          Origin = a.S.ViewBox.Value
                          Moved = false }

                match a.S.Canvas.Current with
                | Some el -> el.setPointerCapture e.pointerId
                | None -> ()),
        div.onPointermove (fun (a: App) e ->
            match a.S.Drag with
            | Some d ->
                let dx = e.clientX - d.StartX
                let dy = e.clientY - d.StartY

                if abs dx + abs dy > 3. then
                    d.Moved <- true

                if d.Moved then
                    moveTo a.S false { d.Origin with X = d.Origin.X + dx; Y = d.Origin.Y + dy }
            | None -> ()),
        div.onPointerup (fun (a: App) _ ->
            match a.S.Drag with
            | Some d ->
                a.S.Drag <- None

                // A click on the background, not a drag, clears the selection
                if not d.Moved then
                    a.S.Selected.Value <- null
            | None -> ())
    ) {
        svg (svg.className "graph", svg.attribute ("width", "100%"), svg.attribute ("height", "100%")) {
            defs () {
                marker (
                    marker.id "arrow",
                    marker.attribute ("viewBox", "0 0 10 10"),
                    marker.attribute ("refX", "9"),
                    marker.attribute ("refY", "5"),
                    marker.attribute ("markerWidth", "7"),
                    marker.attribute ("markerHeight", "7"),
                    marker.attribute ("orient", "auto-start-reverse")
                ) {
                    path (path.attribute ("d", "M 0 0 L 10 5 L 0 10 z"), path.className "arrow") { () }
                }

                marker (
                    marker.id "arrow-write",
                    marker.attribute ("viewBox", "0 0 10 10"),
                    marker.attribute ("refX", "9"),
                    marker.attribute ("refY", "5"),
                    marker.attribute ("markerWidth", "7"),
                    marker.attribute ("markerHeight", "7"),
                    marker.attribute ("orient", "auto-start-reverse")
                ) {
                    path (path.attribute ("d", "M 0 0 L 10 5 L 0 10 z"), path.className "arrow arrow-write") { () }
                }

                marker (
                    marker.id "arrow-back",
                    marker.attribute ("viewBox", "0 0 10 10"),
                    marker.attribute ("refX", "9"),
                    marker.attribute ("refY", "5"),
                    marker.attribute ("markerWidth", "7"),
                    marker.attribute ("markerHeight", "7"),
                    marker.attribute ("orient", "auto-start-reverse")
                ) {
                    path (path.attribute ("d", "M 0 0 L 10 5 L 0 10 z"), path.className "arrow arrow-back") { () }
                }
            }

            g (
                g.className "world",
                g.style (fun (a: App) ->
                    let v = a.S.ViewBox.Value
                    let transition = if a.S.Smooth.Value then "transition: transform 240ms ease-out;" else ""
                    $"transform: translate({num v.X}px, {num v.Y}px) scale({v.K}); transform-origin: 0 0; {transition}")
            ) {
                g (g.className "groups") { forEach (fun (r: GroupRow) -> r.Group.Key) (fun (a: App) -> a.Groups.Value) groupView }
                g (g.className "edges") { forEach (fun (r: EdgeRow) -> r.Key) (fun (a: App) -> a.Edges.Value) edgeView }
                g (g.className "nodes") { forEach (fun (r: NodeRow) -> r.Vertex.Id) (fun (a: App) -> a.Nodes.Value) nodeView }
            }
        }
    }

// The toolbar

let private scopeButton (scope: string) (label: string) : TemplateView<App> =
    button (
        button.``type`` "button",
        button.className (fun (a: App) ->
            let current = a.S.Wire.Value |> Option.map _.scope |> Option.defaultValue "file"
            if current = scope then "seg active" else "seg"),
        button.title $"The graph of the {label.ToLowerInvariant()}",
        button.onClick (fun (_: App) _ -> Host.post {| fromView "scope" with scope = scope |})
    ) {
        label
    }

let private kindView: TemplateView<unit -> KindRow> =
    button (
        button.``type`` "button",
        button.className (fun (row: unit -> KindRow) ->
            let r = row ()
            "chip kind-" + VertexKind.name r.Kind + (if r.S.Hidden.Value.Contains r.Kind then " off" else "")),
        button.title (fun (row: unit -> KindRow) -> $"Show or hide the {VertexKind.plural (row ()).Kind}"),
        button.onClick (fun (row: unit -> KindRow) _ ->
            let r = row ()
            let hidden = r.S.Hidden.Value
            r.S.Hidden.Value <- (if hidden.Contains r.Kind then hidden.Remove r.Kind else hidden.Add r.Kind))
    ) {
        span (span.className "swatch") { () }
        fun (row: unit -> KindRow) -> $"{VertexKind.plural (row ()).Kind} {(row ()).Count}"
    }

let private toolbar: TemplateView<App> =
    div (div.className "toolbar") {
        div (div.className "segments") {
            scopeButton "file" "File"
            scopeButton "project" "Project"
            scopeButton "workspace" "Workspace"
        }

        input (
            input.className "search",
            input.``type`` "search",
            input.props.placeholder "Filter by name, kind or file",
            input.ariaLabel "Filter the vertices",
            input.ref (fun (a: App) -> a.S.SearchBox),
            input.props.value (fun (a: App) -> a.S.Search.Value),
            input.onInput (fun (a: App) e -> a.S.Search.Value <- (unbox<Ranvier.Dom.HTMLInputElement> e.currentTarget).value)
        )

        div (div.className "kinds") { forEach (fun (r: KindRow) -> VertexKind.name r.Kind) (fun (a: App) -> a.Kinds.Value) kindView }

        div (div.className "actions") {
            button (button.``type`` "button", button.title "Fit the graph to the view (F)", button.onClick (fun (a: App) _ -> fit a.S a.Drawn.Value)) { "Fit" }
            button (button.``type`` "button", button.title "Ask the server again", button.onClick (fun (_: App) _ -> Host.post (fromView "refresh"))) { "Refresh" }
            button (button.``type`` "button", button.title "Export as Mermaid", button.onClick (fun (_: App) _ -> Host.post {| fromView "export" with format = "mermaid" |})) { "Mermaid" }
            button (button.``type`` "button", button.title "Export as Graphviz DOT", button.onClick (fun (_: App) _ -> Host.post {| fromView "export" with format = "dot" |})) { "DOT" }
            button (button.``type`` "button", button.title "Export the server's answer as JSON", button.onClick (fun (_: App) _ -> Host.post {| fromView "export" with format = "json" |})) { "JSON" }
        }
    }

let private noteView: TemplateView<unit -> NoteRow> =
    div (div.className "note") {
        span () { fun (row: unit -> NoteRow) -> (row ()).Text }

        button (
            button.``type`` "button",
            button.className (fun (row: unit -> NoteRow) -> if isNull (row ()).Action then "link hidden" else "link"),
            button.onClick (fun (row: unit -> NoteRow) _ ->
                let r = row ()

                match r.Action with
                | "showAll" -> r.S.ShowAll.Value <- true
                | "unfocus" -> r.S.Focus.Value <- null
                | _ -> ())
        ) {
            fun (row: unit -> NoteRow) ->
                match (row ()).Action with
                | "showAll" -> "Draw everything"
                | "unfocus" -> "Show everything"
                | _ -> ""
        }
    }

// The side panel

let private linkView: TemplateView<unit -> LinkRow> =
    li () {
        span (span.className "edge-name") { fun (row: unit -> LinkRow) -> (row ()).Edge }

        button (
            button.``type`` "button",
            button.className (fun (row: unit -> LinkRow) -> "link kind-" + VertexKind.name (row ()).Vertex.Kind),
            button.onClick (fun (row: unit -> LinkRow) _ ->
                let r = row ()
                r.S.Selected.Value <- r.Vertex.Id)
        ) {
            fun (row: unit -> LinkRow) ->
                let v = (row ()).Vertex
                $"{VertexKind.noun v.Kind} {v.Label}"
        }
    }

let private detailView: TemplateView<unit -> DetailRow> =
    p (p.className (fun (row: unit -> DetailRow) -> if (row ()).Muted then "line muted" else "line")) {
        fun (row: unit -> DetailRow) -> (row ()).Text
    }

let private hazardView: TemplateView<unit -> HazardRow> =
    li () {
        button (
            button.``type`` "button",
            button.className "link hazard",
            button.onClick (fun (row: unit -> HazardRow) _ ->
                let r = row ()
                if isNull r.Target then Host.reveal r.Hazard.at else r.S.Selected.Value <- r.Target)
        ) {
            fun (row: unit -> HazardRow) -> let h = (row ()).Hazard in $"{h.code} {fileName h.at.file}:{h.at.line}"
        }

        p (p.className "line") { fun (row: unit -> HazardRow) -> (row ()).Hazard.message }
    }

let private selectedPanel: TemplateView<App> =
    section (section.className "selected") {
        h2 () {
            fun (a: App) ->
                match a.Info.Value with
                | Some i -> $"{VertexKind.noun i.Vertex.Kind} {i.Vertex.Label}"
                | None -> ""
        }

        button (
            button.``type`` "button",
            button.className "link",
            button.onClick (fun (a: App) _ ->
                match a.Info.Value with
                | Some i -> Host.reveal i.Vertex.At
                | None -> ())
        ) {
            fun (a: App) ->
                match a.Info.Value with
                | Some i -> $"{fileName i.Vertex.At.file}:{i.Vertex.At.line}"
                | None -> ""
        }

        p (p.className "flags") {
            fun (a: App) ->
                match a.Info.Value with
                | Some i when not i.Vertex.Flags.IsEmpty -> String.concat " · " i.Vertex.Flags
                | _ -> ""
        }

        div (div.className "details") { forEach (fun (r: DetailRow) -> r.Key + r.Text) (fun (a: App) -> a.Info.Value |> Option.map _.Lines |> Option.defaultValue [||]) detailView }

        show
            (fun (a: App) -> a.Info.Value |> Option.exists (fun i -> i.Up.Length > 0))
            (div (div.className "edge-section") {
                h3 () { "From" }
                ul (ul.className "links") { forEach (fun (r: LinkRow) -> r.Key) (fun (a: App) -> a.Info.Value |> Option.map _.Up |> Option.defaultValue [||]) linkView }
            })

        show
            (fun (a: App) -> a.Info.Value |> Option.exists (fun i -> i.Down.Length > 0))
            (div (div.className "edge-section") {
                h3 () { "To" }
                ul (ul.className "links") { forEach (fun (r: LinkRow) -> r.Key) (fun (a: App) -> a.Info.Value |> Option.map _.Down |> Option.defaultValue [||]) linkView }
            })

        show
            (fun (a: App) -> a.Info.Value |> Option.exists (fun i -> i.Siblings.Length > 0))
            (div (div.className "edge-section siblings-section") {
                h3 () {
                    fun (a: App) ->
                        match a.Info.Value with
                        | Some i when i.Vertex.GroupLabel <> "" -> $"Also in {i.Vertex.GroupLabel}"
                        | _ -> "Same block"
                }

                ul (ul.className "links siblings") {
                    forEach (fun (r: LinkRow) -> r.Key) (fun (a: App) -> a.Info.Value |> Option.map _.Siblings |> Option.defaultValue [||]) linkView
                }
            })

        div (div.className "focus") {
            button (
                button.``type`` "button",
                button.onClick (fun (a: App) _ ->
                    batch (fun () ->
                        a.S.Focus.Value <- (if a.S.Focus.Value = a.S.Selected.Value then null else a.S.Selected.Value)
                        a.S.FitNext <- true))
            ) {
                fun (a: App) -> if not (isNull a.S.Focus.Value) && a.S.Focus.Value = a.S.Selected.Value then "Show everything" else "Focus on it"
            }

            button (button.``type`` "button", button.title "One step fewer", button.onClick (fun (a: App) _ -> a.S.Depth.Value <- max 1 (a.S.Depth.Value - 1))) { "−" }
            span (span.className "depth") { fun (a: App) -> $"{a.S.Depth.Value} steps" }
            button (button.``type`` "button", button.title "One step more", button.onClick (fun (a: App) _ -> a.S.Depth.Value <- min 12 (a.S.Depth.Value + 1))) { "+" }
        }
    }

let private overviewPanel: TemplateView<App> =
    section (section.className "overview") {
        h2 () {
            fun (a: App) ->
                match a.S.Wire.Value with
                | Some w -> $"Reactive graph · {w.scope}"
                | None -> "Reactive graph"
        }

        p (p.className "line") { fun (a: App) -> Export.summary a.Decoded.Value }
        h3 () { fun (a: App) -> if a.Hazards.Value.Length = 0 then "No violated hazard" else $"Hazards ({a.Hazards.Value.Length})" }
        ul (ul.className "links") { forEach (fun (r: HazardRow) -> r.Hazard.code + "\u0000" + r.Hazard.write + "\u0000" + r.Hazard.message) (fun (a: App) -> a.Hazards.Value) hazardView }

        p (p.className "line muted") {
            "Click a vertex to see what it reads and wakes; double-click to open it. Drag to pan, scroll to zoom, F to fit, Escape to clear."
        }
    }

let private side: TemplateView<App> =
    aside (aside.className "side") {
        showElse (fun (a: App) -> a.Info.Value.IsSome) selectedPanel overviewPanel
    }

let view: TemplateView<App> =
    div (
        div.className "app",
        div.props.tabIndex 0,
        div.onKeydown (fun (a: App) e ->
            let tag: string = e.target?tagName

            if tag <> "INPUT" then
                match e.key with
                | "f"
                | "F" -> fit a.S a.Drawn.Value
                | "Escape" ->
                    batch (fun () ->
                        a.S.Selected.Value <- null
                        a.S.Focus.Value <- null)
                | "Enter" ->
                    match a.Info.Value with
                    | Some i -> Host.reveal i.Vertex.At
                    | None -> ()
                | "/" ->
                    e.preventDefault ()

                    match a.S.SearchBox.Current with
                    | Some box -> box.focus ()
                    | None -> ()
                | "+"
                | "=" -> let w, h = canvasSize a.S in zoomAt a.S 1.2 (w / 2.) (h / 2.)
                | "-" -> let w, h = canvasSize a.S in zoomAt a.S (1. / 1.2) (w / 2.) (h / 2.)
                | _ -> ())
    ) {
        toolbar

        div (div.className (fun (a: App) -> if a.S.Busy.Value then "progress busy" else "progress")) { () }

        show (fun (a: App) -> not (isNull a.S.Error.Value)) (div (div.className "error") { fun (a: App) -> a.S.Error.Value })

        div (div.className "notes") { forEach (fun (r: NoteRow) -> r.Text) (fun (a: App) -> snd a.Shown.Value) noteView }

        div (div.className "main") {
            canvas
            side
        }
    }

let app = Component.template create view
