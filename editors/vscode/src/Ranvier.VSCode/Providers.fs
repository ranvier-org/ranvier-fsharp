/// What the extension adds to F# editors: actions on the Ranvier diagnostics, and, behind their settings, a "Show in
/// graph" lens on each reactive node, a "Preview" lens on each Ranvier.View component and the full details in hovers.
module Ranvier.VSCode.Providers

open Fable.Core
open Fable.Core.JsInterop
open Vscode
open Ranvier.VSCode.Graph

module P = Rfs.GraphProtocol

let private fsharpFiles: DocumentSelector =
    U3.Case2(!!{| language = "fsharp"; scheme = "file" |})

let private codeOf (d: Diagnostic) : string =
    match d.code with
    | Some code -> emitJsExpr code "typeof $0 === 'object' ? String($0.value) : String($0)"
    | None -> ""

/// The command arguments that name a position: the document and the protocol's line and column
let private positionArgs (document: TextDocument) (position: Position) : obj[] =
    let line, column = Vs.protocolPosition position
    [| box (string document.uri); box line; box column |]

/// Show in graph and Show details on each Ranvier diagnostic in the range
let codeActions (enabled: unit -> bool) : Disposable =
    let provider: CodeActionProvider<CodeAction> =
        !!{| provideCodeActions =
              fun (document: TextDocument) (_range: obj) (context: CodeActionContext) (_token: obj) ->
                  if not (enabled ()) then
                      [||]
                  else
                      [| for d in context.diagnostics do
                             if d.source = Some "Ranvier" then
                                 let args = positionArgs document d.range.start
                                 let code = codeOf d
                                 let show = Exports.CodeAction($"Show {code} in the reactive graph", CodeActionKind.QuickFix)
                                 show.command <- Some(Command.Create("Show in the reactive graph", "ranvier.graph.focus", arguments = args))
                                 show.diagnostics <- Some [| d |]
                                 yield show
                                 let details = Exports.CodeAction($"Show the Ranvier details of this write", CodeActionKind.QuickFix)
                                 details.command <- Some(Command.Create("Show details", "ranvier.node.details", arguments = args))
                                 details.diagnostics <- Some [| d |]
                                 yield details |] |}

    Exports.languages.registerCodeActionsProvider.Invoke(
        fsharpFiles,
        provider,
        Some(!!{| providedCodeActionKinds = [| CodeActionKind.QuickFix |] |})
    )

/// The decoded file graph of a document
let private fileGraph (settings: Settings.Settings) (document: TextDocument) : JS.Promise<Graph option> =
    Store.decodedGraph (Store.keyOf "file" (string document.uri) settings) Shown.nodesOnly

/// A "$(type-hierarchy) graph" lens above each node created in the file, behind ranvier.codeLens.showInGraph
let codeLenses (settings: unit -> Settings.Settings) (changed: EventEmitter<obj>) : Disposable =
    let provider: CodeLensProvider<CodeLens> =
        !!{| onDidChangeCodeLenses = changed.event
             provideCodeLenses =
              fun (document: TextDocument) (_token: obj) ->
                  let s = settings ()

                  if not s.CodeLens || Store.current () <> Client.Availability.On then
                      Promise.lift [||]
                  else
                      fileGraph s document
                      |> Promise.map (fun graph ->
                          match graph with
                          | Some g ->
                              [| for v in inFile g document.uri.fsPath ->
                                     let range = Vs.rangeOf v.At
                                     let args = [| box (string document.uri); box v.At.line; box v.At.column |]

                                     Exports.CodeLens(
                                         range,
                                         Command.Create($"$(type-hierarchy) {VertexKind.noun v.Kind} in graph", "ranvier.graph.focus", arguments = args)
                                     ) |]
                          | None -> [||]) |}

    Exports.languages.registerCodeLensProvider.Invoke(fsharpFiles, provider)

