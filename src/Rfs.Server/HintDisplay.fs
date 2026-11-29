/// What the Ranvier hints show right now: the `RanvierHints` setting, plus the state the `ranvier.hold` and
/// `ranvier.toggle` commands drive. Pure and clock-injected; it names no `Rfs.Reactive` type.
module Rfs.Server.HintDisplay

open Newtonsoft.Json.Linq

/// What shows now. Everything implies Writes, Bindings and Fields, and the signal-creation hints and full text.
type HintShown =
    { Writes: bool
      WakeLenses: bool
      WakeHints: bool
      Bindings: bool
      Fields: bool
      Everything: bool }

/// The least a repeat's hold lasts, in ms: key repeat is not steady below this (from the hold spike).
[<Literal>]
let private RepeatFloorMs = 200L

/// The config, the toggled switches, each held switch's hide time and last press time, and each switch's last
/// toggle arrival.
type HintDisplay =
    private
        { Config: RanvierHintsConfig
          Toggled: Set<HintSwitch>
          HideAt: Map<HintSwitch, int64>
          LastPress: Map<HintSwitch, int64>
          LastToggle: Map<HintSwitch, int64> }

let initial (config: RanvierHintsConfig) : HintDisplay =
    { Config = config
      Toggled = Set.empty
      HideAt = Map.empty
      LastPress = Map.empty
      LastToggle = Map.empty }

let private allSwitches = [ Writes; Wakes; Bindings; Fields; Everything ]

/// A switch whose mode changed loses its toggle, hold and press times.
let configure (config: RanvierHintsConfig) (display: HintDisplay) : HintDisplay =
    let changed =
        allSwitches
        |> List.filter (fun s -> display.Config.Mode s <> config.Mode s)
        |> Set.ofList

    let keep (m: Map<HintSwitch, int64>) = m |> Map.filter (fun s _ -> not (changed.Contains s))

    { Config = config
      Toggled = display.Toggled |> Set.filter (fun s -> not (changed.Contains s))
      HideAt = keep display.HideAt
      LastPress = keep display.LastPress
      LastToggle = keep display.LastToggle }

let private inMode (mode: HintMode) (names: HintSwitch list option) (display: HintDisplay) : HintSwitch list =
    (match names with
     | None -> allSwitches
     | Some ns -> ns |> List.distinct)
    |> List.filter (fun s -> display.Config.Mode s = mode)

/// now in ms. names None: every switch in mode Hold; Some ns: those of ns in mode Hold.
let hold (now: int64) (names: HintSwitch list option) (display: HintDisplay) : HintDisplay =
    let delay = int64 display.Config.HoldDelayMs

    inMode Hold names display
    |> List.fold
        (fun d s ->
            let until =
                match d.HideAt.TryFind s, d.LastPress.TryFind s with
                | Some _, Some last -> now + min delay (max RepeatFloorMs (3L * (now - last)))
                | _ -> now + delay

            { d with
                HideAt = d.HideAt.Add(s, until)
                LastPress = d.LastPress.Add(s, now) })
        display

/// A press flips only when it comes more than the hold delay after the previous arrival for that switch.
let toggle (now: int64) (names: HintSwitch list option) (display: HintDisplay) : HintDisplay =
    let delay = int64 display.Config.HoldDelayMs

    inMode Toggle names display
    |> List.fold
        (fun d s ->
            let flips =
                match d.LastToggle.TryFind s with
                | Some last -> now - last > delay
                | None -> true

            let toggled =
                if not flips then d.Toggled
                elif d.Toggled.Contains s then d.Toggled.Remove s
                else d.Toggled.Add s

            { d with
                Toggled = toggled
                LastToggle = d.LastToggle.Add(s, now) })
        display

/// Drops every hold whose hide time is <= now.
let expire (now: int64) (display: HintDisplay) : HintDisplay =
    let gone =
        display.HideAt |> Map.filter (fun _ at -> at <= now) |> Map.keys |> Set.ofSeq

    if gone.IsEmpty then
        display
    else
        { display with
            HideAt = display.HideAt |> Map.filter (fun s _ -> not (gone.Contains s))
            LastPress = display.LastPress |> Map.filter (fun s _ -> not (gone.Contains s)) }

/// The earliest hide time of any held switch.
let nextExpiry (display: HintDisplay) : int64 option =
    if display.HideAt.IsEmpty then
        None
    else
        Some(display.HideAt |> Map.toSeq |> Seq.map snd |> Seq.min)

let shown (display: HintDisplay) : HintShown =
    let steady s =
        match display.Config.Mode s with
        | On -> true
        | Toggle -> display.Toggled.Contains s
        | _ -> false

    let held s =
        display.Config.Mode s = Hold && display.HideAt.ContainsKey s

    let either s = steady s || held s
    let everything = either Everything
    let wakeLenses = steady Wakes || steady Everything

    { Writes = either Writes || everything
      WakeLenses = wakeLenses
      WakeHints = not wakeLenses && (held Wakes || held Everything)
      Bindings = either Bindings || everything
      Fields = either Fields || everything
      Everything = everything }

let private tryName (name: string) : HintSwitch option =
    match name.ToLowerInvariant() with
    | "writes" -> Some Writes
    | "wakes" -> Some Wakes
    | "bindings" -> Some Bindings
    | "fields" -> Some Fields
    | "everything" -> Some Everything
    | _ -> None

/// Every string argument is a switch name, and every array argument contributes its strings. None when there is no
/// string at all (the command acts on every switch in its mode); unknown names are dropped.
let targets (arguments: JToken[] option) : HintSwitch list option =
    let strings =
        match arguments with
        | None -> []
        | Some args ->
            [ for a in args do
                  if not (isNull a) then
                      match a.Type with
                      | JTokenType.String -> yield a.Value<string>()
                      | JTokenType.Array ->
                          for item in a do
                              if not (isNull item) && item.Type = JTokenType.String then
                                  yield item.Value<string>()
                      | _ -> () ]

    if strings.IsEmpty then None else Some(strings |> List.choose tryName)
