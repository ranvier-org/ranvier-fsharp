module Rfs.Server.Tests.PreviewGenerateTests

open System
open System.IO
open Expecto
open FSharp.Compiler.Diagnostics
open FSharp.Compiler.Symbols
open Rfs.Checker
open Rfs.Server.Features

let private goldenDir =
    Path.Combine(PreviewFindTests.repoRoot, "tests", "Rfs.Server.Tests", "preview-golden")

let private updating =
    Environment.GetEnvironmentVariable "RANVIER_UPDATE_GOLDEN" = "1"

let private normalise (text: string) = text.Replace("\r\n", "\n")

/// Every component of the fixture's files, in compile order.
let private components () =
    [ "Shapes.fs"; "Keys.fs"; "Props.fs" ] |> List.collect PreviewFindTests.componentsIn

let private componentOf (key: string) =
    components () |> List.find (fun f -> f.Key = key)

/// The module-level value or function the fixture's file declares under that name.
let internal symbolIn (file: string) (name: string) : FSharpMemberOrFunctionOrValue =
    let _, results = PreviewFindTests.loaded.Force()
    let key = results.Keys |> Seq.find (fun k -> Path.GetFileName k = file)

    let rec walk (d: FSharpImplementationFileDeclaration) =
        match d with
        | FSharpImplementationFileDeclaration.Entity(_, subs) -> List.collect walk subs
        | FSharpImplementationFileDeclaration.MemberOrFunctionOrValue(v, _, _) when v.DisplayName = name -> [ v ]
        | _ -> []

    results[key].CheckResultsNotKept.ImplementationFile.Value.Declarations
    |> List.collect walk
    |> List.exactlyOne

let private props (name: string) = symbolIn "Props.fs" name

/// The stylesheet setting the golden file of counter's stylesheets is made with: two resolved names, a file, a private
/// function, a name that resolves to nothing and one of the wrong type.
let private stylesheets () =
    [ "PreviewView.Props.sheet", Some(props "sheet")
      "PreviewView.Props.theme", Some(props "theme")
      "/workspace/styles/app.css", None
      "PreviewView.Props.quiet", Some(props "quiet")
      "No.Such.sheet", None
      "PreviewView.Props.notCss", Some(props "notCss") ]

let private render (generated: PreviewGenerate.Generated) =
    match generated with
    | PreviewGenerate.Text text -> text
    | PreviewGenerate.Unbuildable missing ->
        missing
        |> Array.map (fun m -> $"%s{m.path}\t%s{m.typeName}\t%s{m.reason}\n")
        |> String.concat ""

let private goldenName (name: string) (generated: PreviewGenerate.Generated) =
    match generated with
    | PreviewGenerate.Text _ -> name + ".fs"
    | PreviewGenerate.Unbuildable _ -> name + ".missing"

/// The fixture's components, by key, as B1's tests list them, and counter again with the stylesheet setting.
let private keys =
    [ "PreviewView.Shapes.counter"
      "PreviewView.Shapes.card"
      "PreviewView.Shapes.Board"
      "PreviewView.Shapes.Panel"
      "PreviewView.Shapes.secret"
      "PreviewView.Shapes.listView"
      "PreviewView.Keys.CounterModule.shared"
      "PreviewView.Keys.Outer.Inner.deep"
      "PreviewView.Keys.Renamed"
      "PreviewView.Keys.make"
      "PreviewView.Props.kinds"
      "PreviewView.Props.opaque"
      "PreviewView.Props.hidden"
      "PreviewView.Props.pressable"
      "PreviewView.Props.titled"
      "PreviewView.Props.pair"
      "PreviewView.Props.labelled"
      "PreviewView.Props.Meter" ]

let private withStylesheets = "PreviewView.Shapes.counter.stylesheets"

/// Each golden case: the golden file's name and what generate gives.
let private cases =
    lazy
        [ for key in keys do
              let generated = PreviewGenerate.generate (componentOf key) []
              yield key, goldenName key generated, generated
          let generated =
              PreviewGenerate.generate (componentOf "PreviewView.Shapes.counter") (stylesheets ())

          yield withStylesheets, goldenName withStylesheets generated, generated ]

