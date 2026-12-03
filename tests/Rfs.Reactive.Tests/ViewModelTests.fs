module Rfs.Reactive.Tests.ViewModelTests

open System.IO
open Expecto
open FSharp.Compiler.Symbols
open Rfs.Reactive
open FSharp.Compiler.Symbols.FSharpExprPatterns

/// Every call on the marked line of a fixture's Views.fs to a member of the display name: the member, the instantiated
/// types of its arguments (the receiver excluded) and the call's type. lineOf and checkResults are the fixture's
/// Fixture.viewLine and Fixture.viewCheckResults, or their counterparts for another Ranvier.View fixture.
let internal callsIn
    (lineOf: string -> string -> int)
    (checkResults: string -> string * FSharp.Compiler.CodeAnalysis.FSharpCheckFileResults)
    (marker: string)
    (name: string)
    : (FSharpMemberOrFunctionOrValue * FSharpType list * FSharpType) list =
    let line = lineOf "Views.fs" marker
    let _, check = checkResults "Views.fs"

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

/// callsIn over the Ranvier.View 0.7.0 fixture, tests/fixtures/ReactiveView.
let private callsOn = callsIn Fixture.viewLine Fixture.viewCheckResults

/// The one call on the marked line of a fixture's Views.fs to the member: the member, and the call classified with its
/// instantiated argument types.
let internal classifiedCallIn
    (calls: string -> string -> (FSharpMemberOrFunctionOrValue * FSharpType list * FSharpType) list)
    (marker: string)
    (name: string)
    : FSharpMemberOrFunctionOrValue * ViewCall =
    // An enclosing builder's Yield of the element starts on the same line: the call of interest has a lambda.
    let isFunction (t: FSharpType) =
        let rec strip (t: FSharpType) = if t.IsAbbreviation then strip t.AbbreviatedType else t
        (strip t).IsFunctionType

    let calls = calls marker name

    let calls =
        match calls with
        | _ :: _ :: _ ->
            calls |> List.filter (fun (_, args, _) -> args |> List.exists isFunction)
        | _ -> calls

    match calls with
    | [ m, args, result ] ->
        match ViewModel.classify m args result with
        | Some call -> m, call
        | None -> failwithf "%s on @%s is not classified" name marker
    | calls -> failwithf "%d calls of %s on @%s" calls.Length name marker

/// classifiedCallIn over the Ranvier.View 0.7.0 fixture.
let private classifiedCall = classifiedCallIn callsOn

