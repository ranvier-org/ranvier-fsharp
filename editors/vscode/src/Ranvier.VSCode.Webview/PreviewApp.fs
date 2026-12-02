/// The preview panel: a Ranvier.View component. Signals hold what the extension posted (PreviewMessages.ToPanel); the
/// toolbar, the status line, the props sidebar and the log drawer read them, and each edit posts back (FromPanel).
module Ranvier.VSCode.Webview.PreviewApp

open System
open System.Collections.Generic
open Fable.Core
open Fable.Core.JsInterop
open global.Ranvier
open Ranvier.View
open Ranvier.View.Dsl
open Ranvier.VSCode
open Ranvier.VSCode.PreviewMessages

module W = Ranvier.View.Preview.Protocol
module P = Rfs.PreviewProtocol

// The extension's side

/// The global VS Code defines in a webview; it may be called once per page
[<Global("acquireVsCodeApi")>]
let private acquireVsCodeApi () : VscodeWebview.WebviewApi<obj> = jsNative

let private api = lazy (acquireVsCodeApi ())

let post (message: FromPanel) : unit = api.Value.postMessage (box message)

let private reveal (file: string) (line: int) (column: int) =
    post {| fromPanel "reveal" with file = file; line = line; column = column |}

/// Runs `handler` with each message the extension posts
let private listen (handler: ToPanel -> unit) : unit =
    emitJsStatement handler "window.addEventListener('message', e => $0(e.data))"

/// What the panel keeps across a reload of the webview: the viewport preset chosen
type private Saved = {| viewport: string |}

let private savedViewport () : string =
    match api.Value.getState () with
    | Some state when not (isNull state) && not (isNull (unbox<Saved> state).viewport) -> (unbox<Saved> state).viewport
    | _ -> ""

// Knob values: JSON text

let private trimmed (text: string) = if isNull text then "" else text.Trim()

let private parseJson (text: string) : obj =
    emitJsExpr text "(() => { try { return JSON.parse($0); } catch (e) { return undefined; } })()"

let private isJson (text: string) : bool =
    emitJsExpr text "(() => { try { JSON.parse($0); return true; } catch (e) { return false; } })()"

let private quote (text: string) : string = emitJsExpr text "JSON.stringify($0)"

/// The text a JSON string holds, else the JSON text itself
let private stringOf (json: string) : string =
    let value = parseJson json
    if jsTypeof value = "string" then unbox value else trimmed json

let private matches (pattern: string) (text: string) : bool = emitJsExpr (pattern, text) "new RegExp($0).test($1)"

/// A number knob's value as its input shows it: NaN and the infinities, sent as strings, show empty
let private numberText (json: string) : string =
    let text = trimmed json
    if text.StartsWith "\"" then "" else text

/// The JSON text of what a number input holds, or None when it is not a number of the kind
let private numberJson (kind: string) (text: string) : string option =
    let text = trimmed text
    let finite: bool = emitJsExpr text "$0 !== '' && Number.isFinite(Number($0))"

    if not finite then
        None
    elif kind = "int" then
        let n: float = emitJsExpr text "Number($0)"

        if emitJsExpr n "Number.isInteger($0)" && n >= -2147483648. && n <= 2147483647. then
            Some(if matches "^-?(0|[1-9][0-9]*)$" text then text else emitJsExpr n "String($0)")
        else
            None
    elif matches "^-?(0|[1-9][0-9]*)(\\.[0-9]+)?([eE][+-]?[0-9]+)?$" text then
        Some text
    else
        Some(emitJsExpr text "JSON.stringify(Number($0))")

/// The elements of a JSON array, each as its text; none for text that is not an array
let private elements (json: string) : string[] =
    let text = trimmed json

    if text.Length < 2 || text[0] <> '[' || text[text.Length - 1] <> ']' then
        [||]
    else
        let parts = ResizeArray<string>()
        let mutable depth = 0
        let mutable inString = false
        let mutable escaped = false
        let mutable start = 1

        for i in 1 .. text.Length - 2 do
            let c = text[i]

            if inString then
                if escaped then escaped <- false
                elif c = '\\' then escaped <- true
                elif c = '"' then inString <- false
            else
                match c with
                | '"' -> inString <- true
                | '['
                | '{' -> depth <- depth + 1
                | ']'
                | '}' -> depth <- depth - 1
                | ',' when depth = 0 ->
                    parts.Add(text.Substring(start, i - start).Trim())
                    start <- i + 1
                | _ -> ()

        let last = text.Substring(start, text.Length - 1 - start).Trim()

        if last <> "" || parts.Count > 0 then
            parts.Add last

        parts.ToArray()

