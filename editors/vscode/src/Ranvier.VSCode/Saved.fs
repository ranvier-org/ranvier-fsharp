/// The graph view's last graph, kept in `<workspace folder>/.ionide/ranvier/view.json` beside the server's cache: a new
/// view draws it until the server answers, as after a restart while the server loads the project (spec 2026-11-30). A
/// file that cannot be read or written is no saved graph, and changes nothing else.
module Ranvier.VSCode.Saved

open Fable.Core
open Fable.Core.JsInterop
open Vscode

module P = Rfs.GraphProtocol

/// What view.json holds
type SavedView =
    {| version: int
       scope: string
       uri: string
       /// When it was saved, in milliseconds since 1970
       savedAt: float
       graph: P.Graph |}

let private version = 1

let private now () : float = emitJsExpr () "Date.now()"

/// `.ionide/ranvier` of the workspace folder holding the file, else of the first folder; None without a folder
let private folderOf (uri: string) : Uri option =
    let holding: obj =
        if System.String.IsNullOrEmpty uri then
            null
        else
            emitJsExpr (Exports.workspace, Uri.parse uri) "$0.getWorkspaceFolder($1)"

    let folder: obj =
        if isNull holding then
            emitJsExpr Exports.workspace "($0.workspaceFolders || [])[0]"
        else
            holding

    if isNull folder then
        None
    else
        Some(Uri.joinPath (unbox<Uri> folder?uri, [| ".ionide"; "ranvier" |]))

/// Whether a saved view is of the view `key` names: its scope, and its file but for the workspace scope
let private isOf (key: Store.Key) (saved: SavedView) =
    not (isNull (box saved))
    && saved.version = version
    && not (isNull (box saved.graph))
    && saved.scope = key.Scope
    && (key.Scope = "workspace" || saved.uri = key.Uri)

/// The saved graph of the view `key` names, if view.json holds it
let read (key: Store.Key) : JS.Promise<SavedView option> =
    match folderOf key.Uri with
    | None -> Promise.lift None
    | Some dir ->
        let file = Uri.joinPath (dir, [| "view.json" |])

        let saved: JS.Promise<SavedView> =
            emitJsExpr (Exports.workspace.fs, file) "Promise.resolve($0.readFile($1)).then(b => JSON.parse(new TextDecoder().decode(b)))"

        saved
        |> Promise.map (fun s -> if isOf key s then Some s else None)
        |> Promise.catch (fun _ -> None)

let private store (key: Store.Key) (graph: P.Graph) : JS.Promise<unit> =
    match folderOf key.Uri with
    | None -> Promise.lift ()
    | Some dir ->
        let view: SavedView =
            {| version = version
               scope = key.Scope
               uri = key.Uri
               savedAt = now ()
               graph = graph |}

        // The folder, its .gitignore when it has none (the server writes one too), then the view
        emitJsExpr
            (Exports.workspace.fs, dir, Uri.joinPath (dir, [| ".gitignore" |]), Uri.joinPath (dir, [| "view.json" |]), view)
            """Promise.resolve($0.createDirectory($1))
                .then(() => Promise.resolve($0.readFile($2)).then(() => undefined, () => $0.writeFile($2, new TextEncoder().encode("*\n"))))
                .then(() => $0.writeFile($3, new TextEncoder().encode(JSON.stringify($4))))
                .then(() => undefined, () => undefined)"""

let mutable private timer: obj = null
// The answer last saved: one posted again (new options, a webview mounting) is not written again. By the object, not
// its stamp: a language server that starts again counts its stamps from the start.
let mutable private last: obj = null

/// Saves the graph the view drew, 2 s after the last one it was given: a later graph replaces one still waiting
let write (key: Store.Key) (graph: P.Graph) : unit =
    if not (obj.ReferenceEquals(graph, last)) then
        if not (isNull timer) then
            emitJsStatement timer "clearTimeout($0)"

        let save () =
            timer <- null
            last <- box graph
            store key graph |> ignore

        timer <- emitJsExpr save "setTimeout($0, 2000)"
