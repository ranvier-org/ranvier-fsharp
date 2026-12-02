/// The harness the preview runs in: a small project under `<workspace folder>/.ionide/ranvier/preview/<project>-<hash>/`
/// that references the user's project and the preview host packages, so nothing is added to the user's project. The
/// extension builds and runs it. Every file is written only when its text differs, so an unchanged harness keeps its
/// build up to date.
module Ranvier.VSCode.PreviewHarness

open Fable.Core
open Fable.Core.JsInterop
open Vscode

module PP = Rfs.PreviewProtocol

/// The harness folder's name: the project file's name without its extension, a dash, and the first 8 hex digits of the
/// SHA-256 of the project file's full path (as the server gives it). The hash keeps two projects of one name apart.
let folderName (projectPath: string) : string =
    let slash = max (projectPath.LastIndexOf '/') (projectPath.LastIndexOf '\\')
    let file = projectPath.Substring(slash + 1)
    let dot = file.LastIndexOf '.'
    let stem = if dot > 0 then file.Substring(0, dot) else file

    let hash: string =
        emitJsExpr projectPath "require('node:crypto').createHash('sha256').update($0, 'utf8').digest('hex').slice(0, 8)"

    stem + "-" + hash

/// The version in a `<package id>/<version>` entry of the server's project, or "" without one
let private versionOf (entry: string) : string =
    if System.String.IsNullOrEmpty entry then
        ""
    else
        let slash = entry.IndexOf '/'
        if slash < 0 then "" else entry.Substring(slash + 1)

/// The table's row of a Ranvier.View entry, or null: `{ "hmr": ..., "preview": ... }`
let private rowOf (table: obj) (key: string) : obj =
    emitJsExpr (table, key) "($0 && $1 && Object.prototype.hasOwnProperty.call($0, $1) ? $0[$1] : null)"

let private field (row: obj) (name: string) : string =
    if isNull row then
        ""
    else
        let v: obj = row?(name)
        if isNull v then "" else string v

/// The versions of the host packages, in this order: `setting` (`ranvier.preview.hostVersion`) when it is not empty, as
/// the Hmr version; else the version of the Hmr the project already references; else the row of `table`
/// (`media/preview-hosts.json`) for the project's Ranvier.View. The preview package's version is the row's, and ""
/// when no row exists: the setting is never a preview version, and the harness then leaves out its own Preview
/// reference, so Hmr's dependency brings the Preview it was built with. A traced project (`Ranvier.View.Traced`) uses the row of its version, and the traced
/// packages. With no Hmr version to choose, the error says so.
let hostVersions
    (project: PP.Project)
    (setting: string)
    (table: obj)
    : Result<{| hmr: string; preview: string; traced: bool |}, string> =
    let view: string = project.ranvierView
    let traced = not (isNull view) && view.StartsWith "Ranvier.View.Traced/"

    let row =
        if System.String.IsNullOrEmpty view then
            null
        else
            let own = rowOf table view

            if isNull own && traced then
                rowOf table ("Ranvier.View/" + versionOf view)
            else
                own

    let rowHmr = field row "hmr"
    let rowPreview = field row "preview"
    let hmr: string = project.hmr
    let own = versionOf hmr

    let missing =
        let what = if System.String.IsNullOrEmpty view then "a project without Ranvier.View" else view
        Result.Error $"no preview host is known for {what}; set ranvier.preview.hostVersion"

    if setting <> "" then
        Result.Ok
            {| hmr = setting
               preview = rowPreview
               traced = traced |}
    elif own <> "" then
        Result.Ok {| hmr = own; preview = rowPreview; traced = traced |}
    elif rowHmr <> "" then
        Result.Ok {| hmr = rowHmr; preview = rowPreview; traced = traced |}
    else
        missing

/// The text as MSBuild reads an item's Include: `%` first, then the characters it would take as syntax
let private msbuildEscape (text: string) : string =
    text.Replace("%", "%25").Replace(";", "%3B").Replace("$", "%24").Replace("@", "%40").Replace("*", "%2A").Replace("?", "%3F")

