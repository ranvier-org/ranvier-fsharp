namespace Rfs.Server

open System
open Newtonsoft.Json.Linq

type InlayHintsConfig =
    { TypeAnnotations: bool
      ParameterNames: bool
      DisableLongTooltip: bool }

type CodeLensConfig =
    { SignatureEnabled: bool
      ReferencesEnabled: bool }

type LineLensConfig =
    { Enabled: string
      Prefix: string }

type InlineValuesConfig =
    { Enabled: bool option
      Prefix: string }

/// Where the alpha byte sits in an 8-digit hex colour (`#RRGGBBAA` or `0xAARRGGBB`) and a 4-digit hex string.
[<RequireQualifiedAccess>]
type HexByteOrder =
    /// CSS and `RgbaColor.fromHex`: alpha last.
    | Rgba
    /// .NET `Color.FromArgb`, WPF and Skia: alpha first.
    | Argb

/// How float channel literals (`0.5`, `0.5f`, `0.5m`) map to a colour; integer channels are always 0–255.
[<RequireQualifiedAccess>]
type FloatScale =
    /// `[0, 1]` when every float colour channel is at most 1, else 0–255; alpha is judged on its own.
    | Auto
    /// Always `[0, 1]`: a float above 1 is not a colour channel.
    | Normalized
    /// Always 0–255.
    | Byte

/// How a hue literal is written, in HSL and HSV.
[<RequireQualifiedAccess>]
type HueUnit =
    /// Turns (`[0, 1]`) when the hue and every other HSL/HSV channel are at most 1, as in Unity; else degrees.
    | Auto
    | Degrees
    | Turns

/// `FSharp.colors`: which source spellings `textDocument/documentColor` reports as colours.
type ColorsConfig =
    { Enabled: bool
      /// `"#rgb"`, `"#rgba"`, `"#rrggbb"` and `"#rrggbbaa"` string literals.
      Strings: bool
      /// Also `"rrggbb"` and `"rrggbbaa"` strings without the `#`; a picked colour keeps the string unprefixed.
      StringsWithoutHash: bool
      /// `0xRRGGBB` integer literals, and 8-digit ones bound to or passed to a name containing color, colour or rgb.
      HexIntegers: bool
      HexByteOrder: HexByteOrder
      /// Named colours under a `Color`, `Colors`, `Colour`, `Colours` or `Palette` qualifier.
      Members: bool
      /// Records and anonymous records whose fields are R G B (A) or Red Green Blue (Alpha).
      Records: bool
      /// Calls with 3 or 4 numeric literals to a name containing color, colour or rgb.
      Constructors: bool
      /// Tuples of 3 or 4 numeric literals bound to, or passed as, a name containing color, colour or rgb.
      Tuples: bool
      /// The scale of float channels in records, constructors and tuples.
      FloatScale: FloatScale
      /// A swatch in the hover of a colour literal, and of a value whose declaration binds one.
      Hover: bool
      /// HSL, HSV/HSB, Lab, LCH/HCL, OKLab, OKLCH and CMYK in records, constructors and tuples whose names or fields say so.
      Spaces: bool
      /// The unit of HSL and HSV hue literals.
      HueUnit: HueUnit }

    static member Default: ColorsConfig =
        { Enabled = true
          Strings = true
          StringsWithoutHash = false
          HexIntegers = true
          HexByteOrder = HexByteOrder.Rgba
          Members = true
          Records = true
          Constructors = true
          Tuples = true
          FloatScale = FloatScale.Auto
          Hover = true
          Spaces = true
          HueUnit = HueUnit.Auto }

/// How one kind of Ranvier hint is shown: never, always, while its key repeats, or until toggled.
type HintMode =
    | Off
    | On
    | Hold
    | Toggle

/// A kind of Ranvier hint a command can act on. `Everything` shows every kind.
type HintSwitch =
    | Writes
    | Wakes
    | Bindings
    | Fields
    | Everything

type RanvierHintsConfig =
    { Writes: HintMode
      Wakes: HintMode
      Bindings: HintMode
      Fields: HintMode
      Everything: HintMode
      HoldDelayMs: int }

    static member Default: RanvierHintsConfig =
        { Writes = On
          Wakes = On
          Bindings = Off
          Fields = Off
          Everything = Off
          HoldDelayMs = 700 }

    /// The mode of one switch.
    member this.Mode(switch: HintSwitch) : HintMode =
        match switch with
        | HintSwitch.Writes -> this.Writes
        | HintSwitch.Wakes -> this.Wakes
        | HintSwitch.Bindings -> this.Bindings
        | HintSwitch.Fields -> this.Fields
        | HintSwitch.Everything -> this.Everything

