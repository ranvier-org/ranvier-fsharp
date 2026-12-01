module Rfs.Agent.Tests.SemanticEngineTests

open System
open System.IO
open System.Text.Json.Nodes
open System.Threading
open System.Threading.Tasks
open Expecto
open Rfs.Agent
open Rfs.Harness

let private findRepoRoot () =
    let rec walk (dir: DirectoryInfo) =
        if isNull dir then
            failtest "Could not locate RanvierFSharp.slnx from AppContext.BaseDirectory."
        elif File.Exists(Path.Combine(dir.FullName, "RanvierFSharp.slnx")) then
            dir.FullName
        else
            walk dir.Parent

    walk (DirectoryInfo AppContext.BaseDirectory)

let private copyMultiTemp () =
    let repoRoot = findRepoRoot ()
    let multiDir = Path.Combine(repoRoot, "tests", "fixtures", "Multi")
    let tempRoot = Path.Combine(Path.GetTempPath(), "rfs-agent-se-" + Guid.NewGuid().ToString("N").Substring(0, 8))
    Directory.CreateDirectory tempRoot |> ignore
    Directory.CreateDirectory(Path.Combine(tempRoot, ".git")) |> ignore

    File.Copy(Path.Combine(repoRoot, "global.json"), Path.Combine(tempRoot, "global.json"))

    for cfg in [ "Directory.Build.props"; "Directory.Packages.props" ] do
        File.Copy(Path.Combine(multiDir, cfg), Path.Combine(tempRoot, cfg))

    for sub in [ "Lib"; "App" ] do
        let srcDir = Path.Combine(multiDir, sub)
        let dstDir = Path.Combine(tempRoot, sub)
        Directory.CreateDirectory dstDir |> ignore

        for f in Directory.GetFiles srcDir do
            File.Copy(f, Path.Combine(dstDir, Path.GetFileName f))

    tempRoot

/// A workspace whose only project targets a framework no installed SDK supports, so it fails to load on every machine.
let private unloadableWorkspace () =
    let tempRoot = Path.Combine(Path.GetTempPath(), "rfs-agent-bad-" + Guid.NewGuid().ToString("N").Substring(0, 8))
    Directory.CreateDirectory tempRoot |> ignore
    Directory.CreateDirectory(Path.Combine(tempRoot, ".git")) |> ignore

    File.WriteAllText(
        Path.Combine(tempRoot, "Bad.fsproj"),
        """<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net99.0</TargetFramework>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="Program.fs" />
  </ItemGroup>
</Project>
"""
    )

    File.WriteAllText(Path.Combine(tempRoot, "Program.fs"), "let x: int = \"not an int\"\nprintfn \"%d\" x\n")
    tempRoot

let private emptyWorkspace () =
    let tempRoot = Path.Combine(Path.GetTempPath(), "rfs-agent-empty-" + Guid.NewGuid().ToString("N").Substring(0, 8))
    Directory.CreateDirectory tempRoot |> ignore
    Directory.CreateDirectory(Path.Combine(tempRoot, ".git")) |> ignore
    tempRoot

let private deleteTemp (dir: string) =
    try
        if Directory.Exists dir then
            Directory.Delete(dir, true)
    with _ ->
        ()

let private defaultOptions: Ionide.LanguageServerProtocol.Types.FormattingOptions =
    { TabSize = 4u
      InsertSpaces = true
      TrimTrailingWhitespace = None
      InsertFinalNewline = None
      TrimFinalNewlines = None }

/// A stand-in for Fantomas that formats the one thing the tests append
let private fakeFormatter: Rfs.Server.Formatting.FormattingRunner =
    fun _ text _ _ _ -> Task.FromResult(Some(text.Replace("let  y=1", "let y = 1")))

