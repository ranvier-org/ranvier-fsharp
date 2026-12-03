module TracedConsumer

open System
open System.IO
open System.IO.Pipelines
open System.Reflection
open System.Text.Json.Nodes
open System.Threading
open System.Threading.Tasks
open Rfs.Lsp
open Rfs.Checker
open Rfs.Server

let assertTrue cond msg =
    if not cond then failwithf "TracedConsumer assertion failed: %s" msg

[<EntryPoint>]
let main argv =
    let sampleProj = Path.GetFullPath argv[0]
    let sampleFile = Path.Combine(Path.GetDirectoryName sampleProj, "Lib.fs")

    assertTrue ProjectGraph.Traced "Expected ProjectGraph.Traced = true in Ranvier.FSharp.Checker.Traced"
    let hasTraceMeta (asm: Assembly) =
        asm.GetCustomAttributes<AssemblyMetadataAttribute>()
        |> Seq.exists (fun a -> a.Key = "RanvierTrace" && a.Value = "true")
    assertTrue (hasTraceMeta typeof<ProjectGraph>.Assembly) "Rfs.Checker.dll missing RanvierTrace=true metadata"
    assertTrue (hasTraceMeta typeof<RanvierServer>.Assembly) "Rfs.Server.dll missing RanvierTrace=true metadata"

    let t =
        task {
            let c2s = Pipe()
            let s2c = Pipe()
            let mutable serverInstance: RanvierServer option = None
            let serverTask =
                Task.Run<int>(fun () ->
                    Server.runWith (fun s -> serverInstance <- Some s) (c2s.Reader.AsStream()) (s2c.Writer.AsStream()))

            use client = LspClient.Connect(s2c.Reader.AsStream(), c2s.Writer.AsStream())
            let rootUri = Uri(Path.GetDirectoryName sampleProj).AbsoluteUri
            let fileUri = Uri(sampleFile).AbsoluteUri
            let projUri = Uri(sampleProj).AbsoluteUri
            let! _ = client.Initialize(rootUri, JsonObject())

            let loadParams = JsonNode.Parse(sprintf """{"TextDocuments":[{"Uri":"%s"}]}""" projUri)
            let! _, _ = client.Request("fsharp/workspaceLoad", loadParams, TimeSpan.FromSeconds 30.)

            let text = File.ReadAllText sampleFile
            do! client.DidOpen(sampleFile, text)
            let makeHoverParams () =
                JsonNode.Parse(sprintf """{"textDocument":{"uri":"%s"},"position":{"line":4,"character":5}}""" fileUri)
            let! _, _ = client.Request("textDocument/hover", makeHoverParams (), TimeSpan.FromSeconds 30.)

            // Wait for the opened file to promote to declaration mode, then make an edit to `addNumbers` and query `rfs/why`.
            let srv = serverInstance.Value
            let graph = (srv.Workspace.ProjectOf sampleFile).Value
            let! mode = graph.WhenPromoted(sampleFile, CancellationToken.None)
            assertTrue (mode = FileMode.Declarations) $"Expected FileMode.Declarations, got {mode}"

            do!
                client.DidChange(
                    sampleFile,
                    1,
                    { Range = { Start = { Line = 5; Character = 4 }; End = { Line = 5; Character = 24 } }
                      Text = "x + y + baseOffset + 1" }
                )
            let! _, _ = client.Request("textDocument/hover", makeHoverParams (), TimeSpan.FromSeconds 30.)
            let! _ = graph.WhenPromoted(sampleFile, CancellationToken.None)

            let whyParams =
                JsonNode.Parse(sprintf """{"textDocument":{"uri":"%s"},"position":{"line":4,"character":5}}""" fileUri)
            let! whyNode, _ = client.Request("rfs/why", whyParams, TimeSpan.FromSeconds 30.)
            assertTrue (not (isNull whyNode)) "Expected non-null rfs/why answer"
            let traced = whyNode["traced"].GetValue<bool>()
            let chain = whyNode["chain"].GetValue<string>()
            assertTrue traced "Expected rfs/why traced = true"
            assertTrue (not (String.IsNullOrWhiteSpace chain)) $"Expected non-empty rfs/why causal chain, got '{chain}'"

            do! client.Shutdown()
            c2s.Writer.Complete()
            let! exitCode = serverTask
            assertTrue (exitCode = 0) $"Expected Server.runWith exitCode 0, got {exitCode}"
        }
    t.GetAwaiter().GetResult()
    Console.WriteLine("OK: TracedConsumer passed all checks (including rfs/why causal chain).")
    0
