/// The preview panel: a Ranvier.View component. Signals hold what the extension posted (PreviewMessages.ToPanel); the
/// toolbar, the status line, the props sidebar and the log drawer read them, and each edit posts back (FromPanel). A host
/// that renders in the panel streams its frames, which a canvas draws; the canvas's pointer and wheel, and the keys,
/// composition, paste and focus of a hidden textarea over it, go back to the host as the wire's own requests.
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

/// Posts a request of the wire's own shape, its tag in `t` (W.Mouse, W.Key, W.Drawn, ...), which the extension writes to
/// the host unchanged
let private request (message: 'T) : unit = api.Value.postMessage (box message)

let private reveal (file: string) (line: int) (column: int) =
    post {| fromPanel "reveal" with file = file; line = line; column = column |}

/// Runs `handler` with each message the extension posts
let private listen (handler: ToPanel -> unit) : unit =
    emitJsStatement handler "window.addEventListener('message', e => $0(e.data))"

/// What the extension posts in the wire's own shape, its tag in `t`: "pixels" (`data`, the whole payload of a frame) and
/// "cursor" (`cursor`, a CSS cursor name)
type private Wire = {| t: string; data: byte[]; cursor: string |}

let private devicePixelRatio () : float = emitJsExpr () "window.devicePixelRatio || 1"

/// Runs `run` before the next repaint of the page
let private nextFrame (run: unit -> unit) : unit = emitJsStatement run "requestAnimationFrame(() => $0())"

/// What the panel keeps across a reload of the webview: the size chosen, a viewport preset or "fit"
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

/// The CSS size of the frame on the canvas: its full image over its scale
type FrameSize = { Width: float; Height: float }

/// The last press on the canvas, to count clicks
type Press =
    { mutable Button: int
      mutable At: float
      mutable X: float
      mutable Y: float
      mutable Clicks: int }

/// The signals: what the extension posted and what the person chose
type Shared =
    { Key: Signal<string>
      Label: Signal<string>
      Missing: Signal<P.Missing[]>
      Limit: Signal<int>
      /// Where the component renders, as the extension started its host: "panel" or "native"
      Target: Signal<string>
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
      /// The size chosen: a preset, "fit", or "" for none
      Viewport: Signal<string>
      LogBox: NodeRef<Ranvier.Dom.HTMLDivElement>
      /// The value each option knob had before it was turned off
      LastSome: Dictionary<string, string>
      mutable NextLog: int
      /// The CSS size of the whole frame the canvas holds; None while it holds no whole frame of this host run
      Frame: Signal<FrameSize option>
      /// The host's CSS cursor over the canvas
      Cursor: Signal<string>
      Canvas: NodeRef<Ranvier.Dom.HTMLCanvasElement>
      /// The hidden textarea over the canvas, which takes the keyboard, composition and paste
      Keys: NodeRef<Ranvier.Dom.HTMLTextAreaElement>
      /// The canvas whose 2D context `Context` is
      mutable Drawing: obj
      mutable Context: obj
      /// A full frame was asked of this host run
      mutable Repainted: bool
      /// The move that waits for the next animation frame, and whether that frame is requested
      mutable Move: W.Mouse option
      mutable MoveDue: bool
      /// The canvas holds the pointer, from a press to its release
      mutable Captured: bool
      Press: Press
      /// The `code` of the paste shortcut's key while it is down, whose keyup is not forwarded; null for none
      mutable PasteKey: string
      /// A dead key was pressed: the textarea composes its accent, and the next key carries the character
      mutable Dead: bool
      /// The preview area's CSS size, floored, as Fit last measured it
      mutable Area: int * int
      /// A Fit resize is due within 100 ms
      mutable FitDue: bool
      /// The last resize posted, as `width×height@scale`
      mutable Sized: string }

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
/// first, and 0.3.0 puts notes after it); the rest of the detail stays the detail.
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

// The canvas

/// Where the component renders: the running host's surface, else the one its target starts, "panel" or "window"
let private surfaceOf (s: Shared) : string =
    match s.Host.Value with
    | Some h when not (isNull h.surface) -> h.surface
    | _ -> if s.Target.Value = "native" then "window" else "panel"

/// The size in force: a preset, "fit" (a panel's default) or "" (a window's own size; a window has no Fit)
let private sizingOf (s: Shared) : string =
    let chosen = s.Viewport.Value

    if surfaceOf s = "panel" then (if chosen = "" then "fit" else chosen)
    elif chosen = "fit" then ""
    else chosen

/// A preset's size, "375×812" as 375 and 812
let private sizeOf (preset: string) : (int * int) option =
    match preset.Split '×' with
    | [| w; h |] -> Some(int w, int h)
    | _ -> None

/// Posts `resize`: `width` by `height` CSS pixels at `scale` device pixels each
let private resize (s: Shared) (width: int) (height: int) (scale: float) : unit =
    s.Sized <- $"{width}×{height}@{scale}"
    post {| fromPanel "resize" with width = width; height = height; scale = scale |}

/// Fit: posts the preview area's last size with the device pixel ratio, 100 ms after the change that asked, so at most
/// once every 100 ms, and not when the host has that size already
let private fitSoon (s: Shared) : unit =
    if not s.FitDue then
        s.FitDue <- true

        JS.setTimeout
            (fun () ->
                s.FitDue <- false
                let width, height = s.Area
                let scale = devicePixelRatio ()

                if sizingOf s = "fit" && width > 0 && height > 0 && $"{width}×{height}@{scale}" <> s.Sized then
                    resize s width height scale)
            100
        |> ignore

/// A host that runs gets the size in force, since a new run starts at its default size: a preset's, with the device
/// pixel ratio, or Fit's once the area is known. Not again once posted: `Sized` is reset as a run starts.
let private sizeRun (s: Shared) : unit =
    match sizeOf (sizingOf s) with
    | Some(width, height) ->
        let scale = devicePixelRatio ()

        if $"{width}×{height}@{scale}" <> s.Sized then
            resize s width height scale
    | None -> if sizingOf s = "fit" then fitSoon s

/// Watches the preview area's size for Fit, and the device pixel ratio: VS Code moved to a monitor of another scale
/// resizes nothing, and Fit posts again with the new ratio. A resolution query is true for one ratio only, so each
/// change arms the query of the new one. Returns what stops watching.
let private watchArea (s: Shared) (area: Ranvier.Dom.HTMLDivElement) : unit -> unit =
    let measured (rect: {| width: float; height: float |}) =
        s.Area <- (int (Math.Floor rect.width), int (Math.Floor rect.height))
        fitSoon s

    let observer: obj =
        emitJsExpr
            (measured, area)
            "(() => { if (typeof ResizeObserver !== 'function') return null; const o = new ResizeObserver(entries => $0(entries[entries.length - 1].contentRect)); o.observe($1); return o; })()"

    let scale: obj =
        emitJsExpr
            (fun () -> fitSoon s)
            "(() => { if (typeof window.matchMedia !== 'function') return null; const w = { query: null, handler: null, stopped: false }; const arm = () => { if (w.stopped) return; w.query = window.matchMedia('(resolution: ' + Number((window.devicePixelRatio || 1).toFixed(4)) + 'dppx)'); w.handler = () => { w.query.removeEventListener('change', w.handler); arm(); $0(); }; w.query.addEventListener('change', w.handler); }; arm(); return w; })()"

    fun () ->
        if not (isNull observer) then
            emitJsStatement observer "$0.disconnect()"

        if not (isNull scale) then
            emitJsStatement scale "(() => { $0.stopped = true; $0.query.removeEventListener('change', $0.handler); })()"

/// The canvas's 2D context, made once a canvas: opaque, as the host paints onto an opaque page
let private contextOf (s: Shared) (canvas: Ranvier.Dom.HTMLCanvasElement) : obj =
    if not (obj.ReferenceEquals(s.Drawing, canvas)) then
        s.Drawing <- box canvas
        s.Context <- emitJsExpr canvas "$0.getContext('2d', { alpha: false })"

    s.Context

/// Draws a frame, the whole payload of a `pixels` message, at its rectangle, and answers it with `drawn`. The canvas's
/// backing size is the full image and its CSS size that over the scale. A frame of another size resizes the canvas
/// first, which clears it, so the canvas shows again from the next whole frame. A payload the header rejects is ignored;
/// a frame the canvas fails to take is answered all the same.
let private draw (s: Shared) (payload: byte[]) : unit =
    match W.Pixels.header payload with
    | None -> ()
    | Some h ->
        match s.Canvas.Current with
        | Some canvas ->
            let resized = int canvas.width <> h.FullWidth || int canvas.height <> h.FullHeight

            if resized then
                canvas.width <- uint32 h.FullWidth
                canvas.height <- uint32 h.FullHeight

            let context = contextOf s canvas

            let drew =
                if h.Width = 0 || h.Height = 0 then
                    true
                elif isNull context then
                    false
                else
                    try
                        // The rows are read where they lie in the payload, after its header: no copy
                        emitJsStatement
                            (context, payload, W.Pixels.HeaderSize, h.Width, h.Height, h.X, h.Y)
                            "$0.putImageData(new ImageData(new Uint8ClampedArray($1.buffer, $1.byteOffset + $2, $3 * $4 * 4), $3, $4), $5, $6)"

                        true
                    with _ ->
                        // A frame the canvas cannot take is still answered below, so the host does not wait on it
                        false

            let scale = if h.ScaleMilli > 0 then float h.ScaleMilli / 1000. else 1.
            let whole = h.X = 0 && h.Y = 0 && h.Width = h.FullWidth && h.Height = h.FullHeight

            let shown =
                if whole && drew then
                    Some
                        { Width = float h.FullWidth / scale
                          Height = float h.FullHeight / scale }
                elif resized then
                    None
                else
                    s.Frame.Value

            if shown <> s.Frame.Value then
                s.Frame.Value <- shown
        // No canvas to draw on: the frame is answered all the same, so the host does not hold back the next
        | None -> ()

        request ({| t = "drawn"; seq = h.Seq |}: W.Drawn)

let create (_: Setup) () : App =
    let s =
        { Key = createSignal null
          Label = createSignal ""
          Missing = createSignal [||]
          Limit = createSignal 500
          Target = createSignal null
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
          NextLog = 0
          Frame = createSignal None
          Cursor = createSignal "default"
          Canvas = NodeRef.create ()
          Keys = NodeRef.create ()
          Drawing = null
          Context = null
          Repainted = false
          Move = None
          MoveDue = false
          Captured = false
          Press =
            { Button = -1
              At = 0.
              X = 0.
              Y = 0.
              Clicks = 0 }
          PasteKey = null
          Dead = false
          Area = (0, 0)
          FitDue = false
          Sized = "" }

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

        let wire = unbox<Wire> (box message)

        match message.tag with
        | _ when not (isNull wire.t) ->
            match wire.t with
            | "pixels" when not (isNull wire.data) -> draw s wire.data
            | "cursor" -> s.Cursor.Value <- (if String.IsNullOrEmpty wire.cursor then "default" else wire.cursor)
            | _ -> ()
        | "component" ->
            s.LastSome.Clear()

            batch (fun () ->
                s.Key.Value <- message.key
                s.Label.Value <- (if isNull message.label then "" else message.label)
                s.Target.Value <- message.target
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
                    s.Fault.Value <- None
                    // A new host run: the canvas holds none of its frames, and the host has no size from Fit
                    s.Frame.Value <- None
                    s.Cursor.Value <- "default"
                    s.Repainted <- false
                    s.Sized <- "")

            if message.state = "running" then
                // The first size of a run posts, though the area kept its size: a host starts at its default size
                sizeRun s

            if message.state = "running" && message.surface = "panel" then
                // A canvas with no frame of this run asks for a full one, once: a webview that loads again gets one this way
                if s.Frame.Value.IsNone && not s.Repainted then
                    s.Repainted <- true
                    request ({| t = "repaint" |}: W.Repaint)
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
    option' (option'.props.value preset, option'.props.selected (fun (a: App) -> sizingOf a.S = preset)) { preset }

let private toolbar: TemplateView<App> =
    div (div.className "toolbar") {
        span (span.className "label") { fun (a: App) -> a.S.Label.Value }

        select (select.className "source", select.attribute ("title", "Where the props come from")) {
            option' (option'.props.value "generated") { "Generated" }
        }

        // A change restarts the host on the target chosen
        select (
            select.className "target",
            select.attribute ("title", "Where the component renders"),
            select.onChange (fun (a: App) e ->
                let target = (unbox<Ranvier.Dom.HTMLSelectElement> e.currentTarget).value
                a.S.Target.Value <- target
                request {| t = "target"; target = target |})
        ) {
            option' (option'.props.value "panel", option'.props.selected (fun (a: App) -> a.S.Target.Value <> "native")) { "Native (panel)" }
            option' (option'.props.value "native", option'.props.selected (fun (a: App) -> a.S.Target.Value = "native")) { "Native (window)" }
        }

        // Fit, a panel's default, follows the preview area; a preset is a fixed size. A window keeps its own size.
        select (
            select.className "viewport",
            select.attribute ("title", "The window's size"),
            select.onChange (fun (a: App) e ->
                let preset = (unbox<Ranvier.Dom.HTMLSelectElement> e.currentTarget).value
                a.S.Viewport.Value <- preset
                api.Value.setState (box {| viewport = preset |}) |> ignore

                match sizeOf preset with
                | Some(width, height) -> resize a.S width height (devicePixelRatio ())
                | None -> fitSoon a.S)
        ) {
            option' (
                option'.props.value "",
                option'.props.selected (fun (a: App) -> sizingOf a.S = ""),
                option'.attribute ("hidden", fun (a: App) -> if surfaceOf a.S = "panel" then Some "" else None)
            ) {
                "Size"
            }

            option' (
                option'.props.value "fit",
                option'.props.selected (fun (a: App) -> sizingOf a.S = "fit"),
                option'.attribute ("hidden", fun (a: App) -> if surfaceOf a.S = "panel" then None else Some "")
            ) {
                "Fit"
            }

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

