# Records and Ranvier.View shapes in the typed tree (Task 1 probe)

The probe for the records and view bindings plan (design §7, "a measurement probe first"). It prints how the FCS typed
tree shows records, classes, properties and Ranvier.View calls in two projects, as the facts F1 to F9 that Tasks 3 to 5
build their rules on. Every figure below was measured here on 2026-11-28 on scratchpad copies, unless it says otherwise.

- **Copies.** `C:\wk\ranvier-release\AstroShowcase` copied to `<scratchpad>\astro-rb\asis` without `bin` and `obj`, and
  `tests/fixtures/ReactiveApp` to `<scratchpad>\astro-rb\reactiveapp`; both restored with `dotnet restore`. The original
  was only read.
- **Probe.** `<scratchpad>\recprobe\` (Program.fs, recprobe.fsproj), not committed. It loads a project as the server does
  (`ProjectSpec.loadFor <fsproj> ""`, then `ProjectGraph.Create(host, spec)`), reads each file's
  `CheckResultsNotKept.ImplementationFile` on a `GraphHost.StackSize` thread, and walks every declaration body. It
  carries copies of today's `canBeNode`, `passThrough` and `coreKey` from `src/Rfs.Reactive/Extract.fs`.
- **Listings.** `records-probe-astroshowcase.txt` and `records-probe-reactiveapp.txt` beside this file: every store, read,
  cast, escape position and view call, with file and line. Paths in them are shortened to `<scratchpad>` and
  `<nuget-packages>`.
- **ReactiveApp** declares no record, class or anonymous record, and references no view assembly: every count below is 0
  for it (measured here). Its only facts are F8's defines. Everything else is AstroShowcase.

## Rules this changes

The expectations from Tasks 3 to 5, as the controller gave them, and what the trees show. (a), (d) and (e) hold. (b),
(c), (f) and (g) differ. Three further shapes outside the list may change a rule, and are listed after them.

- **(a) holds.** Each `member val X` has a backing `FSharpField` named `X@` (IsCompilerGenerated, IsMutable) on the
  class. The getter's body is `FSharpFieldGet(Value this, T, X@)` and the setter's `FSharpFieldSet(Value this, T, X@,
  Value v)`. Callers never touch `X@`: they call `get_X` and `set_X` (F2, F3).
- **(b) differs for constructors.** In a constructor, `this` is `ThisValue T`, with no value symbol to bind (today's walk
  gives `ThisValue` `Refs []`). In a member, getter or setter, the receiver is the declaration's first curried
  parameter, a `Value` flagged `IsMemberThisValue`, which the walk can bind like a parameter. Today's `Declaration` binds
  a parameter only when its type `canBeNode`, so a holder-typed `this` is not bound today. Two further forms:
  - a class `let` function (`ErrorWatch.take`, `Engine.flush` and `fill`) has a compiler-generated curried `this` flagged
    `IsConstructorThisValue`, yet its body uses `ThisValue`;
  - compiler-generated `Equals` and `GetHashCode` take `this` and `obj` as plain parameters, with no flag.
- **(c) differs in the receiver.** `{ x with F = v }` is `Let(tmp = x, NewRecord(T, [FSharpFieldGet(Value tmp, T, G);
  …; v; …]))`. `tmp` is a compiler-generated local: `bind@`, or `inputRecord` bound to `AddressOf x` for a struct
  record. The other fields are read from `tmp`, not from `x`, and an updated value can be let-bound first to a
  compiler-generated local named after its field (Plot.fs:34). This was measured on 6 copies of non-holder records
  (Ranvier.D5 `TextStyle` twice, Ranvier.Wgpu `LightingRig`, `Kit.Control` three times). Neither project copies a holder
  type.
- **(d) holds.** `box x` is `Call(Operators.Box, [x])` and `x :?> T` is
  `Call(IntrinsicFunctions.UnboxGeneric, [x])`, both in `passThrough`. `x :> T` is `Coerce(T, x)`, including the
  implicit coercion at a method argument (`Console.SetError errors`, Harness.fs:346). `use` and the generated `Equals`
  add a `TypeTest`, which the walk discards.
- **(e) holds.** `Component.template`'s setup arrives as `Lambda(ctx: Setup, Lambda(props: Props, Call(None,
  AstroShowcase.App.setup, [Value ctx; Value props])))`, an eta-expansion whose two parameters are compiler-generated
  (F6).
- **(f) holds for Ranvier.View, differs for Ranvier.Css.** All 59 binding, handler and hook arguments of Ranvier.View
  members are `Lambda`s at the call site. Five of them are eta-expansions of module functions: `prevent` three times,
  `setup` and `sectionOf`. A sixth, `propsOf` given to `Hmr.Dev.RunWith`, is unclassified. The 13 Ranvier.Css `whenActive` conditions (Binding by shape) are never Lambdas: each is a
  parameter of a project helper in Styles.fs (10 helpers, 13 parameters). The Lambdas arrive at the helpers' 15 argument
  positions, at 12 call sites in App.fs. At `whenActive` the instantiated type is `'instance -> bool`, the helper's own
  type parameter, not `State` (F5).
