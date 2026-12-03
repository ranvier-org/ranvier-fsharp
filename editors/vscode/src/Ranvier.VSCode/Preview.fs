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

/// The workspace folder holding the file, else the first one
let private rootOf (uri: string) : Uri option =
    let holding: obj = emitJsExpr (Exports.workspace, Uri.parse uri) "$0.getWorkspaceFolder($1)"

    let folder: obj =
        if isNull holding then
            emitJsExpr Exports.workspace "($0.workspaceFolders || [])[0]"
        else
            holding

    if isNull folder then None else Some(unbox<Uri> folder?uri)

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

/// ranvier.preview.resetState: the host sets every knob back to its generated value
let resetState () : JS.Promise<unit> =
    if not (PreviewSession.toHost {| t = "reset" |}) then
        Vs.info "No preview is open."

    Promise.lift ()

/// The tags of the protocol's own input requests, which the panel sends and the host takes unchanged
let private isInput (t: string) : bool =
    match t with
    | "mouse"
    | "wheel"
    | "key"
    | "focus"
    | "compose"
    | "paste"
    | "drawn"
    | "repaint" -> true
    | _ -> false

/// What the panel asks of the open preview
let private fromPanel (message: FromPanel) : unit =
    match message.tag with
    | "set" when not (isNull message.path) && not (isNull message.value) ->
        PreviewSession.toHost {| t = "set"; path = message.path; value = message.value |} |> ignore
    | "reset" -> PreviewSession.toHost {| t = "reset" |} |> ignore
    | "resize" when message.width > 0 && message.height > 0 ->
        PreviewSession.resize message.width message.height (if message.scale > 0. then message.scale else 1.)
    | "front" -> PreviewSession.toHost {| t = "front" |} |> ignore
    | _ when isInput message.t -> PreviewSession.input (box message)
    | _ when message.t = "target" && (message.target = "panel" || message.target = "native") ->
        PreviewSession.setTarget message.target
        |> Promise.catch (fun error -> Vs.warn $"The preview host did not restart: {Node.errorText (box error)}")
        |> ignore
    | "restart" ->
        PreviewSession.restart ()
        |> Promise.catch (fun error -> Vs.warn $"The preview host did not restart: {Node.errorText (box error)}")
        |> ignore
    | "reveal" when not (isNull message.file) ->
        let line = max 1 message.line
        let column = max 0 message.column

        Vs.reveal
            {| file = message.file
               line = line
               column = column
               endLine = line
               endColumn = column |}
        |> Promise.catch (fun error -> Vs.warn $"{message.file} could not be opened: {Node.errorText (box error)}")
        |> ignore
    | _ -> ()

/// Writes the harness and the props file of the component, then opens it: in the open preview's host when it is the
/// project's and runs (or is starting), else in a host started now. The session of another project ends, and its host
/// stops.
let private start (uri: string) (c: PP.Component) (project: PP.Project) : JS.Promise<unit> =
    promise {
        let s = PreviewSession.settings ()

        match rootOf uri, PreviewHarness.frameworkProblem project with
        | None, _ -> Vs.warn "Open the project's folder first: the preview's files go under it, in .ionide/ranvier/preview."
        | _, Some problem -> Vs.warn problem
        | Some root, None ->
            let! table = PreviewSession.hostTable ()

            match PreviewHarness.hostVersions project s.PreviewHostVersion table with
            | Error message -> Vs.warn message
            | Ok versions ->
                if versions.note <> "" then
                    Client.log $"[preview] {versions.note}"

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
                    let propsFile = PreviewSession.propsFileOf folder c.key

                    // Only the host of the open preview takes an `open`: one left by a closed panel may be on its way out
                    let reuse =
                        match PreviewSession.current () with
                        | Some old ->
                            obj.ReferenceEquals(old.Host, host)
                            && (host.State = "running" || host.State = "starting" || host.State = "building")
                        | None -> false

                    // A host that runs keeps the surface it started with
                    if not reuse then
                        PreviewSession.prepare host versions.hmr

                    PreviewSession.start uri c.key c.label project root folder host answer.hash versions.hmr
                    |> ignore
                    PreviewPanel.show c.label fromPanel PreviewSession.close

                    PreviewPanel.post
                        {| toPanel "component" with
                            key = c.key
                            label = c.label
                            target = (if host.Panel then "panel" else "native")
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
        match PreviewHarness.keyProblem c.key with
        | Some why ->
            Vs.warn $"{c.label} cannot be previewed: its key {c.key} cannot name its props file, since {why}."
            Promise.lift ()
        | None -> start uri c list.project

/// The file's components from the server, or None after saying why there are none: a server without the preview
/// commands is asked nothing, and the warning names the release that has them
let private listOf (uri: string) (scope: string) : JS.Promise<PP.ListAnswer option> =
    Client.checkPreview ()
    |> Promise.bind (fun known ->
        if not known then
            Vs.warn Client.previewMissing
            Promise.lift None
        else
            Client.previewList uri scope
            |> Promise.map (fun answer ->
                match answer with
                | Ok(Some list) -> Some list
                | Ok None ->
                    Vs.info "The F# language server has no project holding this file, so it has no component to preview."
                    None
                | Error reason ->
                    Vs.warn $"ranvier.preview.list failed: {reason}"
                    None))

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
    PreviewSession.init extensionUri current
    PreviewPanel.init extensionUri