// The screen: the canvas, and the textarea over it that takes the keyboard

/// The host's bits: 1 Shift, 2 Control, 4 Alt, 8 Meta
let private modifiersOf (shift: bool) (control: bool) (alt: bool) (meta: bool) : int =
    (if shift then 1 else 0)
    ||| (if control then 2 else 0)
    ||| (if alt then 4 else 0)
    ||| (if meta then 8 else 0)

let private mouseModifiers (e: Ranvier.Dom.MouseEvent) = modifiersOf e.shiftKey e.ctrlKey e.altKey e.metaKey

/// A mouse request at the pointer's offset from the canvas's top left corner, in CSS pixels
let private mouse (canvas: Ranvier.Dom.HTMLCanvasElement) (action: string) (e: Ranvier.Dom.MouseEvent) (button: int) (clicks: int) : W.Mouse =
    let rect = canvas.getBoundingClientRect ()

    {| t = "mouse"
       action = action
       x = e.clientX - rect.left
       y = e.clientY - rect.top
       button = button
       clicks = clicks
       modifiers = mouseModifiers e |}

/// The button a move holds: the first of left, middle and right that is down, else -1
let private heldButton (buttons: uint16) : int =
    let down = int buttons

    if down &&& 1 <> 0 then 0
    elif down &&& 4 <> 0 then 1
    elif down &&& 2 <> 0 then 2
    else -1

