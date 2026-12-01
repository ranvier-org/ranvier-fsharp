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
