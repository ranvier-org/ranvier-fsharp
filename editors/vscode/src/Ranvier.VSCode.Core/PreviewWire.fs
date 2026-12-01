// Copied from Ranvier.View.Preview 0.1.0, Protocol.fs. Do not edit; copy again on a protocol change.
/// <summary>
/// The pipe protocol between the preview host and the editor extension: the message shapes and the framing.
/// </summary>
/// <remarks>
/// The file depends on FSharp.Core alone. The extension compiles a copy of it with Fable, so the shared code uses
/// arrays, chars and integer arithmetic only, and the .NET library calls sit under <c>#if FABLE_COMPILER</c>.
/// </remarks>
module Ranvier.View.Preview.Protocol

/// <summary>The major protocol version. A host and an extension with different majors do not talk.</summary>
[<Literal>]
let Major = 1

/// <summary>The minor protocol version. A higher minor only adds optional fields.</summary>
[<Literal>]
let Minor = 0

/// <summary>The protocol version as <c>major.minor</c>.</summary>
let version: string = "1.0"

/// <summary>The first message of the host: its protocol, process, project and view version.</summary>
type Hello =
    {|
        t: string
        protocol: string
        pid: int
        project: string
        ranvierView: string
    |}

/// <summary>
/// The host state. The host sends <c>ready</c> when its warm-up ends, and <c>applied</c>, <c>failed</c>, <c>waiting</c> or
/// <c>restarting</c> for each change it reports. <c>building</c> and <c>applying</c> are reserved for an editor's own use.
/// </summary>
/// <remarks>
/// An entry of <c>diagnostics</c> is <c>path(line,column): message</c>, with the file's full path, a 1-based line and a
/// 0-based column, as FSharp.Compiler.Service gives them. Any other entry is prose with no position, such as the note
/// that FSI did not evaluate a file the checker passed.
/// </remarks>
type Status =
    {|
        t: string
        state: string
        ms: float
        diagnostics: string[]
        detail: string
    |}

/// <summary>
/// One knob. <c>kind</c> is <c>int</c>, <c>float</c>, <c>decimal</c>, <c>string</c>, <c>bool</c>, <c>char</c>,
/// <c>choice</c>, <c>option</c>, <c>list</c> or <c>readonly</c>.
/// </summary>
/// <remarks>
/// <c>item</c> is the element kind of an <c>option</c> or a <c>list</c>, one level deep (<c>list</c> for an option of a
/// list), and null for any other kind. <c>value</c> is JSON text, except for a <c>readonly</c> knob, whose value is
/// display text in F#'s <c>%A</c> format.
/// </remarks>
type KnobInfo =
    {|
        path: string
        label: string
        kind: string
        item: string
        choices: string[]
        value: string
        readOnly: bool
        signal: bool
    |}

/// <summary>The knobs of the previewed component and the stylesheets it uses.</summary>
type Knobs =
    {|
        t: string
        key: string
        items: KnobInfo[]
        stylesheets: string[]
    |}

/// <summary>A knob value changed in the native window. <c>value</c> is JSON text.</summary>
type Knob =
    {|
        t: string
        path: string
        value: string
    |}

/// <summary>A call of a function argument knob.</summary>
type Log =
    {|
        t: string
        path: string
        args: string[]
        at: float
    |}

/// <summary>An exception the previewed component raised.</summary>
type Fault = {| t: string; message: string |}

/// <summary>
/// The extension asks the host to preview the component <c>key</c> from the props file <c>file</c>, the full path of a
/// file in the host's props folder. With an empty <c>file</c>, the host uses the file that last defined the preview of
/// <c>key</c>, else the file of that folder named <c>key</c> with <c>.fs</c> appended.
/// </summary>
type Open =
    {|
        t: string
        key: string
        file: string
    |}

/// <summary>The extension sets a knob. <c>value</c> is JSON text.</summary>
type Set =
    {|
        t: string
        path: string
        value: string
    |}

/// <summary>The extension restores knob values saved for <c>key</c>.</summary>
type Restore =
    {|
        t: string
        key: string
        values: {| path: string; value: string |}[]
    |}

/// <summary>The extension resets the knobs to their defaults.</summary>
type Reset = {| t: string |}

/// <summary>The extension sizes the preview surface in logical pixels at <c>scale</c>.</summary>
type Resize =
    {|
        t: string
        width: int
        height: int
        scale: float
    |}

