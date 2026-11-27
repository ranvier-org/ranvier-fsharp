module Program

[<EntryPoint>]
let main _ =
    Calls.add 1 // @init
    Ces.batchedWrites ()
    Hazards.twoWrites ()
    Hazards.batched ()
    Hazards.asyncWrites ()
    0