/// The click count of the press `m`: the event's `detail` where the browser counts (Chromium's pointer events say 0),
/// else counted here, one more than the last press's when it was the same button within 500 ms and 4 CSS pixels
let private clicksOf (s: Shared) (e: Ranvier.Dom.PointerEvent) (m: W.Mouse) : int =
    let at: float = emitJsExpr e "$0.timeStamp"
    let last = s.Press

    let counted =
        if last.Button = m.button && at - last.At <= 500. && abs (m.x - last.X) <= 4. && abs (m.y - last.Y) <= 4. then
            last.Clicks + 1
        else
            1

    let clicks = if e.detail > 0 then e.detail else counted
    last.Button <- m.button
    last.At <- at
    last.X <- m.x
    last.Y <- m.y
    last.Clicks <- clicks
    clicks

/// Posts the move that waits for its animation frame, before a request that must come after it
let private flushMove (s: Shared) : unit =
    match s.Move with
    | Some move ->
        s.Move <- None
        request move
    | None -> ()

/// Gives the keyboard to the textarea over the canvas
let private focusKeys (s: Shared) : unit =
    match s.Keys.Current with
    | Some keys -> emitJsStatement keys "$0.focus({ preventScroll: true })"
    | None -> ()

let private clearKeys (s: Shared) : unit =
    match s.Keys.Current with
    | Some keys -> keys.value <- ""
    | None -> ()

