# Hold spike: how VS Code delivers a held key to a language-server command

Run on 2026-11-30. It fixes the hold timing of the "hold to show hints" feature (spec
`docs/specs/2026-11-29-ranvier-hint-display-design.md`, plan `docs/plans/2026-11-30-ranvier-hint-display.md`).

Every figure is labelled: **measured here** (this run) or **read from the installed VS Code**.

## Setup

- VS Code 1.148.0, Ionide 8.1.0, Windows 11, the owner's machine, the owner's "ionide" profile with Vim mode on.
- Spike server: a copy of the server at e0824e6 that advertised `ranvier.hold` and `ranvier.toggle` in
  `executeCommandProvider` and appended each `workspace/executeCommand` arrival to a log.
- Temporary keybindings, removed afterwards (file restored byte for byte), both `when: editorLangId == fsharp`:
  `alt+b` runs `ranvier.hold` with args `["bindings","fields"]`; `alt+n` runs `ranvier.toggle` with args `["everything"]`.
- Workspace: the solution form (one folder plus `FSharp.workspacePath` pointing at the example .sln).

## Method, and why the timing source changed

The owner held alt+b, alt+n, alt+b, alt+n: four holds of about 1.2 to 2.3 s. No lone taps were recorded.

The server's arrival log stayed empty. The server answered every press with JSON-RPC MethodNotFound, "No method by the
name 'workspace/executeCommand' is found" (see Findings). Ionide registered both commands and VS Code sent one request per
press, so the timing was read from the extension host log (`%APPDATA%\Code\logs\<session>\window2\exthost\exthost.log`):
one timestamped error line per press, written when the server's error reply reached the client (ms resolution). This is
client-side reply time, not server arrival time. The gaps include the extension host's scheduling jitter (for example 46
then 18 ms), which the server would also see.

## Results

| Id | Question | Result |
|----|----------|--------|
| S1 | First-repeat delay | 499, 502, 511, 489 ms (measured here) |
| S2 | Repeat gaps | 142 gaps: median 31 ms, p95 49 ms, max 61 ms, min 18 ms, 5 over 50 ms (measured here) |
| S3 | Do both keys fire, and what reaches the server | Both keys fire their commands and reach the server (it replied to each). The method was unrouted, and the argument JSON shape at the server was not observed (measured here) |
| S4 | Does a held toggle key repeat | Yes, the two alt+n holds repeat, so a toggle must flip once per press (measured here) |
| S5 | `editor.inlayHints.maximumLength` default | 43 (read from the installed VS Code 1.148.0, `workbench.desktop.main.js`, `maximumLength:43`) |

No other binding consumed alt+b or alt+n in that profile (each press reached the command), so they stay the README's
example keys.

## Raw gaps per hold (ms, first value is the first-repeat delay)

- Hold 1, `ranvier.hold`, 55 presses, 2271 ms: 499 31 49 30 31 44 28 21 31 31 46 31 31 37 26 30 32 31 41 38 32 30 31 30 38 28 28 47 30 40 25 29 30 32 32 50 27 31 31 31 31 31 37 41 42 27 30 27 30 32 30 31 61 31
- Hold 2, `ranvier.toggle`, 42 presses, 1821 ms: 502 32 50 39 18 31 33 29 31 46 52 27 24 28 25 32 31 31 56 29 27 40 18 31 32 31 52 26 30 31 31 40 23 30 47 31 30 36 27 32 30
- Hold 3, `ranvier.hold`, 23 presses, 1195 ms: 511 30 33 30 32 30 48 30 31 31 31 32 31 32 50 27 31 31 31 30 37 26
- Hold 4, `ranvier.toggle`, 30 presses, 1421 ms: 489 51 27 31 31 31 40 23 46 30 32 30 37 39 18 30 47 32 32 33 28 31 31 48 30 31 31 31 31

## Findings

1. **`workspace/executeCommand` is unrouted.** `Server.fs`'s `handlings ()` keeps only the methods in its `implemented`
   set, and that set lacks `workspace/executeCommand`; the handler alone is unreachable. Task 6 adds the method to the set.
2. **The two-folder example workspace loads one project.** In the two-folder form Ionide loaded only one project, so
   `Views.fs` was missing. The solution form (one folder plus `FSharp.workspacePath`) loaded both. The example
   workspaces should use the solution form.

## Constants

The plan's pre-registered rule kept 700 ms (hold delay) and 150 ms (repeat floor) only if S1 < 650 ms and S2 max < 50 ms.

- S1 passed: the slowest first repeat was 511 ms.
- S2 failed: the largest repeat gap was 61 ms.

Ruling (the controller's): `holdDelayMs` stays 700 (S1 median is about 500, plus 200; the slowest first repeat leaves
189 ms). The repeat floor becomes 200 ms (3 x S2 max = 183, rounded up). Cost: a held key hides the hints about 200 ms
after release instead of 150. The design section 5.2 and the plan now say 200.
