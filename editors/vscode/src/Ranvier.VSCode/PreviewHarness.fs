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

/// The versions of the host packages the harness references: Hmr's and Preview's ("" to leave the Preview reference to
/// Hmr's dependency), whether they are the traced packages, and a note for the log ("" for none)
type Versions =
    {| hmr: string
       preview: string
       traced: bool
       note: string |}

/// The package id and the version of a `<package id>/<version>` entry of the server's project, or ("", "") without one
let private partsOf (entry: string) : string * string =
    if System.String.IsNullOrEmpty entry then
        "", ""
    else
        let slash = entry.IndexOf '/'
        if slash < 0 then entry, "" else entry.Substring(0, slash), entry.Substring(slash + 1)

let private versionOf (entry: string) : string = snd (partsOf entry)

/// The numbers of a version, its prerelease and build parts left out: [0; 2; 0] for "0.2.0-local.1"
let private numbers (version: string) : int list =
    let core = version.Split([| '-'; '+' |]).[0]

    [ for part in core.Split '.' ->
          match System.Int32.TryParse part with
          | true, n -> n
          | _ -> 0 ]

/// Compares two versions by their numbers, a missing number counting as 0
let private compareVersions (a: string) (b: string) : int =
    let split (l: int list) =
        match l with
        | head :: tail -> head, tail
        | [] -> 0, []

    let rec go (x: int list) (y: int list) =
        match x, y with
        | [], [] -> 0
        | _ ->
            let hx, tx = split x
            let hy, ty = split y
            let c = compare hx hy
            if c <> 0 then c else go tx ty

    go (numbers a) (numbers b)

/// The table's keys
let private keysOf (table: obj) : string[] =
    if isNull table then [||] else emitJsExpr table "Object.keys($0)"

/// The table's row of a Ranvier.View entry, or null: `{ "hmr": ..., "preview": ... }`
let private rowOf (table: obj) (key: string) : obj =
    emitJsExpr (table, key) "($0 && $1 && Object.prototype.hasOwnProperty.call($0, $1) ? $0[$1] : null)"

let private field (row: obj) (name: string) : string =
    if isNull row then
        ""
    else
        let v: obj = row?(name)
        if isNull v then "" else string v

/// The key of the row for the Ranvier.View entry `view` (`Ranvier.View/<version>`, or `Ranvier.View.Traced/<version>`,
/// which takes the untraced row of its version), and whether it is the row of another version: its own, else the
/// nearest lower `Ranvier.View/` row of the same major and minor version. None without one.
let private rowKeyOf (table: obj) (view: string) : (string * bool) option =
    let version = versionOf view
    let untraced = "Ranvier.View/" + version

    if not (isNull (rowOf table view)) then
        Some(view, false)
    elif not (isNull (rowOf table untraced)) then
        Some(untraced, false)
    else
        let wanted = numbers version
        let majorMinor (n: int list) = List.truncate 2 (n @ [ 0; 0 ])

        keysOf table
        |> Array.filter (fun key ->
            key.StartsWith "Ranvier.View/"
            && majorMinor (numbers (versionOf key)) = majorMinor wanted
            && compareVersions (versionOf key) version <= 0)
        |> Array.sortWith (fun a b -> compareVersions (versionOf a) (versionOf b))
        |> Array.tryLast
        |> Option.map (fun key -> key, true)

/// The first Ranvier.View.WebCore.Hmr with a preview mode. The table's rows can name a later one: an Hmr from this one
/// on, from the project or the setting, still previews.
[<Literal>]
let FirstPreviewHmr = "0.2.0"

/// The first Ranvier.View a preview host runs with: every Ranvier.View.WebCore.Hmr with a preview mode, from
/// FirstPreviewHmr on, depends on Ranvier.View 0.9.0 or later, so no host or setting previews an earlier one
[<Literal>]
let FirstPreviewView = "0.9.0"

/// The first Ranvier.View.WebCore.Hmr whose preview host takes `-panel`, and paints frames for the panel instead of a window
[<Literal>]
let FirstPanelHmr = "0.5.0"

/// Whether the preview host of Hmr `hmr` takes `-panel`
let panelHost (hmr: string) : bool = compareVersions hmr FirstPanelHmr >= 0

/// The oldest .NET the host packages target: Ranvier.View.WebCore.Hmr 0.2.0 and 0.3.0 target net10.0 alone
[<Literal>]
let MinimumNet = 10

