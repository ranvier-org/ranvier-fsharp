/// The Ranvier.View 0.9.0 fixture (tests/fixtures/ReactiveView09, on Ranvier 0.2.7): the calls ViewModelTests and ViewTests
/// cover at 0.7.0 keep their roles and verdicts at the newest checked release, and the typed SVG attribute members new in
/// 0.9.0 (ruling X8 4d) are bindings.
module Rfs.Reactive.Tests.View09Tests

open System.IO
open Expecto
open FSharp.Compiler.Symbols
open Rfs.Reactive
open Rfs.Reactive.Queries
open Rfs.Reactive.Queries.LensText

let private file = "Views.fs"

let private callsOn = ViewModelTests.callsIn Fixture.view09Line Fixture.view09CheckResults

let private classifiedCall = ViewModelTests.classifiedCallIn callsOn

let private classified (marker: string) (name: string) : ViewCall = snd (classifiedCall marker name)

/// The project graph of every unit of the fixture, joined once per run.
let private graph = lazy (Join.build (Fixture.view09Fragments ()))

let private onLine (marker: string) (s: Site) =
    Path.GetFileName s.File = file && s.Line = Fixture.view09Line file marker

/// The one node on the marked line that the filter keeps.
let private nodeWhere (keep: NodeInfo -> bool) (marker: string) : Site =
    match [ for KeyValue(s, info) in graph.Force().Nodes do if onLine marker s && keep info then s ] with
    | [ s ] -> s
    | found -> failtestf "expected one node on @%s, found %A" marker found

let private nodeAt (marker: string) : Site = nodeWhere (fun _ -> true) marker

let private bindingAt (marker: string) : Site = nodeWhere (fun info -> info.Kind = Binding) marker

let private infoOf (s: Site) : NodeInfo = graph.Force().Nodes[s]

let private readersOf (marker: string) : (Site * Certainty) list =
    match graph.Force().Readers.TryGetValue(nodeAt marker) with
    | true, readers -> readers
    | _ -> []

let private writeAt (marker: string) : WriteInfo =
    match graph.Force().Writes |> List.filter (fun w -> onLine marker w.At) with
    | [ w ] -> w
    | found -> failtestf "expected one write on @%s, found %A" marker found

let private bindingText (marker: string) : string =
    let path = Fixture.view09Path file

    match bindingHints (graph.Force()) path |> List.filter (fun h -> onLine marker h.At) with
    | [ h ] -> text (bindingParts short path h)
    | found -> failtestf "expected one binding hint on @%s, found %A" marker found

let private isFunction (t: FSharpType) =
    let rec strip (t: FSharpType) = if t.IsAbbreviation then strip t.AbbreviatedType else t
    (strip t).IsFunctionType

/// The one call on the marked line to the member that takes a lambda: the member, its argument types and its type.
let private lambdaCall (marker: string) (name: string) =
    match callsOn marker name |> List.filter (fun (_, args, _) -> args |> List.exists isFunction) with
    | [ call ] -> call
    | calls -> failtestf "%d calls of %s with a lambda on @%s" calls.Length name marker

