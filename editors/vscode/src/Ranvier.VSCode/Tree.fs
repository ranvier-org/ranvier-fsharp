/// The Reactive Graph tree in the Explorer: the active F# file's vertices, each opening onto its edges by kind, each
/// edge's vertex opening again, so the whole graph can be walked from the sidebar. It asks for the file's graph only
/// while it is visible, and each level only as it is expanded.
module Ranvier.VSCode.Tree

open Fable.Core
open Fable.Core.JsInterop
open Vscode
open Ranvier.VSCode.Graph

module P = Rfs.GraphProtocol

/// A tree element: a vertex, or one group of a vertex's edges
type Element =
    { Vertex: string
      /// null for a vertex element; else the group's edge kind and direction
      Group: string
      Upstream: bool
      Kind: EdgeKind }

let private vertexElement (id: string) =
    { Vertex = id
      Group = null
      Upstream = false
      Kind = EdgeKind.Reads }

/// The name of a group of edges, from the vertex's side
let private groupName = edgeName

let icon (kind: VertexKind) : string * string =
    match kind with
    | VertexKind.Signal -> "symbol-variable", "charts.blue"
    | VertexKind.Editable -> "symbol-field", "charts.green"
    | VertexKind.Memo -> "symbol-function", "charts.purple"
    | VertexKind.Effect -> "zap", "charts.orange"
    | VertexKind.AsyncValue -> "sync", "charts.red"
    | VertexKind.Boundary -> "symbol-namespace", "descriptionForeground"
    | VertexKind.Binding -> "link", "charts.green"
    | VertexKind.Write -> "edit", "charts.yellow"
    | VertexKind.Field -> "symbol-property", "descriptionForeground"

type private State =
    { mutable Graph: Graph option
      mutable File: string
      mutable View: TreeView<obj> option
      Changed: EventEmitter<obj> }

let private state =
    { Graph = None
      File = null
      View = None
      Changed = Exports.EventEmitter<obj>() }

let private groupsOf (g: Graph) (id: string) : Element list =
    let up, down = around g id

    let groups (upstream: bool) (edges: (EdgeKind * Vertex) list) =
        edges
        |> List.map fst
        |> List.distinct
        |> List.map (fun kind ->
            { Vertex = id
              Group = groupName upstream kind
              Upstream = upstream
              Kind = kind })

    groups true up @ groups false down

let private membersOf (g: Graph) (e: Element) : Element list =
    let up, down = around g e.Vertex
    let edges = if e.Upstream then up else down
    [ for kind, v in edges do if kind = e.Kind then yield vertexElement v.Id ]

let private treeItem (g: Graph) (e: Element) : TreeItem =
    if isNull e.Group then
        match g.ById.TryGetValue e.Vertex with
        | true, v ->
            let up, down = around g v.Id
            let iconId, colour = icon v.Kind

            let item =
                Exports.TreeItem(
                    U2.Case1 v.Label,
                    (if up.IsEmpty && down.IsEmpty then TreeItemCollapsibleState.None else TreeItemCollapsibleState.Collapsed)
                )

            let hazard = if v.Hazard then " · hazard" else ""
            let file = if sameFile v.At.file state.File then "" else $" · {fileName v.At.file}"
            let lineSuffix =
                if v.Label.EndsWith($" :{v.At.line}") || v.Label.EndsWith($" line {v.At.line}") then
                    ""
                else
                    $" :{v.At.line}"
            let targetHint =
                if v.Kind = VertexKind.Write then
                    let arrowIdx = v.MemberLabel.IndexOf " → "
                    if arrowIdx >= 0 then v.MemberLabel.Substring arrowIdx else ""
                else
                    ""
            item.description <- Some(U2.Case1 $"{VertexKind.noun v.Kind}{lineSuffix}{targetHint}{file}{hazard}")
            item.iconPath <- Some(U4.Case2(Exports.ThemeIcon(iconId, Exports.ThemeColor(if v.Hazard then "errorForeground" else colour))))

            let tooltip = Exports.MarkdownString()
            tooltip.appendMarkdown $"**{VertexKind.noun v.Kind} {v.Label}**  \n{fileName v.At.file}:{v.At.line}" |> ignore

            if not v.Flags.IsEmpty then
                tooltip.appendMarkdown ("  \n" + String.concat " · " v.Flags) |> ignore

            item.tooltip <- Some(U2.Case2 tooltip)
            item.contextValue <- Some "ranvier.vertex"
            item.command <- Some(Command.Create("Go to source", "ranvier.reveal", arguments = [| box v.At |]))
            item
        | _ -> Exports.TreeItem(U2.Case1 "(gone)", TreeItemCollapsibleState.None)
    else
        let count = membersOf g e |> List.length
        let item = Exports.TreeItem(U2.Case1 e.Group, TreeItemCollapsibleState.Collapsed)
        item.description <- Some(U2.Case1(string count))
        item.contextValue <- Some "ranvier.group"
        item

