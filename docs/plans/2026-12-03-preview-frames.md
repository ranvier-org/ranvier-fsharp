# Frames in the panel (project 2) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development
> (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use
> checkbox (`- [ ]`) syntax for tracking.

**Goal:** The preview renders on a canvas in the VS Code preview panel, streamed from a windowless
preview host, with the panel's input sent back.

**Architecture:** Part A (Ranvier.View) puts the dev host's window behind a surface, adds a
windowless panel surface that paints into an RGBA buffer and streams dirty rectangles over the
existing pipe as binary messages, and maps new input requests onto `WebCoreHost` calls. Part B
(ranvier-fsharp) passes `-panel`, relays frames to the webview and input back, and draws on a
canvas.

**Tech Stack:** F# on .NET 10 (host), Fable to JavaScript (extension and webview), Expecto, Node
test runners with jsdom.

**Spec:** `docs/specs/2026-12-03-preview-frames-design.md` (this repository), which builds on
`docs/specs/2026-11-30-ranvier-view-preview-design.md`.

## Global Constraints

- Ranvier.View worktree: `C:\wk\ranvier-release\Ranvier.View\.claude\worktrees\preview-frames`,
  branch `feat/preview-frames`. ranvier-fsharp worktree:
  `C:\wk\ranvier-release\ranvier-fsharp\.claude\worktrees\feat+preview-frames`, same branch name.
- Set `MSBUILDDISABLENODEREUSE=1` and `DOTNET_CLI_USE_MSBUILD_SERVER=0` for every `dotnet` command.
  Never run `dotnet build-server shutdown`. Leave no process running.
- Run every preview host hidden: the window path with `-hidden -software`; the panel path has no
  window.
- `Protocol.fs` keeps to FSharp.Core, arrays, chars and integer arithmetic (its Fable copy).
- Protocol version 1.1: `Minor = 1`, `version = "1.1"`. Frame header: 36 bytes, little-endian, as
  the spec's table gives it; scale in thousandths.
- Input modifiers: 1 Shift, 2 Control, 4 Alt, 8 Meta. Mouse actions 0 move, 1 down, 2 up; buttons
  -1 none, 0 left, 1 middle, 2 right. Key actions 0 down, 1 up, 2 char.
- At most 2 frames unanswered by `drawn`; at most one frame every 16 ms.
- Ranvier.View format: run `dotnet fantomas <changed .fs files>`, then `sed -i 's/\r$//'` on them,
  and check with `dotnet fantomas --check <files>`. Never run `build.fsx -- format` on Windows: it
  rewrites about 580 files to CRLF.
- Commits end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. Conventional commit
  subjects (`feat(hmr): …`, `feat(preview): …`, `feat(vscode): …`).
- Markdown prose wraps at 100 characters or less. Keep user home paths and emails out of committed
  text.
- Implementers never merge, push, tag or publish.

## Review Focus

1. A webview that is hidden and shown again (the panel uses `retainContextWhenHidden = false`)
   gets a full frame, not a blank canvas with dirty rectangles drawn on it.
2. A resize to a new scale while a frame is unanswered: the next frame is full, at the new size,
   and the old in-flight frame's size does not corrupt the canvas.
3. The editor disconnects and reconnects (a reopened panel): frames stop while no one listens,
   and the first after the connection is full.
4. Typing a capital letter or a symbol: the page gets one character, not two (a `char` per printed
   key, no `char` for a key with Control or Meta).
5. The window path is unchanged: the existing Hmr suite passes with no test edited except for
   added ones.

---

## Part A: Ranvier.View

### Task A1: Protocol 1.1 and the new requests

**Files:**
- Modify: `src/Ranvier.View.Preview/Protocol.fs`
- Modify: `src/Ranvier.View.WebCore.Hmr/PreviewPipe.fs` (the `Request` type, `PreviewMessage`)
- Test: `tests/Ranvier.View.Preview.Tests` (a new test file or the existing protocol tests),
  `tests/Ranvier.View.WebCore.Hmr.Tests/PreviewPipeTests.fs`

**Interfaces:**
- Produces, in `Protocol.fs`:
  - `Minor = 1`, `version = "1.1"`; `Hello` gains `surface: string` (`"panel"` or `"window"`).
  - Host messages `Cursor = {| t: string; cursor: string |}` and
    `Clipboard = {| t: string; text: string |}`.
  - Request shapes `Mouse` (`action`, `x`, `y`, `button`, `clicks`, `modifiers`), `Wheel` (`x`,
    `y`, `dx`, `dy`, `modifiers`), `Key` (`action`, `key`, `code`, `text`, `modifiers`,
    `repeat`), `Focus` (`focused`), `Compose` (`action`, `text`, `start`, `end`), `Paste`
    (`text`), `Drawn` (`seq`), `Repaint`. Coordinates and deltas are floats; the rest as the spec.
  - `type PixelsHeader` with the fields
    `{ Seq: int; FullWidth: int; FullHeight: int; X: int; Y: int; Width: int; Height: int;
    ScaleMilli: int }`
  - `module Pixels`: `HeaderSize = 36`; `encode (header: PixelsHeader) (image: byte[]) : byte[]`
    copies the rectangle's rows out of `image`, a full image `FullWidth * 4` bytes a row, after the
    header; `header (payload: byte[]) : PixelsHeader option` reads it back (None when shorter than
    the header, a first byte other than 1, or a rectangle outside the image).
- Produces, in `PreviewPipe.fs`:
  `Request.Mouse of action: int * x: float * y: float * button: int * clicks: int * modifiers: int`
  (`leave` decodes to action 0 at -1, -1, button -1),
  `Request.Wheel of x: float * y: float * dx: float * dy: float * modifiers: int`,
  `Request.Key of action: int * key: string * code: string * text: string * modifiers: int *
  repeat: bool`,
  `Request.Focus of bool`,
  `Request.Compose of action: string * text: string * start: int * finish: int`,
  `Request.Paste of string`, `Request.Drawn of int`, `Request.Repaint`; `PreviewMessage.cursor`,
  `PreviewMessage.clipboard`, and `PreviewMessage.hello project surface`.

- [ ] Write failing tests: the header round-trips for a rectangle inside a 7×5 image, with the
  pixel bytes in row order; `header` refuses a 35-byte payload, a first byte of 2, and a rectangle
  past the image's edge; each new request decodes from its JSON, and an unknown `action` decodes to
  `Ignored`.
- [ ] Implement, run the Preview and Hmr pipe tests, format, commit
  (`feat(preview): protocol 1.1, frames and input`).

### Task A2: The surface, window path only

**Files:**
- Create: `src/Ranvier.View.WebCore.Hmr/PreviewSurface.fs` (after `PreviewPipe.fs`, before
  `Dev.fs`; `PreviewWindow` moves here)
- Modify: `src/Ranvier.View.WebCore.Hmr/Dev.fs`, the `.fsproj`

**Interfaces:**
- Produces: an internal abstract `PreviewSurface` (or interface) with `Host: WebCoreHost`,
  `Step: timeout: int -> bool`, `Title: string` (get, set), `Close: unit -> unit`,
  `Raise: unit -> unit`, `Resize: width: int * height: int * scale: float -> unit`,
  `DeviceScale: float`, `ReadPixels: unit -> struct (int * int * byte[])`, `Surface: string`
  (`"window"` or `"panel"`), `IDisposable`; and `WindowSurface(window: Window)`.
- `DevHost` keeps a `Window` only for app mode's `propsOf` and creates `WindowSurface` for it and
  for the preview without `-panel`. Every other `window.` use goes through the surface, the bench's
  reflective `ReadPixels` included.

- [ ] Refactor with no change in behaviour. The full Hmr suite passes
  (`dotnet test tests/Ranvier.View.WebCore.Hmr.Tests -c Release`, about 6 minutes, in the
  background). Format, commit (`refactor(hmr): put the dev host's window behind a surface`).

### Task A3: The panel surface and its frames

**Files:**
- Modify: `src/Ranvier.View.WebCore.Hmr/PreviewSurface.fs`, `Dev.fs`, `PreviewMode.fs` (`-panel`
  in `switches`), `PreviewPipe.fs` (a way to know a connection started)
- Test: `tests/Ranvier.View.WebCore.Hmr.Tests/PreviewPipeTests.fs` or a new `PanelTests.fs`, using
  the fixture's preview harness started with `-panel` and no `-hidden`

**Interfaces:**
- Consumes: A1's `Pixels`, `Request.Drawn`, `Request.Repaint`, `PreviewMessage.hello`; A2's surface.
- Produces: `PanelSurface(width, height, send: Protocol.Frame -> unit, connected: unit -> bool)` or
  an equivalent; `hello` says `panel`; `Resize` sets viewport and device scale and makes the next
  paint full.

- [ ] Write failing tests: with `-panel`, `hello.surface` is `panel`; the first binary message is
  a full frame at `-size` and scale 1; after a `resize` to 300×200 at 2, a full 600×400 frame
  comes; without `drawn`, no third frame comes while the page animates or is clicked, and one
  `drawn` lets the union through; a `repaint` gives a full frame.
- [ ] Implement the loop as the spec says (cycle, frame, paint, union, pacing, flow control, no
  frames while disconnected, full after a connection). Run the new tests and the pipe tests,
  format, commit (`feat(hmr): a windowless preview host that streams frames to the editor`).

### Task A4: Input, cursor, clipboard, docs

**Files:**
- Modify: `src/Ranvier.View.WebCore.Hmr/Dev.fs` (requests to the surface), `PreviewSurface.fs`,
  `src/Ranvier.View.WebCore.Hmr/README.md`, `src/Ranvier.View.Preview/README.md` (if it lists
  messages)
- Test: the panel tests

**Interfaces:**
- Consumes: A1's requests and messages; A3's panel surface.
- In window mode, input requests are ignored with a note, as other unknown requests are.

- [ ] Write failing tests on the fixture's counter: a `mouse` down and up on its button gives a
  frame whose rectangle covers the button, and the count's knob or log shows the click; a `mouse`
  move over the button gives `cursor` `pointer`; `key` down, `char` "a", up into a text input
  changes its value (use or add a fixture component with an input); `paste` "xy" into it adds
  "xy"; a page that writes the clipboard (`document.execCommand("copy")` on a selection, or the
  closest the fixture allows) sends `clipboard`.
- [ ] Implement; the README's flag table gains `-panel`, and its preview section the frames and
  input. Run the full Hmr suite in the background, format, commit
  (`feat(hmr): panel input, cursor and clipboard`).

## Part B: ranvier-fsharp extension

Part B builds against Part A's packages packed locally (version suffix `-local`) until they are
released; the final commit points at the released versions.

### Task B1: Wire copy and the host manager

**Files:**
- Modify: `editors/vscode/src/Ranvier.VSCode.Core/PreviewWire.fs` (copied from A1's `Protocol.fs`),
  `PreviewMessages.fs` if it lists tags, `editors/vscode/src/Ranvier.VSCode/PreviewHarness.fs`
  (`panelHost: hmr: string -> bool`, true from the first Hmr release with `-panel`),
  `PreviewHost.fs` (`-panel`, frame forwarding, input and `drawn` to the pipe), `PreviewSession.fs`,
  `PreviewPanel.fs` (relay; `clipboard` to `vscode.env.clipboard.writeText`; `repaint` when the
  webview loads), `editors/vscode/package.json` (`ranvier.preview.target`: `panel` default,
  `native`)
- Test: `editors/vscode/tests/host/*.test.mjs`, `fake-preview-host.mjs` (binary frames),
  `tests/Ranvier.VSCode.Core.Tests/PreviewTests.fs` (header and parity pin)

- [ ] Failing tests: `-panel` is passed for target `panel` with a panel-capable Hmr, and not for
  `native` or Hmr 0.4.0 (with a note); a binary frame from the fake host reaches the panel as
  bytes; `mouse`, `key`, `drawn` from the panel reach the pipe; `clipboard` writes the clipboard.
- [ ] Implement, `npm run test:core` and `npm run test:host`, commit.

### Task B2: The canvas

**Files:**
- Modify: `editors/vscode/src/Ranvier.VSCode.Webview/PreviewApp.fs`, `PreviewMain.fs`,
  `editors/vscode/media/preview.css`
- Test: `editors/vscode/tests/webview/preview.test.mjs`

- [ ] Failing tests (jsdom, stub `getContext`): a frame message draws `putImageData` at its
  rectangle and posts `drawn`; the canvas's backing size is the frame's full size and its CSS size
  that over the scale; a full frame of a new size resizes the canvas first; pointer down, move, up
  and leave, wheel (a line-mode delta becomes 16 px a line), keys (a printed key gives down, char,
  up; Control+C gives no char), focus and blur, composition and paste post their requests; a
  `cursor` message sets the canvas's cursor; Fit posts `resize` with the area's size and
  `devicePixelRatio`; the target picker offers both targets.
- [ ] Implement, `npm run test:webview`, `npm run check:fickl` if the webview change touches what
  it checks, commit.

### Task B3: Release wiring

**Files:** `editors/vscode/media/preview-hosts.json`, `editors/vscode/CHANGELOG.md` (0.1.4),
`editors/vscode/README.md`, `editors/vscode/package.json` (`0.1.4`), the parity test's pin, and
`PreviewHarness.fs`'s first panel Hmr, all with the released versions.

- [ ] After Part A's release: point everything at the released versions, run `npm test`, commit.
