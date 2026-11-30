/// Exports a graph as an untitled document (Mermaid inside a Markdown fence, DOT, or JSON), and copies it
module Ranvier.VSCode.Exporter

open Fable.Core
open Fable.Core.JsInterop
open Vscode
open Ranvier.VSCode.Graph

module P = Rfs.GraphProtocol

/// The text of `graph` in `format`, and the language to open it as
let render (settings: Settings.Settings) (format: string) (graph: P.Graph) : string * string =
    let decoded = ofWire { Writes = settings.ShowWrites; Fields = settings.ShowFields } graph
    let topDown = settings.Flow = "TB"

    match format with
    | "dot" -> Export.dot topDown decoded, "dot"
    | "json" -> (emitJsExpr graph "JSON.stringify($0, null, 2)": string), "json"
    | _ -> "```mermaid\n" + Export.mermaid topDown decoded + "```\n", "markdown"

let export (settings: Settings.Settings) (format: string) (graph: P.Graph) : JS.Promise<unit> =
    promise {
        let text, language = render settings format graph
        let options: OpenTextDocument.Options3 = !!{| content = text; language = language |}
        let! document = Vs.toPromise (Exports.workspace.openTextDocument options)
        let! _ = Vs.toPromise (Exports.window.showTextDocument (document, TextDocumentShowOptions.Create(preview = false)))
        do! Vs.toPromise (Exports.env.clipboard.writeText text)
        let summary = Export.summary (ofWire { Writes = settings.ShowWrites; Fields = settings.ShowFields } graph)
        Vs.info $"The graph is in a new document and on the clipboard ({summary})."
    }
