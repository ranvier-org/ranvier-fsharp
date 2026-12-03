module Ranvier.FSharp.Build.PackageChecks

open System
open System.IO
open System.IO.Compression
open System.Text
open System.Xml.Linq

type Versions =
    {
        Library: string
        Tool: string
        Agent: string
    }

type Spec =
    {
        Id: string
        Assembly: string
        Sibling: string option
        Ranvier: string option
        Extras: string list
        Targets: bool
        Traced: bool
        Tool: bool
    }

let private specs =
    let library id assembly sibling dependency extras targets traced =
        {
            Id = "Ranvier.FSharp." + id
            Assembly = assembly
            Sibling = sibling |> Option.map ((+) "Ranvier.FSharp.")
            Ranvier = dependency
            Extras = extras
            Targets = targets
            Traced = traced
            Tool = false
        }

    let tool id assembly =
        {
            Id = id
            Assembly = assembly
            Sibling = None
            Ranvier = None
            Extras = []
            Targets = false
            Traced = false
            Tool = true
        }

    [
        library "Lsp" "Rfs.Lsp" None None [] false false
        library
            "Projects"
            "Rfs.Projects"
            (Some "Lsp")
            None
            [
                "FSharp.Compiler.Service.dll"
                "FSharp.Compiler.Service.xml"
                "FSharp.DependencyManager.Nuget.dll"
                "FSharp.DependencyManager.Nuget.xml"
            ]
            false
            false
        for suffix in [ ""; ".Traced" ] do
            library
                ("Checker" + suffix)
                "Rfs.Checker"
                (Some "Projects")
                (Some("Ranvier" + suffix))
                []
                false
                (suffix <> "")

            library
                ("Server" + suffix)
                "Rfs.Server"
                (Some("Checker" + suffix))
                None
                [ "Rfs.Reactive.dll" ]
                true
                (suffix <> "")
        tool "Ranvier.AutoComplete" "ranvierautocomplete"
        tool "Ranvier.FSharp.Agent" "rfs"
    ]

let private marker =
    Array.concat
        [
            [| 1uy; 0uy; 12uy |]
            Encoding.UTF8.GetBytes("RanvierTrace")
            [| 4uy |]
            Encoding.UTF8.GetBytes("true")
            [| 0uy; 0uy |]
        ]

