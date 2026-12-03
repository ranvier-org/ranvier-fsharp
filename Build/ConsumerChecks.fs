module Ranvier.FSharp.Build.ConsumerChecks

open System
open System.Diagnostics
open System.IO
open System.Text
open System.Text.Json
open System.Text.RegularExpressions
open System.Threading
open System.Xml.Linq
open Ranvier.FSharp.Build.PackageChecks

let private require ok message =
    if not ok then
        failwith message

let private info cwd env file args =
    let start =
        ProcessStartInfo(file, WorkingDirectory = cwd, UseShellExecute = false, CreateNoWindow = true)

    for arg in args do
        start.ArgumentList.Add arg

    for key, value in env do
        start.Environment[key] <- value

    start

let private run cwd env file args =
    let start = info cwd env file args
    start.RedirectStandardOutput <- true
    use child = Process.Start start
    let output = child.StandardOutput.ReadToEnd()
    child.WaitForExit()

    if child.ExitCode <> 0 then
        failwith (file + " " + String.concat " " args + " failed: " + output)

    output.Trim()

let private protocol cwd env exe args exchange =
    let start = info cwd env exe args
    start.RedirectStandardInput <- true
    start.RedirectStandardOutput <- true
    use child = Process.Start start

    try
        exchange child
        child.StandardInput.Close()
        require (child.WaitForExit(10000) && child.ExitCode = 0) (exe + " did not exit successfully")
    finally
        if not child.HasExited then
            child.Kill(true)
            child.WaitForExit()

let private sendFrame (stream: Stream) (json: string) =
    let bytes = Encoding.UTF8.GetBytes json
    stream.Write(Encoding.ASCII.GetBytes("Content-Length: " + bytes.Length.ToString() + "\r\n\r\n"))
    stream.Write bytes
    stream.Flush()

let private readFrame (stream: Stream) =
    use timeout = new CancellationTokenSource(TimeSpan.FromSeconds 15.)
    let header = StringBuilder()
    let byte = Array.zeroCreate<byte> 1
    let mutable finished = false

    while not finished do
        stream.ReadExactlyAsync(byte.AsMemory(), timeout.Token).AsTask().GetAwaiter().GetResult()
        header.Append(char byte[0]) |> ignore

        if header.Length > 8192 then
            failwith "Invalid LSP frame header"

        finished <- header.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal)

    let size =
        Regex.Match(header.ToString(), @"Content-Length:\s*(\d+)", RegexOptions.IgnoreCase)

    require size.Success "Missing LSP content length"
    let payload = Array.zeroCreate<byte>(Int32.Parse size.Groups[1].Value)
    stream.ReadExactlyAsync(payload.AsMemory(), timeout.Token).AsTask().GetAwaiter().GetResult()
    Encoding.UTF8.GetString payload

let private lsp sample version (child: Process) =
    let send = sendFrame child.StandardInput.BaseStream

    let read () =
        readFrame child.StandardOutput.BaseStream

    let uri = Uri(sample: string).AbsoluteUri

    send (
        "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"processId\":"
        + Environment.ProcessId.ToString()
        + ",\"rootUri\":\""
        + uri
        + "\",\"capabilities\":{}}}"
    )

    let init = read ()

    require
        (init.Contains("\"hoverProvider\":true")
         && init.Contains("\"version\":\"" + version + "\""))
        "LSP initialize response mismatch"

    send """{"jsonrpc":"2.0","method":"initialized","params":{}}"""
    send """{"jsonrpc":"2.0","id":2,"method":"shutdown","params":null}"""

    while not ((read ()).Contains("\"id\":2")) do
        ()

    send """{"jsonrpc":"2.0","method":"exit","params":null}"""

let private mcp version (child: Process) =
    let send (json: string) =
        child.StandardInput.WriteLine json
        child.StandardInput.Flush()

    let read () =
        let line =
            child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15.)).GetAwaiter().GetResult()

        if isNull line then
            raise (EndOfStreamException())

        line

    send
        """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"verify","version":"0.1.0"}}}"""

    let init = read ()

    require
        (init.Contains("ranvier-fsharp")
         && init.Contains("\"version\":\"" + version + "\""))
        "MCP initialize response mismatch"

    send """{"jsonrpc":"2.0","method":"notifications/initialized"}"""
    send """{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}"""
    let mutable tools = read ()

    while not (tools.Contains("\"id\":2")) do
        tools <- read ()

    for tool in
        [
            "rfs_check"
            "rfs_symbol"
            "rfs_references"
            "rfs_search"
            "rfs_rename"
            "rfs_status"
        ] do
        require (tools.Contains("\"" + tool + "\"")) ("Missing MCP tool " + tool)

let private install cwd env id name version nuget =
    let dir = Path.Combine(cwd, name + "-bin")

    let install dest versionArgs =
        run
            cwd
            env
            "dotnet"
            ([ "tool"; "install"; id; "--tool-path"; dest; "--configfile"; nuget ]
             @ versionArgs)
        |> ignore

    install dir [ "--version"; version ]

    if not (version.Contains "-") then
        install (dir + "-default") []

    let exe =
        Path.Combine(dir, name + (if OperatingSystem.IsWindows() then ".exe" else ""))

    require (File.Exists exe) ("Missing installed executable " + exe)
    let found = run cwd env exe [ "--version" ]
    let expected = name + " " + version

    require
        (found = expected || found.StartsWith(expected + "+", StringComparison.Ordinal))
        ("Unexpected tool version " + found)

    exe

