module Rfs.Agent.Program

open System

[<EntryPoint>]
let main argv =
    Win32ErrorMode.suppressCrashDialogs ()

    try
        (Cli.runAsync argv).GetAwaiter().GetResult()
    with ex ->
        try
            Console.Error.WriteLine $"rfs error: %s{ex.Message}"
        with _ ->
            ()

        1
