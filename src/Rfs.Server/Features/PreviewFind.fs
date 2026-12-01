/// <summary>
/// Finds the Ranvier.View DSL components a file declares, for the preview lens: from the file's check results alone, so
/// it works with the Ranvier analysis switched off.
/// </summary>
/// <remarks>
/// A value or function is a component when its result type is <c>Ranvier.View.Template.Component</c> and its body, under
/// <c>Let</c> and <c>Sequential</c>, ends in a call of <c>Component.template</c>, <c>ofMembers</c> or <c>ofClass</c> of the
/// Dsl builders. The Sugar builders and <c>Component.define</c> build components too, but are never previewable. A type is
/// one by its members: a static <c>Create</c> of (Setup, props) and a static <c>View</c> (<c>ofMembers</c>), or a
/// constructor of (Setup, props) and that <c>View</c> (<c>ofClass</c>).
/// </remarks>
module internal Rfs.Server.Features.PreviewFind

open System
open System.IO
open FSharp.Compiler.CodeAnalysis
open FSharp.Compiler.Symbols
open FSharp.Compiler.Symbols.FSharpExprPatterns
open FSharp.Compiler.Text

/// One previewable component.
type Found =
    {
        /// Namespace.Module.name for a value or function (the module's full name, which FCS spells as compiled, and the
        /// value's compiled name: the key the hot-reload host patches by), the type's full name for a type.
        Key: string
        Label: string
        /// "value", "function", "members" or "class".
        Shape: string
        Range: range
        /// None for unit props.
        Props: FSharpType option
        /// A function's named arguments, in order, without unit ones: a function of unit has none.
        Args: (string * FSharpType) list
        Symbol: FSharpSymbol
        /// False when the symbol, its props type or one of their enclosing entities is private or internal.
        Accessible: bool
        /// None, or "generic": the component is not previewable as it stands.
        Reason: string option
    }

let private attempt (fallback: 'T) (f: unit -> 'T) : 'T =
    try
        f ()
    with _ ->
        fallback

let private builders = "Ranvier.View.Dsl.Builders.Component."

/// The member keys (declaring entity full name + "." + compiled name) of the Dsl builders that make a component: the
/// ones Rfs.Reactive's view member table lists, without its analysis state.
let private builderKeys =
    set [ builders + "template"; builders + "ofMembers"; builders + "ofClass" ]

let private memberKey (m: FSharpMemberOrFunctionOrValue) =
    attempt "" (fun () ->
        match m.DeclaringEntity with
        | Some e -> e.FullName + "." + m.CompiledName
        | None -> m.CompiledName)

let rec private strip (t: FSharpType) : FSharpType =
    if t.IsAbbreviation then strip t.AbbreviatedType else t

let private fullNameOf (t: FSharpType) : string option =
    attempt None (fun () ->
        let t = strip t
        if t.HasTypeDefinition then t.TypeDefinition.TryFullName else None)

let private isUnit (t: FSharpType) =
    fullNameOf t = Some "Microsoft.FSharp.Core.Unit"

let private isSetup (t: FSharpType) =
    fullNameOf t = Some "Ranvier.View.Representation.Setup"

/// The props of a Component type: None when the type is not one, Some None for unit props.
let private propsOfComponent (t: FSharpType) : FSharpType option option =
    attempt None (fun () ->
        let t = strip t

        if fullNameOf t = Some "Ranvier.View.Template.Component`1" && t.GenericArguments.Count = 1 then
            let props = t.GenericArguments[0]
            Some(if isUnit props then None else Some props)
        else
            None)

/// The body's last expression under Let, Sequential and TypeLambda.
let rec private tail (e: FSharpExpr) : FSharpExpr =
    match e with
    | Let(_, body)
    | Sequential(_, body)
    | TypeLambda(_, body) -> tail body
    | _ -> e

let private buildsComponent (body: FSharpExpr) =
    match tail body with
    | Call(_, m, _, _, _) -> builderKeys.Contains(memberKey m)
    | _ -> false

let private accessibleSymbol (symbol: FSharpSymbol) =
    let rec chain (e: FSharpEntity option) =
        match e with
        | Some e -> e.Accessibility.IsPublic && chain e.DeclaringEntity
        | None -> true

    match symbol with
    | :? FSharpMemberOrFunctionOrValue as v -> v.Accessibility.IsPublic && chain v.DeclaringEntity
    | :? FSharpEntity as e -> e.Accessibility.IsPublic && chain e.DeclaringEntity
    | _ -> true

let private accessibleType (t: FSharpType) =
    attempt true (fun () ->
        let t = strip t
        not t.HasTypeDefinition || accessibleSymbol t.TypeDefinition)

let private withProps (props: FSharpType option) (accessible: bool) =
    accessible && (props |> Option.forall accessibleType)

let private ofValue (v: FSharpMemberOrFunctionOrValue) (args: FSharpMemberOrFunctionOrValue list list) (body: FSharpExpr) =
    match attempt None (fun () -> propsOfComponent v.ReturnParameter.Type) with
    | Some props when attempt false (fun () -> buildsComponent body) ->
        let arguments =
            [ for group in args do
                  for a in group do
                      if not (isUnit a.FullType) then
                          yield a.DisplayName, a.FullType ]

        let owner =
            v.DeclaringEntity
            |> Option.map (fun e -> e.FullName + ".")
            |> Option.defaultValue ""

        Some
            { Key = owner + v.CompiledName
              Label = v.DisplayName
              Shape = if args.IsEmpty then "value" else "function"
              Range = v.DeclarationLocation
              Props = props
              Args = arguments
              Symbol = v
              Accessible = withProps props (accessibleSymbol v)
              Reason = if v.GenericParameters.Count > 0 then Some "generic" else None }
    | _ -> None