let private escape (text: string) : string =
    text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;")

/// Writes `text` to the file unless it holds that text already; true when it wrote
let private putText (file: Uri) (text: string) : JS.Promise<bool> =
    emitJsExpr
        (Exports.workspace.fs, file, text)
        """Promise.resolve($0.readFile($1)).then(b => new TextDecoder().decode(b), () => null)
            .then(old => old === $2 ? false : Promise.resolve($0.writeFile($1, new TextEncoder().encode($2))).then(() => true))"""

let private makeFolder (folder: Uri) : JS.Promise<unit> =
    emitJsExpr (Exports.workspace.fs, folder) "Promise.resolve($0.createDirectory($1)).then(() => undefined)"

let private isolation = "<Project />\n"

let private packages =
    "<Project>\n  <PropertyGroup>\n    <ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally>\n  </PropertyGroup>\n</Project>\n"

let private program =
    "module Preview.Host.Program\n\n[<EntryPoint>]\nlet main argv = Ranvier.View.WebCore.Hmr.Dev.Preview argv\n"

/// The harness project. Its CopyProjectOutput target runs after Build and copies the previewed project's whole output
/// folder, subfolders included, into this project's, leaving the files already there: a ProjectReference copies the
/// assemblies and declared content, but not a file a target of the project wrote after its build (an extracted
/// stylesheet, for one), which a function that reads a file beside the assembly needs. The previewed project's
/// reference carries `RanvierPreview` metadata, which marks its output among the resolved references: MSBuild adds the
/// project's own project references there too, and their assemblies are in its output folder already.
let private projectText (project: PP.Project) (versions: {| hmr: string; preview: string; traced: bool |}) =
    let suffix = if versions.traced then ".Traced" else ""
    // With no preview version the Hmr package's own dependency brings the Preview it was built with
    let previewLine =
        if versions.preview = "" then
            ""
        else
            $"    <PackageReference Include=\"Ranvier.View.Preview{suffix}\" Version=\"{escape versions.preview}\" />"

    let lines =
        [ "<Project Sdk=\"Microsoft.NET.Sdk\">"
          "  <PropertyGroup>"
          "    <OutputType>Exe</OutputType>"
          $"    <TargetFramework>{escape project.targetFramework}</TargetFramework>"
          "    <GenerateDocumentationFile>false</GenerateDocumentationFile>"
          "    <SatelliteResourceLanguages>en</SatelliteResourceLanguages>"
          "  </PropertyGroup>"
          "  <ItemGroup>"
          "    <Compile Include=\"Program.fs\" />"
          "  </ItemGroup>"
          "  <ItemGroup>"
          $"    <ProjectReference Include=\"{escape (msbuildEscape project.path)}\" RanvierPreview=\"true\" />"
          $"    <PackageReference Include=\"Ranvier.View.WebCore.Hmr{suffix}\" Version=\"{escape versions.hmr}\" />"
          previewLine
          "  </ItemGroup>"
          "  <Target Name=\"CopyProjectOutput\" AfterTargets=\"Build\">"
          "    <ItemGroup>"
          "      <_PreviewedOutput Include=\"@(_ResolvedProjectReferencePaths)\" Condition=\"'%(_ResolvedProjectReferencePaths.RanvierPreview)' == 'true'\" />"
          "    </ItemGroup>"
          "    <PropertyGroup>"
          "      <_ProjectOutputDir>@(_PreviewedOutput->'%(RootDir)%(Directory)'->Distinct())</_ProjectOutputDir>"
          "      <_CopiedList>$(MSBuildProjectDirectory)/obj/preview-copied.txt</_CopiedList>"
          "    </PropertyGroup>"
          "    <Error Condition=\"'$(_ProjectOutputDir)' == ''\" Text=\"CopyProjectOutput: no item of _ResolvedProjectReferencePaths carries the previewed project's RanvierPreview metadata, so its output folder was not found. The preview harness needs it to copy the project's output files; the MSBuild or SDK version may have renamed the item.\" />"
          "    <Error Condition=\"$(_ProjectOutputDir.Contains(';'))\" Text=\"CopyProjectOutput: the previewed project has more than one output folder ($(_ProjectOutputDir)), so the preview harness cannot tell which to copy.\" />"
          "    <ReadLinesFromFile File=\"$(_CopiedList)\" Condition=\"Exists('$(_CopiedList)')\">"
          "      <Output TaskParameter=\"Lines\" ItemName=\"_PreviouslyCopied\" />"
          "    </ReadLinesFromFile>"
          "    <PropertyGroup>"
          "      <_Previous>|@(_PreviouslyCopied, '|')|</_Previous>"
          "    </PropertyGroup>"
          "    <ItemGroup>"
          "      <_ProjectOutputFile Include=\"$(_ProjectOutputDir)**\\*\" />"
          "      <_ProjectOutputNew Include=\"@(_ProjectOutputFile)\" Condition=\"!Exists('$(OutDir)%(RecursiveDir)%(Filename)%(Extension)')\" />"
          "      <_ProjectOutputOwned Include=\"@(_ProjectOutputFile)\" Condition=\"Exists('$(OutDir)%(RecursiveDir)%(Filename)%(Extension)') And $(_Previous.Contains('|%(RecursiveDir)%(Filename)%(Extension)|'))\" />"
          "    </ItemGroup>"
          "    <Copy SourceFiles=\"@(_ProjectOutputNew)\" DestinationFiles=\"@(_ProjectOutputNew->'$(OutDir)%(RecursiveDir)%(Filename)%(Extension)')\" />"
          "    <Copy SourceFiles=\"@(_ProjectOutputOwned)\" DestinationFiles=\"@(_ProjectOutputOwned->'$(OutDir)%(RecursiveDir)%(Filename)%(Extension)')\" SkipUnchangedFiles=\"true\" />"
          "    <ItemGroup>"
          "      <_Copied Include=\"@(_ProjectOutputNew->'%(RecursiveDir)%(Filename)%(Extension)')\" />"
          "      <_Copied Include=\"@(_ProjectOutputOwned->'%(RecursiveDir)%(Filename)%(Extension)')\" />"
          "    </ItemGroup>"
          "    <WriteLinesToFile File=\"$(_CopiedList)\" Lines=\"@(_Copied)\" Overwrite=\"true\" />"
          "  </Target>"
          "</Project>" ]

    (lines |> List.filter (fun l -> l <> "") |> String.concat "\n") + "\n"

