# Records and Ranvier.View bindings on AstroShowcase: measurement and the gate (Task 10)

The measurement the design asks for in section 6 (`docs/specs/2026-11-28-ranvier-records-and-view-bindings-design.md`),
made on 2026-11-29 at the head of the branch, and the gate. Every figure is labelled **measured here** (run in this task),
**from documentation** or **general knowledge**. Nothing below is a target: where a figure differs from the design's
expectation, the measured value is given and the difference explained. No analysis code was changed to make a figure come out.

Scratch files are under `<scratchpad>`, the session's scratchpad folder. They are not committed.

## 1. Method (measured here)

- **Copies.** `<scratchpad>\astro-rb\asis` is Task 1's copy of AstroShowcase, without `bin` and `obj`, restored. The
  `internal` copy is the same with one edit: `let app: Component<Props> =` at App.fs:1351 became
  `let internal app: Component<Props> =`. Both were restored with `dotnet restore`. The original checkout was only read.
- **Configuration the server analyses (F8).** Loaded as the server loads it (`ProjectSpec.loadFor <fsproj> ""`, no
  `Configuration` property), the options are MSBuild's default Debug: `-o:...\obj\Debug\net10.0\AstroShowcase.dll`,
  `--optimize-`, `--define:DEBUG`, and one `-r:` naming `Ranvier.View.WebCore.Hmr` (probe output, first lines). The
  `#if DEBUG` branch with `Hmr.Dev.RunWith` at Program.fs:80 is therefore in the tree, as Task 1's F8 read it from the source
  (not re-read here), and the hot-reload host is modelled (Task 2's H, section 5 below).
- **Build.** One clean (`--no-incremental`) Release build of `RanvierFSharp.slnx` with the FCS build directory, 3 warnings
  and 0 errors, all three known (section 8). The measurement uses that build.
- **Probe.** `<scratchpad>\lensprobe` (Program.fs, not committed) runs the server's own plan and extract
  (`Rfs.Server.ReactivePlan`, by reflection) over every source file, `Join.build`, then prints, for the whole project:
  each write's hint text (`Queries.writeLenses` and `Queries.LensText.writeParts`) with the sites each part links to, the
  write's targets and the reason it says `+ unknown`; each wake lens; each hazard of `Hazards.all` with its verdict; and the
  nodes, escapes and escaped holder types. For diagnosis it also builds `Join`'s private `Project` by reflection and steps
  the fixpoint one pass at a time.
- **Outputs**, under `<scratchpad>\astro-rb\`: `probe-asis.txt`, `probe-internal.txt`, and for the diagnosis in section 2.5
  `probe-internal-lab.txt` (a third copy, `internal-norender`, edited as described there). The option-off run is
  `offload.log` with its module lists in `offload\`.

## 2. Section 6 items 1 to 5, both copies (measured here)

Totals from the probe, whole project (App.fs 52 writes, Harness.fs 9, Program.fs 1):

| | as is | `app` internal |
|---|---|---|
| source files, fragments, opaque fragments, graph complete | 20, 515, 0, yes | 20, 515, 0, yes |
| nodes | 43: 24 signals, 1 effect, 18 bindings | the same |
| reader edges | 43 | 43 |
| writes | 61 | 61 |
| writes whose hint ends in `+ unknown` | 61 | 61 |
| writes whose target the walk marks unnamed (`TargetUnknown`) | 39 | 25 |
| writes with no target node at all | 0 | 0 |
| writes saying `wakes nothing` | 0 | 0 |
| writes with a `updates N binding(s)` part | 19 | 19 |
| writes with a `may run N effect(s)` part | 40 | 40 |
| writes in a context the graph cannot see (public function or unseen caller) | 52 | 52 |
| nodes that escape | 24 (every signal) | 24 |
| nodes with unseen readers | 10 | 10 |
| nodes whose reads include one the walk cannot resolve (`ReadsUnknown`) | 18 (every binding) | 0 |
| wake lenses | 1 | 1 |
| hazards, any verdict | 8, all RVR003 `Unknown` | 8, the same |
| hazards published (verdict `Violated`) | 0 | 0 |

The 61 hints read the same in both copies: `may run 1 effect + unknown` 29, `updates 1 binding + unknown` 9,
`may run 0 effects + unknown` 8, `may run 1 effect · now + unknown` 5, `updates 1 binding · now + unknown` 3,
`may run 1 effect · updates 1 binding + unknown` 3, and one each of `updates 2 bindings + unknown`,
`may run 1 effect · updates 3 bindings + unknown`, `... updates 8 bindings + unknown` and `... updates 9 bindings + unknown`.
The one wake lens, on the effect at App.fs:856, reads `woken by 12 signals · 40 write sites + unknown` in both.

### 2.1 Item 1: every write through a `State` field names its target

Measured here: no write has an empty target list, so every write through a `State` field names the signal (or signals) of
that field. Where the holder may come from code the graph cannot see, the write also says `+ unknown`. The writes left with
`TargetUnknown`, with the reason, are:

| Group | Sites | as is | `internal` |
|---|---|---|---|
| A. The holder is the parameter of a public function (or of one a public function calls) | App.fs:85 (`writeRow`, called from public `bump` and `cycle`), 114 to 128 (`goTo`, 9 writes), 137 (`togglePlay`), 141 (`cycleTrail`), 149 (`cycleGraphics`), 152 and 153 (`zoomBy`) | 15 | 15 |
| A'. As A, `endLaunch` (private; its caller is a handler whose instance is unknown when `app` is public) | App.fs:996 | 1 | 0 |
| B. The holder is the instance Ranvier.View hands to a handler, mounted hook or `onClick`, and `app` is public. A `Component<'props>` is a Ranvier.View 0.2.0 `TemplateComponent`, whose `Root` (the template's node tree, which carries its handlers and hooks as `Func<obj, ...>` values) and `Setup` are public, so outside code that holds `app` may run the template's handlers and hooks with an instance of its own (measured here from the 0.2.0 assembly's metadata, and read in its source) | App.fs:1006, 1007, 1010, 1012, 1028, 1034, 1052, 1058, 1059, 1110, 1114, 1122, 1328 | 13 | 0 |
| C. The holder is a `State` read back out of `Session.State` (`props.Session.State :?> State`): `Session` has a public constructor and a settable `obj` property, so outside code may store its own value there | Harness.fs:398, 474, 487, 715, 797, 802, 819, 821, 822; Program.fs:43 | 10 | 10 |
| Total | | 39 | 25 |

