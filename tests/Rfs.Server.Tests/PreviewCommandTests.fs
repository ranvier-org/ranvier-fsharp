module Rfs.Server.Tests.PreviewCommandTests

open System
open System.IO
open System.Text.Json.Nodes
open System.Threading.Tasks
open Expecto
open Newtonsoft.Json.Linq
open Rfs.Lsp
open Rfs.Server
open Rfs.Server.Features
open Rfs.Server.Tests.PublishTests

let private dir = PreviewFindTests.dir
let private fsproj = PreviewFindTests.fsproj
let private shapes = Path.Combine(dir, "Shapes.fs")
let private props = Path.Combine(dir, "Props.fs")

let private goldenDir =
    Path.Combine(PreviewFindTests.repoRoot, "tests", "Rfs.Server.Tests", "preview-golden")

let private golden (name: string) =
    File.ReadAllText(Path.Combine(goldenDir, name)).Replace("\r\n", "\n")

let private startPreview () : Task<Session> =
    task {
        // The fixture needs its restore before the server loads it.
        PreviewFindTests.ensureRestored ()
        return! startSessionWith dir [ fsproj ] true ignore |> within
    }

let private execute (lsp: LspClient) (command: string) (arguments: JsonNode) : Task<JsonNode> =
    task {
        let parameters = JsonObject()
        parameters["command"] <- JsonValue.Create command

        if not (isNull arguments) then
            parameters["arguments"] <- arguments

        let! result, _ = lsp.Request("workspace/executeCommand", parameters) |> within
        return result
    }

let private request (path: string) (scope: string) : JsonNode =
    let request = JsonObject()
    request["uri"] <- JsonValue.Create(Paths.toUri path)
    request["scope"] <- JsonValue.Create scope
    request :> JsonNode

/// The argument as VS Code passes it: one array holding the request object.
let private listArgs (path: string) (scope: string) : JsonNode =
    JsonArray([| request path scope |])

let private generateArgsWith (path: string) (key: string) (stylesheets: string list) : JsonNode =
    let request = JsonObject()
    request["uri"] <- JsonValue.Create(Paths.toUri path)
    request["key"] <- JsonValue.Create key
    request["stylesheets"] <- JsonArray([| for s in stylesheets -> JsonValue.Create s :> JsonNode |])
    JsonArray([| request :> JsonNode |])

let private generateArgs (path: string) (key: string) = generateArgsWith path key []

/// The node at the member names `path` below `n`; null when one is missing.
let private below (path: string list) (n: JsonNode) : JsonNode =
    let step (node: JsonNode) (key: string) : JsonNode =
        match node with
        | null -> null
        | :? JsonArray as a -> a[int key]
        | _ -> node[key]

    path |> List.fold step n

let private str (path: string list) (n: JsonNode) : string = (below path n).GetValue<string>()

let private componentsOf (answer: JsonNode) : Map<string, JsonNode> =
    [ for c in answer["components"].AsArray() -> c["key"].GetValue<string>(), c ] |> Map.ofList