let private key (action: string) (e: Ranvier.Dom.KeyboardEvent) (text: string) : W.Key =
    {| t = "key"
       action = action
       key = e.key
       code = e.code
       text = text
       modifiers = modifiersOf e.shiftKey e.ctrlKey e.altKey e.metaKey
       repeat = e.repeat |}

/// A key that types its `key`: one code point, with neither Control nor Meta held, though Control+Alt (AltGr) types
let private prints (e: Ranvier.Dom.KeyboardEvent) : bool =
    let k = e.key

    let single =
        not (isNull k)
        && (k.Length = 1 || (k.Length = 2 && int k[0] >= 0xD800 && int k[0] <= 0xDBFF))

    single && not e.metaKey && (not e.ctrlKey || e.altKey)

/// A key the input method takes: it goes to the host as composition, not as keys
let private composing (e: Ranvier.Dom.KeyboardEvent) : bool = e.isComposing || e.keyCode = 229u

/// Control+V, Meta+V or Shift+Insert: the browser pastes, and the host sends the paste shortcut itself. Control+Insert,
/// a copy, is a key like any other.
let private pastes (e: Ranvier.Dom.KeyboardEvent) : bool =
    let v = (e.ctrlKey || e.metaKey) && not e.altKey && (e.code = "KeyV" || e.key = "v" || e.key = "V")

    let insert =
        e.shiftKey && not e.ctrlKey && not e.metaKey && not e.altKey && (e.code = "Insert" || e.key = "Insert")

    v || insert