- **(g) differs.** `use props = …` (Program.fs:33, Harness.fs:368) disposes in its finally with:

  ```
  IfThenElse(TypeTest(IDisposable, Coerce(obj, Value props)),
             Call(Call(None, IntrinsicFunctions.UnboxGeneric, [Coerce(obj, Value props)]), System.IDisposable.Dispose, []),
             Const ())
  ```

  The receiver's static type is `IDisposable | null`. The record `Props` shows only after unwrapping `UnboxGeneric` and
  `Coerce` (static types `IDisposable | null <- obj <- Props`). The member called is the slot `System.IDisposable.Dispose`.
  `Props`'s own implementation is the declaration keyed `AstroShowcase.Host.Props.System.IDisposable.Dispose`
  (Host.fs:39).

Also found, outside the list:

- **(h) Generated equality reads every field.** `State` and `Props` each have six compiler-generated members in the
  typed tree: two `GetHashCode` and four `Equals`, all IsCompilerGenerated, public, five of the six dispatched.
  - The walk visits them today: nothing in `src/Rfs.Reactive` or `src/Rfs.Server` filters on IsCompilerGenerated.
  - Between them they read 140 holder fields.
  - They hand each of `State`'s 24 signals to `GenericHashWithComparer`, `GenericEqualityWithComparer` or
    `GenericEqualityER`: 120 node-typed reads in an FSharp.Core call outside `passThrough`. They do the same with
    `Props.Session` and `State.Props`.
  - They give `this` and `obj` to `op_Inequality(_, null)` (38 holder occurrences), and use `this` as the receiver of
    the other overloads (6).
  - Under today's FSharp.Core rule every such argument escapes. A field read resolved by type would therefore make every
    node of every holder record with generated equality escape, whatever its accessibility. That includes the copy with
    `app` made internal (success criterion 4).
- **(i) The assembly version is 0.0.0.0.** `FSharpAssembly.QualifiedName` says `Version=0.0.0.0` for Ranvier.View,
  Ranvier.View.Dom, Ranvier.Css and Ranvier.Css.View. Only Ranvier.View.WebCore.Hmr says `0.1.3.0`.
  - The package version appears only in `FileName`, as `<nuget-packages>\ranvier.view\0.2.0\lib\net10.0\Ranvier.View.dll`.
  - The `Ranvier.Css` assembly comes from the package `ranvier.css.core` 0.1.1, whose id is not the assembly name.
  - A checked-version test that reads the assembly version cannot tell the candidate releases apart.
- **(j) Two kinds of member return a field's content.** A getter's own body returns the backing field from a public
  function: `Session.State` returns `State@` (obj), `Session.StyleEl` returns `StyleEl@`, and `Flow.At` returns
  `state`. Under today's `Declaration` rule the result of a function escapes. A method called on a holder (`Flow.At` and
  `Reset` on module values, 17 sites; `ErrorWatch.take`, 2) has a receiver with no declared type in `ProjectCall`. That
  receiver escapes if the rule is applied to holders unchanged.

