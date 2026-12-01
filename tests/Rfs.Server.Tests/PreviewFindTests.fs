module Rfs.Server.Tests.PreviewFindTests

open System
open System.Diagnostics
open System.IO
open Expecto
open Rfs.Checker
open Rfs.Projects
open Rfs.Server.Features

let private repoRoot =
    let rec up (dir: DirectoryInfo) =
        if File.Exists(Path.Combine(dir.FullName, "RanvierFSharp.slnx")) then dir.FullName
        elif isNull dir.Parent then failwith "RanvierFSharp.slnx not found above the test binaries"
        else up dir.Parent

    up (DirectoryInfo AppContext.BaseDirectory)

let private dir = Path.Combine(repoRoot, "tests", "fixtures", "PreviewView")
let private fsproj = Path.Combine(dir, "PreviewView.fsproj")

/// A fixture needs a restore (project.assets.json) to load: runs one when the file is missing or older than the project.
let private ensureRestored () =
    let assets = Path.Combine(dir, "obj", "project.assets.json")
    let stale () = File.GetLastWriteTimeUtc fsproj > File.GetLastWriteTimeUtc assets

    if not (File.Exists assets) || stale () then
        let psi = ProcessStartInfo("dotnet", $"restore \"{fsproj}\"")
        psi.UseShellExecute <- false
        psi.CreateNoWindow <- true
        psi.RedirectStandardOutput <- true
        psi.RedirectStandardError <- true
        use p = Process.Start psi
        let output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd()
        p.WaitForExit()

        if p.ExitCode <> 0 then
            failwithf "dotnet restore of the fixture %s failed (%d):\n%s" fsproj p.ExitCode output

        if File.Exists assets && stale () then
            File.SetLastWriteTimeUtc(assets, DateTime.UtcNow)

let private loaded =
    lazy
        (ensureRestored ()
         let spec = (ProjectSpec.loadFor fsproj "net10.0").GetAwaiter().GetResult() |> ProjectSpec.sequential
         // The graph and host stay alive for the whole run.
         let host = GraphHost.Start "preview-find-fixture"
         let graph = (ProjectGraph.Create(host, spec)).GetAwaiter().GetResult()
         let results = graph.AllFileResults().GetAwaiter().GetResult()
         spec, results)

let private componentsIn (file: string) =
    let _, results = loaded.Force()
    let key = results.Keys |> Seq.find (fun k -> Path.GetFileName k = file)
    PreviewFind.find results[key].CheckResultsNotKept

let private shapes () = componentsIn "Shapes.fs"

[<Tests>]
let tests =
    testList
        "Preview find"
        [ test "finds exactly the previewable components of Shapes.fs" {
              let keys = shapes () |> List.map _.Key |> List.sort

              Expect.equal
                  keys
                  [ "PreviewView.Shapes.Board"
                    "PreviewView.Shapes.Panel"
                    "PreviewView.Shapes.card"
                    "PreviewView.Shapes.counter"
                    "PreviewView.Shapes.listView"
                    "PreviewView.Shapes.secret" ]
                  "Sugar, define and the plain int are absent"
          }

          test "each component has its shape, props and arguments" {
              let found = shapes () |> List.map (fun f -> f.Key, f) |> Map.ofList
              let at (key: string) = found["PreviewView.Shapes." + key]

              Expect.equal (at "counter").Shape "value" "counter"
              Expect.equal (at "card").Shape "function" "card"
              Expect.equal (at "Board").Shape "members" "Board"
              Expect.equal (at "Panel").Shape "class" "Panel"
              Expect.equal (at "secret").Shape "value" "secret"
              Expect.isNone (at "counter").Props "unit props are None"

              Expect.equal
                  ((at "card").Args |> List.map (fun (n, t) -> n, t.TypeDefinition.DisplayName))
                  [ "title", "string" ]
                  "card's arguments"

              Expect.equal ((at "card").Props |> Option.map _.TypeDefinition.DisplayName) (Some "CardProps") "card's props"
              Expect.equal ((at "Board").Props |> Option.map _.TypeDefinition.DisplayName) (Some "BoardProps") "Board's props"
              Expect.equal ((at "Panel").Props |> Option.map _.TypeDefinition.DisplayName) (Some "PanelProps") "Panel's props"
          }

          test "a private component is not accessible, a generic one says so" {
              let found = shapes () |> List.map (fun f -> f.Key, f) |> Map.ofList
              Expect.isFalse found["PreviewView.Shapes.secret"].Accessible "secret"
              Expect.isTrue found["PreviewView.Shapes.counter"].Accessible "counter"
              Expect.isTrue found["PreviewView.Shapes.Board"].Accessible "Board"
              Expect.equal found["PreviewView.Shapes.listView"].Reason (Some "generic") "listView"
              Expect.isNone found["PreviewView.Shapes.counter"].Reason "counter"
          }

          test "the range is the declaration's line in Shapes.fs" {
              let text = File.ReadAllLines(Path.Combine(dir, "Shapes.fs"))
              let lineOf (marker: string) = 1 + (text |> Array.findIndex (fun l -> l.EndsWith("// @" + marker)))
              let found = shapes () |> List.map (fun f -> f.Key, f) |> Map.ofList

              for marker in [ "counter"; "card"; "Board"; "Panel"; "secret"; "listView" ] do
                  Expect.equal found["PreviewView.Shapes." + marker].Range.StartLine (lineOf marker) marker
          }

          test "keys are the compiled names the hot-reload host reads" {
              // From the CLR: PreviewView.Keys+CounterModule, +Outer+Inner, and the property Renamed.
              let keys = componentsIn "Keys.fs" |> List.map _.Key |> List.sort

              Expect.equal
                  keys
                  [ "PreviewView.Keys.CounterModule.shared"
                    "PreviewView.Keys.Outer.Inner.deep"
                    "PreviewView.Keys.Renamed"
                    "PreviewView.Keys.make" ]
                  "Keys.fs"
          }

          test "a function of unit is a function with no arguments" {
              let make = componentsIn "Keys.fs" |> List.find (fun f -> f.Key = "PreviewView.Keys.make")
              Expect.equal make.Shape "function" "make ()"
              Expect.isEmpty make.Args "no named arguments"
              let original = componentsIn "Keys.fs" |> List.find (fun f -> f.Key = "PreviewView.Keys.Renamed")
              Expect.equal original.Shape "value" "a value"
          }

          test "projectOf reads the view packages from the references" {
              let spec, _ = loaded.Force()
              let project = PreviewFind.projectOf (ProjectSpec.toFcsOptions spec)
              Expect.equal project.ranvierView "Ranvier.View/0.7.0" "Ranvier.View"
              Expect.isNull project.hmr "no hot-reload host"
              Expect.isTrue project.cssBindings "Ranvier.Css.Bindings"
              Expect.equal project.name "PreviewView" "name"
              Expect.equal project.targetFramework "net10.0" "target framework"
              Expect.equal project.path fsproj "path"
          } ]
