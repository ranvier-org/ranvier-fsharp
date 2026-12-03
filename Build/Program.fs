module Ranvier.FSharp.Build.Program

open System
open System.IO
open Ranvier.Build
open Ranvier.Build.Recipes
open Ranvier.Build.Tui

let rec findRoot (dir: DirectoryInfo) =
    if File.Exists(Path.Combine(dir.FullName, "RanvierFSharp.slnx")) then
        dir.FullName
    elif isNull dir.Parent then
        failwith "Could not locate RanvierFSharp.slnx."
    else
        findRoot dir.Parent

let root = findRoot (DirectoryInfo AppContext.BaseDirectory)
let full path = Path.GetFullPath(path, root)
let perform f = Proc.ofAsync (async { return f () })
let config = Dotnet.Opts.configuration
let forkDir = Opt.string "--fork-dir" |> Opt.def (full "../fickle-fsharp")

let compilerOutput dir =
    Path.Combine(full dir, "artifacts/bin/FSharp.Compiler.Service/Release/net10.0")

let fcsDir =
    let configured =
        Environment.GetEnvironmentVariable "FickleFcsDir"
        |> Option.ofObj
        |> Option.filter (String.IsNullOrWhiteSpace >> not)

    Opt.string "--fcs-dir"
    |> Opt.def (configured |> Option.defaultValue (compilerOutput "../fickle-fsharp"))

let property dir =
    "-p:FickleFcsDir="
    + Path.TrimEndingDirectorySeparator(full dir)
    + string Path.DirectorySeparatorChar

let fork dir =
    let output = compilerOutput dir

    stage "build FCS fork" {
        workdir (full dir)
        env "BUILDING_USING_DOTNET" "true"
        env "DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER" "1"

        for project in [ "buildtools/fslex"; "buildtools/fsyacc"; "src/FSharp.Build"; "src/Compiler" ] do
            let copies =
                if project = "src/Compiler" then
                    [
                        "-p:CopyLocalLockFileAssemblies=true"
                        "-p:CopyDocumentationFilesFromPackages=true"
                    ]
                else
                    []

            Cmd.exec
                "dotnet"
                ([
                    "build"
                    "-c"
                    "Release"
                    "--no-incremental"
                    "-p:FSharpNetCoreProductTargetFramework=net10.0"
                 ]
                 @ copies
                 @ [ project ])

        perform (fun () ->
            for assembly in [ "FSharp.Compiler.Service"; "FSharp.DependencyManager.Nuget"; "FSharp.Core" ] do
                for extension in [ ".dll"; ".xml" ] do
                    let file = Path.Combine(output, assembly + extension)

                    if not (File.Exists file) then
                        failwith ("Missing fork output " + file))
    }

let solution =
    stage "build solution" {
        let! configuration = config
        and! compiler = fcsDir
        Cmd.exec "dotnet" [ "build"; "RanvierFSharp.slnx"; "-c"; configuration; property compiler ]
    }

let tests =
    let groups =
        [
            "all"
            "fast"
            "decl"
            "checker"
            "server"
            "agent"
            "windows"
            for shard in 1..6 do
                "checker-fuzz-" + shard.ToString()
        ]

    let suite =
        Opt.choices "--suite" (List.map (fun group -> group, group) groups)
        |> Opt.def "all"

    stage "Expecto suites" {
        let! selection = suite
        and! configuration = config
        and! compiler = fcsDir

        let names =
            match selection with
            | "all" ->
                [
                    "Lsp"
                    "Harness"
                    "Checkpoint"
                    "Reactive"
                    "Decl"
                    "Checker"
                    "Server"
                    "Agent"
                ]
            | "fast" -> [ "Lsp"; "Harness"; "Checkpoint"; "Reactive" ]
            | "windows" -> [ "Lsp"; "Agent" ]
            | "decl" -> [ "Decl" ]
            | "server" -> [ "Server" ]
            | "agent" -> [ "Agent" ]
            | _ -> [ "Checker" ]

        let arguments =
            if selection = "checker" then
                [ "--"; "--no-fuzz" ]
            elif selection.StartsWith("checker-fuzz-", StringComparison.Ordinal) then
                [ "--"; "--fuzz-shard"; selection.Substring("checker-fuzz-".Length) + "/6" ]
            else
                []

        for name in names do
            let project = "Rfs." + name + ".Tests"

            Cmd.exec
                "dotnet"
                ([
                    "run"
                    "--project"
                    Path.Combine("tests", project, project + ".fsproj")
                    "-c"
                    configuration
                    "--no-build"
                    property compiler
                 ]
                 @ arguments)

        stage "Windows lifecycle" {
            when' (selection = "windows")

            Cmd.exec
                (full ("tests/Rfs.Server.Tests/bin/" + configuration + "/net10.0/Rfs.Server.Tests.exe"))
                [ "--filter-test-list"; "Lifecycle" ]
        }
    }

