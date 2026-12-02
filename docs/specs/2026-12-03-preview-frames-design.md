# Frames in the panel: project 2 of the component preview

Project 1's spec (`2026-11-30-ranvier-view-preview-design.md`, "Project 2 in outline") set the
direction. This document settles what that outline left open. The user set the goal "finish
project 2" and asked not to be stopped for questions, so every call below is mine, each with its
reason.

## Why

Project 1 renders the previewed component in its own native window beside VS Code, with the
controls and log in the panel. The preview should sit inside the panel, as the React and Solid
preview extensions do: one place to look, no window to arrange, and the start of project 4
(capture), which streams the same way.

## Goals

- The component renders on a canvas in the preview panel, and the panel's mouse, wheel, keyboard,
  focus, text composition and paste reach it.
- The cursor over the canvas follows the page (`pointer` over a button, `text` over an input).
- Copy in the preview reaches the system clipboard.
- The canvas fills the panel's free area by default, at the panel's device pixel ratio. The
  project 1 size presets still give a fixed size.
- The native window stays available as a setting, and older hosts keep working with it.

## Non-goals

- GPU frames (shared textures or video encoding). The host paints with the CPU, as the SDL window's
  software path does.
- Compression of frames, and a direct WebSocket from the host to the webview.
- Touch and pen input, drag and drop, file pickers, popups and second windows of the page, and the
  page's accessibility tree in the panel.

## Anti-goals

- A panel that feels laggy next to the window: typing or a hover must not wait on a queue of old
  frames.
- A host that grows memory without bound while the webview is hidden or slow.
- Breaking a project 1 setup: an extension 0.1.3 with a new host, or a new extension with an
  Hmr 0.4.0 host, must keep previewing in a window.

## Approaches

1. **A windowless host (chosen).** The preview host runs a bare `WebCoreHost` (it runs without a
   window today, `Ranvier.View.WebCore/Host.fs:374`) behind a surface abstraction, paints the dirty
   rectangle into an RGBA buffer, and streams it. No display or GPU is needed, so it also runs on a
   machine with no desktop session.
2. **A hidden SDL window, read back.** Keep the SDL window with `-hidden`, and read the presented
   frame back with `Window.ReadPixels`. Less code in Hmr, but every frame is a full GPU readback
   with no dirty rectangle, it still needs a display, and input would bypass the window's own
   event handling anyway.
3. **The browser target first** (project 5). No frames to stream, but it needs the Vite plugin
   and a browser host package, which is a larger project than this one.

## The host (Ranvier.View, `Ranvier.View.WebCore.Hmr`)

### The surface

- A new internal abstraction, `PreviewSurface`, in its own file before `Dev.fs`. It owns the
  `WebCoreHost` the dev host mounts into, and answers `Step timeout`, `Title`, `Close`, `Raise`,
  `Resize (width, height, scale)`, `DeviceScale` and `ReadPixels`.
- `WindowSurface` wraps today's SDL `Window`, with no change in behaviour. App mode and the
  preview without `-panel` use it.
- `PanelSurface` wraps a bare `WebCoreHost`. `Dev.Preview` uses it when `argv` has `-panel`.
  `-hidden` and `-software` are then ignored: there is no window.
