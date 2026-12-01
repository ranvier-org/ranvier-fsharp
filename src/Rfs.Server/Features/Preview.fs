/// <summary>
/// The two commands a VS Code extension calls to preview Ranvier.View components: <c>ranvier.preview.list</c> answers a
/// file's (or its project's) previewable components, and <c>ranvier.preview.generate</c> the props file of one.
/// </summary>
/// <remarks>
/// Both read the checked files only (PreviewFind, PreviewGenerate), so they answer with the Ranvier analysis off. The
/// stylesheets of a generate request are either CSS files, which the extension resolved to absolute paths, or the full
/// names of F# values and functions, which are looked up in the owning project's check results.
/// </remarks>
module internal Rfs.Server.Features.Preview

open System
open System.IO
open System.Threading
open System.Threading.Tasks
open FSharp.Compiler.Symbols
open Newtonsoft.Json.Linq
open Rfs.Checker
open Rfs.Projects

module P = Rfs.PreviewProtocol

let private attempt (fallback: 'T) (f: unit -> 'T) : 'T =
    try
        f ()
    with
    | :? OperationCanceledException -> reraise ()
    | _ -> fallback

/// The first argument as an object; VS Code passes a command's arguments as one array, so an array's first object too.
let private argument (arguments: JToken[] option) : JObject =
    match arguments with
    | Some args when args.Length > 0 ->
        match args[0] with
        | :? JObject as o -> o
        | :? JArray as a when a.Count > 0 && (a[0] :? JObject) -> a[0] :?> JObject
        | _ -> JObject()
    | _ -> JObject()

let private stringAt (o: JObject) (key: string) : string =
    match o[key] with
    | null -> null
    | t when t.Type = JTokenType.String -> t.Value<string>()
    | _ -> null

let private stringsAt (o: JObject) (key: string) : string[] =
    match o[key] with
    | :? JArray as a -> [| for t in a do if t.Type = JTokenType.String then t.Value<string>() |]
    | _ -> [||]

/// A list request; the scope is "file" unless the argument says "project".
let listRequest (arguments: JToken[] option) : P.ListRequest =
    let o = argument arguments
    let scope = stringAt o "scope"

    {| uri = stringAt o "uri"
       scope = if scope = "project" then scope else "file" |}

let generateRequest (arguments: JToken[] option) : P.GenerateRequest =
    let o = argument arguments

    {| uri = stringAt o "uri"
       key = stringAt o "key"
       stylesheets = stringsAt o "stylesheets" |}

let private isImplementation (path: string) =
    not (path.EndsWith(".fsi", StringComparison.OrdinalIgnoreCase))

