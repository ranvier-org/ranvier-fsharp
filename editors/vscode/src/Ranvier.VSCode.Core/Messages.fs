/// The messages between the extension host and the graph webview. Anonymous records, as in the server's protocol:
/// postMessage copies plain objects, and Fickl compiles an anonymous record to one. Every message has a tag; a field a
/// tag does not use is null (or false, or 0).
module Ranvier.VSCode.Messages

module P = Rfs.GraphProtocol

/// How the webview draws, from the ranvier.graph settings
type ViewOptions =
    {| // "LR" or "TB"
       flow: string
       iterations: int
       showWrites: bool
       showFields: bool
       // Draw at most this many vertices: past it, the view asks for a scope or a filter first
       renderLimit: int
       // Animate pan and zoom, and fade a refresh in
       animate: bool |}

/// From the host: "graph" (a new answer, or the same one with new options), "select" (the vertex at the cursor),
/// "details" (the answer to a "details" request), "busy", "error", "theme"
type ToView =
    {| tag: string
       graph: P.Graph
       options: ViewOptions
       // With "select": a vertex id; with "graph": the vertex to keep or bring into view
       select: string
       // With "details": the id it is for, and the answer, which may be null
       id: string
       details: P.Details
       // With "busy": whether a request is running; with "error": the message
       busy: bool
       message: string
       // With "graph": a new view (another file, scope or project), which the webview fits and draws from its defaults;
       // false for a refresh of the same view, which keeps its place
       fit: bool
       // With "graph": when the graph was saved (milliseconds since 1970), for a saved graph drawn until the server
       // answers; 0 for the server's answer
       saved: float |}

/// From the webview: "ready" (once mounted), "reveal" (open `at` in an editor), "details" (ask for the details of the
/// vertex `id` of `kind` at `at`), "refresh", "scope" (switch to `scope`), "export" (in `format`: "mermaid", "dot" or
/// "json"), "selected" (the vertex now selected, for the cursor-follow and the tree)
type FromView =
    {| tag: string
       at: P.Range
       id: string
       kind: string
       scope: string
       format: string |}

let toView (tag: string) : ToView =
    {| tag = tag
       graph = Unchecked.defaultof<_>
       options = Unchecked.defaultof<_>
       select = null
       id = null
       details = Unchecked.defaultof<_>
       busy = false
       message = null
       fit = false
       saved = 0. |}

let fromView (tag: string) : FromView =
    {| tag = tag
       at = Unchecked.defaultof<_>
       id = null
       kind = null
       scope = null
       format = null |}
