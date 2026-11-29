module Counter

open Ranvier.Api

// Display.fs reads count: while the graph has no fragments of Display.fs, nothing it has reads count.
let internal count = createSignal 0 // @counted
let internal bump () = count.Value <- count.Value + 1 // @bump
