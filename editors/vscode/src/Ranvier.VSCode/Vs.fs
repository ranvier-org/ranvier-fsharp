/// Helpers over the Xantham-generated bindings (bindings/Vscode.fs): the places where their shape and VS Code's calling
/// convention differ, and the conversions between the server's ranges and the editor's.
module Ranvier.VSCode.Vs

open Fable.Core
open Fable.Core.JsInterop
open Vscode

module P = Rfs.GraphProtocol

/// A Thenable as the Promise VS Code returns behind it
let inline toPromise (t: Thenable<'T>) : JS.Promise<'T> = unbox t

/// Registers a command whose handler gets every argument. The binding types the handler's rest parameter as one array,
/// but VS Code spreads the arguments, so the handler is wrapped to gather them.
let registerCommand (id: string) (handler: obj[] -> obj) : Disposable =
    emitJsExpr (Exports.commands, id, handler) "$0.registerCommand($1, (...args) => $2(args))"

/// Runs a command with its arguments spread, as VS Code's executeCommand takes them
let executeCommand<'T> (id: string) (args: obj[]) : JS.Promise<'T> =
    emitJsExpr (Exports.commands, id, args) "$0.executeCommand($1, ...$2)"

/// The ids of the registered commands, internal ones left out
let commandIds () : JS.Promise<string[]> =
    toPromise (Exports.commands.getCommands (Some true))

/// Subscribes to an event; the result unsubscribes
let on (event: Event<'T>) (handler: 'T -> unit) : Disposable =
    event.Invoke(
        (fun value ->
            handler value
            null),
        None,
        None
    )

/// Subscribes to an event typed as a callback registration (onDidDispose and its kind)
let onSignal (event: System.Func<(unit -> obj), obj option, Disposable[] option, Disposable>) (handler: unit -> unit) : Disposable =
    event.Invoke(
        (fun () ->
            handler ()
            null),
        None,
        None
    )

let disposable (dispose: unit -> unit) : Disposable =
    Exports.Disposable(fun () ->
        dispose ()
        null)

/// Adds to the extension's subscriptions, disposed when it deactivates
let keep (context: ExtensionContext) (d: Disposable) : unit =
    (box context.subscriptions)?push (d) |> ignore

/// Sets a context key for when clauses
let setContext (key: string) (value: obj) : unit =
    executeCommand<obj> "setContext" [| box key; value |] |> ignore

let config (section: string) : WorkspaceConfiguration =
    Exports.workspace.getConfiguration.Invoke(Some section, None)

let setting<'T> (c: WorkspaceConfiguration) (key: string) (fallback: 'T) : 'T =
    match c.get<'T> key with
    | Some value when not (isNull (box value)) -> value
    | _ -> fallback

/// The editor's range for a protocol range: 1-based lines become 0-based
let rangeOf (r: P.Range) : Range =
    Exports.Range(float (max 0 (r.line - 1)), float (max 0 r.column), float (max 0 (r.endLine - 1)), float (max 0 r.endColumn))

let uriOfFile (file: string) : Uri = Uri.file file

let isFSharp (document: TextDocument) : bool =
    not (isNull (box document)) && document.languageId = "fsharp" && document.uri.scheme = "file"

/// The active editor when it shows an F# file
let activeFSharpEditor () : TextEditor option =
    match Exports.window.activeTextEditor with
    | Some editor when isFSharp editor.document -> Some editor
    | _ -> None

/// The editor position as the protocol's: 1-based line, 0-based column
let protocolPosition (position: Position) : int * int = int position.line + 1, int position.character

let info (message: string) : unit =
    Exports.window.showInformationMessage<string> (message, [||]) |> ignore

let warn (message: string) : unit =
    Exports.window.showWarningMessage<string> (message, [||]) |> ignore

/// Opens the file at the range, selecting it
let reveal (r: P.Range) : JS.Promise<unit> =
    promise {
        let! document = toPromise (Exports.workspace.openTextDocument (uriOfFile r.file))
        let range = rangeOf r

        let options =
            TextDocumentShowOptions.Create(selection = range, preserveFocus = false, preview = true)

        let! editor = toPromise (Exports.window.showTextDocument (document, options))
        editor.revealRange (range, TextEditorRevealType.InCenterIfOutsideViewport)
    }

/// Runs `f` once `delay ()` ms after the last call, the delay read at each call; the result cancels a pending run
let debounce (delay: unit -> int) (f: unit -> unit) : (unit -> unit) * (unit -> unit) =
    let mutable timer: obj = null

    let cancel () =
        if not (isNull timer) then
            JS.clearTimeout (unbox timer)
            timer <- null

    let call () =
        cancel ()
        timer <- box (JS.setTimeout (fun () -> timer <- null; f ()) (delay ()))

    call, cancel