[<Tests>]
let tests =
    testSequenced (
        testList "SemanticEngine" [
            testTask "disk sync catches cross-project errors, promotes edited files, and runs symbol/refs/rename" {
                let root = copyMultiTemp ()

                try
                    let appProj = Path.Combine(root, "App", "App.fsproj")
                    let libFs = Path.Combine(root, "Lib", "Lib.fs")
                    let useFs = Path.Combine(root, "App", "Use.fs")
                    Fixtures.build appProj

                    let engine = new SemanticEngine(root)

                    try
                        do! engine.EnsureLoadedAsync()

                        // 1. Clean baseline check
                        match! engine.CheckAsync(None, None, "warning", true, CancellationToken.None) with
                        | Error e -> failtest $"Expected clean check, got Error: {e}"
                        | Ok txt ->
                            Expect.stringStarts txt "0 errors, 0 warnings (checked 2 project(s), " "clean baseline"
                            Expect.stringContains txt "file(s), the rest unchanged)" "says what was rechecked"

                        // 2. Break Lib.f signature on disk -> downstream App/Use.fs error surfaced immediately
                        let origLib = File.ReadAllText libFs
                        let brokenLib = origLib.Replace("let f (x: int) : int = x + 1", "let f (x: string) : int = x.Length")
                        Expect.notEqual brokenLib origLib "signature replacement applied"
                        File.WriteAllText(libFs, brokenLib)

                        match! engine.CheckAsync(Some libFs, None, "error", true, CancellationToken.None) with
                        | Error e -> failtest $"CheckAsync failed: {e}"
                        | Ok txt ->
                            Expect.stringContains txt "Use.fs" "reports downstream error in Use.fs"
                            Expect.stringContains txt "error FS0001" "reports type mismatch FS0001"

                        // 3. Restore Lib.fs and confirm recovery + declaration-incremental promotion on body edit
                        File.WriteAllText(libFs, origLib)

                        match! engine.CheckAsync(Some useFs, None, "warning", true, CancellationToken.None) with
                        | Error e -> failtest $"Restore check failed: {e}"
                        | Ok txt -> Expect.stringContains txt "0 errors" "restored clean"

                        let origUse = File.ReadAllText useFs
                        let editedUse1 = origUse.Replace("let w = y + 1", "let w = y + 10")
                        File.WriteAllText(useFs, editedUse1)

                        match! engine.CheckAsync(Some useFs, None, "warning", true, CancellationToken.None) with
                        | Error e -> failtest $"Body edit 1 check failed: {e}"
                        | Ok txt -> Expect.stringContains txt "0 errors" "edit 1 clean"

                        let editedUse2 = editedUse1.Replace("let w = y + 10", "let w = y + 20")
                        File.WriteAllText(useFs, editedUse2)

                        match! engine.CheckAsync(Some useFs, None, "warning", true, CancellationToken.None) with
                        | Error e -> failtest $"Body edit 2 check failed: {e}"
                        | Ok txt -> Expect.stringContains txt "0 errors" "edit 2 clean"

                        let! (status: JsonObject) = engine.StatusJson(false, 1234)
                        let promoted = status["promotedFiles"].GetValue<int>()
                        let declChecks = status["declCheckedCount"].GetValue<int64>()
                        Expect.isGreaterThanOrEqual promoted 1 "edited files promoted to declaration checking"
                        Expect.isGreaterThan declChecks 0L "declaration-level checks recorded"

                        // 4. Symbol inspection
                        match! engine.SymbolAsync(useFs, 11, None, Some "shapeOf", CancellationToken.None) with
                        | Error e -> failtest $"SymbolAsync failed: {e}"
                        | Ok txt ->
                            Expect.stringContains txt "unit -> Lib.Shapes.Shape" "exact inferred signature"
                            Expect.stringContains txt "Lib.fs" "definition points to Lib.fs"

                        // 5. Cross-project references
                        match! engine.ReferencesAsync(libFs, 9, None, Some "f", "all", 50, CancellationToken.None) with
                        | Error e -> failtest $"ReferencesAsync failed: {e}"
                        | Ok txt ->
                            Expect.stringContains txt "Lib.fs" "includes definition in Lib.fs"
                            Expect.stringContains txt "Use.fs" "includes cross-project use in Use.fs"

                        // 6. Workspace symbol search
                        match! engine.SearchAsync(Some "shapeOf", None, 20, CancellationToken.None) with
                        | Error e -> failtest $"SearchAsync failed: {e}"
                        | Ok txt -> Expect.stringContains txt "shapeOf" "finds shapeOf in workspace symbols"

                        // 7. Semantic multi-file rename & clean verification
                        match! engine.RenameAsync(libFs, 13, "makeShape", None, Some "shapeOf", true, CancellationToken.None) with
                        | Error e -> failtest $"RenameAsync failed: {e}"
                        | Ok txt ->
                            Expect.stringContains txt "0 compiler error(s)" "rename leaves 0 errors"
                            Expect.stringContains (File.ReadAllText libFs) "makeShape" "Lib.fs updated"
                            Expect.stringContains (File.ReadAllText useFs) "makeShape" "Use.fs updated"
                    finally
                        (engine :> IDisposable).Dispose()
                finally
                    deleteTemp root
            }

            testTask "explicit reload resolves a newly restored dependency in a loaded project" {
                let root = copyMultiTemp ()
                try
                    let project = Path.Combine(root, "App", "App.fsproj")
                    let xml = File.ReadAllText project
                    Fixtures.build project
                    File.WriteAllText(project, xml.Replace("""<ProjectReference Include="..\Lib\Lib.fsproj" />""", ""))
                    let engine = new SemanticEngine(root)
                    try
                        match! engine.CheckAsync(None, None, "error", true, CancellationToken.None) with
                        | Ok report -> Expect.stringContains report "error FS0039" "missing library is diagnosed"
                        | Error e -> failtest e

                        File.WriteAllText(project, xml)
                        Fixtures.build project
                        let! _ = engine.StatusJson(true, 1234)
                        match! engine.CheckAsync(None, None, "warning", true, CancellationToken.None) with
                        | Ok report -> Expect.stringStarts report "0 errors, 0 warnings (checked 2 project(s)" "reload acquired the reference"
                        | Error e -> failtest e
                    finally
                        (engine :> IDisposable).Dispose()
                finally
                    deleteTemp root
            }

            testTask "ordinary checks follow solution membership and wildcard source additions" {
                let root = copyMultiTemp ()
                try
                    let solution = Path.Combine(root, "Example.slnx")
                    let project = Path.Combine(root, "App", "App.fsproj")
                    let writeSolution projects = File.WriteAllText(solution, "<Solution>" + projects + "</Solution>")
                    let lib = """<Project Path="Lib/Lib.fsproj" />"""
                    let app = """<Project Path="App/App.fsproj" />"""
                    let xml = File.ReadAllText project
                    let includeUse = """<Compile Include="Use.fs" />"""
                    let includePages = """<Compile Include="Pages/**/*.fs" />"""
                    File.WriteAllText(project, xml.Replace(includeUse, includeUse + includePages))
                    Fixtures.build project
                    writeSolution lib
                    let engine = new SemanticEngine(root)
                    let expect text =
                        task {
                            match! engine.CheckAsync(None, None, "warning", true, CancellationToken.None) with
                            | Ok report -> Expect.stringContains report text "disk membership reflected by a workspace check"
                            | Error e -> failtest e
                        }
                    try
                        do! expect "0 errors, 0 warnings (checked 1 project(s)"
                        writeSolution (lib + app)
                        do! expect "0 errors, 0 warnings (checked 2 project(s)"
                        let pages = Directory.CreateDirectory(Path.Combine(root, "App", "Pages", "Nested"))
                        let source = Path.Combine(pages.FullName, "New.fs")
                        File.WriteAllText(source, "module App.New\nlet n: int = false\n")
                        do! expect "error FS0001"
                        File.WriteAllText(source, "module App.New\nlet n: int = 1\n")
                        do! expect "0 errors, 0 warnings (checked 2 project(s)"
                        File.Delete source
                        do! expect "0 errors, 0 warnings (checked 2 project(s)"
                        let explicitSource = Path.Combine(root, "App", "Explicit.fs")
                        File.WriteAllText(explicitSource, "module App.Explicit\nlet value: int = false\n")
                        do! expect "0 errors, 0 warnings (checked 2 project(s)"
                        let withExplicit = File.ReadAllText(project).Replace(includePages, """<Compile Include="Explicit.fs" />""")
                        File.WriteAllText(project, withExplicit)
                        do! expect "error FS0001"
                        writeSolution lib
                        do! expect "0 errors, 0 warnings (checked 1 project(s)"
                    finally
                        (engine :> IDisposable).Dispose()
                finally
                    deleteTemp root
            }

            testTask "a project that fails to load makes check incomplete, never a pass" {
                let root = unloadableWorkspace ()

                try
                    let engine = new SemanticEngine(root)

                    try
                        match! engine.CheckAsync(None, None, "warning", true, CancellationToken.None) with
                        | Error e -> failtest $"Expected an incomplete report, got Error: {e}"
                        | Ok(txt: string) ->
                            let lines: string[] = txt.Replace("\r\n", "\n").Split('\n')
                            let summary: string = Array.last lines
                            Expect.isFalse (summary.StartsWith "0 errors") $"summary must not read as a pass: {summary}"
                            Expect.stringStarts summary "incomplete: 1 project(s) failed to load" "summary leads with the failure"
                            Expect.stringContains txt "project-load-failed Bad.fsproj" "names the project"

                            for line in lines do
                                Expect.isLessThan line.Length 700 "every line stays readable"
                    finally
                        (engine :> IDisposable).Dispose()
                finally
                    deleteTemp root
            }

            testTask "a workspace without projects is an error, not a pass" {
                let root = emptyWorkspace ()

                try
                    let engine = new SemanticEngine(root)

                    try
                        match! engine.CheckAsync(None, None, "warning", true, CancellationToken.None) with
                        | Ok txt -> failtest $"Expected an error for an empty workspace, got: {txt}"
                        | Error e -> Expect.stringContains e "No F# project" "says what is missing"
                    finally
                        (engine :> IDisposable).Dispose()
                finally
                    deleteTemp root
            }

            testTask "fix lists the code actions at a line and applies one" {
                let root = copyMultiTemp ()

                try
                    let appProj = Path.Combine(root, "App", "App.fsproj")
                    let useFs = Path.Combine(root, "App", "Use.fs")
                    Fixtures.build appProj
                    let orig = File.ReadAllText useFs
                    File.WriteAllText(useFs, orig.Replace("open Lib.Api", "open Lib.Api\nopen System.Text"), System.Text.UTF8Encoding(true))
                    let line = (File.ReadAllLines useFs |> Array.findIndex (fun l -> l = "open System.Text")) + 1
                    let engine = new SemanticEngine(root)

                    try
                        do! engine.EnsureLoadedAsync()

                        let! listing =
                            task {
                                match! engine.FixAsync(useFs, line, None, None, None, CancellationToken.None) with
                                | Ok txt -> return txt
                                | Error e -> return failtest $"FixAsync failed: {e}"
                            }

                        printfn "rfs fix listing:\n%s" listing
                        let lines = listing.Replace("\r\n", "\n").Split('\n')
                        let idx = lines |> Array.findIndex (fun l -> l.Contains "unused")
                        Expect.stringContains lines[idx] "edit(s) in" "the listing counts edits and names files"
                        Expect.stringStarts lines[idx] $"{idx + 1}. [" "numbered with a kind"

                        match! engine.FixAsync(useFs, line, None, None, Some(string (idx + 1)), CancellationToken.None) with
                        | Error e -> failtest $"apply failed: {e}"
                        | Ok txt -> Expect.stringContains txt "0 compiler error(s)" "the re-check has 0 errors"

                        Expect.isFalse ((File.ReadAllText useFs).Contains "open System.Text") "the unused open is removed"
                        Expect.equal (File.ReadAllBytes useFs |> Array.take 3) [| 0xEFuy; 0xBBuy; 0xBFuy |] "the BOM survives the fix"
                    finally
                        (engine :> IDisposable).Dispose()
                finally
                    deleteTemp root
            }

            testTask "types lists the inferred types of a file" {
                let root = copyMultiTemp ()

                try
                    let appProj = Path.Combine(root, "App", "App.fsproj")
                    let libFs = Path.Combine(root, "Lib", "Lib.fs")
                    Fixtures.build appProj
                    File.AppendAllText(libFs, "\nlet total = 1 + 2\n")
                    let engine = new SemanticEngine(root)

                    try
                        do! engine.EnsureLoadedAsync()

                        match! engine.TypesAsync(libFs, None, CancellationToken.None) with
                        | Error e -> failtest $"TypesAsync failed: {e}"
                        | Ok txt ->
                            printfn "rfs types:\n%s" txt
                            let rows = txt.Replace("\r\n", "\n").Split('\n')
                            Expect.isTrue (rows |> Array.exists (fun r -> System.Text.RegularExpressions.Regex.IsMatch(r, @"^\d+:5 total: int$"))) "a row for total: int at the start of the name"
                    finally
                        (engine :> IDisposable).Dispose()
                finally
                    deleteTemp root
            }

            testTask "refs walks the type hierarchy down to subtypes and up to supertypes" {
                let root = copyMultiTemp ()

                try
                    let appProj = Path.Combine(root, "App", "App.fsproj")
                    let libFs = Path.Combine(root, "Lib", "Lib.fs")
                    Fixtures.build appProj

                    File.AppendAllText(
                        libFs,
                        "\ntype IShape =\n    abstract Area: float\n\ntype Square(side: float) =\n    interface IShape with\n        member _.Area = side * side\n"
                    )

                    let lineOf (prefix: string) = (File.ReadAllLines libFs |> Array.findIndex (fun l -> l.StartsWith prefix)) + 1
                    let engine = new SemanticEngine(root)

                    try
                        do! engine.EnsureLoadedAsync()

                        let run (line: int) (symbol: string) (mode: string) =
                            task {
                                match! engine.ReferencesAsync(libFs, line, None, Some symbol, mode, 100, CancellationToken.None) with
                                | Ok txt -> return txt
                                | Error e -> return failtest $"{mode} failed: {e}"
                            }

                        let! subs = run (lineOf "type IShape") "IShape" "subtypes"
                        printfn "rfs refs --subtypes:\n%s" subs
                        Expect.stringContains subs "Square" "the subtypes of IShape list Square"
                        Expect.stringContains subs "1 subtype of IShape" "one subtype is singular"

                        let! supers = run (lineOf "type Square") "Square" "supertypes"
                        printfn "rfs refs --supertypes:\n%s" supers
                        Expect.stringContains supers "IShape" "the supertypes of Square list IShape"
                    finally
                        (engine :> IDisposable).Dispose()
                finally
                    deleteTemp root
            }

            testTask "format --check says a file would change and leaves it alone, and format rewrites it" {
                let fantomasFound =
                    task {
                        let options: Ionide.LanguageServerProtocol.Types.FormattingOptions =
                            { TabSize = 4u
                              InsertSpaces = true
                              TrimTrailingWhitespace = None
                              InsertFinalNewline = None
                              TrimFinalNewlines = None }

                        let probe = Path.Combine(Path.GetTempPath(), "rfs-fantomas-probe.fs")
                        let! res = Rfs.Server.Formatting.defaultRunner probe "module P\nlet  x=1\n" false options CancellationToken.None
                        return res.IsSome
                    }

                if not (fantomasFound.GetAwaiter().GetResult()) then
                    skiptest "no Fantomas resolves on this machine"
                else
                    let root = copyMultiTemp ()

                    try
                        let appProj = Path.Combine(root, "App", "App.fsproj")
                        let libFs = Path.Combine(root, "Lib", "Lib.fs")
                        Fixtures.build appProj
                        File.AppendAllText(libFs, "\nlet  y=1\n")
                        let before = File.ReadAllBytes libFs
                        let engine = new SemanticEngine(root)

                        try
                            do! engine.EnsureLoadedAsync()

                            match! engine.FormatAsync(libFs, None, true, CancellationToken.None) with
                            | Error e -> failtest $"format --check failed: {e}"
                            | Ok txt ->
                                printfn "rfs format --check: %s" txt
                                Expect.stringContains txt "would change" "reports the change"

                            Expect.equal (File.ReadAllBytes libFs) before "--check leaves the bytes unchanged"

                            match! engine.FormatAsync(libFs, None, false, CancellationToken.None) with
                            | Error e -> failtest $"format failed: {e}"
                            | Ok txt ->
                                printfn "rfs format: %s" txt
                                Expect.stringContains txt "edit(s)" "counts the edits"

                            Expect.isTrue ((File.ReadAllText libFs).Contains "let y = 1") "the file is formatted on disk"

                            match! engine.FormatAsync(libFs, None, true, CancellationToken.None) with
                            | Error e -> failtest $"second --check failed: {e}"
                            | Ok txt -> Expect.stringContains txt "is formatted" "a formatted file passes --check"
                        finally
                            (engine :> IDisposable).Dispose()
                    finally
                        deleteTemp root
            }

            testTask "format and fix write nothing when the file changed on disk while rfs worked" {
                let root = copyMultiTemp ()

                try
                    let appProj = Path.Combine(root, "App", "App.fsproj")
                    let libFs = Path.Combine(root, "Lib", "Lib.fs")
                    let useFs = Path.Combine(root, "App", "Use.fs")
                    Fixtures.build appProj
                    File.AppendAllText(libFs, "\nlet  y=1\n")
                    File.WriteAllText(useFs, (File.ReadAllText useFs).Replace("open Lib.Api", "open Lib.Api\nopen System.Text"))
                    let engine = new SemanticEngine(root)

                    try
                        do! engine.EnsureLoadedAsync()
                        engine.UseFormatRunner(Some fakeFormatter)

                        let touch (path: string) () = File.AppendAllText(path, "\n// typed by someone else\n")

                        let libEdited = File.ReadAllText libFs + "\n// typed by someone else\n"
                        engine.SetBeforeWrite(touch libFs)

                        match! engine.FormatAsync(libFs, None, false, CancellationToken.None) with
                        | Ok txt -> failtest $"format wrote over a changed file: {txt}"
                        | Error e ->
                            printfn "rfs format: %s" e
                            Expect.stringContains e "changed on disk while rfs was working; run the command again" "the error says why"
                            Expect.stringContains e "Lib.fs" "the error names the file"

                        Expect.equal (File.ReadAllText libFs) libEdited "format left the other writer's text alone"

                        let line = (File.ReadAllLines useFs |> Array.findIndex (fun l -> l = "open System.Text")) + 1
                        engine.SetBeforeWrite(touch useFs)

                        match! engine.FixAsync(useFs, line, None, None, Some "1", CancellationToken.None) with
                        | Ok txt -> failtest $"fix wrote over a changed file: {txt}"
                        | Error e ->
                            printfn "rfs fix: %s" e
                            Expect.stringContains e "changed on disk while rfs was working; run the command again" "the error says why"
                            Expect.stringContains e "Use.fs" "the error names the file"

                        Expect.isTrue ((File.ReadAllText useFs).Contains "open System.Text") "fix left the file alone"
                        Expect.isTrue ((File.ReadAllText useFs).Contains "typed by someone else") "and kept the other writer's text"
                    finally
                        (engine :> IDisposable).Dispose()
                finally
                    deleteTemp root
            }

            testTask "format --lines past the end of the file is an error naming the line count" {
                let root = copyMultiTemp ()

                try
                    let appProj = Path.Combine(root, "App", "App.fsproj")
                    let libFs = Path.Combine(root, "Lib", "Lib.fs")
                    Fixtures.build appProj
                    let lineCount = (File.ReadAllLines libFs).Length
                    let engine = new SemanticEngine(root)

                    try
                        do! engine.EnsureLoadedAsync()
                        engine.UseFormatRunner(Some fakeFormatter)

                        match! engine.FormatAsync(libFs, Some(lineCount + 5, lineCount + 9), true, CancellationToken.None) with
                        | Ok txt -> failtest $"a range past the end was accepted: {txt}"
                        | Error e ->
                            printfn "rfs format --lines: %s" e
                            Expect.stringContains e "Lib.fs" "names the file"
                            Expect.stringContains e $"has {lineCount} line(s)" "names the line count"

                        File.WriteAllText(libFs, "")

                        match! engine.FormatAsync(libFs, Some(1, 1), true, CancellationToken.None) with
                        | Ok txt -> failtest $"a range in an empty file was accepted: {txt}"
                        | Error e -> Expect.stringContains e "has 0 line(s)" "an empty file has no lines to format"
                    finally
                        (engine :> IDisposable).Dispose()
                finally
                    deleteTemp root
            }

            testTask "a format that outlives its timeout ends with an error and frees the engine" {
                let root = copyMultiTemp ()

                try
                    let appProj = Path.Combine(root, "App", "App.fsproj")
                    let libFs = Path.Combine(root, "Lib", "Lib.fs")
                    Fixtures.build appProj
                    let engine = new SemanticEngine(root)

                    try
                        do! engine.EnsureLoadedAsync()

                        let hang: Rfs.Server.Formatting.FormattingRunner =
                            fun _ _ _ _ ct ->
                                task {
                                    do! Task.Delay(Timeout.Infinite, ct)
                                    return None
                                }

                        engine.UseFormatRunner(Some hang)
                        engine.SetFormatTimeout(TimeSpan.FromMilliseconds 300.)

                        match! engine.FormatAsync(libFs, None, true, CancellationToken.None) with
                        | Ok txt -> failtest $"a hung formatter reported: {txt}"
                        | Error e ->
                            printfn "rfs format: %s" e
                            Expect.stringContains e "Fantomas did not finish in" "says the formatter timed out"

                        // The gate is free: another command runs at once
                        engine.UseFormatRunner(Some fakeFormatter)
                        engine.SetFormatTimeout(TimeSpan.FromSeconds 60.)

                        match! engine.FormatAsync(libFs, None, true, CancellationToken.None) with
                        | Ok _ -> ()
                        | Error e -> failtest $"the engine stayed locked or broken: {e}"
                    finally
                        (engine :> IDisposable).Dispose()
                finally
                    deleteTemp root
            }

            testTask "a format that finds no Fantomas forgets the miss, so installing Fantomas and retrying works" {
                let root = copyMultiTemp ()

                try
                    let appProj = Path.Combine(root, "App", "App.fsproj")
                    let libFs = Path.Combine(root, "Lib", "Lib.fs")
                    Fixtures.build appProj
                    let engine = new SemanticEngine(root)
                    let emptyDir = Path.Combine(root, "no-tools")
                    Directory.CreateDirectory emptyDir |> ignore

                    try
                        do! engine.EnsureLoadedAsync()

                        // A miss is remembered per directory; that is what the engine has to undo
                        let! missed = Rfs.Server.Formatting.runWithSearchPath (Some emptyDir) libFs "module P\n" false defaultOptions CancellationToken.None
                        Expect.isNone missed "nothing resolves in an empty search path"
                        Expect.isGreaterThan (Rfs.Server.Formatting.toolCacheCount ()) 0 "the miss is cached"

                        engine.UseFormatRunner(Some(fun _ _ _ _ _ -> Task.FromResult None))

                        match! engine.FormatAsync(libFs, None, true, CancellationToken.None) with
                        | Ok txt -> failtest $"a missing Fantomas reported: {txt}"
                        | Error e -> Expect.stringContains e "no Fantomas found" "the error says so"

                        Expect.equal (Rfs.Server.Formatting.toolCacheCount ()) 0 "the cached miss is gone, so the next call looks again"
                    finally
                        (engine :> IDisposable).Dispose()
                finally
                    deleteTemp root
            }
        ]
    )
