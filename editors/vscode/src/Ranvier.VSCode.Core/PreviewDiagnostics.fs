/// Reading what the preview host sends, beyond the frames of the wire copy
module Ranvier.VSCode.PreviewWire

// At most 9 digits, so `int` cannot overflow
let private isDigits (text: string) =
    text.Length > 0 && text.Length <= 9 && text |> Seq.forall (fun c -> c >= '0' && c <= '9')

/// The file, line and column of a diagnostic entry `<full path>(<line>,<column>): <message>`, as the host sends them
/// (a 1-based line, a 0-based column), or None for a prose entry with no position.
let diagnosticAt (entry: string) : (string * int * int) option =
    let mutable found = None
    let mutable from = 0

    while found.IsNone && from < entry.Length do
        let close = entry.IndexOf("): ", from)

        if close < 0 then
            from <- entry.Length
        else
            from <- close + 1
            let open' = entry.LastIndexOf('(', close)
            let comma = if open' < 0 then -1 else entry.IndexOf(',', open')

            if open' > 0 && comma > open' && comma < close then
                let line = entry.Substring(open' + 1, comma - open' - 1)
                let column = entry.Substring(comma + 1, close - comma - 1)

                if isDigits line && isDigits column then
                    found <- Some(entry.Substring(0, open'), int line, int column)

    found

/// The file name of a path, either separator
let fileName (path: string) : string =
    if isNull path then "" else path.Substring(max (path.LastIndexOf '/') (path.LastIndexOf '\\') + 1)

/// A diagnostic entry with its file's name in place of its full path: `Counter.fs(3,4): message`; a prose entry as it is
let shortEntry (entry: string) : string =
    match diagnosticAt entry with
    | Some(file, _, _) -> fileName file + entry.Substring file.Length
    | None -> entry

/// The message of a diagnostic entry, after its position; a prose entry whole
let messageOf (entry: string) : string =
    match diagnosticAt entry with
    | Some(file, _, _) ->
        let rest = entry.Substring file.Length
        rest.Substring(rest.IndexOf "): " + 3)
    | None -> entry

/// A status's detail without the text of its diagnostics, which the panel lists: Hmr 0.2.0 joins up to three
/// diagnostics, each with its file's name, by " | ", and appends notes with "; ". What else the detail says stays; a
/// detail that holds none of them, as the fixed host's one-line detail, is returned as it is.
let detailBeside (detail: string) (diagnostics: string[]) : string =
    let detail = if isNull detail then "" else detail
    let entries = if isNull diagnostics then [||] else diagnostics |> Array.filter (fun d -> not (System.String.IsNullOrEmpty d))
    // A full entry holds its short form, so the full forms go first
    let texts = Array.append entries (Array.map shortEntry entries) |> Array.filter (fun t -> t <> "")
    let rest = texts |> Array.fold (fun (text: string) entry -> text.Replace(entry, "")) detail

    if rest = detail then
        detail
    else
        rest.Split([| " | " |], System.StringSplitOptions.None)
        |> Array.map (fun part -> part.Trim().TrimStart([| ';'; ' ' |]).TrimEnd([| ';'; ' ' |]))
        |> Array.filter (fun part -> part <> "")
        |> String.concat " | "

/// Whether a props file's failure is its preview's build throwing, not a compile error: the host's detail then says
/// `failed to build: <message>` with the message of the props file's diagnostic (the fixed host's
/// `the preview of <key> failed to build: ...`, or an open's `<key>: its preview failed to build: ...`)
let isBuildThrow (detail: string) (diagnostic: string) : bool =
    not (isNull detail)
    && not (isNull diagnostic)
    && detail.Contains("failed to build: " + messageOf diagnostic)
