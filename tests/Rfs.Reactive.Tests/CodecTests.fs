module Rfs.Reactive.Tests.CodecTests

open System.IO
open Expecto
open Rfs.Reactive

/// The fragment written, then read back
let private roundTrip (fragment: Fragment) : Fragment =
    use stream = new MemoryStream()

    do
        use writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true)
        Codec.writeFragment writer fragment

    stream.Position <- 0L
    use reader = new BinaryReader(stream, System.Text.Encoding.UTF8, true)
    Codec.readFragment reader

[<Tests>]
let tests =
    testList
        "Reactive.Codec"
        [ testCase "every fixture fragment reads back equal"
          <| fun () ->
              let all = Fixture.fragments () @ Fixture.viewFragments ()
              Expect.isGreaterThan all.Length 20 "the fixtures give many fragments"

              for fragment in all do
                  Expect.equal (roundTrip fragment) fragment $"{Path.GetFileName fragment.File}:{fragment.StartLine}"

          testCase "a fragment with every case of the model reads back equal"
          <| fun () ->
              let file = "C:\\p\\A.fs"
              let site line : Site = { File = file; Line = line; Column = 1; EndLine = line; EndColumn = 9 }
              let elsewhere : Site = { site 7 with File = "C:\\p\\B.fs" }
              let keys = [ Global "M.f"; Local(site 2); Local elsewhere; Field("M.T", "F"); Returns(Returns(Global "M.g")); InstanceOf "M.S"; PropsOf "M.P" ]

              let refs =
                  [ Node(site 3)
                    Bound(Local(site 4))
                    Param(Global "M.h", 2)
                    Unknown "opaque"
                    Holder "M.T"
                    FieldRead(FieldRead(Bound(Global "M.x"), "M.T", "F", true), "M.U", "G", false)
                    ViewOf(InstanceOf "M.S") ]

              let frames =
                  [ Tracked(site 5, true); Untracked; Batched; Lambda(site 6); Body(Global "M.f"); ModuleInit; Loop; EntryPoint; Handler(site 8) ]

              let kinds = [ Signal; Memo; Effect; AsyncValue; Boundary; Editable; Binding ]

              let events =
                  [ for k in kinds -> Create(site 10, k, true, Must, frames) ]
                  @ [ for k in keys -> Bind(k, Node(site 11)) ]
                  @ [ for r in refs -> Read(r, site 12, May, [ Untracked ]) ]
                  @ [ Write(Node(site 13), site 13, Must, AlwaysDiffers, site 13, frames)
                      Write(Node(site 14), site 14, May, Computed(refs, true), elsewhere, [])
                      Call(Global "M.f", [ Some(Node(site 15)); None ], site 15, Must, [ Loop ])
                      LambdaArg(site 16, Global "M.f", 1, [ Batched ])
                      Escape(Node(site 17), site 17, [ ModuleInit ])
                      Store(Holder "M.T", "M.T", "F", Node(site 18), site 18)
                      Exposes(Global "M.v", PropsOf "M.P")
                      Hands(ViewOf(InstanceOf "M.S"), Node(site 19), site 19, [ EntryPoint ])
                      Lends(Param(Local(site 20), 0), Bound(InstanceOf "M.S"), site 20, [ Handler(site 20) ])
                      Extends("M.Sub", "M.Base")
                      Table(site 21)
                      Posted(site 22)
                      Named(site 23, "count")
                      FieldDecl("M.T", "F@", site 24) ]

              let fragment =
                  { File = file
                    StartLine = 10
                    Events = events
                    Defines =
                      [ for k in keys ->
                            { Key = k
                              Name = "f"
                              Params = 3
                              Public = true
                              Internal = false
                              Site = site 30
                              Span = elsewhere } ]
                    Opaque = true }

              let names (t: System.Type) =
                  Microsoft.FSharp.Reflection.FSharpType.GetUnionCases t |> Array.map _.Name |> Set.ofArray

              let used (values: obj list) =
                  values |> List.map (fun v -> (Microsoft.FSharp.Reflection.FSharpValue.GetUnionFields(v, v.GetType()) |> fst).Name) |> Set.ofList

              Expect.equal (used [ for e in events -> box e ]) (names typeof<Event>) "every event case"
              Expect.equal (used [ for k in keys -> box k ]) (names typeof<SymbolKey>) "every key case"
              Expect.equal (used [ for r in refs -> box r ]) (names typeof<NodeRef>) "every reference case"
              Expect.equal (used [ for f in frames -> box f ]) (names typeof<Frame>) "every frame case"
              Expect.equal (used [ for k in kinds -> box k ]) (names typeof<NodeKind>) "every kind"
              Expect.equal (roundTrip fragment) fragment "and it reads back equal"

          testCase "a count past the bytes left, or keys nested past 64, fail the read"
          <| fun () ->
              let read (bytes: byte[]) = Codec.readFragment (new BinaryReader(new MemoryStream(bytes)))

              // The file, a start line, then a count of events no stream this short holds
              let huge =
                  use stream = new MemoryStream()
                  use w = new BinaryWriter(stream)
                  Codec.writeString w "A.fs"
                  w.Write 1
                  w.Write System.Int32.MaxValue
                  w.Flush()
                  stream.ToArray()

              Expect.throwsT<InvalidDataException> (fun () -> read huge |> ignore) "a list longer than the stream"

              // One Bind event whose key is Returns, 200 deep
              let deep =
                  use stream = new MemoryStream()
                  use w = new BinaryWriter(stream)
                  Codec.writeString w "A.fs"
                  w.Write 1
                  w.Write 1
                  w.Write 1uy

                  for _ in 1..200 do
                      w.Write 3uy

                  w.Flush()
                  stream.ToArray()

              Expect.throwsT<InvalidDataException> (fun () -> read deep |> ignore) "nested past the limit"

          testCase "a truncated fragment fails to read"
          <| fun () ->
              let fragment = Fixture.fragments () |> List.maxBy _.Events.Length
              use stream = new MemoryStream()

              do
                  use writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true)
                  Codec.writeFragment writer fragment

              let cut = new MemoryStream(stream.ToArray()[.. int stream.Length / 2])
              use reader = new BinaryReader(cut)
              Expect.throwsT<EndOfStreamException> (fun () -> Codec.readFragment reader |> ignore) "half a fragment"

          testCase "null and empty strings keep apart"
          <| fun () ->
              use stream = new MemoryStream()

              do
                  use writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true)
                  Codec.writeString writer null
                  Codec.writeString writer ""
                  Codec.writeString writer "é"

              stream.Position <- 0L
              use reader = new BinaryReader(stream)
              Expect.isNull (Codec.readString reader) "null"
              Expect.equal (Codec.readString reader) "" "empty"
              Expect.equal (Codec.readString reader) "é" "text" ]
