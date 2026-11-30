/// Whether a project references Ranvier. It names no Rfs.Reactive type and holds no module-level value, so calling it
/// loads nothing of the analysis.
module internal Rfs.Server.RanvierReference

open System
open System.IO
open Rfs.Checker

/// Only projects with a -r: option whose file name is Ranvier.dll are analysed
let ofGraph (graph: ProjectGraph) : bool =
    graph.Spec.OtherOptions
    |> List.exists (fun o ->
        o.StartsWith("-r:", StringComparison.Ordinal)
        && String.Equals(Path.GetFileName(o.Substring 3), "Ranvier.dll", StringComparison.OrdinalIgnoreCase))