Every one of the 39 is a holder that may come from unseen code, as the criterion says.

### 2.2 Item 2: `togglePlay`'s write to `s.PlayLabel`

Measured here, in both copies. App.fs:137, `s.PlayLabel.Value <- (if s.Props.Session.Playing then "Pause" else "Play")`, says
`updates 1 binding + unknown`. The `updates 1 binding` part links to App.fs:1100, the binding
`fun (s: State) -> s.PlayLabel.Value`. As expected: the write is in a public function, so `+ unknown`.

### 2.3 Item 3: writes a binding reads

Measured here, in both copies:

- 13 nodes have a binding among their readers. 19 writes target one of them. 0 of the 19 says `wakes nothing`, and each
  of the 19 has a binding part.
- No write says `wakes nothing` at all.
- H3 fires on none of the 19: the 8 H3 hazards are on writes to four signals (App.fs:439, 441, 457, 458) that no binding
  reads, and the probe's count of H3 hazards on a write whose target a binding reads is 0 (section 2.6).

### 2.4 Item 4: the writes keeping `+ unknown`, grouped by reason

Measured here. In both copies every one of the 61 writes keeps `+ unknown`. The reasons (a write may have several):

| Reason | as is | `internal` |
|---|---|---|
| a target node escapes (every signal does) | 61 | 61 |
| the target is unnamed, groups A, A', B, C of section 2.1 | 39 | 25 |
| a target has unseen readers: the node is read by a lambda the walk cannot see (a `Styles.fs` helper's condition, a closure given to Ranvier.D5's renderer) | 14 (nodes: 10) | 14 (nodes: 10) |

Of the 14 in the last row, all 14 also escape, so none of them owes its `+ unknown` to unseen readers alone.

- **Ranvier.Css conditions through helpers (ruling T1-f).** `Styles.fs` has 13 `whenActive` conditions. Each reaches
  Ranvier.Css as a parameter of a project helper, so the walk cannot tell which nodes it reads. They stay unknown: they
  are the `UnknownReaders` row above, as far as the probe can separate them (10 nodes, 14 writes into them, not
  split per cause).
