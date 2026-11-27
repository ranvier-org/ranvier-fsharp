module Program

[<EntryPoint>]
let main _ =
    Calls.add 1 // @init
    Ces.batchedWrites ()
    Hazards.twoWrites ()
    Hazards.batched ()
    Hazards.asyncWrites ()
    Hazards.lateEffect ()
    Hazards.loadConfig ()
    Hazards.startUi ()
    0
