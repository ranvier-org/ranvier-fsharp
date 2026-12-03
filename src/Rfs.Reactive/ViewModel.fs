namespace Rfs.Reactive

open System
open System.Collections.Generic
open FSharp.Compiler.Symbols

/// How Ranvier.View runs one argument of a call (§5.2).
[<RequireQualifiedAccess>]
type ViewArg =
    /// 'inst -> T, T not a function: a binding, run many times, tracked. readsResult: Dsl.from's accessor, whose
    /// result's Value Ranvier.View reads.
    | Binding of readsResult: bool
    /// 'inst -> 'event -> unit, given to an event member (on, onClick): runs later, untracked, outside any batch and
    /// tracked body.
    | Handler
    /// Runs once per mount, untracked: the placed hooks, Dsl.view, Component.ofMembers/ofClass setup.
    | RunsOnce
    /// Component.template's setup: runs once per mount, untracked; its result is the instance.
    | Setup
    /// A props value (factory = false), or a function run once whose result is the props (factory = true):
    /// Component.render/renderWith's props, Dsl.render's props, the hot-reload host's factory.
    | Props of factory: bool
    /// Runs at the call, any number of times: Element.For's body.
    | AtBuild
    /// Runs at the call, once: a builder's Delay.
    | Now
    /// Declared type is the instance parameter itself: an instance value, which Ranvier.View hands only to the
    /// template's functions.
    | Instance
    /// Declared type is a type of a view assembly (a template, component, source, element, part or Setup): composed
    /// into the template, not an escape.
    | Composed
    /// Anything else: walked as an argument to code outside the project, as today.
    | Unmodelled

type ViewCall =
    {
        /// One per argument, the receiver excluded, in order.
        Args: ViewArg list
        /// The type key of the instance the call's Binding, Handler, RunsOnce and Setup lambdas take. None when the
        /// call has none, or when it is a generic parameter (a project helper's own type parameter).
        Instance: string option
        /// The type key of the props, for Setup and Props arguments.
        PropsType: string option
    }