type VersionOptions =
    {
        Library: string option
        Tool: string option
        Agent: string option
    }

type PackOptions =
    {
        Output: string
        Rids: string list
        ToolOnly: bool
        AgentOnly: bool
    }

let versions =
    input {
        let! library = Opt.stringOption "--version"
        and! tool = Opt.stringOption "--tool-version"
        and! agent = Opt.stringOption "--agent-version"

        return
            {
                Library = library
                Tool = tool
                Agent = agent
            }
    }

let pack =
    let outputs =
        input {
            let! output = Opt.string "--output-dir" |> Opt.def (full "artifacts")

            and! rids =
                Opt.strings "--runtime"
                |> Opt.alias "--runtimes"
                |> Opt.validate (fun values ->
                    if
                        values
                        |> List.forall (fun value ->
                            Text.RegularExpressions.Regex.IsMatch(value, @"^[A-Za-z0-9][A-Za-z0-9.-]*$"))
                    then
                        Ok()
                    else
                        Error "Expected runtime identifiers such as win-x64.")

            and! toolOnly = Opt.flag "--tool-only"
            and! agentOnly = Opt.flag "--agent-only"

            return
                {
                    Output = full output
                    Rids = List.distinct rids
                    ToolOnly = toolOnly
                    AgentOnly = agentOnly
                }
        }

    let preparation =
        input {
            let! configuration = config
            and! dir = forkDir
            and! buildFork = Opt.flag "--build-fork"
            return configuration, dir, buildFork
        }

    stage "pack" {
        let! output = outputs
        and! version = versions
        and! (configuration, dir, buildFork) = preparation
        and! bundle = Opt.flag "--bundles"

        if output.ToolOnly && output.AgentOnly then
            invalidArg "--tool-only" "Cannot combine --tool-only and --agent-only."

        let fcs = compilerOutput dir

        let properties =
            [
                property fcs
                match version.Library with
                | Some v when version.Tool.IsSome || version.Agent.IsSome -> "-p:LibraryVersion=" + v
                | Some v -> "-p:Version=" + v
                | None -> ()
                for name, value in [ "ToolVersion", version.Tool; "AgentVersion", version.Agent ] do
                    match value with
                    | Some v -> "-p:" + name + "=" + v
                    | None -> ()
            ]

        let project name =
            Path.Combine("src", name, name + ".fsproj")

        let tools =
            [
                if not output.AgentOnly then
                    "Ranvier.AutoComplete", "publish", "ranvierautocomplete.md"
                if not output.ToolOnly then
                    "Rfs.Agent", "publish-rfs", "rfs.md"
            ]

        let allLibraries = not output.AgentOnly && not output.ToolOnly

        let libraries =
            if allLibraries then
                [ "Rfs.Lsp"; "Rfs.Projects"; "Rfs.Checker"; "Rfs.Server" ]
            else
                []


        let nupkgs = Path.Combine(output.Output, "nupkg")

        let clear (path: string) =
            if Directory.Exists path then
                Directory.Delete(path, true)

            Directory.CreateDirectory path |> ignore

        env "DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER" "1"

        stage "prepare compiler" {
            when' (
                buildFork
                || not (
                    File.Exists(Path.Combine(fcs, "FSharp.Compiler.Service.dll"))
                    && File.Exists(Path.Combine(fcs, "FSharp.DependencyManager.Nuget.dll"))
                )
            )

            fork dir
        }

        perform (fun () -> clear nupkgs)

        for index, (name, _, _) in List.indexed tools do
            let rebuild = if index = 0 then [ "--no-incremental" ] else []
            Cmd.exec "dotnet" ([ "build"; project name; "-c"; configuration ] @ rebuild @ properties)

        for name, folder, readme in tools do
            for rid in None :: List.map Some output.Rids do
                let dest =
                    Path.Combine(output.Output, folder + (rid |> Option.map ((+) "-") |> Option.defaultValue ""))

                let args =
                    match rid with
                    | None -> [ "--no-build" ]
                    | Some target -> [ "-r"; target; "--self-contained"; "false" ]

                perform (fun () -> clear dest)

                Cmd.exec
                    "dotnet"
                    ([ "publish"; project name; "-c"; configuration ]
                     @ args
                     @ [ "-o"; dest ]
                     @ properties)

                perform (fun () ->
                    File.Copy(full ("docs/" + readme), Path.Combine(dest, "README.md"), true)

                    for doc in [ "LICENSE"; "THIRD-PARTY-NOTICES.md" ] do
                        File.Copy(full doc, Path.Combine(dest, doc), true))

                stage "bundle published tool" {
                    when' bundle

                    perform (fun () ->
                        let app = if folder = "publish" then "ranvierautocomplete" else "rfs"

                        let target =
                            Path.Combine(
                                output.Output,
                                app + "-" + Option.defaultValue "portable" rid + "-net10.0.zip"
                            )

                        let temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp"

                        try
                            IO.Compression.ZipFile.CreateFromDirectory(dest, temp)
                            File.Move(temp, target, true)
                        finally
                            File.Delete temp)
                }

        for name in libraries @ List.map (fun (name, _, _) -> name) tools do
            Cmd.exec
                "dotnet"
                ([
                    "pack"
                    project name
                    "-c"
                    configuration
                    "--no-build"
                    "--no-restore"
                    "-o"
                    nupkgs
                 ]
                 @ properties)

        stage "traced libraries" {
            when' allLibraries

            Cmd.exec
                "dotnet"
                ([
                    "build"
                    project "Rfs.Server"
                    "-c"
                    configuration
                    "-p:RanvierTrace=true"
                    "--no-incremental"
                 ]
                 @ properties)

            for name in [ "Rfs.Checker"; "Rfs.Server" ] do
                Cmd.exec
                    "dotnet"
                    ([
                        "pack"
                        project name
                        "-c"
                        configuration
                        "-p:RanvierTrace=true"
                        "--no-build"
                        "--no-restore"
                        "-o"
                        nupkgs
                     ]
                     @ properties)
        }
    }