let runAll root feed (versions: Versions) toolOnly agentOnly online =
    let scratch = Directory.CreateTempSubdirectory("rfs-pkg-verify-")

    try
        let dir = scratch.FullName

        let env =
            [
                "DOTNET_ADD_GLOBAL_TOOLS_TO_PATH", "0"
                "DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER", "1"
                "DOTNET_NOLOGO", "1"
                "DOTNET_SKIP_FIRST_TIME_EXPERIENCE", "1"
                if online then
                    "NUGET_PACKAGES", Path.Combine(dir, "nuget-cache")
            ]

        for name in [ "Directory.Build.props"; "Directory.Build.targets" ] do
            File.WriteAllText(Path.Combine(dir, name), "<Project />")

        File.WriteAllText(
            Path.Combine(dir, "Directory.Packages.props"),
            "<Project><PropertyGroup><ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally></PropertyGroup></Project>"
        )

        File.WriteAllText(
            Path.Combine(dir, "global.json"),
            """{"sdk":{"version":"10.0.100","rollForward":"latestFeature"}}"""
        )

        let config = Path.Combine(dir, "nuget.config")

        let configXml =
            XDocument.Parse("<configuration><packageSources><clear /></packageSources></configuration>")

        let sources = configXml.Root.Element(XName.Get "packageSources")

        let feeds =
            [
                if not online then
                    "local", feed
                "nuget.org", "https://api.nuget.org/v3/index.json"
            ]

        for name, url in feeds do
            sources.Add(
                XElement(XName.Get "add", XAttribute(XName.Get "key", name), XAttribute(XName.Get "value", url))
            )

        configXml.Save config

        let prepareSuite name =
            let dest = Path.Combine(dir, name)
            Directory.CreateDirectory dest |> ignore

            for file in Directory.EnumerateFiles(Path.Combine(root, "Build/consumers", name)) do
                let filename = Path.GetFileName file

                if filename.EndsWith(".template", StringComparison.Ordinal) then
                    let template =
                        File.ReadAllText(file).Replace("$(VerifiedPackageVersion)", versions.Library)

                    File.WriteAllText(Path.Combine(dest, Path.GetFileNameWithoutExtension filename), template)
                else
                    File.Copy(file, Path.Combine(dest, filename))

            dest

        let sample = prepareSuite "SampleFixture"
        let project = Path.Combine(sample, "SampleFixture.fsproj")

        run sample env "dotnet" [ "build"; project; "-c"; "Release"; "--configfile"; config ]
        |> ignore

        if not agentOnly then
            let exe =
                install dir env "Ranvier.AutoComplete" "ranvierautocomplete" versions.Tool config

            require
                ((run sample env exe [ "--help" ]).Contains "--adaptive-lsp-server-enabled")
                "Missing FSAC compatibility note"

            protocol sample env exe [] (lsp sample versions.Tool)

        if not toolOnly then
            let state = Path.Combine(dir, "rfs-state")
            let agentEnv = ("RFS_STATE_DIR", state) :: ("RFS_IDLE_TIMEOUT_SECONDS", "60") :: env
            let exe = install dir agentEnv "Ranvier.FSharp.Agent" "rfs" versions.Agent config
            let agent = run sample agentEnv exe
            let help = agent [ "--help" ]
            require (help.Contains "Ranvier F# semantic analysis" && help.Contains "mcp") "Invalid rfs help"
            let file = Path.Combine(sample, "Lib.fs")

            try
                require
                    ((agent [ "check"; file; "--workspace"; sample; "--fail-on-error" ]).Contains "0 errors, 0 warnings")
                    "Sample fixture check failed"

                let symbol =
                    agent [ "symbol"; file; "5"; "--symbol"; "addNumbers"; "--workspace"; sample ]

                require (symbol.Contains "addNumbers" && symbol.Contains "int") "Wrong symbol resolution"
                use top = JsonDocument.Parse(agent [ "top"; "--once"; "--json" ])

                require
                    (top.RootElement.GetProperty("processes").EnumerateArray()
                     |> Seq.exists (fun p ->
                         p.GetProperty("kind").GetString() = "daemon"
                         && p.GetProperty("running").GetBoolean()))
                    "Daemon missing from monitor"

                protocol sample agentEnv exe [ "mcp"; "--workspace"; sample ] (mcp versions.Agent)
            finally
                let registry = Path.Combine(state, "procs")

                let records =
                    if Directory.Exists registry then
                        Directory.GetFiles(registry, "*.json")
                    else
                        [||]

                match records with
                | [||] -> ()
                | [| record |] ->
                    use lease = JsonDocument.Parse(File.ReadAllText record)
                    let entry = lease.RootElement
                    require (entry.GetProperty("kind").GetString() = "daemon") "Unexpected process in the test registry"

                    require
                        (Path
                            .GetFullPath(entry.GetProperty("workspaceRoot").GetString())
                            .Equals(
                                Path.GetFullPath(sample),
                                if OperatingSystem.IsWindows() then
                                    StringComparison.OrdinalIgnoreCase
                                else
                                    StringComparison.Ordinal
                            ))
                        "Daemon belongs to another workspace"

                    agent [ "daemon"; "kill"; "--workspace"; sample ] |> ignore
                | _ -> failwith "Unexpected processes in the test registry"

        if not toolOnly && not agentOnly then
            for name in [ "UntracedApp"; "TracedApp"; "CSharpConsumer" ] do
                let suite = prepareSuite name
                run suite env "dotnet" [ "restore"; "--configfile"; config ] |> ignore

                run suite env "dotnet" [ "run"; "-c"; "Release"; "--no-restore"; "--"; project ]
                |> ignore
    finally
        scratch.Delete(true)
