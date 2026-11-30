module Rfs.Agent.Tests.McpServerTests

open System
open System.Collections.Generic
open System.IO.Pipelines
open System.Text.Json
open System.Text.Json.Nodes
open System.Threading
open System.Threading.Tasks
open Expecto
open ModelContextProtocol.Client
open ModelContextProtocol.Protocol
open ModelContextProtocol.Server
open Rfs.Agent

let private withInProcessClientR
    (alwaysLoad: bool)
    (ranvier: bool)
    (dispatch: JsonObject -> CancellationToken -> Task<Result<string, string>>)
    (body: McpClient -> Task)
    =
    task {
        let toServer = Pipe()
        let toClient = Pipe()
        use cts = new CancellationTokenSource()
        let options = McpServerHost.createOptions dispatch alwaysLoad ranvier
        use serverTransport = new StreamServerTransport(toServer.Reader.AsStream(), toClient.Writer.AsStream())
        let server = McpServer.Create(serverTransport, options)
        let running = server.RunAsync cts.Token
        let! client = McpClient.CreateAsync(new StreamClientTransport(toServer.Writer.AsStream(), toClient.Reader.AsStream()))

        try
            do! body client
        finally
            (client :> IAsyncDisposable).DisposeAsync().AsTask().Wait()
            cts.Cancel()

            try
                running.Wait 2000 |> ignore
            with _ ->
                ()
    }

let private withInProcessClient alwaysLoad dispatch body =
    withInProcessClientR alwaysLoad false dispatch body

let private callTool (client: McpClient) (name: string) (argsJson: string) =
    use doc = JsonDocument.Parse argsJson
    let dict = Dictionary<string, JsonElement>()

    for prop in doc.RootElement.EnumerateObject() do
        dict[prop.Name] <- prop.Value.Clone()

    client.CallToolAsync(CallToolRequestParams(Name = name, Arguments = dict))

[<Tests>]
let tests =
    testList "McpServerHost" [
        testTask "lists all 9 rfs_* tools with anthropic/alwaysLoad when alwaysLoad=true" {
            let dummyDispatch _ _ = Task.FromResult(Ok "ok")

            do!
                withInProcessClient true dummyDispatch (fun client ->
                    task {
                        Expect.equal client.ServerInfo.Version (AgentVersion.semver ()) "MCP ServerInfo.Version matches AgentVersion.semver()"
                        let! tools = client.ListToolsAsync()
                        let names = tools |> Seq.map _.Name |> Set.ofSeq

                        let expected =
                            set [ "rfs_check"; "rfs_symbol"; "rfs_references"; "rfs_search"; "rfs_rename"; "rfs_fix"; "rfs_types"; "rfs_format"; "rfs_status" ]

                        Expect.equal names expected "exact 9 MCP tools registered"

                        for tool in tools do
                            Expect.isNotNull tool.ProtocolTool.Meta $"{tool.Name} has Meta"
                            Expect.isTrue (tool.ProtocolTool.Meta["anthropic/alwaysLoad"].GetValue<bool>()) $"{tool.Name} has anthropic/alwaysLoad=true"
                    })
        }

        testTask "omits tool Meta when alwaysLoad=false for deferred ToolSearch mode" {
            let dummyDispatch _ _ = Task.FromResult(Ok "ok")

            do!
                withInProcessClient false dummyDispatch (fun client ->
                    task {
                        let! tools = client.ListToolsAsync()
                        Expect.equal tools.Count 9 "9 tools registered"

                        for tool in tools do
                            Expect.isNull tool.ProtocolTool.Meta $"{tool.Name} has null Meta when deferred"
                    })
        }

        testTask "lists rfs_ranvier as the tenth tool with the format legend, and omits it when ranvier=false" {
            let dummyDispatch _ _ = Task.FromResult(Ok "ok")

            do!
                withInProcessClientR true true dummyDispatch (fun client ->
                    task {
                        let! tools = client.ListToolsAsync()
                        Expect.equal tools.Count 10 "10 tools registered"
                        let tool = tools |> Seq.find (fun t -> t.Name = "rfs_ranvier")
                        Expect.stringContains tool.Description RanvierFormat.legend "description holds the legend"
                        let required = tool.ProtocolTool.InputSchema.GetProperty("required").EnumerateArray() |> Seq.map _.GetString() |> List.ofSeq
                        Expect.equal required [ "action" ] "action is required"
                        let props = tool.ProtocolTool.InputSchema.GetProperty "properties"
                        Expect.stringContains (props.GetProperty("all").GetProperty("description").GetString()) "proven" "all lists proven checks"
                        Expect.stringContains (props.GetProperty("max").GetProperty("description").GetString()) "items per section" "max counts items per section"
                        Expect.stringContains client.ServerInstructions "rfs_ranvier" "the instructions name rfs_ranvier"
                    })

            do!
                withInProcessClientR true false dummyDispatch (fun client ->
                    task {
                        let! tools = client.ListToolsAsync()
                        Expect.equal tools.Count 9 "9 tools registered"
                        Expect.isFalse (tools |> Seq.exists (fun t -> t.Name = "rfs_ranvier")) "no rfs_ranvier"
                        Expect.isFalse (client.ServerInstructions.Contains "rfs_ranvier") "the instructions leave rfs_ranvier out"
                    })
        }

        testTask "routes all 9 tool calls and maps Ok/Error results cleanly" {
            let seenOps = ResizeArray<string * string>()

            let dispatch (req: JsonObject) (_: CancellationToken) : Task<Result<string, string>> =
                task {
                    let op = JsonUtil.str req "op" |> Option.defaultValue ""
                    seenOps.Add(op, req.ToJsonString())

                    match op with
                    | "rename" -> return Error "Simulated rename failure"
                    | _ -> return Ok $"dispatched:%s{op}"
                }

            do!
                withInProcessClient true dispatch (fun client ->
                    task {
                        let calls =
                            [ "rfs_check", """{"file":"src/Lib.fs","severity":"error","downstream":true}"""
                              "rfs_symbol", """{"file":"src/Lib.fs","line":12,"symbol":"foo"}"""
                              "rfs_references", """{"file":"src/Lib.fs","line":12,"mode":"all"}"""
                              "rfs_search", """{"query":"bar","maxResults":10}"""
                              "rfs_status", """{"reload":false}"""
                              "rfs_rename", """{"file":"src/Lib.fs","line":12,"newName":"baz","apply":false}"""
                              "rfs_fix", """{"file":"src/Lib.fs","line":12,"apply":"1"}"""
                              "rfs_types", """{"file":"src/Lib.fs","lines":"1-20"}"""
                              "rfs_format", """{"file":"src/Lib.fs","check":true}""" ]

                        for name, args in calls do
                            let! res = callTool client name args
                            let textBlock = Seq.head res.Content :?> TextContentBlock

                            if name = "rfs_rename" then
                                Expect.isTrue (res.IsError.GetValueOrDefault false) "Error result sets IsError=true"
                                Expect.equal textBlock.Text "Simulated rename failure" "error message preserved"
                            else
                                Expect.isFalse (res.IsError.GetValueOrDefault false) $"{name} IsError=false"
                                Expect.stringStarts textBlock.Text "dispatched:" $"{name} routed"

                        let ops = seenOps |> Seq.map fst |> Set.ofSeq
                        Expect.equal ops (set [ "check"; "symbol"; "references"; "search"; "status"; "rename"; "fix"; "types"; "format" ]) "all 9 daemon ops dispatched"
                    })
        }
    ]
