module Program

[<EntryPoint>]
let main _ =
    Core.upd ()
    Core.updPiped ()
    Core.viaUpdate () |> ignore
    Core.viaNested ()
    Core.writeRo ()
    Core.writeKa ()
    0