module private JsonConfigHelpers =
    let tryProp (obj: JObject) (name: string) : JToken option =
        obj.Properties()
        |> Seq.tryFind (fun p -> String.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
        |> Option.bind (fun p ->
            if isNull p.Value || p.Value.Type = JTokenType.Null then None
            else Some p.Value)

    let tryBool (obj: JObject) (name: string) : bool option =
        match tryProp obj name with
        | Some t when t.Type = JTokenType.Boolean -> Some(t.Value<bool>())
        | _ -> None

    let tryInt (obj: JObject) (name: string) : int option =
        match tryProp obj name with
        | Some t when t.Type = JTokenType.Integer -> Some(t.Value<int>())
        | _ -> None

    let tryString (obj: JObject) (name: string) : string option =
        match tryProp obj name with
        | Some t when t.Type = JTokenType.String -> Some(t.Value<string>())
        | _ -> None

    let tryStringList (obj: JObject) (name: string) : string list option =
        match tryProp obj name with
        | Some(:? JArray as arr) ->
            if arr |> Seq.forall (fun item -> not (isNull item) && item.Type = JTokenType.String) then
                Some [ for item in arr -> item.Value<string>() ]
            else
                None
        | _ -> None

    let tryObj (obj: JObject) (name: string) : JObject option =
        match tryProp obj name with
        | Some(:? JObject as sub) -> Some sub
        | _ -> None

    let private ignoredSeen = System.Collections.Generic.HashSet<string>()

    let private reportOnce (message: string) =
        let fresh = lock ignoredSeen (fun () -> ignoredSeen.Add message)
        if fresh then eprintfn "%s" message

    /// Reports a setting value that was ignored, once per process per distinct message.
    let reportIgnored (key: string) (value: string) =
        reportOnce (sprintf "[ranvierautocomplete] FSharp.ranvierHints: ignored %s: %s" key value)

    /// Reports a setting value that was raised to the least the setting takes, once per process per distinct message.
    let reportAdjusted (key: string) (value: string) (adjusted: string) =
        reportOnce (sprintf "[ranvierautocomplete] FSharp.ranvierHints: adjusted %s: %s to %s" key value adjusted)

    /// The least holdDelayMs: below it a tap flickers, and the toggle debounce no longer covers key repeat.
    [<Literal>]
    let MinHoldDelayMs = 250

    let private show (t: JToken) =
        if t.Type = JTokenType.String then t.Value<string>() else t.ToString(Newtonsoft.Json.Formatting.None)

    let tryHints (obj: JObject) (current: RanvierHintsConfig) : RanvierHintsConfig =
        match tryObj obj "RanvierHints" with
        | None -> current
        | Some h ->
            let parseMode (key: string) (token: JToken) (now: HintMode) =
                match token.Type with
                | JTokenType.String ->
                    let text = token.Value<string>()

                    match text.ToLowerInvariant() with
                    | "off" -> Off
                    | "on" -> On
                    | "hold" -> Hold
                    | "toggle" -> Toggle
                    | _ ->
                        reportIgnored key text
                        now
                | _ ->
                    reportIgnored key (show token)
                    now

            let mutable cfg = current

            for p in h.Properties() do
                if not (isNull p.Value) && p.Value.Type <> JTokenType.Null then
                    let key = p.Name

                    match key.ToLowerInvariant() with
                    | "writes" -> cfg <- { cfg with Writes = parseMode key p.Value cfg.Writes }
                    | "wakes" -> cfg <- { cfg with Wakes = parseMode key p.Value cfg.Wakes }
                    | "bindings" -> cfg <- { cfg with Bindings = parseMode key p.Value cfg.Bindings }
                    | "fields" -> cfg <- { cfg with Fields = parseMode key p.Value cfg.Fields }
                    | "everything" -> cfg <- { cfg with Everything = parseMode key p.Value cfg.Everything }
                    | "holddelayms" ->
                        // A whole number past int64 is a BigInteger, which Value<int64> cannot read
                        let whole =
                            if p.Value.Type = JTokenType.Integer then
                                try
                                    Some(p.Value.Value<int64>())
                                with _ ->
                                    None
                            else
                                None

                        match whole with
                        | Some ms when ms > 0L && ms < int64 MinHoldDelayMs ->
                            reportAdjusted key (string ms) (string MinHoldDelayMs)
                            cfg <- { cfg with HoldDelayMs = MinHoldDelayMs }
                        | Some ms when ms > 0L && ms <= int64 Int32.MaxValue -> cfg <- { cfg with HoldDelayMs = int ms }
                        | _ -> reportIgnored key (show p.Value)
                    | _ -> reportIgnored key (show p.Value)

            cfg

type FSharpConfig =
    { AutomaticWorkspaceInit: bool
      WorkspaceModePeekDeepLevel: int
      ExcludeProjectDirectories: string list
      KeywordsAutocomplete: bool
      ResolveNamespaces: bool
      IndentationSize: int
      UnionCaseStubGeneration: bool
      UnionCaseStubGenerationBody: string
      RecordStubGeneration: bool
      RecordStubGenerationBody: string
      InterfaceStubGeneration: bool
      InterfaceStubGenerationObjectIdentifier: string
      InterfaceStubGenerationMethodBody: string
      AbstractClassStubGeneration: bool
      AbstractClassStubGenerationObjectIdentifier: string
      AbstractClassStubGenerationMethodBody: string
      UnusedOpensAnalyzer: bool
      UnusedDeclarationsAnalyzer: bool
      SimplifyNameAnalyzer: bool
      UnnecessaryParenthesesAnalyzer: bool
      WorkspaceDiagnostics: bool
      RanvierAnalysis: bool
      /// While the analysis is on: each analysed file's fragments are kept in <root>/.ionide/ranvier and reused at the
      /// next start while every text before them is the same
      RanvierCache: bool
      LineLens: LineLensConfig
      CodeLenses: CodeLensConfig
      InlayHints: InlayHintsConfig
      InlineValues: InlineValuesConfig
      Colors: ColorsConfig
      RanvierHints: RanvierHintsConfig }

    static member Default: FSharpConfig =
        { AutomaticWorkspaceInit = false
          WorkspaceModePeekDeepLevel = 2
          ExcludeProjectDirectories = [ ".git"; "node_modules"; ".ionide" ]
          KeywordsAutocomplete = false
          ResolveNamespaces = false
          IndentationSize = 4
          UnionCaseStubGeneration = false
          UnionCaseStubGenerationBody = "failwith \"Not Implemented\""
          RecordStubGeneration = false
          RecordStubGenerationBody = "failwith \"Not Implemented\""
          InterfaceStubGeneration = false
          InterfaceStubGenerationObjectIdentifier = "this"
          InterfaceStubGenerationMethodBody = "failwith \"Not Implemented\""
          AbstractClassStubGeneration = true
          AbstractClassStubGenerationObjectIdentifier = "this"
          AbstractClassStubGenerationMethodBody = "failwith \"Not Implemented\""
          UnusedOpensAnalyzer = false
          UnusedDeclarationsAnalyzer = false
          SimplifyNameAnalyzer = false
          UnnecessaryParenthesesAnalyzer = true
          WorkspaceDiagnostics = false
          RanvierAnalysis = false
          RanvierCache = true
          LineLens = { Enabled = "never"; Prefix = "" }
          CodeLenses =
            { SignatureEnabled = true
              ReferencesEnabled = true }
          InlayHints =
            { TypeAnnotations = true
              ParameterNames = true
              DisableLongTooltip = true }
          InlineValues = { Enabled = None; Prefix = "//" }
          Colors = ColorsConfig.Default
          RanvierHints = RanvierHintsConfig.Default }

    static member private ApplyObject (current: FSharpConfig) (obj: JObject) : FSharpConfig =
        let openLineLens =
            match JsonConfigHelpers.tryObj obj "LineLens" with
            | None -> current.LineLens
            | Some ll ->
                { Enabled = JsonConfigHelpers.tryString ll "Enabled" |> Option.defaultValue current.LineLens.Enabled
                  Prefix = JsonConfigHelpers.tryString ll "Prefix" |> Option.defaultValue current.LineLens.Prefix }

        let openCodeLenses =
            let baseCodeLenses =
                match JsonConfigHelpers.tryBool obj "EnableReferenceCodeLens" with
                | Some b -> { current.CodeLenses with ReferencesEnabled = b }
                | None -> current.CodeLenses

            match JsonConfigHelpers.tryObj obj "CodeLenses" with
            | None -> baseCodeLenses
            | Some cl ->
                let sigEnabled =
                    JsonConfigHelpers.tryObj cl "Signature"
                    |> Option.bind (fun s -> JsonConfigHelpers.tryBool s "Enabled")
                    |> Option.orElseWith (fun () -> JsonConfigHelpers.tryBool cl "SignatureEnabled")
                    |> Option.defaultValue baseCodeLenses.SignatureEnabled

                let refEnabled =
                    JsonConfigHelpers.tryObj cl "References"
                    |> Option.bind (fun r -> JsonConfigHelpers.tryBool r "Enabled")
                    |> Option.orElseWith (fun () -> JsonConfigHelpers.tryBool cl "ReferencesEnabled")
                    |> Option.defaultValue baseCodeLenses.ReferencesEnabled

                { SignatureEnabled = sigEnabled
                  ReferencesEnabled = refEnabled }

        let openInlayHints =
            match JsonConfigHelpers.tryObj obj "InlayHints" with
            | None -> current.InlayHints
            | Some ih ->
                { TypeAnnotations =
                    JsonConfigHelpers.tryBool ih "TypeAnnotations"
                    |> Option.defaultValue current.InlayHints.TypeAnnotations
                  ParameterNames =
                    JsonConfigHelpers.tryBool ih "ParameterNames"
                    |> Option.defaultValue current.InlayHints.ParameterNames
                  DisableLongTooltip =
                    JsonConfigHelpers.tryBool ih "DisableLongTooltip"
                    |> Option.defaultValue current.InlayHints.DisableLongTooltip }

        let openInlineValues =
            let ivObj =
                JsonConfigHelpers.tryObj obj "PipelineHints"
                |> Option.orElseWith (fun () -> JsonConfigHelpers.tryObj obj "InlineValues")

            match ivObj with
            | None -> current.InlineValues
            | Some iv ->
                { Enabled =
                    match JsonConfigHelpers.tryBool iv "Enabled" with
                    | Some b -> Some b
                    | None -> current.InlineValues.Enabled
                  Prefix =
                    JsonConfigHelpers.tryString iv "Prefix"
                    |> Option.defaultValue current.InlineValues.Prefix }

        let openColors =
            match JsonConfigHelpers.tryObj obj "Colors" with
            | None -> current.Colors
            | Some c ->
                let flag name (now: bool) = JsonConfigHelpers.tryBool c name |> Option.defaultValue now
                let was = current.Colors

                { Enabled = flag "Enabled" was.Enabled
                  Strings = flag "Strings" was.Strings
                  StringsWithoutHash = flag "StringsWithoutHash" was.StringsWithoutHash
                  HexIntegers = flag "HexIntegers" was.HexIntegers
                  HexByteOrder =
                    match JsonConfigHelpers.tryString c "HexByteOrder" |> Option.map (fun s -> s.ToLowerInvariant()) with
                    | Some "argb" -> HexByteOrder.Argb
                    | Some "rgba" -> HexByteOrder.Rgba
                    | _ -> was.HexByteOrder
                  Members = flag "Members" was.Members
                  Records = flag "Records" was.Records
                  Constructors = flag "Constructors" was.Constructors
                  Tuples = flag "Tuples" was.Tuples
                  FloatScale =
                    match JsonConfigHelpers.tryString c "FloatScale" |> Option.map (fun s -> s.ToLowerInvariant()) with
                    | Some "auto" -> FloatScale.Auto
                    | Some("normalized" | "normalised") -> FloatScale.Normalized
                    | Some "byte" -> FloatScale.Byte
                    | _ -> was.FloatScale
                  Hover = flag "Hover" was.Hover
                  Spaces = flag "Spaces" was.Spaces
                  HueUnit =
                    match JsonConfigHelpers.tryString c "HueUnit" |> Option.map (fun s -> s.ToLowerInvariant()) with
                    | Some "auto" -> HueUnit.Auto
                    | Some "degrees" -> HueUnit.Degrees
                    | Some "turns" -> HueUnit.Turns
                    | _ -> was.HueUnit }

        { AutomaticWorkspaceInit =
            JsonConfigHelpers.tryBool obj "AutomaticWorkspaceInit"
            |> Option.defaultValue current.AutomaticWorkspaceInit
          WorkspaceModePeekDeepLevel =
            JsonConfigHelpers.tryInt obj "WorkspaceModePeekDeepLevel"
            |> Option.defaultValue current.WorkspaceModePeekDeepLevel
          ExcludeProjectDirectories =
            JsonConfigHelpers.tryStringList obj "ExcludeProjectDirectories"
            |> Option.defaultValue current.ExcludeProjectDirectories
          KeywordsAutocomplete =
            JsonConfigHelpers.tryBool obj "KeywordsAutocomplete"
            |> Option.defaultValue current.KeywordsAutocomplete
          ResolveNamespaces =
            JsonConfigHelpers.tryBool obj "ResolveNamespaces"
            |> Option.defaultValue current.ResolveNamespaces
          IndentationSize =
            JsonConfigHelpers.tryInt obj "IndentationSize"
            |> Option.defaultValue current.IndentationSize
          UnionCaseStubGeneration =
            JsonConfigHelpers.tryBool obj "UnionCaseStubGeneration"
            |> Option.defaultValue current.UnionCaseStubGeneration
          UnionCaseStubGenerationBody =
            JsonConfigHelpers.tryString obj "UnionCaseStubGenerationBody"
            |> Option.defaultValue current.UnionCaseStubGenerationBody
          RecordStubGeneration =
            JsonConfigHelpers.tryBool obj "RecordStubGeneration"
            |> Option.defaultValue current.RecordStubGeneration
          RecordStubGenerationBody =
            JsonConfigHelpers.tryString obj "RecordStubGenerationBody"
            |> Option.defaultValue current.RecordStubGenerationBody
          InterfaceStubGeneration =
            JsonConfigHelpers.tryBool obj "InterfaceStubGeneration"
            |> Option.defaultValue current.InterfaceStubGeneration
          InterfaceStubGenerationObjectIdentifier =
            JsonConfigHelpers.tryString obj "InterfaceStubGenerationObjectIdentifier"
            |> Option.defaultValue current.InterfaceStubGenerationObjectIdentifier
          InterfaceStubGenerationMethodBody =
            JsonConfigHelpers.tryString obj "InterfaceStubGenerationMethodBody"
            |> Option.defaultValue current.InterfaceStubGenerationMethodBody
          AbstractClassStubGeneration =
            JsonConfigHelpers.tryBool obj "AbstractClassStubGeneration"
            |> Option.defaultValue current.AbstractClassStubGeneration
          AbstractClassStubGenerationObjectIdentifier =
            JsonConfigHelpers.tryString obj "AbstractClassStubGenerationObjectIdentifier"
            |> Option.defaultValue current.AbstractClassStubGenerationObjectIdentifier
          AbstractClassStubGenerationMethodBody =
            JsonConfigHelpers.tryString obj "AbstractClassStubGenerationMethodBody"
            |> Option.defaultValue current.AbstractClassStubGenerationMethodBody
          UnusedOpensAnalyzer =
            JsonConfigHelpers.tryBool obj "UnusedOpensAnalyzer"
            |> Option.defaultValue current.UnusedOpensAnalyzer
          UnusedDeclarationsAnalyzer =
            JsonConfigHelpers.tryBool obj "UnusedDeclarationsAnalyzer"
            |> Option.defaultValue current.UnusedDeclarationsAnalyzer
          SimplifyNameAnalyzer =
            JsonConfigHelpers.tryBool obj "SimplifyNameAnalyzer"
            |> Option.defaultValue current.SimplifyNameAnalyzer
          UnnecessaryParenthesesAnalyzer =
            JsonConfigHelpers.tryBool obj "UnnecessaryParenthesesAnalyzer"
            |> Option.defaultValue current.UnnecessaryParenthesesAnalyzer
          WorkspaceDiagnostics =
            JsonConfigHelpers.tryBool obj "WorkspaceDiagnostics"
            |> Option.defaultValue current.WorkspaceDiagnostics
          RanvierAnalysis =
            JsonConfigHelpers.tryBool obj "RanvierAnalysis"
            |> Option.defaultValue current.RanvierAnalysis
          RanvierCache =
            JsonConfigHelpers.tryBool obj "RanvierCache"
            |> Option.defaultValue current.RanvierCache
          LineLens = openLineLens
          CodeLenses = openCodeLenses
          InlayHints = openInlayHints
          InlineValues = openInlineValues
          Colors = openColors
          RanvierHints = JsonConfigHelpers.tryHints obj current.RanvierHints }

    static member UpdateFromJson (current: FSharpConfig) (token: JToken) : FSharpConfig =
        try
            if isNull token || token.Type = JTokenType.Null then
                current
            else
                match token with
                | :? JArray as arr ->
                    arr |> Seq.fold FSharpConfig.UpdateFromJson current
                | :? JObject as root ->
                    let afterRoot = FSharpConfig.ApplyObject current root
                    match JsonConfigHelpers.tryObj root "FSharp" with
                    | Some nested -> FSharpConfig.ApplyObject afterRoot nested
                    | None -> afterRoot
                | _ -> current
        with _ ->
            current