let private hasStaticView (e: FSharpEntity) =
    e.MembersFunctionsAndValues
    |> Seq.exists (fun m ->
        not m.IsInstanceMember
        && m.DisplayName = "View"
        && fullNameOf m.ReturnParameter.Type = Some "Ranvier.View.Template.TemplateView`1")

/// The props of a (Setup, props) parameter list: None when the parameters are not that, Some None for unit props.
let private setupAndProps (m: FSharpMemberOrFunctionOrValue) : FSharpType option option =
    match
        [ for group in m.CurriedParameterGroups do
              for p in group -> p.Type ]
    with
    | [ setup; props ] when isSetup setup -> Some(if isUnit props then None else Some props)
    | _ -> None

let private ofType (e: FSharpEntity) =
    if e.IsFSharpModule || e.IsFSharpAbbreviation || e.IsInterface || not (attempt false (fun () -> hasStaticView e)) then
        None
    else
        let members = e.MembersFunctionsAndValues

        let create =
            members
            |> Seq.tryPick (fun m ->
                if not m.IsInstanceMember && not m.IsConstructor && m.DisplayName = "Create" then
                    setupAndProps m
                else
                    None)

        let ctor =
            members
            |> Seq.tryPick (fun m -> if m.IsConstructor then setupAndProps m else None)

        let shape =
            match create, ctor with
            | Some props, _ -> Some("members", props)
            | None, Some props -> Some("class", props)
            | None, None -> None

        shape
        |> Option.map (fun (shape, props) ->
            { Key = e.FullName
              Label = e.DisplayName
              Shape = shape
              Range = e.DeclarationLocation
              Props = props
              Args = []
              Symbol = e
              Accessible = withProps props (accessibleSymbol e)
              Reason = if e.GenericParameters.Count > 0 then Some "generic" else None })

/// The previewable components of a checked implementation file, in source order. Empty for a signature file.
let find (results: FSharpCheckFileResults) : Found list =
    match results.ImplementationFile with
    | None -> []
    | Some file ->
        let rec walk (d: FSharpImplementationFileDeclaration) : Found list =
            match d with
            | FSharpImplementationFileDeclaration.Entity(e, subs) ->
                if e.IsFSharpModule || e.IsNamespace then
                    List.collect walk subs
                else
                    ofType e |> Option.toList
            | FSharpImplementationFileDeclaration.MemberOrFunctionOrValue(v, args, body) -> ofValue v args body |> Option.toList
            | FSharpImplementationFileDeclaration.InitAction _ -> []

        file.Declarations
        |> List.collect walk
        |> List.sortBy (fun f -> f.Range.StartLine, f.Range.StartColumn)

/// The canonical id of each package projectOf reports, by the lower case folder the package cache gives it.
let private packages =
    Map
        [ for id in
              [ "Ranvier.View"
                "Ranvier.View.Traced"
                "Ranvier.View.WebCore.Hmr"
                "Ranvier.View.WebCore.Hmr.Traced"
                "Ranvier.Css.Bindings" ] -> id.ToLowerInvariant(), id ]

/// The (package id, version) of each reference of the form .../<id>/<version>/lib/<tfm>/<assembly>.dll that is one of
/// the packages projectOf reports.
let private referencedPackages (options: FSharpProjectOptions) : (string * string) list =
    [ for o in options.OtherOptions do
          if o.StartsWith("-r:", StringComparison.Ordinal) then
              let parts = o.Substring(3).Split([| '\\'; '/' |], StringSplitOptions.RemoveEmptyEntries)
              let n = parts.Length

              if n >= 5 && String.Equals(parts[n - 3], "lib", StringComparison.OrdinalIgnoreCase) then
                  match packages.TryFind(parts[n - 5].ToLowerInvariant()) with
                  | Some id -> yield id, parts[n - 4]
                  | None -> () ]

/// "net10.0" from a NET10_0 define, or "" when the project defines none.
let private targetFramework (options: FSharpProjectOptions) =
    options.OtherOptions
    |> Array.tryPick (fun o ->
        if o.StartsWith("--define:NET", StringComparison.Ordinal) then
            let m = Text.RegularExpressions.Regex.Match(o.Substring 9, @"^NET(\d+)_(\d+)$")
            if m.Success then Some $"net{m.Groups[1].Value}.{m.Groups[2].Value}" else None
        else
            None)
    |> Option.defaultValue ""

/// The project's Ranvier.View and hot-reload host releases, and whether it references Ranvier.Css.Bindings, read from
/// the package cache layout of its references.
let projectOf (options: FSharpProjectOptions) : Rfs.PreviewProtocol.Project =
    let referenced = referencedPackages options

    let release (ids: string list) =
        ids
        |> List.tryPick (fun id -> referenced |> List.tryFind (fun (i, _) -> i = id))
        |> function
            | Some(id, version) -> id + "/" + version
            | None -> null

    {| path = options.ProjectFileName
       name = Path.GetFileNameWithoutExtension options.ProjectFileName
       targetFramework = targetFramework options
       ranvierView = release [ "Ranvier.View"; "Ranvier.View.Traced" ]
       hmr = release [ "Ranvier.View.WebCore.Hmr"; "Ranvier.View.WebCore.Hmr.Traced" ]
       cssBindings = referenced |> List.exists (fun (id, _) -> id = "Ranvier.Css.Bindings") |}
