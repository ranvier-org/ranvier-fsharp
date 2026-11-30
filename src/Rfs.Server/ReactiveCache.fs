namespace Rfs.Server

open System
open System.Collections.Generic
open System.IO
open System.Security.Cryptography
open System.Text
open FSharp.Compiler.Declarations
open Rfs.Projects
open Rfs.Reactive

/// A unit as last extracted, with what its reuse compares: its declaration and the text of its effective span
type internal UnitEntry =
    { Key: DeclarationKey voption
      Text: string
      /// None when Extract.canSkip skipped it, or it has no leaves
      Fragment: Fragment option }

/// A file's units as last extracted, and the envStamp of the result they were extracted from
type internal FileEntry =
    { Stamp: string
      Units: UnitEntry[]
      ByKey: IReadOnlyDictionary<DeclarationKey, UnitEntry>
      /// The file's text names InternalsVisibleTo
      Friends: bool
      /// The text key (ReactiveCache.chain) of the texts the result was of: what the entry is cached under. ValueNone
      /// when a text changed before the job could read them, and the entry is not cached.
      TextKey: string voption }

    static member Create(stamp: string, units: UnitEntry[], friends: bool, textKey: string voption) : FileEntry =
        let byKey = Dictionary<DeclarationKey, UnitEntry>(HashIdentity.Structural)

        for u in units do
            match u.Key with
            | ValueSome key -> byKey[key] <- u
            | ValueNone -> ()

        { Stamp = stamp
          Units = units
          ByKey = byKey
          Friends = friends
          TextKey = textKey }

