module Rfs.Reactive.Tests.HazardTests

open System.IO
open Expecto
open Rfs.Reactive
open Rfs.Reactive.Hazards

/// The hazards of every unit of the fixture, joined once per run.
let private hazards = lazy (Hazards.all (Join.build (Fixture.fragments ())))

let private onLine (file: string) (marker: string) (s: Site) =
    (Path.GetFileName s.File, s.Line) = Fixture.at file marker

/// The hazard with that code on the marker's line, of which there must be exactly one.
let private hazard (code: string) (file: string) (marker: string) : Hazard =
    match hazards.Force() |> List.filter (fun h -> h.Code = code && onLine file marker h.At) with
    | [ h ] -> h
    | found -> failtestf "expected one %s on @%s, found %A" code marker found

let private noHazard (code: string) (file: string) (marker: string) =
    Expect.isEmpty
        (hazards.Force() |> List.filter (fun h -> h.Code = code && onLine file marker h.At))
        $"no {code} on @{marker}"

/// The hazard is Unknown, and its reason mentions the text.
let private isUnknownBecause (text: string) (h: Hazard) =
    match h.Verdict with
    | Verdict.Unknown why -> why.Contains text
    | _ -> false

[<Tests>]
let tests =
    testList
        "Reactive.Hazards"
        [ testCase "an unconditional increment in its own reader is violated"
          <| fun () ->
              Expect.equal (hazard "RVR001" "Hazards.fs" "looper").Verdict Verdict.Violated "loop.Value <- loop.Value + 1"

          testCase "a write of a value the loop cannot change settles"
          <| fun () ->
              Expect.equal
                  (hazard "RVR001" "Hazards.fs" "settler").Verdict
                  Verdict.Proven
                  "the value reads source, which target does not reach"

          testCase "two writes to the node an effect reads never settle, and are not proven"
          <| fun () ->
              // Each write is Computed([], false), but together they change the node every run.
              Expect.isTrue (isUnknownBecause "more than once" (hazard "RVR001" "Hazards.fs" "tw1")) "first of two writes"
              Expect.isTrue (isUnknownBecause "more than once" (hazard "RVR001" "Hazards.fs" "tw2")) "second of two writes"

          testCase "a feedback message names the node and the kind of computation"
          <| fun () ->
              let h = hazard "RVR001" "Hazards.fs" "looper"
              let line = Fixture.line "Hazards.fs" "looper"

              Expect.equal
                  h.Message
                  $"Feedback write: if `loop` changes on every run, the effect at line {line} runs again forever."
                  "text"

          testCase "two unbatched writes waking one effect are violated"
          <| fun () ->
              let h = hazard "RVR002" "Hazards.fs" "w2"
              Expect.equal h.Verdict Verdict.Violated "both top level, both reach both"

              Expect.equal
                  (h.Related |> List.map (fun s -> Path.GetFileName s.File, s.Line))
                  [ Fixture.at "Hazards.fs" "w1"; Fixture.at "Hazards.fs" "both" ]
                  "the first write, then the effect"

          testCase "the same writes in batch are not reported"
          <| fun () -> noHazard "RVR002" "Hazards.fs" "bw2"

          testCase "writes in a public function are unknown, its callers are unseen"
          <| fun () -> Expect.isTrue (isUnknownBecause "caller context" (hazard "RVR002" "Hazards.fs" "pw2")) "unknown context"

          testCase "writes whose only path passes an async value are unknown"
          <| fun () ->
              Expect.isTrue (isUnknownBecause "async value" (hazard "RVR002" "Hazards.fs" "aw2")) "the async value may merge the re-runs"

          testCase "a write nothing reads is dead"
          <| fun () -> Expect.equal (hazard "RVR003" "Hazards.fs" "deadWrite").Verdict Verdict.Violated "orphan has no readers"

          testCase "an escaped node's write is unknown, not dead"
          <| fun () ->
              Expect.isTrue (isUnknownBecause "escapes" (hazard "RVR003" "Unknowns.fs" "writeO")) "o escapes through sink"

          testCase "messages state the value condition"
          <| fun () ->
              let h = hazard "RVR002" "Hazards.fs" "w2"
              Expect.stringContains h.Message "if `x` and `y` both change" "H2 condition"
              Expect.stringContains h.Message "Wrap the writes in `batch`." "H2 advice"

              Expect.equal
                  (hazard "RVR003" "Hazards.fs" "deadWrite").Message
                  "Dead write: nothing reads `orphan` reactively, so this write wakes nothing."
                  "H3 text" ]