let private message (text: string) =
    match state.View with
    | Some view -> view.message <- (if isNull text then None else Some text)
    | None -> ()

/// The children of an element, or the active file's vertices at the root
let private children (settings: unit -> Settings.Settings) (element: Element option) : JS.Promise<Element[]> =
    match element with
    | Some e when isNull e.Group ->
        Promise.lift (
            match state.Graph with
            | Some g -> groupsOf g e.Vertex |> Array.ofList
            | None -> [||]
        )
    | Some e ->
        Promise.lift (
            match state.Graph with
            | Some g -> membersOf g e |> Array.ofList
            | None -> [||]
        )
    | None ->
        match Vs.activeFSharpEditor () with
        | None ->
            state.Graph <- None
            message "Open an F# file to see its reactive nodes."
            Promise.lift [||]
        | Some editor ->
            let s = settings ()
            let uri = string editor.document.uri
            state.File <- editor.document.uri.fsPath

            Store.decodedGraph (Store.keyOf "file" uri s) { Writes = s.ShowWrites; Fields = s.ShowFields }
            |> Promise.map (fun graph ->
                state.Graph <- graph

                match graph with
                | Some g ->
                    let own = inFile g state.File

                    message (
                        if own.Length = 0 then
                            $"No reactive nodes in {fileName state.File}."
                        else
                            $"{fileName state.File}: " + Export.summary (restrict g (System.Collections.Generic.HashSet(own |> Array.map _.Id)))
                    )

                    own |> Array.map (fun v -> vertexElement v.Id)
                | None ->
                    message (
                        match Store.current () with
                        | Client.Availability.Off -> "The Ranvier analysis is off."
                        | Client.Availability.Missing -> "The language server does not answer the Ranvier commands."
                        | _ -> null
                    )

                    [||])

/// Draws the tree again, when it is visible
let refresh () : unit =
    match state.View with
    | Some view when view.visible -> state.Changed.fire null
    | _ -> ()

/// The vertex of the element, for its commands
let vertexOf (element: obj) : Vertex option =
    match state.Graph, element with
    | Some g, e when not (isNull e) ->
        match g.ById.TryGetValue (unbox<Element> e).Vertex with
        | true, v -> Some v
        | _ -> None
    | _ -> None

let create (settings: unit -> Settings.Settings) : Disposable =
    let provider: TreeDataProvider<obj> =
        !!{| onDidChangeTreeData = state.Changed.event
             getTreeItem =
              fun (e: obj) ->
                  match state.Graph with
                  | Some g -> treeItem g (unbox e)
                  | None -> Exports.TreeItem(U2.Case1 "", TreeItemCollapsibleState.None)
             getChildren = fun (e: obj) -> children settings (if isNull e then None else Some(unbox<Element> e)) |}

    let view =
        Exports.window.createTreeView.Invoke("ranvier.graphTree", TreeViewOptions.Create(treeDataProvider = provider, showCollapseAll = true))

    state.View <- Some view
    let visibility = Vs.on view.onDidChangeVisibility (fun e -> if e.visible then state.Changed.fire null)

    Vs.disposable (fun () ->
        visibility.dispose () |> ignore
        view.dispose () |> ignore
        state.View <- None)