let private matchesGolden (name: string) (actual: string) =
    let path = Path.Combine(goldenDir, name)

    if updating then
        Directory.CreateDirectory goldenDir |> ignore
        File.WriteAllText(path, normalise actual)
    else
        Expect.isTrue (File.Exists path) $"%s{name} has no golden file; run with RANVIER_UPDATE_GOLDEN=1"
        Expect.equal (normalise actual) (normalise (File.ReadAllText path)) name

/// Every generated text as a file after the fixture's own sources, in one graph of the fixture. Program.fs stays last,
/// since its entry point must be the last declaration of an exe. Counter's stylesheet variant gets its own module name so
/// it can sit beside the plain one.
let private typeChecked =
    lazy
        (let spec, _ = PreviewFindTests.loaded.Force()
         let folder = Directory.CreateTempSubdirectory "rfs-preview-generate-"

         let generated =
             [ for _, name, g in cases.Force() do
                   match g with
                   | PreviewGenerate.Text text ->
                       let text =
                           if name = "PreviewView.Shapes.counter.stylesheets.fs" then
                               text.Replace(
                                   "module RanvierPreview.PreviewView_Shapes_counter\n",
                                   "module RanvierPreview.PreviewView_Shapes_counter_stylesheets\n"
                               )
                           else
                               text

                       let path = Path.Combine(folder.FullName, name)
                       File.WriteAllText(path, text)
                       yield path
                   | PreviewGenerate.Unbuildable _ -> () ]

         let program, sources =
             spec.SourceFiles |> List.partition (fun f -> Path.GetFileName f = "Program.fs")

         let spec =
             { spec with
                 SourceFiles = sources @ generated @ program }

         try
             use host = GraphHost.Start "preview-generate-typecheck"
             let graph = (ProjectGraph.Create(host, spec)).GetAwaiter().GetResult()
             let diagnostics = graph.AllDiagnostics().GetAwaiter().GetResult()
             generated, diagnostics
         finally
             try
                 folder.Delete true
             with _ ->
                 ())

let private describe (d: FSharpDiagnostic) =
    $"%s{Path.GetFileName d.FileName}(%d{d.StartLine},%d{d.StartColumn}): FS%04d{d.ErrorNumber} %s{d.Message}"