/// The canvas's and the textarea's style: the frame's CSS size and the host's cursor, or hidden while the canvas holds
/// no whole frame of this host run
let private frameStyle (a: App) : string =
    match a.S.Frame.Value with
    | Some f -> $"width: {f.Width}px; height: {f.Height}px; cursor: {a.S.Cursor.Value}"
    | None -> "display: none"

let private screenCanvas: TemplateView<App> =
    canvas (
        canvas.ref (fun (a: App) -> a.S.Canvas),
        canvas.style (fun (a: App) -> frameStyle a),
        canvas.onPointerdown (fun (a: App) e ->
            let s = a.S

            match s.Canvas.Current with
            | Some c when e.button >= 0s && e.button <= 2s ->
                flushMove s
                let m = mouse c "down" e (int e.button) 0
                s.Captured <- true
                c.setPointerCapture e.pointerId
                focusKeys s
                request {| m with clicks = clicksOf s e m |}
            | _ -> ()),
        // At most one move an animation frame, the last
        canvas.onPointermove (fun (a: App) e ->
            let s = a.S

            match s.Canvas.Current with
            | Some c ->
                s.Move <- Some(mouse c "move" e (heldButton e.buttons) 0)

                if not s.MoveDue then
                    s.MoveDue <- true

                    nextFrame (fun () ->
                        s.MoveDue <- false
                        flushMove s)
            | None -> ()),
        canvas.onPointerup (fun (a: App) e ->
            let s = a.S

            match s.Canvas.Current with
            | Some c when e.button >= 0s && e.button <= 2s ->
                flushMove s
                let captured = s.Captured
                s.Captured <- false
                request (mouse c "up" e (int e.button) (if e.detail > 0 then e.detail else s.Press.Clicks))

                // A drag released outside the canvas: its pointerleave came while the pointer was captured and sent
                // nothing, so the hover would stay
                if captured then
                    let rect = c.getBoundingClientRect ()

                    if e.clientX < rect.left || e.clientX > rect.right || e.clientY < rect.top || e.clientY > rect.bottom then
                        request (mouse c "leave" e (-1) 0)
            | _ -> ()),
        canvas.onLostpointercapture (fun (a: App) _ -> a.S.Captured <- false),
        // A captured pointer leaves once released
        canvas.onPointerleave (fun (a: App) e ->
            let s = a.S

            match s.Canvas.Current with
            | Some c when not s.Captured ->
                flushMove s
                request (mouse c "leave" e (-1) 0)
            | _ -> ()),
        // The textarea keeps the focus a press gave it
        canvas.onMousedown (fun (_: App) e -> e.preventDefault ()),
        // A right press goes to the component, not to a menu
        canvas.onContextmenu (fun (_: App) e -> e.preventDefault ()),
        canvas.onWheel (fun (a: App) e ->
            e.preventDefault ()
            let s = a.S

            match s.Canvas.Current with
            | Some c ->
                flushMove s
                let rect = c.getBoundingClientRect ()

                // CSS pixels: 16 a line, the canvas's height a page
                let step =
                    match e.deltaMode with
                    | 1u -> 16.
                    | 2u -> s.Frame.Value |> Option.map (fun f -> f.Height) |> Option.defaultValue 0.
                    | _ -> 1.

                request (
                    {| t = "wheel"
                       x = e.clientX - rect.left
                       y = e.clientY - rect.top
                       dx = e.deltaX * step
                       dy = e.deltaY * step
                       modifiers = mouseModifiers e |}
                    : W.Wheel
                )
            | None -> ())
    ) {
        ()
    }

