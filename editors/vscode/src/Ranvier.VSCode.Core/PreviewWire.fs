// Copied from Ranvier.View.Preview 0.2.0, Protocol.fs. Do not edit; copy again on a protocol change.
/// <summary>
/// The pipe protocol between the preview host and the editor extension: the message shapes and the framing.
/// </summary>
/// <remarks>
/// <para>
/// The file depends on FSharp.Core alone. The extension compiles a copy of it with Fable, so the shared code uses
/// arrays, chars and integer arithmetic only, and the .NET library calls sit under <c>#if FABLE_COMPILER</c>.
/// </para>
/// <para>
/// Every JSON message carries its tag in <c>t</c>. The host sends <c>hello</c>, <c>status</c>, <c>knobs</c>,
/// <c>knob</c>, <c>log</c>, <c>fault</c>, <c>cursor</c> and <c>clipboard</c>; the extension sends <c>open</c>, <c>set</c>,
/// <c>restore</c>, <c>reset</c>, <c>resize</c>, <c>front</c>, <c>close</c>, <c>mouse</c>, <c>wheel</c>, <c>key</c>,
/// <c>focus</c>, <c>compose</c>, <c>paste</c>, <c>drawn</c> and <c>repaint</c>. The host also sends binary frames of
/// pixels, which <c>Pixels</c> encodes. The host answers a message with another tag, or without the fields
/// it needs, with a <c>status</c> whose detail says that it was ignored.
/// </para>
/// </remarks>
module Ranvier.View.Preview.Protocol

/// <summary>The major protocol version. A host and an extension with different majors do not talk.</summary>
[<Literal>]
let Major = 1

/// <summary>The minor protocol version. A higher minor only adds optional fields.</summary>
[<Literal>]
let Minor = 1

/// <summary>The protocol version as <c>major.minor</c>.</summary>
let version: string = "1.1"

/// <summary>The first message of the host on each connection, with <c>t</c> = <c>hello</c>.</summary>
/// <remarks>
/// <c>protocol</c> is <c>major.minor</c>, as <c>version</c> gives it: an extension compares the number before the
/// <c>.</c> with <c>Major</c>. <c>pid</c> is the host's process, the one to end when the host does not answer.
/// <c>project</c> is the full path of the project file the host reloads. <c>ranvierView</c> is the version of
/// Ranvier.View the host runs on, without build metadata. <c>surface</c> is <c>panel</c> when the host paints frames
/// for the editor's panel, and <c>window</c> when it shows a native window.
/// </remarks>
type Hello =
    {|
        t: string
        protocol: string
        pid: int
        project: string
        ranvierView: string
        surface: string
    |}

