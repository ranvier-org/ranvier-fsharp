module Program

[<EntryPoint>]
let main _ =
    Friends.touchShared ()
    Friends.touchAlone ()
    0