let private join (parts: string[]) : string = "[" + String.concat "," parts + "]"

/// The value a new element of `kind` starts from; None for a kind with none: a `readonly` value, an unknown kind, or
/// a choice without choices
let private zero (kind: string) (choices: string[]) : string option =
    match kind with
    | "int"
    | "float"
    | "decimal" -> Some "0"
    | "string" -> Some "\"\""
    | "char" -> Some "\"a\""
    | "bool" -> Some "false"
    | "choice" when not (isNull choices) && choices.Length > 0 -> Some(quote choices[0])
    | "list" -> Some "[]"
    | "option" -> Some "null"
    | _ -> None

let private isNumber (kind: string) = kind = "int" || kind = "float" || kind = "decimal"
let private isText (kind: string) = kind = "string" || kind = "char"

/// The kinds with a control of their own; any other value is edited as JSON text
let private hasControl (kind: string) = isNumber kind || isText kind || kind = "bool" || kind = "choice"

let private fileName (path: string) : string =
    if isNull path then "" else path.Substring(max (path.LastIndexOf '/') (path.LastIndexOf '\\') + 1)

let private clock (at: float) : string =
    emitJsExpr
        at
        "(() => { const d = new Date($0), p = (n, w) => String(n).padStart(w, '0'); return p(d.getHours(), 2) + ':' + p(d.getMinutes(), 2) + ':' + p(d.getSeconds(), 2) + '.' + p(d.getMilliseconds(), 3); })()"

// The model

type LogRow =
    { Key: int
      Path: string
      Args: string[]
      At: float
      Count: int }

/// The signals: what the extension posted and what the person chose
type Shared =
    { Key: Signal<string>
      Label: Signal<string>
      Missing: Signal<P.Missing[]>
      Limit: Signal<int>
      Host: Signal<ToPanel option>
      /// The last status that is not a note on the one before it
      Status: Signal<ToPanel option>
      /// What the last note on `Status` adds to its detail: "" for none
      Note: Signal<string>
      Fault: Signal<ToPanel option>
      Knobs: Signal<W.KnobInfo[]>
      Sheets: Signal<string[]>
      Unresolved: Signal<{| name: string; reason: string |}[]>
      Log: Signal<LogRow[]>
      Paused: Signal<bool>
      Viewport: Signal<string>
      LogBox: NodeRef<Ranvier.Dom.HTMLDivElement>
      /// The value each option knob had before it was turned off
      LastSome: Dictionary<string, string>
      mutable NextLog: int }

type KnobRow = { Info: W.KnobInfo; S: Shared }

/// One control: a knob's, an option's item or a list's element
type Field =
    { Key: string
      Kind: string
      Choices: string[]
      /// JSON text
      Value: string
      Label: string
      Commit: string -> unit
      /// Removes the element from its list; None outside a list
      Remove: (unit -> unit) option }

type ChoiceRow = { Name: string; Selected: bool }

type DiagnosticRow =
    { Key: string
      Text: string
      At: (string * int * int) option }

type NoteRow = { Key: string; Text: string }

/// What the status line says: a headline, its detail, a note on it, the diagnostics and the host's output
type StatusView =
    { Text: string
      Detail: string
      Note: string
      Css: string
      Diagnostics: DiagnosticRow[]
      Output: string[]
      Restart: bool }

type App =
    { S: Shared
      Status: Memo<StatusView>
      Rows: Memo<KnobRow[]> }

/// Sets a knob: shown at once, and posted to the extension
let private setKnob (s: Shared) (path: string) (value: string) : unit =
    s.Knobs.Value <- s.Knobs.Value |> Array.map (fun k -> if k.path = path then {| k with value = value |} else k)
    post {| fromPanel "set" with path = path; value = value |}

let private itemOf (k: W.KnobInfo) = if isNull k.item then "json" else k.item