/// <summary>
/// The host state, with <c>t</c> = <c>status</c>. The host sends <c>ready</c> when its warm-up ends, and <c>applied</c>,
/// <c>failed</c>, <c>waiting</c> or <c>restarting</c> for each change it reports. <c>building</c> and <c>applying</c>
/// are reserved for an editor's own use.
/// </summary>
/// <remarks>
/// <para>
/// <c>state</c> is one of:
/// </para>
/// <list type="bullet">
/// <item><description><c>ready</c>: the warm-up ended. It is the first status of a host, and of each connection after
/// it. <c>detail</c> is the warm-up's summary.</description></item>
/// <item><description><c>applied</c>: a reload, a props file or an open took effect. <c>detail</c> starts with how:
/// <c>patch</c> (mounted instances took new code or props), <c>remount</c> (the component mounted again),
/// <c>fallback-remount</c> (it mounted again because a patch could not apply), <c>unchanged</c> (nothing in the
/// window changed, as for a comment, or for a file left stale) or <c>open</c> (a component was opened), then
/// <c>: </c> and the particulars.</description></item>
/// <item><description><c>failed</c>: the change was refused, and the window keeps what it showed. <c>detail</c> is
/// the reason on one line, and <c>diagnostics</c> holds the errors, if any: the detail names an error by its file and
/// position alone (<c>Counter.fs(25,15)</c>), and its text is in <c>diagnostics</c>. A props file whose preview throws
/// as it builds gives a diagnostic of that file.</description></item>
/// <item><description><c>waiting</c>: the open props file failed and is evaluated again after the next reload that
/// applies; <c>diagnostics</c> holds its errors. A client recognises it by <c>state</c>, not by
/// <c>detail</c>.</description></item>
/// <item><description><c>restarting</c>: the host exits with code 3 after this status, for a change it cannot
/// apply in place. <c>detail</c> is the reason.</description></item>
/// </list>
/// <para>
/// <c>ms</c> is the time the reported change took, in milliseconds: the warm-up for <c>ready</c>, and the time from
/// the save or the request to the status for any other state. It is 0 when no time was taken.
/// </para>
/// <para>
/// An entry of <c>diagnostics</c> is <c>path(line,column): message</c>, with the file's full path, a 1-based line and a
/// 0-based column, as FSharp.Compiler.Service gives them. Any other entry is prose with no position, such as the note
/// that FSI did not evaluate a file the checker passed.
/// </para>
/// <para>
/// A status can repeat the one before it with a note after its <c>detail</c>, separated by <c>; </c>: styles that
/// failed, a knob value the host rejected (<c>set &lt;path&gt;: &lt;reason&gt;</c>), a mount that reset the state
/// (<c>state reset: &lt;reason&gt;</c>), or a request it ignored. The note leaves <c>state</c>, <c>ms</c> and
/// <c>diagnostics</c> as they were. A note before any other status repeats <c>ready</c>.
/// </para>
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
/// <para>
/// <c>path</c> names the knob in <c>set</c>, <c>restore</c> and <c>knob</c>: a record field is <c>parent.field</c>, a
/// union case's field is <c>parent/Case/field</c>, and a function's argument is <c>arg:name</c>. <c>label</c> is the
/// last segment of the path, so two knobs can share a label: <c>inner.size</c> and <c>outer.size</c> are both
/// <c>size</c>.
/// </para>
/// <para>
/// <c>item</c> is the element kind of an <c>option</c> or a <c>list</c>, one level deep (<c>list</c> for an option of a
/// list), and null for any other kind. <c>choices</c> holds the names a <c>choice</c> takes, also when the choice is
/// the element of an <c>option</c> or a <c>list</c>, and is empty for any other knob.
/// </para>
/// <para>
/// <c>value</c> is JSON text: <c>5</c> for an int, <c>"red"</c> with its quotes for a string, <c>null</c> for an
/// option without a value. For a <c>readonly</c> knob it is display text in F#'s <c>%A</c> format, which is not
/// JSON and can span several lines; <c>readOnly</c> is true for that kind alone.
/// </para>
/// <para>
/// <c>signal</c> is true for a knob the component can write as well: the host then sends its new value in a
/// <c>knob</c> message, and a <c>set</c> of it is written in place. A <c>set</c> of any other knob runs the preview
/// again.
/// </para>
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

/// <summary>
/// The knobs of the previewed component <c>key</c>, in the order the preview registered them, with <c>t</c> =
/// <c>knobs</c>. The host sends the whole list after each run of the preview, and to each client that connects.
/// </summary>
/// <remarks>
/// <c>stylesheets</c> holds the name of each stylesheet the preview registered, in order. A name is what the props
/// file passed to <c>Stylesheet</c>: the full name of an F# value or function that gives CSS text, or the full path
/// of a CSS file.
/// </remarks>
type Knobs =
    {|
        t: string
        key: string
        items: KnobInfo[]
        stylesheets: string[]
    |}

/// <summary>
/// The component wrote the signal knob at <c>path</c> in the native window, with <c>t</c> = <c>knob</c>.
/// <c>value</c> is JSON text.
/// </summary>
type Knob =
    {|
        t: string
        path: string
        value: string
    |}

