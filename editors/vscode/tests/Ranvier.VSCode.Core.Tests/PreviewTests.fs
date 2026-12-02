module Ranvier.VSCode.Core.Tests.PreviewTests

open System
open System.IO
open System.Reflection
open Expecto
open Ranvier.VSCode

module W = Ranvier.View.Preview.Protocol

let private packageDir =
    Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>()
    |> Seq.find (fun a -> a.Key = "PreviewPackageDir")
    |> _.Value

let private normalise (text: string) = text.Replace("\r\n", "\n")

let private decodeAll (reader: W.FrameReader) (bytes: byte[]) = reader.Push(bytes, 0, bytes.Length)

let wireTests =
    testList
        "Preview wire"
        [ test "PreviewWire.fs is the released Protocol.fs from its second line on" {
              let source = Path.Combine(__SOURCE_DIRECTORY__, "..", "..", "src", "Ranvier.VSCode.Core", "PreviewWire.fs")
              let copy = normalise (File.ReadAllText source)
              let released = normalise (File.ReadAllText(Path.Combine(packageDir, "fable", "Protocol.fs")))
              let first = copy.IndexOf '\n'
              Expect.stringStarts copy "// Copied from Ranvier.View.Preview 0.1.1, Protocol.fs." "its header names the version"
              Expect.equal (copy.Substring(first + 1)) released "the rest is the package's file"
          }

          test "a frame is a 4-byte little-endian length, a kind and the payload" {
              let bytes = W.Frame.encode (W.Json "{\"t\":\"hello\"}")
              Expect.equal (List.ofArray bytes.[0..4]) [ 13uy; 0uy; 0uy; 0uy; 0uy ] "length 13, kind 0"
              Expect.equal (W.Frame.encode (W.Binary [| 1uy; 2uy |])) [| 2uy; 0uy; 0uy; 0uy; 1uy; 1uy; 2uy |] "a binary frame"
          }

          test "frames round-trip, whole or in one-byte chunks" {
              let frames = [ W.Json "{\"t\":\"ready\",\"s\":\"h\u00e9llo \U0001F600\"}"; W.Binary [| 0uy; 255uy; 7uy |]; W.Json "" ]
              let bytes = frames |> List.map W.Frame.encode |> Array.concat
              Expect.equal (decodeAll (W.FrameReader()) bytes) frames "all at once"

              let reader = W.FrameReader()
              let got = [ for b in bytes -> reader.Push([| b |], 0, 1) ] |> List.concat
              Expect.equal got frames "one byte at a time"
          }

          test "a frame over the largest payload, or of an unknown kind, is refused" {
              Expect.throws (fun () -> decodeAll (W.FrameReader()) [| 1uy; 0uy; 0uy; 4uy; 0uy |] |> ignore) "64 MiB + 1"
              Expect.throws (fun () -> decodeAll (W.FrameReader()) [| 0uy; 0uy; 0uy; 0uy; 2uy |] |> ignore) "kind 2"
          } ]

let diagnosticTests =
    testList
        "Preview diagnostics"
        [ test "a positioned entry gives its file, line and column as the host sent them" {
              Expect.equal
                  (PreviewWire.diagnosticAt @"C:\a b\Counter.fs(12,5): error FS0001: x")
                  (Some(@"C:\a b\Counter.fs", 12, 5))
                  "a Windows path with a space"

              Expect.equal (PreviewWire.diagnosticAt "/src/a(b)/C.fs(3,0): warning: x (1,2): y") (Some("/src/a(b)/C.fs", 3, 0)) "parentheses in the path and the message"
          }

          test "a prose entry has no position" {
              Expect.equal (PreviewWire.diagnosticAt "FSI did not evaluate Counter.fs") None "prose"
              Expect.equal (PreviewWire.diagnosticAt "C.fs(a,b): x") None "not numbers"
              Expect.equal (PreviewWire.diagnosticAt "") None "empty"
              Expect.equal (PreviewWire.diagnosticAt "x(99999999999,1): m") None "a line past int"
              Expect.equal (PreviewWire.diagnosticAt "x(1,99999999999): m") None "a column past int"
              Expect.equal (PreviewWire.diagnosticAt "C.fs(1,2)") None "nothing after the position"
              Expect.equal (PreviewWire.diagnosticAt "C.fs(1,2):x") None "no space after the colon"
          } ]

let messageTests =
    testList
        "Preview messages"
        [ test "a constructor sets the tag and leaves the other fields at their defaults" {
              let m = PreviewMessages.toPanel "fault"
              Expect.equal m.tag "fault" "tag"
              Expect.isNull m.message "message"
              Expect.equal m.ms 0. "ms"
              let r = PreviewMessages.fromPanel "resize"
              Expect.equal (r.tag, r.width, r.height, r.scale) ("resize", 0, 0, 0.) "resize"
          } ]

let previewTests = testList "Preview" [ wireTests; diagnosticTests; messageTests ]