let private fieldsOf (s: Shared) (k: W.KnobInfo) : Field[] =
    let set = setKnob s k.path

    match k.kind with
    | "readonly" -> [||]
    | "option" when trimmed k.value = "null" -> [||]
    | "option" ->
        [| { Key = k.path + "?"
             Kind = itemOf k
             Choices = k.choices
             Value = k.value
             Label = k.label
             Commit = set
             Remove = None } |]
    | "list" ->
        let parts = elements k.value

        [| for i in 0 .. parts.Length - 1 ->
               { Key = $"{k.path}#{i}"
                 Kind = itemOf k
                 Choices = k.choices
                 Value = parts[i]
                 Label = $"{k.label} {i + 1}"
                 Commit = fun value -> set (join (Array.updateAt i value parts))
                 Remove = Some(fun () -> set (join (Array.removeAt i parts))) } |]
    | kind ->
        [| { Key = k.path
             Kind = kind
             Choices = k.choices
             Value = k.value
             Label = k.label
             Commit = set
             Remove = None } |]

let private appendLog (s: Shared) (message: ToPanel) : LogRow[] =
    let args = if isNull message.args then [||] else message.args
    let rows = s.Log.Value

    match Array.tryLast rows with
    | Some last when last.Path = message.path && last.Args = args ->
        Array.updateAt (rows.Length - 1) { last with Count = last.Count + 1; At = message.at } rows
    | _ ->
        s.NextLog <- s.NextLog + 1

        let added =
            Array.append
                rows
                [| { Key = s.NextLog
                     Path = message.path
                     Args = args
                     At = message.at
                     Count = 1 } |]

        let limit = max 1 s.Limit.Value
        if added.Length > limit then Array.sub added (added.Length - limit) limit else added

let private callText (row: LogRow) =
    if row.Args.Length = 0 then row.Path else row.Path + " " + String.concat " " row.Args

/// What an applied status says: the reload path its detail starts with, and the time. An open's headline is the part
/// that says `opened <key> ...`, up to the next `;`, wherever it is in the detail (0.2.0 can put `eval N props files;`
/// first, and the fixed host puts notes after it); the rest of the detail stays the detail.
let private appliedText (ms: string) (detail: string) : string * string =
    let detail = if isNull detail then "" else detail
    let colon = detail.IndexOf ": "
    let path, rest = if colon > 0 then detail.Substring(0, colon), detail.Substring(colon + 2) else "", detail
    let opened = rest.IndexOf "opened "

    match path with
    | "patch" -> $"Patched in {ms} ms", rest
    | "remount" -> $"Remounted in {ms} ms", rest
    | "open" when opened = 0 || (opened > 0 && (rest[opened - 1] = ' ' || rest[opened - 1] = ';')) ->
        let from = rest.Substring opened
        let semi = from.IndexOf ';'
        let headline = if semi < 0 then from else from.Substring(0, semi)
        let after = if semi < 0 then "" else from.Substring(semi + 1)
        let before = rest.Substring(0, opened)
        let trim (part: string) = part.Trim().TrimStart([| ';'; ' ' |]).TrimEnd([| ';'; ' ' |])

        let others =
            [ trim before; trim after ] |> List.filter (fun part -> part <> "") |> String.concat "; "

        "Opened " + headline.Substring(7).Trim(), others
    | _ -> $"Applied in {ms} ms", detail

/// The rows of a status's diagnostics: a link for an entry with a position, else its text
let private diagnosticRows (diagnostics: string[]) : DiagnosticRow[] =
    [| for i, entry in Array.indexed (if isNull diagnostics then [||] else diagnostics) ->
           match PreviewWire.diagnosticAt entry with
           | Some((file, _, _) as at) ->
               { Key = $"{i}"
                 Text = fileName file + entry.Substring file.Length
                 At = Some at }
           | None -> { Key = $"{i}"; Text = entry; At = None } |]

