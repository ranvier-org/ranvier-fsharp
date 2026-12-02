/// The server, reached through the commands it advertises: Ionide's language client registers each one as a VS Code
/// command that sends workspace/executeCommand and returns the answer. So the extension needs no connection of its own.
/// <remarks>
/// A command that is not registered means the language server is not ranvierautocomplete (0.1.9 or later), or has not
/// started yet. A null answer means the Ranvier analysis is off. Each request can be logged with its time and size.
/// </remarks>
module Ranvier.VSCode.Client

open Fable.Core
open Fable.Core.JsInterop
open Vscode

module P = Rfs.GraphProtocol
module PP = Rfs.PreviewProtocol

[<RequireQualifiedAccess>]
type Availability =
    /// Not asked yet
    | Unknown
    /// The language server does not answer the Ranvier commands
    | Missing
    /// It does, and the analysis is off
    | Off
    | On

let mutable private output: OutputChannel option = None
let mutable private tracing = false

let attach (channel: OutputChannel) (trace: bool) =
    output <- Some channel
    tracing <- trace

let setTrace (trace: bool) = tracing <- trace

let log (message: string) =
    match output with
    | Some channel -> channel.appendLine message
    | None -> ()

let private now () : float = emitJsExpr () "Date.now()"

let private sizeOf (answer: obj) : int =
    if isNull answer then 0 else emitJsExpr answer "JSON.stringify($0).length"

/// Whether the language server has registered the Ranvier graph commands
let registered () : JS.Promise<bool> =
    promise {
        let! ids = Vs.commandIds ()
        return ids |> Array.contains P.GraphCommand
    }

/// The first ranvierautocomplete release with the preview commands: 0.1.10 was released without them
[<Literal>]
let PreviewServer = "0.1.11"

/// What the preview's commands say when the language server lacks its commands
let previewMissing =
    $"The component preview needs ranvierautocomplete {PreviewServer} or later as the F# language server: the server that runs has no {PP.ListCommand} command."

let mutable private previewCommands: bool option = None

/// Asks whether the language server has registered the preview commands, and keeps the answer for `previewKnown`
let checkPreview () : JS.Promise<bool> =
    promise {
        let! ids = Vs.commandIds ()
        let known = ids |> Array.contains PP.ListCommand
        previewCommands <- Some known
        return known
    }

/// Whether the language server has the preview commands, as last asked; asked now the first time, and after
/// `forgetPreview`
let previewKnown () : JS.Promise<bool> =
    match previewCommands with
    | Some known -> Promise.lift known
    | None -> checkPreview ()

/// Forgets the answer of `checkPreview`: the language server's commands may have changed
let forgetPreview () : unit = previewCommands <- None

/// Runs a server command; Ok None for a null answer (the analysis is off), Error for a failure
let private run<'T> (command: string) (args: obj[]) : JS.Promise<Result<'T option, string>> =
    let started = now ()

    Vs.executeCommand<obj> command args
    |> Promise.map (fun answer ->
        if tracing then
            log $"{command}: {int (now () - started)} ms, {sizeOf answer} chars"

        if isNull answer then Ok None else Ok(Some(unbox<'T> answer)))
    |> Promise.catch (fun error ->
        let message: string = emitJsExpr error "String(($0 && $0.message) || $0)"
        log $"{command} failed: {message}"
        Error message)

let status () : JS.Promise<Result<P.Status option, string>> = run<P.Status> P.StatusCommand [||]

let graph (scope: string) (uri: string) (maxNodes: int) : JS.Promise<Result<P.Graph option, string>> =
    let request: P.GraphRequest =
        {| scope = scope
           uri = uri
           maxNodes = maxNodes
           noHazards = false |}

    run<P.Graph> P.GraphCommand [| box request |]

let details (kind: string) (at: P.Range) : JS.Promise<Result<P.Details option, string>> =
    let request: P.DetailsRequest = {| kind = kind; at = at |}
    run<P.Details> P.DetailsCommand [| box request |]

/// The previewable components of the file, or with scope "project" of its project's files, and the project. The server
/// answers whether the analysis is on or off: None means no loaded project holds the file, or it is a signature file.
let previewList (uri: string) (scope: string) : JS.Promise<Result<PP.ListAnswer option, string>> =
    let request: PP.ListRequest = {| uri = uri; scope = scope |}
    run<PP.ListAnswer> PP.ListCommand [| box request |]

/// The props file of the component `key` of the file, with the stylesheets as the server takes them: CSS files as
/// absolute paths, F# names as written
let previewGenerate (uri: string) (key: string) (stylesheets: string[]) : JS.Promise<Result<PP.GenerateAnswer option, string>> =
    let request: PP.GenerateRequest =
        {| uri = uri
           key = key
           stylesheets = stylesheets |}

    run<PP.GenerateAnswer> PP.GenerateCommand [| box request |]

/// ranvier.hold or ranvier.toggle, with the switches named, or every switch
let press (command: string) (switches: obj) : JS.Promise<unit> =
    let args = if isNull switches then [||] else [| switches |]
    run<obj> command args |> Promise.map ignore

/// What a status answer says of the analysis
let availabilityOf (answer: Result<P.Status option, string>) : Availability =
    match answer with
    | Ok(Some _) -> Availability.On
    | Ok None -> Availability.Off
    | Error _ -> Availability.Missing
