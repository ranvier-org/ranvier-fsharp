/// The member table of a view assembly: the evidence for a release on ViewModel.checkedVersions. Also compiled into the
/// scratch tool that writes results/reactive/view-members (one file per release).
module Rfs.Reactive.Tests.ViewMembers

open System
open FSharp.Compiler.Symbols
open Rfs.Reactive

let private attempt (fallback: 'T) (f: unit -> 'T) : 'T =
    try
        f ()
    with _ ->
        fallback

let rec private strip (t: FSharpType) : FSharpType =
    if t.IsAbbreviation then strip t.AbbreviatedType else t

/// A parameter whose declared type is a function (or a delegate, which is how the motion, exit and reflow hooks take
/// theirs).
let private functionTyped (t: FSharpType) =
    attempt false (fun () ->
        let t = strip t
        t.IsFunctionType || (t.HasTypeDefinition && t.TypeDefinition.IsDelegate))

let private roleText (role: ViewArg) : string =
    match role with
    | ViewArg.Binding b -> $"Binding %b{b}"
    | ViewArg.Props b -> $"Props %b{b}"
    | other -> $"%A{other}"

let rec private entitiesOf (e: FSharpEntity) : seq<FSharpEntity> =
    seq {
        yield e

        for n in e.NestedEntities do
            yield! entitiesOf n
    }

/// "<key> <index> <role>" for every public member of the assembly with a function-typed parameter, one line per such
/// parameter, sorted. The key is DeclaringEntity.FullName + "." + CompiledName, with ApiModel's overload suffix (the
/// first parameter's type in parentheses) when the entity has several members of the name. The role is what
/// ViewModel.classifyWith gives the argument when it has the declared types, whatever the release.
let lines (assembly: FSharpAssembly) : string list =
    [ for top in assembly.Contents.Entities do
          for e in entitiesOf top do
              if attempt false (fun () -> e.Accessibility.IsPublic) then
                  let members = attempt [] (fun () -> List.ofSeq e.MembersFunctionsAndValues)

                  for m in members do
                      if attempt false (fun () -> m.Accessibility.IsPublic) then
                          let declared = attempt [] (fun () -> [ for g in m.CurriedParameterGroups do for p in g -> p.Type ])

                          if declared |> List.exists functionTyped then
                              let overloaded =
                                  members |> List.filter (fun o -> o.CompiledName = m.CompiledName) |> List.length > 1

                              let plain = e.FullName + "." + m.CompiledName
                              let key = if overloaded then ApiModel.overloadOf plain m else plain

                              match ViewModel.classifyWith (fun _ -> true) m declared m.ReturnParameter.Type with
                              | Some call ->
                                  for i, d in List.indexed declared do
                                      if functionTyped d then
                                          yield $"%s{key} %d{i} %s{roleText call.Args[i]}"
                              | None -> () ]
    |> List.sortWith (fun a b -> String.CompareOrdinal(a, b))
    |> List.append [ for s in ViewModel.surface -> "# surface " + s ]