let private verifyArchive path spec version libraryVersion =
    let require ok message =
        if not ok then
            failwith (spec.Id + ": " + message)

    use zip = ZipFile.OpenRead path

    let entries =
        zip.Entries |> Seq.map (fun e -> e.FullName.Replace('\\', '/'), e) |> Map.ofSeq

    let exists name =
        require (entries.ContainsKey name) ("missing " + name)

    let read name =
        exists name
        use stream = entries[name].Open()
        use buffer = new MemoryStream()
        stream.CopyTo buffer
        buffer.ToArray()

    let traced name =
        let bytes = read name
        bytes.AsSpan().IndexOf(ReadOnlySpan<byte>(marker)) >= 0

    for name in [ "README.md"; "LICENSE"; "THIRD-PARTY-NOTICES.md" ] do
        exists name

    for name, words in
        [
            "README.md", [ "Ionide"; "FsAutoComplete" ]
            "THIRD-PARTY-NOTICES.md", [ "FsAutoComplete"; "Apache License" ]
        ] do
        let content = Encoding.UTF8.GetString(read name)

        for word in words do
            require (content.Contains(word: string)) (name + " missing " + word)

    let nuspec =
        entries
        |> Map.keys
        |> Seq.find (fun name -> name.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase))

    use stream = entries[nuspec].Open()
    let doc = XDocument.Load stream
    let ns = doc.Root.Name.Namespace
    let meta = doc.Root.Element(ns + "metadata")

    let attribute (name: string) (item: XElement) =
        item.Attribute(XName.Get name)
        |> Option.ofObj
        |> Option.map _.Value
        |> Option.defaultValue ""

    for field, expected in [ "id", spec.Id; "version", version; "license", "MIT"; "readme", "README.md" ] do
        let e = meta.Element(ns + field)
        require (not (isNull e) && e.Value = expected) ("wrong " + field + " metadata")

    require
        (attribute "url" (meta.Element(ns + "repository")) = "https://github.com/ranvier-org/ranvier-fsharp")
        "wrong repository URL"

    if spec.Tool then
        require
            (meta.Descendants(ns + "packageType")
             |> Seq.exists (fun x -> attribute "name" x = "DotnetTool"))
            "missing DotnetTool type"

        require (Seq.isEmpty (meta.Descendants(ns + "dependency"))) "tool declares NuGet dependencies"
        let prefix = "tools/net10.0/any/"

        for file in
            [
                "DotnetToolSettings.xml"
                spec.Assembly + ".dll"
                "FSharp.Compiler.Service.dll"
                "Rfs.Reactive.dll"
            ] do
            exists (prefix + file)

        require
            (not (entries.ContainsKey(prefix + "Microsoft.NET.StringTools.dll")))
            "bundled Microsoft.NET.StringTools.dll"

        if spec.Id = "Ranvier.AutoComplete" then
            exists (prefix + "FSharp.DependencyManager.Nuget.dll")
        else
            exists (prefix + "ModelContextProtocol.Core.dll")
            exists (prefix + "Ranvier.Terminal.dll")

        for file in [ "Rfs.Checker.dll"; "Rfs.Server.dll" ] do
            require (not (traced (prefix + file))) ("traced tool payload " + file)
    else
        let prefix = "lib/net10.0/"

        for file in spec.Assembly + ".dll" :: (spec.Assembly + ".xml") :: spec.Extras do
            exists (prefix + file)

        if spec.Targets then
            for folder in [ "build/"; "buildTransitive/" ] do
                exists (folder + spec.Id + ".targets")

        let deps =
            meta.Descendants(ns + "group")
            |> Seq.filter (fun x -> attribute "targetFramework" x = "net10.0")
            |> Seq.collect _.Elements(ns + "dependency")
            |> Seq.map (fun x -> attribute "id" x, x)
            |> Map.ofSeq

        require
            (deps.ContainsKey "FSharp.Core"
             && attribute "exclude" deps["FSharp.Core"] <> "All")
            "missing FSharp.Core"

        for forbidden in [ "Microsoft.Build"; "Microsoft.NET.StringTools" ] do
            require (not (deps.ContainsKey forbidden)) ("unexpected dependency " + forbidden)

        spec.Sibling
        |> Option.iter (fun id ->
            require
                (deps.ContainsKey id && attribute "version" deps[id] = "[" + libraryVersion + "]")
                ("wrong sibling range on " + id))

        spec.Ranvier
        |> Option.iter (fun id ->
            let other = if id = "Ranvier" then "Ranvier.Traced" else "Ranvier"
            require (deps.ContainsKey id && not (deps.ContainsKey other)) ("wrong Ranvier variant for " + id))

        require (traced (prefix + spec.Assembly + ".dll") = spec.Traced) "wrong RanvierTrace assembly marker"

let archives folder (versions: Versions) toolOnly agentOnly =
    let chosen =
        specs
        |> List.choose (fun spec ->
            let version =
                match spec.Id with
                | "Ranvier.AutoComplete" -> versions.Tool
                | "Ranvier.FSharp.Agent" -> versions.Agent
                | _ -> versions.Library

            if
                toolOnly && spec.Id <> "Ranvier.AutoComplete"
                || agentOnly && spec.Id <> "Ranvier.FSharp.Agent"
            then
                None
            else
                Some(spec.Id + "." + version + ".nupkg", spec, version))

    let expected = chosen |> Seq.map (fun (name, _, _) -> name) |> Set.ofSeq

    let actual =
        Directory.EnumerateFiles(folder, "*.nupkg")
        |> Seq.map Path.GetFileName
        |> Set.ofSeq

    if actual <> expected then
        failwith (
            "Unexpected package set in "
            + folder
            + ". Expected "
            + String.Join(", ", expected)
            + ", found "
            + String.Join(", ", actual)
        )

    for name, spec, version in chosen do
        verifyArchive (Path.Combine(folder, name)) spec version versions.Library
