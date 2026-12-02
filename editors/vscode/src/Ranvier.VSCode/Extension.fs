/// The extension's entry: activate registers the commands, views and providers; what costs something runs only behind
/// its setting, and the server is asked only while something shows its answer.
module Ranvier.VSCode.Extension

open Fable.Core
open Fable.Core.JsInterop
open Vscode
open Ranvier.VSCode.Graph

module P = Rfs.GraphProtocol

let mutable private settings = Settings.read ()
let private current () = settings

/// The document a command's arguments name: a Uri (an editor title button passes one) or a URI string, else the active
/// F# editor's
let private documentOf (args: obj[]) : string option =
    let fromArg =
        if args.Length > 0 && not (isNull args[0]) then
            match jsTypeof args[0] with
            | "string" -> Some(string args[0])
            | "object" when not (isNull args[0]?fsPath) -> Some(string args[0])
            | _ -> None
        else
            None

    match fromArg with
    | Some uri -> Some uri
    | None -> Vs.activeFSharpEditor () |> Option.map (fun e -> string e.document.uri)

/// The position a command's arguments name, (uri, line, column) as the protocol counts, else the active cursor
let private positionOf (args: obj[]) : (string * int * int) option =
    if args.Length >= 3 && jsTypeof args[0] = "string" then
        Some(string args[0], unbox<int> args[1], unbox<int> args[2])
    else
        Vs.activeFSharpEditor ()
        |> Option.map (fun e ->
            let line, column = Vs.protocolPosition e.selection.active
            string e.document.uri, line, column)

let private fsPathOf (uri: string) : string = (Uri.parse uri).fsPath

let private showGraph (scope: string) (args: obj[]) : JS.Promise<unit> =
    match documentOf args with
    | Some uri -> GraphPanel.show (Store.keyOf scope uri settings) null
    | None when scope = "workspace" -> GraphPanel.show (Store.keyOf scope "" settings) null
    | None ->
        Vs.info "Open an F# file first: the graph is of a file or of its project."
        Promise.lift ()

/// The vertex at a position, in the graph of its file under the default scope's key
let private vertexAtPosition (shown: Shown) (uri: string, line: int, column: int) : JS.Promise<(Store.Key * Vertex) option> =
    let key = Store.keyOf settings.DefaultScope uri settings

    Store.decodedGraph key shown
    |> Promise.map (fun graph ->
        graph
        |> Option.bind (fun g -> vertexAt g (fsPathOf uri) line column)
        |> Option.map (fun v -> key, v))

let private focus (args: obj[]) : JS.Promise<unit> =
    match positionOf args with
    | None ->
        Vs.info "Put the cursor on a reactive node in an F# file first."
        Promise.lift ()
    | Some position ->
        vertexAtPosition { Writes = settings.ShowWrites; Fields = settings.ShowFields } position
        |> Promise.bind (fun found ->
            let uri, _, _ = position

            match found with
            | Some(key, v) -> GraphPanel.show key v.Id
            | None -> GraphPanel.show (Store.keyOf settings.DefaultScope uri settings) null)

let private details (args: obj[]) : JS.Promise<unit> =
    match positionOf args with
    | None -> Promise.lift ()
    | Some position ->
        vertexAtPosition Shown.all position
        |> Promise.bind (fun found ->
            match found with
            | Some(_, v) ->
                let kind =
                    match v.Kind with
                    | VertexKind.Write -> "write"
                    | VertexKind.Field -> "field"
                    | _ -> "node"

                Client.details kind v.At
                |> Promise.bind (fun answer ->
                    match answer with
                    | Ok(Some d) -> Pickers.details d
                    | Ok None -> Promise.lift (Vs.info "The server has no details there.")
                    | Error reason -> Promise.lift (Vs.warn $"ranvier.details failed: {reason}"))
            | None ->
                Vs.info "There is no reactive node, write or field at the cursor."
                Promise.lift ())

