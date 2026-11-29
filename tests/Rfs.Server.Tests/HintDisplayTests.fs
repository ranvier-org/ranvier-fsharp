module Rfs.Server.Tests.HintDisplayTests

open Expecto
open Newtonsoft.Json.Linq
open Rfs.Server
open Rfs.Server.HintDisplay

let private cfg = RanvierHintsConfig.Default

let private parse (json: string) (start: FSharpConfig) =
    (FSharpConfig.UpdateFromJson start (JToken.Parse json)).RanvierHints

let private presses (f: int64 -> HintDisplay -> HintDisplay) (times: int64 list) (d: HintDisplay) =
    times |> List.fold (fun d t -> f t d) d

let private hold1 t = hold t None
let private toggle1 t = toggle t None

[<Tests>]
let tests =
    testList
        "Server.HintDisplay"
        [ testCase "the defaults are today's display"
          <| fun () ->
              Expect.equal
                  (shown (initial cfg))
                  { Writes = true
                    WakeLenses = true
                    WakeHints = false
                    Bindings = false
                    Fields = false
                    Everything = false }
                  "today's display"

              Expect.equal cfg.HoldDelayMs 700 "hold delay"

          testCase "the setting parses, case-insensitively"
          <| fun () ->
              let c =
                  parse """{"FSharp":{"ranvierHints":{"Bindings":"HOLD","holdDelayMs":400}}}""" FSharpConfig.Default

              Expect.equal c { cfg with Bindings = Hold; HoldDelayMs = 400 } "bindings hold, 400 ms"

          testCase "an absent key keeps its value, an unknown key or mode is ignored"
          <| fun () ->
              let one =
                  FSharpConfig.UpdateFromJson FSharpConfig.Default (JToken.Parse """{"RanvierHints":{"bindings":"on"}}""")

              let two =
                  FSharpConfig.UpdateFromJson one (JToken.Parse """{"RanvierHints":{"fields":"sometimes","colour":"on"}}""")

              Expect.equal two.RanvierHints.Bindings On "bindings kept"
              Expect.equal two.RanvierHints.Fields Off "unknown mode ignored"

          testCase "a bad holdDelayMs is ignored"
          <| fun () ->
              let c = parse """{"RanvierHints":{"holdDelayMs":0}}""" FSharpConfig.Default
              Expect.equal c.HoldDelayMs 700 "zero kept out"
              let c = parse """{"RanvierHints":{"holdDelayMs":"fast"}}""" FSharpConfig.Default
              Expect.equal c.HoldDelayMs 700 "string kept out"

          testCase "a first press holds for the hold delay"
          <| fun () ->
              let d = initial { cfg with Bindings = Hold } |> hold1 1000L
              Expect.isTrue (shown d).Bindings "held"
              Expect.isTrue (shown (expire 1699L d)).Bindings "still shown"
              Expect.isFalse (shown (expire 1700L d)).Bindings "hidden"
              Expect.equal (nextExpiry d) (Some 1700L) "expiry"

          testCase "repeats hold until three gaps after the last"
          <| fun () ->
              let d = initial { cfg with Bindings = Hold } |> presses hold1 [ 1000L; 1500L; 1533L; 1566L ]
              Expect.equal (nextExpiry d) (Some(1566L + 200L)) "floor"
              Expect.isTrue (shown (expire 1765L d)).Bindings "shown"
              Expect.isFalse (shown (expire 1766L d)).Bindings "hidden"

          testCase "a late repeat within three gaps keeps the hold"
          <| fun () ->
              let d = initial { cfg with Bindings = Hold } |> presses hold1 [ 1000L; 1500L; 1580L; 1660L ]
              Expect.isTrue (shown (expire 1889L d)).Bindings "still shown"
              let d = hold1 1890L (expire 1889L d)
              Expect.equal (nextExpiry d) (Some 2580L) "three gaps"

          testCase "a repeat's hold is capped at the hold delay"
          <| fun () ->
              let d = initial { cfg with Bindings = Hold } |> presses hold1 [ 1000L; 1400L ]
              Expect.equal (nextExpiry d) (Some 2100L) "capped"

          testCase "a press at exactly the hide time is a first press"
          <| fun () ->
              // 1050 holds until 1250 (the floor); a press at 1250 that comes before the expiry holds for the delay,
              // not for three 200 ms gaps
              let d = initial { cfg with Bindings = Hold } |> presses hold1 [ 1000L; 1050L; 1250L ]
              Expect.equal (nextExpiry d) (Some 1950L) "1250 + 700"

          testCase "a toggle flips on a press and back on the next"
          <| fun () ->
              let d = initial { cfg with Everything = Toggle } |> toggle1 1000L
              Expect.isTrue (shown d).Everything "on"
              Expect.isFalse (shown (toggle1 2000L d)).Everything "off"

          testCase "a held toggle key flips once"
          <| fun () ->
              let times = [ 1000L .. 33L .. 3000L ]
              let start = initial { cfg with Everything = Toggle }

              let states = times |> List.scan (fun d t -> toggle1 t d) start |> List.tail
              Expect.all states (fun d -> (shown d).Everything) "shown after every press in the run"

              let last = List.last states
              let atDelay = toggle1 (List.last times + int64 cfg.HoldDelayMs) last
              Expect.isTrue (shown atDelay).Everything "a press exactly the delay after the last does not flip"
              Expect.isFalse (shown (toggle1 (List.last times + int64 cfg.HoldDelayMs + 721L) atDelay)).Everything "a later press flips"

          testCase "a command acts only on switches in its mode"
          <| fun () ->
              let d = initial { cfg with Bindings = On; Fields = Hold }
              let before = shown d
              Expect.equal (shown (toggle 1000L (Some [ Bindings ]) d)) before "toggle ignored"
              Expect.equal (shown (hold 1000L (Some [ Bindings ]) d)) before "hold ignored"
              Expect.equal (nextExpiry (hold 1000L (Some [ Bindings ]) d)) None "no hold armed"
              Expect.equal (nextExpiry (hold 1000L None (initial cfg))) None "no Hold switch, no hold armed"
              let h = shown (hold 1000L (Some [ Fields; Bindings ]) d)
              Expect.isTrue h.Fields "fields held"

          testCase "a mode change clears that switch's state"
          <| fun () ->
              let d = initial { cfg with Everything = Toggle } |> toggle1 1000L
              Expect.isTrue (shown d).Everything "on"
              let d = d |> configure { cfg with Everything = On } |> configure { cfg with Everything = Toggle }
              Expect.isFalse (shown d).Everything "cleared"

          testCase "a change that keeps every mode keeps the toggles and holds"
          <| fun () ->
              let c = { cfg with Everything = Toggle; Bindings = Hold }
              let d = initial c |> toggle1 1000L |> hold1 1000L
              let kept = configure { c with HoldDelayMs = 400 } d
              Expect.equal (shown kept) (shown d) "what shows"
              Expect.equal (nextExpiry kept) (Some 1700L) "the hold's hide time"
              Expect.isTrue (shown (toggle1 1300L kept)).Everything "the toggle's last arrival: a press 300 ms later does not flip"

          testCase "a held wake shows as hints, a steady one as lenses"
          <| fun () ->
              let d = initial { cfg with Wakes = Hold }
              Expect.isFalse (shown d).WakeLenses "no lenses"
              Expect.isFalse (shown d).WakeHints "no hints"
              let h = shown (hold1 1000L d)
              Expect.isFalse h.WakeLenses "no lenses held"
              Expect.isTrue h.WakeHints "hints held"
              let e = shown (initial { cfg with Wakes = On; Everything = Hold } |> hold1 1000L)
              Expect.isTrue e.WakeLenses "steady wake keeps lenses"
              Expect.isFalse e.WakeHints "no hints"
              let off = shown (initial { cfg with Wakes = Off; Everything = Hold } |> hold1 1000L)
              Expect.isTrue off.Everything "everything held"
              Expect.isFalse off.WakeLenses "wakes off: no lenses under a held everything"
              Expect.isTrue off.WakeHints "wakes off: a held everything shows them as hints"

          testCase "everything shows every kind, off ones included"
          <| fun () ->
              let s = shown (initial { cfg with Everything = On; Bindings = Off; Fields = Off; Writes = Off; Wakes = Off })
              Expect.isTrue s.Writes "writes"
              Expect.isTrue s.Bindings "bindings"
              Expect.isTrue s.Fields "fields"
              Expect.isTrue s.Everything "everything"
              Expect.isTrue s.WakeLenses "wake lenses"

          testCase "arguments arrive in three shapes"
          <| fun () ->
              Expect.equal (targets None) None "none"
              Expect.equal (targets (Some [||])) None "empty"
              Expect.equal (targets (Some [| JValue "fields" :> JToken |])) (Some [ Fields ]) "one name"
              Expect.equal (targets (Some [| JArray("bindings", "FIELDS") :> JToken |])) (Some [ Bindings; Fields ]) "array"

              Expect.equal
                  (targets (Some [| JValue "bindings" :> JToken; JValue "nope" :> JToken |]))
                  (Some [ Bindings ])
                  "unknown dropped"

              Expect.equal (targets (Some [| JValue "nope" :> JToken |])) (Some []) "only unknown acts on nothing"

          testCase "an argument of another shape acts on nothing"
          <| fun () ->
              let switches = JObject(JProperty("switches", JArray("bindings"))) :> JToken
              Expect.equal (targets (Some [| switches |])) (Some []) "an object"
              Expect.equal (targets (Some [| JValue 3L :> JToken |])) (Some []) "a number"
              Expect.equal (targets (Some [| switches; JValue "fields" :> JToken |])) (Some [ Fields ]) "beside a name"
              let d = initial { cfg with Bindings = Hold }
              Expect.equal (nextExpiry (hold 1000L (targets (Some [| switches |])) d)) None "no hold armed" ]