/// <summary>
/// The component called the function argument at <c>path</c>, with <c>t</c> = <c>log</c>. <c>args</c> holds each
/// argument as display text in F#'s <c>%A</c> format, and <c>at</c> is the time of the call in milliseconds since
/// the Unix epoch.
/// </summary>
type Log =
    {|
        t: string
        path: string
        args: string[]
        at: float
    |}

/// <summary>
/// An exception the previewed component raised in its setup, its mount or a binding, with <c>t</c> = <c>fault</c>.
/// <c>message</c> is the exception with its stack trace, over several lines. The status of the change that raised
/// it carries the exception's message alone.
/// </summary>
type Fault = {| t: string; message: string |}

/// <summary>
/// The extension asks the host to preview the component <c>key</c> from the props file <c>file</c>, with <c>t</c> =
/// <c>open</c>. <c>file</c> is the full path of a file in the host's props folder, or its name alone. With an empty
/// <c>file</c>, the host uses the file that last defined the preview of <c>key</c>, else the file of that folder named
/// <c>key</c> with <c>.fs</c> appended.
/// </summary>
/// <remarks>
/// The host answers with one status: <c>applied</c> with the detail <c>open: opened &lt;key&gt;, mounted in &lt;ms&gt;
/// ms</c>, where <c>&lt;ms&gt;</c> is the mount alone and the status's <c>ms</c> the whole open, or <c>failed</c> with
/// the reason, what stays in the window, and the errors of the props file in <c>diagnostics</c>. An open that first
/// reloads files left stale sends the status of that reload before it. While no component is open, a key whose open
/// failed for its props file mounts once that file loads, with the same detail.
/// </remarks>
type Open =
    {|
        t: string
        key: string
        file: string
    |}

/// <summary>
/// The extension sets the knob at <c>path</c>, with <c>t</c> = <c>set</c>. <c>value</c> is a string that holds JSON
/// text: <c>"5"</c> for an int, and <c>"\"red\""</c> for the string <c>red</c>.
/// </summary>
/// <remarks>
/// The host also takes a <c>value</c> that is a JSON number, boolean, null or array as its own text. A <c>value</c>
/// that is a JSON string is always read as JSON text, so <c>"red"</c> is not a value of a string knob. The host
/// answers with <c>knobs</c> or <c>knob</c>, and with a status note when it rejects the value or the mount resets
/// the state.
/// </remarks>
type Set =
    {|
        t: string
        path: string
        value: string
    |}

/// <summary>
/// The extension restores knob values saved for <c>key</c>, with <c>t</c> = <c>restore</c>. Each of <c>values</c> is a
/// pair as <c>set</c> takes one.
/// </summary>
/// <remarks>
/// The host applies it when <c>key</c> is the open component, and keeps it for the first open when no component has
/// mounted yet. For any other key it leaves the values out, and says so in a status note. A value the knob rejects
/// is skipped.
/// </remarks>
type Restore =
    {|
        t: string
        key: string
        values: {| path: string; value: string |}[]
    |}

/// <summary>
/// The extension resets the knobs to their defaults, with <c>t</c> = <c>reset</c>. The host mounts the component
/// fresh, with its state reset, and says so in a status note. A reset whose build or mount fails leaves the component,
/// its state and its knobs as they were, and the note says why.
/// </summary>
type Reset = {| t: string |}

/// <summary>
/// The extension sizes the preview surface to <c>width</c> by <c>height</c> logical pixels at the device scale
/// <c>scale</c>, with <c>t</c> = <c>resize</c>.
/// </summary>
/// <remarks>
/// The native host brings each side into 16..8192, and to at most 8192 device pixels on a display that scales, and
/// sizes its window's page to it. It ignores <c>scale</c>: its window keeps the scale of the display it is on. A
/// resize without a <c>width</c> and a <c>height</c> of at least 1 gets a note.
/// </remarks>
type Resize =
    {|
        t: string
        width: int
        height: int
        scale: float
    |}

/// <summary>The extension raises the native window, with <c>t</c> = <c>front</c>.</summary>
type Front = {| t: string |}