/// The versions of the host packages, in this order: `setting` (`ranvier.preview.hostVersion`) when it is not empty, as
/// the Hmr version; else the version of the Hmr the project already references; else the row of `table`
/// (`media/preview-hosts.json`) for the project's Ranvier.View. A Ranvier.View with no row of its own takes the
/// nearest lower row of its major and minor version, and the note says which. The preview package's version is the
/// row's only beside the row's Hmr: with another Hmr, or no row, it is "", and the harness leaves out its own Preview
/// reference, so Hmr's dependency brings the Preview it was built with. A traced project (`Ranvier.View.Traced`) uses
/// the row of its version, and the traced packages.
/// <remarks>
/// An Hmr older than FirstPreviewHmr, from the project or the setting, is an error that names it and that minimum, as
/// is the lack of any Hmr version to choose: for a Ranvier.View before FirstPreviewView the error names that minimum,
/// and for a later one with no row, the setting.
/// </remarks>
let hostVersions (project: PP.Project) (setting: string) (table: obj) : Result<Versions, string> =
    let view: string = project.ranvierView
    let traced = not (isNull view) && view.StartsWith "Ranvier.View.Traced/"

    let rowKey =
        if System.String.IsNullOrEmpty view then None else rowKeyOf table view

    let row =
        match rowKey with
        | Some(key, _) -> rowOf table key
        | None -> null

    let note =
        match rowKey with
        | Some(key, true) -> $"no preview host is listed for {view}, so the one for {key} is used"
        | _ -> ""

    let rowHmr = field row "hmr"
    let minimum = FirstPreviewHmr
    let tooOld (version: string) = compareVersions version minimum < 0
    let ownId, own = partsOf project.hmr

    let chosen (hmr: string) =
        Result.Ok
            {| hmr = hmr
               preview = (if hmr = rowHmr then field row "preview" else "")
               traced = traced
               note = note |}

    if setting <> "" then
        if tooOld setting then
            Result.Error
                $"ranvier.preview.hostVersion is {setting}, a Ranvier.View.WebCore.Hmr with no preview mode; set it to {minimum} or later, or clear it"
        else
            chosen setting
    elif own <> "" then
        if tooOld own then
            Result.Error
                $"the project references {ownId} {own}, which has no preview mode; update it to {minimum} or later, or set ranvier.preview.hostVersion"
        else
            chosen own
    elif rowHmr <> "" then
        chosen rowHmr
    else
        let viewId, viewVersion = partsOf view

        if viewVersion <> "" && compareVersions viewVersion FirstPreviewView < 0 then
            Result.Error
                $"the component preview needs Ranvier.View {FirstPreviewView} or later; this project uses {viewId} {viewVersion}"
        else
            let what = if System.String.IsNullOrEmpty view then "a project without Ranvier.View" else view
            Result.Error $"no preview host is known for {what}; set ranvier.preview.hostVersion"

/// The last Hmr whose preview host takes the sources as the build compiled them, so it misses a save made after the
/// build read a source and before the host is ready. Later hosts (0.3.0 on) compare each source with the checksum the
/// build's PDB holds for it, and reload one saved after the project compiled; a save while it compiles is missed.
[<Literal>]
let LastWithoutDriftCheck = "0.2.0"

/// Whether the preview host of Hmr `hmr` reloads, once it is ready, a source saved after the project compiled: during
/// the rest of the harness's build, the host's start or its warm-up
let catchesEarlySaves (hmr: string) : bool =
    compareVersions hmr LastWithoutDriftCheck > 0

/// Why the project's target framework cannot run the preview host, or None when it can: the harness targets the
/// project's framework, which must be .NET 10 or later. The server gives "" for a project with no .NET framework.
let frameworkProblem (project: PP.Project) : string option =
    let tfm = if isNull project.targetFramework then "" else project.targetFramework

    let major: int =
        emitJsExpr tfm "(m => m ? Number(m[1]) : -1)(/^net(\\d+)\\.\\d+(-[A-Za-z0-9.]+)?$/.exec($0))"

    if major >= MinimumNet then
        None
    elif tfm = "" then
        Some
            $"the preview needs a project that targets .NET {MinimumNet} or later, and {project.name} targets no .NET the F# language server knows (a netstandard or .NET Framework project cannot be previewed)"
    else
        Some $"the preview needs a project that targets .NET {MinimumNet} or later; {project.name} targets {tfm}"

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

/// Whether `file` is a file on disk
let isFile (file: Uri) : JS.Promise<bool> =
    emitJsExpr (Exports.workspace.fs, file) "Promise.resolve($0.stat($1)).then(s => (s.type & 1) !== 0, () => false)"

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
let private projectText (project: PP.Project) (versions: Versions) =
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
    (versions: Versions)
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

/// Why the component key cannot name its props file, `props/<key>.fs`, or None when it can: a backticked identifier can
/// hold a path separator, `..`, or a character a file name cannot hold on Windows (`<>:"|?*` and the control
/// characters), and the file must stay in `props/`
let keyProblem (key: string) : string option =
    if System.String.IsNullOrEmpty key then
        Some "it is empty"
    elif key |> Seq.exists (fun c -> c = '/' || c = '\\') then
        Some "it holds a path separator"
    elif key.Contains ".." then
        Some "it holds '..'"
    elif key |> Seq.exists (fun c -> c < ' ' || "<>:\"|?*".IndexOf c >= 0) then
        Some "it holds a character a file name cannot hold"
    else
        None

/// The props file of the component `key` in the harness `folder`: `props/<key>.fs`
let propsUri (folder: Uri) (key: string) : Uri =
    Uri.joinPath (folder, [| "props"; key + ".fs" |])

/// Writes `props/<key>.fs` in the harness folder; true when it wrote, false when the file held the text already
let writeProps (folder: Uri) (key: string) (text: string) : JS.Promise<bool> =
    let props = Uri.joinPath (folder, [| "props" |])

    promise {
        do! makeFolder props
        return! putText (Uri.joinPath (props, [| key + ".fs" |])) text
    }