/// A lens on each Ranvier.View component of the file, behind ranvier.preview.codeLens: "▶ Preview" when its props file
/// can be generated, "needs captured props" when a type in its props cannot be, and a note that runs nothing on a generic
/// one. The server's ranvier.preview.list answers with the Ranvier analysis on or off, so the lens does not wait for it.
/// A server without that command (one older than the preview) gets no request, so there is no lens and no error.
let previewLenses (settings: unit -> Settings.Settings) (changed: EventEmitter<obj>) : Disposable =
    let lensOf (uri: string) (c: Rfs.PreviewProtocol.Component) =
        let args = [| box uri; box c.key |]

        let command =
            if c.reason = "generic" then
                Command.Create("Preview: generic components are not previewable", "")
            elif c.generatable then
                Command.Create("▶ Preview", "ranvier.preview.show", arguments = args)
            else
                Command.Create("Preview: needs captured props", "ranvier.preview.needsCapture", arguments = args)

        Exports.CodeLens(Vs.rangeOf c.at, command)

    let provider: CodeLensProvider<CodeLens> =
        !!{| onDidChangeCodeLenses = changed.event
             provideCodeLenses =
              fun (document: TextDocument) (_token: obj) ->
                  if not (settings ()).PreviewCodeLens then
                      Promise.lift [||]
                  else
                      let uri = string document.uri

                      Client.previewKnown ()
                      |> Promise.bind (fun known ->
                          if not known then
                              Promise.lift [||]
                          else
                              Client.previewList uri "file"
                              |> Promise.map (fun answer ->
                                  match answer with
                                  | Ok(Some list) when not (isNull list.components) -> list.components |> Array.map (lensOf uri)
                                  | _ -> [||])) |}

    Exports.languages.registerCodeLensProvider.Invoke(fsharpFiles, provider)

/// The lines of a details answer as Markdown, each link a command link to its first site
let detailsMarkdown (details: P.Details) : MarkdownString =
    let md = Exports.MarkdownString()
    md.isTrusted <- Some(U2.Case1 true)
    md.supportThemeIcons <- Some true
    md.appendMarkdown $"**Ranvier: {details.title}**" |> ignore

    for line in (if isNull details.lines then [||] else details.lines) do
        md.appendMarkdown "  \n" |> ignore
        md.appendText line |> ignore

    let links = if isNull details.links then [||] else details.links

    if links.Length > 0 then
        let parts =
            [ for l in links do
                  if l.at.Length > 0 then
                      let target: string = emitJsExpr (box l.at[0]) "encodeURIComponent(JSON.stringify([$0]))"
                      yield $"[{l.label}](command:ranvier.reveal?{target})" ]

        md.appendMarkdown ("  \n" + String.concat " · " parts) |> ignore

    md

/// The full details of the node or write under the mouse, behind ranvier.hover.details
let hovers (settings: unit -> Settings.Settings) : Disposable =
    let provider: HoverProvider =
        !!{| provideHover =
              fun (document: TextDocument) (position: Position) (_token: obj) ->
                  let s = settings ()

                  if not s.Hover || Store.current () <> Client.Availability.On then
                      Promise.lift null
                  else
                      Store.decodedGraph (Store.keyOf "file" (string document.uri) s) Shown.all
                      |> Promise.bind (fun graph ->
                          let line, column = Vs.protocolPosition position

                          match graph |> Option.bind (fun g -> vertexAt g document.uri.fsPath line column) with
                          | Some v when v.At.line = line && v.Kind <> VertexKind.Field ->
                              let kind = if v.Kind = VertexKind.Write then "write" else "node"

                              Client.details kind v.At
                              |> Promise.map (fun answer ->
                                  match answer with
                                  | Ok(Some d) -> box (Exports.Hover(U4.Case3(detailsMarkdown d), Vs.rangeOf v.At))
                                  | _ -> null)
                          | _ -> Promise.lift null) |}

    Exports.languages.registerHoverProvider.Invoke(fsharpFiles, provider)
