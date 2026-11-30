namespace Rfs.Agent

open System
open System.IO
open System.Runtime.CompilerServices
open System.Text.Json.Nodes
open Newtonsoft.Json
open Newtonsoft.Json.Linq
open Rfs.Checker
open Rfs.Server

module P = Rfs.GraphProtocol

/// What a Ranvier query is about
[<RequireQualifiedAccess>]
type internal RanvierScope =
    | Workspace
    /// A file: its path, absolute or relative to the workspace root
    | File of string
    /// A project: its name, its file name or its path
    | Project of string

/// The questions the daemon answers about the Ranvier graph
[<RequireQualifiedAccess>]
type internal RanvierQuery =
    | Status
    | Graph of RanvierScope * max: int
    /// What starts on a line of a file, narrowed to a 1-based column when one is given
    | At of file: string * line: int * column: int option
    | Find of name: string * RanvierScope
    | Hazards of RanvierScope * code: string option * all: bool

/// The answers of the `ranvier` op, made from the graphs of the service. Each function is NoInlining and is called
/// only while a service exists, so Rfs.Reactive is loaded no earlier.
module internal RanvierCommands =
    let private ordinal = StringComparison.Ordinal

    let private sameFile (a: string) (b: string) =
        String.Equals(Path.GetFullPath a, Path.GetFullPath b, StringComparison.OrdinalIgnoreCase)

    /// The analysed projects, those with a graph, the files read from the cache, and the implementation files of the
    /// analysed projects
    [<MethodImpl(MethodImplOptions.NoInlining)>]
    let counts (service: ReactiveService) (workspace: Workspace) : struct (int * int * int * int) =
        let analysed = workspace.Projects |> List.filter service.IsAnalysed
        let built = analysed |> List.filter (fun g -> (service.GraphOf g).IsSome) |> List.length

        let files =
            analysed
            |> List.sumBy (fun g ->
                g.FilesOf
                |> Array.filter (fun f -> not (f.EndsWith(".fsi", StringComparison.OrdinalIgnoreCase)))
                |> Array.length)

        struct (analysed.Length, built, service.CacheHits, files)

    /// `GraphExport.status` as System.Text.Json: protocol, stamp and projects
    [<MethodImpl(MethodImplOptions.NoInlining)>]
    let statusJson (service: ReactiveService) (workspace: Workspace) (stamp: int) : JsonObject =
        JsonNode.Parse(JsonConvert.SerializeObject(GraphExport.status service workspace stamp)).AsObject()

    let private scopeRequest (scope: string) (uri: string) : JToken[] option =
        let o = JObject()
        o["scope"] <- JValue scope
        o["maxNodes"] <- JValue 2000

        if not (isNull uri) then
            o["uri"] <- JValue uri

        Some [| o :> JToken |]

    let private fullPathOf (root: string) (file: string) : string =
        Path.GetFullPath(Path.Combine(root, file.Trim().Trim('"')))

    /// The request for a scope, or the error `rfs check` gives for a file or project no loaded project has
    let private requestOf (workspace: Workspace) (root: string) (scope: RanvierScope) : Result<JToken[] option, string> =
        match scope with
        | RanvierScope.Workspace -> Ok(scopeRequest "workspace" null)
        | RanvierScope.File f ->
            let full = fullPathOf root f

            if not (File.Exists full) then
                Error $"File not found: {WorkspaceRoot.relativePath root full}"
            elif workspace.OwnersOf full |> List.isEmpty then
                Error $"File does not belong to any loaded F# project: {WorkspaceRoot.relativePath root full}"
            else
                Ok(scopeRequest "file" (Paths.toUri full))
        | RanvierScope.Project p ->
            let q = p.Trim().Trim('"')
            let full = fullPathOf root q

            let matched =
                workspace.Projects
                |> List.tryFind (fun g ->
                    sameFile g.Spec.ProjectFile full
                    || String.Equals(Path.GetFileNameWithoutExtension g.Spec.ProjectFile, q, StringComparison.OrdinalIgnoreCase)
                    || String.Equals(Path.GetFileName g.Spec.ProjectFile, q, StringComparison.OrdinalIgnoreCase))

            match matched with
            | None -> Error $"Project not found among loaded projects: {q}"
            | Some g ->
                match g.FilesOf |> Array.tryHead with
                | Some first -> Ok(scopeRequest "project" (Paths.toUri first))
                | None -> Error $"Project has no source files: {q}"

    let private rangeObject (r: P.Range) : JObject =
        let o = JObject()
        o["file"] <- JValue r.file
        o["line"] <- JValue r.line
        o["column"] <- JValue r.column
        o["endLine"] <- JValue r.endLine
        o["endColumn"] <- JValue r.endColumn
        o

    /// The id with the reasons behind the unknowns the details of it hold
    let private whyOf (service: ReactiveService) (workspace: Workspace) (kind: string) (id: string) (at: P.Range) : string * string list =
        let request = JObject()
        request["kind"] <- JValue kind
        request["at"] <- rangeObject at

        match GraphExport.details service workspace (Some [| request :> JToken |]) with
        | Some d -> id, List.ofArray d.why
        | None -> id, []

    /// Whether the range holds the 1-based column; any column when none is given
    let private holds (column: int option) (r: P.Range) =
        match column with
        | None -> true
        | Some c ->
            // The columns of a range are 0-based
            let c0 = c - 1
            c0 >= r.column && (r.endLine > r.line || c0 < r.endColumn)

    let private statusLines (service: ReactiveService) (workspace: Workspace) (stamp: int) : string =
        let s = GraphExport.status service workspace stamp

        if s.projects.Length = 0 then
            "ranvier: no loaded project references Ranvier; nothing to show"
        else
            String.Join(
                "\n",
                [ for p in s.projects ->
                      let built = if p.built then "built" else "not built"
                      let complete = if p.complete then "complete" else "incomplete"
                      $"{p.name}: {built}, {complete}, {p.nodes} nodes, {p.writes} writes" ]
            )

    /// The answer to one query, in the compact text format. `Error` for a file or project no loaded project has.
    [<MethodImpl(MethodImplOptions.NoInlining)>]
    let answer (service: ReactiveService) (workspace: Workspace) (root: string) (stamp: int) (query: RanvierQuery) : Result<string, string> =
        let graphOf request = GraphExport.graph service workspace stamp request

        match query with
        | RanvierQuery.Status -> Ok(statusLines service workspace stamp)
        | RanvierQuery.Graph(scope, max) ->
            requestOf workspace root scope
            |> Result.map (fun request -> RanvierFormat.graph root (graphOf request) max)
        | RanvierQuery.Hazards(scope, code, all) ->
            requestOf workspace root scope
            |> Result.map (fun request -> RanvierFormat.hazards root (graphOf request) code all 200)
        | RanvierQuery.Find(name, scope) ->
            requestOf workspace root scope
            |> Result.map (fun request ->
                let g = graphOf request

                let ids =
                    [ for n in g.nodes do
                          if String.Equals(n.label, name, ordinal) || String.Equals(n.name, name, ordinal) then
                              yield n.id
                      for f in g.fields do
                          if String.Equals(f.field, name, ordinal) then
                              yield f.id ]

                if ids.IsEmpty then
                    $"no Ranvier node or field is named {name}"
                else
                    RanvierFormat.items root g ids Map.empty)
        | RanvierQuery.At(file, line, column) ->
            requestOf workspace root (RanvierScope.File file)
            |> Result.map (fun request ->
                let g = graphOf request
                let full = fullPathOf root file
                let here (r: P.Range) = r.line = line && holds column r && sameFile r.file full

                let found =
                    [ for n in g.nodes do
                          if here n.at then
                              yield whyOf service workspace "node" n.id n.at
                      for w in g.writes do
                          if here w.at then
                              yield whyOf service workspace "write" w.id w.at
                      for f in g.fields do
                          if here f.at then
                              yield whyOf service workspace "field" f.id f.at ]

                if found.IsEmpty then
                    $"nothing of the Ranvier graph starts on {WorkspaceRoot.relativePath root full}:{line}"
                else
                    let why = found |> List.filter (fun (_, w) -> not w.IsEmpty) |> Map.ofList
                    RanvierFormat.items root g (found |> List.map fst) why)
