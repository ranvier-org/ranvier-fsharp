/// A binary form of fragments, for the server's cache of them. Each union case has a byte tag of its own, and every match
/// lists every case, so a case added to the model fails the build until it has a tag. A stream that ends early raises
/// EndOfStreamException, and an unknown tag InvalidDataException.
module Rfs.Reactive.Codec

open System.IO

/// A string that may be null: a flag, then the text
let writeString (w: BinaryWriter) (s: string) =
    if isNull s then
        w.Write false
    else
        w.Write true
        w.Write s

let readString (r: BinaryReader) : string = if r.ReadBoolean() then r.ReadString() else null

let private writeList (w: BinaryWriter) (item: 'T -> unit) (items: 'T list) =
    w.Write(List.length items)
    List.iter item items

/// A count read from the stream: each item takes at least a byte, so a count past what is left is damage, not a size
let count (r: BinaryReader) : int =
    let n = r.ReadInt32()
    let stream = r.BaseStream

    if n < 0 || (stream.CanSeek && int64 n > stream.Length - stream.Position) then
        raise (InvalidDataException $"a count of {n}")

    n

let private readList (r: BinaryReader) (item: unit -> 'T) : 'T list =
    List.init (count r) (fun _ -> item ())

// Keys and references nest (Returns, FieldRead); damage past this depth fails the read rather than the stack
let private deepest = 64

let private deeper (depth: int) =
    if depth > deepest then
        raise (InvalidDataException $"nested past {deepest} levels")

    depth + 1

let private bad (what: string) (tag: byte) : 'T =
    raise (InvalidDataException $"unknown {what} tag {tag}")

// A site in the fragment's own file, which most are, writes its file as one byte
let private writeSite (w: BinaryWriter) (file: string) (s: Site) =
    if s.File = file then
        w.Write 0uy
    else
        w.Write 1uy
        writeString w s.File

    w.Write s.Line
    w.Write s.Column
    w.Write s.EndLine
    w.Write s.EndColumn

let private readSite (r: BinaryReader) (file: string) : Site =
    let siteFile =
        match r.ReadByte() with
        | 0uy -> file
        | 1uy -> readString r
        | tag -> bad "site" tag

    { File = siteFile
      Line = r.ReadInt32()
      Column = r.ReadInt32()
      EndLine = r.ReadInt32()
      EndColumn = r.ReadInt32() }

let private writeKind (w: BinaryWriter) (k: NodeKind) =
    w.Write(
        match k with
        | Signal -> 0uy
        | Memo -> 1uy
        | Effect -> 2uy
        | AsyncValue -> 3uy
        | Boundary -> 4uy
        | Editable -> 5uy
        | Binding -> 6uy
    )

let private readKind (r: BinaryReader) : NodeKind =
    match r.ReadByte() with
    | 0uy -> Signal
    | 1uy -> Memo
    | 2uy -> Effect
    | 3uy -> AsyncValue
    | 4uy -> Boundary
    | 5uy -> Editable
    | 6uy -> Binding
    | tag -> bad "node kind" tag

let private writeCertainty (w: BinaryWriter) (c: Certainty) =
    w.Write(
        match c with
        | Must -> 0uy
        | May -> 1uy
    )

let private readCertainty (r: BinaryReader) : Certainty =
    match r.ReadByte() with
    | 0uy -> Must
    | 1uy -> May
    | tag -> bad "certainty" tag

let rec private writeKey (w: BinaryWriter) (file: string) (k: SymbolKey) =
    match k with
    | Global name ->
        w.Write 0uy
        writeString w name
    | Local site ->
        w.Write 1uy
        writeSite w file site
    | Field(holder, field) ->
        w.Write 2uy
        writeString w holder
        writeString w field
    | Returns inner ->
        w.Write 3uy
        writeKey w file inner
    | InstanceOf typeKey ->
        w.Write 4uy
        writeString w typeKey
    | PropsOf typeKey ->
        w.Write 5uy
        writeString w typeKey

let rec private readKeyAt (depth: int) (r: BinaryReader) (file: string) : SymbolKey =
    match r.ReadByte() with
    | 0uy -> Global(readString r)
    | 1uy -> Local(readSite r file)
    | 2uy ->
        let holder = readString r
        Field(holder, readString r)
    | 3uy -> Returns(readKeyAt (deeper depth) r file)
    | 4uy -> InstanceOf(readString r)
    | 5uy -> PropsOf(readString r)
    | tag -> bad "symbol key" tag

let private readKey (r: BinaryReader) (file: string) : SymbolKey = readKeyAt 0 r file

let rec private writeRef (w: BinaryWriter) (file: string) (n: NodeRef) =
    match n with
    | Node site ->
        w.Write 0uy
        writeSite w file site
    | Bound key ->
        w.Write 1uy
        writeKey w file key
    | Param(fn, index) ->
        w.Write 2uy
        writeKey w file fn
        w.Write index
    | Unknown why ->
        w.Write 3uy
        writeString w why
    | Holder typeKey ->
        w.Write 4uy
        writeString w typeKey
    | FieldRead(from, holder, field, settable) ->
        w.Write 5uy
        writeRef w file from
        writeString w holder
        writeString w field
        w.Write settable
    | ViewOf key ->
        w.Write 6uy
        writeKey w file key

let rec private readRefAt (depth: int) (r: BinaryReader) (file: string) : NodeRef =
    match r.ReadByte() with
    | 0uy -> Node(readSite r file)
    | 1uy -> Bound(readKey r file)
    | 2uy ->
        let fn = readKey r file
        Param(fn, r.ReadInt32())
    | 3uy -> Unknown(readString r)
    | 4uy -> Holder(readString r)
    | 5uy ->
        let from = readRefAt (deeper depth) r file
        let holder = readString r
        let field = readString r
        FieldRead(from, holder, field, r.ReadBoolean())
    | 6uy -> ViewOf(readKey r file)
    | tag -> bad "node reference" tag

let private readRef (r: BinaryReader) (file: string) : NodeRef = readRefAt 0 r file

let private writeFrame (w: BinaryWriter) (file: string) (f: Frame) =
    match f with
    | Tracked(computation, every) ->
        w.Write 0uy
        writeSite w file computation
        w.Write every
    | Untracked -> w.Write 1uy
    | Batched -> w.Write 2uy
    | Lambda site ->
        w.Write 3uy
        writeSite w file site
    | Body key ->
        w.Write 4uy
        writeKey w file key
    | ModuleInit -> w.Write 5uy
    | Loop -> w.Write 6uy
    | EntryPoint -> w.Write 7uy
    | Handler site ->
        w.Write 8uy
        writeSite w file site

let private readFrame (r: BinaryReader) (file: string) : Frame =
    match r.ReadByte() with
    | 0uy ->
        let computation = readSite r file
        Tracked(computation, r.ReadBoolean())
    | 1uy -> Untracked
    | 2uy -> Batched
    | 3uy -> Lambda(readSite r file)
    | 4uy -> Body(readKey r file)
    | 5uy -> ModuleInit
    | 6uy -> Loop
    | 7uy -> EntryPoint
    | 8uy -> Handler(readSite r file)
    | tag -> bad "frame" tag

let private writeFrames (w: BinaryWriter) (file: string) (frames: Frame list) = writeList w (writeFrame w file) frames

let private readFrames (r: BinaryReader) (file: string) : Frame list = readList r (fun () -> readFrame r file)

let private writeValue (w: BinaryWriter) (file: string) (v: WrittenValue) =
    match v with
    | AlwaysDiffers -> w.Write 0uy
    | Computed(reads, opaque) ->
        w.Write 1uy
        writeList w (writeRef w file) reads
        w.Write opaque

let private readValue (r: BinaryReader) (file: string) : WrittenValue =
    match r.ReadByte() with
    | 0uy -> AlwaysDiffers
    | 1uy ->
        let reads = readList r (fun () -> readRef r file)
        Computed(reads, r.ReadBoolean())
    | tag -> bad "written value" tag

let private writeEvent (w: BinaryWriter) (file: string) (e: Event) =
    let site = writeSite w file
    let key = writeKey w file
    let ref' = writeRef w file
    let frames = writeFrames w file

    match e with
    | Create(node, kind, custom, certainty, fs) ->
        w.Write 0uy
        site node
        writeKind w kind
        w.Write custom
        writeCertainty w certainty
        frames fs
    | Bind(k, n) ->
        w.Write 1uy
        key k
        ref' n
    | Read(target, at, certainty, fs) ->
        w.Write 2uy
        ref' target
        site at
        writeCertainty w certainty
        frames fs
    | Write(target, at, certainty, value, block, fs) ->
        w.Write 3uy
        ref' target
        site at
        writeCertainty w certainty
        writeValue w file value
        site block
        frames fs
    | Call(callee, args, at, certainty, fs) ->
        w.Write 4uy
        key callee

        writeList
            w
            (fun (a: NodeRef option) ->
                match a with
                | Some n ->
                    w.Write true
                    ref' n
                | None -> w.Write false)
            args

        site at
        writeCertainty w certainty
        frames fs
    | LambdaArg(lambda, callee, index, fs) ->
        w.Write 5uy
        site lambda
        key callee
        w.Write index
        frames fs
    | Escape(target, at, fs) ->
        w.Write 6uy
        ref' target
        site at
        frames fs
    | Store(into, holder, field, value, at) ->
        w.Write 7uy
        ref' into
        writeString w holder
        writeString w field
        ref' value
        site at
    | Exposes(by, k) ->
        w.Write 8uy
        key by
        key k
    | Hands(view, value, at, fs) ->
        w.Write 9uy
        ref' view
        ref' value
        site at
        frames fs
    | Lends(fn, value, at, fs) ->
        w.Write 10uy
        ref' fn
        ref' value
        site at
        frames fs
    | Extends(sub, baseType) ->
        w.Write 11uy
        writeString w sub
        writeString w baseType
    | Table node ->
        w.Write 12uy
        site node
    | Posted write ->
        w.Write 13uy
        site write
    | Named(node, name) ->
        w.Write 14uy
        site node
        writeString w name
    | FieldDecl(holder, field, at) ->
        w.Write 15uy
        writeString w holder
        writeString w field
        site at

let private readEvent (r: BinaryReader) (file: string) : Event =
    let site () = readSite r file
    let key () = readKey r file
    let ref' () = readRef r file
    let frames () = readFrames r file

    // Fields read in the order they were written: each `let` sequences one read
    match r.ReadByte() with
    | 0uy ->
        let node = site ()
        let kind = readKind r
        let custom = r.ReadBoolean()
        let certainty = readCertainty r
        Create(node, kind, custom, certainty, frames ())
    | 1uy ->
        let k = key ()
        Bind(k, ref' ())
    | 2uy ->
        let target = ref' ()
        let at = site ()
        let certainty = readCertainty r
        Read(target, at, certainty, frames ())
    | 3uy ->
        let target = ref' ()
        let at = site ()
        let certainty = readCertainty r
        let value = readValue r file
        let block = site ()
        Write(target, at, certainty, value, block, frames ())
    | 4uy ->
        let callee = key ()
        let args = readList r (fun () -> if r.ReadBoolean() then Some(ref' ()) else None)
        let at = site ()
        let certainty = readCertainty r
        Call(callee, args, at, certainty, frames ())
    | 5uy ->
        let lambda = site ()
        let callee = key ()
        let index = r.ReadInt32()
        LambdaArg(lambda, callee, index, frames ())
    | 6uy ->
        let target = ref' ()
        let at = site ()
        Escape(target, at, frames ())
    | 7uy ->
        let into = ref' ()
        let holder = readString r
        let field = readString r
        let value = ref' ()
        Store(into, holder, field, value, site ())
    | 8uy ->
        let by = key ()
        Exposes(by, key ())
    | 9uy ->
        let view = ref' ()
        let value = ref' ()
        let at = site ()
        Hands(view, value, at, frames ())
    | 10uy ->
        let fn = ref' ()
        let value = ref' ()
        let at = site ()
        Lends(fn, value, at, frames ())
    | 11uy ->
        let sub = readString r
        Extends(sub, readString r)
    | 12uy -> Table(site ())
    | 13uy -> Posted(site ())
    | 14uy ->
        let node = site ()
        Named(node, readString r)
    | 15uy ->
        let holder = readString r
        let field = readString r
        FieldDecl(holder, field, site ())
    | tag -> bad "event" tag

let private writeDefinition (w: BinaryWriter) (file: string) (d: Definition) =
    writeKey w file d.Key
    writeString w d.Name
    w.Write d.Params
    w.Write d.Public
    w.Write d.Internal
    writeSite w file d.Site
    writeSite w file d.Span

let private readDefinition (r: BinaryReader) (file: string) : Definition =
    let key = readKey r file
    let name = readString r
    let parameters = r.ReadInt32()
    let isPublic = r.ReadBoolean()
    let isInternal = r.ReadBoolean()
    let site = readSite r file

    { Key = key
      Name = name
      Params = parameters
      Public = isPublic
      Internal = isInternal
      Site = site
      Span = readSite r file }

let writeFragment (w: BinaryWriter) (f: Fragment) =
    writeString w f.File
    w.Write f.StartLine
    writeList w (writeEvent w f.File) f.Events
    writeList w (writeDefinition w f.File) f.Defines
    w.Write f.Opaque

let readFragment (r: BinaryReader) : Fragment =
    let file = readString r
    let startLine = r.ReadInt32()
    let events = readList r (fun () -> readEvent r file)
    let defines = readList r (fun () -> readDefinition r file)

    { File = file
      StartLine = startLine
      Events = events
      Defines = defines
      Opaque = r.ReadBoolean() }
