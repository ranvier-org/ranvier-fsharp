/// The status bar item while an F# file is active: the analysis state, the analysed nodes (from the last
/// ranvier.status) and the published Ranvier hazards (from the editor's diagnostics). It fetches no graph.
module Ranvier.VSCode.StatusBar

open Fable.Core
open Fable.Core.JsInterop
open Vscode

/// The Ranvier hazard diagnostics published for the workspace, by file
let hazards () : (Uri * Diagnostic[]) list =
    [ for uri, list in Exports.languages.getDiagnostics () do
          let own = list |> Array.filter (fun d -> d.source = Some "Ranvier")

          if own.Length > 0 then
              yield uri, own ]

let private plural (n: int) (one: string) (many: string) = if n = 1 then $"1 {one}" else $"{n} {many}"

type StatusBar(enabled: unit -> bool) =
    let item = Exports.window.createStatusBarItem ("ranvier.status", StatusBarAlignment.Right, 90.)

    do item.name <- Some "Ranvier"

    member _.Update() : unit =
        if not (enabled ()) || (Vs.activeFSharpEditor ()).IsNone then
            item.hide ()
        else
            match Store.current () with
            | Client.Availability.Unknown -> item.hide ()
            | Client.Availability.Missing ->
                item.text <- "$(type-hierarchy) Ranvier: no server"

                item.tooltip <-
                    Some(
                        U2.Case1
                            "The F# language server does not answer the Ranvier commands. They need ranvierautocomplete 0.1.9 or later as Ionide's server (FSharp.fsac.netCoreDllPath)."
                    )

                item.command <- Some(U2.Case2(Command.Create("Open the setting", "workbench.action.openSettings", arguments = [| box "FSharp.fsac.netCoreDllPath" |])))
                item.backgroundColor <- None
                item.show ()
            | Client.Availability.Off ->
                item.text <- "$(type-hierarchy) Ranvier off"
                item.tooltip <- Some(U2.Case1 "The Ranvier analysis is off. Click to turn it on.")
                item.command <- Some(U2.Case1 "ranvier.analysis.toggle")
                item.backgroundColor <- None
                item.show ()
            | Client.Availability.On ->
                let status = Store.status ()

                let nodes, projects, building =
                    match status with
                    | Some s ->
                        let projects = if isNull (box s.projects) then [||] else s.projects
                        projects |> Array.sumBy _.nodes, projects.Length, projects |> Array.exists (fun p -> not p.built)
                    | None -> 0, 0, false

                let found = hazards () |> List.sumBy (fun (_, list) -> list.Length)
                let warning = if found > 0 then $" $(warning) {found}" else ""
                let spin = if building then "$(sync~spin) " else ""
                item.text <- $"{spin}$(type-hierarchy) {nodes}{warning}"

                let tooltip = Exports.MarkdownString()
                tooltip.isTrusted <- Some(U2.Case1 true)

                let nodeText = plural nodes "reactive node" "reactive nodes"
                let projectText = plural projects "project" "projects"
                let hazardText = plural found "hazard" "hazards"

                tooltip.appendMarkdown (
                    $"**Ranvier analysis on**  \n{nodeText} in {projectText}"
                    + (if building then " (building)" else "")
                    + $"  \n{hazardText}  \n\n[Show the graph](command:ranvier.graph.show) · [Go to a hazard](command:ranvier.hazards.show) · [Hints…](command:ranvier.hints.configure)"
                )
                |> ignore

                item.tooltip <- Some(U2.Case2 tooltip)
                item.command <- Some(U2.Case1 "ranvier.graph.show")

                item.backgroundColor <-
                    if found > 0 then Some(Exports.ThemeColor "statusBarItem.warningBackground") else None

                item.show ()

    interface Disposable with
        member _.dispose() = item.dispose ()
