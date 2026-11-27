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
    Stores.listLoop ()
    Stores.arrayLoop ()
    Stores.arrayIndex ()
    Stores.recordField ()
    Stores.optionMatch ()
    Stores.mutableLocal true
    Stores.closure ()
    Stores.refCell ()
    Stores.dictionary ()
    Stores.publicParameter ()
    Stores.seqIter ()
    Stores.classWrapper ()
    Stores.tuple ()
    Stores.optionGet ()
    Stores.boxed ()
    Stores.identity ()
    Stores.union ()
    Stores.lazyValue ()
    Stores.optionMap ()
    Stores.arrayCreate ()
    0