/// The one call on the marked line to the member, classified with its instantiated argument types.
let private classified (marker: string) (name: string) : ViewCall = snd (classifiedCall marker name)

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

          testCase "an SVG element takes the roles of the element types it inherits"
          <| fun () ->
              // filter and animate are new in Ranvier.View 0.7.0: each declares nothing but its two constructors.
              let attribute, call = classifiedCall "bSvgAttr" "attribute"
              Expect.equal call.Args [ ViewArg.Unmodelled; ViewArg.Binding false ] "filter.attribute"
              Expect.equal call.Instance (Some "Views.State") "filter.attribute"
              Expect.equal attribute.DeclaringEntity.Value.FullName "Ranvier.View.Dsl.Builders.TagBase`2" "filter.attribute"

              let onClick, call = classifiedCall "bSvgClick" "onClick"
              Expect.equal call.Args [ ViewArg.Handler ] "animate.onClick"
              Expect.equal call.Instance (Some "Views.State") "animate.onClick"
              Expect.equal onClick.DeclaringEntity.Value.FullName "Ranvier.View.Dsl.Elements.TagScope`2" "animate.onClick"

          testCase "an unchecked version classifies nothing"
          <| fun () ->
              Expect.isFalse (ViewModel.isChecked "Ranvier.View" "0.1.50") "0.1.50"

              for v in [ "0.2.0"; "0.3.0"; "0.4.0"; "0.5.0"; "0.6.0"; "0.7.0"; "0.8.0"; "0.9.0" ] do
                  Expect.isTrue (ViewModel.isChecked "Ranvier.View" v) v
                  Expect.isTrue (ViewModel.isChecked "Ranvier.View.Dom" v) $"Dom {v}"

              Expect.isFalse (ViewModel.isChecked "Ranvier.View.WebCore.Hmr" "0.1.2") "Hmr 0.1.2"

              for v in [ "0.1.9"; "0.1.10"; "0.2.0"; "0.3.0"; "0.4.0"; "0.5.0" ] do
                  Expect.isTrue (ViewModel.isChecked "Ranvier.View.WebCore.Hmr" v) $"Hmr {v}"
              // The same member, its assembly read at an unchecked release.
              let m, args, result = callsOn "bText" "Yield" |> List.find (fun (_, args, _) -> args |> List.exists (fun a -> a.IsFunctionType))
              Expect.isNone (ViewModel.classifyWith (fun pairs -> ViewModel.allChecked [ for n, _ in pairs -> n, Some "0.1.50" ]) m args result) "the same call with its assemblies read as 0.1.50"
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
              Expect.isTrue (ViewModel.allChecked (pairs "0.3.2" "0.7.0")) "both checked at their newest releases"
              Expect.isFalse (ViewModel.allChecked (pairs "0.1.1" "0.1.50")) "its View is not"
              Expect.isFalse (ViewModel.allChecked (pairs "0.9.9" "0.2.0")) "its own release is not"
              Expect.isFalse (ViewModel.allChecked [ "Ranvier.View", None ]) "a file outside the cache"
              // The hot-reload host was read against Ranvier.View 0.2.0 to 0.9.0: its source is the same from 0.1.3 to
              // 0.1.10, and 0.2.0 to 0.5.0 add preview mode over the same Ranvier.View symbols and reflection targets.
              let host hmr view =
                  [ "Ranvier.View.WebCore.Hmr", Some hmr
                    "Ranvier.View", Some view ]

              Expect.isTrue (ViewModel.allChecked (host "0.1.3" "0.2.0")) "host and 0.2.0"
              Expect.isTrue (ViewModel.allChecked (host "0.1.8" "0.7.0")) "host 0.1.8 and View 0.7.0"
              Expect.isTrue (ViewModel.allChecked (host "0.1.3" "0.7.0")) "host 0.1.3 and View 0.7.0"
              Expect.isTrue (ViewModel.allChecked (host "0.1.9" "0.8.0")) "host 0.1.9 and View 0.8.0"
              Expect.isTrue (ViewModel.allChecked (host "0.1.10" "0.9.0")) "host 0.1.10 and View 0.9.0"
              Expect.isTrue (ViewModel.allChecked (host "0.5.0" "0.9.0")) "host 0.5.0 and View 0.9.0"
              Expect.isFalse (ViewModel.allChecked (host "0.1.2" "0.2.0")) "host 0.1.2"
              Expect.isFalse (ViewModel.allChecked (host "0.1.8" "0.1.50")) "host 0.1.8 and View 0.1.50"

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

          testCase "the hot-reload host needs a View release it was read against"
          <| fun () ->
              // Lists made up for the test: Ranvier.View 0.9.50 is checked but not among the host's View releases.
              let gate =
                  ViewModel.allCheckedWith
                      (Map
                          [ "Ranvier.View", [ "0.2.0"; "0.9.50" ]
                            "Ranvier.Css.View", [ "0.3.2" ]
                            "Ranvier.View.WebCore.Hmr", [ "0.1.8" ] ])
                      [ "0.2.0" ]

              Expect.isTrue (gate [ "Ranvier.View", Some "0.9.50" ]) "0.9.50 alone"
              Expect.isTrue (gate [ "Ranvier.Css.View", Some "0.3.2"; "Ranvier.View", Some "0.9.50" ]) "another assembly with 0.9.50"
              Expect.isTrue (gate [ "Ranvier.View.WebCore.Hmr", Some "0.1.8"; "Ranvier.View", Some "0.2.0" ]) "the host with 0.2.0"
              Expect.isFalse (gate [ "Ranvier.View.WebCore.Hmr", Some "0.1.8"; "Ranvier.View", Some "0.9.50" ]) "the host with 0.9.50"
              Expect.isFalse (gate [ "Ranvier.View.WebCore.Hmr", Some "0.1.50"; "Ranvier.View", Some "0.2.0" ]) "an unchecked host"

              for v in ViewModel.hostViews do
                  Expect.isTrue (ViewModel.isChecked "Ranvier.View" v) $"the host's View release {v} is checked"

          testCase "every checked release's committed table is its baseline's"
          <| fun () ->
              let baseline =
                  Map
                      [ "Ranvier.View", "0.2.0"
                        "Ranvier.View.Dom", "0.2.0"
                        "Ranvier.Css", "0.1.1"
                        "Ranvier.Css.View", "0.1.1"
                        "Ranvier.View.WebCore.Hmr", "0.1.3" ]

              // By line: the tool writes CRLF, and git stores LF.
              let table name version =
                  File.ReadAllLines(Path.Combine(repoRoot, "results", "reactive", "view-members", $"{name}-{version}.txt"))
                  |> List.ofArray

              // Ruling X8 4d: Ranvier.View 0.9.0 adds the typed SVG attribute members, each line a `readAttribute` overload
              // whose argument 0 is a binding. The baseline's lines stay, in order.
              let added (name: string) (version: string) (line: string) =
                  name = "Ranvier.View"
                  && version = "0.9.0"
                  && line.StartsWith "Ranvier.View.Dsl.SvgElements."
                  && line.EndsWith " 0 Binding false"

              for KeyValue(name, versions) in ViewModel.checkedVersions do
                  match baseline.TryFind name with
                  | None -> failtestf "%s has no baseline release" name
                  | Some first ->
                      let expected = table name first

                      for v in versions do
                          let lines = table name v
                          Expect.equal (lines |> List.filter (not << added name v)) expected $"{name} {v}"

              Expect.hasLength (table "Ranvier.View" "0.9.0" |> List.filter (added "Ranvier.View" "0.9.0")) 1106 "0.9.0's additions"

          testCase "every view member of the fixture's releases classifies as the committed table says"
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
