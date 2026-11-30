/// The server's hint settings and keys, from the editor: FSharp.ranvierAnalysis and FSharp.ranvierHints, and the
/// ranvier.hold and ranvier.toggle presses.
module Ranvier.VSCode.Hints

open Fable.Core
open Fable.Core.JsInterop
open Vscode

/// The hint switches, as FSharp.ranvierHints names them, with what each shows
let switches =
    [ "writes", "the hint on each signal write: what the write may run"
      "wakes", "the lens on each effect and memo: what can wake it"
      "bindings", "the hint at the end of a binding: what it reads and what can wake it"
      "fields", "the hint on a field that holds a signal: where it is written and what reads it"
      "everything", "every kind with every name, each + unknown with its reasons, and each signal's creation line" ]

/// The server's defaults (0.1.7's display)
let private defaults =
    dict [ "writes", "on"; "wakes", "on"; "bindings", "off"; "fields", "off"; "everything", "off" ]

let modes =
    [ "off", "never shown"
      "on", "always shown"
      "hold", "shown while a key bound to ranvier.hold is held"
      "toggle", "flipped by a key bound to ranvier.toggle" ]

/// Where to write an FSharp setting: the workspace when it sets one, else the user settings
let private targetOf (c: WorkspaceConfiguration) (key: string) : WorkspaceConfiguration.Update.ConfigurationTarget =
    match c.inspect<obj> key with
    | Some inspected when not (isNull (box inspected.workspaceValue)) && inspected.workspaceValue.IsSome ->
        WorkspaceConfiguration.Update.ConfigurationTarget.Workspace
    | _ -> WorkspaceConfiguration.Update.ConfigurationTarget.Global

let private hintsObject (c: WorkspaceConfiguration) : obj =
    match c.get<obj> "ranvierHints" with
    | Some o when not (isNull o) -> emitJsExpr o "Object.assign({}, $0)"
    | _ -> createObj []

let modeOf (hints: obj) (switch: string) : string =
    let value: obj = hints?(switch)

    if isNull value then defaults[switch]
    else string value

let analysisOn () : bool =
    Vs.setting (Vs.config "FSharp") "ranvierAnalysis" false

/// Flips FSharp.ranvierAnalysis, where it is set
let toggleAnalysis () : JS.Promise<unit> =
    promise {
        let c = Vs.config "FSharp"
        let next = not (analysisOn ())
        do! Vs.toPromise (c.update ("ranvierAnalysis", box next, targetOf c "ranvierAnalysis"))
        Vs.info (if next then "The Ranvier analysis is on." else "The Ranvier analysis is off.")
    }

let private pick (items: QuickPickItem[]) (placeholder: string) : JS.Promise<QuickPickItem option> =
    let options: QuickPickOptions = !!{| placeHolder = placeholder; matchOnDescription = true |}
    emitJsExpr (Exports.window, items, options) "$0.showQuickPick($1, $2)"

let private item (label: string) (description: string) (detail: string) : QuickPickItem =
    !!{| label = label
         description = description
         detail = detail |}

/// Asks which switch to change and to what, then writes FSharp.ranvierHints; also the hold delay
let configure () : JS.Promise<unit> =
    promise {
        let c = Vs.config "FSharp"
        let hints = hintsObject c
        let delay: obj = hints?holdDelayMs
        let delayText = if isNull delay then "700" else string delay

        let items =
            [| for name, what in switches do
                   yield item name (modeOf hints name) what
               yield item "holdDelayMs" $"{delayText} ms" "how long a held switch stays shown after the last key repeat" |]

        match! pick items "Which Ranvier hints?" with
        | None -> ()
        | Some chosen when chosen.label = "holdDelayMs" ->
            let options: InputBoxOptions =
                !!{| prompt = "Milliseconds a hold lasts after the last key repeat (250 or more)"
                     value = delayText |}

            let! answer: string option = emitJsExpr (Exports.window, options) "$0.showInputBox($1)"

            match answer with
            | Some text when (try int text >= 250 with _ -> false) ->
                hints?holdDelayMs <- int text
                do! Vs.toPromise (c.update ("ranvierHints", hints, targetOf c "ranvierHints"))
            | Some _ -> Vs.warn "The hold delay must be a whole number of 250 or more."
            | None -> ()
        | Some chosen ->
            let current = modeOf hints chosen.label

            let modeItems =
                [| for mode, what in modes -> item mode (if mode = current then "current" else "") what |]

            match! pick modeItems $"{chosen.label}: {current}" with
            | Some mode when mode.label <> current ->
                hints?(chosen.label) <- mode.label
                do! Vs.toPromise (c.update ("ranvierHints", hints, targetOf c "ranvierHints"))

                if mode.label = "hold" || mode.label = "toggle" then
                    Vs.info $"{chosen.label} is now {mode.label}: bind a key to ranvier.hints.{mode.label}, or turn on ranvier.keybindings.enabled."
            | _ -> ()
    }

/// ranvier.hold or ranvier.toggle with a keybinding's args: a switch name, an array of them, or none for every switch
let press (command: string) (args: obj[]) : JS.Promise<unit> =
    let switches = if args.Length = 0 then null else args[0]
    Client.press command switches