/// Writes the harness for `project` under `root`'s `.ionide/ranvier/preview/`, only where a file's text differs, and
/// returns its folder
let write
    (root: Uri)
    (project: PP.Project)
    (versions: {| hmr: string; preview: string; traced: bool |})
    : JS.Promise<Uri> =
    let top = Uri.joinPath (root, [| ".ionide"; "ranvier"; "preview" |])
    let folder = Uri.joinPath (top, [| folderName project.path |])
    let at (name: string) = Uri.joinPath (folder, [| name |])

    promise {
        do! makeFolder folder
        let! _ = putText (Uri.joinPath (top, [| ".gitignore" |])) "*\n"
        let! _ = putText (at "Directory.Build.props") isolation
        let! _ = putText (at "Directory.Build.targets") isolation
        let! _ = putText (at "Directory.Packages.props") packages
        let! _ = putText (at "Preview.Host.fsproj") (projectText project versions)
        let! _ = putText (at "Program.fs") program
        return folder
    }

/// Writes `props/<key>.fs` in the harness folder; true when it wrote, false when the file held the text already
let writeProps (folder: Uri) (key: string) (text: string) : JS.Promise<bool> =
    let props = Uri.joinPath (folder, [| "props" |])

    promise {
        do! makeFolder props
        return! putText (Uri.joinPath (props, [| key + ".fs" |])) text
    }
