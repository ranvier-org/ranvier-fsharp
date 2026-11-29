/// The Ranvier analysis's inlay hints: what a signal write wakes, at the end of the write's line, and, as the display
/// shows them, what a binding reads, what wakes a computation, what a field holds and what reads a signal. Every
/// function is `NoInlining`, so that a caller that names none of Rfs.Reactive's types does not load Rfs.Reactive.dll
/// before a function here runs.
module internal Rfs.Server.RanvierHints

open System.Runtime.CompilerServices
open Ionide.LanguageServerProtocol.Types
open Rfs.Checker
open Rfs.Reactive

/// One hint of a file before it is placed. `Line` is its 0-based line; `Rank` its kind's place on that line (write,
/// binding, wake, field, signal creation); `At` the site it sorts by within its kind and links from; `Reach` the 0-based
/// (line, character) that must lie in a request's range; `Tooltip` none for a write hint unless everything shows.
type private Pending =
    { Line: int
      Rank: int
      At: Site
      Reach: int * int
      Parts: (string * Site list) list
      Tooltip: string option }

/// The order of a file's hints: by line, then by kind (`rank`: write, binding, wake, field, signal creation), then by
/// the position of the site within its kind.
[<MethodImpl(MethodImplOptions.NoInlining)>]
let internal hintOrder (line: int) (rank: int) (at: Site) = line, rank, at.Line, at.Column

/// The hints of `path` that `shown` shows, from the project's last graph, in line, then kind, then column order; none
/// while the project has no graph. A write, binding or signal-creation hint sits on its site's last line, a wake hint on
/// its computation's first line, a field hint on its declaration's line (ruling 7).
[<MethodImpl(MethodImplOptions.NoInlining)>]
let private pending (service: ReactiveService) (graph: ProjectGraph) (path: string) (shown: HintDisplay.HintShown) : Pending list =
    match service.GraphOf graph with
    | ValueNone -> []
    | ValueSome g ->
        let detail = if shown.Everything then Queries.LensText.full else Queries.LensText.short
        let tip: Queries.LensText.Detail = { AllNames = true; Reasons = shown.Everything }

        // Under everything its tooltip holds its full text, as each new hint's does; else it has none
        let write (l: Queries.WriteLens) =
            let parts = Queries.LensText.writePartsWith detail l

            { Line = l.At.EndLine - 1
              Rank = 0
              At = l.At
              Reach = l.At.EndLine - 1, l.At.EndColumn
              Parts = parts
              Tooltip = if shown.Everything then Some(Queries.LensText.text parts) else None }

        // A hint of a kind the display design adds: on the site's last line, or its first with `first`
        let added (rank: int) (first: bool) (at: Site) (parts: Queries.LensText.Detail -> (string * Site list) list) =
            let line, reach = if first then at.Line - 1, (at.Line - 1, at.Column) else at.EndLine - 1, (at.EndLine - 1, at.EndColumn)

            { Line = line
              Rank = rank
              At = at
              Reach = reach
              Parts = parts detail
              Tooltip = Some(Queries.LensText.text (parts tip)) }

        [ if shown.Writes then
              for l in Queries.writeLenses g path -> write l

          if shown.Bindings then
              for h in Queries.bindingHints g path -> added 1 false h.At (fun d -> Queries.LensText.bindingParts d path h)

          if shown.WakeHints then
              for l in Queries.wakeLenses g path -> added 2 true l.At (fun d -> [ Queries.LensText.wakeWith d l, l.WriteSites ])

          if shown.Fields then
              for h in Queries.fieldHints g path -> added 3 true h.Info.Decl (fun d -> Queries.LensText.fieldParts d path h)

          if shown.Everything then
              for h in Queries.signalHints g path -> added 4 false h.At (fun d -> Queries.LensText.signalParts d path h) ]
        |> List.sortBy (fun p -> hintOrder p.Line p.Rank p.At)

/// One hint for each hint of `path` that `shown` shows and whose site reaches inside `range`, at the end of its line,
/// whose label parts are the segments of its text. A segment that lists sites links to them as the references lens
/// does. `lines` is the text of `path`, split at line feeds with any carriage return removed; a hint whose line is not in
/// it is left out.
[<MethodImpl(MethodImplOptions.NoInlining)>]
let hints
    (service: ReactiveService)
    (graph: ProjectGraph)
    (path: string)
    (lines: string[])
    (range: Range)
    (shown: HintDisplay.HintShown)
    : InlayHint[] =
    let uri = Paths.toUri path

    let inside (line: int) (character: int) =
        let line = uint32 line
        let character = uint32 character

        (range.Start.Line < line || (range.Start.Line = line && range.Start.Character <= character))
        && (line < range.End.Line || (line = range.End.Line && character <= range.End.Character))

    [| for p in pending service graph path shown do
           let reachLine, reachCharacter = p.Reach

           if p.Line >= 0 && p.Line < lines.Length && inside reachLine (max 0 reachCharacter) then
               let parts =
                   [| for text, sites in p.Parts ->
                          { Value = text
                            Tooltip = None
                            Location = None
                            Command =
                              if sites.IsEmpty then
                                  None
                              else
                                  Some(CodeLens.ranvierCommand uri (p.At.Line - 1) p.At.Column text sites) } |]

               { Position =
                   { Line = uint32 p.Line
                     Character = uint32 lines[p.Line].Length }
                 Label = U2.C2 parts
                 Kind = None
                 TextEdits = None
                 Tooltip = p.Tooltip |> Option.map U2.C1
                 PaddingLeft = Some true
                 PaddingRight = None
                 Data = None } |]

/// The (0-based line, text) of each hint `path` has now under `shown`, in the order `hints` gives them: what a client
/// shows, to tell whether it must ask again. A tooltip that says more than its label is told with it, so a name cut to
/// `+N more` that changes is told too.
[<MethodImpl(MethodImplOptions.NoInlining)>]
let hintTexts (service: ReactiveService) (graph: ProjectGraph) (path: string) (shown: HintDisplay.HintShown) : (int * string) list =
    [ for p in pending service graph path shown ->
          let label = Queries.LensText.text p.Parts

          match p.Tooltip with
          | Some tip when tip <> label -> p.Line, label + "\n" + tip
          | _ -> p.Line, label ]