let private export () : JS.Promise<unit> =
    promise {
        match! Pickers.exportFormat () with
        | None -> ()
        | Some format ->
            match GraphPanel.currentGraph () with
            | Some graph -> do! Exporter.export settings format graph
            | None ->
                match documentOf [||] with
                | Some uri ->
                    match! Store.graph (Store.keyOf settings.DefaultScope uri settings) with
                    | Ok(Some graph) -> do! Exporter.export settings format graph
                    | Ok None -> Vs.info "The Ranvier analysis is off."
                    | Error reason -> Vs.warn $"ranvier.graph failed: {reason}"
                | None -> Vs.info "Open an F# file, or the graph view, first."
    }

/// Waits for Ionide's language client: its commands appear some time after this extension activates
let rec private discover (attempt: int) : unit =
    let delays = [| 500; 2000; 5000; 15000; 30000; 60000 |]

    if attempt < delays.Length then
        JS.setTimeout
            (fun () ->
                Store.check ()
                |> Promise.iter (fun _ ->
                    match Store.current () with
                    | Client.Availability.Missing
                    | Client.Availability.Unknown -> discover (attempt + 1)
                    | state ->
                        let analysis = if state = Client.Availability.On then "on" else "off"
                        Client.log $"the server answers ranvier.status (the analysis is {analysis})"))
            delays[attempt]
        |> ignore

let private command (context: ExtensionContext) (id: string) (run: obj[] -> JS.Promise<unit>) =
    Vs.registerCommand id (fun args ->
        box (
            run args
            |> Promise.catch (fun error ->
                let message: string = emitJsExpr error "String(($0 && $0.message) || $0)"
                Client.log $"{id} failed: {message}"
                Vs.warn $"{id} failed: {message}")
        ))
    |> Vs.keep context

let private sync (f: unit -> unit) : obj[] -> JS.Promise<unit> =
    fun _ ->
        f ()
        Promise.lift ()