let private statusOf (s: Shared) : StatusView =
    let view text detail css =
        { Text = text
          Detail = (if isNull detail then "" else detail)
          Note = ""
          Css = css
          Diagnostics = [||]
          Output = [||]
          Restart = false }

    let output (h: ToPanel) = if isNull h.output then [||] else h.output

    match s.Host.Value with
    | Some h when h.state = "building" -> view "Building the preview host…" (output h |> Array.tryLast |> Option.toObj) "busy"
    | Some h when h.state = "starting" -> view "Starting the preview host…" (output h |> Array.tryLast |> Option.toObj) "busy"
    | Some h when h.state = "failed" ->
        { view "The preview host failed" h.detail "failed" with
            Output = output h
            Restart = true }
    | Some h when h.state = "stopped" ->
        { view "The preview host stopped" h.detail "stopped" with
            Output = output h
            Restart = true }
    | host ->
        match s.Status.Value with
        | None -> view (if host.IsNone then "Starting the preview…" else "Waiting for the host…") "" "busy"
        | Some status ->
            let ms = string (Math.Round status.ms)
            // The diagnostics are listed: a detail that repeats their text (Hmr 0.2.0's) shows the rest alone
            let detail = PreviewWire.detailBeside status.detail status.diagnostics

            let shown =
                match status.state with
                | "ready" -> view "Ready" detail "ready"
                | "applied" ->
                    let text, rest = appliedText ms detail
                    view text rest "applied"
                | "failed" -> view "Failed" detail "failed"
                | "waiting" -> view "Waiting" detail "waiting"
                | "restarting" -> view "Restarting the host" detail "busy"
                | other -> view other detail ""

            { shown with
                Note = s.Note.Value
                Diagnostics = diagnosticRows status.diagnostics }

let create (_: Setup) () : App =
    let s =
        { Key = createSignal null
          Label = createSignal ""
          Missing = createSignal [||]
          Limit = createSignal 500
          Host = createSignal None
          Status = createSignal None
          Note = createSignal ""
          Fault = createSignal None
          Knobs = createSignal [||]
          Sheets = createSignal [||]
          Unresolved = createSignal [||]
          Log = createSignal [||]
          Paused = createSignal false
          Viewport = createSignal (savedViewport ())
          LogBox = NodeRef.create ()
          LastSome = Dictionary()
          NextLog = 0 }

    let app =
        { S = s
          Status = createMemo (fun _ -> statusOf s)
          Rows = createMemo (fun _ -> s.Knobs.Value |> Array.map (fun k -> { Info = k; S = s })) }

    // The newest call in view
    createEffect (fun () ->
        if s.Log.Value.Length > 0 then
            JS.setTimeout
                (fun () ->
                    match s.LogBox.Current with
                    | Some rows -> emitJsStatement rows "$0.scrollTop = $0.scrollHeight"
                    | None -> ())
                0
            |> ignore)
    |> ignore

    // The extension's messages arrive outside the graph's own callbacks, so each runs with the setup's graph active
    let ambient = Graph.TryCurrent

    listen (fun message ->
        use _ =
            match ambient with
            | ValueSome graph -> graph.Activate()
            | ValueNone -> { new IDisposable with member _.Dispose() = () }

        match message.tag with
        | "component" ->
            s.LastSome.Clear()

            batch (fun () ->
                s.Key.Value <- message.key
                s.Label.Value <- (if isNull message.label then "" else message.label)
                s.Missing.Value <- (if isNull message.missing then [||] else message.missing)
                s.Limit.Value <- (if message.limit > 0 then message.limit else 500)
                s.Status.Value <- None
                s.Note.Value <- ""
                s.Fault.Value <- None
                s.Knobs.Value <- [||]
                s.Sheets.Value <- [||]
                s.Unresolved.Value <- [||]
                s.Log.Value <- [||])
        | "host" ->
            batch (fun () ->
                s.Host.Value <- Some message

                if message.state = "building" || message.state = "starting" then
                    s.Status.Value <- None
                    s.Note.Value <- ""
                    s.Fault.Value <- None)
        | "status" ->
            batch (fun () ->
                match s.Status.Value with
                // A note keeps the headline, and an applied note does not clear the fault: the window shows no more
                | Some previous when isNote previous message -> s.Note.Value <- noteOf previous message
                | _ ->
                    s.Status.Value <- Some message
                    s.Note.Value <- ""

                    if message.state = "applied" then
                        s.Fault.Value <- None)
        | "knobs" when isNull message.key || message.key = s.Key.Value ->
            batch (fun () ->
                s.Knobs.Value <- (if isNull message.items then [||] else message.items)
                s.Sheets.Value <- (if isNull message.stylesheets then [||] else message.stylesheets))
        | "knob" when not (isNull message.path) ->
            s.Knobs.Value <- s.Knobs.Value |> Array.map (fun k -> if k.path = message.path then {| k with value = message.value |} else k)
        | "unresolved" -> s.Unresolved.Value <- (if isNull message.unresolved then [||] else message.unresolved)
        | "fault" -> s.Fault.Value <- Some message
        | "log" when not s.Paused.Value -> s.Log.Value <- appendLog s message
        | "logs" ->
            let entries = if isNull message.entries then [||] else message.entries
            let limit = max 1 s.Limit.Value
            let kept = if entries.Length > limit then Array.sub entries (entries.Length - limit) limit else entries

            let rows =
                kept
                |> Array.map (fun e ->
                    s.NextLog <- s.NextLog + 1

                    { Key = s.NextLog
                      Path = e.path
                      Args = (if isNull e.args then [||] else e.args)
                      At = e.at
                      Count = max 1 e.count })

            batch (fun () ->
                s.Paused.Value <- message.paused
                s.Log.Value <- rows)
        | _ -> ())

    app

