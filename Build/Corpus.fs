module Ranvier.FSharp.Build.Corpus

open System
open System.Diagnostics
open System.IO
open System.Text.Json
open Ranvier.Build

let private runDirectory directory file args redirect =
    let info =
        ProcessStartInfo(file, WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = redirect)

    for arg in args do
        info.ArgumentList.Add arg

    use proc = Process.Start info

    let text =
        if redirect then
            proc.StandardOutput.ReadToEnd().Trim()
        else
            ""

    proc.WaitForExit()
    proc.ExitCode, text

let private run directory file args =
    let exitCode, _ = runDirectory directory file args false

    if exitCode <> 0 then
        failwith (file + " " + String.concat " " args + " failed in " + directory)

let private checkout root dir url sha =
    if not (Directory.Exists(Path.Combine(dir, ".git"))) then
        run root "git" [ "clone"; url; dir ]

    let head = runDirectory dir "git" [ "rev-parse"; "HEAD" ] true

    if head <> (0, sha) then
        if runDirectory dir "git" [ "cat-file"; "-t"; sha ] true <> (0, "commit") then
            run dir "git" [ "fetch"; "origin"; sha ]

        run dir "git" [ "checkout"; "--force"; "--detach"; sha ]

let private compilerProps =
    """<Project>
  <PropertyGroup>
    <FSharpNetCoreProductTargetFramework>net10.0</FSharpNetCoreProductTargetFramework>
    <FSharpNetCoreProductMajorVersion>10</FSharpNetCoreProductMajorVersion>
  </PropertyGroup>
</Project>
"""

let private prepareHuge dir =
    File.WriteAllText(Path.Combine(dir, "Directory.Build.props.user"), compilerProps)

    for project in [ "buildtools/fslex"; "buildtools/fsyacc"; "src/FSharp.Build"; "src/Compiler" ] do
        let info =
            ProcessStartInfo("dotnet", WorkingDirectory = dir, UseShellExecute = false)

        info.Environment["BUILDING_USING_DOTNET"] <- "true"

        for arg in
            [
                "build"
                "-c"
                "Debug"
                "-p:FSharpNetCoreProductTargetFramework=net10.0"
                "-v"
                "q"
                "-nologo"
                project
            ] do
            info.ArgumentList.Add arg

        use child = Process.Start info
        child.WaitForExit()

        if child.ExitCode <> 0 then
            failwith ("Could not build " + project)

let private optional (entry: JsonElement) (name: string) =
    match entry.TryGetProperty name with
    | true, value -> Some value
    | _ -> None

let private prepareEntry root corpusRoot (entry: JsonElement) =
    let value (key: string) = entry.GetProperty(key).GetString()
    let dir = Path.Combine(corpusRoot, value "name")
    checkout corpusRoot dir (value "url") (value "sha")
    let globalJson = Path.Combine(dir, "global.json")

    if
        fst (runDirectory dir "dotnet" [ "--version" ] true) <> 0
        && File.Exists globalJson
    then
        File.WriteAllText(globalJson, """{"sdk":{"version":"10.0.100","rollForward":"latestMajor"}}""")

    if File.Exists(Path.Combine(dir, ".config/dotnet-tools.json")) then
        run dir "dotnet" [ "tool"; "restore" ]

    if File.Exists(Path.Combine(dir, "paket.lock")) then
        run dir "dotnet" [ "paket"; "restore" ]

    match optional entry "prepare" with
    | Some command ->
        let sentinel = Path.Combine(dir, value "prepareUnless")

        if not (File.Exists sentinel || Directory.Exists sentinel) then
            let args = command.EnumerateArray() |> Seq.map _.GetString() |> List.ofSeq

            match args with
            | program :: rest -> run dir program (rest |> List.map (fun p -> p.Replace("{repo}", root)))
            | [] -> failwith "Empty prepare command"
    | _ -> ()

    if optional entry "build" |> Option.forall _.GetBoolean() then
        let project = value "project"
        run dir "dotnet" [ "restore"; project ]

        run
            root
            "dotnet"
            [
                "build"
                Path.Combine(dir, project)
                "-c"
                "Debug"
                "--no-restore"
                "-v"
                "q"
                "-nologo"
            ]

let fetch root =
    stage "fetch and build corpus" {
        let! only = Opt.strings "--only"

        Proc.ofAsync (
            async {
                let corpusRoot = Path.GetFullPath("../ranvier-fsharp-corpus", root)
                Directory.CreateDirectory corpusRoot |> ignore

                use doc =
                    JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "corpus/corpus.json")))

                let failures = ResizeArray<string>()

                for entry in doc.RootElement.GetProperty("repos").EnumerateArray() do
                    let name = entry.GetProperty("name").GetString()

                    if
                        only.IsEmpty
                        || List.exists
                            (fun candidate -> String.Equals(candidate, name, StringComparison.OrdinalIgnoreCase))
                            only
                    then
                        try
                            prepareEntry root corpusRoot entry
                        with e ->
                            Console.Error.WriteLine(name + ": " + e.Message)
                            failures.Add name

                if failures.Count > 0 then
                    failwith ("Corpus incomplete: " + String.Join(", ", failures))
            }
        )
    }

let fsac root =
    let dir = Path.GetFullPath("../ranvier-fsharp-fsac", root)

    stage "prepare FsAutoComplete baseline" {
        let! commit =
            Opt.string "--commit" |> Opt.def "4c33a2a7223ea1a885c6bf91e92c7c967c524597"

        and! url =
            Opt.string "--url" |> Opt.def "https://github.com/ionide/FsAutoComplete.git"

        Proc.ofAsync (async { checkout root dir url commit })

        stage "build baseline" {
            workdir dir
            cmd $"dotnet tool restore"
            cmd $"dotnet build -c Release src/FsAutoComplete -f net10.0"

            Proc.ofAsync (
                async {
                    let dll =
                        Path.Combine(dir, "src/FsAutoComplete/bin/Release/net10.0/fsautocomplete.dll")

                    if not (File.Exists dll) then
                        failwith ("Missing baseline " + dll)
                }
            )
        }
    }

let prepare =
    stage "prepare compiler corpus" {
        let! dir =
            Arg.dir "directory" |> Arg.def (DirectoryInfo Environment.CurrentDirectory)

        Proc.ofAsync (async { prepareHuge dir.FullName })
    }
