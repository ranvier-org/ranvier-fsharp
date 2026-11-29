module Rfs.Reactive.Tests.ViewModelTests

open System.IO
open Expecto
open FSharp.Compiler.Symbols
open Rfs.Reactive
open FSharp.Compiler.Symbols.FSharpExprPatterns

/// Every call on the marked line of Views.fs to a member of the display name: the member, the instantiated types of its
/// arguments (the receiver excluded) and the call's type.
let private callsOn (marker: string) (name: string) : (FSharpMemberOrFunctionOrValue * FSharpType list * FSharpType) list =
    let line = Fixture.viewLine "Views.fs" marker
    let _, check = Fixture.viewCheckResults "Views.fs"

    let found = ResizeArray()

    let rec visit (e: FSharpExpr) =
        match e with
        | Call(_, m, _, _, args) when e.Range.StartLine = line && m.DisplayName = name ->
            found.Add((m, [ for a in args -> a.Type ], e.Type))
        | _ -> ()

        for s in e.ImmediateSubExpressions do
            visit s

    let rec declarations (ds: FSharpImplementationFileDeclaration list) =
        for d in ds do
            match d with
            | FSharpImplementationFileDeclaration.Entity(_, subs) -> declarations subs
            | FSharpImplementationFileDeclaration.MemberOrFunctionOrValue(_, _, body) -> visit body
            | FSharpImplementationFileDeclaration.InitAction body -> visit body

    declarations check.ImplementationFile.Value.Declarations
    List.ofSeq found

/// The one call on the marked line to the member, classified with its instantiated argument types.
let private classified (marker: string) (name: string) : ViewCall =
    // An enclosing builder's Yield of the element starts on the same line: the call of interest has a lambda.
    let isFunction (t: FSharpType) =
        let rec strip (t: FSharpType) = if t.IsAbbreviation then strip t.AbbreviatedType else t
        (strip t).IsFunctionType

    let calls = callsOn marker name

    let calls =
        match calls with
        | _ :: _ :: _ ->
            calls |> List.filter (fun (_, args, _) -> args |> List.exists isFunction)
        | _ -> calls

    match calls with
    | [ m, args, result ] ->
        match ViewModel.classify m args result with
        | Some call -> call
        | None -> failwithf "%s on @%s is not classified" name marker
    | calls -> failwithf "%d calls of %s on @%s" calls.Length name marker

let private repoRoot = Path.GetFullPath(Path.Combine(Fixture.dir, "..", "..", ".."))

