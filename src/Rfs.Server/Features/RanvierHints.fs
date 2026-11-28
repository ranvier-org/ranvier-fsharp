/// The Ranvier analysis's inlay hints: what a signal write wakes, at the end of the write's line. Every function is
/// `NoInlining`, so that a caller that names none of Rfs.Reactive's types does not load Rfs.Reactive.dll before a
/// function here runs.
module internal Rfs.Server.RanvierHints

open System.Runtime.CompilerServices
open Ionide.LanguageServerProtocol.Types
open Rfs.Checker
open Rfs.Reactive

/// The write lenses of `path` from the project's last graph, in line then column order; none while the project has no
/// graph
[<MethodImpl(MethodImplOptions.NoInlining)>]
let private writes (service: ReactiveService) (graph: ProjectGraph) (path: string) : Queries.WriteLens list =
    match service.GraphOf graph with
    | ValueSome g -> Queries.writeLenses g path |> List.sortBy (fun l -> l.At.EndLine, l.At.Line, l.At.Column)
    | ValueNone -> []

/// One hint for each write that ends inside `range`, at the end of its line, whose label parts are the segments of the
/// write's text. A segment that lists sites links to them as the references lens does. `lines` is the text of `path`,
/// split at line feeds with any carriage return removed; a write whose line is not in it gets no hint.
[<MethodImpl(MethodImplOptions.NoInlining)>]
let hints
    (service: ReactiveService)
    (graph: ProjectGraph)
    (path: string)
    (lines: string[])
    (range: Range)
    : InlayHint[] =
    let uri = Paths.toUri path

    let inside (line: int) (character: int) =
        let line = uint32 line
        let character = uint32 character

        (range.Start.Line < line || (range.Start.Line = line && range.Start.Character <= character))
        && (line < range.End.Line || (line = range.End.Line && character <= range.End.Character))

    [| for l in writes service graph path do
           let line = l.At.EndLine - 1

           if line >= 0 && line < lines.Length && inside line (max 0 l.At.EndColumn) then
               let parts =
                   [| for text, sites in Queries.LensText.writeParts l ->
                          { Value = text
                            Tooltip = None
                            Location = None
                            Command =
                              if sites.IsEmpty then
                                  None
                              else
                                  Some(CodeLens.ranvierCommand uri (l.At.Line - 1) l.At.Column text sites) } |]

               { Position =
                   { Line = uint32 line
                     Character = uint32 lines[line].Length }
                 Label = U2.C2 parts
                 Kind = None
                 TextEdits = None
                 Tooltip = None
                 PaddingLeft = Some true
                 PaddingRight = None
                 Data = None } |]

/// The (0-based line, text) of each hint `path` has now, in the order `hints` gives them: what a client shows, to tell
/// whether it must ask again
[<MethodImpl(MethodImplOptions.NoInlining)>]
let hintTexts (service: ReactiveService) (graph: ProjectGraph) (path: string) : (int * string) list =
    [ for l in writes service graph path -> l.At.EndLine - 1, Queries.LensText.write l ]