// The controls

let private inputOf (e: Ranvier.Dom.Event) = unbox<Ranvier.Dom.HTMLInputElement> e.currentTarget

let private numberInput: TemplateView<unit -> Field> =
    (input (
        input.``type`` "number",
        input.className "number",
        input.attribute ("step", fun (f: unit -> Field) -> Some(if (f ()).Kind = "int" then "1" else "any")),
        input.aria ("label", fun (f: unit -> Field) -> Some (f ()).Label),
        input.props.value (fun (f: unit -> Field) -> numberText (f ()).Value),
        input.onChange (fun (f: unit -> Field) e ->
            let field = f ()
            let element = inputOf e

            match numberJson field.Kind element.value with
            | Some json -> field.Commit json
            | None -> element.value <- numberText field.Value)
    ))
        .View

let private textInput: TemplateView<unit -> Field> =
    (input (
        input.``type`` "text",
        input.className "text",
        input.attribute ("maxlength", fun (f: unit -> Field) -> if (f ()).Kind = "char" then Some "1" else None),
        input.aria ("label", fun (f: unit -> Field) -> Some (f ()).Label),
        input.props.value (fun (f: unit -> Field) -> stringOf (f ()).Value),
        input.onChange (fun (f: unit -> Field) e ->
            let field = f ()
            let element = inputOf e

            if field.Kind = "char" && element.value.Length <> 1 then
                element.value <- stringOf field.Value
            else
                field.Commit(quote element.value))
    ))
        .View

let private checkInput: TemplateView<unit -> Field> =
    (input (
        input.``type`` "checkbox",
        input.aria ("label", fun (f: unit -> Field) -> Some (f ()).Label),
        input.props.``checked`` (fun (f: unit -> Field) -> trimmed (f ()).Value = "true"),
        input.onChange (fun (f: unit -> Field) e -> (f ()).Commit(if (inputOf e).``checked`` then "true" else "false"))
    ))
        .View

let private choiceView: TemplateView<unit -> ChoiceRow> =
    option' (
        option'.props.value (fun (c: unit -> ChoiceRow) -> (c ()).Name),
        option'.props.selected (fun (c: unit -> ChoiceRow) -> (c ()).Selected)
    ) {
        fun (c: unit -> ChoiceRow) -> (c ()).Name
    }

let private choiceSelect: TemplateView<unit -> Field> =
    select (
        select.className "choice",
        select.aria ("label", fun (f: unit -> Field) -> Some (f ()).Label),
        select.onChange (fun (f: unit -> Field) e ->
            (f ()).Commit(quote (unbox<Ranvier.Dom.HTMLSelectElement> e.currentTarget).value))
    ) {
        forEach
            (fun (c: ChoiceRow) -> c.Name)
            (fun (f: unit -> Field) ->
                let field = f ()
                let current = stringOf field.Value

                (if isNull field.Choices then [||] else field.Choices)
                |> Array.map (fun name -> { Name = name; Selected = (name = current) }))
            choiceView
    }

