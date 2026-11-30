module Rfs.Agent.Tests.PositionResolverTests

open System
open System.Text.Json.Nodes
open Expecto
open Rfs.Agent

[<Tests>]
let tests =
    testList "PositionResolver & Cli" [
        test "fix apply accepts a string or an integer and rejects other kinds" {
            let read json = JsonUtil.applySelector (JsonNode.Parse(json: string) :?> JsonObject)
            Expect.equal (read """{"apply":1}""") (Ok(Some "1")) "a JSON number is the index"
            Expect.equal (read """{"apply":"2"}""") (Ok(Some "2")) "a numeric string is the index"
            Expect.equal (read """{"apply":"Remove unused open"}""") (Ok(Some "Remove unused open")) "a title"
            Expect.equal (read "{}") (Ok None) "absent lists"
            Expect.equal (read """{"apply":null}""") (Ok None) "null lists"
            Expect.isTrue (Result.isError (read """{"apply":true}""")) "a bool is an error"
            Expect.isTrue (Result.isError (read """{"apply":1.5}""")) "a fraction is an error"
        }

        test "types rejects --check and format accepts it" {
            Expect.isTrue (Result.isError (Cli.parseFileLinesArgs "types" false [ "a.fs"; "--check" ])) "types has nothing to check"
            Expect.equal (Cli.parseFileLinesArgs "format" true [ "a.fs"; "--lines"; "3-9"; "--check" ]) (Ok("a.fs", Some(3, 9), true)) "format --check"
            Expect.equal (Cli.parseFileLinesArgs "types" false [ "a.fs"; "--lines"; "3-9" ]) (Ok("a.fs", Some(3, 9), false)) "types --lines"
        }

        test "splitFileLineCol handles Windows drive letters and optional col" {
            let f1, l1, c1 = Cli.splitFileLineCol @"C:\repo\src\Foo.fs:42:7"
            Expect.equal f1 @"C:\repo\src\Foo.fs" "file with line and col"
            Expect.equal l1 (Some 42) "line"
            Expect.equal c1 (Some 7) "col"

            let f2, l2, c2 = Cli.splitFileLineCol @"D:\a\Bar.fs:15"
            Expect.equal f2 @"D:\a\Bar.fs" "file with line only"
            Expect.equal l2 (Some 15) "line only"
            Expect.isNone c2 "no col"

            let f3, l3, c3 = Cli.splitFileLineCol @"C:\repo\NoLine.fs"
            Expect.equal f3 @"C:\repo\NoLine.fs" "bare Windows path"
            Expect.isNone l3 "no line"
            Expect.isNone c3 "no col on bare path"
        }

        test "resolve finds exact symbol on line and handles line drift" {
            let text =
                String.Join(
                    "\n",
                    [ "module Sample"
                      ""
                      "let addTwoNumbers (alpha: int) (beta: int) ="
                      "    let sum = alpha + beta"
                      "    sum" ]
                )

            match PositionResolver.resolve text 3 None (Some "addTwoNumbers") with
            | Error e -> failtest $"Expected exact hit, got: {e}"
            | Ok r ->
                Expect.equal r.Line1 3 "1-based line"
                Expect.equal r.Names [ "addTwoNumbers" ] "resolved symbol"

            // Two lines off from target line (line 5 asks for alpha defined/used on line 4)
            match PositionResolver.resolve text 5 None (Some "beta") with
            | Error e -> failtest $"Expected drift match, got: {e}"
            | Ok r ->
                Expect.equal r.Line1 4 "found beta on line 4"
                Expect.equal r.Names [ "beta" ] "beta identifier"
        }

        test "resolve falls back cleanly to column or primary binding" {
            let text = "module M\nlet targetValue = 123\n"

            match PositionResolver.resolve text 2 (Some 5) None with
            | Error e -> failtest $"Expected col resolution, got: {e}"
            | Ok r -> Expect.equal r.Names [ "targetValue" ] "col 5 is targetValue"

            match PositionResolver.resolve text 2 None None with
            | Error e -> failtest $"Expected default symbol resolution, got: {e}"
            | Ok r -> Expect.equal r.Names [ "targetValue" ] "skips modifier 'let' to pick targetValue"

            match PositionResolver.resolve text 2 None (Some "nonExistent") with
            | Ok r -> failtest $"Expected error, resolved to {r.Names}"
            | Error msg ->
                Expect.stringContains msg "not found" "actionable error"
                Expect.stringContains msg "targetValue" "nearby symbol hint"
        }

        test "ranvierRequest maps the usage forms onto the daemon op" {
            let ok words =
                match Cli.ranvierRequest words with
                | Ok o -> o
                | Error e -> failtest $"Expected Ok for %A{words}, got: {e}"

            let str (o: JsonObject) (k: string) = o[k].GetValue<string>()
            let int (o: JsonObject) (k: string) = o[k].GetValue<int>()

            let g = ok [ "graph"; "src/App.fs"; "--max"; "50" ]
            Expect.equal (str g "op") "ranvier" "op"
            Expect.equal (str g "action") "graph" "action"
            Expect.equal (str g "file") "src/App.fs" "file"
            Expect.equal (int g "max") 50 "max"

            let a = ok [ "at"; "App.fs:12:5" ]
            Expect.equal (str a "action") "at" "action"
            Expect.equal (str a "file") "App.fs" "file"
            Expect.equal (int a "line") 12 "line"
            Expect.equal (int a "column") 5 "column"

            let f = ok [ "find"; "count"; "--project"; "App" ]
            Expect.equal (str f "name") "count" "name"
            Expect.equal (str f "project") "App" "project"

            let h = ok [ "hazards"; "--code"; "RVR002"; "--all" ]
            Expect.equal (str h "code") "RVR002" "code"
            Expect.isTrue (h["all"].GetValue<bool>()) "all"

            Expect.equal (str (ok [ "status" ]) "action") "status" "status"
        }

        test "ranvierRequest rejects bad usage with an error naming the usage" {
            for words in [ [ "at"; "App.fs" ]; [ "find" ]; [ "frobnicate" ]; []; [ "graph"; "App.fs"; "--project"; "App" ] ] do
                match Cli.ranvierRequest words with
                | Ok _ -> failtest $"Expected Error for %A{words}"
                | Error e -> Expect.stringContains e "rfs ranvier" $"usage named for %A{words}"
        }

        test "parseLineRange reads a-b in order and refuses anything else" {
            Expect.equal (JsonUtil.parseLineRange "10-20") (Some(10, 20)) "a-b"
            Expect.equal (JsonUtil.parseLineRange "20-10") (Some(10, 20)) "reordered"
            Expect.equal (JsonUtil.parseLineRange "7") (Some(7, 7)) "one line"
            Expect.isNone (JsonUtil.parseLineRange "0-3") "zero"
            Expect.isNone (JsonUtil.parseLineRange "a-b") "words"
            Expect.isNone (JsonUtil.parseLineRange "1-2-3") "three parts"
        }
    ]
