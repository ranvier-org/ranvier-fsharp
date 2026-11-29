module Rfs.Reactive.Tests.ApiModelTests

open System
open System.Collections.Generic
open Expecto
open FSharp.Compiler.CodeAnalysis
open FSharp.Compiler.Symbols
open Microsoft.FSharp.Reflection
open Rfs.Reactive

let private checkResults (file: string) : FSharpCheckFileResults = snd (Fixture.checkResults file)

/// The member used on the marked line of the fixture file under the display name.
let private memberIn (file: string) (marker: string) (displayName: string) : FSharpMemberOrFunctionOrValue =
    let line = Fixture.line file marker

    (checkResults file).GetAllUsesOfAllSymbolsInFile()
    |> Seq.pick (fun su ->
        match su.Symbol with
        | :? FSharpMemberOrFunctionOrValue as m when su.Range.StartLine = line && m.DisplayName = displayName ->
            Some m
        | _ -> None)

/// The member used on the marked line of Basics.fs under the display name.
let private memberOn (marker: string) (displayName: string) : FSharpMemberOrFunctionOrValue =
    memberIn "Basics.fs" marker displayName

let rec private entitiesOf (e: FSharpEntity) : seq<FSharpEntity> =
    seq {
        yield e

        for n in e.NestedEntities do
            yield! entitiesOf n
    }

/// Every field type of the record and union types of the Rfs.Reactive assembly, generic arguments included.
let rec private typesInside (t: Type) : seq<Type> =
    seq {
        yield t

        if t.IsGenericType then
            for a in t.GetGenericArguments() do
                yield! typesInside a

        if t.IsArray then
            yield! typesInside (t.GetElementType())
    }

[<Tests>]
let tests =
    testList
        "Reactive.ApiModel"
        [ testCase "createSignal is a signal creator"
          <| fun () ->
              let mfv = memberOn "count" "createSignal"

              Expect.equal
                  (ApiModel.roleOf ApiModel.core mfv)
                  (Some(Creates(NodeKind.Signal, [], false)))
                  ""

          testCase "createEffectOn tracks compute and not act"
          <| fun () ->
              let mfv = memberOn "onA" "createEffectOn"

              Expect.equal
                  (ApiModel.roleOf ApiModel.core mfv)
                  (Some(Creates(NodeKind.Effect, [ 0, Slot.Tracked; 1, Slot.Untracked ], false)))
                  ""

          testCase "Signal.update is an update"
          <| fun () ->
              let mfv = memberIn "Unknowns.fs" "update" "update"
              Expect.equal (ApiModel.roleOf ApiModel.core mfv) (Some Updates) ""

          testCase "the model holds no compiler objects"
          <| fun () ->
              let asm = typeof<Site>.Assembly

              let offenders =
                  [ for t in asm.GetTypes() do
                        if FSharpType.IsRecord t || FSharpType.IsUnion t then
                            let fields =
                                if FSharpType.IsRecord t then
                                    FSharpType.GetRecordFields t |> Array.map (fun p -> p.PropertyType)
                                else
                                    FSharpType.GetUnionCases t
                                    |> Array.collect (fun c -> c.GetFields() |> Array.map (fun p -> p.PropertyType))

                            for f in fields do
                                for inner in typesInside f do
                                    if inner.Assembly.GetName().Name = "FSharp.Compiler.Service" then
                                        yield $"{t.FullName}: {inner.FullName}" ]

              Expect.isEmpty offenders "no field type comes from FSharp.Compiler.Service"

          testCase "a non-Ranvier member has no role"
          <| fun () ->
              let mfv = memberOn "logEffect" "Add"
              Expect.equal (ApiModel.roleOf ApiModel.core mfv) None ""

          testCase "every node accessor in the Ranvier assembly has a role"
          <| fun () ->
              let results = checkResults "Basics.fs"

              let ranvier =
                  results.ProjectContext.GetReferencedAssemblies()
                  |> List.find (fun a -> a.SimpleName = "Ranvier")

              let accessorNames = set [ "get_Value"; "set_Value"; "Peek"; "get_Peek"; "TryValue"; "get_TryValue" ]

              let accessors =
                  [ for e in ranvier.Contents.Entities |> Seq.collect entitiesOf do
                        if e.Accessibility.IsPublic then
                            for m in e.MembersFunctionsAndValues do
                                if accessorNames.Contains m.CompiledName then
                                    yield e.FullName + "." + m.CompiledName, ApiModel.roleOf ApiModel.core m ]

              Expect.isGreaterThan accessors.Length 10 "the enumeration finds the node accessors"

              let opaque =
                  accessors |> List.filter (fun (_, r) -> r = Some Opaque) |> List.map fst

              Expect.isEmpty opaque $"these accessors are Opaque: %A{opaque}" ]