/// <summary>The extension closes the host, with <c>t</c> = <c>close</c>. The host exits with code 0.</summary>
type Close = {| t: string |}

/// <summary>
/// The page's cursor changed, with <c>t</c> = <c>cursor</c>. <c>cursor</c> is a CSS cursor name, <c>default</c> for any
/// the host has no name for.
/// </summary>
type Cursor = {| t: string; cursor: string |}

/// <summary>The page wrote <c>text</c> to the clipboard, with <c>t</c> = <c>clipboard</c>.</summary>
type Clipboard = {| t: string; text: string |}

/// <summary>
/// The extension sends a mouse event at <c>x</c>, <c>y</c> CSS pixels, with <c>t</c> = <c>mouse</c>. <c>action</c> is
/// <c>move</c>, <c>down</c>, <c>up</c> or <c>leave</c>; <c>button</c> is -1 for none, 0 left, 1 middle or 2 right;
/// <c>clicks</c> is the click count; <c>modifiers</c> holds the bits 1 Shift, 2 Control, 4 Alt and 8 Meta.
/// </summary>
type Mouse =
    {|
        t: string
        action: string
        x: float
        y: float
        button: int
        clicks: int
        modifiers: int
    |}

/// <summary>
/// The extension scrolls the wheel at <c>x</c>, <c>y</c> CSS pixels by <c>dx</c>, <c>dy</c> CSS pixels, positive right
/// and down, with <c>t</c> = <c>wheel</c>.
/// </summary>
type Wheel =
    {|
        t: string
        x: float
        y: float
        dx: float
        dy: float
        modifiers: int
    |}

/// <summary>
/// The extension sends a key event, with <c>t</c> = <c>key</c>. <c>action</c> is <c>down</c>, <c>up</c> or <c>char</c>;
/// <c>key</c> and <c>code</c> are the DOM key and code names, and <c>text</c> is the character a <c>char</c> types.
/// </summary>
type Key =
    {|
        t: string
        action: string
        key: string
        code: string
        text: string
        modifiers: int
        repeat: bool
    |}

/// <summary>The extension's surface gained or lost the focus, with <c>t</c> = <c>focus</c>.</summary>
type Focus = {| t: string; focused: bool |}

/// <summary>
/// The extension sends an input method composition, with <c>t</c> = <c>compose</c>. <c>action</c> is <c>update</c>,
/// <c>commit</c> or <c>cancel</c>; <c>start</c> and <c>end</c> are the selection inside <c>text</c>.
/// </summary>
type Compose =
    {|
        t: string
        action: string
        text: string
        start: int
        ``end``: int
    |}

/// <summary>The extension pastes <c>text</c>, with <c>t</c> = <c>paste</c>.</summary>
type Paste = {| t: string; text: string |}

/// <summary>The extension drew the frame numbered <c>seq</c>, with <c>t</c> = <c>drawn</c>.</summary>
type Drawn = {| t: string; seq: int |}

/// <summary>The extension asks for a full frame, with <c>t</c> = <c>repaint</c>.</summary>
type Repaint = {| t: string |}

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

/// <summary>
/// The header of a pixels message: the frame's <c>Seq</c>, from 1; the size of the full image, <c>FullWidth</c> by
/// <c>FullHeight</c> device pixels; the rectangle that follows, at <c>X</c>, <c>Y</c> and <c>Width</c> by <c>Height</c>;
/// and the device pixels per CSS pixel in thousandths, <c>ScaleMilli</c> (1500 is 1.5).
/// </summary>
type PixelsHeader =
    {
        Seq: int
        FullWidth: int
        FullHeight: int
        X: int
        Y: int
        Width: int
        Height: int
        ScaleMilli: int
    }

