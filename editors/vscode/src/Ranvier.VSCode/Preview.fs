/// The preview of Ranvier.View components, behind the lens and the commands. `show` asks the server for the component's
/// props file (ranvier.preview.generate), writes the harness and the file (PreviewHarness), then starts the project's
/// host (PreviewHost), or opens the component in the host that runs. The open preview is a session (PreviewSession),
/// shown in the panel (PreviewPanel); closing the panel ends the session and stops the host.
module Ranvier.VSCode.Preview

open Fable.Core
open Fable.Core.JsInterop
open Vscode
open Ranvier.VSCode.PreviewMessages

module PP = Rfs.PreviewProtocol

let mutable private extension: Uri option = None

let private propsFileOf (folder: Uri) (key: string) : string =
    Node.join [| folder.fsPath; "props"; key + ".fs" |]

/// The workspace folder holding the file, else the first one
let private rootOf (uri: string) : Uri option =
    let holding: obj = emitJsExpr (Exports.workspace, Uri.parse uri) "$0.getWorkspaceFolder($1)"

    let folder: obj =
        if isNull holding then
            emitJsExpr Exports.workspace "($0.workspaceFolders || [])[0]"
        else
            holding

    if isNull folder then None else Some(unbox<Uri> folder?uri)

/// The host versions table shipped with the extension (media/preview-hosts.json), or an empty one
let private hostTable () : JS.Promise<obj> =
    match extension with
    | None -> Promise.lift (createObj [])
    | Some ext ->
        emitJsExpr
            (Exports.workspace.fs, Uri.joinPath (ext, [| "media"; "preview-hosts.json" |]))
            """Promise.resolve($0.readFile($1)).then(
                b => { try { return JSON.parse(new TextDecoder().decode(b)); } catch (e) { return {}; } },
                () => ({}))"""

let private componentsOf (list: PP.ListAnswer) : PP.Component[] =
    if isNull list.components then [||] else list.components

/// What a component that needs captured props lacks, as the information message says it
let private needsText (c: PP.Component) : string =
    let missing = if isNull c.missing then [||] else c.missing

    let entries =
        [ for m in missing -> (if System.String.IsNullOrEmpty m.path then m.typeName else m.path) + ": " + m.reason ]

    if entries.IsEmpty then
        $"{c.label} needs captured props: its props cannot be generated."
    else
        $"{c.label} needs captured props, since these cannot be generated: " + String.concat "; " entries

/// ranvier.preview.restart: writes the harness again and starts a new host on the open component. Once that host is
/// ready, the props file is asked for again.
let restart () : JS.Promise<unit> =
    match PreviewSession.current () with
    | None ->
        Vs.info "No preview is open."
        Promise.lift ()
    | Some s ->
        promise {
            let! table = hostTable ()

            match PreviewHarness.hostVersions s.Project (PreviewSession.settings ()).PreviewHostVersion table with
            | Error message -> Vs.warn message
            | Ok versions ->
                let! folder = PreviewHarness.write s.Root s.Project versions
                s.Again <- true
                do! s.Host.start folder s.Project s.Key (propsFileOf folder s.Key) s.Project.cssBindings
        }

/// ranvier.preview.resetState: the host sets every knob back to its generated value
let resetState () : JS.Promise<unit> =
    match PreviewSession.current () with
    | Some s -> s.Host.send (PreviewSession.json {| t = "reset" |})
    | None -> Vs.info "No preview is open."

    Promise.lift ()

/// What the panel asks of the open preview
let private fromPanel (message: FromPanel) : unit =
    let toHost (frame: obj) =
        match PreviewSession.current () with
        | Some s -> s.Host.send (PreviewSession.json frame)
        | None -> ()

    match message.tag with
    | "set" when not (isNull message.path) && not (isNull message.value) ->
        toHost {| t = "set"; path = message.path; value = message.value |}
    | "reset" -> toHost {| t = "reset" |}
    | "resize" when message.width > 0 && message.height > 0 ->
        toHost
            {| t = "resize"
               width = message.width
               height = message.height
               scale = (if message.scale > 0. then message.scale else 1.) |}
    | "front" -> toHost {| t = "front" |}
    | "restart" ->
        restart ()
        |> Promise.catch (fun error -> Vs.warn $"The preview host did not restart: {Node.errorText (box error)}")
        |> ignore
    | "reveal" when not (isNull message.file) ->
        Vs.reveal
            {| file = message.file
               line = message.line
               column = message.column
               endLine = message.line
               endColumn = message.column |}
        |> ignore
    | _ -> ()