- `DevHost` holds the surface in place of the window. The app mode's `propsOf: Window -> 'props`
  still receives the SDL window, which only app mode creates.

### The panel surface's loop

- `Step timeout` waits for the time until the host's next timer, a frame or `timeout`, whichever
  is first, then cycles the host and runs a frame when the page asked for one, at most one every
  16 ms.
  - **As built.** `WebCoreHost.Cycle` with a wait spins a core on Windows, and `Thread.Sleep 1`
    sleeps about 15 ms there. So the loop waits in slices of at most 1 ms (`SDL_DelayNS`), and a
    request queued from the pipe, or posted work, ends the wait. Measured by the implementer:
    idle CPU under 1% of a core; a `repaint` to its frame a median of about 2 ms over 30 samples.
- After a frame, it paints. The first paint after a start, a resize, a reconnect or a `repaint`
  request is full (`Paint`); later ones are dirty (`PaintDirty`), into the same buffer.
- The device-pixel dirty rectangle is the host's CSS-pixel `DirtyRect` times the device scale,
  which the host aligns to the device grid already. It rounds outward, so it may cover a few more
  pixels than changed.
- Each paint goes out at once, as one frame of the rectangle it painted.

### Frames on the pipe

- **Message.** A binary message (pipe kind 1). Its payload is a 36-byte header, then the
  rectangle's rows, tightly packed, 4 bytes a pixel in R, G, B, A order:

  | Offset | Type | Field |
  |---|---|---|
  | 0 | u8 | `1`, a frame (other values are for later binary messages) |
  | 1 | 3 bytes | zero |
  | 4 | u32 | sequence number, from 1 |
  | 8, 12 | u32 | the full image's width and height, in device pixels |
  | 16, 20, 24, 28 | u32 | the rectangle's x, y, width and height, in device pixels |
  | 32 | u32 | device pixels per CSS pixel, in thousandths (1500 is 1.5) |

  All numbers are little-endian. The codec lives in `Protocol.fs`, so both sides share it. The
  scale is an integer because `Protocol.fs` keeps to integer arithmetic for its Fable copy.
- **Flow control (my call).** The host sends a frame only while fewer than 2 frames are unanswered.
  The webview answers each frame it drew with `drawn` and its sequence number, through the
  extension. While 2 are unanswered, the host runs no frame of the page and paints nothing,
  though its timers and posted work still run. WebCore keeps the area the page changed, so the
  first paint after a `drawn`, or the full paint after a `repaint` or a new connection, covers
  it. A slow or hidden webview costs neither a queue nor the CPU of frames it does not show. Two
  in flight hide one round trip without letting old frames pile up.
- **Pacing.** At most one frame every 16 ms, as a 60 Hz display would show.
- **When nothing listens.** With no editor connected, the host paints nothing. A connection, a
  `resize` and a `repaint` each make the next paint full.
- **Per connection.** Frames are numbered per connection, from 1. A frame painted for one
  connection is dropped if another has replaced it by the time it is sent, so a reopened panel
  never gets a frame numbered for the one before.
- **Size limits.** A resize lowers the device scale, not below 0.25, so a full frame stays under
  the pipe's 64 MiB payload and 8192 device pixels a side, as the window path does.
- **Order.** The first frame can come before the status of the `-open` component. That component
  mounted during the warm-up, so the frame already shows it.
- **Bandwidth, as general knowledge, not measured:** a full 960×1280 frame (480×640 CSS pixels at
  scale 2) is 4.9 MB. Hover and typing change small rectangles. The end-to-end check measures a
  full frame's time from host to canvas.

### Input

Each request maps onto one `WebCoreHost` call, on the host's thread. Coordinates are CSS pixels.

| Request | Fields | Host call |
|---|---|---|
| `mouse` | `action` (`move`, `down`, `up`, `leave`), `x`, `y`, `button` (-1 none, 0 left, 1 middle, 2 right), `clicks`, `modifiers` | `Mouse` (0, 1, 2; leave is a move to -1, -1) |
| `wheel` | `x`, `y`, `dx`, `dy` (CSS pixels, positive right and down), `modifiers` | `Wheel` |
| `key` | `action` (`down`, `up`, `char`), `key`, `code`, `text`, `modifiers`, `repeat` | `Key` (0, 1, 2) |
| `focus` | `focused` | `SetFocused` |
| `compose` | `action` (`update`, `commit`, `cancel`), `text`, `start`, `end` | `SetComposition`, `CommitComposition`, `CancelComposition` |
| `paste` | `text` | stores `text` as the clipboard, then sends the paste shortcut as keys |
| `drawn` | `seq` | flow control |
| `repaint` | none | the next paint is full |

`modifiers` uses the host's bits: 1 Shift, 2 Control, 4 Alt, 8 Meta. The paste shortcut is Meta+V
on macOS and Control+V elsewhere, as the host's own editing commands expect.

### What the host sends besides frames

- `cursor` with a CSS cursor name, when `Cursor` changes after input or a frame. The names follow
  the SDL window's `RV_CURSOR_*` table (`Window.fs`, `Sdl.cursor`), with `default` for the rest.
- `clipboard` with `text`, when the page writes text to the clipboard (`SetClipboard`'s write
  callback, `text/plain`). The read callback returns the last `paste` text.
- `hello` gains `surface`: `panel` or `window`.

### Versions

- The protocol becomes 1.1: new optional messages and one optional field, so a minor bump.
- The extension passes `-panel` only to a host whose Hmr release has it. An older host never sees
  the switch, and its preview opens a window with a note in the panel.
- Extension 0.1.3 never passes `-panel`, so a new host opens a window for it, as before.

## The extension (ranvier-fsharp, `editors/vscode`)

- **`PreviewWire.fs`** is copied again from the released `Protocol.fs` 1.1, with its header naming
  that release. The parity test points at it.
- **The host manager** passes `-panel` when `ranvier.preview.target` is `panel` and the host's Hmr
  version has it. It forwards binary frames to the panel as they come, and the panel's input and
  `drawn` to the pipe. A `clipboard` message writes `vscode.env.clipboard`.
- **The setting** `ranvier.preview.target`: `panel` (the new default) or `native` (a window, as in
  0.1.3). The panel's target picker shows "Native (panel)" and "Native (window)". Picking one
  restarts the host with it for the rest of the VS Code session, without writing the setting. A
  change of the setting applies at the next host start.
- **The webview.**
  - The panel's preview area holds a canvas with a 2D context created with `alpha: false`: the host
    paints premultiplied RGBA onto an opaque page, as the SDL window shows it.
  - A frame is drawn with `putImageData` at its rectangle. The canvas's backing size is the full
    image; its CSS size is that divided by the frame's scale.
  - The canvas takes keyboard focus through a hidden `textarea` laid over it, which also receives
    composition and paste events. A click on the canvas focuses it.
  - Pointer events use the canvas's CSS-pixel offsets. Wheel deltas in lines or pages are
    converted to pixels (16 a line, the canvas height a page).
  - The canvas's CSS `cursor` follows `cursor` messages.
  - "Fit" (the default size in panel mode) sends `resize` with the preview area's size and
    `devicePixelRatio`, through a `ResizeObserver`, at most every 100 ms. A preset sends its size.
  - While no frame has come, the area shows the host's state, as today.
- **`media/preview-hosts.json`** maps Ranvier.View 0.9.0 to the Hmr and Preview releases that
  carry this project.

## Testing

- **Protocol.** The frame header round-trips, and each new request decodes, in the host's tests
  (`PreviewPipeTests.fs`) and the extension's core tests.
- **Host.** A pipe test starts the fixture's preview host with `-panel`, and checks: `hello` says
  `panel`; the first frame is full; a click on the counter's button gives a frame whose rectangle
  covers the button and whose pixels changed; no third frame comes before a `drawn`; `resize` gives
  a full frame at the new size and scale; `cursor` says `pointer` over the button.
- **The existing suites** pass unchanged, so the window path didn't move.
- **Extension.** The host manager test drives the fake host with binary frames and checks they reach
  the panel and that `drawn` and input reach the pipe. The webview test, in jsdom with a stub 2D
  context, checks drawing at the rectangle, the input messages, the cursor and the Fit resize.
- **End to end.** VS Code with the built extension previews the PreviewExamples counter in the
  panel: it renders, a click counts, typing reaches an input, a paste lands once, a copy reaches
  the system clipboard, and an edit reloads in place.

## Done

- Both PRs merged. The Ranvier.View packages released through ShipIt. The extension released as
  0.1.4, with `media/preview-hosts.json` pointing at the new host.
- The end-to-end check above passed with the released packages.

## Left to the builder

- The surface's member names and file layout, within the shape above.
- How the webview batches pointer moves (one per animation frame is enough).