/// A value with no control of its own, as an option of a list or a list of options: its JSON text
let private jsonInput: TemplateView<unit -> Field> =
    (input (
        input.``type`` "text",
        input.className "json",
        input.aria ("label", fun (f: unit -> Field) -> Some (f ()).Label),
        input.attribute ("title", "JSON"),
        input.props.value (fun (f: unit -> Field) -> trimmed (f ()).Value),
        input.onChange (fun (f: unit -> Field) e ->
            let field = f ()
            let element = inputOf e

            if isJson element.value then
                field.Commit(element.value.Trim())
            else
                element.value <- trimmed field.Value)
    ))
        .View

let private fieldView: TemplateView<unit -> Field> =
    span (span.className (fun (f: unit -> Field) -> if (f ()).Remove.IsSome then "field item" else "field")) {
        show (fun (f: unit -> Field) -> isNumber (f ()).Kind) numberInput
        show (fun (f: unit -> Field) -> isText (f ()).Kind) textInput
        show (fun (f: unit -> Field) -> (f ()).Kind = "bool") checkInput
        show (fun (f: unit -> Field) -> (f ()).Kind = "choice") choiceSelect
        show (fun (f: unit -> Field) -> not (hasControl (f ()).Kind)) jsonInput

        show
            (fun (f: unit -> Field) -> (f ()).Remove.IsSome)
            (button (
                button.``type`` "button",
                button.className "remove",
                button.title "Remove this element",
                button.onClick (fun (f: unit -> Field) _ ->
                    match (f ()).Remove with
                    | Some remove -> remove ()
                    | None -> ())
             ) {
                "×"
             })
    }

/// The value an option knob turned on takes: the one it had, else its item's zero. An option of an option has none,
/// since `Some None` and `None` are both `null`.
let private someValue (r: KnobRow) : string option =
    match r.S.LastSome.TryGetValue r.Info.path with
    | true, last -> Some last
    | _ when itemOf r.Info = "option" -> None
    | _ -> zero (itemOf r.Info) r.Info.choices

let private someToggle: TemplateView<unit -> KnobRow> =
    label (label.className "some") {
        input (
            input.``type`` "checkbox",
            input.className "some",
            input.props.``checked`` (fun (row: unit -> KnobRow) -> trimmed (row ()).Info.value <> "null"),
            input.disabled (fun (row: unit -> KnobRow) ->
                let r = row ()
                trimmed r.Info.value = "null" && (someValue r).IsNone),
            input.onChange (fun (row: unit -> KnobRow) e ->
                let r = row ()
                let element = inputOf e

                if element.``checked`` then
                    match someValue r with
                    | Some value -> setKnob r.S r.Info.path value
                    | None -> element.``checked`` <- false
                else
                    r.S.LastSome[r.Info.path] <- r.Info.value
                    setKnob r.S r.Info.path "null")
        )

        span () { "Some" }
    }

let private addButton: TemplateView<unit -> KnobRow> =
    button (
        button.``type`` "button",
        button.className "add",
        button.title "Add an element",
        button.disabled (fun (row: unit -> KnobRow) -> let r = row () in (zero (itemOf r.Info) r.Info.choices).IsNone),
        button.onClick (fun (row: unit -> KnobRow) _ ->
            let r = row ()

            match zero (itemOf r.Info) r.Info.choices with
            | Some element -> setKnob r.S r.Info.path (join (Array.append (elements r.Info.value) [| element |]))
            | None -> ())
    ) {
        "+ Add"
    }

let private knobView: TemplateView<unit -> KnobRow> =
    div (
        div.className "knob",
        div.data ("path", fun (row: unit -> KnobRow) -> Some (row ()).Info.path),
        div.data ("kind", fun (row: unit -> KnobRow) -> Some (row ()).Info.kind)
    ) {
        div (div.className "name") {
            span (span.className "knob-label", span.attribute ("title", fun (row: unit -> KnobRow) -> Some (row ()).Info.path)) {
                fun (row: unit -> KnobRow) -> (row ()).Info.label
            }

            span (span.className "signal-mark", span.attribute ("title", "A signal: setting it writes the signal, and the component keeps its state")) {
                fun (row: unit -> KnobRow) -> if (row ()).Info.signal then "signal" else ""
            }
        }

        div (div.className "control") {
            show (fun (row: unit -> KnobRow) -> (row ()).Info.kind = "option") someToggle

            forEach
                (fun (f: Field) -> f.Key)
                (fun (row: unit -> KnobRow) ->
                    let r = row ()
                    fieldsOf r.S r.Info)
                fieldView

            show (fun (row: unit -> KnobRow) -> (row ()).Info.kind = "list") addButton

            show
                (fun (row: unit -> KnobRow) -> (row ()).Info.kind = "readonly")
                (span (span.className "readonly") { fun (row: unit -> KnobRow) -> (row ()).Info.value })
        }
    }

