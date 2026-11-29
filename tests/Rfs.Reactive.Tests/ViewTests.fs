module Rfs.Reactive.Tests.ViewTests

open System.IO
open Expecto
open FSharp.Compiler.Symbols
open Rfs.Reactive

/// The project graph of every unit of the Ranvier.View fixture, joined once per run.
let private graph = lazy (Join.build (Fixture.viewFragments ()))

let private file = "Views.fs"

let private onLine (marker: string) (s: Site) =
    Path.GetFileName s.File = file && s.Line = Fixture.viewLine file marker

/// The one node on the marked line of Views.fs that the filter keeps.
let private nodeWhere (keep: NodeInfo -> bool) (marker: string) : Site =
    let found =
        [ for KeyValue(s, info) in graph.Force().Nodes do
              if onLine marker s && keep info then
                  s ]

    match found with
    | [ s ] -> s
    | found -> failtestf "expected one node on @%s, found %A" marker found

/// The node created on the marked line.
let private nodeAt (marker: string) : Site = nodeWhere (fun _ -> true) marker

/// The binding node of the lambda on the marked line.
let private bindingAt (marker: string) : Site =
    nodeWhere (fun info -> info.Kind = Binding) marker

let private infoOf (s: Site) : NodeInfo = graph.Force().Nodes[s]

let private readersOf (marker: string) : (Site * Certainty) list =
    match graph.Force().Readers.TryGetValue(nodeAt marker) with
    | true, readers -> readers
    | _ -> []

/// The write on the marked line.
let private writeAt (marker: string) : WriteInfo =
    match graph.Force().Writes |> List.filter (fun w -> onLine marker w.At) with
    | [ w ] -> w
    | found -> failtestf "expected one write on @%s, found %A" marker found

/// The FieldInfo of Views.State's field.
let private stateField (field: string) : FieldInfo =
    match graph.Force().Fields |> List.filter (fun i -> i.Holder = "Views.State" && i.Field = field) with
    | [ i ] -> i
    | found -> failtestf "expected one FieldInfo for Views.State.%s, found %A" field found