## F1: holder types

Measured here: 6 holders among 32 project records, classes and structs in AstroShowcase. There are 0 anonymous record
types, and ReactiveApp has 0 candidates.

| Holder | Kind, access, site | What makes it a holder |
|---|---|---|
| `AstroShowcase.App.State` | record, public, App.fs:32 | 24 `Signal<_>` fields; `Props: Props` |
| `AstroShowcase.Host.Props` | record, public, Host.fs:33 | `Session: Session` (`Window` and `Engine` are not node-typed) |
| `AstroShowcase.Host.Session` | class, public, Host.fs:11 | `member val State: obj` and `StyleEl: obj`, through the backing fields `State@` and `StyleEl@` |
| `AstroShowcase.Kit.Flow<'s>` | generic class, public, Kit.fs:157 | `let mutable state = Unchecked.defaultof<'s>`, a field of type `'s` |
| `AstroShowcase.Harness.ErrorWatch` | class, private, Harness.fs:214 | `let gate = obj ()`, a field of type `obj` |
| `AstroShowcase.Harness.Run` | record, private, Harness.fs:249 | `Props`, `State`, `Errors: ErrorWatch` |

- **Class fields** (every one is an `FSharpField` with IsCompilerGenerated):
  - a captured constructor parameter is a field named after the parameter (`keyOf`, `start`, `advance`; `inner`);
  - a `let` that members use is a field named after the `let`, mutable when the `let` is (`key`, `state`, `last`;
    `gate`, `line`, `found`);
  - a `member val X` is the field `X@`, mutable.
- **No `val` fields** are declared in either project.
- **Not holders:** `Stage.Engine` (31 fields), `Buf`, `Probe`, `Kit.Page`, `Registry`, `Display` and 20 others have no
  node-capable field.
- **`Flow<'s>` is a holder only through its type parameter.** Its 5 instantiations are `Flow<Body>`, `Flow<Sim>` (two
  different `Sim` records), `Flow<Path>` and `Flow<OrbitClock>`, all plain records (PagesFlight.fs:209, PagesAstro.fs:348,
  754, 992, 1202).

## F2: stores into holder fields

Measured here: 84 stores.

| Shape | Count | Where |
|---|---|---|
| `FSharpFieldSet(ThisValue T, T, f, init)` in a constructor | 24 | 14 for Session's `X@`, 6 for Flow, 4 for ErrorWatch |
| `FSharpFieldSet(Value this, T, X@, Value v)` in a setter's body | 14 | Session |
| `FSharpFieldSet(Value this, T, f, v)` in a member | 7 | `Flow.Reset`, `Flow.At` |
| setter call `Call(Some recv, set_X, [v])` | 27 | Session setters at call sites |
| `NewRecord` | 4 | `State` App.fs:873; `Props` Program.fs:17 and Harness.fs:369; `Run` Harness.fs:391 |
| `NewObject` of a holder class | 8 | 5 Flow, 1 ErrorWatch, 2 Session |

- **Node-capable stores.** Two setter calls store something that can be a node:
  - `set_State <- box state` (App.fs:963);
  - `set_StyleEl <- box el` (App.fs:525).
- **`NewRecord State`** takes 24 locals of `setup` and `props`, a parameter of `setup`.
- **There are no `NewAnonRecord`s**, and no `{ x with … }` of a holder. The copy shape on non-holders is under (c).
- **How `this` arrives** in the members of holder classes: see (b). The listing has each declaration's curried
  parameters and every `ThisValue` site.

## F3: reads of holder fields

Measured here: 497 reads.

- **459 are `FSharpFieldGet`s.** 287 read State, 98 Props, 35 Run, 15 ErrorWatch, 14 Session (getter bodies) and 10
  Flow.
  - 140 of them are in the generated `Equals` and `GetHashCode` (h), and 162 of State's are outside those members.
- **38 are property getter calls**, `Call(Some recv, get_X, [])`. 32 of them are Session auto-properties, each mapped to
  its `X@`. The other 6 are ErrorWatch getters (`Count`, `First`) that have no backing field.