/// <summary>The extension raises the native window.</summary>
type Front = {| t: string |}

/// <summary>The extension closes the host.</summary>
type Close = {| t: string |}

/// <summary>The largest payload of a frame, 64 MiB.</summary>
[<Literal>]
let MaxPayload = 67108864

/// <summary>The bytes before a payload: a 4-byte little-endian length and 1 byte of kind.</summary>
[<Literal>]
let HeaderSize = 5

#if FABLE_COMPILER
let private invalid (message: string) : 'a =
    failwith message

let private utf8Encode (text: string) : byte[] =
    // At most 3 bytes per UTF-16 unit: a surrogate pair is 2 units and 4 bytes.
    let bytes: byte[] = Array.zeroCreate (text.Length * 3)
    let mutable n = 0
    let mutable i = 0

    while i < text.Length do
        let unit = int text.[i]
        i <- i + 1

        let codePoint =
            if
                unit >= 0xD800
                && unit <= 0xDBFF
                && i < text.Length
                && int text.[i] >= 0xDC00
                && int text.[i] <= 0xDFFF
            then
                let low = int text.[i]
                i <- i + 1

                0x10000
                + ((unit - 0xD800) <<< 10)
                + (low - 0xDC00)
            elif unit >= 0xD800 && unit <= 0xDFFF then
                0xFFFD
            else
                unit

        if codePoint < 0x80 then
            bytes.[n] <- byte codePoint
            n <- n + 1
        elif codePoint < 0x800 then
            bytes.[n] <- byte (0xC0 ||| (codePoint >>> 6))
            bytes.[n + 1] <- byte (0x80 ||| (codePoint &&& 0x3F))
            n <- n + 2
        elif codePoint < 0x10000 then
            bytes.[n] <- byte (0xE0 ||| (codePoint >>> 12))
            bytes.[n + 1] <- byte (0x80 ||| ((codePoint >>> 6) &&& 0x3F))
            bytes.[n + 2] <- byte (0x80 ||| (codePoint &&& 0x3F))
            n <- n + 3
        else
            bytes.[n] <- byte (0xF0 ||| (codePoint >>> 18))
            bytes.[n + 1] <- byte (0x80 ||| ((codePoint >>> 12) &&& 0x3F))
            bytes.[n + 2] <- byte (0x80 ||| ((codePoint >>> 6) &&& 0x3F))
            bytes.[n + 3] <- byte (0x80 ||| (codePoint &&& 0x3F))
            n <- n + 4

    Array.sub bytes 0 n

let private utf8Decode (bytes: byte[]) : string =
    // Each byte yields at most 1 UTF-16 unit: a 4-byte sequence yields 2.
    let units: char[] = Array.zeroCreate bytes.Length
    let mutable n = 0
    let mutable i = 0

    while i < bytes.Length do
        let lead = int bytes.[i]

        if lead < 0x80 then
            units.[n] <- char lead
            n <- n + 1
            i <- i + 1
        else
            let need =
                if lead >= 0xC2 && lead <= 0xDF then 1
                elif lead >= 0xE0 && lead <= 0xEF then 2
                elif lead >= 0xF0 && lead <= 0xF4 then 3
                else 0

            if need = 0 then
                units.[n] <- char 0xFFFD
                n <- n + 1
                i <- i + 1
            else
                let mutable codePoint =
                    if need = 1 then lead &&& 0x1F
                    elif need = 2 then lead &&& 0x0F
                    else lead &&& 0x07

                let mutable taken = 0

                while taken < need
                      && i + 1 + taken < bytes.Length
                      && (int bytes.[i + 1 + taken] &&& 0xC0) = 0x80 do
                    codePoint <-
                        (codePoint <<< 6)
                        ||| (int bytes.[i + 1 + taken] &&& 0x3F)

                    taken <- taken + 1

                let least =
                    if need = 1 then 0x80
                    elif need = 2 then 0x800
                    else 0x10000

                if
                    taken < need
                    || codePoint < least
                    || codePoint > 0x10FFFF
                    || (codePoint >= 0xD800 && codePoint <= 0xDFFF)
                then
                    units.[n] <- char 0xFFFD
                    n <- n + 1
                    i <- i + 1 + taken
                elif codePoint >= 0x10000 then
                    let offset = codePoint - 0x10000
                    units.[n] <- char (0xD800 + (offset >>> 10))
                    units.[n + 1] <- char (0xDC00 + (offset &&& 0x3FF))
                    n <- n + 2
                    i <- i + 1 + need
                else
                    units.[n] <- char codePoint
                    n <- n + 1
                    i <- i + 1 + need

    String.init n (fun k -> string units.[k])
