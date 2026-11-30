module Rfs.Agent.Tests.RanvierFormatTests

open System.IO
open Expecto
open Rfs.Agent

module P = Rfs.GraphProtocol

let private root = Path.Combine(Path.GetTempPath(), "rfs-format-ws")
let private file (name: string) = Path.Combine(root, name)

let private range (name: string) (line: int) (col: int) : P.Range =
    {| file = file name
       line = line
       column = col
       endLine = line
       endColumn = col + 4 |}

let private node (name: string) (line: int) (col: int) (kind: string) (label: string) : P.Node =
    let at = range name line col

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

let private read (source: P.Node) (reader: P.Node) (must: bool) : P.Read =
    {| source = source.id
       reader = reader.id
       must = must |}

let private write (name: string) (line: int) (col: int) (targets: P.Node list) : P.Write =
    let at = range name line col

    {| id = P.writeId at
       at = at
       project = "App"
       targets = targets |> List.map (fun n -> n.id) |> Array.ofList
       targetUnknown = false
       writer = null
       must = true
       contexts = [| "top level" |]
       mayRepeat = false
       mayRunUnseen = false
       posted = false
       readBefore = [||]
       definition = null
       value = "always differs"
       valueReads = [||]
       valueOpaque = false |}

let private hazard (w: P.Write) (code: string) (verdict: string) (message: string) (why: string) : P.Hazard =
    {| code = code
       message = message
       verdict = verdict
       why = why
       at = w.at
       write = w.id
       related = [||]
       project = "App" |}

let private graph (nodes: P.Node list) (reads: P.Read list) (writes: P.Write list) (hazards: P.Hazard list) : P.Graph =
    {| protocol = 1
       stamp = 1
       scope = "project"
       complete = true
       truncated = false
       totalNodes = List.length nodes
       projects = [||]
       nodes = Array.ofList nodes
       reads = Array.ofList reads
       writes = Array.ofList writes
       fields = [||]
       hazards = Array.ofList hazards |}


// Anonymous records cannot be copied with `with` across assemblies, so these rebuild them.
let private flagged (n: P.Node) : P.Node =
    {| id = n.id
       kind = n.kind
       label = n.label
       name = n.name
       at = n.at
       project = n.project
       many = true
       escapes = true
       unknownReaders = true
       readsUnknown = true
       customComparer = true
       createdAtInit = true |}

let private writeWith (w: P.Write) (definition: string) (writer: string) (contexts: string[]) : P.Write =
    {| id = w.id
       at = w.at
       project = w.project
       targets = w.targets
       targetUnknown = w.targetUnknown
       writer = writer
       must = w.must
       contexts = contexts
       mayRepeat = w.mayRepeat
       mayRunUnseen = w.mayRunUnseen
       posted = w.posted
       readBefore = w.readBefore
       definition = definition
       value = w.value
       valueReads = w.valueReads
       valueOpaque = w.valueOpaque |}

let private busyWrite (w: P.Write) (valueReads: string[]) : P.Write =
    {| id = w.id
       at = w.at
       project = w.project
       targets = w.targets
       targetUnknown = true
       writer = null
       must = w.must
       contexts = [| "top level"; "batch" |]
       mayRepeat = true
       mayRunUnseen = true
       posted = true
       readBefore = w.readBefore
       definition = null
       value = "computed"
       valueReads = valueReads
       valueOpaque = true |}

let private truncated (g: P.Graph) (total: int) : P.Graph =
    {| protocol = g.protocol
       stamp = g.stamp
       scope = g.scope
       complete = g.complete
       truncated = true
       totalNodes = total
       projects = g.projects
       nodes = g.nodes
       reads = g.reads
       writes = g.writes
       fields = g.fields
       hazards = g.hazards |}

let private lines (text: string) = text.Replace("\r\n", "\n").Split('\n') |> List.ofArray

let private hasLine (expected: string) (text: string) =
    Expect.contains (lines text) expected $"line [{expected}] in:\n{text}"