/// Writes the harness and the props file of the component, then opens it: in the open preview's host when it is the
/// project's and runs (or is starting), else in a host started now. The session of another project ends, and its host
/// stops.
let private start (uri: string) (c: PP.Component) (project: PP.Project) : JS.Promise<unit> =
    promise {
        let s = PreviewSession.settings ()

        match rootOf uri with
        | None -> Vs.warn "Open the project's folder first: the preview's files go under it, in .ionide/ranvier/preview."
        | Some root ->
            let! table = hostTable ()

            match PreviewHarness.hostVersions project s.PreviewHostVersion table with
            | Error message -> Vs.warn message
            | Ok versions ->
                match! PreviewSession.generate uri c.key root.fsPath with
                | Error reason -> Vs.warn $"ranvier.preview.generate failed: {reason}"
                | Ok None -> Vs.info $"The F# language server did not make the props file of {c.label}."
                | Ok(Some answer) when isNull answer.text -> Vs.info $"The props file of {c.label} cannot be made: {answer.reason}"
                | Ok(Some answer) ->
                    for sheet in (if isNull answer.stylesheets then [||] else answer.stylesheets) do
                        Client.log $"[preview] the stylesheet {sheet.name} is not used: {sheet.reason}"

                    let! folder = PreviewHarness.write root project versions
                    let! _ = PreviewHarness.writeProps folder c.key answer.text
                    let host = PreviewHost.forProject project.path
                    let propsFile = propsFileOf folder c.key

                    // Only the host of the open preview takes an `open`: one left by a closed panel may be on its way out
                    let reuse =
                        match PreviewSession.current () with
                        | Some old ->
                            obj.ReferenceEquals(old.Host, host)
                            && (host.State = "running" || host.State = "starting" || host.State = "building")
                        | None -> false

                    PreviewSession.start uri c.key c.label project root folder host answer.hash |> ignore
                    PreviewPanel.show c.label fromPanel PreviewSession.close

                    PreviewPanel.post
                        {| toPanel "component" with
                            key = c.key
                            label = c.label
                            target = s.PreviewTarget
                            missing = c.missing
                            limit = s.PreviewLogLimit |}

                    PreviewSession.unresolved answer

                    if reuse then
                        host.send (PreviewSession.json {| t = "open"; key = c.key; file = propsFile |})
                    else
                        do! host.start folder project c.key propsFile project.cssBindings
    }

/// Previews the component of the list, or says why it cannot be previewed
let private previewOf (uri: string) (list: PP.ListAnswer) (c: PP.Component) : JS.Promise<unit> =
    if c.reason = "generic" then
        Vs.info $"{c.label}: generic components are not previewable."
        Promise.lift ()
    elif not c.generatable then
        Vs.info (needsText c)
        Promise.lift ()
    else
        start uri c list.project

/// The file's components from the server, or None after saying why there are none
let private listOf (uri: string) (scope: string) : JS.Promise<PP.ListAnswer option> =
    Client.previewList uri scope
    |> Promise.map (fun answer ->
        match answer with
        | Ok(Some list) -> Some list
        | Ok None ->
            Vs.info "The F# language server has no project holding this file, so it has no component to preview."
            None
        | Error reason ->
            Vs.warn $"ranvier.preview.list failed: {reason}"
            None)

/// Previews the component `key` of the file `uri`
let show (uri: string) (key: string) : JS.Promise<unit> =
    promise {
        PreviewSession.forgetProjects ()

        match! listOf uri "file" with
        | None -> ()
        | Some list ->
            match componentsOf list |> Array.tryFind (fun c -> c.key = key) with
            | Some c -> do! previewOf uri list c
            | None -> Vs.info $"There is no previewable component {key} in this file."
    }

/// The component at the position: the last one declared at or above its line
let private atLine (components: PP.Component[]) (line: int) : PP.Component option =
    components
    |> Array.filter (fun c -> c.at.line <= line)
    |> Array.sortBy (fun c -> c.at.line, c.at.column)
    |> Array.tryLast

/// ranvier.preview.show: `[uri, key]` from the lens, else the component at the cursor of the active F# editor
let showCommand (args: obj[]) : JS.Promise<unit> =
    let isText (i: int) = args.Length > i && jsTypeof args[i] = "string"

    if isText 0 && isText 1 then
        show (string args[0]) (string args[1])
    else
        match Vs.activeFSharpEditor () with
        | None ->
            Vs.info "Put the cursor on a Ranvier.View component in an F# file first."
            Promise.lift ()
        | Some editor ->
            let uri = string editor.document.uri
            let line, _ = Vs.protocolPosition editor.selection.active
            PreviewSession.forgetProjects ()

            listOf uri "file"
            |> Promise.bind (fun list ->
                match list with
                | None -> Promise.lift ()
                | Some list ->
                    match atLine (componentsOf list) line with
                    | Some c -> previewOf uri list c
                    | None ->
                        Vs.info "There is no Ranvier.View component at or above the cursor."
                        Promise.lift ())

/// ranvier.preview.pick: a quick pick of the components of the active F# file's project
let pick () : JS.Promise<unit> =
    promise {
        match Vs.activeFSharpEditor () with
        | None -> Vs.info "Open an F# file of the project first: the list is of its project's components."
        | Some editor ->
            match! listOf (string editor.document.uri) "project" with
            | None -> ()
            | Some list ->
                let components = componentsOf list

                if components.Length = 0 then
                    Vs.info $"{list.project.name} has no Ranvier.View component."
                else
                    let items: obj[] =
                        [| for c in components ->
                               let note =
                                   if c.reason = "generic" then " · generic, not previewable"
                                   elif not c.generatable then " · needs captured props"
                                   else ""

                               box
                                   {| label = c.label
                                      description = c.key
                                      detail = $"{Graph.fileName c.at.file}:{c.at.line}{note}"
                                      key = c.key
                                      file = c.at.file |} |]

                    match! Pickers.show items $"Preview a component of {list.project.name}" with
                    | Some picked -> do! show (string (Vs.uriOfFile (string picked?file))) (string picked?key)
                    | None -> ()
    }

/// ranvier.preview.needsCapture: what the component `key` of the file lacks
let needsCapture (uri: string) (key: string) : JS.Promise<unit> =
    listOf uri "file"
    |> Promise.map (fun list ->
        match list |> Option.bind (fun l -> componentsOf l |> Array.tryFind (fun c -> c.key = key)) with
        | Some c -> Vs.info (needsText c)
        | None when list.IsSome -> Vs.info $"There is no Ranvier.View component {key} in this file."
        | None -> ())

let init (extensionUri: Uri) (current: unit -> Settings.Settings) : unit =
    extension <- Some extensionUri
    PreviewSession.init current
    PreviewPanel.init extensionUri