#else
let private invalid (message: string) : 'a =
    raise (System.IO.InvalidDataException message)

let private utf8Encode (text: string) : byte[] =
    System.Text.Encoding.UTF8.GetBytes text

let private utf8Decode (bytes: byte[]) : string =
    System.Text.Encoding.UTF8.GetString bytes
#endif

/// <summary>A frame of the pipe: a JSON message or a binary payload.</summary>
type Frame =
    | Json of string
    | Binary of byte[]

/// <summary>Frame encoding.</summary>
[<RequireQualifiedAccess>]
module Frame =
    /// <summary>The bytes of a frame: the length of the payload, the kind, then the payload.</summary>
    /// <exception cref="T:System.IO.InvalidDataException">The payload is over 64 MiB (Fable: a failure).</exception>
    let encode (frame: Frame) : byte[] =
        let kind, payload =
            match frame with
            | Json text -> 0uy, utf8Encode text
            | Binary bytes -> 1uy, bytes

        let length = payload.Length

        if length > MaxPayload then
            invalid "A frame payload is over 64 MiB."

        let bytes: byte[] = Array.zeroCreate (HeaderSize + length)
        bytes.[0] <- byte (length &&& 0xFF)
        bytes.[1] <- byte ((length >>> 8) &&& 0xFF)
        bytes.[2] <- byte ((length >>> 16) &&& 0xFF)
        bytes.[3] <- byte ((length >>> 24) &&& 0xFF)
        bytes.[4] <- kind
        Array.blit payload 0 bytes HeaderSize length
        bytes

/// <summary>Assembles frames from the chunks a stream delivers.</summary>
/// <remarks>After <c>Push</c> raises, the reader is unusable and the connection should be dropped.</remarks>
type FrameReader() =
    let mutable buffer: byte[] = Array.zeroCreate 1024
    let mutable start = 0
    let mutable filled = 0

    /// <summary>Appends a chunk and returns the frames it completes, in order.</summary>
    /// <param name="chunk">The bytes received.</param>
    /// <param name="offset">The index of the first byte of <c>chunk</c> to read.</param>
    /// <param name="count">The number of bytes to read.</param>
    /// <exception cref="T:System.IO.InvalidDataException">
    /// A header announces a payload over 64 MiB or a kind other than 0 or 1 (Fable: a failure).
    /// </exception>
    member _.Push(chunk: byte[], offset: int, count: int) : Frame list =
        if filled + count > buffer.Length then
            let pending = filled - start

            if pending + count > buffer.Length then
                let grown: byte[] = Array.zeroCreate (max (buffer.Length * 2) (pending + count))
                Array.blit buffer start grown 0 pending
                buffer <- grown
            else
                Array.blit buffer start buffer 0 pending

            start <- 0
            filled <- pending

        Array.blit chunk offset buffer filled count
        filled <- filled + count

        let mutable frames = []
        let mutable more = true

        while more do
            if filled - start < HeaderSize then
                more <- false
            else
                let b3 = int buffer.[start + 3]

                let length =
                    int buffer.[start]
                    ||| (int buffer.[start + 1] <<< 8)
                    ||| (int buffer.[start + 2] <<< 16)
                    ||| (b3 <<< 24)

                // A top bit set in the length is negative as an int.
                if b3 >= 0x80 || length > MaxPayload then
                    invalid "A frame announces a payload over 64 MiB."

                let kind = buffer.[start + 4]

                if kind > 1uy then
                    invalid (
                        "A frame has the unknown kind "
                        + string (int kind)
                        + "."
                    )

                if filled - start < HeaderSize + length then
                    more <- false
                else
                    let payload = Array.sub buffer (start + HeaderSize) length

                    frames <-
                        (if kind = 0uy then
                             Json (utf8Decode payload)
                         else
                             Binary payload)
                        :: frames

                    start <- start + HeaderSize + length

        if start = filled then
            start <- 0
            filled <- 0

        List.rev frames