[<Tests>]
let tests =
    testList
        "Reactive.View09"
        [ testCase "the fixture references Ranvier.View and Ranvier.View.Dom 0.9.0"
          <| fun () ->
              let _, check = Fixture.view09CheckResults file

              for name in [ "Ranvier.View"; "Ranvier.View.Dom" ] do
                  let asm = check.ProjectContext.GetReferencedAssemblies() |> List.find (fun a -> a.SimpleName = name)
                  Expect.equal (ViewModel.versionOf name asm.FileName) (Some "0.9.0") name

          testCase "the 0.7.0 fixture's calls keep their roles"
          <| fun () ->
              let text = classified "bText" "Yield"
              Expect.equal text.Args [ ViewArg.Binding false ] "a yielded lambda"
              Expect.equal text.Instance (Some "Views.State") "a yielded lambda"

              let click = classified "bClick" "onClick"
              Expect.equal click.Args [ ViewArg.Handler ] "onClick"
              Expect.equal click.Instance (Some "Views.State") "onClick"

              Expect.equal (classified "bAttr" "disabled").Args [ ViewArg.Binding false ] "disabled"
              Expect.equal (classified "bHook" "mounted").Args [ ViewArg.RunsOnce ] "mounted"

              let app = classified "vapp" "template"
              Expect.equal app.Args [ ViewArg.Setup; ViewArg.Composed ] "template"
              Expect.equal app.Instance (Some "Views.State") "template"
              Expect.equal app.PropsType (Some "Views.Props") "template"

              let render = classified "vrender" "render"
              Expect.equal render.Args [ ViewArg.Composed; ViewArg.Props false ] "render"
              Expect.equal render.PropsType (Some "Views.Props") "render"

          testCase "a typed SVG attribute member is a binding, its own or inherited"
          <| fun () ->
              // circle.r is declared on circle itself; circle.fill on the abstract SvgPresentationElement new in 0.9.0.
              for marker, name, entity in
                  [ "bSvgOwn", "r", "Ranvier.View.Dsl.SvgElements.circle`1"
                    "bSvgInherited", "fill", "Ranvier.View.Dsl.SvgElements.SvgPresentationElement`2" ] do
                  let m, call = classifiedCall marker name
                  Expect.equal call.Args [ ViewArg.Binding false ] $"circle.{name}"
                  Expect.equal call.Instance (Some "Views.State") $"circle.{name}"
                  Expect.equal m.DeclaringEntity.Value.FullName entity $"circle.{name}"

          testCase "bindings read the signals their lambdas read"
          <| fun () ->
              for node, binding in
                  [ "vcount", "bText"
                    "vlabel", "bLabel"
                    "vhidden", "bAttr"
                    "vradius", "bSvgOwn"
                    "vpaint", "bSvgInherited" ] do
                  Expect.contains (readersOf node) (bindingAt binding, Must) $"@{binding} reads @{node}"
                  Expect.isFalse (infoOf (bindingAt binding)).ReadsUnknown $"@{binding}'s template is private"

          testCase "a handler's writes run at top level on the instance setup returns"
          <| fun () ->
              let write = writeAt "vbump"
              Expect.equal write.Contexts [ TopLevel ] "the click handler runs outside any batch and tracked body"
              Expect.equal write.Writer None "no computation's run"
              Expect.equal write.Targets [ nodeAt "vcount" ] "s.Count of the handler's instance"
              Expect.isFalse write.TargetUnknown "bar's instance is the State setup builds"
              Expect.isFalse (writeAt "vlabelw").TargetUnknown "bar's instance is the State setup builds"

          testCase "props come from what the project renders"
          <| fun () ->
              let write = writeAt "startWrite"
              Expect.equal write.Targets [ nodeAt "vrender" ] "props.Start is the signal mountIt renders with"
              Expect.isFalse write.TargetUnknown "viewApp is private, and mountIt renders it"

          testCase "a placed hook reads nothing reactively"
          <| fun () ->
              Expect.isEmpty (readersOf "vhooked") "mounted runs once, untracked"
              Expect.isFalse (infoOf (nodeAt "vhooked")).UnknownReaders "the hook's body is walked, not opaque"

          testCase "a binding hint is modelled, not + unknown"
          <| fun () ->
              let count = bindingText "bText"
              Expect.stringStarts count "reads Count · woken by bump" "s.Count, written in bump"
              Expect.isFalse (count.Contains "unknown") $"\"{count}\""
              Expect.equal (bindingText "bSvgOwn") "reads Radius · nothing writes it" "circle.r"
              Expect.equal (bindingText "bSvgInherited") "reads Paint · nothing writes it" "circle.fill"

          testCase "the fixture's releases classify as the committed tables say"
          <| fun () ->
              let _, check = Fixture.view09CheckResults file
              let repoRoot = Path.GetFullPath(Path.Combine(Fixture.view09Dir, "..", "..", ".."))

              for name in [ "Ranvier.View"; "Ranvier.View.Dom" ] do
                  let asm = check.ProjectContext.GetReferencedAssemblies() |> List.find (fun a -> a.SimpleName = name)

                  let committed =
                      File.ReadAllLines(Path.Combine(repoRoot, "results", "reactive", "view-members", $"{name}-0.9.0.txt"))
                      |> List.ofArray

                  Expect.equal (ViewMembers.lines asm) committed $"{name} 0.9.0"

          testCase "the lists before 0.8.0 classify none of these calls"
          <| fun () ->
              // The checked lists as they were: Ranvier.View and Ranvier.View.Dom 0.2.0 to 0.7.0, and the host's View releases.
              let before = [ "0.2.0"; "0.3.0"; "0.4.0"; "0.5.0"; "0.6.0"; "0.7.0" ]

              let old =
                  ViewModel.checkedVersions
                  |> Map.add "Ranvier.View" before
                  |> Map.add "Ranvier.View.Dom" before

              let gate pairs = ViewModel.allCheckedWith old before pairs

              for marker, name in [ "bText", "Yield"; "bClick", "onClick"; "bSvgOwn", "r"; "bSvgInherited", "fill" ] do
                  let m, args, result = lambdaCall marker name
                  Expect.isNone (ViewModel.classifyWith gate m args result) $"@{marker} under the old lists"
                  Expect.isSome (ViewModel.classify m args result) $"@{marker} under the current lists" ]
