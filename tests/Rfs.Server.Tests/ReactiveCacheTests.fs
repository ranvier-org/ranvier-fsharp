module Rfs.Server.Tests.ReactiveCacheTests

open System
open System.IO
open Expecto
open FSharp.Compiler.Declarations
open Rfs.Projects
open Rfs.Reactive
open Rfs.Server

let private site (file: string) (line: int) : Site =
    { File = file
      Line = line
      Column = 4
      EndLine = line
      EndColumn = 14 }

let private fragment (file: string) : Fragment =
    { File = file
      StartLine = 3
      Events =
        [ Create(site file 3, Signal, false, Must, [ ModuleInit ])
          Read(Node(site file 3), site file 4, May, [ Tracked(site file 4, true); Body(Global "M.f") ])
          Write(Bound(Local(site "C:\\other\\B.fs" 9)), site file 5, Must, Computed([ Node(site file 3) ], false), site file 5, [ Batched ]) ]
      Defines =
        [ { Key = Global "M.f"
            Name = "f"
            Params = 1
            Public = false
            Internal = true
            Site = site file 4
            Span = site file 4 } ]
      Opaque = false }

let private entry (file: string) (key: string voption) : FileEntry =
    let declaration: DeclarationKey =
        { ModulePath = [ "M"; "Inner" ]
          Name = "f"
          Kind = DeclarationKind.Value
          Ordinal = 1 }

    FileEntry.Create(
        "stamp-" + file,
        [| { Key = ValueSome declaration; Text = "let f x = x"; Fragment = Some(fragment file) }
           { Key = ValueNone; Text = "open System"; Fragment = None } |],
        true,
        key
    )

let private spec (projectFile: string) (framework: string) (options: string list) : ProjectSpec =
    { ProjectFile = projectFile
      SourceFiles = []
      OtherOptions = options
      ReferencedProjects = []
      ReferencedFrameworks = []
      TargetFramework = framework
      GeneratedFiles = []
      Items = [] }

let private tempDir () =
    let dir = Path.Combine(Path.GetTempPath(), "rfs-cache-" + Guid.NewGuid().ToString "N")
    Directory.CreateDirectory dir |> ignore
    dir

let private sameEntry (a: FileEntry) (b: FileEntry) (what: string) =
    Expect.equal b.Stamp a.Stamp $"{what}: stamp"
    Expect.equal b.Friends a.Friends $"{what}: friends"
    Expect.equal b.TextKey a.TextKey $"{what}: text key"
    Expect.equal b.Units a.Units $"{what}: units"
    Expect.equal (b.ByKey.Count) (a.ByKey.Count) $"{what}: units by declaration"