[<Tests>]
let tests =
    testList
        "Preview generate"
        [ testList
              "golden"
              [ for key in keys @ [ withStylesheets ] ->
                    test key {
                        let _, name, generated = cases.Force() |> List.find (fun (k, _, _) -> k = key)
                        matchesGolden name (render generated)
                    } ]

          test "the fixture's components are the golden cases" {
              let found = components () |> List.map _.Key |> List.sort
              Expect.equal found (List.sort keys) "components"
          }

          test "every golden file belongs to a case" {
              let expected = cases.Force() |> List.map (fun (_, name, _) -> name) |> Set.ofList

              let present =
                  Directory.GetFiles goldenDir |> Array.map Path.GetFileName |> Set.ofArray

              Expect.equal present expected "golden files"
          }

          test "every generated text type-checks after the fixture's sources" {
              let generated, diagnostics = typeChecked.Force()
              Expect.isGreaterThan generated.Length 10 "texts checked"

              let errors =
                  [ for KeyValue(_, ds) in diagnostics do
                        for d in ds do
                            if d.Severity = FSharpDiagnosticSeverity.Error then
                                yield describe d ]

              let warnings =
                  [ for path in generated do
                        for d in diagnostics[path] do
                            if d.Severity = FSharpDiagnosticSeverity.Warning then
                                yield describe d ]

              Expect.equal errors [] "no errors in the fixture with the generated texts"
              Expect.equal warnings [] "no warnings in the generated texts"
          }

          test "an interface, a class and a generic parameter are unbuildable, by path" {
              match PreviewGenerate.generate (componentOf "PreviewView.Props.opaque") [] with
              | PreviewGenerate.Text text -> failtest $"opaque generated text:\n%s{text}"
              | PreviewGenerate.Unbuildable missing ->
                  let rows = missing |> Array.map (fun m -> m.path, m.typeName, m.reason) |> List.ofArray

                  Expect.equal
                      rows
                      [ "", "PreviewView.Props.opaque", "generic"
                        "engine", "PreviewView.Props.IEngine", "an interface"
                        "clock", "PreviewView.Props.Clock", "a class"
                        "item", "'T", "a generic parameter" ]
                      "the root, then each unbuildable field; size is buildable"
          }

          test "a generic component whose props start empty is unbuildable at its root" {
              match PreviewGenerate.generate (componentOf "PreviewView.Shapes.listView") [] with
              | PreviewGenerate.Text text -> failtest $"listView generated text:\n%s{text}"
              | PreviewGenerate.Unbuildable missing ->
                  Expect.equal
                      (missing |> Array.map (fun m -> m.path, m.reason) |> List.ofArray)
                      [ "", "generic" ]
                      "listView"
          }

          test "an Editable is made over a knob signal created outside its seed" {
              // R46: the seed runs in a pure memo, where p.Signal would create nodes and throw.
              match PreviewGenerate.generate (componentOf "PreviewView.Props.kinds") [] with
              | PreviewGenerate.Unbuildable missing -> failtestf "kinds unbuildable: %A" missing
              | PreviewGenerate.Text text ->
                  Expect.stringContains
                      text
                      "Draft = (let seed = p.Signal(\"draft\", Knob.string, \"\") in Ranvier.Api.createEditable (fun _ -> seed.Value))"
                      "the signal is bound before createEditable"

                  Expect.isFalse (text.Contains "createEditable (fun _ -> (p.Signal") "no signal inside the seed"
                  Expect.isFalse (text.Contains "createEditable (fun _ -> p.Signal") "no signal inside the seed"
          }

          test "an unknown shape is unbuildable at the root, not an exception" {
              let found = { componentOf "PreviewView.Shapes.counter" with Shape = "mystery" }

              match PreviewGenerate.generate found [] with
              | PreviewGenerate.Text text -> failtest $"generated text for an unknown shape:
%s{text}"
              | PreviewGenerate.Unbuildable missing ->
                  Expect.equal
                      (missing |> Array.map (fun m -> m.path, m.typeName, m.reason) |> List.ofArray)
                      [ "", "PreviewView.Shapes.counter", "an unknown component shape: mystery" ]
                      "the root names the shape"
          }

          test "stylesheets that don't resolve or aren't CSS text are skipped, and left out of the text" {
              let skipped = PreviewGenerate.skipped (stylesheets ())

              Expect.equal
                  (skipped |> Array.map (fun s -> s.name, s.reason) |> List.ofArray)
                  [ "No.Such.sheet", "not found"
                    "PreviewView.Props.notCss", "not a string or a function of unit to string" ]
                  "skipped"

              match PreviewGenerate.generate (componentOf "PreviewView.Shapes.counter") (stylesheets ()) with
              | PreviewGenerate.Unbuildable missing -> failtestf "counter unbuildable: %A" missing
              | PreviewGenerate.Text text ->
                  let calls =
                      text.Split('\n')
                      |> Array.filter (fun l -> l.TrimStart().StartsWith "p.Stylesheet(\"")
                      |> Array.map (fun l -> l.TrimStart().Split('"')[1])
                      |> List.ofArray

                  Expect.equal
                      calls
                      [ "PreviewView.Props.sheet"
                        "PreviewView.Props.theme"
                        "/workspace/styles/app.css"
                        "PreviewView.Props.quiet" ]
                      "the used stylesheets, in the setting's order"
          }

          test "a stylesheet file is read from its path and never resolved" {
              Expect.isEmpty (PreviewGenerate.skipped [ "/workspace/styles/app.css", None ]) "a .css entry is not skipped"
          }

          test "the hash is the first 16 hex of the SHA-256 of the text" {
              // SHA-256("abc") = ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad (FIPS 180-2's example).
              Expect.equal (PreviewGenerate.hash "abc") "ba7816bf8f01cfea" "abc"
          } ]