- **The expectation for `internal`.** The design expected about 14 writes in public functions. Measured: the writes in
  public functions that keep an unnamed target are 14 (`goTo` 9, `togglePlay`, `cycleTrail`, `cycleGraphics`, `zoomBy` 2),
  plus `writeRow`, which they call: 15 (group A). The count of writes saying `+ unknown` is not 14 but 61, and
  that is a **finding**, not a count the design allowed for: see 2.5.

### 2.5 Finding: with `app` internal the signals still escape

Measured here. Making `app` internal removes groups A' and B (14 writes), but the 24 signals still escape in the
`internal` copy, so all 61 writes keep `+ unknown`.

Why, from the escaped-types set after the fixpoint, and from the fixpoint's first pass (probe, `Project` read by reflection).
Six holder types escape in both copies: `Host.Session`, `Kit.Flow`, `App.State`, `Harness.ErrorWatch`, `Host.Props` and
`Harness.Run`. A holder type that escapes takes every node in its field sets with it, so `State`'s escape is what escapes the
24 signals. What adds each type in the first pass:

| Type | Cause |
|---|---|
| `Session`, `Flow` | a public class: its constructor is a public function returning a holder of its class (the rule that a public constructor hands a project-built instance to outside code) |
| `ErrorWatch` | `Console.SetError errors` (Harness.fs:346), given to code outside the project |
| `Run` | `body run` (Harness.fs:416), an argument to an opaque function value |
| `State` | two independent causes, below |
| `Props` | stored in `State`'s `Props` field, and holding `Session` |

`State` escapes by two independent causes:

1. **`Hands` to an unmodelled view.** `render d5View (fun (s: State) -> fun () -> ...)` at App.fs:1091, 1381 and 1388 gives
   the template's instance to `d5View`, which is `Renderer.passive` of Ranvier.D5, a view the model does not know. The rule
   (the instance handed to a view that may be one the project did not build escapes its type) is sound and is working as
   designed. The same rule then fires on each template that contains one of these, up to `app`.
2. **A store through a holder that looked unseen on the first pass.** App.fs:963 is
   `props.Session.State <- box state`, in `setup`. The fixpoint's rule is that a value stored through a holder that may be
   unseen code's escapes. On the first pass `setup`'s `props` parameter has no values yet, and a field read whose holder has
   no values resolves as unseen, so the store counts as one and `State` is added to the escaped types. After the fixpoint
   `props` resolves to `Host.Props`, known, and the same store is no longer a store through an unseen holder, but the escape
   was already added, and the set only grows.

Lab check, measured here and not part of the product: a third copy, `internal-norender`, edited in three steps. Each step
still had 61 of 61 writes saying `+ unknown`.
1. The three `render d5View` calls replaced by `()`: `State` is added by cause 2 alone, `Run` by `body run`, `Session` and
   `Flow` by their constructors.
2. Also `body run` replaced by `ignore body`: `Run` leaves the set; `State` is still there by cause 2.
3. Also `type Session internal ()`: `Session` still escapes, through `State`'s field set (`State.Props`, then `Props.Session`);
   `State` is still there by cause 2.

Judgement: this is a precision loss, not a wrong verdict. Escaping is the sound side, and cause 1 is correct. Cause 2
looks like an iteration-order effect, a rule that reads `Resolve(...).Unknown` before the parameters it depends on are
populated, so its result is not monotone. It is reported here and not fixed, as the task requires. I did not test
that removing cause 2 would bring `internal` near 14: `State` would still escape by cause 1 (three `render d5View`
sites), and `Session`, `Flow`, `ErrorWatch` and `Run` would still escape their types. So this measurement does not show
that the design's figure of about 14 is reachable on AstroShowcase without changes to the app itself.

### 2.6 Item 5: the H1 to H3 warnings

Measured here, in both copies: 8 hazards of any verdict, all RVR003 (H3), all verdict `Unknown`. There are 0 H1, 0 H2
and 0 `Violated`, so no warning is published on App.fs, as at the previous plan's measurement (`results/reactive/report.md`,
section 4: "App.fs gets no Ranvier diagnostic at all"). The H3 count on a write whose target a binding reads is 0.

Each `Unknown` is `... escapes, so it may be read where the graph cannot see`. Judged against the source:

