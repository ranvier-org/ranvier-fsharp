module Program

[<EntryPoint>]
let main _ =
    Views.mountIt () |> ignore
    0
