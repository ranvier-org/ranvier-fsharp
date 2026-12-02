module Ranvier.VSCode.Core.Tests.Tests

open Expecto
open Ranvier.VSCode
open Ranvier.VSCode.Graph
open Ranvier.VSCode.Core.Tests.Wire

module P = Rfs.GraphProtocol

let private ids (g: Graph) = g.Vertices |> Array.map _.Id |> List.ofArray
let private edgeList (g: Graph) = g.Edges |> Array.map (fun e -> e.From, e.To, e.Kind) |> List.ofArray

let graphTests =
    testList
        "Graph"
        [ test "decodes nodes, writes and fields, with their edges" {
              let g = ofWire Shown.all basic
              Expect.equal (ids g) [ count.id; doubled.id; log.id; write1.id; model.id ] "nodes, then writes, then fields"
              Expect.equal [ for v in g.Vertices -> v.Kind ] [ VertexKind.Signal; VertexKind.Memo; VertexKind.Effect; VertexKind.Write; VertexKind.Field ] "their kinds"

              Expect.equal
                  (edgeList g)
                  [ count.id, doubled.id, EdgeKind.Reads
                    doubled.id, log.id, EdgeKind.MayRead
                    write1.id, count.id, EdgeKind.Writes
                    model.id, count.id, EdgeKind.Holds ]
                  "a must read, a may read, a write and a hold"

              Expect.equal g.ById[write1.id].Label "bump :10" "a write is labelled by its definition and line"
              Expect.equal g.ById[model.id].Label "Model.Count" "a field by its holder and name"
              Expect.equal g.Stamp 7 "the stamp"
          }

          test "nodes only leaves the writes and fields out" {
              let g = ofWire Shown.nodesOnly basic
              Expect.equal (ids g) [ count.id; doubled.id; log.id ] "the nodes"
              Expect.equal (g.Edges.Length) 2 "the two reads"
          }

          test "a write's writer runs it, and an edge to a node left out is dropped" {
              let missing = node "signal" "gone" 40
              let w = write 12 [ doubled; missing ] (Some log)
              let g = ofWire Shown.all (graph [ doubled; log ] [] [ w ] [] [])

              Expect.equal (edgeList g) [ w.id, doubled.id, EdgeKind.Writes; log.id, w.id, EdgeKind.Runs ] "the kept ends only"
          }

          test "a violated hazard marks its write; a proven one does not" {
              let w2 = write 11 [ count ] None
              let g = ofWire Shown.all (graph [ count ] [] [ write1; w2 ] [] [ hazard write1 "violated"; hazard w2 "proven" ])
              Expect.isTrue g.ById[write1.id].Hazard "violated"
              Expect.isFalse g.ById[w2.id].Hazard "proven"
              Expect.equal (violated g |> Array.map _.write |> List.ofArray) [ write1.id ] "one violated check"
          }

          test "missing arrays and an unknown kind decode to nothing" {
              let bare: P.Graph =
                  {| basic with
                      nodes = Array.append basic.nodes [| node "gizmo" "odd" 50 |]
                      reads = null
                      writes = null
                      fields = null
                      hazards = null |}

              let g = ofWire Shown.all bare
              Expect.equal (ids g) [ count.id; doubled.id; log.id ] "the known nodes"
              Expect.isEmpty g.Edges "no edges"
          }

          test "a duplicated node is decoded once" {
              let g = ofWire Shown.nodesOnly (graph [ count; count ] [] [] [] [])
              Expect.equal (ids g) [ count.id ] "once"
          }

          test "the neighbourhood follows the direction and the depth" {
              let g = ofWire Shown.all basic
              let up = neighbourhood g Direction.Upstream -1 log.id |> Set.ofSeq
              Expect.equal up (set [ log.id; doubled.id; count.id; write1.id; model.id ]) "everything that leads to log"
              let down = neighbourhood g Direction.Downstream 1 count.id |> Set.ofSeq
              Expect.equal down (set [ count.id; doubled.id ]) "one step down from count"
              let both = neighbourhood g Direction.Both 1 doubled.id |> Set.ofSeq
              Expect.equal both (set [ doubled.id; count.id; log.id ]) "one step either way"
              Expect.isEmpty (neighbourhood g Direction.Both 2 "n:nope") "nothing for an unknown id"
          }

          test "the vertex at a position is the innermost one, else the first on the line" {
              let g = ofWire Shown.all basic
              Expect.equal (vertexAt g file 6 6 |> Option.map _.Id) (Some count.id) "inside count's range"
              Expect.equal (vertexAt g file 6 0 |> Option.map _.Id) (Some count.id) "before it on its line"
              Expect.equal (vertexAt g (file.ToUpperInvariant()) 7 5 |> Option.map _.Id) (Some doubled.id) "the file's case aside"
              Expect.isNone (vertexAt g file 8 0) "nothing on a line without a vertex"
          }

          test "filter keeps the kinds and the text asked for" {
              let g = ofWire Shown.all basic
              let kinds = set [ VertexKind.Signal; VertexKind.Memo ]
              Expect.equal (ids (filter g kinds "")) [ count.id; doubled.id ] "signals and memos"
              Expect.equal (edgeList (filter g kinds "")) [ count.id, doubled.id, EdgeKind.Reads ] "the read between them"
              Expect.equal (ids (filter g (set VertexKind.all) "DOUB")) [ doubled.id ] "by label, ignoring case"
              Expect.equal (ids (filter g (set VertexKind.all) "app.fs")) (ids g) "by file name"
          }

          test "around lists what leads to a vertex and what it leads to" {
              let g = ofWire Shown.all basic
              let up, down = around g count.id
              Expect.equal [ for k, v in up -> k, v.Id ] [ EdgeKind.Writes, write1.id; EdgeKind.Holds, model.id ] "written and held"
              Expect.equal [ for k, v in down -> k, v.Id ] [ EdgeKind.Reads, doubled.id ] "read by doubled"
          }

          test "around and degree read the index, which follows a filter and a restrict" {
              // Each vertex's neighbours, by a pass over every edge: what the index stands in for
              let scan (g: Graph) (id: string) =
                  [ for e in g.Edges do if e.To = id then yield e.Kind, e.From ],
                  [ for e in g.Edges do if e.From = id then yield e.Kind, e.To ]

              let viaIndex (g: Graph) (id: string) =
                  let up, down = around g id
                  [ for k, v in up -> k, v.Id ], [ for k, v in down -> k, v.Id ]

              let full = ofWire Shown.all basic
              let filtered = filter full (set [ VertexKind.Signal; VertexKind.Memo; VertexKind.Write ]) ""
              let restricted = restrict full (System.Collections.Generic.HashSet [ count.id; doubled.id; model.id ])

              for g in [ full; filtered; restricted; empty ] do
                  for v in g.Vertices do
                      Expect.equal (viaIndex g v.Id) (scan g v.Id) $"{v.Label}'s neighbours"
                      let up, down = scan g v.Id
                      Expect.equal (degree g v.Id) (up.Length + down.Length) $"{v.Label}'s degree"

              Expect.equal (degree full count.id) 3 "count: written, held and read"
              Expect.equal (degree filtered count.id) 2 "without the field"
              Expect.equal (around restricted log.id) ([], []) "a vertex left out has none"
              Expect.equal (degree full "n:nope") 0 "nor has an unknown id"
          }

          test "inFile is in source order" {
              let g = ofWire Shown.all basic
              Expect.equal (inFile g file |> Array.map _.Id |> List.ofArray) [ model.id; count.id; doubled.id; log.id; write1.id ] "by line"
          }

          test "fileName takes either separator" {
              Expect.equal (fileName "C:\\src\\App.fs") "App.fs" "backslash"
              Expect.equal (fileName "/src/App.fs") "App.fs" "slash"
              Expect.equal (fileName "App.fs") "App.fs" "none"
          } ]