[<Tests>]
let tests =
    testList
        "Reactive.ViewModel"
        [ testCase "a yielded lambda is a binding"
          <| fun () ->
              for marker in [ "bText"; "bLabel" ] do
                  let call = classified marker "Yield"
                  Expect.equal call.Args [ ViewArg.Binding false ] marker
                  Expect.equal call.Instance (Some "Views.State") marker

          testCase "an event handler is a handler"
          <| fun () ->
              let call = classified "bClick" "onClick"
              Expect.equal call.Args [ ViewArg.Handler ] ""
              Expect.equal call.Instance (Some "Views.State") ""

          testCase "attribute, show and style conditions are bindings"
          <| fun () ->
              Expect.equal (classified "bAttr" "disabled").Args [ ViewArg.Binding false ] "attribute"
              Expect.equal (classified "bShow" "show").Args [ ViewArg.Binding false; ViewArg.Composed ] "show"
              Expect.equal (classified "bStyle" "whenActive").Args [ ViewArg.Binding false ] "style"

          testCase "a placed hook runs once"
          <| fun () -> Expect.equal (classified "bHook" "mounted").Args [ ViewArg.RunsOnce ] ""

          testCase "from's accessor reads what it returns"
          <| fun () -> Expect.equal (classified "bFrom" "from").Args [ ViewArg.Binding true ] ""

          testCase "each's key is not a binding, its items are"
          <| fun () ->
              Expect.equal
                  (classified "bEach" "each").Args
                  [ ViewArg.Unmodelled; ViewArg.Binding false; ViewArg.Composed ]
                  ""

          testCase "a for in a template runs at build"
          <| fun () -> Expect.equal (List.item 1 (classified "bFor" "For").Args) ViewArg.AtBuild ""

          testCase "template's setup is the setup"
          <| fun () ->
              let call = classified "vapp" "template"
              Expect.equal call.Args [ ViewArg.Setup; ViewArg.Composed ] ""
              Expect.equal call.Instance (Some "Views.State") ""
              Expect.equal call.PropsType (Some "Views.Props") ""

          testCase "render's props are props"
          <| fun () ->
              let call = classified "vrender" "render"
              Expect.equal call.Args [ ViewArg.Composed; ViewArg.Props false ] ""
              Expect.equal call.PropsType (Some "Views.Props") ""

          testCase "an unchecked version classifies nothing"
          <| fun () ->
              Expect.isFalse (ViewModel.isChecked "Ranvier.View" "0.6.0") "0.6.0"
              Expect.isTrue (ViewModel.isChecked "Ranvier.View" "0.2.0") "0.2.0"
              Expect.isFalse (ViewModel.isChecked "Ranvier.View.WebCore.Hmr" "0.1.4") "Hmr 0.1.4"
              // The same member, its assembly read at an unchecked release.
              let m, args, result = callsOn "bText" "Yield" |> List.find (fun (_, args, _) -> args |> List.exists (fun a -> a.IsFunctionType))
              Expect.isNone (ViewModel.classifyWith (fun pairs -> ViewModel.allChecked [ for n, _ in pairs -> n, Some "0.6.0" ]) m args result) "the same call with its assemblies read as 0.6.0"
              Expect.isSome (ViewModel.classify m args result) "the fixture's own release is checked"

          testCase "a member outside the view assemblies is not classified"
          <| fun () ->
              let _, check = Fixture.checkResults "Calls.fs"
              let line = Fixture.line "Calls.fs" "stored"

              let m =
                  check.GetAllUsesOfAllSymbolsInFile()
                  |> Seq.pick (fun su ->
                      match su.Symbol with
                      | :? FSharpMemberOrFunctionOrValue as m when su.Range.StartLine = line && m.DisplayName = "Add" ->
                          Some m
                      | _ -> None)

              Expect.isNone (ViewModel.classify m [] m.ReturnParameter.Type) ""

          testCase "the release is the version folder of the file in the package cache"
          <| fun () ->
              let version name file = ViewModel.versionOf name (Some file)
              let cache = "<nuget-packages>"
              Expect.equal (version "Ranvier.View" (cache + "\\ranvier.view\\0.2.0\\lib\\net10.0\\Ranvier.View.dll")) (Some "0.2.0") "windows"
              Expect.equal (version "Ranvier.View" (cache + "/Ranvier.View/0.3.0/lib/net8.0/Ranvier.View.dll")) (Some "0.3.0") "case and slashes"
              // Ranvier.Css.dll is carried by the package ranvier.css.core.
              Expect.equal (version "Ranvier.Css" (cache + "/ranvier.css.core/0.1.1/lib/net10.0/Ranvier.Css.dll")) (Some "0.1.1") "css core"
              Expect.isNone (version "Ranvier.Css" (cache + "/ranvier.css/0.1.0-alpha.3/lib/net10.0/Ranvier.Css.dll")) "an old package"
              Expect.isNone (version "Ranvier.View" "C:/work/Ranvier.View/bin/Debug/net10.0/Ranvier.View.dll") "a local build"
              Expect.isNone (ViewModel.versionOf "Ranvier.View" None) "the compilation itself"

          testCase "a member that names an unchecked view assembly is not classified"
          <| fun () ->
              let pairs css view =
                  [ "Ranvier.Css.View", Some css
                    "Ranvier.View", Some view ]

              Expect.isTrue (ViewModel.allChecked (pairs "0.1.1" "0.2.0")) "both checked"
              Expect.isFalse (ViewModel.allChecked (pairs "0.1.1" "0.6.0")) "its View is not"
              Expect.isFalse (ViewModel.allChecked (pairs "0.9.9" "0.2.0")) "its own release is not"
              Expect.isFalse (ViewModel.allChecked [ "Ranvier.View", None ]) "a file outside the cache"
              // The hot-reload host's source was read against Ranvier.View 0.2.0 only.
              Expect.isTrue (ViewModel.allChecked [ "Ranvier.View.WebCore.Hmr", Some "0.1.3"; "Ranvier.View", Some "0.2.0" ]) "host and 0.2.0"
              Expect.isFalse (ViewModel.allChecked [ "Ranvier.View.WebCore.Hmr", Some "0.1.4"; "Ranvier.View", Some "0.2.0" ]) "host 0.1.4"

              // A real Ranvier.Css.View member names Ranvier.View types: the gate sees both assemblies.
              let m, args, result = List.exactlyOne (callsOn "bStyle" "Run" |> List.filter (fun (m, _, _) -> m.Assembly.SimpleName = "Ranvier.Css.View"))
              let seen = ResizeArray()

              ViewModel.classifyWith
                  (fun pairs ->
                      seen.AddRange(pairs |> List.map fst)
                      true)
                  m
                  args
                  result
              |> ignore

              Expect.contains seen "Ranvier.Css.View" "its own assembly"
              Expect.contains seen "Ranvier.View" "the view assembly its types name"

          testCase "every 0.2.0 view member classifies as the committed table says"
          <| fun () ->
              let _, check = Fixture.viewCheckResults "Views.fs"
              let assemblies = check.ProjectContext.GetReferencedAssemblies()

              for name in [ "Ranvier.View"; "Ranvier.Css"; "Ranvier.Css.View" ] do
                  let asm = assemblies |> List.find (fun a -> a.SimpleName = name)

                  match ViewModel.versionOf name asm.FileName with
                  | None -> failtestf "%s is not in the package cache layout: %A" name asm.FileName
                  | Some version ->
                      let committed =
                          File.ReadAllLines(Path.Combine(repoRoot, "results", "reactive", "view-members", $"{name}-{version}.txt"))
                          |> List.ofArray

                      let actual = ViewMembers.lines asm
                      Expect.isNonEmpty actual name
                      Expect.equal actual committed $"{name} {version}" ]

