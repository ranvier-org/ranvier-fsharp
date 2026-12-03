/// The messages between the extension host and the preview panel's webview. Anonymous records, as in Messages: every
/// message has a tag, and a field a tag does not use is null (or false, or 0).
module Ranvier.VSCode.PreviewMessages

module W = Ranvier.View.Preview.Protocol
module P = Rfs.PreviewProtocol

/// A row of the callback log: a call, and how many identical calls came in a row, the last `at`
type LogEntry =
    {| path: string
       args: string[]
       at: float
       count: int |}

/// To the panel: "component" (the previewed component: `key`, `label`, `target`, `missing` for what a props file
/// cannot build, and `limit`, the log rows kept), "host" (`state` of building, starting, running, stopped or failed,
/// with the host's `output` lines and `detail`, why it stopped or failed), "unresolved" (the stylesheets of the setting
/// the generator could not resolve, with why), "logs" (the log rows kept, as `entries`, and whether the log is
/// `paused`: what a webview that loads again starts from), then the host's own messages by their fields: "status"
/// (`state`, `ms`, `diagnostics`, `detail`), "knobs" (`key`, `items`, `stylesheets`), "knob" (`path`, `value`), "log"
/// (`path`, `args`, `at`: one call) and "fault" (`message`). The extension sends "fault" too, with the props file's
/// `path` when the generated file does not compile.
type ToPanel =
    {| tag: string
       key: string
       label: string
       target: string
       missing: P.Missing[]
       state: string
       output: string[]
       ms: float
       diagnostics: string[]
       detail: string
       items: W.KnobInfo[]
       stylesheets: string[]
       path: string
       value: string
       args: string[]
       at: float
       message: string
       limit: int
       unresolved: {| name: string; reason: string |}[]
       entries: LogEntry[]
       paused: bool
       surface: string |}

/// From the panel: "ready" (once mounted), "set" (knob `path` to the JSON text `value`), "reset", "restart", "resize"
/// (`width` and `height` in logical pixels at `scale`), "front", "reveal" (open `file` at the 1-based `line` and the
/// 0-based `column`, as PreviewWire.diagnosticAt gives them), "clearLog", "pause" and "resume" (the log takes no call
/// while paused). Its other messages are the protocol's own requests, with the tag in `t`: "mouse", "wheel", "key",
/// "focus", "compose", "paste", "drawn" and "repaint", which go to the host as they are, and "target" (`target`, panel
/// or native), which restarts the host with that target.
type FromPanel =
    {| tag: string
       t: string
       target: string
       path: string
       value: string
       width: int
       height: int
       scale: float
       file: string
       line: int
       column: int |}

let toPanel (tag: string) : ToPanel =
    {| tag = tag
       key = null
       label = null
       target = null
       missing = Unchecked.defaultof<_>
       state = null
       output = Unchecked.defaultof<_>
       ms = 0.
       diagnostics = Unchecked.defaultof<_>
       detail = null
       items = Unchecked.defaultof<_>
       stylesheets = Unchecked.defaultof<_>
       path = null
       value = null
       args = Unchecked.defaultof<_>
       at = 0.
       message = null
       limit = 0
       unresolved = Unchecked.defaultof<_>
       entries = Unchecked.defaultof<_>
       paused = false
       surface = null |}

/// Whether the status `next` is a note on the status `previous`: the host sends a note (a style note, or what a knob
/// set or a reset came to) as its last status again, with the same state, `ms` and diagnostics, and the note after its
/// detail. The same status without a note is one too, with nothing to add.
let isNote (previous: ToPanel) (next: ToPanel) : bool =
    let text (s: string) = if isNull s then "" else s
    let lines (d: string[]) = if isNull d then "" else String.concat "\n" d

    previous.state = next.state
    && previous.ms = next.ms
    && lines previous.diagnostics = lines next.diagnostics
    && (text next.detail).StartsWith(text previous.detail, System.StringComparison.Ordinal)

/// What the note `next` adds to the detail of the status `previous` it notes: "" for none
let noteOf (previous: ToPanel) (next: ToPanel) : string =
    let before = if isNull previous.detail then "" else previous.detail
    let after = if isNull next.detail then "" else next.detail
    after.Substring(before.Length).TrimStart([| ';'; ' ' |]).Trim()

let fromPanel (tag: string) : FromPanel =
    {| tag = tag
       t = null
       target = null
       path = null
       value = null
       width = 0
       height = 0
       scale = 0.
       file = null
       line = 0
       column = 0 |}