| Sites | Node | Truth | Verdict |
|---|---|---|---|
| App.fs:122, 152, 711, 1028 | `goal` (App.fs:457) | read only with `Peek` (App.fs:701, 718): no tracked reader, so the write really wakes nothing | `Unknown` here, because the node escapes. True if published. |
| App.fs:1006, 1010 | `stageElement` (App.fs:458) | read only with `Peek` (App.fs:968) | `Unknown` here. True if published. |
| App.fs:835 | `overlay` (App.fs:439) | read in the closure `fun () -> s.Overlay.Value` given to `render d5View` (App.fs:1091), which Ranvier.D5 runs tracked | `Unknown`, and right to withhold it: published, it would be false. |
| App.fs:842 | `cursor` (App.fs:441) | the same, App.fs:1388 | The same. |

None is a defect. No verdict states something false, and the two H3 claims that would be false (`overlay`, `cursor`, which
Ranvier.D5 reads) are withheld as `Unknown`. The corresponding hints say `may run 0 effects + unknown` (the 8 hints of
that text are these 8 writes).

## 3. Comparison with Task 1's probe (measured here, against `results/reactive/records-probe.md`)

| Task 1 (F1 to F9) | Now | Difference |
|---|---|---|
| F1: 6 holders in 32 types | 6 holder types in the escaped set, and they are the same six | Same. Task 1 named them by what makes them a holder; here each also escapes (section 2.5). |
| F2: 84 stores; 2 store a node-capable value (`set_State <- box state` App.fs:963, `set_StyleEl <- box el`) | the App.fs:963 store is the first-pass cause of `State`'s escape | The graph treats the one store that holds a project holder as a store, and `StyleEl` holds an element, not a node. |
| F4: 30 user-code positions that escape under today's rules | the first-pass causes are `Console.SetError errors`, `body run`, the two public constructors, the `Hands` to `d5View` and the App.fs:963 store | Task 1 counted positions from the typed tree by syntax. The graph resolves each to a holder type: a position matters only when it reaches a holder. Two causes are new since Task 1: the public-constructor rule (Task 3) and `Hands` (Task 5), which Task 1 predates. |
| F4: 2 returns from a private function (`setup`, `propsOf`) | not a cause | A private function's result is not an escape. |
| F5: 18 Ranvier.View binding arguments (16 `Yield`, `input.checked`, `input.value`) | 18 `Binding` nodes | Same. |
| F5: 13 Ranvier.Css `whenActive` conditions, never lambdas at the call site | 0 nodes; the nodes they read carry `UnknownReaders` (10 nodes) | As ruled (T1-f): unknown, not modelled. |
| F5: 32 handlers | no node; the writes in them have a handler context | Handlers are not computations. Their writes are in the 61. |
| F8: Debug, `DEBUG` defined, Hmr 0.1.3, `RunWith` at Program.fs:80 | the same options (section 1) | Same. |
| (previous plan's probe) 25 nodes, 12 reader edges, 61 writes | 43 nodes, 43 reader edges, 61 writes | +18 nodes, the bindings, and +31 edges, the signals the bindings read. The effect's 12 are unchanged, and the writes are the same 61. |
| (previous plan's probe) App.fs writes: 33 with no target at all (`effects 0`, empty target list), 18 with a target that escapes | App.fs: no write without a target. 29 keep the unnamed flag as is, 15 with `app` internal; every write still escapes | Fields are followed by type, so a write through `s.X` names its signal, and `togglePlay`'s now says `updates 1 binding + unknown` where it said `may run 0 effects + unknown`. The 29 and the 15 are the holders that really may come from unseen code (groups A, A', B). The escape of every signal predates this plan: the baseline already had every signal escaping, through the `State` record. |

H1 to H3 counts, for the ruling that the first plan task's hazard count is made here (ruling P1): both copies 0, 0, 8
`Unknown`, 0 published (section 2.6).

## 4. Option off (measured here)

The `rvsmoke` client (scratchpad) on `Rfs.Lsp`'s `LspClient` ran the branch's Release `ranvierautocomplete.exe` on the
`asis` copy with `{"AutomaticWorkspaceInit": true}` and no `RanvierAnalysis`. Managed modules were read with
`dotnet-dump collect --type Mini` and `clrmodules`, the same method as 019e276's check:

| When | Managed modules | `Rfs.Reactive.dll` |
|---|---|---|
| after initialize | 58 | not loaded |
| `App.fs` open and published, 5 s later | 63 | not loaded |
| after one `textDocument/codeLens` (100 lenses, 0 Ranvier) | 81 | not loaded |
| after 20 `codeLens/resolve`, one `textDocument/inlayHint` (998 hints), one `textDocument/hover` and one `textDocument/semanticTokens/full` | 108 | not loaded |

`Rfs.Server.dll`, `Rfs.Checker.dll`, `Rfs.Lsp.dll` and `Rfs.Projects.dll` are among the 108. The previous plan's
report (`results/reactive/report.md`, section 5) shows the same method listing `Rfs.Reactive.dll` as the one new module after a codeLens when the
code path was not isolated, so the method sees the module when it loads. That the lenses and hints are exactly today's is
checked by the Server suite's tests, `with the option off the hints are today's` and the existing option-off lens tests.

## 5. Task 2's H and C (from `results/reactive/view-versions.md`)

- **H, the hot-reload host (from documentation and source, Task 2).** `Ranvier.View.WebCore.Hmr` 0.1.3: `RunWith` renders its
  component with the factory's result as the setup's props and keeps the props only in the host's internal state. It is modelled
  at 0.1.3 only, with Ranvier.View 0.2.0. Under its `dev` path the host moves the instance's `Signal` fields between reloads by
  reflection (ruling X2): the analysis over-approximates this by field sets by site, but a verdict after a hot reload may differ
  from the running app.
- **C, the Ionide client (from the installed 8.1.0 extension files, Task 2).** It declares and handles
  `workspace/inlayHint/refresh`, and forwards an inlay-hint label part's `command` unchanged, so a part linked with
  `fsharp.showReferences` reaches VS Code with the three-argument shape `ranvierCommand` builds. What a running VS Code does
  with a part's command on click is general knowledge, not measured here.

## 6. Gaps, each with its ruling

- **G2's runtime check is not built (ruling T9-1).** Design section 6 item 8 says: G2 cannot be matched by site, because a
  binding's runtime reader is Ranvier.View's render effect for the whole template part, so a traced run would check that each
  part effect's traced reads lie within the union of its bindings' static reads, and that if no headless mount exists, G2 rests
  on static fixtures and the AstroShowcase measurement. A headless mount exists, `Twin.mount` in Ranvier.View's
  `experiments/Ranvier.View.Twin`, but it is source only: not a NuGet package, so a committed fixture cannot reference it. G2
  therefore rests on the static fixtures (`Reactive.View`) and sections 2 and 3 here. A packaged `Ranvier.View.Twin` would let a
  fixture mount a `Component` over the real `Mounting` and `TemplateDom` runtime, with a traced `Ranvier`, and check the
  part-effect rule. G1's field-routed edges are traced (Task 9: `the traced run covers Records`).
- **The strict release comparison (ruling X4).** Ranvier.View and Ranvier.View.Dom 0.3.0, 0.4.0, 0.5.0 and 0.7.0, and
  Ranvier.Css.View 0.2.0, 0.3.0, 0.3.1 and 0.3.2 are not on the checked list, because their public surface differs from the
  baseline's (`results/reactive/view-versions.md`, section 2.4: `Departures.Seam.Before` changed type in Ranvier.View 0.3.0
  and later, 43 SVG element types in 0.7.0, a new type `AppliedStyles` in Ranvier.Css.View 0.2.0 and later). An app on one of
  them is unmodelled, as at 33c5c36: its view lambdas are not classified.
- **Ranvier.Css conditions through helpers (ruling T1-f).** 13 `whenActive` conditions in AstroShowcase reach Ranvier.Css
  as parameters of `Styles.fs` helpers: they stay unknown (section 2.4).
- **The Hmr dev host (ruling X2).** Section 5.
- **Precision costs from Task 5.** Each gives unknown or an escape, never a wrong verdict. What AstroShowcase hits, read from
  the source here:

  | Cost | AstroShowcase |
  |---|---|
  | `List.map` over templates | 0 sites |
  | a template held in a signal | 0 |
  | a choice between two templates handed to a project function | 0 |
  | arrays of view values | 0 |
  | a Template-layer or unchecked view value composed into a Dsl template | 3 sites: `render d5View` at App.fs:1091, 1381 and 1388, whose view is Ranvier.D5's `Renderer.passive`. They are cause 1 of section 2.5. |

  `Element.For` is used three times, over integer ranges (App.fs, `for slot in 0..8`, `for index in 0..11`,
  `for slot in 0 .. RailSlots - 1`), so no template list reaches it.
- **Parked, awaiting the owner.**
  - The RVR001 order check (`Hazards.fs` `ordered`, with its pinned test `a write before the computation reads the node is
    violated once something else wakes it`).
  - Task 3's base-constructor `this`: a base constructor that leaks `this`, with a subclass with node fields, is not escaped.

## 7. Review Focus items and their tests

| Item | Test (file) | Run in the gate |
|---|---|---|
| 1. A lambda that reaches a binding slot as a function value, through a project helper (`Styles.btnWhen`) | `a binding given through a project function is unknown, not missed` (tests/Rfs.Reactive.Tests/ViewTests.fs) | Reactive |
| 2. A generic holder used at two instantiations | `a generic holder's field set spans every instantiation` (RecordTests.fs) | Reactive |
| 3. A release not on the checked list | `an unchecked version classifies nothing` (ViewModelTests.fs) | Reactive |
| 4. A settable field of a holder that escapes | `a settable field of an escaped holder type may hold an unseen node` (RecordTests.fs) | Reactive |
| 5. Hints with the type and parameter hint settings off, and with the option off | `the analysis's hints come whatever the type and parameter hint settings` and `with the option off the hints are today's` (tests/Rfs.Server.Tests/ReactiveServiceTests.fs) | Server |

Also guarded: `the model holds no compiler objects` (ApiModelTests.fs).

On AstroShowcase, item 1 shows as follows (measured here, with the source). The lambda `Styles.btnWhen` is given at
App.fs:1104 reads `current s`, which reads `pages` and `page` (App.fs:80, 445, 446). Both nodes are among the 10 with unseen
readers, and the writes to them say `+ unknown`. No write in the project says `wakes nothing`.

## 8. The gate

Measured here, on 2026-11-29, at the head of the branch. One clean (`--no-incremental`) Release build of `RanvierFSharp.slnx`
with `-p:FickleFcsDir` set to the FCS build directory, then each suite unfiltered, one at a time, with
`dotnet run --project tests/<suite> -c Release --no-build`. The Agent suite ran with its own `RFS_STATE_DIR`. Each run had a
watcher with a time limit (Server 25 minutes, with a stack snapshot before any stop; Checker 120; the others 30). No run
hung.

| Suite | Passed | Failed | Errored | Ignored |
|---|---|---|---|---|
| Rfs.Reactive.Tests | 215 | 0 | 0 | 2 |
| Rfs.Server.Tests | 796 | 0 | 0 | 0 |
| Rfs.Decl.Tests | 245 | 0 | 0 | 0 |
| Rfs.Harness.Tests | 84 | 0 | 0 | 1 |
| Rfs.Checkpoint.Tests | 12 | 0 | 0 | 0 |
| Rfs.Agent.Tests | 44 | 0 | 0 | 0 |
| Rfs.Lsp.Tests | 23 | 0 | 0 | 0 |
| Rfs.Checker.Tests (ruling T10-1, run last) | 446 | 0 | 0 | 0 |

- The Server suite ran once. It did not hang, and the known flake (`References.cancelling ends the request during the scan,
  with a read held`) did not error, so no re-run was needed. It took 11 minutes 42 seconds.
- The Checker suite took 47 minutes 42 seconds. The addendum quotes 444 tests at the previous plan's baseline; this run has
  446. This plan's range changes no file under `src/Rfs.Checker` or `tests/Rfs.Checker.Tests` (`git diff --stat` over the
  range is empty), so the two extra tests predate this plan, or the 444 was counted differently.

**Build warnings.** 3 warnings and 0 errors, all three known and none from this plan (paths shortened):

```
src\Rfs.Server\Workspace.fs(684,9): warning FS3511: This state machine is not statically compilable. A 'let rec' occurred in the resumable code specification. An alternative dynamic implementation will be used, which may be slower. Consider adjusting your code to ensure this state machine is statically compilable, or else suppress this warning.
tests\Rfs.Server.Tests\PublishFixTests.fs(257,35): warning FS0066: This upcast is unnecessary - the types are identical
tests\Rfs.Server.Tests\ReferencesIndexTests.fs(381,23): warning FS3511: This state machine is not statically compilable. A 'let rec' occurred in the resumable code specification. An alternative dynamic implementation will be used, which may be slower. Consider adjusting your code to ensure this state machine is statically compilable, or else suppress this warning.
```