[<Tests>]
let surfaceTests =
    testList
        "Reactive.ViewModel"
        [ testCase "a Template-layer member is not classified"
          <| fun () ->
              let _, check = Fixture.viewCheckResults "Views.fs"
              let view = check.ProjectContext.GetReferencedAssemblies() |> List.find (fun a -> a.SimpleName = "Ranvier.View")

              let rec entitiesOf (e: FSharpEntity) : seq<FSharpEntity> =
                  seq {
                      yield e
                      for n in e.NestedEntities do
                          yield! entitiesOf n
                  }

              let find (entity: string) (name: string) =
                  view.Contents.Entities
                  |> Seq.collect entitiesOf
                  |> Seq.filter (fun e -> e.TryFullName = Some entity)
                  |> Seq.collect (fun e -> e.MembersFunctionsAndValues)
                  |> Seq.find (fun m -> m.CompiledName = name)

              for entity, name in [ "Ranvier.View.Template.HookBuilder`1", "ref"; "Ranvier.View.Template.TemplateBuilder`1", "view"; "Ranvier.View.Typed", "mounted" ] do
                  let m = find entity name
                  let declared = [ for g in m.CurriedParameterGroups do for p in g -> p.Type ]
                  // Not even with the release gate open.
                  Expect.isNone (ViewModel.classifyWith (fun _ -> true) m declared m.ReturnParameter.Type) $"{entity}.{name}"

              // The Dsl counterpart is covered.
              let dsl = find "Ranvier.View.Dsl.Builders" "view"
              let declared = [ for g in dsl.CurriedParameterGroups do for p in g -> p.Type ]
              Expect.isSome (ViewModel.classifyWith (fun _ -> true) dsl declared dsl.ReturnParameter.Type) "Dsl.view" ]