- **There are no `AnonRecordGet`s.**
- **The receivers** of all 497 reads:

  | Receiver | Count |
  |---|---|
  | a parameter | 270 |
  | a lambda parameter (view lambdas) | 77 |
  | a local | 27 |
  | a member's `this` | 36 |
  | `ThisValue` | 4 |
  | a chain such as `s.Props.Session` | 83 |
- **Casts around a holder** (20):

  | Cast | Count | Sites |
  |---|---|---|
  | `box state` | 1 | App.fs:963 |
  | `UnboxGeneric<State>(get_State …)` | 2 | Program.fs:39, Harness.fs:388 |
  | `Coerce(TextWriter, errors)` | 1 | Harness.fs:346 |
  | the `TypeTest`, `Coerce` and `UnboxGeneric` of two `use props` | 8 | |
  | `TypeTest(:? T, obj)` and `UnboxGeneric<T>(obj)` in generated `Equals` | 8 | |

## F4: holder escapes under today's walk

Measured here. The probe classifies 817 holder-typed occurrences by the position their parent gives them. 74 of them are
in a position today's rules treat as an escape. 44 of those 74 are in generated members (h); 30 are in user code:

| Position | User | Generated | Cases |
|---|---|---|---|
| given to code outside the project | 3 | 0 | `Console.SetError errors` (ErrorWatch); `IDisposable.Dispose` of `use props`, twice (g) |
| given to a view member | 2 | 0 | `Component.render app props`, arg 1, declared `'props` (Program.fs:37, Harness.fs:385) |
| FSharp.Core outside `passThrough` | 0 | 38 | `op_Inequality(this, null)`, and equality or hash of `Props` and `Session` fields |
| opaque function value | 2 | 0 | `f state` in `setup`'s local `act` (App.fs:916): opaque by the probe's syntactic rule, though the walk may inline it once it beta-reduces `act`; `body run` with `body` a parameter (Harness.fs:416) |
| returned from a function | 2 | 0 | `setup` returns `state` (App.fs:964, private); `propsOf` returns a `Props` (Program.fs:17, private) |
| returned from a lambda run opaquely | 2 | 0 | setup's eta-lambda given to `Component.template` (App.fs:1353); `propsOf`'s eta-lambda given to `Hmr.Dev.RunWith` (Program.fs:80) |
| stored into a collection, union or non-holder record | 0 | 0 | none |
| receiver of a project method | 19 | 6 | `Flow.At` and `Flow.Reset` on module values (17); `ErrorWatch.take` (2); generated `Equals`/`GetHashCode` (6) |

- **Flows, not escapes.**

  | Position | Count |
  |---|---|
  | receiver of a field read | 459 |
  | receiver of a field write | 45 |
  | receiver of a property get or set | 65 |
  | `let` | 15 |
  | tuple construction | 4 |
  | tuple read | 14 |
  | `passThrough` | 8 |
  | stored into a holder field | 7 |
  | module value | 5 |
  | type test | 2 |
- **Project calls with a holder-typed parameter: 119.** These are not escapes by type, and the listing names each
  callee. `pagePeek` has 13, `goTo` 10, `Harness.step` 8, `current` 7. Ten of the App.fs callees are public (`goTo`,
  `step`, `togglePlay`, `cycleTrail`, `cycleGraphics`, `zoomBy`, `bump`, `cycle`, `resetModel`, `typed`; read from the
  source).
- **F4b, the nodes read out of holder fields.** 253 reads of a node-typed holder field:

  | Where the value goes | Count | Detail |
  |---|---|---|
  | receiver of a Ranvier member (`.Value`, `.Peek`, …) | 120 | |
  | FSharp.Core | 125 | 120 in generated members; 5 in user code: `lock gate` four times, and `get_StyleEl` at App.fs:520 |
  | returned from a public function | 3 | (j) |
  | `passThrough` | 4 | |
  | opaque function value | 1 | `advance p state t` in `Flow.At`, with `advance` a function-typed field |

## F5: calls to view-assembly members with a function-typed argument