module ViewModel =
    let private attempt (fallback: 'T) (f: unit -> 'T) : 'T =
        try
            f ()
        with _ ->
            fallback

    /// The view assemblies, by Assembly.SimpleName.
    let private viewAssemblies =
        set [ "Ranvier.View"; "Ranvier.View.Dom"; "Ranvier.Css"; "Ranvier.Css.View"; "Ranvier.View.WebCore.Hmr" ]

    /// The package id (lower case, as the package cache folds it) whose lib folder carries each view assembly:
    /// Ranvier.Css.dll is in the package Ranvier.Css.Core (the package Ranvier.Css is a metapackage).
    let private carrier =
        Map
            [ "Ranvier.View", "ranvier.view"
              "Ranvier.View.Dom", "ranvier.view.dom"
              "Ranvier.Css", "ranvier.css.core"
              "Ranvier.Css.View", "ranvier.css.view"
              "Ranvier.View.WebCore.Hmr", "ranvier.view.webcore.hmr" ]

    /// Assembly simple name -> its checked versions (ruling X8, results/reactive/view-versions.md section 2.4): runtime ok,
    /// the same member table as the baseline release in results/reactive/view-members, and every other public difference
    /// outside the surface and unreachable from it, an inert addition, or a body change that adds no reactive API call and
    /// no call of a function argument, and moves no existing call of a function argument between tracked and untracked
    /// code.
    let checkedVersions: Map<string, string list> =
        Map
            [ "Ranvier.View", [ "0.2.0"; "0.3.0"; "0.4.0"; "0.5.0"; "0.6.0"; "0.7.0"; "0.8.0"; "0.9.0" ]
              "Ranvier.View.Dom", [ "0.2.0"; "0.3.0"; "0.4.0"; "0.5.0"; "0.6.0"; "0.7.0"; "0.8.0"; "0.9.0" ]
              "Ranvier.Css", [ "0.1.1"; "0.2.0"; "0.3.0"; "0.3.1" ]
              "Ranvier.Css.View", [ "0.1.1"; "0.2.0"; "0.3.0"; "0.3.1"; "0.3.2" ]
              "Ranvier.View.WebCore.Hmr",
              [ "0.1.3"; "0.1.4"; "0.1.5"; "0.1.6"; "0.1.7"; "0.1.8"; "0.1.9"; "0.1.10"; "0.2.0"; "0.3.0"; "0.4.0"; "0.5.0" ] ]

    /// The Ranvier.View releases the hot-reload host's reflection was read against (its Reflect.rebuild takes the two-parameter
    /// Component constructor; Fine matches the TemplateNode cases). Kept apart from checkedVersions so that a View release
    /// entering that list does not widen the host's.
    let internal hostViews = [ "0.2.0"; "0.3.0"; "0.4.0"; "0.5.0"; "0.6.0"; "0.7.0"; "0.8.0"; "0.9.0" ]

    let isChecked (simpleName: string) (version: string) : bool =
        match checkedVersions.TryFind simpleName with
        | Some versions -> List.contains version versions
        | None -> false

    /// The release of a view assembly, read from the version folder of its file in the package cache:
    /// .../<package id>/<version>/lib/<tfm>/<assembly>.dll. Every view assembly reports Version=0.0.0.0 (the hot-reload
    /// host aside), so the folder is the only source. None: the file is not in that layout, or is of another package
    /// than the one that carries the assembly.
    let versionOf (simpleName: string) (fileName: string option) : string option =
        match fileName, carrier.TryFind simpleName with
        | Some file, Some package ->
            let parts = file.Split([| '\\'; '/' |], StringSplitOptions.RemoveEmptyEntries)
            let n = parts.Length
            let same (a: string) (b: string) = String.Equals(a, b, StringComparison.OrdinalIgnoreCase)

            if
                n >= 5
                && same parts[n - 1] (simpleName + ".dll")
                && same parts[n - 3] "lib"
                && same parts[n - 5] package
            then
                Some parts[n - 4]
            else
                None
        | _ -> None

    /// allChecked over the given lists: each assembly's checked releases, and the Ranvier.View releases a call that names the
    /// hot-reload host also needs.
    let internal allCheckedWith
        (checkedReleases: Map<string, string list>)
        (hostReleases: string list)
        (pairs: (string * string option) list)
        : bool =
        let ok =
            pairs
            |> List.forall (fun (name, version) ->
                match version, checkedReleases.TryFind name with
                | Some v, Some versions -> List.contains v versions
                | _ -> false)

        let hostNeedsView =
            pairs
            |> List.exists (fun (name, _) -> name = "Ranvier.View.WebCore.Hmr")
            |> function
                | false -> true
                | true ->
                    pairs
                    |> List.forall (fun (name, version) ->
                        name <> "Ranvier.View" || version |> Option.exists (fun v -> List.contains v hostReleases))

        ok && hostNeedsView

    /// Every (assembly, version) pair is a checked release. The hot-reload host's source was read against Ranvier.View
    /// 0.2.0 to 0.9.0 (its Reflect.rebuild finds a Component constructor by reflection), so its calls also need one of
    /// those. Its source is the same from 0.1.3 to 0.1.10; from 0.2.0 to 0.5.0 it adds preview mode, and its Ranvier.View
    /// symbols and reflection targets stay those of 0.1.3.
    let allChecked (pairs: (string * string option) list) : bool =
        allCheckedWith checkedVersions hostViews pairs

    let rec private strip (t: FSharpType) : FSharpType =
        if t.IsAbbreviation then strip t.AbbreviatedType else t

    /// The entities a type names: through abbreviations (the abbreviation's own entity too), generic arguments,
    /// functions and tuples.
    let rec private entitiesIn (t: FSharpType) : FSharpEntity list =
        attempt [] (fun () ->
            if t.IsAbbreviation then
                (if t.HasTypeDefinition then [ t.TypeDefinition ] else [])
                @ entitiesIn t.AbbreviatedType
            elif t.IsFunctionType || t.IsTupleType || t.IsStructTupleType || t.HasTypeDefinition then
                (if t.HasTypeDefinition then [ t.TypeDefinition ] else [])
                @ (t.GenericArguments |> Seq.collect entitiesIn |> List.ofSeq)
            else
                [])

    let private viewEntity (e: FSharpEntity) =
        attempt true (fun () -> viewAssemblies.Contains e.Assembly.SimpleName)

    /// The type mentions a type defined in a view assembly, or one whose assembly cannot be read.
    let mentionsView (t: FSharpType) : bool =
        entitiesIn t |> List.exists viewEntity

    /// One of the view assemblies, by Assembly.SimpleName.
    let isViewAssembly (simpleName: string) : bool = viewAssemblies.Contains simpleName

    /// The (assembly, version) of every view assembly with an entity in the types.
    let private assembliesIn (types: FSharpType list) : (string * string option) list =
        [ for t in types do
              for e in entitiesIn t do
                  if viewEntity e then
                      let asm = e.Assembly
                      yield asm.SimpleName, versionOf asm.SimpleName asm.FileName ]
        |> List.distinct

    /// The key of a type: its definition's FullName, so one key serves every instantiation; for an anonymous record, its
    /// sorted field names. None for a generic parameter, a function or a tuple.
    let typeKey (t: FSharpType) : string option =
        attempt None (fun () ->
            let t = strip t

            if t.IsAnonRecordType then
                Some("{|" + String.concat ";" t.AnonRecordTypeDetails.SortedFieldNames + "|}")
            elif t.HasTypeDefinition then
                t.TypeDefinition.TryFullName
            else
                None)

    /// Where the Instance of a call is read from, in the argument that decides it.
    type private Reads =
        /// The first parameter of the argument's function type.
        | FirstParam
        /// The type the argument's curried function finally returns.
        | Result
        | Nothing

    /// By name: member key (DeclaringEntity.FullName + "." + CompiledName) -> (argument index, role, where the
    /// Instance is read from, or None for the role's own default). An argument the entry does not name is classified
    /// by shape. The keys are the full keys of records-probe.md F5 and F7, and both spellings of the Dsl surface
    /// (Ranvier.View.Dsl.Builders and Ranvier.View.Sugar.Builders) that results/reactive/view-members lists.
    let private byName: Map<string, (int * ViewArg * Reads option) list> =
        let once = ViewArg.RunsOnce

        [ for entity in [ "Ranvier.View.Dsl.Builders"; "Ranvier.View.Sugar.Builders" ] do
              // The placed hooks. both takes two parts, which compose: it has no hook argument.
              for hook in [ "mounted"; "ref"; "widget"; "lend"; "motion"; "exit"; "reflow" ] do
                  yield entity + ".TagBase`2." + hook, [ 0, once, None ]

              yield entity + ".TagBase`2.both", []
              yield entity + ".view", [ 0, once, None ]
              // render's props are read from the instance by a function; renderOf's are a value.
              yield entity + ".render", [ 1, ViewArg.Props true, None ]
              yield entity + ".renderOf", [ 1, ViewArg.Props false, Some Nothing ]
              yield entity + ".from", [ 0, ViewArg.Binding true, None ]
              yield entity + ".Component.template", [ 0, ViewArg.Setup, None ]
              yield entity + ".Component.ofMembers", []
              // Both are inline: FCS shows only the setup of ofClass (a function of Setup * 'props, whose witness is
              // hidden), and ofMembers has no argument but unit.
              yield entity + ".Component.ofClass", [ 0, once, Some Result ]
              yield entity + ".Component.render", [ 1, ViewArg.Props false, Some Nothing ]
              yield entity + ".Component.renderWith", [ 2, ViewArg.Props false, Some Nothing ]

          // An element builder's For and Delay (the builders inherit Element`2's).
          yield "Ranvier.View.Dsl.Elements.Element`2.For", [ 1, ViewArg.AtBuild, Some Nothing ]
          yield "Ranvier.View.Sugar.Builders.Element`2.For", [ 1, ViewArg.AtBuild, Some Nothing ]
          yield "Ranvier.View.Dsl.Elements.Element`2.Delay", [ 0, ViewArg.Now, Some Nothing ]
          yield "Ranvier.View.Sugar.Builders.Element`2.Delay", [ 0, ViewArg.Now, Some Nothing ]
          // The hot-reload host: the props factory takes the window, not an instance.
          yield "Ranvier.View.WebCore.Hmr.Dev.RunWith", [ 5, ViewArg.Props true, Some Nothing ]

          // The Ranvier.Css builders (ruling T5-1a): at every checked release Delay is `read ()` and For is
          // `items |> Seq.collect body` (results/reactive/view-versions.md section 2.5). UtilityBuilderBase's members serve
          // utility { }, whenActive { }, the condition builders and Ranvier.Css.View's styles { }.
          for builder in [ "DeclarationBuilder"; "StyledBuilder"; "StylesheetBuilder"; "UtilityBuilderBase" ] do
              yield "Ranvier.Css." + builder + ".Delay", [ 0, ViewArg.Now, Some Nothing ]
              yield "Ranvier.Css." + builder + ".For", [ 1, ViewArg.AtBuild, Some Nothing ] ]
        |> Map.ofList

    /// The surface classify covers (ruling X7), as one explicit list, written into each member table's header. An entry
    /// ending in a dot is an entity namespace prefix; the others are whole assemblies or one entity. Every other
    /// Ranvier.View and Ranvier.View.Dom entity (Template.*, TemplateParts, Typed.*, the Operations and Backend
    /// layers, the Dom runtime) is not classified, and its calls are walked as code outside the project.
    let surface: string list =
        [ "Ranvier.View: entities under Ranvier.View.Dsl. and Ranvier.View.Sugar."
          "Ranvier.View.Dom: none"
          "Ranvier.Css: the whole assembly"
          "Ranvier.Css.View: the whole assembly"
          "Ranvier.View.WebCore.Hmr: the entity Ranvier.View.WebCore.Hmr.Dev" ]

    let private covers (m: FSharpMemberOrFunctionOrValue) : bool =
        match m.Assembly.SimpleName, m.DeclaringEntity |> Option.bind (fun e -> e.TryFullName) with
        | "Ranvier.View", Some name -> name.StartsWith "Ranvier.View.Dsl." || name.StartsWith "Ranvier.View.Sugar."
        | ("Ranvier.Css" | "Ranvier.Css.View"), _ -> true
        | "Ranvier.View.WebCore.Hmr", Some name -> name = "Ranvier.View.WebCore.Hmr.Dev"
        | _ -> false

    /// The key of the member: its declaring entity's FullName and its compiled name.
    let private keyOf (m: FSharpMemberOrFunctionOrValue) : string =
        match m.DeclaringEntity with
        | Some e -> e.FullName + "." + m.CompiledName
        | None -> m.CompiledName

    let private isUnit (t: FSharpType) =
        attempt false (fun () ->
            let t = strip t
            t.HasTypeDefinition && t.TypeDefinition.TryFullName = Some "Microsoft.FSharp.Core.Unit")

    /// The type parameters of m and of its declaring entity, by name, and the entity's alone.
    let private typars (m: FSharpMemberOrFunctionOrValue) : Set<string> * Set<string> =
        let own = attempt [] (fun () -> [ for g in m.GenericParameters -> g.Name ])

        let entity =
            attempt [] (fun () ->
                match m.DeclaringEntity with
                | Some e -> [ for g in e.GenericParameters -> g.Name ]
                | None -> [])

        set (own @ entity), set entity

    let rec private mentionsParameter (name: string) (t: FSharpType) : bool =
        attempt true (fun () ->
            if t.IsAbbreviation then mentionsParameter name t.AbbreviatedType
            elif t.IsGenericParameter then t.GenericParameter.Name = name
            else t.GenericArguments |> Seq.exists (mentionsParameter name))

    /// Rule 2: G is the instance parameter of m, a generic parameter of m or of its declaring entity that also occurs in
    /// m's declared return type or among that entity's type parameters.
    let private isInstanceParameter (m: FSharpMemberOrFunctionOrValue) (declaredReturn: FSharpType) (g: FSharpType) =
        attempt false (fun () ->
            let g = strip g

            if not g.IsGenericParameter then
                false
            else
                let name = g.GenericParameter.Name
                let all, entity = typars m
                all.Contains name && (entity.Contains name || mentionsParameter name declaredReturn))

    /// An event member: compiled name on, or on followed by an upper-case letter (onClick). Only its 'inst -> 'event ->
    /// unit argument is a handler; any other function of that shape (a property writer, which Ranvier.View runs in the
    /// render effect's commit) is not (ruling T5-3).
    let private isEventMember (m: FSharpMemberOrFunctionOrValue) : bool =
        attempt false (fun () ->
            let n = m.CompiledName
            n = "on" || (n.Length > 2 && n.StartsWith("on", StringComparison.Ordinal) && Char.IsUpper n[2]))

    /// Rules 2 to 4, for an argument no name decides.
    let private byShape (m: FSharpMemberOrFunctionOrValue) (declaredReturn: FSharpType) (d: FSharpType) : ViewArg =
        // Composed is for values Ranvier.View composes into the template. A function or delegate that no rule above
        // classifies is user code that runs at a time the model does not know: Unmodelled.
        let fallback () =
            let t = strip d

            let callable =
                t.IsFunctionType || (t.HasTypeDefinition && t.TypeDefinition.IsDelegate)

            if mentionsView d && not callable then
                ViewArg.Composed
            else
                ViewArg.Unmodelled

        attempt ViewArg.Unmodelled (fun () ->
            let d = strip d

            if d.IsFunctionType then
                let g = d.GenericArguments[0]
                let r = strip d.GenericArguments[1]

                if isInstanceParameter m declaredReturn g then
                    if r.IsFunctionType then
                        if isUnit r.GenericArguments[1] && isEventMember m then
                            ViewArg.Handler
                        else
                            fallback ()
                    else
                        ViewArg.Binding false
                else
                    fallback ()
            elif isInstanceParameter m declaredReturn d then
                ViewArg.Instance
            else
                fallback ())

    /// The type an argument's curried function finally returns.
    let rec private finalResult (t: FSharpType) : FSharpType =
        let t = strip t
        if t.IsFunctionType then finalResult t.GenericArguments[1] else t

    /// The instance type key an argument of this role and type gives. None: the argument is not a function that takes an
    /// instance, or the type is a generic parameter.
    let private instanceOf (reads: Reads) (a: FSharpType) : string option =
        attempt None (fun () ->
            let a = strip a

            match reads with
            | Nothing -> None
            | Result -> typeKey (finalResult a)
            | FirstParam ->
                if a.IsFunctionType then
                    typeKey a.GenericArguments[0]
                elif a.HasTypeDefinition && a.TypeDefinition.IsDelegate && a.GenericArguments.Count > 0 then
                    typeKey a.GenericArguments[0]
                else
                    None)

    let private defaultReads (role: ViewArg) : Reads =
        match role with
        | ViewArg.Binding _
        | ViewArg.Handler
        | ViewArg.RunsOnce
        | ViewArg.Props true -> FirstParam
        | ViewArg.Setup -> Result
        | _ -> Nothing

    let private componentType = "Ranvier.View.Template.Component`1"

    /// The type is defined in a view assembly. False when the type cannot be read.
    let isViewType (t: FSharpType) : bool =
        attempt false (fun () ->
            let t = strip t
            t.HasTypeDefinition && isViewAssembly t.TypeDefinition.Assembly.SimpleName)

    /// The type parameter names the view assemblies give an instance: 'inst (templates, parts, sources, builders), 'i
    /// (element types), 'instance (Ranvier.Css).
    let private instanceNames = set [ "inst"; "instance"; "i" ]

    /// The index of an entity's instance type parameter.
    let private instancePosition (e: FSharpEntity) : int option =
        attempt None (fun () -> e.GenericParameters |> Seq.tryFindIndex (fun g -> instanceNames.Contains g.Name))

    /// A type's key, else a stable string for it (a function type, a generic parameter): it names the type a view value
    /// is over, which only proves the value built; no field read consults it.
    let stableKey (t: FSharpType) : string =
        match typeKey t with
        | Some k -> k
        | None -> attempt "type:?" (fun () -> "type:" + (strip t).Format(FSharpDisplayContext.Empty))

    /// A view value type (ruling T5-1): Component<P>, or a generic type of a view assembly over an instance (a type
    /// parameter named inst, instance or i). Values of it carry a ViewOf flow. False when the type cannot be read.
    let isViewValue (t: FSharpType) : bool =
        attempt false (fun () ->
            let t = strip t

            t.HasTypeDefinition
            && isViewAssembly t.TypeDefinition.Assembly.SimpleName
            && t.GenericArguments.Count > 0
            && (t.TypeDefinition.TryFullName = Some componentType
                || (instancePosition t.TypeDefinition).IsSome))

    /// The key the view values of type t are over: PropsOf P for Component<P>, InstanceOf T for the instance argument of
    /// any other view value type; for an array of view values, its element's. None for any other type.
    let viewKey (t: FSharpType) : SymbolKey option =
        attempt None (fun () ->
            let t = strip t

            let t =
                if t.HasTypeDefinition && t.TypeDefinition.IsArrayType then
                    strip t.GenericArguments[0]
                else
                    t

            if not (isViewValue t) then
                None
            elif t.TypeDefinition.TryFullName = Some componentType then
                Some(PropsOf(stableKey t.GenericArguments[0]))
            else
                instancePosition t.TypeDefinition
                |> Option.map (fun i -> InstanceOf(stableKey t.GenericArguments[i])))

    /// The type is a view value type or mentions one, through abbreviations, generic arguments, functions and tuples.
    /// False when the type cannot be read.
    let rec mentionsViewValue (t: FSharpType) : bool =
        attempt false (fun () ->
            isViewValue t || (strip t).GenericArguments |> Seq.exists mentionsViewValue)

    /// The keys outside code reaches through a value of type t (§5.2, ruling T5-2): PropsOf P for each Component<P> the
    /// type mentions (a component hides its instance), InstanceOf T for each other view value type over T, and InstanceOf
    /// for each project type argument of any other generic view-assembly type, through abbreviations, generic arguments,
    /// functions and tuples. Outside code mounts or renders such a value with values of its own, so a view value's own
    /// type argument is not looked into. A type argument without a key (a generic parameter) gives none.
    let rec templateKeys (t: FSharpType) : SymbolKey list =
        attempt [] (fun () ->
            let t = strip t

            let projectKey (a: FSharpType) =
                attempt None (fun () ->
                    let a = strip a

                    if a.IsAnonRecordType || (a.HasTypeDefinition && a.TypeDefinition.Assembly.FileName.IsNone) then
                        typeKey a
                    else
                        None)

            if isViewValue t then
                if t.TypeDefinition.TryFullName = Some componentType then
                    typeKey t.GenericArguments[0] |> Option.map PropsOf |> Option.toList
                else
                    instancePosition t.TypeDefinition
                    |> Option.bind (fun i -> typeKey t.GenericArguments[i])
                    |> Option.map InstanceOf
                    |> Option.toList
            elif
                t.HasTypeDefinition
                && isViewAssembly t.TypeDefinition.Assembly.SimpleName
                && t.GenericArguments.Count > 0
            then
                t.GenericArguments |> Seq.choose projectKey |> Seq.distinct |> Seq.map InstanceOf |> List.ofSeq
            else
                t.GenericArguments |> Seq.collect templateKeys |> Seq.distinct |> List.ofSeq)

    /// The 'props of the first Component<_> among the types.
    let private propsTypeIn (types: FSharpType list) : string option =
        attempt None (fun () ->
            types
            |> List.tryPick (fun t ->
                let t = strip t

                if
                    t.HasTypeDefinition
                    && t.TypeDefinition.TryFullName = Some componentType
                    && t.GenericArguments.Count = 1
                then
                    Some(typeKey t.GenericArguments[0])
                else
                    None)
            |> Option.flatten)

    /// classify with the release gate given: accept decides over the (assembly, version) pairs of m's assembly and of every
    /// view assembly its declared types name. The member tables that decide the checked list read candidate releases
    /// through it (results/reactive/view-members); the analysis never does.
    let classifyWith
        (accept: (string * string option) list -> bool)
        (m: FSharpMemberOrFunctionOrValue)
        (argTypes: FSharpType list)
        (resultType: FSharpType)
        : ViewCall option =
        attempt None (fun () ->
            let own = m.Assembly.SimpleName

            if not (viewAssemblies.Contains own && covers m) then
                None
            else
                let declared = [ for g in m.CurriedParameterGroups do for p in g -> p.Type ]
                let declaredReturn = m.ReturnParameter.Type
                let pairs = (own, versionOf own m.Assembly.FileName) :: assembliesIn (declaredReturn :: declared)

                if not (accept pairs) then
                    None
                else
                    let marks = byName.TryFind(keyOf m) |> Option.defaultValue []

                    // The role of each argument, and where its instance is read from.
                    let decided =
                        argTypes
                        |> List.mapi (fun i a ->
                            match marks |> List.tryFind (fun (index, _, _) -> index = i), List.tryItem i declared with
                            | Some(_, role, reads), _ -> role, defaultArg reads (defaultReads role), a
                            | None, Some d ->
                                let role = byShape m declaredReturn d
                                role, defaultReads role, a
                            | None, None -> ViewArg.Unmodelled, Nothing, a)

                    let args = decided |> List.map (fun (role, _, _) -> role)

                    // The first argument that takes the instance, or builds it.
                    let instance =
                        decided
                        |> List.tryPick (fun (role, reads, a) ->
                            match role with
                            | ViewArg.Binding _
                            | ViewArg.Handler
                            | ViewArg.RunsOnce
                            | ViewArg.Setup
                            | ViewArg.Props true when reads <> Nothing -> Some(instanceOf reads a)
                            | _ -> None)
                        |> Option.flatten

                    let propsType =
                        if
                            args
                            |> List.exists (function
                                | ViewArg.Setup
                                | ViewArg.Props _ -> true
                                | _ -> false)
                        then
                            propsTypeIn (argTypes @ [ resultType ])
                        else
                            None

                    Some
                        { Args = args
                          Instance = instance
                          PropsType = propsType })

    /// How Ranvier.View runs each argument of a call to m (§5.2), or None when m is not a member of a view assembly at a
    /// checked version, or names (in its declared parameter or return types) a view assembly that is not at one. argTypes
    /// are the arguments' instantiated types, the receiver excluded, and resultType the call's type.
    let classify (m: FSharpMemberOrFunctionOrValue) (argTypes: FSharpType list) (resultType: FSharpType) : ViewCall option =
        classifyWith allChecked m argTypes resultType
