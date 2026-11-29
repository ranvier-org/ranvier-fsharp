module Rfs.Reactive.Tests.HintTests

open System.IO
open Expecto
open Rfs.Reactive
open Rfs.Reactive.Queries
open Rfs.Reactive.Queries.LensText

/// The project graph of every unit of the Ranvier.View fixture, joined once per run.
let private viewGraph = lazy (Join.build (Fixture.viewFragments ()))

/// The project graph of every unit of the Reactive fixture, joined once per run.
let private graph = lazy (Join.build (Fixture.fragments ()))

let private views = Fixture.viewPath "Views.fs"

let private onLine (marker: string) (s: Site) =
    Path.GetFileName s.File = "Views.fs" && s.Line = Fixture.viewLine "Views.fs" marker

let private one (what: string) (marker: string) (found: 'T list) : 'T =
    match found with
    | [ x ] -> x
    | _ -> failtestf "expected one %s on @%s, found %A" what marker found

/// The node created on the marked line of Views.fs.
let private nodeAt (marker: string) : Site =
    [ for KeyValue(s, _) in viewGraph.Force().Nodes do
          if onLine marker s then
              s ]
    |> one "node" marker

/// The write on the marked line of Views.fs.
let private writeAt (marker: string) : WriteInfo =
    viewGraph.Force().Writes |> List.filter (fun w -> onLine marker w.At) |> one "write" marker

let private bindingHint (marker: string) : BindingHint =
    bindingHints (viewGraph.Force()) views |> List.filter (fun h -> onLine marker h.At) |> one "binding hint" marker

let private fieldHint (marker: string) : FieldHint =
    fieldHints (viewGraph.Force()) views
    |> List.filter (fun h -> onLine marker h.Info.Decl)
    |> one "field hint" marker

let private signalHint (marker: string) : SignalHint =
    signalHints (viewGraph.Force()) views |> List.filter (fun h -> onLine marker h.At) |> one "signal hint" marker

let private bindingText (detail: Detail) (marker: string) =
    text (bindingParts detail views (bindingHint marker))

let private fieldText (detail: Detail) (marker: string) =
    text (fieldParts detail views (fieldHint marker))

/// Every source file of a graph's nodes and writes.
let private files (g: ReactiveGraph) : string list =
    Seq.append (g.Nodes.Keys |> Seq.map (fun s -> s.File)) (g.Writes |> Seq.map (fun w -> w.At.File))
    |> Seq.distinct
    |> List.ofSeq

let private writeAndWakeLenses () : WriteLens list * WakeLens list =
    let lenses =
        [ for g in [ graph.Force(); viewGraph.Force() ] do
              for f in files g -> writeLenses g f, wakeLenses g f ]

    List.collect fst lenses, List.collect snd lenses

/// A site on a line of a made-up file.
let private site (file: string) (line: int) : Site =
    { File = file
      Line = line
      Column = 0
      EndLine = line
      EndColumn = 1 }

let private here = site "Views.fs"

[<Tests>]
let tests =
    testList
        "Reactive.Hints"
        [ testCase "a binding names what it reads and what wakes it"
          <| fun () -> Expect.equal (bindingText short "bText") "reads Count · woken by bump (:40)" "s.Count, written in bump"

          testCase "a binding nothing writes says so"
          <| fun () -> Expect.equal (bindingText short "bAttr") "reads Hidden · nothing writes it" "s.Hidden has no write"

          testCase "a binding that reads no signal says so"
          <| fun () -> Expect.equal (bindingText short "rowBind") "reads no signal" "(cur ()).Name reads no node"

          testCase "an unknown binding withholds nothing writes it"
          <| fun () ->
              let t = bindingText short "pubBind"
              Expect.stringEnds t " + unknown" "publicBar is public: outside code can run it with its own Other"
              Expect.isFalse (t.Contains "nothing writes") $"no claim that nothing writes it: \"{t}\""

          testCase "a field names its writes and counts its readers"
          <| fun () ->
              Expect.equal (fieldText short "fCount") "written in bump (:40) · read by 2 bindings" "Count"
              Expect.equal (fieldText short "fHidden") "never written · read by 1 binding" "Hidden"
              Expect.equal (fieldText short "fSpare") "written in spareWrite (:43) + unknown" "Spare"

          testCase "everything spells out the reasons"
          <| fun () ->
              let spare = fieldText full "fSpare"
              Expect.stringContains spare " + unknown: `Spare` may be read where the graph can't see" "the helper's binding"
              Expect.stringContains spare "`Spare` may hold a signal from code the graph can't see" "the field set's reason"

              let poke =
                  writeLenses (viewGraph.Force()) views
                  |> List.filter (fun l -> onLine "poke" l.At)
                  |> one "write lens" "poke"

              Expect.stringEnds (text (writePartsWith full poke)) "`lone` is passed to code the graph can't see" "lone escapes"

          testCase "a signal's creation line reads as a field does"
          <| fun () ->
              Expect.equal
                  (text (signalParts short views (signalHint "vhidden")))
                  "read by 1 binding · never written"
                  "Hidden's signal"

          testCase "the links go to the sites"
          <| fun () ->
              let parts = bindingParts short views (bindingHint "bText")
              let linksOf (part: string) = parts |> List.filter (fun (t, _) -> t = part) |> one "part" part |> snd
              Expect.equal (linksOf "Count") [ nodeAt "vcount" ] "the signal"
              Expect.equal (linksOf "bump (:40)") [ (writeAt "vbump").At ] "the write"

          testCase "every unknown has a reason"
          <| fun () ->
              let writes, wakes = writeAndWakeLenses ()

              for l in writes do
                  Expect.equal l.Unknown (not l.Why.IsEmpty) $"the write lens at %A{l.At}: %A{l.Why}"

              for l in wakes do
                  Expect.equal l.Unknown (not l.Why.IsEmpty) $"the wake lens at %A{l.At}: %A{l.Why}"

              Expect.exists writes (fun l -> l.Unknown) "some write lens is unknown"
              Expect.exists wakes (fun l -> l.Unknown) "some wake lens is unknown"

          testCase "today's text is unchanged"
          <| fun () ->
              let writes, wakes = writeAndWakeLenses ()

              for l in writes do
                  Expect.equal (writeParts l) (writePartsWith short l) $"the write lens at %A{l.At}"

              for l in wakes do
                  Expect.equal (wake l) (wakeWith short l) $"the wake lens at %A{l.At}"

          testCase "names past three become +N more, and the tooltip has them all"
          <| fun () ->
              let there = site "State.fs"
              let group name (sites: Site list) =
                  { In = Some name
                    File = (List.head sites).File
                    Sites = sites }

              let hint =
                  { At = here 10
                    Reads = [ "X", here 9 ]
                    Writes =
                      [ group "a" [ here 1 ]
                        group "b" [ here 2 ]
                        group "c" [ here 3 ]
                        group "d" [ here 4 ]
                        group "e" [ there 40; there 41 ] ]
                    Why = [] }

              let parts = bindingParts short "Views.fs" hint
              Expect.equal (text parts) "reads X · woken by a (:1), b (:2), c (:3) +2 more" "three names"

              Expect.equal
                  (parts |> List.filter (fun (t, _) -> t = "+2 more") |> one "part" "+2 more" |> snd)
                  [ here 1; here 2; here 3; here 4; there 40; there 41 ]
                  "+2 more links to every site"

              Expect.stringEnds
                  (text (bindingParts { AllNames = true; Reasons = false } "Views.fs" hint))
                  "d (:4), e (State.fs:40, State.fs:41)"
                  "every name, the other file's sites with its name"

          testCase "sites in no definition stand alone"
          <| fun () ->
              let hint =
                  { At = here 10
                    Reads = [ "X", here 9 ]
                    Writes = [ { In = None; File = "Views.fs"; Sites = [ here 28 ] } ]
                    Why = [] }

              let parts = bindingParts short "Views.fs" hint
              Expect.equal (text parts) "reads X · woken by :28" "the line alone"
              Expect.contains parts (":28", [ here 28 ]) "linked to its site" ]