/// <summary>
/// The Ranvier analysis's cache of each file's entry, one file per project in <c>&lt;root&gt;/.ionide/ranvier</c> (spec
/// 2026-11-30). An entry is used only under its text key, a chain of SHA-256s over the project key and the texts of the
/// file and every file before it, so it stands for what a fresh analysis of the same texts gives.
/// </summary>
/// <remarks>
/// The file: "RVRC", the format version, the build key, the project key, then each entry's path and contents. Anything
/// else is a miss: another format or build, another project key, a short or damaged file.
/// </remarks>
module internal ReactiveCache =
    let private formatVersion = 1
    let private magic = "RVRC"

    let private hex (bytes: byte[]) = Convert.ToHexString bytes

    let private sha (text: string) = hex (SHA256.HashData(Encoding.UTF8.GetBytes text))

    let private moduleId (t: Type) =
        t.Assembly.ManifestModule.ModuleVersionId.ToString "N"

    /// The analysis's build: the extraction, the server and the compiler. A cache another build wrote misses.
    let buildKey: string =
        String.Join(
            "-",
            [ moduleId typeof<Fragment>
              moduleId typeof<FileEntry>
              moduleId typeof<FSharp.Compiler.CodeAnalysis.FSharpChecker> ]
        )

    let textHash (text: string) : string =
        sha (if isNull text then String.Empty else text)

    /// Each file's text key, over (path, text hash) in compile order: key i holds file i's path and text, and through
    /// key i - 1 every file's before it and the project key
    let chain (projectKey: string) (files: (string * string)[]) : string[] =
        let keys = Array.zeroCreate files.Length
        let mutable last = projectKey

        for i in 0 .. files.Length - 1 do
            let path, hash = files[i]
            last <- sha (last + "\n" + path.ToLowerInvariant() + "\n" + hash)
            keys[i] <- last

        keys

    /// What every file's check reads of the project besides texts: the target framework, the compiler options in order,
    /// and each referenced assembly's size and last write time. The assemblies the checker reads from projects it holds
    /// (`inMemory`, their `-r:` paths) are left out: their sources count instead (projectKey), and a build would
    /// otherwise miss every file. ValueNone when an assembly was written after `since`, when the graph read them: the
    /// checker reads no assembly again, so its results are of an older one than the file holds, and none is cached.
    let referenceStamp (spec: ProjectSpec) (inMemory: string seq) (since: DateTime) : string voption =
        let skip = HashSet<string>(inMemory, StringComparer.OrdinalIgnoreCase)
        let text = StringBuilder()
        let line (s: string) = text.Append(s).Append('\n') |> ignore
        let mutable newer = false
        line spec.TargetFramework

        for option in spec.OtherOptions do
            line option

            if option.StartsWith("-r:", StringComparison.Ordinal) then
                let path = option.Substring 3

                if not (skip.Contains path) then
                    try
                        let info = FileInfo path

                        if info.Exists then
                            if info.LastWriteTimeUtc > since then
                                newer <- true

                            line $"{info.Length} {info.LastWriteTimeUtc.Ticks}"
                        else
                            line "missing"
                    with _ ->
                        line "unreadable"

        if newer then ValueNone else ValueSome(sha (text.ToString()))

    /// The project key: its reference stamp, and each project it references that the checker holds, by its project file
    /// and the key of its sources (`referenced`), which hold that project's own references in turn
    let projectKey (stamp: string) (referenced: (string * string)[]) : string =
        let text = StringBuilder()
        text.Append(stamp).Append('\n') |> ignore

        for project, key in referenced |> Array.sortBy (fun (p, _) -> p.ToLowerInvariant()) do
            text.Append(project.ToLowerInvariant()).Append(' ').Append(key).Append('\n') |> ignore

        sha (text.ToString())

    /// The project's cache file, without its extension: its name, then the first 8 hex of a hash of its full path and
    /// target framework, so two projects of one name, or one project's two frameworks, keep apart
    let fileName (spec: ProjectSpec) : string =
        let id = sha (Path.GetFullPath(spec.ProjectFile).ToLowerInvariant() + "|" + spec.TargetFramework)
        $"{Path.GetFileNameWithoutExtension spec.ProjectFile}-{id.Substring(0, 8).ToLowerInvariant()}"

    let private writeKind (w: BinaryWriter) (k: DeclarationKind) =
        w.Write(
            match k with
            | DeclarationKind.Value -> 0uy
            | DeclarationKind.Type -> 1uy
            | DeclarationKind.Exception -> 2uy
            | DeclarationKind.Module -> 3uy
            | DeclarationKind.Open -> 4uy
            | DeclarationKind.ModuleAbbrev -> 5uy
            | DeclarationKind.Attribute -> 6uy
            | DeclarationKind.Do -> 7uy
            | DeclarationKind.RecGroup -> 8uy
            | DeclarationKind.Augmentation -> 9uy
        )

    let private readKind (r: BinaryReader) : DeclarationKind =
        match r.ReadByte() with
        | 0uy -> DeclarationKind.Value
        | 1uy -> DeclarationKind.Type
        | 2uy -> DeclarationKind.Exception
        | 3uy -> DeclarationKind.Module
        | 4uy -> DeclarationKind.Open
        | 5uy -> DeclarationKind.ModuleAbbrev
        | 6uy -> DeclarationKind.Attribute
        | 7uy -> DeclarationKind.Do
        | 8uy -> DeclarationKind.RecGroup
        | 9uy -> DeclarationKind.Augmentation
        | tag -> raise (InvalidDataException $"unknown declaration kind tag {tag}")

    let private count (r: BinaryReader) = Codec.count r

    let private writeUnit (w: BinaryWriter) (u: UnitEntry) =
        match u.Key with
        | ValueSome key ->
            w.Write true
            w.Write key.ModulePath.Length

            for part in key.ModulePath do
                Codec.writeString w part

            Codec.writeString w key.Name
            writeKind w key.Kind
            w.Write key.Ordinal
        | ValueNone -> w.Write false

        Codec.writeString w u.Text

        match u.Fragment with
        | Some fragment ->
            w.Write true
            Codec.writeFragment w fragment
        | None -> w.Write false

    let private readUnit (r: BinaryReader) : UnitEntry =
        let key =
            if r.ReadBoolean() then
                let path = List.init (count r) (fun _ -> Codec.readString r)
                let name = Codec.readString r
                let kind = readKind r

                ValueSome
                    { ModulePath = path
                      Name = name
                      Kind = kind
                      Ordinal = r.ReadInt32() }
            else
                ValueNone

        let text = Codec.readString r

        { Key = key
          Text = text
          Fragment = if r.ReadBoolean() then Some(Codec.readFragment r) else None }

    /// Writes the entries that have a text key, as `<dir>/<name>.bin`, through `<name>.tmp`; makes the folder and its
    /// `.gitignore` first. Raises what the file system raises.
    let writeWith (build: string) (dir: string) (name: string) (projectKey: string) (entries: (string * FileEntry)[]) =
        Directory.CreateDirectory dir |> ignore
        let ignoreFile = Path.Combine(dir, ".gitignore")

        if not (File.Exists ignoreFile) then
            File.WriteAllText(ignoreFile, "*\n")

        let keyed = entries |> Array.filter (fun (_, e) -> e.TextKey.IsSome)
        let tmp = Path.Combine(dir, name + ".tmp")

        do
            use stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None)
            use w = new BinaryWriter(stream, Encoding.UTF8)
            w.Write(Encoding.ASCII.GetBytes magic)
            w.Write formatVersion
            w.Write build
            w.Write projectKey
            w.Write keyed.Length

            for path, entry in keyed do
                w.Write path
                w.Write entry.TextKey.Value
                w.Write entry.Stamp
                w.Write entry.Friends
                w.Write entry.Units.Length

                for u in entry.Units do
                    writeUnit w u

        File.Move(tmp, Path.Combine(dir, name + ".bin"), true)

    let write (dir: string) (name: string) (projectKey: string) (entries: (string * FileEntry)[]) =
        writeWith buildKey dir name projectKey entries

    /// The entries `<dir>/<name>.bin` holds by path, or why it is a miss
    let readWith (build: string) (dir: string) (name: string) (projectKey: string) : Result<IReadOnlyDictionary<string, FileEntry>, string> =
        let path = Path.Combine(dir, name + ".bin")

        if not (File.Exists path) then
            Error "no cache file"
        else
            try
                use stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)
                use r = new BinaryReader(stream, Encoding.UTF8)

                if Encoding.ASCII.GetString(r.ReadBytes magic.Length) <> magic then
                    Error "not a cache file"
                elif r.ReadInt32() <> formatVersion then
                    Error "another format"
                elif r.ReadString() <> build then
                    Error "another build"
                elif r.ReadString() <> projectKey then
                    Error "the project changed"
                else
                    let entries = Dictionary<string, FileEntry>(StringComparer.OrdinalIgnoreCase)

                    for _ in 1 .. count r do
                        let file = r.ReadString()
                        let key = r.ReadString()
                        let stamp = r.ReadString()
                        let friends = r.ReadBoolean()
                        let units = Array.init (count r) (fun _ -> readUnit r)
                        entries[file] <- FileEntry.Create(stamp, units, friends, ValueSome key)

                    if stream.Position <> stream.Length then
                        Error "trailing bytes"
                    else
                        Ok(entries :> IReadOnlyDictionary<_, _>)
            with
            | :? EndOfStreamException -> Error "the file ends early"
            | :? InvalidDataException as ex -> Error ex.Message
            | :? IOException as ex -> Error ex.Message
            | :? UnauthorizedAccessException as ex -> Error ex.Message

    let read (dir: string) (name: string) (projectKey: string) = readWith buildKey dir name projectKey
