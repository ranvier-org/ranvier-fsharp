<!-- Appendix to 2026-11-28-ranvier-records-and-view-bindings-design.md. Research of 2026-11-28 against the Ranvier.View
     checkout at 0.3.0 (authoring surface identical to 0.2.0). Paths are relative to the ranvier-release folder that
     holds the Ranvier.View, Ranvier, Ranvier.Css and AstroShowcase checkouts. -->

# Ranvier.View: members that run a user function as a tracked reader

All paths are under Ranvier.View\src unless stated. "(inferred)" marks what I did not read directly.

## 0. Version check

- AstroShowcase uses PackageReferences, not ProjectReferences: `Ranvier.View` 0.2.0, `Ranvier.View.Dom` 0.2.0, `Ranvier.View.WebCore.Sdl` 0.2.1, `Ranvier.Css` / `Ranvier.Css.View` 0.1.1 (AstroShowcase\AstroShowcase.fsproj:42-51). No Directory.Packages.props exists in AstroShowcase or its parent.
- The source checkout is at 0.3.0 (Ranvier.View\Ranvier.View.fsproj:18; Ranvier.View.Dom 0.3.0). Git: commit 2ecd89e (2026-11-16) set 0.2.0, and 86baf3a (2026-11-18) set 0.3.0. There are no git tags.
- `git diff --stat 2ecd89e HEAD -- src/Ranvier.View src/Ranvier.View.Dom` lists 15 files, and none is Dsl.fs, Template.fs, TemplateSugar.fs, Typed.fs, Representation.fs or Generated/HtmlDsl.fs. The authoring surface is therefore identical between 0.2.0 and the checkout.
- The runtime files changed: Mounting.fs, Binding.fs, Scheduling.fs, Placement.fs, TemplateDom.fs and others. In 0.2.0 TemplateDom.fs still had exactly two `Api.createEffect` calls (lines 1346 and 1409, via `git show 2ecd89e:...`). The HEAD calls are at 1440 and 1515, so the render/isolated effect structure is the same.
- Conclusion: the checkout matches 0.2.0 for everything the analysis needs. Runtime internals are cited from HEAD.
- The NuGet cache has 0.2.0 and 0.3.0 of Ranvier.View and Ranvier.View.Dom (the local NuGet package cache).

## 1. The model in one paragraph

`TemplateView<'inst>` is a static tree built once, usually in a module-level `let`. Every dynamic part stores the user lambda as a `Slot.Read: Func<obj,obj>` that boxes `read (unbox instance)` (Template.fs:2339-2345, Slot type 197-203). Nothing runs at the call site. When a component is mounted, `Component.template`'s `setup` runs once, untracked, and returns the instance (the `State` record). The DOM backend then creates ONE `Api.createEffect` per template part, and that effect calls every render slot's `Read` with the instance. Reading `s.PlayLabel.Value` inside the lambda therefore subscribes that part's single render effect.

## 2. TemplateView / Component: how templates get State and when bindings run

- `Component.template (setup: Setup -> 'props -> 'inst) (view: TemplateView<'inst>) : Component<'props>` (Dsl.fs:415) calls `DslParts.defineView` (Template.fs:3393-3398). It stores `Func<Setup,obj,obj>(fun context props -> box (setup context (unbox props)))` plus the template root node. The template tree is built before any mount (the `div (...) { ... }` expression is evaluated at module init). AstroShowcase: `Component.template setup (div ...)` at App.fs:1352; `TemplateView<State>` values at App.fs:999, 1095, 1138, 1195, 1285.
- Mount-time order (TemplateDom.fs): `setUp` (line 2186) runs `template.Setup.Invoke` under `Api.untrack` (1677-1679), so signal reads in setup are untracked and run once. Then `stateFor` (1395-1409) stores the instance in `state[StateInstance]`. Then `bind` (1578) writes static properties, starts effects, attaches events, and registers placed hooks.
- Inlined children (`render`, ChildNode) get their own part and their own `stateFor` and `bind` (TemplateDom.fs:2260-2285). Child setup is `setUpChild` (1685-1687), untracked, with props read from the owning part's instance.
- Effects per part (TemplateDom.fs:1416-1543, `tables` split at 909-913):
  - Every slot whose Mode is not `IsolatedMode` goes into `RenderSlots`. That includes `DirectMode` (Source) slots. They are all evaluated inside ONE `Api.createEffect` per part (`startRender`, createEffect at 1440). The loop `for k in 0 .. renderCount-1 do slot.Read.Invoke instance` (1447-1470) reads all slots, collects the values, then writes them via `Api.untrack commitRender` (1473). Consequence: a change to any signal read by any lambda of a part re-runs every lambda of that part. Commit is cut off by each slot's `Same` comparer (1330-1356), so DOM writes happen only for changed values.
  - Slots marked `IsolatedMode` (via `isolated`) get their own effect each (`startIsolated`, createEffect at 1515; called per slot at 1611).
  - `bind` calls `startRender` only if `RenderSlots.Length > 0` (TemplateDom.fs:1607-1608).