[<Tests>]
let tests =
    testList
        "Reactive.View"
        [ testCase "a yielded lambda is a binding that reads the instance's field"
          <| fun () ->
              let binding = bindingAt "bLabel"
              Expect.equal (infoOf binding).Kind Binding "the lambda yielded into the button"
              Expect.contains (readersOf "vlabel") (binding, Must) "s.Label is the label setup stored"

          testCase "attribute, show, style and from bindings read their signals"
          <| fun () ->
              for node, binding in [ "vhidden", "bAttr"; "vshown", "bShow"; "vstyled", "bStyle"; "vlabel", "bFrom" ] do
                  Expect.contains (readersOf node |> List.map fst) (bindingAt binding) $"@{binding} reads @{node}"

          testCase "an SVG element's attribute binding reads its signal"
          <| fun () -> Expect.contains (readersOf "vtint" |> List.map fst) (bindingAt "bSvgAttr") "filter.attribute's lambda reads s.Tint"

          testCase "each's items are a binding"
          <| fun () -> Expect.contains (readersOf "vitems" |> List.map fst) (bindingAt "bEach") "the items lambda reads s.Items"

          testCase "a handler's writes run at top level"
          <| fun () ->
              let write = writeAt "vbump"
              Expect.equal write.Contexts [ TopLevel ] "the click handler runs outside any batch and tracked body"
              Expect.equal write.Writer None "no computation's run"
              Expect.equal write.Targets [ nodeAt "vcount" ] "s.Count of the handler's instance"

          testCase "the instance is what setup returns"
          <| fun () ->
              Expect.isFalse (writeAt "vbump").TargetUnknown "bar's instance is the State setup builds"
              Expect.isFalse (writeAt "vlabelw").TargetUnknown "bar's instance is the State setup builds"

          testCase "a placed hook reads nothing reactively"
          <| fun () ->
              Expect.isEmpty (readersOf "vhooked") "mounted runs once, untracked"
              Expect.isFalse (infoOf (nodeAt "vhooked")).UnknownReaders "the hook's body is walked, not opaque"

          testCase "props come from what the project renders"
          <| fun () ->
              let write = writeAt "startWrite"
              Expect.equal write.Targets [ nodeAt "vrender" ] "props.Start is the signal mountIt renders with"
              Expect.isFalse write.TargetUnknown "viewApp is private, and mountIt renders it"

          testCase "a public component's props are unknown"
          <| fun () ->
              let write = writeAt "seedWrite"
              Expect.isTrue write.TargetUnknown "outside code may render publicApp with its own props"
              Expect.contains write.Targets (nodeAt "mountPublic") "and the project renders it with its own Seed"

          testCase "a public template's instance is unknown"
          <| fun () ->
              Expect.isTrue (infoOf (bindingAt "pubBind")).ReadsUnknown "outside code may mount publicBar over its own Other"
              Expect.isFalse (infoOf (bindingAt "bLabel")).ReadsUnknown "bar is private"

          testCase "a binding given through a project function is unknown, not missed"
          <| fun () ->
              Expect.isTrue (infoOf (nodeAt "vspare")).UnknownReaders "helper hands its parameter to disabled as a function value"

          testCase "a binding is many"
          <| fun () -> Expect.isTrue (infoOf (bindingAt "bText")).Many "one binding per mounted instance"

          testCase "props given to a component the graph did not build escape"
          <| fun () ->
              // mountWith is public: outside code chooses c, whose setup then receives lone.
              Expect.isTrue (infoOf (nodeAt "lone")).Escapes "lone goes to a component outside code may supply"

          testCase "an instance given to a template the graph did not build escapes"
          <| fun () ->
              // makeWith is public: outside code chooses t, whose bindings and handlers then receive setupLent's Lent.
              Expect.isTrue (infoOf (nodeAt "lent")).Escapes "the Lent setupLent builds goes to an outside template"

          testCase "an instance handed through a generic wrapper escapes"
          <| fun () ->
              // card composes its parameter into its template: makeCarded's outside t reaches setupLent2's Lent2 through it.
              Expect.isTrue (infoOf (nodeAt "l3")).Escapes "the Lent2 setupLent2 builds goes to an outside template"

          testCase "a template built from project parts stays the project's through a project function"
          <| fun () ->
              // framed gets div () { bar }: a view value of two parts (its own and bar), no choice between nodes.
              Expect.isFalse (writeAt "vbump").TargetUnknown "bar's instance stays the State setup builds"
              Expect.isFalse (infoOf (nodeAt "vcount")).Escapes "framed keeps its template"

          testCase "a project-built component keeps its props"
          <| fun () ->
              Expect.isFalse (writeAt "startWrite").TargetUnknown "viewApp, which mountIt renders, is the project's"
              Expect.isFalse (writeAt "vbump").TargetUnknown "bar, which viewApp mounts, is the project's"
              Expect.isFalse (infoOf (nodeAt "vcount")).Escapes "State reaches only the project's templates"

          testCase "a public part exposes its instance"
          <| fun () ->
              // Outside code may put publicPart into a template of its own, over a PartState of its own.
              let write = writeAt "partWrite"
              Expect.isTrue write.TargetUnknown "s may be an outside PartState"
              Expect.contains write.Targets (nodeAt "partSignal") "and the one setupPart builds"

          testCase "a value Ranvier.View hands to a function value from outside escapes"
          <| fun () ->
              // runSneak and renderWithSetup are public: outside code gives the handler and the setup.
              let sneak = infoOf (nodeAt "sneakNode")
              Expect.isTrue sneak.Escapes "the handler outside code gives receives the Sneak setupSneak builds"
              Expect.isTrue (infoOf (nodeAt "sneakProp")).Escapes "the setup outside code gives receives props.SP"

          testCase "a write to a node a function value from outside may read is not dead"
          <| fun () ->
              let write = writeAt "sneakPoke"
              let lens = Queries.writeLenses (graph.Force()) write.At.File |> List.find (fun l -> l.At = write.At)
              Expect.isFalse lens.WakesNothing "the outside setup may read props.SP in an effect"

              let violated =
                  Hazards.all (graph.Force())
                  |> List.filter (fun h -> h.Code = "RVR003" && h.At = write.At && h.Verdict = Hazards.Verdict.Violated)

              Expect.isEmpty violated "no dead-write warning on a node outside code may read"

          testCase "a project lambda given through a parameter receives the instance"
          <| fun () ->
              // viaParam hands its parameter to disabled; the lambda bar gives it passes its instance to Console.WriteLine.
              Expect.isTrue (infoOf (nodeAt "leakedNode")).Escapes "the Leaked setupLeaked builds reaches Console.WriteLine"
              Expect.isFalse (infoOf (nodeAt "vcount")).Escapes "helper's lambda only reads s.Spare: State stays the project's"

          testCase "a function value the walk does not follow may be any function"
          <| fun () ->
              // viaParam2 gets a lambda at one call and pick's result at the other, which passes its instance on.
              Expect.isTrue (infoOf (nodeAt "mixedNode")).Escapes "pick's function reaches Console.WriteLine with the Mixed"

          testCase "a public Component<P> exposes its props and its template's instance"
          <| fun () ->
              // Ranvier.View 0.2.0 to 0.7.0's TemplateComponent.Root is public: outside code that holds publicHidden can take
              // hiddenBar's handler from it and run it with an instance of its own. A private component hides both.
              let props = writeAt "hiddenProps"
              Expect.isTrue props.TargetUnknown "outside code may render publicHidden with its own props"
              Expect.contains props.Targets (nodeAt "mountHidden") "and the project renders it with its own HP"
              Expect.isTrue (writeAt "hiddenWrite").TargetUnknown "s may be an instance outside code gives Root's handler"

              let kept = writeAt "keptProps"
              Expect.isFalse kept.TargetUnknown "keptApp is private, and mountKept renders it"
              Expect.equal kept.Targets [ nodeAt "mountKept" ] "props.KP is the signal mountKept renders with"
              Expect.isFalse (writeAt "keptWrite").TargetUnknown "keptBar's instance is the Kept setupKept builds"

          testCase "a property writer is not a handler"
          <| fun () ->
              // propertyWith's writer runs in the render effect's commit: unmodelled, as a lambda given to opaque code is.
              let write = writeAt "mirrorWrite"
              Expect.notEqual write.Contexts [ TopLevel ] "not an event handler's context"
              Expect.contains write.Contexts UnknownContext "Ranvier.View runs it where the graph cannot see"
              Expect.isTrue write.MayRunUnseen "the writer may run in code the graph cannot see"

          testCase "a unit that uses only Ranvier.View is not skipped"
          <| fun () ->
              // row touches no Ranvier symbol and no holder, but its template has a binding.
              let graph, _ = Fixture.loadView ()
              let path, results = Fixture.viewCheckResults file
              let uses = results.GetAllUsesOfAllSymbolsInFile() |> Array.ofSeq

              let line =
                  uses |> Array.pick (fun su -> if su.IsFromDefinition && su.Symbol.DisplayName = "row" then Some su.Range.StartLine else None)

              let first, last =
                  graph.DeclarationLines(path, File.ReadAllText path) |> Array.find (fun (s, e) -> s <= line && line <= e)

              let inRow = uses |> Array.filter (fun su -> su.Range.StartLine >= first && su.Range.StartLine <= last)
              Expect.isNonEmpty inRow "row's span has symbol uses"
              Expect.isFalse (Extract.canSkip ApiModel.core inRow) "Component.template and the element CE are Ranvier.View's"

          testCase "rebase moves a handler's site and keeps instance and props keys"
          <| fun () ->
              let at (n: int) : Site =
                  { File = "Synthetic.fs"
                    Line = n
                    Column = 0
                    EndLine = n
                    EndColumn = 1 }

              let fragment =
                  { File = "Synthetic.fs"
                    StartLine = 1
                    Events =
                      [ Write(Bound(InstanceOf "T"), at 2, Must, AlwaysDiffers, at 2, [ Handler(at 3); ModuleInit ])
                        Exposes(Local(at 4), PropsOf "P") ]
                    Defines = []
                    Opaque = false }

              Expect.equal
                  (Fragment.rebase 3 fragment).Events
                  [ Write(Bound(InstanceOf "T"), at 4, Must, AlwaysDiffers, at 4, [ Handler(at 5); ModuleInit ])
                    Exposes(Local(at 6), PropsOf "P") ]
                  "every site moved by 2"

          testCase "a node is labelled by the field it is stored into"
          <| fun () ->
              let count = infoOf (nodeAt "vcount")
              Expect.equal count.Label "Count" "setup stores it into State.Count"
              Expect.equal count.Name "signal at line 29" "Name keeps its kind and line"

          testCase "a module value's node is labelled by the value"
          <| fun () -> Expect.equal (infoOf (nodeAt "mirror")).Label "mirror" "let private mirror = createSignal 0"

          testCase "a write is in the function that holds it"
          <| fun () ->
              Expect.equal (writeAt "vbump").In (Some "bump") "s.Count.Value <- s.Count.Value + 1 is in bump"
              Expect.equal (writeAt "startWrite").In (Some "setup") "props.Start.Value <- 2 is in setup"

          testCase "a write in a template value's handler is in the value"
          <| fun () ->
              Expect.equal (writeAt "hiddenWrite").In (Some "hiddenBar") "the click handler is part of hiddenBar's value"

          testCase "a field lists the nodes stored into it"
          <| fun () ->
              for field, decl, node in [ "Count", "fCount", "vcount"; "Hidden", "fHidden", "vhidden" ] do
                  let info = stateField field
                  Expect.isTrue (onLine decl info.Decl) $"{field} is declared on @{decl}"
                  Expect.equal info.Nodes [ nodeAt node ] $"setup stores @{node} into {field}"
                  Expect.isFalse info.Unknown $"every read of s.{field} is through a State setup builds"

          testCase "a field read through code the graph can't see is unknown"
          <| fun () ->
              let spare = stateField "Spare"
              Expect.isTrue (onLine "fSpare" spare.Decl) "Spare is declared on @fSpare"
              Expect.equal spare.Nodes [ nodeAt "vspare" ] "setup stores @vspare into Spare"
              Expect.isTrue spare.Unknown "helper's lambda (@bHelper) reads s.Spare from a parameter the graph can't see"

          testCase "a field that holds no node has no FieldInfo"
          <| fun () ->
              let fields = graph.Force().Fields
              Expect.isEmpty (fields |> List.filter (fun i -> i.Holder = "Views.Item")) "Item's Name holds a string"
              Expect.isTrue (fields |> List.forall (fun i -> not i.Nodes.IsEmpty)) "every FieldInfo holds a node"
              Expect.equal fields (List.sortBy (fun i -> i.Decl) fields) "sorted by declaration"

          testCase "a holder type's declaration is a leaf of its own unit"
          <| fun () ->
              let project, _ = Fixture.loadView ()
              let path, results = Fixture.viewCheckResults file
              let spans = project.DeclarationLines(path, File.ReadAllText path)
              let units = Extract.units results.ImplementationFile.Value spans

              let declaredAt (name: string) =
                  results.GetAllUsesOfAllSymbolsInFile()
                  |> Seq.pick (fun su ->
                      match su.Symbol with
                      | :? FSharpEntity when su.IsFromDefinition && su.Symbol.DisplayName = name -> Some su.Range.StartLine
                      | _ -> None)

              // (the unit's first line, whether the leaf carries no members) for each Entity leaf of the type.
              let entityLeaves (name: string) =
                  [ for first, leaves in units do
                        for d in leaves do
                            match d with
                            | FSharpImplementationFileDeclaration.Entity(e, subs) when e.DisplayName = name ->
                                yield first, subs.IsEmpty
                            | _ -> () ]

              let line = declaredAt "State"
              let first, _ = spans |> Array.find (fun (s, e) -> s <= line && line <= e)
              Expect.equal (entityLeaves "State") [ first, true ] "State's declaration is a leaf of the unit holding its line"
              Expect.isEmpty (entityLeaves "Item") "Item = { Name: string } is not a holder" ]