// The toolbar

let private presetOption (preset: string) : TemplateView<App> =
    option' (option'.props.value preset, option'.props.selected (fun (a: App) -> a.S.Viewport.Value = preset)) { preset }

let private sizeOf (preset: string) : (int * int) option =
    match preset.Split '×' with
    | [| w; h |] -> Some(int w, int h)
    | _ -> None

let private toolbar: TemplateView<App> =
    div (div.className "toolbar") {
        span (span.className "label") { fun (a: App) -> a.S.Label.Value }

        select (select.className "source", select.attribute ("title", "Where the props come from")) {
            option' (option'.props.value "generated") { "Generated" }
        }

        select (select.className "target", select.attribute ("title", "Where the component renders")) {
            option' (option'.props.value "native") { "Native (window)" }
        }

        select (
            select.className "viewport",
            select.attribute ("title", "The window's size"),
            select.onChange (fun (a: App) e ->
                let preset = (unbox<Ranvier.Dom.HTMLSelectElement> e.currentTarget).value
                a.S.Viewport.Value <- preset
                api.Value.setState (box {| viewport = preset |}) |> ignore

                match sizeOf preset with
                | Some(width, height) -> post {| fromPanel "resize" with width = width; height = height; scale = 1. |}
                | None -> ())
        ) {
            option' (option'.props.value "", option'.props.selected (fun (a: App) -> a.S.Viewport.Value = "")) { "Size" }
            presetOption "375×812"
            presetOption "768×1024"
            presetOption "1280×800"
        }

        div (div.className "actions") {
            button (
                button.``type`` "button",
                button.className "reset",
                button.title "Set every knob back to its generated value",
                button.onClick (fun (_: App) _ -> post (fromPanel "reset"))
            ) {
                "⟲ State"
            }

            button (
                button.``type`` "button",
                button.className "restart",
                button.title "Build and start the preview host again",
                button.onClick (fun (_: App) _ -> post (fromPanel "restart"))
            ) {
                "↻ Host"
            }
        }
    }

// The stage: the placeholder, the status line and the fault

let private diagnosticView: TemplateView<unit -> DiagnosticRow> =
    li () {
        show
            (fun (d: unit -> DiagnosticRow) -> (d ()).At.IsSome)
            (button (
                button.``type`` "button",
                button.className "link",
                button.title "Open the source",
                button.onClick (fun (d: unit -> DiagnosticRow) _ ->
                    match (d ()).At with
                    | Some(file, line, column) -> reveal file line column
                    | None -> ())
             ) {
                fun (d: unit -> DiagnosticRow) -> (d ()).Text
             })

        show (fun (d: unit -> DiagnosticRow) -> (d ()).At.IsNone) (span (span.className "prose") { fun (d: unit -> DiagnosticRow) -> (d ()).Text })
    }

let private statusLine: TemplateView<App> =
    div (div.className (fun (a: App) -> "status " + a.Status.Value.Css)) {
        p (p.className "status-line") {
            span (span.className "status-text") { fun (a: App) -> a.Status.Value.Text }
            span (span.className "status-detail") { fun (a: App) -> a.Status.Value.Detail }
        }

        show (fun (a: App) -> a.Status.Value.Note <> "") (p (p.className "status-note") { fun (a: App) -> a.Status.Value.Note })

        ul (ul.className "diagnostics") { forEach (fun (d: DiagnosticRow) -> d.Key + d.Text) (fun (a: App) -> a.Status.Value.Diagnostics) diagnosticView }

        show (fun (a: App) -> a.Status.Value.Output.Length > 0) (pre (pre.className "output") { fun (a: App) -> String.concat "\n" a.Status.Value.Output })

        show
            (fun (a: App) -> a.Status.Value.Restart)
            (button (button.``type`` "button", button.className "restart-host", button.onClick (fun (_: App) _ -> post (fromPanel "restart"))) {
                "Restart the host"
             })
    }

let private faultPath (a: App) =
    match a.S.Fault.Value with
    | Some f -> f.path
    | None -> null