let verifyPackages =
    let selection =
        input {
            let! tool = Opt.flag "--tool-only"
            and! agent = Opt.flag "--agent-only"
            and! online = Opt.flag "--online-only"
            return tool, agent, online
        }

    stage "verify packages" {
        let! selected = versions
        and! folder = Opt.string "--nupkg-dir" |> Opt.def (full "artifacts/nupkg")
        and! (tool, agent, online) = selection

        if tool && agent then
            invalidArg "--tool-only" "Cannot combine --tool-only and --agent-only."

        let props = System.Xml.Linq.XDocument.Load(full "Directory.Build.props")

        let field name =
            props.Descendants(System.Xml.Linq.XName.Get name)
            |> Seq.map _.Value
            |> Seq.tryFind (String.IsNullOrWhiteSpace >> not)

        let lib =
            selected.Library
            |> Option.orElseWith (fun () -> field "LibraryVersion")
            |> Option.get

        let defaultTool = field "ToolVersion" |> Option.defaultValue lib

        let v: PackageChecks.Versions =
            {
                Library = lib
                Tool =
                    selected.Tool
                    |> Option.orElse selected.Library
                    |> Option.defaultValue defaultTool
                Agent =
                    selected.Agent
                    |> Option.orElse selected.Library
                    |> Option.orElseWith (fun () -> field "AgentVersion")
                    |> Option.defaultValue defaultTool
            }

        stage "inspect archives" {
            when' (not online)
            perform (fun () -> PackageChecks.archives (full folder) v tool agent)
        }

        stage "external consumers" { perform (fun () -> ConsumerChecks.runAll root (full folder) v tool agent online) }
    }

let npm arguments =
    if OperatingSystem.IsWindows() then
        Cmd.exec "cmd.exe" ([ "/d"; "/c"; "npm.cmd" ] @ arguments)
    else
        Cmd.exec "npm" arguments

