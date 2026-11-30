/// The webview's side of the messages (Messages): VS Code's webview API, and the window's message event
module Ranvier.VSCode.Webview.Host

open Fable.Core
open Fable.Core.JsInterop
open Ranvier.VSCode.Messages

module P = Rfs.GraphProtocol

/// The global VS Code defines in a webview; Xantham's bindings of @types/vscode-webview give its type but not the
/// global itself
[<Global("acquireVsCodeApi")>]
let private acquireVsCodeApi () : VscodeWebview.WebviewApi<obj> = jsNative

let private api = lazy (acquireVsCodeApi ())

let post (message: FromView) : unit = api.Value.postMessage (box message)

let reveal (at: P.Range) = post {| fromView "reveal" with at = at |}

let requestDetails (id: string) (kind: string) (at: P.Range) =
    post {| fromView "details" with id = id; kind = kind; at = at |}

/// What the view keeps across a reload of the webview: the selection, the search and the hidden kinds
type Saved =
    {| selected: string
       search: string
       hidden: string[] |}

let saved () : Saved option =
    match api.Value.getState () with
    | Some state when not (isNull state) -> Some(unbox state)
    | _ -> None

let save (state: Saved) : unit = api.Value.setState (box state) |> ignore

/// Runs `handler` with each message the host posts
let listen (handler: ToView -> unit) : unit =
    emitJsStatement handler "window.addEventListener('message', e => $0(e.data))"