/// The file's components, as `project` makes of them, read from its check results.
let private readIn (graph: ProjectGraph) (path: string) (project: PreviewFind.Found list -> 'T) (ct: CancellationToken) : Task<'T> =
    graph.ReadFile(
        path,
        (fun view ->
            let results =
                if view.Whole then
                    view.Result.CheckResultsNotKept
                else
                    view.Result.CheckResults

            project (PreviewFind.find results)),
        ct
    )

let private componentOf (found: PreviewFind.Found) : P.Component =
    let generatable, missing =
        try
            match PreviewGenerate.generate found [] with
            | PreviewGenerate.Text _ -> true, [||]
            | PreviewGenerate.Unbuildable missing -> false, missing
        with
        | :? OperationCanceledException -> reraise ()
        | ex ->
            eprintfn "[ranvierautocomplete] preview generate of %s failed: %O" found.Key ex
            false, [| {| path = ""; typeName = found.Key; reason = "an internal error" |} |]

    {| key = found.Key
       label = found.Label
       shape = found.Shape
       at =
        {| file = Path.GetFullPath found.Range.FileName
           line = found.Range.StartLine
           column = found.Range.StartColumn
           endLine = found.Range.EndLine
           endColumn = found.Range.EndColumn |}
       propsType = found.Props |> Option.map PreviewGenerate.display |> Option.toObj
       generatable = generatable
       missing = missing
       reason = found.Reason |> Option.toObj |}

/// The implementation files of the project the build did not generate, in compile order.
let private sourcesOf (graph: ProjectGraph) : string[] =
    let generated = Set.ofList graph.Spec.GeneratedFiles

    graph.FilesOf
    |> Array.filter (fun f -> isImplementation f && not (generated.Contains f))

/// The previewable components of the file, or of every file of its project for scope "project".
let list (graph: ProjectGraph) (path: string) (scope: string) (ct: CancellationToken) : Task<P.ListAnswer option> =
    task {
        let! components =
            if scope = "project" then
                task {
                    let all = ResizeArray<P.Component>()

                    for file in sourcesOf graph do
                        // A file the graph cannot read (generated or superseded meanwhile) has no components to list.
                        try
                            let! some = readIn graph file (List.map componentOf) ct
                            all.AddRange some
                        with ex when not (ex :? OperationCanceledException) ->
                            ()

                    return all.ToArray()
                }
            else
                task {
                    let! some = readIn graph path (List.map componentOf) ct
                    return Array.ofList some
                }

        return
            Some
                {| protocol = P.Version
                   project = PreviewFind.projectOf (ProjectSpec.toFcsOptions graph.Spec)
                   components = components |}
    }

/// The path that names an entity in source: display names, so a module compiled as CounterModule is Counter.
let rec private entityName (e: FSharpEntity) : string =
    match e.DeclaringEntity with
    | Some parent -> entityName parent + "." + e.DisplayName
    | None ->
        match e.Namespace with
        | Some ns when ns <> "" -> ns + "." + e.DisplayName
        | _ -> e.DisplayName

let private nameOf (v: FSharpMemberOrFunctionOrValue) : string =
    match v.DeclaringEntity with
    | Some e -> entityName e + "." + v.DisplayName
    | None -> v.DisplayName

let private isCss (entry: string) =
    entry.EndsWith(".css", StringComparison.OrdinalIgnoreCase)

/// The values and functions of the project's files that the names spell: the first declaration of each name.
let private resolve (graph: ProjectGraph) (names: string list) (ct: CancellationToken) : Task<Map<string, FSharpMemberOrFunctionOrValue>> =
    task {
        let wanted = Set.ofList names
        let mutable found = Map.empty

        if not wanted.IsEmpty then
            for file in sourcesOf graph do
                if found.Count < wanted.Count then
                    try
                        let! some =
                            graph.ReadFile(
                                file,
                                (fun view ->
                                    let results =
                                        if view.Whole then
                                            view.Result.CheckResultsNotKept
                                        else
                                            view.Result.CheckResults

                                    let rec walk (d: FSharpImplementationFileDeclaration) =
                                        match d with
                                        | FSharpImplementationFileDeclaration.Entity(_, subs) -> List.collect walk subs
                                        | FSharpImplementationFileDeclaration.MemberOrFunctionOrValue(v, _, _) ->
                                            match attempt None (fun () -> Some(nameOf v)) with
                                            | Some name when wanted.Contains name -> [ name, v ]
                                            | _ -> []
                                        | FSharpImplementationFileDeclaration.InitAction _ -> []

                                    match results.ImplementationFile with
                                    | Some impl -> impl.Declarations |> List.collect walk
                                    | None -> []),
                                ct
                            )

                        for name, v in some do
                            if not (found.ContainsKey name) then
                                found <- found.Add(name, v)
                    with ex when not (ex :? OperationCanceledException) ->
                        ()

        return found
    }

/// The reason a component's file was not made: the component's own, else the first thing its props cannot build.
let private whyNot (found: PreviewFind.Found) (missing: P.Missing[]) : string =
    match found.Reason with
    | Some reason -> reason
    | None ->
        let describe (m: P.Missing) =
            (if m.path = "" then m.typeName else m.path) + " (" + m.reason + ")"

        "cannot be generated: " + String.Join("; ", missing |> Array.map describe)

/// The props file of the component the key names in the file, or the reason there is none.
let generate (graph: ProjectGraph) (path: string) (request: P.GenerateRequest) (ct: CancellationToken) : Task<P.GenerateAnswer option> =
    task {
        let! founds = readIn graph path id ct
        let key = request.key

        match founds |> List.tryFind (fun f -> f.Key = key) with
        | None ->
            return
                Some
                    {| protocol = P.Version
                       key = key
                       text = null
                       hash = null
                       reason = "no such component"
                       stylesheets = [||] |}
        | Some found ->
            // A .css entry is a file the extension resolved: it is never looked up, so never left out.
            let! symbols = resolve graph [ for entry in request.stylesheets do if not (isCss entry) then entry ] ct

            let stylesheets =
                [ for entry in request.stylesheets -> entry, (if isCss entry then None else Map.tryFind entry symbols) ]

            let generated = PreviewGenerate.generate found stylesheets
            let left = PreviewGenerate.skipped stylesheets

            return
                Some(
                    match generated with
                    | PreviewGenerate.Text text ->
                        {| protocol = P.Version
                           key = key
                           text = text
                           hash = PreviewGenerate.hash text
                           reason = null
                           stylesheets = left |}
                    | PreviewGenerate.Unbuildable missing ->
                        {| protocol = P.Version
                           key = key
                           text = null
                           hash = null
                           reason = whyNot found missing
                           stylesheets = left |}
                )
    }
