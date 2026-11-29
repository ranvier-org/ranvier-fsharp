/// Runs the Reactive fixture's scenarios under Ranvier.Traced and prints what the runs create, each site the file name
/// and line of a create call:
/// - one "node {file}:{line} {kind}" line per runtime node;
/// - one "{sourceFile}:{sourceLine} -> {readerFile}:{readerLine}" line per dependency edge.
module Run

open System.Collections.Generic
open Ranvier

[<EntryPoint>]
let main _ =
    use graph = new Graph()
    use _ = graph.Activate()
    let edges = SortedSet<string>(System.StringComparer.Ordinal)

    let record () =
        let snap = Trace.snapshot Graph.Current
        let site (id: int) = snap.Nodes[id].Site

        for KeyValue(reader, sources) in snap.Sources do
            for source in sources do
                edges.Add(site source + " -> " + site reader) |> ignore

        // The snapshot holds the edges live now. The log also holds those a later run dropped.
        for e in Trace.events Graph.Current do
            if e.Kind = TraceEventKind.EdgeAdd then
                edges.Add(site e.Other + " -> " + site e.Node) |> ignore

    // Each scenario runs in a root of its own. Calls.add runs first, so Calls initialises inside a root.
    let scenario (f: unit -> unit) =
        createRoot (fun _ -> f ())
        record ()

    scenario (fun () -> Calls.add 1)
    scenario (fun () -> Basics.counter () |> ignore)
    scenario Basics.untracked
    scenario (fun () -> Basics.branches true)
    scenario (fun () -> Basics.branches false)
    scenario Calls.stored
    scenario Ces.batchedWrites

    // Records holds its private functions to itself, so its roots are made there. The first is the first touch of its values.
    Records.runAll record

    for n in (Trace.snapshot Graph.Current).Nodes.Values do
        printfn "node %s %O" n.Site n.Kind

    for edge in edges do
        printfn "%s" edge

    0
