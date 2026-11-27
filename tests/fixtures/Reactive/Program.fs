module Program

[<EntryPoint>]
let main _ =
    Calls.add 1 // @init
    Ces.batchedWrites ()
    0