- So in `barView` (App.fs:1095-1100) the `fun (s: State) -> s.PlayLabel.Value` lambda is not stored in an effect of its own. It is one entry in the render-slot list of the part that owns barView. That part is either the whole `app` template or an inlined child (inferred: barView is a plain `TemplateView<State>` value yielded into the parent, so it shares the parent's part, Part 0). Each `Component.template` instance (and each inlined `render` child) has one render effect.
- Lambdas run again on re-run: yes, many times. They also run once at mount (first effect run), including under hydration if server HTML is adopted.
- Server render (Server.fs:139-197, 259) runs the reads untracked in a new graph (documented at Server.fs:259 "The render runs untracked"). Not a tracked reader.

## 3. Members that run a user function as a TRACKED reader

All of these end up as `Slot.Read` unless noted. The names are in the `Ranvier.View.Dsl` namespace (current API; AstroShowcase opens `Ranvier.View.Dsl` at App.fs:15).

### 3.1 Funnel primitives (module `TemplateParts`, Template.fs:2651; `[<EditorBrowsable Never>]` but public)

| Primitive | file:line | user function | argument | Wrapped by |
|---|---|---|---|---|
| `TemplateParts.readText (read: 'inst -> string)` | Template.fs:2734 | read | instance | TextSlotNode, RenderMode -> part render effect |
| `TemplateParts.readAttribute name (read: 'inst -> string option)` | Template.fs:2691 | read | instance | AttributeTarget slot, RenderMode |
| `TemplateParts.readProperty html write (read: 'inst -> 'value)` | Template.fs:2718 | read | instance | PropertyTarget slot, RenderMode |
| `TemplateParts.propertyWith html write read same` | Template.fs:2740 | read | instance | as readProperty, custom comparer |
| `TemplateParts.readUnsafeHtml (read: 'inst -> UnsafeHtml)` | Template.fs:2841 | read | instance | ContentTarget slot, RenderMode |
| `TemplateParts.sourceText / sourceAttribute / sourceProperty / propertyFrom / sourceUnsafeHtml` | Template.fs:2737, 2695, 2721, 2748, 2844 | a `Source` (see 4) | instance | DirectMode slot, evaluated in the render effect |

`isolatedPart` / `isolatedView` (Template.fs:2667-2675) rewrite a DynamicPart or text slot to `IsolatedMode`, which means its own effect (Dsl.fs:117, 269, 312).

Counts in the generated DSL (grep of Generated/HtmlDsl.fs): `TemplateParts.readProperty` 446, `readAttribute` 58, `sourceProperty` 446, `sourceAttribute` 58, `propertyWith` 2, `propertyFrom` 2, `readText` 1, `sourceText` 1. These are the same function-or-source overloads repeated per attribute and per element, and all go to the funnel members above.

### 3.2 Public Dsl members (Ranvier.View.Dsl)

All `read` arguments are called with the instance (`'inst`, e.g. `State`), in the part's render effect (one createEffect per part, TemplateDom.fs:1440) unless the member says otherwise. They re-run whenever a signal they read changes.

- Child text:
  - `Element<'native,'inst>.Yield(read: 'inst -> string)` (Generated/HtmlDsl.fs:7109-7110) -> `TemplateParts.readText`. This is the `button (...) { fun (s: State) -> s.PlayLabel.Value }` form: the lambda is yielded as a child of the element CE.
  - `Dsl.text (read: 'inst -> string) : TemplateView<'inst>` (Dsl.fs:308) -> readText.
  - `Element.Yield(source: Source<'inst,string>)` (HtmlDsl.fs:7112) and `Dsl.from` + `text` (see 4).
- Attributes and properties on every element (generated; e.g. `button.disabled(read: 'i -> bool)`, `button.type(read ...)` in the `button<'i>` type at HtmlDsl.fs:7304+, `ButtonProps<'inst>` at HtmlDsl.fs:1884+; hundreds of names):
  - Attribute overload `(read: 'inst -> T)` -> `readAttribute`. For bool attributes the lambda is wrapped `fun instance -> presence (read instance)`.
  - Property overload `(read: 'inst -> T)` (members on `Props.*Props<'inst>` types, reached through `element.props`) -> `readProperty`.
  - `TagBase.attribute(name, read: 'inst -> string option)` (Dsl.fs:130-131), `data(suffix, read)` (142-143), `aria(suffix, read)` (154-155), `style(read: 'inst -> string)` (166-167) and `style(read: 'inst -> string option)` (169-170) -> `readAttribute`.
  - `TagBase.unsafeHtml(read: 'inst -> UnsafeHtml)` (Dsl.fs:253-254) -> `readUnsafeHtml`.
  - Property helpers on `Props.ElementProps` (HtmlDsl.fs:12-30): `propertyWith(write, read, same)` -> `propertyWith`; `propertyFrom` -> `propertyFrom`.
- Document head: `Document.title(read: 'inst -> string)` (Dsl.fs:281-282) -> `DslParts.readDocumentTitle` (Template.fs:3285), and `Document.meta/link(parts...)` with dynamic parts (Dsl.fs:288-297). Head entries are bound by `startBinding` in Mounting.fs:3436-3444 (an `Api.createEffect`; Synchronous branch at Mounting.fs:3021, queued branches use `Binding.QueuedBinding.Start` -> `Api.createEffect`, Binding.fs:103-109). Bound once the instance is placed (inferred from "shown once the instance is placed", Dsl.fs:275).
- Regions (their own tracked computations, not the part's render effect):
  - `Dsl.matchWith (read: 'inst -> 'union) (arms: 'union -> Arm)` (Dsl.fs:332 -> DslParts.matchWith, Template.fs:3349). `read` and `arms` are called with the instance in `Items`. The region wraps `read ()` in `createMemo` (Mounting.fs:4595) and `createMemoWithComparer` (4598), plus `Api.createEffect reconcile` (4604-4606) and `Api.createEffect updatePayload` (4608). Reads are tracked by those memos and re-run when signals change.
  - `Dsl.branch (key: 'inst -> 'key) (arms: 'key -> Arm)` (Dsl.fs:339 -> Template.fs:3362): same ArmRow path.
  - `Dsl.show (condition: 'inst -> bool) content` (Dsl.fs:370) and `Dsl.showElse (condition: 'inst -> bool) content fallback` (Dsl.fs:381): built on `matchWith`, so `condition` is a tracked reader in the region memo.
  - `Dsl.each key (items: 'inst -> 'item array) (row: Component<unit -> 'item>)` (Dsl.fs:346 -> Template.fs:3376), `Dsl.forEach key items (row: TemplateView<unit -> 'item>)` (Dsl.fs:354), `Dsl.forEachFixed key items (row: TemplateView<'item>)` (Dsl.fs:362): `items` is called with the instance via `Func<obj,obj array>(fun instance -> regionRead (fun () -> KeyedItems.boxAll (items instance)))` (Template.fs:3384). It is read inside the keyed-projection source (`Api.createProjectionOnce`, Mounting.fs:4349-4352, with `site.ReadSource items.Read` at 3969 inside the region's `Api.createEffect reconcile`, 4354-4356). So `items` is tracked and re-runs. Row setup, `rowProps.Invoke` and the key function run untracked or inside the projection factory (`createProjectionOnce` documents its factory as untracked: Ranvier\src\Ranvier\Api.fs:927-935). `key` should be pure (Template.fs:3241 remark).
  - The row or arm template's own bindings are normal slots in the row's own part: each row instance has its own render effect, called with that row's instance (for `forEach` the instance is `unit -> 'item`, so row lambdas look like `fun (cur: unit -> Item) -> (cur ()).Name`).
- The core effect behind all of the above is `Api.createEffect` (Ranvier\src\Ranvier\Api.fs:486), a tracked effect. There is no `createRenderEffect` or `createComputed` in the checkout (grep of Api.fs found only createMemo 387, createMemoWithComparer 393, createEffect 486, createEffectNode 490, createEffectOn 502, untrack 776, createProjection* 941+). View uses `createEffect`/`createEffectNode` (Mounting.fs:4354 uses `createEffectNode`, still an `Effect.Create`), `createMemo`, `createMemoWithComparer` and `createProjectionOnce`.

### 3.3 Downstream libraries that funnel into the same primitive (outside Ranvier.View, same funnel)

- `Ranvier.Css.View` (Ranvier.Css\src\Ranvier.Css.View\Bindings.fs:17-45): `styles { ... }` / `Styled.parts` produce `TemplateParts.readAttribute "class" (fun instance -> Some (classes instance))` (Bindings.fs:34) when a style has application conditions (e.g. `Styles.btnWhen (fun s -> ...)` in App.fs:1103-1105), and always `TemplateParts.readAttribute "style" (fun instance -> ... Style.variableDeclarations instance ... read instance)` (Bindings.fs:44). So a `styles { }` part is a tracked reader of "style" even when it looks static, and conditions are called with the instance.
- `Ranvier.D5.View`: no `TemplateParts`/`DslParts` use found in its source (grep over Ranvier.D5\src\Ranvier.D5.View). AstroShowcase's `render d5View (fun (s: State) -> fun () -> s.Overlay.Value)` (App.fs:1092-1093) uses `Dsl.render`, whose props lambda is untracked and called once (see 5). The inner `unit -> ...` closure is read by d5View, which I did not examine (inferred: tracked inside the D5 component's own bindings; not verified).

## 4. Members that take a signal or accessor directly

- `Dsl.from (accessor: 'inst -> ^s) : Source<'inst,'value>` (Dsl.fs:304-305), where `^s` has a `.Value` member (Signal, Memo, any type with `Value`). It builds `Source (Func<obj,obj>(fun instance -> box ((accessor (unbox instance)).Value)))`. A `Source` is an accessor only, so the signal is read inside the part's render effect when the slot is evaluated. It is a DirectMode slot (`sourceSlot`, Template.fs:2347-2354), included in `RenderSlots` (TemplateDom.fs:909-913), so there is no separate effect.
- Consumers of `Source<'inst,'v>` overloads:
  - `Element.Yield(source: Source<'inst,string>)` (HtmlDsl.fs:7112); `Document.title(source)` (Dsl.fs:284),
  - `attribute/data/aria/style(..., source)` (Dsl.fs:133, 145, 157, 172, 175),
  - `unsafeHtml(source)` (Dsl.fs:259),
  - the generated per-attribute and per-property `(source: Source<'inst, T>)` overloads (`sourceAttribute`/`sourceProperty`; 58 and 446 uses in HtmlDsl.fs).
- `Dsl.sourceOf (read: Func<obj,obj>)` (Dsl.fs:300): hidden constructor (EditorBrowsable Never).
- `Ranvier.View.Dom.Components.Prop<'T>` (Components.fs:8-35): `Prop.ofSignal`/`ofMemo` build `Reactive (fun () -> source.Value)`, and `Prop.text ops equals prop` calls `ops.Bind equals reader`, which is a tracked binding in the Operations/Backend layer (see 6).
- No member takes a `Signal<_>` itself as a parameter in the Dsl layer (inferred from reading Dsl.fs and the HtmlDsl element shapes). All reactive overloads take either a lambda over the instance or a `Source` made by `from`.

## 5. Members that take a function but run it UNTRACKED or as an event/hook (NOT readers)

- Events (user handler `'inst -> Event -> unit`): `TagBase.on(eventName, handler)` (Dsl.fs:182-183) and the generated `onClick (handler: 'inst -> Dom.PointerEvent -> unit)` (HtmlDsl.fs:6690) and all other `on*` (132 `TemplateParts.event` uses in HtmlDsl.fs). `TemplateParts.event` is at Template.fs:2728. The handler runs as `graph.Run (runWithOwner owner (untrack (handler instance event)))` (TemplateDom.fs:771 for delegated events, 1564 for direct listeners), unbatched (Dsl.fs:179-180). Writes inside are not reads.
- Placed hooks (all `'inst -> 'native -> (unit -> unit)` or Func): `mounted` (Dsl.fs:186), `ref` (193), `widget` (200), `lend` (207), `motion` (215), `exit` (223), `reflow` (230), `both` (239). They run as `Api.runWithOwner owner (fun () -> Api.createEffect (fun () -> Api.untrack hook))` (Placement.fs:148, 209, 215): an effect, but the body is untracked, so reads inside are not subscribed. They run once when the element is placed (Dsl.fs:185).
- `Dsl.view (read: 'inst -> Program.View)` (Dsl.fs:320 -> Template.fs:3322): the reader runs once per instance, untracked ("The reader runs once per instance, untracked", Template.fs:3172; the snapshot `items.Invoke owner` for ViewHole is taken once at TemplateDom.fs:2343-2350). Not a reader.
- `Dsl.render (definition) (props: 'inst -> 'props)` (Dsl.fs:406) and `renderOf` (410): props read from the instance once per instance, untracked (documented Dsl.fs:405; code TemplateDom.fs:1685-1687; Template.fs:3390-3391).
- `Component.template setup` (Dsl.fs:415), `ofMembers` (419), `ofClass` (427): setup runs once, untracked (documented Template.fs:3263; code TemplateDom.fs:1677-1679). The `View` static member is read once.
- `Component.render` / `renderWith` (Dsl.fs:431-435): produce a Program.View; no reader.
- The arm payload of `matchWith`/`show`: `arm shown instance` is built inside the tracked matchWith memo; the arm's own template then takes the payload through `fun _ current -> current ()` (Dsl.fs:372-373), which setup reads untracked (inferred).
- `boundary pending failed content` (Dsl.fs:402): three Components, not functions; no reader (`Items` is a constant view record, Template.fs:3343).
- Static parts: `TemplateParts.attribute`, `optionalAttribute`, `property`, `text`, `unsafeHtml (UnsafeHtml)` (Template.fs:2680, 2684, 2715, 2731, 2832) take values, not functions.
- `Element.For (items: seq<'item>, body: 'item -> TemplateView array)` (HtmlDsl.fs:7121-7124): unrolls once when the template is BUILT, not at mount ("the result is static structure", TemplateSugar.fs:83). Not a reader and not a runtime loop. Use `each`/`forEach` for dynamic lists.
- `Part.batch`/`TagBase.batch`, `none`, `composableClass` (Dsl.fs:110-122, 263-273): structural only. `isolated` changes the mode (see 3.1).
- `Typed.ownedHandler` (Typed.fs:134-141): handler runs untracked.
- `Ranvier.View.Dom` Frames/BlobReads/MediaQueries: callbacks run under a child owner inside a `batch`; not readers (Frames.fs:14-19, MediaQueries.fs:16).

## 6. Second authoring layer: Operations / Backend and Typed modifiers (lower level)

Distinct from the TemplateView layer. It exists in source and runs readers as tracked effects too, one `createEffect` per binding:

- `Representation.fs`: `Backend.Bind (equals, read: unit -> string)` (942), `ReactiveAttribute (key, read: unit -> string option)` (913, helper 1404), `ReactiveProperty (read: unit -> obj, write)` (941), `Keyed (KeyedItems, ...)` (944, helper `Keyed.array` 1469+, `Keyed.list`), `Switch (read: unit -> (obj*obj) array, render)` (helper `Branch.select` 1519), `Program.bind` (1689), `Program.ops` (1696), `Operations<'view>` record (1428).
- `Typed.reactiveProperty (setter) (read: unit -> 'value)` (Typed.fs:116-127); generated `...Reactive` helpers in Ranvier.View.Dom\Generated\Html.fs (1728 reactive/Reactive hits; e.g. `ariaAtomicReactive` at Html.fs:212).
- `Ranvier.View.Dom.Authoring.reactiveText read` (Authoring.fs:14-16) -> `Program.bind (=) read`; `keyedArray`, `branch`, `boundary` (Authoring.fs:20-39).
- Runtime: `startBinding` (Mounting.fs:2987-3040) wraps every `BindText` (Mounting.fs:3352), `ReactiveAttribute` (3378), `ReactiveProperty` (3487) and head bindings (3436-3444) in an `Api.createEffect` (Synchronous: 3021; queued: `QueuedBinding.Start`, Binding.fs:103-109; LADDER_NAIVE_BINDINGS variant 2989). One effect per binding (unlike the template layer's one per part). The reader is `unit -> T`, with no instance argument.
- AstroShowcase does not appear to use this layer (it opens `Ranvier.View.Dsl`, and the bindings I read are template lambdas), but other integrations may (inferred, not checked).

## 7. Obsolete duplicate surfaces

- `Ranvier.View.Sugar` (TemplateSugar.fs, Generated/HtmlTemplateSugar.fs, SvgSugar.fs): members are `[<Obsolete("Use Ranvier.View.Dsl instead.")>]` (112 Obsolete in HtmlTemplateSugar.fs, 20 in SvgSugar.fs). Same shape: Yield `'inst -> string` -> `TemplateParts.readText` (TemplateSugar.fs:69-70), `text` 113, `matchWith` 134, `branch` 139, `from` 108, `Attrs/Props/Events/Hooks` builders 91-100.
- `Ranvier.View.HtmlTemplate` (Generated/HtmlTemplate.fs, 453 KB) and the `TemplateBuilder<'inst>` of Template.fs:3125: `text(read)` 3149, `from(accessor: 'inst -> Signal<'value>)` 3155 and `from(accessor: 'inst -> Memo<'value>)` 3158, `matchWith` 3211, `branch` 3226, `each` 3243, `view` 3173, `render` 3258, `AttributeBuilder` (2869), `PropertyBuilder` (2890), `EventBuilder` (2915), `HookBuilder` (2925), `DocumentBuilder` (3066). Same slots, same runtime. Ranvier.Css.View Bindings.fs:12-20 uses `attrs.attribute ("style", fun instance -> ...)` in its older helpers. Treat these identically to the Dsl surface.
- `SvgDsl.fs` (current, not obsolete): `svg<'i>`, `g<'i>`, ... shaped like the HTML element types (SvgDsl.fs:19-126+), built on the same Part and element types. Inferred to reuse the same funnel; not read in full.

## 8. Entry-point count and funnel

- Generated element/attribute surface: 113 element types in Generated/HtmlDsl.fs (`grep -c "^    type [a-z]"`), each with one overload set per attribute (value / `'i -> T` reader / `Source<'i,T>`), plus the `Props.*Props` classes with the property overloads. Hundreds of distinct names, thousands of overloads.
- All of them reduce to THREE internal reader primitives:
  1. `TemplateParts.readText / readAttribute / readProperty / propertyWith / readUnsafeHtml` (and `readDocumentTitle`), each creating a `DynamicPart`/`TextSlotNode` with `Slot.Read = box (read instance)`. These are tracked inside one render effect per part (TemplateDom.fs:1440) or an isolated effect (1515).
  2. `TemplateParts.source*` / `propertyFrom` with a `Source` from `Dsl.from`: the same slot in DirectMode, same render effect.
  3. Region constructors: `DslParts.matchWith` (Template.fs:3349), `branch` (3362), `each` (3376), plus the derived `show`, `showElse`, `forEach`, `forEachFixed` (Dsl.fs:354-396). Tracked via `createMemo` / the region's reconcile `createEffect` / `createProjectionOnce`.
- Everything else is a single slot. The minimal model for the static analysis is: "any lambda passed where Dsl.fs/HtmlDsl.fs expects `'inst -> T` (not `'inst -> Event -> unit`, not a hook, not `setup`, not `render`'s props, not `view`) is a tracked reader whose effect identity is the enclosing template part (or its own effect under `isolated`), called with the part's instance". Recognition by signature is far cheaper than listing 500+ members:
  - Reader (tracked, re-runs): a function whose type is `'inst -> string | string option | bool | 'value | UnsafeHtml | 'union | 'key | 'item array`, a `Source<'inst,_>` / `from`, `Dsl.text`, `show`, `showElse`, `matchWith`, `branch`, `each`, `forEach`, `forEachFixed`, `Document.title`, `TagBase.attribute/data/aria/style/unsafeHtml`, a CE `Yield` of a lambda, the generated attribute/property overloads, and `Ranvier.Css.View` `styles { }` parts.
  - Not reader: `on*` handlers, `mounted/ref/widget/lend/motion/exit/reflow`, `view`, `render`/`renderOf` props, `Component.template` setup, `For`.
- Funnel members to name in the model: `Ranvier.View.Template.TemplateParts.{readText, readAttribute, readProperty, propertyWith, readUnsafeHtml, sourceText, sourceAttribute, sourceProperty, propertyFrom, sourceUnsafeHtml}` and `Ranvier.View.Template.DslParts.{matchWith, branch, each, readDocumentTitle, sourceDocumentTitle}`. The generated attribute members are plain `static member` bodies that call the funnel (e.g. HtmlDsl.fs:7316+), so a call-graph model that follows one hop into library members would see the funnel; a signature-based model sees the user lambda directly. A source-level analysis that only sees the call site `button.disabled (fun s -> ...)` must match on the overload's parameter type (`'i -> _` vs `'i -> Event -> unit`) (inferred recommendation).

## 9. Code generation

- Yes. Generated files carry `// <auto-generated> tools/Ranvier.Dom.Generate; regenerate instead of editing. </auto-generated>`:
  - src/Ranvier.View/Generated/HtmlDsl.fs (492 KB, 8085 lines): the current `Ranvier.View.Dsl` element types and property classes, namespace Ranvier.View.Dsl (HtmlDsl.fs:1-7).
  - src/Ranvier.View/Generated/HtmlTemplate.fs (453 KB): module Ranvier.View.HtmlTemplate (older builder API).
  - src/Ranvier.View/Generated/HtmlTemplateSugar.fs (34 KB): obsolete Sugar element types.
  - src/Ranvier.View.Dom/Generated/Html.fs (667 KB): module Ranvier.View.Dom.Generated.Html, typed modifier helpers for the Operations layer.
  - src/Ranvier.View.WebCore/Generated/Objects.fs (2.4 MB): Web API bindings (not relevant to readers).
- Generator and inputs: Ranvier.View\tools\Ranvier.Dom.Generate\ (Program.fs emits the files: `tEmit "module Ranvier.View.HtmlTemplate"` at Program.fs:1330, `dEmit "open Ranvier.View.HtmlTemplate"` at 1887, output paths at 2294-2302; TagMetadata.fs, SharedTypes.fs, dom-contracts.json, attributes.json, authoring.json; README.md in that folder). I did not find where HtmlDsl.fs's output path is set (inferred: same Program.fs). Hand-written: Dsl.fs, Template.fs, TemplateSugar.fs, SvgDsl.fs, Typed.fs, Representation.fs. A separate WebCore generator is in tools\Ranvier.View.WebCore.Generate.

## 10. Quick answers to the original questions

1. `button (...) { fun (s: State) -> s.PlayLabel.Value }` is `Element.Yield(read: 'inst -> string)` (HtmlDsl.fs:7109) -> `TemplateParts.readText` (Template.fs:2734) -> `TextSlotNode` with RenderMode. The lambda is called with the `State` instance in the part's single render effect (Api.createEffect, TemplateDom.fs:1440), tracked, many times, never at the call site.
2. Source/accessor members: `Dsl.from` (Dsl.fs:304) and the `Source<'inst,_>` overloads. Same effect.
3. TemplateView details: section 2.
4. Non-readers: section 5.
5. Funnel: section 8.
6. Code generation: section 9.