let extension =
    stage "VS Code extension" {
        workdir (full "editors/vscode")
        npm [ "ci" ]
        cmd $"node scripts/check-fickl.mjs --warn"
        npm [ "run"; "build" ]
        npm [ "test" ]
        npm [ "run"; "package" ]
    }

let format =
    stage "format Build sources" {
        let! dry = Opt.flag "--dry-format"
        cmd $"dotnet tool restore"
        let sources = Directory.GetFiles(full "Build", "*.fs") |> Array.sort |> List.ofArray
        Cmd.exec "dotnet" ([ "fantomas" ] @ (if dry then [ "--check" ] else []) @ sources)
    }

let graphStudy =
    let directory =
        Opt.string "--directory"
        |> Opt.def (full "docs/research/ranvier-graph-format-study")

    command "graph-study" {
        description "Capture, encode and score the graph-format study"

        command "dump" {
            stage "capture graph" {
                let! server = Arg.string "SERVER"
                and! workspace = Arg.string "ROOT"
                and! output = Arg.string "OUTPUT"
                and! files = Arg.string "OPEN_FILES"
                and! timeout = Arg.int "TIMEOUT" |> Arg.def 900
                perform (fun () -> GraphStudy.Study.Dump(server, workspace, output, files, timeout))
            }
        }

        command "merge" {
            stage "merge graphs" {
                let! working = Opt.string "--directory" |> Opt.def (Environment.CurrentDirectory)
                perform (fun () -> GraphStudy.Study.Merge working)
            }
        }

        command "encode" {
            stage "encode graph" {
                let! target = directory
                and! graph = Arg.string "GRAPH"
                and! workspace = Arg.string "ROOT"
                and! name = Arg.string "NAME"
                and! scope = Arg.stringOption "SCOPE"
                perform (fun () -> GraphStudy.Study.Encode(target, graph, workspace, name, Option.toObj scope))
            }
        }

        command "score" {
            stage "score answers" {
                let! target = directory
                perform (fun () -> GraphStudy.Study.Score target)
            }
        }

        command "report" {
            stage "report scores" {
                let! target = directory
                perform (fun () -> GraphStudy.Study.Report target)
            }
        }

        command "local" {
            let selection =
                input {
                    let! model = Arg.string "MODEL"
                    and! name = Arg.string "NAME"
                    and! graphs = Arg.string "GRAPHS"
                    return model, name, graphs
                }

            stage "run local model" {
                let! target = directory
                and! model, name, graphs = selection
                and! codecs = Arg.string "CODECS"
                and! context = Arg.int "CONTEXT" |> Arg.def 40960
                perform (fun () -> GraphStudy.Study.Local(target, model, name, graphs, codecs, context))
            }
        }
    }

[<EntryPoint>]
let main argv =
    runCli argv {
        cliName "build"
        workdir root
        description "Ranvier for F# development and distribution"
        tui

        command "fork" {
            description "Build the compiler fork and verify its assemblies and XML documentation"

            stage "fork" {
                let! dir = forkDir
                fork dir
            }
        }

        graphStudy
        Measurements.finalRun root
        Measurements.editLoop root

        command "render-cards" {
            description "Render the brand cards to PNG"

            stage "render cards" {
                let! cards = Arg.strings "CARD"
                Cmd.exec "dotnet" ([ "run"; "--project"; "brand/og/Render.fsproj"; "-c"; "Release"; "--" ] @ cards)
            }
        }

        command "build" { solution }

        command "test" {
            solution
            tests
        }

        command "pack" { pack }
        command "verify-packages" { verifyPackages }
        command "format" { format }
        command "extension" { extension }

        command "install-extension-dependencies" {
            stage "install extension dependencies" {
                workdir (full "editors/vscode")
                npm [ "ci" ]
            }
        }

        command "publish-extension" {
            description "Publish the tested VSIX to the Marketplace using trusted publishing"

            stage "publish tested extension" {
                workdir (full "editors/vscode")

                npm
                    [
                        "exec"
                        "--"
                        "vsce"
                        "publish"
                        "--oidc"
                        "--packagePath"
                        "dist/ranvier-fsharp.vsix"
                    ]
            }
        }

        command "ci" {
            solution
            tests
            pack
            verifyPackages
            extension
        }

        command "fetch-corpus" { Corpus.fetch root }
        command "prepare-huge" { Corpus.prepare }
        command "fsac" { Corpus.fsac root }
    }
