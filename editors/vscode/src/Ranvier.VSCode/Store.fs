/// The graphs the views show, kept until the server's stamp moves. Every view asks here, so two views of one file make
/// one request, and nothing asks the server again while ranvier.status says nothing changed.
module Ranvier.VSCode.Store

open System.Collections.Generic
open Fable.Core
open Fable.Core.JsInterop
open Ranvier.VSCode.Client

module P = Rfs.GraphProtocol

/// One graph request: a scope, the document it is of, and the node limit
type Key =
    { Scope: string
      Uri: string
      MaxNodes: int }

let private keyText (k: Key) = k.Scope + "|" + k.Uri + "|" + string k.MaxNodes

let mutable private availability = Availability.Unknown
let mutable private stamp = -1
let private graphs = Dictionary<string, P.Graph>()
let private pending = Dictionary<string, JS.Promise<Result<P.Graph option, string>>>()
let private decoded = Dictionary<string, Graph.Graph>()
let private listeners = ResizeArray<unit -> unit>()

let mutable private lastStatus: P.Status option = None

let current () = availability
let currentStamp () = stamp

/// The last ranvier.status answer, while the analysis is on
let status () = lastStatus

/// Runs `f` after each change of the availability or the stamp; the result unsubscribes
let onChanged (f: unit -> unit) : Vscode.Disposable =
    listeners.Add f
    Vs.disposable (fun () -> listeners.Remove f |> ignore)

let private changed () =
    graphs.Clear()
    decoded.Clear()
    Vs.setContext "ranvier.available" (box (availability = Availability.On || availability = Availability.Off))
    Vs.setContext "ranvier.analysisOn" (box (availability = Availability.On))

    for f in listeners.ToArray() do
        try
            f ()
        with error ->
            Client.log $"a graph listener failed: {error.Message}"

/// Whether the last status has a project whose first graph is still being built
let private building () =
    match lastStatus with
    | Some s when not (isNull (box s.projects)) -> s.projects |> Array.exists (fun p -> not p.built)
    | _ -> false

let mutable private watching = false

/// Asks ranvier.status, which builds nothing; true when the availability or the stamp moved, which empties the cache
/// and tells the listeners. While a project's first graph is being built, the status is asked again every 2 s (for at
/// most 3 minutes), so the views see it once it is.
let rec check () : JS.Promise<bool> =
    promise {
        let! answer = Client.status ()
        let next = Client.availabilityOf answer

        let nextStamp =
            match answer with
            | Ok(Some s) -> s.stamp
            | _ -> -1

        let moved = next <> availability || nextStamp <> stamp
        availability <- next
        stamp <- nextStamp

        lastStatus <-
            match answer with
            | Ok(Some s) -> Some s
            | _ -> None

        if moved then
            changed ()

        if building () && not watching then
            watchBuilding 90

        return moved
    }

and private watchBuilding (remaining: int) : unit =
    watching <- remaining > 0

    if watching then
        JS.setTimeout
            (fun () ->
                check ()
                |> Promise.iter (fun _ -> if building () then watchBuilding (remaining - 1) else watching <- false))
            2000
        |> ignore

/// The graph for `key`: kept, in flight, or asked for now. A request in flight is shared only while the stamp it was
/// sent under is current: after a move the views ask again, and get a new request.
let graph (key: Key) : JS.Promise<Result<P.Graph option, string>> =
    let k = keyText key

    match graphs.TryGetValue k with
    | true, g -> Promise.lift (Ok(Some g))
    | _ ->
        let flight = k + "@" + string stamp

        match pending.TryGetValue flight with
        | true, p -> p
        | _ ->
            let request =
                Client.graph key.Scope key.Uri key.MaxNodes
                |> Promise.map (fun answer ->
                    pending.Remove flight |> ignore

                    match answer with
                    | Ok(Some g) when g.stamp = stamp || stamp < 0 -> graphs[k] <- g
                    | _ -> ()

                    answer)

            pending[flight] <- request
            request

/// The graph for `key` decoded with `shown`, decoded once per stamp
let decodedGraph (key: Key) (shown: Graph.Shown) : JS.Promise<Graph.Graph option> =
    graph key
    |> Promise.map (fun answer ->
        match answer with
        | Ok(Some g) ->
            let k = keyText key + "|" + string shown.Writes + string shown.Fields

            match decoded.TryGetValue k with
            | true, d when d.Stamp = g.stamp -> Some d
            | _ ->
                let d = Graph.ofWire shown g
                decoded[k] <- d
                Some d
        | _ -> None)

let mutable private generation = 0

/// After an edit or a save: the analysis rebuilds a while later, so the status is asked a few times, with growing gaps,
/// until the stamp moves. Each move asks twice more, since a project's rebuild sets off those that reference it a little
/// later. A newer poke ends an older one.
let poke () : unit =
    generation <- generation + 1
    let mine = generation

    let rec attempt (delays: int list) =
        match delays with
        | [] -> ()
        | delay :: rest ->
            JS.setTimeout
                (fun () ->
                    if mine = generation then
                        check ()
                        |> Promise.iter (fun moved -> if moved then attempt [ 1500; 4000 ] else attempt rest))
                delay
            |> ignore

    attempt [ 400; 1200; 3000; 8000 ]

/// The graph key of a document under a scope
let keyOf (scope: string) (uri: string) (settings: Settings.Settings) : Key =
    { Scope = scope
      Uri = uri
      MaxNodes = settings.MaxNodes }
