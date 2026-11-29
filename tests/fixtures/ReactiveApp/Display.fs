module Display

open Ranvier.Api

let internal watcher = createEffect (fun () -> printfn "%d" Counter.count.Value) // @display