let private feedback () =
    // a -> m -> e, and e's write w writes a: a feedback cycle
    let a = node "signal" "a" 1
    let m = node "memo" "m" 2
    let e = node "effect" "e" 3
    let w = write 4 [ a ] (Some e)
    a, m, e, w, ofWire Shown.all (graph [ a; m; e ] [ read a m true; read m e true ] [ w ] [] [])

let layoutTests =
    testList
        "Layout"
        [ test "sources sit in the first layer and every edge but the cycle's points forward" {
              let a, m, e, w, g = feedback ()
              let l = Layout.layered Layout.Options.defaults g
              let layer id = l.ById[id].Layer
              Expect.equal (layer a.id) 0 "the signal is a source of the acyclic graph"
              Expect.isLessThan (layer a.id) (layer m.id) "a before m"
              Expect.isLessThan (layer m.id) (layer e.id) "m before e"
              Expect.isLessThan (layer e.id) (layer w.id) "e before the write it runs"
              let back = l.Routes |> Array.filter _.Back |> Array.map (fun r -> r.From, r.To) |> List.ofArray
              Expect.equal back [ w.id, a.id ] "only the feedback write points back"
              Expect.equal l.Layers 4 "four layers"
          }

          test "the same graph lays out the same" {
              let _, _, _, _, g = feedback ()
              let one = Layout.layered Layout.Options.defaults g
              let two = Layout.layered Layout.Options.defaults g
              Expect.equal one.Boxes two.Boxes "the boxes"
              Expect.equal one.Routes two.Routes "the routes"
          }

          test "no two boxes overlap, in either flow" {
              let many =
                  [ for i in 0..30 -> node (if i % 3 = 0 then "signal" elif i % 3 = 1 then "memo" else "effect") $"n{i}" (i + 1) ]

              let reads =
                  [ for i in 0..29 do
                        if i % 3 <> 2 then
                            yield read many[i] many[i + 1] true
                            if i + 4 <= 30 then yield read many[i] many[i + 4] false ]

              let g = ofWire Shown.all (graph many reads [] [] [])

              for flow in [ Layout.Flow.LeftToRight; Layout.Flow.TopToBottom ] do
                  let l = Layout.layered { Layout.Options.defaults with Flow = flow } g

                  for b in l.Boxes do
                      for c in l.Boxes do
                          if b.Id < c.Id then
                              let apart =
                                  b.X + b.Width <= c.X || c.X + c.Width <= b.X || b.Y + b.Height <= c.Y || c.Y + c.Height <= b.Y

                              Expect.isTrue apart $"%s{b.Id} and %s{c.Id} do not overlap (%A{flow})"

                  Expect.isGreaterThanOrEqual l.Width (l.Boxes |> Array.map (fun b -> b.X + b.Width) |> Array.max) "the width holds every box"
                  Expect.isGreaterThanOrEqual l.Height (l.Boxes |> Array.map (fun b -> b.Y + b.Height) |> Array.max) "the height too"
          }

          test "a forward route runs from the source's far side to the target's near side" {
              let a = node "signal" "a" 1
              let m = node "memo" "m" 2
              let g = ofWire Shown.all (graph [ a; m ] [ read a m true ] [] [] [])
              let l = Layout.layered Layout.Options.defaults g
              let route = l.Routes[0]
              let s = l.ById[a.id]
              let t = l.ById[m.id]
              Expect.stringStarts route.Path $"M{s.X + s.Width},{s.Y + 15.}" "from the right side's middle"
              Expect.equal (route.EndX, route.EndY) (t.X, t.Y + 15.) "to the left side's middle"
          }

          test "an empty graph has an empty layout" {
              let l = Layout.layered Layout.Options.defaults Graph.empty
              Expect.isEmpty l.Boxes "no boxes"
              Expect.equal l.Layers 0 "no layers"
          }

          test "a label is cut to its box" {
              let o = Layout.Options.defaults
              Expect.equal (Layout.widthOf o "ab") o.MinWidth "a short label takes the minimum"
              Expect.equal (Layout.widthOf o (String.replicate 100 "x")) o.MaxWidth "a long one the maximum"
              let cut = Layout.fitLabel o (String.replicate 100 "x") o.MaxWidth
              Expect.stringEnds cut "…" "with an ellipsis"
              Expect.isLessThanOrEqual (Layout.widthOf o cut) o.MaxWidth "that fits"
              Expect.equal (Layout.fitLabel o "count" (Layout.widthOf o "count")) "count" "a label that fits is kept"
          }

          test "writes of one definition or source-line block stay contiguous in source order without interleaving" {
              let width = node "signal" "width" 17
              let height = node "signal" "height" 18
              let area = node "effect" "area" 19

              let r1 = writeIn "resize" 22 [ width ] None
              let r2 = writeIn "resize" 23 [ height ] None
              let b1 = writeIn "resizeBatched" 28 [ width ] None
              let b2 = writeIn "resizeBatched" 29 [ height ] None
              // Reversed target order (writes height on 34, then width on 35) still keeps line 34 before line 35
              let c1 = writeIn "swap" 34 [ height ] None
              let c2 = writeIn "swap" 35 [ width ] None
              // Unnamed consecutive source-line writes group together too
              let u1 = writeIn null 40 [ width ] None
              let u2 = writeIn null 41 [ height ] None

              let g =
                  ofWire
                      Shown.all
                      (graph
                          [ width; height; area ]
                          [ read width area true; read height area true ]
                          [ r1; r2; b1; b2; c1; c2; u1; u2 ]
                          []
                          [])

              for flow in [ Layout.Flow.LeftToRight; Layout.Flow.TopToBottom ] do
                  let l = Layout.layered { Layout.Options.defaults with Flow = flow } g
                  Expect.equal l.Groups.Length 4 $"four write groups (%A{flow})"

                  for a, b, what in [ r1, r2, "resize"; b1, b2, "resizeBatched"; c1, c2, "swap"; u1, u2, "unnamed lines" ] do
                      Expect.equal (l.ById[b.id].Order - l.ById[a.id].Order) 1 $"{what} stays contiguous in source order (%A{flow})"

                  for i in 0 .. l.Groups.Length - 1 do
                      for j in i + 1 .. l.Groups.Length - 1 do
                          let ga = l.Groups[i]
                          let gb = l.Groups[j]
                          let apart =
                              ga.X + ga.Width <= gb.X || gb.X + gb.Width <= ga.X || ga.Y + ga.Height <= gb.Y || gb.Y + gb.Height <= ga.Y
                          Expect.isTrue apart $"groups %s{ga.Label} and %s{gb.Label} do not overlap (%A{flow})"

              let mermaid = Export.mermaid false g
              Expect.stringContains mermaid "subgraph g0[\"resize\"]" "mermaid clusters resize"
              Expect.stringContains mermaid "subgraph g1[\"resizeBatched\"]" "mermaid clusters resizeBatched"
              let dot = Export.dot false g
              Expect.stringContains dot "subgraph cluster_0 {\n    label=\"resize\";" "dot clusters resize"
          }

          test "long edges, feedback loops and fan-in ports avoid boxes and port collisions" {
              // Cart + feedback + fan-in: discount skips Layer 2 (subtotal) to reach total in Layer 3; ticker loops back
              let ticks = node "signal" "ticks" 2
              let tickerEff = node "effect" "tickerEff" 3
              let wTicker = writeIn "ticker" 4 [ ticks ] (Some tickerEff)
              let lines = node "signal" "lines" 10
              let discount = node "signal" "discount" 11
              let subtotal = node "memo" "subtotal" 13
              let total = node "memo" "total" 16
              let w1 = writeIn "add" 20 [ lines ] None
              let w2 = writeIn "coupon" 25 [ discount ] None
              let w3 = writeIn "coupon" 26 [ lines ] None

              let g =
                  ofWire
                      Shown.all
                      (graph
                          [ ticks; tickerEff; lines; discount; subtotal; total ]
                          [ read ticks tickerEff true
                            read lines subtotal true
                            read subtotal total true
                            read discount total true ]
                          [ wTicker; w1; w2; w3 ]
                          []
                          [])

              let parseSegs (d: string) =
                  let nums =
                      d.Replace("M", "").Replace("C", " ").Split([| ' '; ',' |], System.StringSplitOptions.RemoveEmptyEntries)
                      |> Array.map float
                  [| let mutable sx, sy = nums[0], nums[1]
                     let mutable idx = 2
                     while idx + 5 < nums.Length do
                         let ex, ey = nums[idx + 4], nums[idx + 5]
                         yield (sx, sy), (nums[idx], nums[idx + 1]), (nums[idx + 2], nums[idx + 3]), (ex, ey)
                         sx <- ex
                         sy <- ey
                         idx <- idx + 6 |]

              let bezier ((x0, y0), (x1, y1), (x2, y2), (x3, y3)) t =
                  let u = 1. - t
                  u * u * u * x0 + 3. * u * u * t * x1 + 3. * u * t * t * x2 + t * t * t * x3,
                  u * u * u * y0 + 3. * u * u * t * y1 + 3. * u * t * t * y2 + t * t * t * y3

              for flow in [ Layout.Flow.LeftToRight; Layout.Flow.TopToBottom ] do
                  let l = Layout.layered { Layout.Options.defaults with Flow = flow } g

                  for r in l.Routes do
                      let segs = parseSegs r.Path
                      for b in l.Boxes do
                          if b.Id <> r.From && b.Id <> r.To then
                              for seg in segs do
                                  for step in 1 .. 39 do
                                      let x, y = bezier seg (float step / 40.)
                                      let inside = x > b.X + 0.5 && x < b.X + b.Width - 0.5 && y > b.Y + 0.5 && y < b.Y + b.Height - 0.5
                                      Expect.isFalse inside $"route %s{r.From}->%s{r.To} avoids box %s{b.Id} (%A{flow})"

                  let intoLines = l.Routes |> Array.filter (fun r -> r.To = lines.id)
                  Expect.equal intoLines.Length 2 "two writes target lines"
                  Expect.notEqual (intoLines[0].EndX, intoLines[0].EndY) (intoLines[1].EndX, intoLines[1].EndY) $"fan-in ports stagger (%A{flow})"
          }

          test "many disconnected components wrap into balanced shelves without overlapping" {
              // 12 independent components (each 4 tall in layer 0 -> ~170px high, single stack > 2000px)
              let mutable nodes = []
              let mutable reads = []
              let mutable writes = []

              for c in 0 .. 11 do
                  let baseLine = c * 10 + 1
                  let sigNode = node "signal" $"sig{c}" baseLine
                  let effNode = node "effect" $"eff{c}" (baseLine + 1)
                  let w1 = writeIn $"act{c}" (baseLine + 2) [ sigNode ] None
                  let w2 = writeIn $"act{c}" (baseLine + 3) [ sigNode ] None
                  let w3 = writeIn $"reset{c}" (baseLine + 5) [ sigNode ] None
                  nodes <- nodes @ [ sigNode; effNode ]
                  reads <- reads @ [ read sigNode effNode true ]
                  writes <- writes @ [ w1; w2; w3 ]

              let g = ofWire Shown.all (graph nodes reads writes [] [])

              for flow in [ Layout.Flow.LeftToRight; Layout.Flow.TopToBottom ] do
                  let l = Layout.layered { Layout.Options.defaults with Flow = flow } g

                  if flow = Layout.Flow.LeftToRight then
                      let distinctCols = l.Boxes |> Array.filter (fun b -> b.Layer = 0) |> Array.map _.X |> Array.distinct
                      Expect.isGreaterThan distinctCols.Length 1 "wrapped into multiple component columns"

                  for i in 0 .. l.Boxes.Length - 1 do
                      for j in i + 1 .. l.Boxes.Length - 1 do
                          let a = l.Boxes[i]
                          let b = l.Boxes[j]
                          let apart =
                              a.X + a.Width <= b.X || b.X + b.Width <= a.X || a.Y + a.Height <= b.Y || b.Y + b.Height <= a.Y
                          Expect.isTrue apart $"boxes %s{a.Id} and %s{b.Id} do not overlap (%A{flow})"
          } ]

