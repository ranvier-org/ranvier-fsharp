/// The preview panel: a webview of view type `ranvier.preview` that names the component, to which the session posts
/// the panel's messages (PreviewMessages.ToPanel). A stub until it gets its script.
module Ranvier.VSCode.PreviewPanel

open Fable.Core
open Vscode
open Ranvier.VSCode.PreviewMessages

let viewType = "ranvier.preview"

let mutable private panel: WebviewPanel option = None

let private escapeHtml (text: string) : string =
    text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;")

let private stubHtml (label: string) : string =
    $"""<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline';">
<title>Preview</title>
</head>
<body style="font-family: var(--vscode-font-family); color: var(--vscode-foreground); padding: 1em;">
<p>{escapeHtml label} renders in its own window.</p>
</body>
</html>"""

let post (message: ToPanel) : unit =
    match panel with
    | Some p -> p.webview.postMessage (box message) |> ignore
    | None -> ()

/// Opens the panel on `label`, or shows it renamed; `onClosed` runs when the user closes it
let show (label: string) (onClosed: unit -> unit) : unit =
    let title = $"Preview · {label}"

    match panel with
    | Some p ->
        p.title <- title
        p.webview.html <- stubHtml label
        p.reveal (ViewColumn.Beside, true)
    | None ->
        let p =
            Exports.window.createWebviewPanel.Invoke(
                viewType,
                title,
                U2.Case2(CreateWebviewPanel.ShowOptions.Create(ViewColumn.Beside, true)),
                Some(CreateWebviewPanel.Options.Create(retainContextWhenHidden = false, enableScripts = false))
            )

        p.webview.html <- stubHtml label
        panel <- Some p

        Vs.onSignal p.onDidDispose (fun () ->
            panel <- None
            onClosed ())
        |> ignore
