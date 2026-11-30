module Rfs.Agent.Tests.RanvierTests

open System
open System.Diagnostics
open System.IO
open System.Threading
open Expecto
open Rfs.Agent
open Rfs.Harness
open Rfs.Agent.Tests.ReactiveWorkspace

let private deleteTemp (dir: string) =
    try
        if Directory.Exists dir then
            Directory.Delete(dir, true)
    with _ ->
        ()

let private check (engine: SemanticEngine) =
    task {
        match! engine.CheckAsync(None, None, "warning", true, CancellationToken.None) with
        | Error e -> return failtest $"check failed: {e}"
        | Ok txt -> return txt
    }

[<Tests>]
let tests =
    testSequenced (
        testList "Ranvier" [
            test "RanvierMode.parse reads off, nocache and anything else" {
                Expect.equal (RanvierMode.parse null) RanvierMode.On "null"
                Expect.equal (RanvierMode.parse "") RanvierMode.On "empty"
                Expect.equal (RanvierMode.parse "on") RanvierMode.On "on"
                Expect.equal (RanvierMode.parse " OFF ") RanvierMode.Off "off, trimmed, any case"
                Expect.equal (RanvierMode.parse "nocache") RanvierMode.NoCache "nocache"
                Expect.equal (RanvierMode.parse "bogus") RanvierMode.On "bogus"
                Expect.equal (RanvierMode.name RanvierMode.NoCache) "nocache" "name"
            }

            testTask "a project that references Ranvier gets a service" {
                let root = copyReactiveApp ()

                try
                    Fixtures.build (Path.Combine(root, "ReactiveApp.fsproj"))
                    let engine = new SemanticEngine(root, ranvier = RanvierMode.NoCache)

                    try
                        do! engine.EnsureLoadedAsync()
                        Expect.isSome engine.Ranvier "the service started"
                        Expect.equal engine.RanvierMode RanvierMode.NoCache "the mode"
                        do! untilBuilt engine
                        Expect.isFalse (Directory.Exists(Path.Combine(root, ".ionide"))) "nocache writes no cache"
                    finally
                        (engine :> IDisposable).Dispose()
                finally
                    deleteTemp root
            }

            testTask "a project without Ranvier gets no service and no .ionide folder" {
                let root = copyTiny ()

                try
                    Fixtures.build (Path.Combine(root, "Tiny.fsproj"))
                    let engine = new SemanticEngine(root, ranvier = RanvierMode.On)

                    try
                        do! engine.EnsureLoadedAsync()
                        let! _ = check engine
                        Expect.isNone engine.Ranvier "no service"
                        Expect.equal engine.FirstGraphs (struct (0, 0)) "no graphs"
                        Expect.isFalse (Directory.Exists(Path.Combine(root, ".ionide"))) "no .ionide folder"
                    finally
                        (engine :> IDisposable).Dispose()
                finally
                    deleteTemp root
            }

            testTask "off starts no service and writes no .ionide folder" {
                let root = copyReactiveApp ()

                try
                    Fixtures.build (Path.Combine(root, "ReactiveApp.fsproj"))
                    let engine = new SemanticEngine(root, ranvier = RanvierMode.Off)

                    try
                        do! engine.EnsureLoadedAsync()
                        let! _ = check engine
                        Expect.isNone engine.Ranvier "no service"
                        Expect.isFalse (Directory.Exists(Path.Combine(root, ".ionide"))) "no .ionide folder"
                    finally
                        (engine :> IDisposable).Dispose()
                finally
                    deleteTemp root
            }

            testTask "Dispose returns while the walks are held" {
                let root = copyReactiveApp ()
                let walks = new ManualResetEventSlim(false)

                try
                    Fixtures.build (Path.Combine(root, "ReactiveApp.fsproj"))
                    let engine = new SemanticEngine(root, ranvier = RanvierMode.NoCache)

                    try
                        engine.HoldWalks walks
                        do! engine.EnsureLoadedAsync()
                        Expect.isSome engine.Ranvier "the service started"
                        let sw = Stopwatch.StartNew()
                        (engine :> IDisposable).Dispose()
                        Expect.isLessThan sw.Elapsed.TotalSeconds 10. "Dispose returned within 10 s"
                    finally
                        walks.Set()
                finally
                    walks.Dispose()
                    deleteTemp root
            }
        ]
    )