[<Tests>]
let tests =
    testSequenced
    <| testList
        "Preview commands"
        [ testTask "ranvier.preview.list answers the components and the project with the analysis off" {
              let! s = startPreview ()
              use _ = disposing s
              Expect.isNone s.Server.Reactive "the analysis is off"
              let! (answer: JsonNode) = execute s.Lsp "ranvier.preview.list" (listArgs shapes "file")
              Expect.isNotNull answer "answered, not null"
              Expect.equal (answer["protocol"].GetValue<int>()) 1 "protocol"
              Expect.equal (str [ "project"; "name" ] answer) "PreviewView" "project name"
              Expect.equal (str [ "project"; "ranvierView" ] answer) "Ranvier.View/0.9.0" "Ranvier.View"

              let found = componentsOf answer

              Expect.equal
                  (found |> Map.keys |> List.ofSeq)
                  [ "PreviewView.Shapes.Board"
                    "PreviewView.Shapes.Panel"
                    "PreviewView.Shapes.card"
                    "PreviewView.Shapes.counter"
                    "PreviewView.Shapes.listView"
                    "PreviewView.Shapes.secret" ]
                  "Shapes.fs components"

              let counter = found["PreviewView.Shapes.counter"]
              Expect.equal (counter["label"].GetValue<string>()) "counter" "label"
              Expect.equal (counter["shape"].GetValue<string>()) "value" "shape"
              Expect.isNull (counter["propsType"]) "unit props"
              Expect.isTrue (counter["generatable"].GetValue<bool>()) "counter is generatable"
              Expect.equal (counter["missing"].AsArray().Count) 0 "nothing missing"
              Expect.isNull (counter["reason"]) "no reason"

              Expect.equal
                  (Path.GetFullPath(str [ "at"; "file" ] counter).ToLowerInvariant())
                  (shapes.ToLowerInvariant())
                  "at.file"

              let card = found["PreviewView.Shapes.card"]
              Expect.equal (card["propsType"].GetValue<string>()) "PreviewView.Shapes.CardProps" "the props type as the generated file writes it"

              let generic = found["PreviewView.Shapes.listView"]
              Expect.isFalse (generic["generatable"].GetValue<bool>()) "a generic component"
              Expect.equal (generic["reason"].GetValue<string>()) "generic" "its reason"
              Expect.equal (str [ "missing"; "0"; "reason" ] generic) "generic" "its first missing entry"
          }

          test "the request is the first argument, or the first object of an array there" {
              let o = JObject(JProperty("uri", "file:///a/B.fs"), JProperty("scope", "project"))
              let plain = Preview.listRequest (Some [| o :> JToken |])
              let wrapped = Preview.listRequest (Some [| JArray(o.DeepClone()) :> JToken |])
              Expect.equal plain.uri "file:///a/B.fs" "uri"
              Expect.equal plain.scope "project" "scope"
              Expect.equal wrapped plain "an array's first object is the same request"
              Expect.equal (Preview.listRequest None).scope "file" "the default scope"
              Expect.isNull (Preview.listRequest None).uri "no uri"
              let sheets = JObject(JProperty("uri", "u"), JProperty("key", "k"), JProperty("stylesheets", JArray("a.css", "X.y", 3)))
              Expect.equal (Preview.generateRequest (Some [| sheets :> JToken |])).stylesheets [| "a.css"; "X.y" |] "strings only"
          }

          testTask "scope project lists every file in compile order" {
              let! s = startPreview ()
              use _ = disposing s
              let! (answer: JsonNode) = execute s.Lsp "ranvier.preview.list" (listArgs shapes "project")

              let files =
                  [ for c in answer["components"].AsArray() -> Path.GetFileName(str [ "at"; "file" ] c) ]

              Expect.equal (List.distinct files) [ "Shapes.fs"; "Keys.fs"; "Props.fs" ] "compile order"
              Expect.contains (componentsOf answer |> Map.keys) "PreviewView.Props.kinds" "Props.fs is in"
          }

          testTask "ranvier.preview.generate answers the golden text and its hash" {
              let! s = startPreview ()
              use _ = disposing s
              let! (answer: JsonNode) = execute s.Lsp "ranvier.preview.generate" (generateArgs shapes "PreviewView.Shapes.counter")
              Expect.isNotNull answer "answered, not null"
              let text = answer["text"].GetValue<string>()
              Expect.equal (text.Replace("\r\n", "\n")) (golden "PreviewView.Shapes.counter.fs") "the golden text"
              Expect.equal (answer["hash"].GetValue<string>()) (PreviewGenerate.hash text) "its hash"
              Expect.equal (answer["key"].GetValue<string>()) "PreviewView.Shapes.counter" "key"
              Expect.equal (answer["protocol"].GetValue<int>()) 1 "protocol"
              Expect.isNull (answer["reason"]) "no reason"
              Expect.equal (answer["stylesheets"].AsArray().Count) 0 "no stylesheets"
          }

          testTask "stylesheets resolve as symbols, and a css file is passed through" {
              let! s = startPreview ()
              use _ = disposing s

              let! (answer: JsonNode) =
                  execute
                      s.Lsp
                      "ranvier.preview.generate"
                      (generateArgsWith
                          shapes
                          "PreviewView.Shapes.counter"
                          [ "PreviewView.Props.sheet"
                            "PreviewView.Props.theme"
                            "/workspace/styles/app.css"
                            "PreviewView.Props.quiet"
                            "No.Such.sheet"
                            "PreviewView.Props.notCss" ])

              let text = answer["text"].GetValue<string>()

              Expect.equal
                  (text.Replace("\r\n", "\n"))
                  (golden "PreviewView.Shapes.counter.stylesheets.fs")
                  "the golden text"

              let skipped =
                  [ for e in answer["stylesheets"].AsArray() -> e["name"].GetValue<string>(), e["reason"].GetValue<string>() ]

              Expect.equal
                  skipped
                  [ "No.Such.sheet", "not found"
                    "PreviewView.Props.notCss", "not a string or a function of unit to string" ]
                  "what was left out, and why; the css file is not among them"
          }

          testTask "a component that cannot be generated answers its reason" {
              let! s = startPreview ()
              use _ = disposing s
              let! (answer: JsonNode) = execute s.Lsp "ranvier.preview.generate" (generateArgs props "PreviewView.Props.opaque")
              Expect.isNotNull answer "answered, not null"
              Expect.isNull (answer["text"]) "no text"
              Expect.isNull (answer["hash"]) "no hash"
              Expect.equal (answer["reason"].GetValue<string>()) "generic" "the reason"
          }

          testTask "an unknown key answers no such component" {
              let! s = startPreview ()
              use _ = disposing s
              let! (answer: JsonNode) = execute s.Lsp "ranvier.preview.generate" (generateArgs shapes "PreviewView.Shapes.nothing")
              Expect.isNotNull answer "answered, not null"
              Expect.equal (answer["reason"].GetValue<string>()) "no such component" "reason"
              Expect.isNull (answer["text"]) "no text"
              Expect.equal (answer["key"].GetValue<string>()) "PreviewView.Shapes.nothing" "key"
          }

          testTask "a stylesheet name with several declarations is ambiguous and left out" {
              let! s = startPreview ()
              use _ = disposing s

              let! (answer: JsonNode) =
                  execute
                      s.Lsp
                      "ranvier.preview.generate"
                      (generateArgsWith shapes "PreviewView.Shapes.counter" [ "PreviewView.Props.sheet"; "PreviewView.Sheets.Twice.Css" ])

              let text = answer["text"].GetValue<string>()
              Expect.stringContains text "PreviewView.Props.sheet" "the unambiguous one is used"
              Expect.isFalse (text.Contains "Twice") ("the ambiguous one is not in the text: " + text)

              let skipped = [ for e in answer["stylesheets"].AsArray() -> e["name"].GetValue<string>(), e["reason"].GetValue<string>() ]
              Expect.equal skipped [ "PreviewView.Sheets.Twice.Css", "ambiguous: 2 declarations" ] "reported"
          }

          testTask "a name ending in .Css is an F# name, and an absolute .css path is a file" {
              let! s = startPreview ()
              use _ = disposing s
              let file = Path.Combine(Path.GetTempPath(), "x.css")

              let! (answer: JsonNode) =
                  execute
                      s.Lsp
                      "ranvier.preview.generate"
                      (generateArgsWith shapes "PreviewView.Shapes.counter" [ "PreviewView.Sheets.Themed.Css"; file ])

              let text = answer["text"].GetValue<string>()
              Expect.stringContains text "fun () -> PreviewView.Sheets.Themed.Css)" "the name resolved as a symbol"
              Expect.stringContains text "System.IO.File.ReadAllText" "the path is a file"
              Expect.equal (answer["stylesheets"].AsArray().Count) 0 "none left out"
              Expect.isFalse (PreviewGenerate.isCssFile "Theme.Css") "a relative name"
              Expect.isFalse (PreviewGenerate.isCssFile "Styles.css") "a bare name"
              Expect.isTrue (PreviewGenerate.isCssFile file) "an absolute path"
              Expect.isFalse (PreviewGenerate.isCssFile (Path.Combine(Path.GetTempPath(), "x.txt"))) "not .css"
          }

          testTask "a file that cannot be read makes a missing name unreadable, not not found" {
              let sym = (PreviewGenerateTests.symbolIn "Props.fs" "sheet")

              let read (file: string) : Task<(string * FSharp.Compiler.Symbols.FSharpMemberOrFunctionOrValue) list> =
                  if file = "bad.fs" then failwith "gone" else Task.FromResult [ "X.sheet", sym ]

              let! (resolved: Preview.Resolved) = Preview.resolveFrom [| "a.fs"; "bad.fs" |] read (Set.ofList [ "X.sheet"; "X.other" ])
              Expect.equal resolved.Unread [ "bad.fs" ] "the file is listed"
              let entries, reasons = Preview.stylesheetEntries [ "X.sheet"; "X.other"; "/a.css" ] resolved
              Expect.isSome (snd (List.head entries)) "found one is used"
              Expect.equal (Map.toList reasons) [ "X.other", "could not be read" ] "only the missing name"
          }

          testTask "a file no project holds answers null" {
              let! s = startPreview ()
              use _ = disposing s
              let nowhere = Path.Combine(dir, "Nowhere.fs")
              let! (list: JsonNode) = execute s.Lsp "ranvier.preview.list" (listArgs nowhere "file")
              Expect.isNull list "list"
              let! (generate: JsonNode) = execute s.Lsp "ranvier.preview.generate" (generateArgs nowhere "x")
              Expect.isNull generate "generate"
              let! (bare: JsonNode) = execute s.Lsp "ranvier.preview.list" null
              Expect.isNull bare "no argument"
          }

          testTask "a standalone script lists no components, and a project's file still does" {
              let! s = startPreview ()
              use _ = disposing s
              // The script references the fixture's own Ranvier, Ranvier.Dom and Ranvier.View assemblies
              let spec, _ = PreviewFindTests.loaded.Force()

              let reference (name: string) =
                  spec.OtherOptions
                  |> List.pick (fun o ->
                      if
                          o.StartsWith "-r:"
                          && String.Equals(Path.GetFileName(o.Substring 3), name, StringComparison.OrdinalIgnoreCase)
                      then
                          Some(o.Substring 3)
                      else
                          None)

              let folder = Directory.CreateTempSubdirectory("rfs-preview-script-")

              try
                  let script = Path.Combine(folder.FullName, "Hello.fsx")

                  let references =
                      [ for name in [ "Ranvier.dll"; "Ranvier.Dom.dll"; "Ranvier.View.dll" ] -> $"#r @\"{reference name}\"" ]

                  let source =
                      String.concat
                          "\n"
                          (references
                           @ [ "open Ranvier.View"
                               "open Ranvier.View.Dsl"
                               "type HelloProps = { Label: string }"
                               "let hello: Component<HelloProps> ="
                               "    Component.template (fun _ (props: HelloProps) -> props) (span (span.id \"label\") { fun (p: HelloProps) -> p.Label })"
                               "" ])

                  File.WriteAllText(script, source)
                  // ranvierautocomplete makes an open standalone script a project of its own
                  do! s.Lsp.DidOpen(script, source)
                  let! (answer: JsonNode) = execute s.Lsp "ranvier.preview.list" (listArgs script "file")
                  Expect.isNotNull answer "the script is its own project"
                  Expect.equal (Path.GetFileName(str [ "project"; "path" ] answer)) "Hello.fsx" "the script's project"
                  Expect.equal (componentsOf answer |> Map.keys |> List.ofSeq) [] "a script's components are not listed"
                  let! (whole: JsonNode) = execute s.Lsp "ranvier.preview.list" (listArgs script "project")
                  Expect.equal (componentsOf whole |> Map.keys |> List.ofSeq) [] "nor in scope project"
                  let! (project: JsonNode) = execute s.Lsp "ranvier.preview.list" (listArgs shapes "file")
                  Expect.contains (componentsOf project |> Map.keys) "PreviewView.Shapes.counter" "a project file's component still lists"
              finally
                  folder.Delete(true)
          } ]
