# Records and Ranvier.View bindings on AstroShowcase: measurement and the gate (Task 10)

The measurement the design asks for in section 6 (`docs/specs/2026-11-28-ranvier-records-and-view-bindings-design.md`),
made on 2026-11-29 at the head of the branch, and the gate. Every figure is labelled **measured here** (run in this task),
**from documentation** or **general knowledge**. Nothing below is a target: where a figure differs from the design's
expectation, the measured value is given and the difference explained. No analysis code was changed to make a figure come out.

Scratch files are under `<scratchpad>`, the session's scratchpad folder. They are not committed.

**Re-measured after the final review's fix wave** (ruling FW-7), on 2026-11-29, with commits 780b133 (C1: what Ranvier.View
hands a function value), 921add8 (I2: a project class's subclasses escape with it), c1d08a2 (I1 pinned, no code change)
and 70dcfeb (an interface is never plain for structural equality) on top of 8432b0b; the probe at 70dcfeb reads the same as
at c1d08a2. Same copies, same probe, same method, Release build. Every count in sections 2, 3 and 6 reads the same as
at 8432b0b, and so do the hazards (section 2.6: no new H1 to H3 warning, none `Violated`). What moved: the escaped-type set
has one more type, which holds no node (section 2.5); the gate is this wave's (section 8); section 9 gives a timing. Why the
fixes move no count here, measured here and read in the source:
- C1 applies where the instance's type is named. On both copies the walk emits no `Lends` event and no new escape of an
  instance. The lambdas that reach Ranvier.View through a project helper go through the generic `Styles.fs` helpers over
  `'instance` (ruling T1-f), where the instance's type has no name, so there is nothing to lend or escape.
- I2 applies to project class hierarchies. The walk emits no `Extends` event: AstroShowcase's one `inherit` is of
  `TextWriter` (Harness.fs:215).
- The probe outputs are `<scratchpad>\fw\rb\probe-asis-1.txt` to `-3.txt` (three runs, identical apart from the timing line)
  and `probe-internal.txt`. The 8432b0b outputs are kept in `<scratchpad>\astro-rb\`.

## 1. Method (measured here)

- **Copies.** `<scratchpad>\astro-rb\asis` is Task 1's copy of AstroShowcase, without `bin` and `obj`, restored. The
  `internal` copy is the same with one edit: `let app: Component<Props> =` at App.fs:1351 became
  `let internal app: Component<Props> =`. Both were restored with `dotnet restore`. The original checkout was only read.
- **Configuration the server analyses (F8).** Loaded as the server loads it (`ProjectSpec.loadFor <fsproj> ""`, no
  `Configuration` property), the options are MSBuild's default Debug: `-o:...\obj\Debug\net10.0\AstroShowcase.dll`,
  `--optimize-`, `--define:DEBUG`, and one `-r:` naming `Ranvier.View.WebCore.Hmr` (probe output, first lines). The
  `#if DEBUG` branch with `Hmr.Dev.RunWith` at Program.fs:80 is therefore in the tree, as Task 1's F8 read it from the source
  (not re-read here), and the hot-reload host is modelled (Task 2's H, section 5 below). The probe's line
  `calls to ...RunWith in the tree: 0` is so by design: `RunWith` is a modelled view call (ViewModel.fs:215), walked as
  Ranvier.View calls are, not a project `Call` event.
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
24 signals. Since the fix wave a seventh type is in the set, `Stage.Engine`, which holds no node (8432b0b: six). What adds
each type in the first pass:

| Type | Cause |
|---|---|
| `Engine` (since the fix wave) | `flush batch` (Stage.fs:412), a call from one of `Engine`'s `let` functions to another, whose receiver is `this`. Since I2, `this` in a project class is a holder value of its class even when the class holds no node, and the receiver of a member of a class that holds no node escapes (the callee's walk cannot follow it). `Engine` has no field set and no subclass, so its escape changes no node. |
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

The final review adds that two more rules read an empty intermediate state as unseen in the same way: `ResolveIn`'s
top-level rule that a `Bound` name with no values is unknown (Join.fs:299-300 at the fix wave's head), and the `Hands` rule
(Join.fs:431 and :680). The follow-up that tells "no values yet" from "unseen" is not fixed here (ruling T10-2). The `Lends`
rule the fix wave adds avoids it: it counts a function value with no lambda as unseen only once the fixpoint has settled.

**Fixed afterwards** (2026-11-29, the commit after 9846ced on its own branch, whose message argues the soundness): the field
read's rule and the top-level `Bound` rule now read absence only once the fixpoint has settled, as `Lends` does, and
`Settle` first derives the Envs again from the converged state. Measured here with the probe above (a Debug build of it),
before at 9846ced and after on that branch, on `asis` and on the lab copy `internal-norender` (step 3 above):

| | `asis` before | `asis` after | `internal-norender` before | `internal-norender` after |
|---|---|---|---|---|
| escaped holder types | 7: `Engine`, `ErrorWatch`, `Flow`, `Props`, `Run`, `Session`, `State` | the same 7 | 6: `Engine`, `ErrorWatch`, `Flow`, `Props`, `Session`, `State` | 3: `Engine`, `ErrorWatch`, `Flow` |
| nodes that escape | 24 | 24 | 24 | 0 |
| writes whose hint ends in `+ unknown` | 61 of 61 | 61 of 61 | 61 of 61 | 31 of 61 |
| writes with `TargetUnknown` | 39 | 39 | 25 | 23 |
| RVR003 verdicts | `Unknown` 8 | `Unknown` 8 | `Unknown` 8 | `Unknown` 2, `Violated` 6 |

- On `asis`, `State` now enters the escaped types through `Hands` at App.fs:1380 (cause 1, `render d5View`), and no
  longer through the store at App.fs:963 (cause 2). As expected, every write keeps `+ unknown`.
- On `internal-norender`, cause 2 was the last cause of `State`'s escape, and `Props` and `Session` escaped only through
  `State`'s field sets. The 6 verdicts published as `Violated` are dead writes, and each is true on that copy: `goal`
  (App.fs:711, 1028) and `stageElement` (App.fs:1006, 1010) are read only with `Peek`; `overlay` (App.fs:835) and
  `cursor` (App.fs:842) lost their only readers, the closures given to `render d5View`, when the lab edit replaced those
  calls with `()`. On AstroShowcase itself the `overlay` and `cursor` writes have a reader, and there they stay `Unknown`.
- Time, `asis`, the probe's `Join.build` (first build, then again in the same process; two runs each, Debug build of the
  probe): before 601 and 509 ms, 598 and 499 ms; after 758 and 601 ms, 728 and 626 ms. The rebuild of the Envs is the
  difference: it walks only the calls, from the last event back, in 3 passes and about 85 ms, where the first fixpoint
  takes 8 passes and about 240 ms (the probe's phase timing, a fresh `Project` by reflection). The settled fixpoint is
  one pass on `asis`, before and after.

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
| F1: 6 holders in 32 types | 6 holder types in the escaped set, and they are the same six; since the fix wave the set also has `Stage.Engine`, which holds no node | Same. Task 1 named them by what makes them a holder; here each also escapes (section 2.5). `Engine` is not a holder: it is in the set because `this` in a project class is now a holder value of the class (I2). |
| F2: 84 stores; 2 store a node-capable value (`set_State <- box state` App.fs:963, `set_StyleEl <- box el`) | the App.fs:963 store is the first-pass cause of `State`'s escape | The graph treats the one store that holds a project holder as a store, and `StyleEl` holds an element, not a node. |
| F4: 30 user-code positions that escape under today's rules | the first-pass causes are `Console.SetError errors`, `body run`, the two public constructors, the `Hands` to `d5View` and the App.fs:963 store (since the fix wave also `flush batch` at Stage.fs:412, which escapes `Engine` and no node) | Task 1 counted positions from the typed tree by syntax. The graph resolves each to a holder type: a position matters only when it reaches a holder. Two causes are new since Task 1: the public-constructor rule (Task 3) and `Hands` (Task 5), which Task 1 predates. |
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
  at 0.1.3 to 0.1.8 (the same source), with Ranvier.View 0.2.0 to 0.7.0 (`view-versions.md` §3.1). Under its `dev` path the host moves the instance's `Signal` fields between reloads by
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
- **The release comparison (ruling X8, which replaces X4's "a release enters only when its column reads same").** A release
  enters the checked list when its source commit is found, its runtime is ok, its member table equals the baseline's, and every
  other difference of its public surface is outside the surface and unreachable from it (4a), an inert addition (4b), or a body
  change that adds no reactive call and no call of a function argument, and moves no call of a function argument between
  tracked and untracked code (4c)
  (`results/reactive/view-versions.md`, section 2.4). Under it Ranvier.View and Ranvier.View.Dom 0.3.0 to 0.7.0
  (`Departures.Seam.Before` changed type: 4a; 43 SVG element types in 0.7.0: 4b), Ranvier.Css.View 0.2.0 to 0.3.2
  (`AppliedStyles.count` and `after`: 4b; its `record` calls: 4c) and Ranvier.View.WebCore.Hmr 0.1.4 to 0.1.8 (the same source
  as 0.1.3) are on the list, the host with Ranvier.View 0.2.0 to 0.7.0. An app on any other release is unmodelled, as at
  33c5c36: its view lambdas are not classified.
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
- **Fixed after this gate.**
  - The RVR001 order check (`Hazards.fs` `ordered`). A memo between N and C, and a node nothing writes, no longer count
    as another waker, so `@wgWrite` is unknown (its test is now `a write before the computation reads the node is
    unknown when the other node it reads is never written`). AstroShowcase has 0 H1 hazards (section 2.6), so no figure
    in this file moves.
  - Three more shapes no longer count as another waker. Each is now unknown, each has its own test, and nothing else
    moves:
    - a node that stands for many instances (a synthetic graph, beside a one-instance control that stays violated);
    - a node only C writes, on some runs (`@wkWrite`);
    - an escaped memo, async value or boundary (`@wlWrite`).
  - A waker written once at module initialisation, before C is created, is still violated, though C runs once. The
    write's contexts are `TopLevel` and `UnknownContext`, and the graph has no order between a write and a create.
    Measured on a probe fixture; not fixed.
- **Closed in the fix wave.** Task 3's base-constructor `this` (8432b0b: a base constructor that leaks `this`, with a
  subclass with node fields, was not escaped) is fixed by I2 (921add8), as is the wider case the final review found, a base's
  `let` function reached through a base member. The tests are in `Reactive.Records`.
- **Found in the fix wave, not fixed (measured here on probe fixtures, reported to the controller).**
  - **A generic helper's instance (ruling T1-f).** A Ranvier.View lambda or function value inside a project helper over a
    type parameter gets an instance whose type the view model cannot name. When it passes that instance on to code the graph
    cannot see, the instance's type does not escape: a probe lambda that gives its instance to `Console.WriteLine` left the
    signal in it with `Escapes` false. AstroShowcase's 13 `whenActive` conditions are of this shape. There `State` escapes by
    other causes (section 2.5), so no AstroShowcase figure rests on it.
  - **A component's `Setup` and `Root` (I1's check).** In Ranvier.View 0.2.0 to 0.7.0, `Component<'props>` inherits
    `TemplateComponent`, whose `Setup` (the setup function) and `Root` (the template's node tree, with its bindings, handlers
    and hooks as `Func<obj, ...>` values) are public, and `Setup` has a public constructor. The analysis gives a public
    component outside props and, through the parts the component is built from (ruling T5-6), an outside instance for its
    template (section 2.1 group B). It does not model outside code that runs the setup itself and keeps the instances it
    builds, which would escape the instance's type, nor outside code that runs the template's handlers or bindings in a
    context of its own.
  - **A project subclass of a Ranvier node class with its own `Equals` (ruling FW-15).** Structural equality (`=`) on a
    holder treats a field of a Ranvier node type as plain, because `Signal`, `Memo`, `Effect` and `AsyncMemo` are unsealed
    and treating them as not plain would make `=` on every holder of nodes escape its type. A project class that inherits one
    of them and overrides `Equals` to hand the other value to unseen code would launder that value's nodes through `=`. Read
    from the source, not shown on a probe.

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

Measured here, on 2026-11-29, at the head of the branch, at 8432b0b (Task 10) and again after the fix wave (FW-8). Each
time: one clean (`--no-incremental`) Release build of `RanvierFSharp.slnx` with `-p:FickleFcsDir` set to the FCS build
directory, then each suite unfiltered, one at a time, with `dotnet run --project tests/<suite> -c Release --no-build`. The
Agent suite ran with its own `RFS_STATE_DIR`. Each run had a watcher with a time limit (Server 25 minutes, with a stack
snapshot before any stop; Checker 120; the others 30).

| Suite | 8432b0b: passed, failed, errored, ignored | 70dcfeb, after the fix wave: passed, failed, errored, ignored |
|---|---|---|
| Rfs.Reactive.Tests | 215, 0, 0, 2 | 225, 0, 0, 2 (the 10 new tests of C1, I2, I1 and FW-9) |
| Rfs.Server.Tests | 796, 0, 0, 0 | 796, 0, 0, 0 (the second run; the first hung, below) |
| Rfs.Decl.Tests | 245, 0, 0, 0 | 245, 0, 0, 0 |
| Rfs.Harness.Tests | 84, 0, 0, 1 | 84, 0, 0, 1 |
| Rfs.Checkpoint.Tests | 12, 0, 0, 0 | 12, 0, 0, 0 |
| Rfs.Agent.Tests | 44, 0, 0, 0 | 44, 0, 0, 0 |
| Rfs.Lsp.Tests | 23, 0, 0, 0 | 23, 0, 0, 0 |
| Rfs.Checker.Tests (ruling T10-1, run last) | 446, 0, 0, 0 | 446, 0, 0, 0 (46 minutes) |

The 70dcfeb column is one clean build at 70dcfeb and every suite run against it with `--no-build` (this commit changes
only Markdown). The fix wave's own runs, at c1d08a2's code before 70dcfeb, are in the bullets below.

- At 8432b0b the Server suite ran once. It did not hang, and the known flake (`References.cancelling ends the request during
  the scan, with a read held`) did not error, so no re-run was needed. It took 11 minutes 42 seconds.
- At 70dcfeb the Server suite's first run hung: it stopped printing about 11 minutes in and was stopped at 25 minutes, after
  a `dotnet-stack` snapshot taken before the stop. 37 threads, with 44 frames in `PublishFixTests`' burner closure
  (`PublishFixTests+burners@84`): the known hang of `Publish fixes / 500 back-to-back edits keep the editor's text`. No test
  failed or errored before it. While it hung, the test process held 21.6 of this machine's 24 cores and every other process
  together about 2, so the starvation comes from the burners, not from other load. The one re-run, on the same build,
  passed: 796 of 796 in 11 minutes 29 seconds.
- In the fix wave's own runs, at c1d08a2's code, the Server suite hung in both runs, so they have no pass.
  - Run 1 stopped printing about 10 minutes in and was stopped at 25 minutes, after a `dotnet-stack` snapshot: 22 of its
    36 threads are in `PublishFixTests`' CPU burners, the known hang of `Publish fixes / 500 back-to-back edits keep the
    editor's text`. Before the hang one test errored: `Completion.an edit of the file cancels an ad hoc check, and the read
    runs on its text` counted 3 ad hoc checks where it expects 1. The `Completion` lists, run alone, pass on this tree and at
    8432b0b (232 of 232 each, the latter in a detached worktree since removed), so the error is not this wave's: it came
    while the burners held every core.
  - Run 2 also stopped printing about 10 minutes in, with no error before, and was stopped at 25 minutes. Its snapshot
    file is empty, so it does not show where the run hung: that run's script redirected `dotnet-stack`'s output with `*>`,
    which writes nothing; the 70dcfeb runs pipe it to the file instead.
  - The known flake did not error in either run. The `Server.Reactive` list, run alone as a working check and not as the
    gate, passes (49 of 49).
- At 8432b0b the Checker suite took 47 minutes 42 seconds. The addendum quotes 444 tests at the previous plan's baseline; this run has
  446. This plan's range changes no file under `src/Rfs.Checker` or `tests/Rfs.Checker.Tests` (`git diff --stat` over the
  range is empty), so the two extra tests predate this plan, or the 444 was counted differently.

**Build warnings.** 3 warnings and 0 errors, all three known and none from this plan, the same three in every build (paths
shortened):

```
src\Rfs.Server\Workspace.fs(684,9): warning FS3511: This state machine is not statically compilable. A 'let rec' occurred in the resumable code specification. An alternative dynamic implementation will be used, which may be slower. Consider adjusting your code to ensure this state machine is statically compilable, or else suppress this warning.
tests\Rfs.Server.Tests\PublishFixTests.fs(257,35): warning FS0066: This upcast is unnecessary - the types are identical
tests\Rfs.Server.Tests\ReferencesIndexTests.fs(381,23): warning FS3511: This state machine is not statically compilable. A 'let rec' occurred in the resumable code specification. An alternative dynamic implementation will be used, which may be slower. Consider adjusting your code to ensure this state machine is statically compilable, or else suppress this warning.
```

## 9. Timing of one graph build (measured here, after the fix wave)

Ruling FW-6: a measurement, not a target. On this machine, with the Release build of the fix wave's head, the lens probe on
the `asis` copy, three runs, each a fresh process. Each run times with `Stopwatch` the extraction of every source file (the
server's plan and extract through `ProjectGraph.ReadFile`, with the check results already in hand) and `Join.build` over the
515 fragments, then the same two steps again in the same process.

| | run 1 | run 2 | run 3 | median |
|---|---|---|---|---|
| extraction, first build in the process | 6392 ms | 6453 ms | 6151 ms | 6392 ms |
| join, first build | 571 ms | 605 ms | 567 ms | 571 ms |
| extraction, the same build again | 3322 ms | 3130 ms | 3228 ms | 3228 ms |
| join, again | 448 ms | 447 ms | 456 ms | 448 ms |

The `internal` copy, one run: 6388 ms and 586 ms, then 3183 ms and 474 ms. That the first build costs more is the JIT and
first-use work of the walk (general knowledge, not separated here).