let private sectionLines (title: string) (text: string) =
    lines text
    |> List.skipWhile (fun l -> l <> title)
    |> List.skip 1
    |> List.takeWhile (fun l -> l.StartsWith "  ")

/// Memo m reads signal s, effect e reads m; a write to s sits at line 8.
let private reactive () =
    let s = node "A.fs" 2 4 "signal" "s"
    let m = node "A.fs" 4 4 "memo" "m"
    let e = node "A.fs" 6 4 "effect" "e"
    let w = write "A.fs" 8 4 [ s ]
    s, m, e, w

[<Tests>]
let tests =
    testSequenced (
        testList "RanvierFormat" [
            test "two nodes with one label gain @line, in the node and in a read of both" {
                let x1 = node "A.fs" 3 4 "signal" "x"
                let x2 = node "A.fs" 7 4 "signal" "x"
                let r = node "A.fs" 9 4 "memo" "r"
                let g = graph [ x1; x2; r ] [ read x1 r true; read x2 r true ] [] []
                let text = RanvierFormat.graph root g None 100
                hasLine "  3:5 signal x@3" text
                hasLine "  7:5 signal x@7" text
                hasLine "  9:5 memo r <- x@3, x@7" text
            }

            test "a node in another file is printed with its path" {
                let x = node "A.fs" 2 4 "signal" "x"
                let y = node "B.fs" 4 4 "signal" "y"
                let r = node "A.fs" 6 4 "memo" "r"
                let g = graph [ x; y; r ] [ read x r true; read y r false ] [] []
                let text = RanvierFormat.graph root g None 100
                hasLine "    6:5 memo r <- x, y@B.fs:4?" text
            }

            test "a node with every flag false prints only its kind and label" {
                let s = node "A.fs" 5 2 "signal" "s"
                let text = RanvierFormat.graph root (graph [ s ] [] [] []) None 100
                hasLine "  5:3 signal s" text
            }

            test "set flags print as words, columns as 1-based" {
                let s = flagged (node "A.fs" 5 2 "signal" "s")

                let text = RanvierFormat.graph root (graph [ s ] [] [] []) None 100
                hasLine "  5:3 signal s many escapes unseen-readers reads-unknown custom-eq at-init" text
            }

            test "graph with max 1 over three nodes ends the nodes section with +2 more" {
                let ns = [ for i in 1..3 -> node "A.fs" i 0 "signal" $"s{i}" ]
                let text = RanvierFormat.graph root (graph ns [] [] []) None 1
                Expect.equal (sectionLines "nodes:" text) [ "  1:1 signal s1"; "  +2 more" ] text
            }

            test "violated comes before nodes" {
                let s = node "A.fs" 2 4 "signal" "s"
                let w = write "A.fs" 4 4 [ s ]
                let h = hazard w "RVR003" "violated" "nothing reads s" null
                let text = RanvierFormat.graph root (graph [ s ] [] [ w ] [ h ]) None 100
                Expect.isLessThan (text.IndexOf "violated:") (text.IndexOf "nodes:") text
                hasLine "  4:5 RVR003 nothing reads s" text
                Expect.stringContains text "1 violated, 0 unknown, 0 proven" "header counts"
            }

            test "several files group each section under file lines" {
                let a = node "A.fs" 2 4 "signal" "a"
                let b = node "B.fs" 3 4 "signal" "b"
                let text = RanvierFormat.graph root (graph [ a; b ] [] [] []) None 100

                Expect.equal
                    (sectionLines "nodes:" text)
                    [ "  A.fs"; "    2:5 signal a"; "  B.fs"; "    3:5 signal b" ]
                    text
            }

            test "wakes of a write to s is the memo then the effect" {
                let s, m, e, w = reactive ()
                let g = graph [ s; m; e ] [ read s m true; read m e true ] [ w ] []
                Expect.equal (RanvierFormat.wakes g w) [ m.id; e.id ] "wakes"
            }

            test "wakes leaves out signals and editables" {
                let s, m, _, w = reactive ()
                let ed = node "A.fs" 12 4 "editable" "ed"
                let g = graph [ s; m; ed ] [ read s m true; read m ed true ] [ w ] []
                Expect.equal (RanvierFormat.wakes g w) [ m.id ] "wakes"
            }

            test "a write names its definition, writer, contexts and wakes" {
                let s, m, e, w = reactive ()
                let w = writeWith w "twoWrites" e.id [| "tracked" |]
                let g = graph [ s; m; e ] [ read s m true; read m e true ] [ w ] []
                let text = RanvierFormat.graph root g None 100
                hasLine "  8:5 set s in twoWrites by e [tracked] -> m, e" text
            }

            test "a write prints value reads, an unknown target, flags and a top-level context" {
                let s, m, _, w = reactive ()

                let w = busyWrite w [| m.id |]

                let text = RanvierFormat.graph root (graph [ s; m ] [] [ w ] []) None 100
                hasLine "  8:5 set s, ? from m, ? [top, batch, repeats, unseen, posted]" text
            }

            test "a truncated graph says how many nodes were left out" {
                let s = node "A.fs" 2 4 "signal" "s"
                let g = truncated (graph [ s ] [] [] []) 5
                Expect.stringContains (RanvierFormat.graph root g None 100) "+4 nodes left out of the scope" "left out"
            }

            test "the legend names by, wakes, unseen-readers and posted" {
                for word in
                    [ "by"; "wakes"; "unseen-readers"; "posted"; "reads-unknown"; "custom-eq"; "at-init"; "repeats"; "unseen"; "tracked"; "batch"; "top"
                      "CODE violated: message"; "CODE unknown: reason"; "CODE proven message" ] do
                    Expect.stringContains RanvierFormat.legend word word
            }

            test "items for a signal shows read by and set by" {
                let s, m, e, w = reactive ()
                let w = writeWith w "twoWrites" null [| "top level" |]
                let g = graph [ s; m; e ] [ read s m true ] [ w ] []
                let text = RanvierFormat.items root g [ s.id ] Map.empty
                hasLine "A.fs" text
                hasLine "2:5 signal s" text
                hasLine "  read by: m" text
                hasLine "  set by: 8:5 twoWrites" text
            }

            test "items for a write with a proven check shows proven, and why lines come from the map" {
                let s, _, _, w = reactive ()
                let h = hazard w "RVR001" "proven" "fine" null
                let g = graph [ s ] [] [ w ] [ h ]
                let text = RanvierFormat.items root g [ w.id ] (Map [ w.id, [ "a callee is unseen" ] ])
                hasLine "  RVR001 proven" text
                hasLine "  why: a callee is unseen" text
            }

            test "items shows violated and unknown checks" {
                let s, _, _, w = reactive ()
                let h1 = hazard w "RVR002" "violated" "x and y unbatched" null
                let h2 = hazard w "RVR003" "unknown" "dead write?" "readers may be unseen"
                let g = graph [ s ] [] [ w ] [ h1; h2 ]
                let text = RanvierFormat.items root g [ w.id ] Map.empty
                hasLine "  RVR002 violated: x and y unbatched" text
                hasLine "  RVR003 unknown: readers may be unseen" text
            }

            test "items stops at 20 items" {
                let ns = [ for i in 1..23 -> node "A.fs" i 0 "signal" $"s{i}" ]
                let text = RanvierFormat.items root (graph ns [] [] []) (ns |> List.map (fun n -> n.id)) Map.empty
                hasLine "+3 more" text
            }

            test "hazards with a code lists only that code, and no proven check without all" {
                let s, _, _, w = reactive ()
                let w2 = write "A.fs" 10 4 [ s ]

                let hs =
                    [ hazard w "RVR001" "violated" "feedback" null
                      hazard w "RVR003" "violated" "dead write" null
                      hazard w2 "RVR003" "unknown" "maybe dead" "reader unseen"
                      hazard w2 "RVR003" "proven" "all good" null ]

                let g = graph [ s ] [] [ w; w2 ] hs
                let text = RanvierFormat.hazards root g (Some "RVR003") false 100
                Expect.stringContains text "RVR003" "has 003"
                Expect.isFalse (text.Contains "RVR001") "no 001"
                Expect.isFalse (text.Contains "all good") "no proven"
                Expect.stringContains text "dead write" "violated"
                Expect.stringContains text "why: reader unseen" "why line"
                let withAll = RanvierFormat.hazards root g (Some "RVR003") true 100
                Expect.stringContains withAll "all good" "proven with all"
            }
            test "a node outside the answer prints as @path:line, not ?" {
                let s = node "A.fs" 2 4 "signal" "s"
                let out = node "B.fs" 4 4 "signal" "out"
                let m = node "A.fs" 6 4 "memo" "m"
                let w = write "A.fs" 8 4 [ out ]
                let text = RanvierFormat.graph root (graph [ s; m ] [ read out m true; read out s false ] [ w ] []) None 100
                hasLine "  6:5 memo m <- @B.fs:4" text
                hasLine "  8:5 set @B.fs:4 [top] -> m" text
                let text2 = RanvierFormat.graph root (graph [ s; m ] [ read out s false ] [] []) None 100
                hasLine "  2:5 signal s <- @B.fs:4?" text2
            }

            test "items gives a path to a write in another file" {
                let s = node "A.fs" 2 4 "signal" "s"
                let wb = writeWith (write "B.fs" 15 4 [ s ]) "helper" null [| "top level" |]
                let wa = writeWith (write "A.fs" 8 4 [ s ]) "twoWrites" null [| "top level" |]
                let text = RanvierFormat.items root (graph [ s ] [] [ wb; wa ] []) [ s.id ] Map.empty
                hasLine "  set by: B.fs:15:5 helper, 8:5 twoWrites" text
            }

            test "a one-file graph lists the file's items, with wakes, reads and handles from the whole graph" {
                // s in A.fs; m and e in B.fs read it; C.fs writes s, and B.fs writes s too
                let s = node "A.fs" 2 4 "signal" "s"
                let m = node "B.fs" 4 4 "memo" "m"
                let e = node "B.fs" 6 4 "effect" "e"
                let wc = write "C.fs" 8 4 [ s ]
                let wb = write "B.fs" 9 4 [ s ]
                let hc = hazard wc "RVR002" "violated" "s is written twice" null
                let hb = hazard wb "RVR003" "violated" "nothing reads s" null
                let g = graph [ s; m; e ] [ read s m true; read m e true ] [ wc; wb ] [ hc; hb ]

                let c = RanvierFormat.graph root g (Some(file "C.fs")) 100
                Expect.stringStarts c "C.fs: 0 nodes, 1 writes, 0 fields; 1 violated, 0 unknown, 0 proven" c
                hasLine "  8:5 RVR002 s is written twice" c
                hasLine "  8:5 set s@A.fs:2 [top] -> m@B.fs:4, e@B.fs:6" c
                Expect.isFalse (c.Contains "RVR003") "no hazard of another file"
                Expect.isFalse (c.Contains "signal s") "no node of another file"

                let b = RanvierFormat.graph root g (Some(file "B.fs")) 100
                hasLine "  4:5 memo m <- s@A.fs:2" b
                hasLine "  6:5 effect e <- m" b
                hasLine "  9:5 set s@A.fs:2 [top] -> m, e" b
            }

            test "the header of a one-file graph names the file when the file holds nothing" {
                let s = node "A.fs" 2 4 "signal" "s"
                let text = RanvierFormat.graph root (graph [ s ] [] [] []) (Some(file "D.fs")) 100
                Expect.stringStarts text "D.fs: 0 nodes, 0 writes, 0 fields" text
            }
        ]
    )
