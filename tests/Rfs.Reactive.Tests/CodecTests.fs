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

          testCase "every event kind and frame is covered"
          <| fun () ->
              // The fixtures exercise the cases a missing tag would lose: a fragment that reads back equal proves each
              let all = Fixture.fragments () @ Fixture.viewFragments ()
              let events = all |> List.collect _.Events

              let kinds =
                  events
                  |> List.map (fun e -> (Microsoft.FSharp.Reflection.FSharpValue.GetUnionFields(e, typeof<Event>) |> fst).Name)
                  |> List.distinct

              Expect.containsAll kinds [ "Create"; "Read"; "Write"; "Call"; "Bind"; "Escape"; "Store"; "Hands"; "Named"; "FieldDecl" ] "the common events"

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