/// The keys go down, then the character a key prints, then up; an input method's go as composition, the paste
/// shortcut's as the paste, and a dead key's not at all: the key after it carries the character it composed. A
/// forwarded key's default is prevented, so the textarea stays empty and Tab keeps the focus.
let private screenKeys: TemplateView<App> =
    textarea (
        textarea.ref (fun (a: App) -> a.S.Keys),
        textarea.aria ("label", "The preview: the keys typed here go to the component"),
        textarea.attribute ("autocomplete", "off"),
        textarea.attribute ("autocorrect", "off"),
        textarea.attribute ("autocapitalize", "off"),
        textarea.attribute ("spellcheck", "false"),
        textarea.style (fun (a: App) -> frameStyle a),
        textarea.onFocus (fun (_: App) _ -> request ({| t = "focus"; focused = true |}: W.Focus)),
        textarea.onBlur (fun (_: App) _ -> request ({| t = "focus"; focused = false |}: W.Focus)),
        textarea.onKeydown (fun (a: App) e ->
            let s = a.S

            if composing e then
                ()
            elif e.key = "Dead" then
                // Neither forwarded nor prevented, so the textarea composes the accent
                s.Dead <- true
            else
                // What a dead key left in the textarea goes: this key carries the character it composed
                if s.Dead then
                    s.Dead <- false
                    clearKeys s

                if pastes e then
                    s.PasteKey <- e.code
                else
                    e.preventDefault ()
                    request (key "down" e "")

                    if prints e then
                        request (key "char" e e.key)),
        textarea.onKeyup (fun (a: App) e ->
            if composing e || e.key = "Dead" then ()
            elif not (isNull a.S.PasteKey) && e.code = a.S.PasteKey then a.S.PasteKey <- null
            else
                e.preventDefault ()
                request (key "up" e "")),
        textarea.onCompositionupdate (fun (_: App) e ->
            let text = if isNull e.data then "" else e.data
            request ({| t = "compose"; action = "update"; text = text; start = text.Length; ``end`` = text.Length |}: W.Compose)),
        textarea.onCompositionend (fun (a: App) e ->
            let text = if isNull e.data then "" else e.data
            // A composition that ends with no text was cancelled: a commit of nothing is not the host's cancel
            let action = if text = "" then "cancel" else "commit"
            request ({| t = "compose"; action = action; text = text; start = text.Length; ``end`` = text.Length |}: W.Compose)
            // An input method that composes a dead key's accent commits the character itself
            a.S.Dead <- false
            clearKeys a.S),
        textarea.onPaste (fun (a: App) e ->
            e.preventDefault ()
            let text = if isNull e.clipboardData then null else e.clipboardData.getData "text/plain"
            request ({| t = "paste"; text = (if isNull text then "" else text) |}: W.Paste)
            clearKeys a.S),
        // Text that reaches the textarea past its keys, as an emoji picker's does, is typed, and the textarea empties. A
        // dead key's accent waits for the key after it, which carries the character.
        textarea.onInput (fun (a: App) e ->
            match a.S.Keys.Current with
            | Some keys when not (unbox<Ranvier.Dom.InputEvent> e).isComposing && not a.S.Dead && keys.value <> "" ->
                let text = keys.value
                keys.value <- ""

                request (
                    {| t = "key"
                       action = "char"
                       key = text
                       code = ""
                       text = text
                       modifiers = 0
                       repeat = false |}
                    : W.Key
                )
            | _ -> ())
    ) {
        ()
    }

/// The preview area of a panel host: the canvas, sized by the frames, with Fit watching the area
let private screen: TemplateView<App> =
    div (
        div.className (fun (a: App) -> if sizingOf a.S = "fit" then "screen fit" else "screen"),
        div.mounted (fun (a: App) area -> watchArea a.S area)
    ) {
        screenCanvas
        screenKeys
    }

// The stage: the screen or the placeholder, the status line and the fault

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

/// Where a window host renders
let private placeholder: TemplateView<App> =
    div (div.className "placeholder") {
        p () { "Rendering in its own window" }

        button (button.``type`` "button", button.className "front", button.onClick (fun (_: App) _ -> post (fromPanel "front"))) {
            "Bring to front"
        }
    }

let private stage: TemplateView<App> =
    section (section.className "stage") {
        showElse (fun (a: App) -> surfaceOf a.S = "panel") screen placeholder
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
