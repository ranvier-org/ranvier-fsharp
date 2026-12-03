/// The extension's settings (package.json contributes.configuration), read in one go
module Ranvier.VSCode.Settings

open Ranvier.VSCode.Messages

type Settings =
    { DefaultScope: string
      MaxNodes: int
      RenderLimit: int
      Flow: string
      LayoutIterations: int
      ShowWrites: bool
      ShowFields: bool
      Animate: bool
      /// "off", "onSave" or "onType"
      AutoRefresh: string
      RefreshDelay: int
      FollowCursor: bool
      RetainContext: bool
      /// Keep the view's last graph in .ionide/ranvier/view.json, and draw it in a new view until the server answers
      Cache: bool
      TreeView: bool
      StatusBar: bool
      CodeLens: bool
      Hover: bool
      CodeActions: bool
      Trace: bool
      /// The "▶ Preview" lens on each Ranvier.View component
      PreviewCodeLens: bool
      /// "panel" (the component renders on a canvas in the preview panel) or "native" (its own window)
      PreviewTarget: string
      /// The Hmr version of the preview host, or "" for the project's own or the table's
      PreviewHostVersion: string
      /// CSS files (ending .css, relative to the workspace folder) and full names of F# values or functions giving CSS
      PreviewStylesheets: string[]
      PreviewLogLimit: int }

let private clamp (low: int) (high: int) (value: int) = max low (min high value)

let private oneOf (allowed: string list) (fallback: string) (value: string) =
    if List.contains value allowed then value else fallback

let read () : Settings =
    let c = Vs.config "ranvier"

    { DefaultScope = Vs.setting c "graph.defaultScope" "file" |> oneOf [ "file"; "project"; "workspace" ] "file"
      MaxNodes = Vs.setting c "graph.maxNodes" 400 |> clamp 10 Rfs.GraphProtocol.DefaultMaxNodes
      RenderLimit = Vs.setting c "graph.renderLimit" 600 |> clamp 20 5000
      Flow = Vs.setting c "graph.flow" "LR" |> oneOf [ "LR"; "TB" ] "LR"
      LayoutIterations = Vs.setting c "graph.layoutIterations" 4 |> clamp 0 24
      ShowWrites = Vs.setting c "graph.showWrites" true
      ShowFields = Vs.setting c "graph.showFields" false
      Animate = Vs.setting c "graph.animate" true
      AutoRefresh = Vs.setting c "graph.autoRefresh" "onSave" |> oneOf [ "off"; "onSave"; "onType" ] "onSave"
      RefreshDelay = Vs.setting c "graph.refreshDelay" 750 |> clamp 100 10000
      FollowCursor = Vs.setting c "graph.followCursor" false
      RetainContext = Vs.setting c "graph.retainContext" false
      Cache = Vs.setting c "graph.cache" true
      TreeView = Vs.setting c "treeView.enabled" true
      StatusBar = Vs.setting c "statusBar.enabled" true
      CodeLens = Vs.setting c "codeLens.showInGraph" false
      Hover = Vs.setting c "hover.details" false
      CodeActions = Vs.setting c "codeActions.enabled" true
      Trace = Vs.setting c "trace" "off" = "requests"
      PreviewCodeLens = Vs.setting c "preview.codeLens" true
      PreviewTarget = Vs.setting c "preview.target" "panel" |> oneOf [ "panel"; "native" ] "panel"
      PreviewHostVersion = (Vs.setting c "preview.hostVersion" "").Trim()
      PreviewStylesheets = Vs.setting c "preview.stylesheets" [||] |> Array.filter (fun s -> not (System.String.IsNullOrWhiteSpace s))
      PreviewLogLimit = Vs.setting c "preview.logLimit" 500 |> clamp 50 5000 }

/// What the webview needs of them
let viewOptions (s: Settings) : ViewOptions =
    {| flow = s.Flow
       iterations = s.LayoutIterations
       showWrites = s.ShowWrites
       showFields = s.ShowFields
       renderLimit = s.RenderLimit
       animate = s.Animate |}
