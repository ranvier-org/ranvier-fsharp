/// The quick picks: the workspace's hazards, a node's details, and an export's format
module Ranvier.VSCode.Pickers

open Fable.Core
open Fable.Core.JsInterop
open Vscode
open Ranvier.VSCode.Graph

module P = Rfs.GraphProtocol

/// A quick pick of `items`, matching their descriptions and details too; the result is the item picked
let show<'T> (items: 'T[]) (placeholder: string) : JS.Promise<'T option> =
    let options: QuickPickOptions =
        !!{| placeHolder = placeholder
             matchOnDescription = true
             matchOnDetail = true |}

    emitJsExpr (Exports.window, items, options) "$0.showQuickPick($1, $2)"

let private codeOf (d: Diagnostic) : string =
    match d.code with
    | Some code -> emitJsExpr code "typeof $0 === 'object' ? String($0.value) : String($0)"
    | None -> ""

/// Every published Ranvier hazard, by file and line; the one picked opens
let hazards () : JS.Promise<unit> =
    promise {
        let found =
            [| for uri, list in StatusBar.hazards () do
                   for d in list ->
                       let item: obj =
                           !!{| label = $"$(warning) {codeOf d}: {d.message}"
                                description = $"{fileName uri.fsPath}:{int d.range.start.line + 1}"
                                uri = uri
                                range = d.range |}

                       item |]

        if found.Length = 0 then
            Vs.info "No Ranvier hazard is published: RVR001, RVR002 and RVR003 report proven hazards only."
        else
            match! show found $"{found.Length} Ranvier hazards" with
            | Some picked ->
                let uri: Uri = picked?uri
                let range: Range = picked?range
                let! document = Vs.toPromise (Exports.workspace.openTextDocument uri)
                let! _ = Vs.toPromise (Exports.window.showTextDocument (document, TextDocumentShowOptions.Create(selection = range)))
                ()
            | None -> ()
    }

/// The details lines and links; a picked link opens its site
let details (answer: P.Details) : JS.Promise<unit> =
    promise {
        let lines = if isNull answer.lines then [||] else answer.lines
        let links = if isNull answer.links then [||] else answer.links
        let why = if isNull answer.why then [||] else answer.why

        let items: obj[] =
            [| for l in lines -> box {| label = l; kind = 0 |}
               for w in why -> box {| label = $"$(question) {w}"; kind = 0 |}
               for link in links do
                   for at in link.at ->
                       box
                           {| label = $"$(go-to-file) {link.label}"
                              description = $"{fileName at.file}:{at.line}"
                              at = at |} |]

        match! show items answer.title with
        | Some picked when not (isNull picked?at) -> do! Vs.reveal picked?at
        | _ -> ()
    }

/// The export formats; the result is the format picked
let exportFormat () : JS.Promise<string option> =
    let items: obj[] =
        [| box {| label = "Mermaid"; description = "a flowchart for Markdown previews and GitHub"; format = "mermaid" |}
           box {| label = "Graphviz DOT"; description = "for dot, xdot and other Graphviz tools"; format = "dot" |}
           box {| label = "JSON"; description = "the ranvier.graph answer as the server gave it"; format = "json" |} |]

    show items "Export the reactive graph as"
    |> Promise.map (Option.map (fun picked -> string picked?format))
