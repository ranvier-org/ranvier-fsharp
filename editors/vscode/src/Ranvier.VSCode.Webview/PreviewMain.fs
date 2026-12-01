/// Mounts the preview panel into the page's #app, then tells the extension it is ready
module Ranvier.VSCode.Webview.PreviewMain

open Fable.Core
open global.Ranvier
open Ranvier.View
open Ranvier.View.Dom

[<Global "document">]
let private document: Ranvier.Dom.Document = jsNative

let private graph = new Graph()

let private host =
    document.getElementById "app" |> Option.ofObj |> Option.defaultWith (fun () -> failwith "the page has no #app")

let private report (errors: exn list) =
    for error in errors do
        JS.console.error ("Ranvier preview panel", error)

let mounted =
    Mounting.mount graph None report host None (fun context -> Program.run (Component.render PreviewApp.app ()) context.Backend)

PreviewApp.post (Ranvier.VSCode.PreviewMessages.fromPanel "ready")