Measured here: 503 such arguments. The classification is §5.2's rule as the probe applies it, a simple rule in its code:
run-once by member name first, then the declared parameter type:

- `'x -> T`, with `'x` a type parameter and `T` not a function: Binding;
- `'x -> 'e -> unit`: Handler;
- anything else: none.

| Classification | Count | Members (declared type) |
|---|---|---|
| Binding | 31 | `Element\`2.Yield` 16 (`'inst -> string`); `UtilityAuthoring.whenActive` 13 (`'a -> bool`, Ranvier.Css); `input\`1.checked` 1 and `input\`1.value` 1 (`'i -> bool`, `'i -> string`) |
| Handler | 32 | `TagBase\`2.on` arg 1 (16); `TagScope\`2.onClick` (12); `onChange`, `onDragstart`, `onMousedown`, `onSelectstart` (1 each) |
| run-once | 9 | `Element\`2.For` arg 1 (3); `render` arg 1, `'inst -> 'props` (3); `TagBase\`2.mounted` (2); `Component.template` arg 0 (1) |
| none | 431 | CE plumbing: `Element\`2.Delay` 75, Ranvier.Css `UtilityBuilderBase.Delay` 351; `Mounting.mount` args 2 and 5 (4); `Hmr.Dev.RunWith` arg 5 (1) |

- **Argument forms:**
  - 484 `Lambda`s;
  - 6 eta-expansion `Lambda`s of project functions (`prevent` three times, `setup`, `sectionOf`, `propsOf`);
  - 13 parameters, the `whenActive` conditions;
  - no `Value` of a module function, and no call result.
  - A module function passed as a value always arrives as an eta-expansion: `Lambda(p1, Lambda(p2, Call(None, f, [Value
    p1; Value p2])))`.
