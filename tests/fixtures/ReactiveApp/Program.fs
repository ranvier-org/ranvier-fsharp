module Program

[<EntryPoint>]
let main _ =
    Calls.add 1 // @init
    Hazards.twoWrites ()
    Hazards.batched ()
    Hazards.asyncWrites ()
    Hazards.lateEffect ()
    Counter.bump ()
    0
