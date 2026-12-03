module UntracedConsumer

open System
open System.IO
open System.IO.Pipelines
open System.Reflection
open System.Text.Json.Nodes
open System.Threading.Tasks
open FSharp.Compiler.Text
open Rfs.Lsp
open Rfs.Projects
open Rfs.Checker
open Rfs.Server

let assertTrue cond msg =
    if not cond then failwithf "UntracedConsumer assertion failed: %s" msg

[<EntryPoint>]
let main argv =
    let sampleProj = Path.GetFullPath argv[0]
    let sampleFile = Path.Combine(Path.GetDirectoryName sampleProj, "Lib.fs")

    // 0. Verify bundled MSBuild .targets excluded copy-local Microsoft.NET.StringTools.dll
    let stringToolsCopyLocal = Path.Combine(AppContext.BaseDirectory, "Microsoft.NET.StringTools.dll")
    assertTrue (not (File.Exists stringToolsCopyLocal)) $"Microsoft.NET.StringTools.dll should not be copy-local at {stringToolsCopyLocal}"

    // 1. Verify untraced build marker
    assertTrue (not ProjectGraph.Traced) "Expected ProjectGraph.Traced = false in untraced Ranvier.FSharp.Checker"
    let hasTraceMeta (asm: Assembly) =
        asm.GetCustomAttributes<AssemblyMetadataAttribute>()
        |> Seq.exists (fun a -> a.Key = "RanvierTrace" && a.Value = "true")
    assertTrue (not (hasTraceMeta typeof<ProjectGraph>.Assembly)) "Rfs.Checker.dll must not have RanvierTrace metadata"
    assertTrue (not (hasTraceMeta typeof<RanvierServer>.Assembly)) "Rfs.Server.dll must not have RanvierTrace metadata"

    // 2. Verify Rfs.Lsp + bundled FSharp.Compiler.Service
    let edited =
        Document.apply "hello world" { Range = { Start = { Line = 0; Character = 6 }; End = { Line = 0; Character = 11 } }; Text = "fsharp" }
    assertTrue (edited = "hello fsharp") $"Document.apply unexpected: {edited}"
    assertTrue (Range.range0.FileName <> null) "Bundled FSharp.Compiler.Service Range.range0 accessible"

    // 3. Verify Rfs.Projects (Glob + MSBuildLocator ProjectSpec.load) + Rfs.Checker (GraphHost + ProjectGraph)
    assertTrue (Glob.splitPatterns "a.fs;b.fs" = [ "a.fs"; "b.fs" ]) "Glob.splitPatterns check"
    let t =
        task {
            let! spec = ProjectSpec.load sampleProj
            assertTrue (spec.SourceFiles |> List.exists (fun f -> f.EndsWith("Lib.fs", StringComparison.OrdinalIgnoreCase))) "ProjectSpec.load found Lib.fs"

            do!
                task {
                    use host = GraphHost.Start "consumer-checker"
                    use! graph = ProjectGraph.Create(host, spec)
                    let! struct (_, diags) = graph.SettledDiagnostics sampleFile
                    assertTrue (diags.Length = 0) $"Expected 0 diagnostics on clean SampleFixture, got {diags.Length}"
                }

            // 4. Verify Rfs.Server in-process LSP session (initialize + workspaceLoad + didOpen + hover + rfs/why untraced)
            let c2s = Pipe()
            let s2c = Pipe()
            let serverTask =
                Task.Run<int>(fun () ->
                    Server.run (c2s.Reader.AsStream()) (s2c.Writer.AsStream()))

            use client = LspClient.Connect(s2c.Reader.AsStream(), c2s.Writer.AsStream())
            let rootUri = Uri(Path.GetDirectoryName sampleProj).AbsoluteUri
            let fileUri = Uri(sampleFile).AbsoluteUri
            let! _ = client.Initialize(rootUri, JsonObject())

            let loadParams =
                JsonNode.Parse(sprintf """{"TextDocuments":[{"Uri":"%s"}]}""" (fileUri.Replace("Lib.fs", "SampleFixture.fsproj")))
            let! _, _ = client.Request("fsharp/workspaceLoad", loadParams, TimeSpan.FromSeconds 30.)

            let text = File.ReadAllText sampleFile
            do! client.DidOpen(sampleFile, text)

            let hoverParams =
                JsonNode.Parse(sprintf """{"textDocument":{"uri":"%s"},"position":{"line":4,"character":5}}""" fileUri)
            let! hoverNode, _ = client.Request("textDocument/hover", hoverParams, TimeSpan.FromSeconds 30.)
            let hoverJson = if isNull hoverNode then "" else hoverNode.ToJsonString()
            assertTrue (hoverJson.Contains("addNumbers")) $"Expected hover to mention addNumbers, got: {hoverJson}"

            do! client.Shutdown()
            c2s.Writer.Complete()
            let! exitCode = serverTask
            assertTrue (exitCode = 0) $"Expected Server.run exitCode 0, got {exitCode}"
        }
    t.GetAwaiter().GetResult()
    Console.WriteLine("OK: UntracedConsumer passed all checks.")
    0