let exportTests =
    testList
        "Export"
        [ test "mermaid draws each kind's shape and each edge's arrow" {
              let g = ofWire Shown.all basic

              let expected =
                  String.concat
                      "\n"
                      [ "flowchart LR"
                        "  v0([\"count\"]):::signal"
                        "  v1[\"doubled\"]:::memo"
                        "  v2{{\"log\"}}:::effect"
                        "  v3{\"bump :10\"}:::write"
                        "  v4[\\\"Model.Count\"/]:::field"
                        "  v0 --> v1"
                        "  v1 -.-> v2"
                        "  v3 ==> v0"
                        "  v4 -. holds .-> v0"
                        "  classDef signal fill:#4b8bbe,stroke:#4b8bbe,color:#ffffff"
                        "  classDef memo fill:#8a6fd1,stroke:#8a6fd1,color:#ffffff"
                        "  classDef effect fill:#d98c3f,stroke:#d98c3f,color:#ffffff"
                        "  classDef write fill:#c9a227,stroke:#c9a227,color:#ffffff"
                        "  classDef field fill:#8d7b68,stroke:#8d7b68,color:#ffffff"
                        "" ]

              Expect.equal (Export.mermaid false g) expected "the flowchart"
          }

          test "mermaid escapes quotes and marks hazards" {
              let n = node "signal" "say \"hi\"" 1
              let w = write 2 [ n ] None
              let g = ofWire Shown.all (graph [ n ] [] [ w ] [] [ hazard w "violated" ])
              let text = Export.mermaid true g
              Expect.stringStarts text "flowchart TD\n" "top down"
              Expect.stringContains text "v0([\"say #quot;hi#quot;\"])" "the quotes are escaped"
              Expect.stringContains text "  class v1 hazard\n" "the write is marked"
          }

          test "dot gives each vertex a shape, a colour and its line" {
              let g = ofWire Shown.nodesOnly basic

              let expected =
                  String.concat
                      ""
                      [ "digraph ranvier {\n"
                        "  rankdir=LR;\n"
                        "  node [style=filled fontcolor=white fontname=\"sans-serif\" fontsize=10];\n"
                        "  v0 [label=\"count\" shape=ellipse fillcolor=\"#4b8bbe\" tooltip=\"App.fs:6\"];\n"
                        "  v1 [label=\"doubled\" shape=box fillcolor=\"#8a6fd1\" tooltip=\"App.fs:7\"];\n"
                        "  v2 [label=\"log\" shape=hexagon fillcolor=\"#d98c3f\" tooltip=\"App.fs:9\"];\n"
                        "  v0 -> v1;\n"
                        "  v1 -> v2 [style=dashed];\n"
                        "}\n" ]

              Expect.equal (Export.dot false g) expected "the digraph"
          }

          test "the summary counts kinds, reads and hazards" {
              Expect.equal (Export.summary (ofWire Shown.all basic)) "1 signal · 1 memo · 1 effect · 1 write · 1 field · 2 reads" "every kind"
              Expect.equal (Export.summary Graph.empty) "no reactive nodes" "an empty graph"
          } ]

[<Tests>]
let all = testList "Ranvier.VSCode.Core" [ graphTests; layoutTests; exportTests; PreviewTests.previewTests ]