- **The hot-reload host.** `Ranvier.View.WebCore.Hmr.Dev.RunWith`'s props factory (arg 5, declared `Window -> 'props`)
  gets none by shape, because its domain is not a type parameter. The host needs the named rule of §5.2's hot-reload
  bullet. `app` is its arg 4.
- **`render`'s props are a closure.** The run-once lambda (`fun s -> fun () -> s.Overlay.Value`) returns a
  `unit -> Scene` that reads signals and goes to `d5View`. The run-once class covers the outer lambda only.
- **The assemblies.** The `Version=0.0.0.0` and the `FileName` values are under (i). The full listing gives the
  `QualifiedName` and `FileName` of every assembly.

## F6: how setup arrives

Measured here: one `Component.template` call (App.fs:1352).

- **Arg 0** is `Lambda(ctx: Setup, Lambda(props: Props, Call(None, AstroShowcase.App.setup, [Value ctx; Value
  props])))`, with `ctx` and `props` compiler-generated. It is not a `Value` of `setup`.
- **Arg 1**, the template, is `Application(Lambda(builder@: div<State>, Call(Value builder@, Element\`2.Run,
  [Call(Value builder@, Element\`2.Delay, [Lambda(unit, …Combine…)])])), [NewObject(div\`1..ctor, […])])`. The CE's
  builder is bound by an applied lambda, not by a `Let`.

## F7: view type names

Measured here, from the trees and from the Ranvier.View 0.2.0 metadata:

| Name | Definition | As written in signatures |
|---|---|---|
| `TemplateView` | `Ranvier.View.Template.TemplateView\`1` (a union) | abbreviation `Ranvier.View.Dsl.Contracts.TemplateView<'inst>` |
| `Component` | `Ranvier.View.Template.Component\`1` (a class) | abbreviation `Ranvier.View.Dsl.Contracts.Component<'props>` |
| `Source` | `Ranvier.View.Template.Source\`2` (a union) | abbreviation `Ranvier.View.Dsl.Contracts.Source<'inst,'value>` (not used by AstroShowcase) |
| `Setup` | `Ranvier.View.Representation.Setup` (a record) | abbreviation `Ranvier.View.Dsl.Contracts.Setup` |

- **The modules** called from AstroShowcase are `Ranvier.View.Dsl.Builders.Component` (`template`, `render`) and
  `Ranvier.View.Dsl.Builders` (`render`).
- **Element builder members**, all on `Ranvier.View.Dsl.Elements.Element\`2`, with call counts:

  | Member | Calls |
  |---|---|
  | `Run` | 44 |
  | `Delay` | 75 |
  | `Combine` | 31 |
  | `Yield` | 74 (16 of them with a lambda) |
  | `For` | 3 |
  | `Zero` | 1 |

  The elements are constructed with `NewObject(Ranvier.View.Dsl.Elements.div\`1..ctor, …)` (and `button`, `span`,
  `input`, `label`, `canvas`). Attributes and events are members of `TagBase\`2` (`on`, `batch`, `mounted`), of
  `TagScope\`2` (`onClick` …) and of the element types (`input\`1.value`, `checked`, `type`).
- **Ranvier.Css builders:**

  | Builder | Members and calls |
  |---|---|
  | `Ranvier.Css.View.StylesBuilder` | `Run` 44, under `UtilityApplications.styles` |
  | `Ranvier.Css.UtilityBuilderBase` | `Delay` 351, `Yield` 351, `Combine` 245 |
  | `UtilityBuilder` | `Run` 41 |
  | `ActiveUtilityBuilder\`1` | `Run` 13 |
  | `UtilityConditionBuilder` | `Run` 8 |
- **`Styles.btnWhen` hands its condition to `Ranvier.Css.UtilityAuthoring.whenActive`** (assembly Ranvier.Css, arg 0,
  declared `'a -> bool`), Styles.fs:419. So do the other 9 helpers.

## F8: configuration

- **How the server gets the options** (read in the source):
  1. `Workspace.visit` calls `ProjectSpec.loadFor project ""`.
  2. That calls `load`, then `loadWith fsproj cache []`.
  3. `loadFresh` runs Ionide.ProjInfo's `WorkspaceLoader.Create(toolsPath (), [])` and takes `OtherOptions`.
  4. `ProjectGraph.Create` gets that spec unchanged.

  No `Configuration` global property is passed anywhere, so MSBuild's default applies. A `Configuration` environment
  variable in the server's process would change it: the probe's process had none, and the editor's was not measured.
- **Measured** for both copies:
  - `-o:…\obj\Debug\net10.0\…dll`, `--debug:portable` and `--optimize-`;
  - the defines `TRACE`, `DEBUG`, `NET`, `NET10_0`, `NETCOREAPP` and the `*_OR_GREATER` series up to
    `NET10_0_OR_GREATER`.
- **So `DEBUG` is defined** in what the server analyses:
  - the Debug-only package `Ranvier.View.WebCore.Hmr` 0.1.3 is a `-r:`;
  - the `#if DEBUG` branch is in the tree: `Ranvier.View.WebCore.Hmr.Dev.RunWith` is called at Program.fs:80, in `main`;
  - the `#else` branch is not in the tree.

## F9: interface-slot calls on project types

Measured here: 3 calls to an interface slot whose receiver is, or wraps, a project type.

| Site | Receiver | Sealed |
|---|---|---|
| Host.fs:39 | `(p.Engine :> IDisposable).Dispose()`, receiver `Coerce(IDisposable, FSharpFieldGet(Value p, Props, Engine))` | `Engine` is a class, not sealed and not a holder |
| Program.fs:33 | `use props` (g) | `Props` is a record, so sealed, and a holder |
| Harness.fs:368 | `use props` (g) | `Props` is a record, so sealed, and a holder |

No call has a receiver whose static type is the project type itself. The interface type is always between them.

## Doubts

- **F4's position classes are the probe's syntactic reading** of today's walk, not a run of `Extract`. `Extract` follows
  no holder today: a field read gives `Unknown` and an Unknown is not escaped. So "escape under today's walk" means
  where today's escape rules would put a holder value, or a node read out of one.
  - The one place the probe is coarser than the walk is a function-typed lambda parameter applied inline (App.fs:916).
- **§5.2's classification is applied by the probe's own rule**, given in F5. The member names it treats as run-once
  match by logical name; none of the 503 arguments matched one by accident.