[<Tests>]
let tests =
    testList
        "ReactiveCache"
        [ testCase "a text changes its own key and every later one"
          <| fun () ->
              let files = [| "A.fs", "a"; "B.fs", "b"; "C.fs", "c" |] |> Array.map (fun (p, t) -> p, ReactiveCache.textHash t)
              let keys = ReactiveCache.chain "project" files
              let changed = ReactiveCache.chain "project" [| files[0]; ("B.fs", ReactiveCache.textHash "b2"); files[2] |]
              Expect.equal changed[0] keys[0] "the file before it keeps its key"
              Expect.notEqual changed[1] keys[1] "the changed file's key moves"
              Expect.notEqual changed[2] keys[2] "and the one after it"
              Expect.equal (ReactiveCache.chain "project" files) keys "the same texts give the same keys"

              let other = ReactiveCache.chain "other project" files

              for i in 0..2 do
                  Expect.notEqual other[i] keys[i] $"another project key moves key {i}"

          testCase "a written cache reads back, without the entries that have no key"
          <| fun () ->
              let dir = tempDir ()
              let a = "C:\\p\\A.fs"
              let b = "C:\\p\\B.fs"
              ReactiveCache.write dir "P-0000" "pk" [| a, entry a (ValueSome "ka"); b, entry b ValueNone |]

              match ReactiveCache.read dir "P-0000" "pk" with
              | Ok entries ->
                  Expect.equal entries.Count 1 "the keyed entry only"
                  sameEntry (entry a (ValueSome "ka")) entries[a.ToLowerInvariant()] "A.fs, by path ignoring case"
              | Error why -> failtest why

              Expect.equal (File.ReadAllText(Path.Combine(dir, ".gitignore"))) "*\n" "the folder ignores itself"
              Expect.isFalse (File.Exists(Path.Combine(dir, "P-0000.tmp"))) "the temporary file is gone"

          testCase "each kind of mismatch is a miss"
          <| fun () ->
              let dir = tempDir ()
              let a = "C:\\p\\A.fs"
              let write () = ReactiveCache.write dir "P" "pk" [| a, entry a (ValueSome "ka") |]
              let reason result =
                  match result with
                  | Ok _ -> "hit"
                  | Error why -> why

              Expect.equal (reason (ReactiveCache.read dir "P" "pk")) "no cache file" "nothing written yet"
              write ()
              Expect.equal (reason (ReactiveCache.read dir "P" "other")) "the project changed" "another project key"

              ReactiveCache.writeWith "another-build" dir "P" "pk" [| a, entry a (ValueSome "ka") |]
              Expect.equal (reason (ReactiveCache.read dir "P" "pk")) "another build" "another build"

              write ()
              let path = Path.Combine(dir, "P.bin")
              let bytes = File.ReadAllBytes path
              File.WriteAllBytes(path, bytes[.. bytes.Length - 10])
              Expect.equal (reason (ReactiveCache.read dir "P" "pk")) "the file ends early" "a truncated file"

              File.WriteAllBytes(path, Array.append bytes [| 1uy |])
              Expect.equal (reason (ReactiveCache.read dir "P" "pk")) "trailing bytes" "a longer file"

              File.WriteAllText(path, "not a cache")
              Expect.equal (reason (ReactiveCache.read dir "P" "pk")) "not a cache file" "another file"

          testCase "the reference stamp moves with the options and an assembly's file, not with one the checker holds"
          <| fun () ->
              let dir = tempDir ()
              let assembly = Path.Combine(dir, "Lib.dll")
              File.WriteAllText(assembly, "v1")
              File.SetLastWriteTimeUtc(assembly, DateTime.UtcNow.AddHours -2.)
              let output = Path.Combine(dir, "Other", "bin", "Other.dll")
              Directory.CreateDirectory(Path.GetDirectoryName output) |> ignore
              File.WriteAllText(output, "v1")
              File.SetLastWriteTimeUtc(output, DateTime.UtcNow.AddHours -2.)
              let options = [ "--define:DEBUG"; "-r:" + assembly; "-r:" + output ]
              let since = DateTime.UtcNow.AddHours -1.
              let stamp (options: string list) (framework: string) = ReactiveCache.referenceStamp (spec "C:\\p\\P.fsproj" framework options) [ output ] since
              let first = stamp options "net10.0"

              Expect.isTrue first.IsSome "assemblies older than the graph give a stamp"
              Expect.equal (stamp options "net10.0") first "the same project gives the same stamp"
              Expect.notEqual (stamp ("--define:RELEASE" :: options.Tail) "net10.0") first "another define"
              Expect.notEqual (stamp options "net9.0") first "another framework"

              File.SetLastWriteTimeUtc(output, DateTime.UtcNow.AddMinutes -90.)
              Expect.equal (stamp options "net10.0") first "a build of a project the checker holds: its sources count instead"

              File.SetLastWriteTimeUtc(assembly, DateTime.UtcNow.AddMinutes -90.)
              Expect.notEqual (stamp options "net10.0") first "an assembly rewritten before the graph read it"

              File.SetLastWriteTimeUtc(assembly, DateTime.UtcNow)
              Expect.isTrue (stamp options "net10.0").IsNone "one rewritten since: the graph's checks read an older one, so no stamp"

          testCase "the project key moves with its stamp and with a referenced project's sources"
          <| fun () ->
              let referenced = [| "C:\\p\\Other.fsproj", "sources" |]
              let first = ReactiveCache.projectKey "stamp" referenced
              Expect.equal (ReactiveCache.projectKey "stamp" referenced) first "the same inputs give the same key"
              Expect.notEqual (ReactiveCache.projectKey "other stamp" referenced) first "another stamp"
              Expect.notEqual (ReactiveCache.projectKey "stamp" [| fst referenced[0], "other sources" |]) first "the referenced sources"
              Expect.notEqual (ReactiveCache.projectKey "stamp" [||]) first "no reference"

          testCase "two projects of one name, and one project's two frameworks, have their own files"
          <| fun () ->
              // Rooted on this OS: fileName parses the path, and a backslash is no separator on Linux
              let at (folder: string) = Path.Combine(Path.GetTempPath(), folder, "App.fsproj")
              let a = ReactiveCache.fileName (spec (at "one") "net10.0" [])
              let b = ReactiveCache.fileName (spec (at "two") "net10.0" [])
              let c = ReactiveCache.fileName (spec (at "one") "net9.0" [])
              Expect.stringStarts a "App-" "named after the project"
              Expect.notEqual a b "two folders"
              Expect.notEqual a c "two frameworks"
              Expect.equal (ReactiveCache.fileName (spec (at "ONE") "net10.0" [])) a "the path's case aside" ]