/// <summary>
/// The binary payload of a frame of pixels: a 36-byte header of little-endian numbers, then the rectangle's rows,
/// tightly packed, 4 bytes a pixel in R, G, B, A order.
/// </summary>
/// <remarks>
/// The payload starts with the byte 1 and 3 zero bytes. The numbers follow at the offsets 4 (sequence), 8 and 12 (full
/// width and height), 16, 20, 24 and 28 (the rectangle's x, y, width and height) and 32 (scale in thousandths).
/// </remarks>
[<RequireQualifiedAccess>]
module Pixels =
    /// <summary>The bytes before the pixels.</summary>
    [<Literal>]
    let HeaderSize = 36

    let private put (bytes: byte[]) (offset: int) (value: int) =
        bytes.[offset] <- byte (value &&& 0xFF)
        bytes.[offset + 1] <- byte ((value >>> 8) &&& 0xFF)
        bytes.[offset + 2] <- byte ((value >>> 16) &&& 0xFF)
        bytes.[offset + 3] <- byte ((value >>> 24) &&& 0xFF)

    // A number with its top bit set reads as -1, which every check below refuses.
    let private take (bytes: byte[]) (offset: int) : int =
        if bytes.[offset + 3] >= 0x80uy then
            -1
        else
            int bytes.[offset]
            ||| (int bytes.[offset + 1] <<< 8)
            ||| (int bytes.[offset + 2] <<< 16)
            ||| (int bytes.[offset + 3] <<< 24)

    // An image of at most MaxPayload bytes, so that no product below overflows.
    let private fits (width: int) (height: int) : bool =
        width >= 0
        && height >= 0
        && (height = 0 || width <= MaxPayload / 4 / height)

    let private valid (h: PixelsHeader) : bool =
        h.Seq >= 0
        && h.ScaleMilli >= 0
        && h.X >= 0
        && h.Y >= 0
        && h.Width >= 0
        && h.Height >= 0
        && fits h.FullWidth h.FullHeight
        && h.Width <= h.FullWidth
        && h.Height <= h.FullHeight
        && h.X <= h.FullWidth - h.Width
        && h.Y <= h.FullHeight - h.Height

    /// <summary>
    /// The payload of <c>header</c> and the rows of its rectangle, copied out of <c>image</c>, a whole image with
    /// <c>FullWidth</c> * 4 bytes a row.
    /// </summary>
    /// <exception cref="T:System.IO.InvalidDataException">
    /// The header holds a negative number or a rectangle outside the image, or <c>image</c> is shorter than the image
    /// (Fable: a failure).
    /// </exception>
    let encode (header: PixelsHeader) (image: byte[]) : byte[] =
        if
            not (valid header)
            || image.Length < header.FullWidth * header.FullHeight * 4
        then
            invalid "A pixels header does not fit its image."

        let rowBytes = header.Width * 4
        let bytes: byte[] = Array.zeroCreate (HeaderSize + rowBytes * header.Height)
        bytes.[0] <- 1uy
        put bytes 4 header.Seq
        put bytes 8 header.FullWidth
        put bytes 12 header.FullHeight
        put bytes 16 header.X
        put bytes 20 header.Y
        put bytes 24 header.Width
        put bytes 28 header.Height
        put bytes 32 header.ScaleMilli

        for row in 0 .. header.Height - 1 do
            Array.blit
                image
                (((header.Y + row) * header.FullWidth + header.X)
                 * 4)
                bytes
                (HeaderSize + row * rowBytes)
                rowBytes

        bytes

    /// <summary>
    /// The header of <c>payload</c>; <c>None</c> when the payload is shorter than the header or than the rows its
    /// rectangle needs, starts with a byte other than 1, or holds a rectangle outside the image.
    /// </summary>
    let header (payload: byte[]) : PixelsHeader option =
        if payload.Length < HeaderSize || payload.[0] <> 1uy then
            None
        else
            let h =
                {
                    Seq = take payload 4
                    FullWidth = take payload 8
                    FullHeight = take payload 12
                    X = take payload 16
                    Y = take payload 20
                    Width = take payload 24
                    Height = take payload 28
                    ScaleMilli = take payload 32
                }

            if
                valid h
                && payload.Length
                   >= HeaderSize + h.Width * h.Height * 4
            then
                Some h
            else
                None