let activate (context: ExtensionContext) : unit =
    let output = Exports.window.createOutputChannel "Ranvier"
    Vs.keep context !!output
    Client.attach output settings.Trace
    Client.log "Ranvier for F#: waiting for the F# language server"
    Vs.setContext "ranvier.available" false
    Vs.setContext "ranvier.analysisOn" false

    GraphPanel.init context.extensionUri (fun format graph -> Exporter.export settings format graph |> ignore)
    Preview.init context.extensionUri current

    let statusBar = new StatusBar.StatusBar(fun () -> settings.StatusBar)
    Vs.keep context statusBar

    let lensesChanged = Exports.EventEmitter<obj>()
    let previewLensesChanged = Exports.EventEmitter<obj>()

    // Always registered: ranvier.treeView.enabled shows or hides the view (its when clause), and the tree asks for
    // nothing while it is hidden
    Vs.keep context (Tree.create current)

    Vs.keep context (Providers.codeActions (fun () -> settings.CodeActions))
    Vs.keep context (Providers.codeLenses current lensesChanged)
    Vs.keep context (Providers.previewLenses current previewLensesChanged)
    Vs.keep context (Providers.hovers current)

    command context "ranvier.graph.show" (fun args -> showGraph settings.DefaultScope args)
    command context "ranvier.graph.showFile" (showGraph "file")
    command context "ranvier.graph.showProject" (showGraph "project")
    command context "ranvier.graph.showWorkspace" (showGraph "workspace")
    command context "ranvier.graph.focus" focus
    command context "ranvier.node.details" details
    command context "ranvier.graph.export" (fun _ -> export ())
    command context "ranvier.hazards.show" (fun _ -> Pickers.hazards ())

    command context "ranvier.graph.refresh" (fun _ ->
        Store.check ()
        |> Promise.map (fun _ ->
            GraphPanel.refresh ()
            Tree.refresh ()))

    command context "ranvier.analysis.toggle" (fun _ -> Hints.toggleAnalysis () |> Promise.map Store.poke)
    command context "ranvier.hints.configure" (fun _ -> Hints.configure ())
    command context "ranvier.hints.hold" (Hints.press "ranvier.hold")
    command context "ranvier.hints.toggle" (Hints.press "ranvier.toggle")
    command context "ranvier.showLog" (sync (fun () -> output.show (true)))

    command context "ranvier.reveal" (fun args ->
        if args.Length > 0 && not (isNull args[0]) then Vs.reveal (unbox<P.Range> args[0]) else Promise.lift ())

    command context "ranvier.tree.showInGraph" (fun args ->
        match (if args.Length > 0 then Tree.vertexOf args[0] else None) with
        | Some v -> GraphPanel.show (Store.keyOf "file" (string (Vs.uriOfFile v.At.file)) settings) v.Id
        | None -> Promise.lift ())

    command context "ranvier.preview.show" Preview.showCommand
    command context "ranvier.preview.pick" (fun _ -> Preview.pick ())
    command context "ranvier.preview.restart" (fun _ -> PreviewSession.restart ())
    command context "ranvier.preview.resetState" (fun _ -> Preview.resetState ())

    command context "ranvier.preview.needsCapture" (fun args ->
        if args.Length >= 2 && jsTypeof args[0] = "string" && jsTypeof args[1] = "string" then
            Preview.needsCapture (string args[0]) (string args[1])
        else
            Promise.lift ())

    // What the server's answers feed. The preview lens asks again too: a server that has just started answers it, and
    // may have the preview commands a server seen before lacked.
    Store.onChanged (fun () ->
        GraphPanel.refresh ()
        Tree.refresh ()
        statusBar.Update()
        lensesChanged.fire null
        Client.forgetPreview ()
        previewLensesChanged.fire null)
    |> Vs.keep context

    let pokeOnType, _ = Vs.debounce (fun () -> settings.RefreshDelay) Store.poke

    Vs.on Exports.workspace.onDidSaveTextDocument (fun document ->
        PreviewSession.saved document

        if Vs.isFSharp document && settings.AutoRefresh = "onSave" then
            Store.poke ())
    |> Vs.keep context

    Vs.on Exports.workspace.onDidChangeTextDocument (fun change ->
        if Vs.isFSharp change.document && settings.AutoRefresh = "onType" && change.contentChanges.Length > 0 then
            pokeOnType ())
    |> Vs.keep context

    Vs.on Exports.window.onDidChangeActiveTextEditor (fun _ ->
        statusBar.Update()
        Tree.refresh ())
    |> Vs.keep context

    let updateBar, _ = Vs.debounce (fun () -> 250) statusBar.Update
    Vs.on Exports.languages.onDidChangeDiagnostics (fun _ -> updateBar ()) |> Vs.keep context

    // The cursor-follow runs only behind its setting and while the graph view shows
    let follow, _ =
        Vs.debounce (fun () -> 150) (fun () ->
            match Vs.activeFSharpEditor (), GraphPanel.currentKey () with
            | Some editor, Some key when GraphPanel.isVisible () ->
                let line, column = Vs.protocolPosition editor.selection.active

                Store.decodedGraph key { Writes = settings.ShowWrites; Fields = settings.ShowFields }
                |> Promise.iter (fun graph ->
                    match graph |> Option.bind (fun g -> vertexAt g editor.document.uri.fsPath line column) with
                    | Some v -> GraphPanel.select v.Id
                    | None -> ())
            | _ -> ())

    Vs.on Exports.window.onDidChangeTextEditorSelection (fun e ->
        if settings.FollowCursor && Vs.isFSharp e.textEditor.document && GraphPanel.isVisible () then
            follow ())
    |> Vs.keep context

    Vs.on Exports.workspace.onDidChangeConfiguration (fun e ->
        if e.affectsConfiguration "ranvier.preview.target" then
            PreviewSession.targetSettingChanged ()

        if e.affectsConfiguration "ranvier" then
            settings <- Settings.read ()
            Client.setTrace settings.Trace
            GraphPanel.reconfigure settings
            statusBar.Update()
            Tree.refresh ()
            lensesChanged.fire null
            previewLensesChanged.fire null

        if e.affectsConfiguration "FSharp.ranvierAnalysis" then
            Store.poke ())
    |> Vs.keep context

    discover 0

/// VS Code waits for the promise: closing it leaves no preview host running
let deactivate () : JS.Promise<unit> = PreviewHost.stopAll ()