let private faultView: TemplateView<App> =
    div (div.className "fault") {
        pre (pre.className "fault-message") {
            fun (a: App) ->
                match a.S.Fault.Value with
                | Some f -> f.message
                | None -> ""
        }

        show
            (fun (a: App) -> not (isNull (faultPath a)))
            (button (button.``type`` "button", button.className "link", button.onClick (fun (a: App) _ -> reveal (faultPath a) 1 0)) {
                fun (a: App) -> $"Open {fileName (faultPath a)}"
             })
    }

let private noteView: TemplateView<unit -> NoteRow> = li () { fun (n: unit -> NoteRow) -> (n ()).Text }

let private stage: TemplateView<App> =
    section (section.className "stage") {
        div (div.className "placeholder") {
            p () { "Rendering in its own window" }

            button (button.``type`` "button", button.className "front", button.onClick (fun (_: App) _ -> post (fromPanel "front"))) {
                "Bring to front"
            }
        }

        statusLine
        show (fun (a: App) -> a.S.Fault.Value.IsSome) faultView

        ul (ul.className "missing") {
            forEach
                (fun (n: NoteRow) -> n.Key)
                (fun (a: App) ->
                    a.S.Missing.Value
                    |> Array.mapi (fun i m ->
                        { Key = string i
                          Text = $"""{(if String.IsNullOrEmpty m.path then m.typeName else m.path)} cannot be generated: {m.reason}""" }))
                noteView
        }
    }

// The props sidebar

let private props: TemplateView<App> =
    aside (aside.className "props") {
        h2 () { "Props" }
        show (fun (a: App) -> a.Rows.Value.Length = 0) (p (p.className "muted") { "No knobs yet." })
        div (div.className "knobs") { forEach (fun (r: KnobRow) -> r.Info.path + "\u0000" + r.Info.kind) (fun (a: App) -> a.Rows.Value) knobView }

        p (p.className "sheets") {
            fun (a: App) ->
                let sheets = a.S.Sheets.Value
                if sheets.Length = 0 then "" else "Stylesheets: " + String.concat ", " sheets
        }

        ul (ul.className "unresolved") {
            forEach
                (fun (n: NoteRow) -> n.Key)
                (fun (a: App) ->
                    a.S.Unresolved.Value
                    |> Array.map (fun u -> { Key = u.name; Text = $"{u.name} is not used: {u.reason}" }))
                noteView
        }
    }

// The log drawer

let private logRowView: TemplateView<unit -> LogRow> =
    div (div.className "log-row") {
        span (span.className "time") { fun (row: unit -> LogRow) -> clock (row ()).At }
        span (span.className "call") { fun (row: unit -> LogRow) -> callText (row ()) }
        span (span.className "count") { fun (row: unit -> LogRow) -> let r = row () in if r.Count > 1 then $"×{r.Count}" else "" }
    }

let private log: TemplateView<App> =
    section (section.className "log") {
        div (div.className "log-head") {
            span (span.className "log-title") { "Log" }

            span (span.className "muted") {
                fun (a: App) ->
                    let paused = if a.S.Paused.Value then " · paused" else ""
                    $"{a.S.Log.Value.Length} of {a.S.Limit.Value} kept{paused}"
            }

            button (
                button.``type`` "button",
                button.className "clear",
                button.onClick (fun (a: App) _ ->
                    a.S.Log.Value <- [||]
                    post (fromPanel "clearLog"))
            ) {
                "Clear"
            }

            button (
                button.``type`` "button",
                button.className "pause",
                button.onClick (fun (a: App) _ ->
                    let paused = not a.S.Paused.Value
                    a.S.Paused.Value <- paused
                    post (fromPanel (if paused then "pause" else "resume")))
            ) {
                fun (a: App) -> if a.S.Paused.Value then "▶ Resume" else "⏸ Pause"
            }
        }

        div (div.className "log-rows", div.ref (fun (a: App) -> a.S.LogBox)) {
            forEach (fun (r: LogRow) -> r.Key) (fun (a: App) -> a.S.Log.Value) logRowView
        }
    }

let view: TemplateView<App> =
    div (div.className "preview") {
        toolbar

        div (div.className "main") {
            stage
            props
        }

        log
    }

let app = Component.template create view
