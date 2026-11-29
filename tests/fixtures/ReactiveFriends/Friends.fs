module Friends

open Ranvier
open Ranvier.Api

// Nothing in the project reads shared, but the assembly gives its internals to Friend, which may.
let internal shared = createSignal 0 // @shared
let internal touchShared () = shared.Value <- 1 // @touchShared

// Private: no friend can reach it, so nothing reads it.
let private alone = createSignal 0 // @alone
let internal touchAlone () = alone.Value <- 1 // @touchAlone
