/// Turns one declaration unit's typed tree into a graph Fragment of plain data (spec §6.2, §6.3).
/// What the walk cannot model becomes an unknown (an Unknown NodeRef, an Escape, or Fragment.Opaque), never nothing.
/// The walk recurses: every caller runs it on a thread with GraphHost.StackSize, never on a pool thread.
module Rfs.Reactive.Extract

open System
open System.Collections.Generic
open System.Collections.Immutable
open FSharp.Compiler.CodeAnalysis
open FSharp.Compiler.Symbols
open FSharp.Compiler.Symbols.FSharpExprPatterns
open FSharp.Compiler.Text

/// f (), or fallback when the compiler throws, as some properties of unresolved symbols do.
let private attempt (fallback: 'T) (f: unit -> 'T) : 'T =
    try
        f ()
    with _ ->
        fallback

let private isRanvierEntity (e: FSharpEntity) =
    attempt true (fun () -> e.Assembly.SimpleName = "Ranvier")

/// A Ranvier class or interface: a node, or a service object such as an owner. A Ranvier record, union, enum or struct
/// (KeyChange, PositionalChange, TimedOptions) is data, not a node. fallback answers when the entity cannot be read.
let private isRanvierObjectOr (fallback: bool) (e: FSharpEntity) =
    attempt fallback (fun () ->
        e.Assembly.SimpleName = "Ranvier"
        && (e.IsClass || e.IsInterface)
        && not (
            e.IsFSharpRecord
            || e.IsFSharpUnion
            || e.IsEnum
            || e.IsValueType
            || e.IsDelegate
            || e.IsFSharpExceptionDeclaration
        ))

/// One of ApiModel.nodeTypeNames: a value of it is a node, and carries data only through its reads. False when the
/// entity cannot be read.
let private isNodeEntity (e: FSharpEntity) =
    attempt false (fun () ->
        e.Assembly.SimpleName = "Ranvier"
        && (match e.TryFullName with
            | Some name -> ApiModel.nodeTypeNames.Contains name
            | None -> false))

/// The current compilation's assembly has no file name; referenced assemblies have one.
let private inProjectEntity (e: FSharpEntity) =
    attempt true (fun () -> e.Assembly.FileName.IsNone)

/// Declared in the current compilation, or fallback when the compiler cannot tell.
let private inProjectOr (fallback: bool) (s: FSharpSymbol) =
    attempt fallback (fun () -> s.Assembly.FileName.IsNone)

/// For routing a call: unknown counts as outside the project, whose calls are opaque.
let private inProject (m: FSharpMemberOrFunctionOrValue) = inProjectOr false m

let private isFSharpCore (m: FSharpMemberOrFunctionOrValue) =
    attempt false (fun () -> m.Assembly.SimpleName = "FSharp.Core")

/// A module-level let value of this project (not a function or member). Other declarations read it as a getter Call.
let private moduleValue (m: FSharpMemberOrFunctionOrValue) =
    inProject m && attempt false (fun () -> m.IsValue && m.IsModuleValueOrMember && not m.IsMember)

let rec private stripAbbrev (t: FSharpType) =
    if t.IsAbbreviation then stripAbbrev t.AbbreviatedType else t

let private fullNameOf (t: FSharpType) =
    attempt None (fun () ->
        let t = stripAbbrev t
        if t.HasTypeDefinition then t.TypeDefinition.TryFullName else None)

/// A MemoTable: one memo node for all its keys.
let private isTable (t: FSharpType) = fullNameOf t = Some ApiModel.tableType

/// The type names an entity the predicate holds for, through abbreviations, generic arguments, functions and tuples.
/// A type parameter counts as such an entity when orParameter is true; fallback is the answer when the compiler throws.
let rec private mentionsOr (fallback: bool) (holds: FSharpEntity -> bool) (orParameter: bool) (t: FSharpType) : bool =
    attempt fallback (fun () ->
        if t.IsAbbreviation then
            mentionsOr fallback holds orParameter t.AbbreviatedType
        elif t.IsGenericParameter then
            orParameter
        else
            (t.HasTypeDefinition && holds t.TypeDefinition)
            || Seq.exists (mentionsOr fallback holds orParameter) t.GenericArguments)

let private mentionsRanvier = mentionsOr true isRanvierEntity false

/// Types whose values the default cutoff compares by value on .NET and under Fable: a value computed afresh still
/// settles. Floats are not among them: NaN over NaN wakes the readers again.
let private byValue =
    set
        [ "System.Boolean"; "System.Char"; "System.SByte"; "System.Byte"; "System.Int16"; "System.UInt16"
          "System.Int32"; "System.UInt32"; "System.Int64"; "System.UInt64"; "System.IntPtr"; "System.UIntPtr"
          "System.String"; "Microsoft.FSharp.Core.Unit" ]

/// The 'T of a Signal<'T>, SignalPort<'T> or BridgeBuilder<'T>: the type of the values posted to it.
let private postedType (t: FSharpType) : FSharpType option =
    attempt None (fun () ->
        let t = stripAbbrev t

        if t.HasTypeDefinition && t.GenericArguments.Count = 1 then
            Some t.GenericArguments[0]
        else
            None)

/// A float: NaN over NaN wakes the readers, so a value of it may never settle, whatever it reads.
let private isFloat (t: FSharpType) =
    match fullNameOf t with
    | Some("System.Double" | "System.Single") -> true
    | _ -> false

/// The static type of x, under any upcast, is Signal`1 or SignalPort`1. False when it cannot be read.
let private isSignalOrPort (x: FSharpExpr) =
    let rec inner (e: FSharpExpr) =
        match e with
        | DebugPoint(_, y)
        | Coerce(_, y) -> inner y
        | _ -> e

    match attempt None (fun () -> fullNameOf (inner x).Type) with
    | Some("Ranvier.Signal`1" | "Ranvier.SignalPort`1") -> true
    | _ -> false

/// Types whose FSharp.Core equality, hashing, comparison and formatting run no code the walk cannot see and read no
/// mutable state. Their generic arguments are checked on their own.
let private plainData =
    byValue
    + set
        [ "System.Single"; "System.Double"; "System.Decimal"; "System.Numerics.BigInteger"; "System.DateTime"
          "System.DateTimeOffset"; "System.TimeSpan"; "System.Guid"; "System.Nullable`1"
          "System.Collections.Generic.KeyValuePair`2"; "Microsoft.FSharp.Core.FSharpOption`1"
          "Microsoft.FSharp.Core.FSharpValueOption`1"; "Microsoft.FSharp.Core.FSharpResult`2"
          "Microsoft.FSharp.Core.FSharpChoice`2"; "Microsoft.FSharp.Core.FSharpChoice`3"
          "Microsoft.FSharp.Core.FSharpChoice`4"; "Microsoft.FSharp.Core.FSharpChoice`5"
          "Microsoft.FSharp.Core.FSharpChoice`6"; "Microsoft.FSharp.Core.FSharpChoice`7"
          "Microsoft.FSharp.Collections.FSharpList`1"; "Microsoft.FSharp.Collections.FSharpMap`2"
          "Microsoft.FSharp.Collections.FSharpSet`1" ]

/// FSharp.Core may run code or read state through a value of this entity: equality, hashing, comparison and ToString
/// dispatch to it. Any class may do so (a project type, a Ranvier journal, a StringBuilder), and so may obj, an
/// interface, an array or a ref cell. Only enums, measures and plainData outside the project are exempt.
let private mayRunCodeOrHoldState (e: FSharpEntity) =
    inProjectEntity e
    || attempt true (fun () ->
        not (
            e.IsEnum
            || e.IsMeasure
            || (match e.TryFullName with
                | Some name -> plainData.Contains name
                | None -> false)
        ))

/// A Ranvier type implementing IReactive`1 or ITryReactive`1, value type or not: a node, or a struct holding one (an
/// and! carrier, a withComparer or tryRead wrapper, an Editable, Projection or Lookup descriptor). True when the entity
/// cannot be read.
let private isReactiveEntity (e: FSharpEntity) =
    attempt true (fun () ->
        e.Assembly.SimpleName = "Ranvier"
        && e.AllInterfaces
           |> Seq.exists (fun i ->
               match fullNameOf i with
               | Some("Ranvier.IReactive`1" | "Ranvier.ITryReactive`1") -> true
               | _ -> false))

/// A value of this type can be a node or a view value (ViewModel.isViewValue: a template, part or component, which
/// carries a ViewOf flow), or a tuple or option holding one. A collection, or a record that is not a
/// holder (isHolder), is not one: storing a node in it is an Escape, and taking one out is Unknown. A holder's fields
/// are followed by type instead. Nor is a Ranvier data type, one that implements
/// neither IReactive nor ITryReactive: a parameter of one is then unbound, and using it in a written value is opaque.
let rec private canBeNode (t: FSharpType) : bool =
    attempt true (fun () ->
        if t.IsAbbreviation then
            canBeNode t.AbbreviatedType
        elif t.IsGenericParameter then
            true
        elif t.IsFunctionType then
            false
        elif t.IsTupleType || t.IsStructTupleType then
            Seq.exists canBeNode t.GenericArguments
        elif t.HasTypeDefinition then
            let e = t.TypeDefinition

            isRanvierObjectOr true e
            || isReactiveEntity e
            || e.IsInterface
            // A template, part or component carries a ViewOf flow (ruling T5-1).
            || ViewModel.isViewValue t
            || (match e.TryFullName with
                | Some "System.Object" -> true
                | Some("Microsoft.FSharp.Core.FSharpOption`1" | "Microsoft.FSharp.Core.FSharpValueOption`1") ->
                    Seq.exists canBeNode t.GenericArguments
                | _ -> false)
        else
            false)

/// A record, class or struct defined in the project, with a field whose type can be a node or is a holder,
/// transitively (spec §5.1), or a class whose base class is a holder. A class's fields are its FSharpFields: let
/// fields, val fields and the backing fields of member val. seen holds the types already visited. False when the
/// entity cannot be read: its values are then not followed, as before.
let rec private holderEntityWith (seen: HashSet<string>) (e: FSharpEntity) : bool =
    attempt false (fun () ->
        e.Assembly.FileName.IsNone
        && (e.IsFSharpRecord || e.IsClass || e.IsValueType)
        && not (
            e.IsFSharpUnion
            || e.IsEnum
            || e.IsInterface
            || e.IsDelegate
            || e.IsFSharpExceptionDeclaration
            || e.IsFSharpModule
            || e.IsMeasure
            || e.IsFSharpAbbreviation
        )
        && seen.Add e.FullName
        && (e.FSharpFields |> Seq.exists (fun f -> not f.IsStatic && holdsWith seen f.FieldType)
            // A subclass value carries its base class's fields.
            || (match e.BaseType with
                | Some b -> holderWith seen b
                | None -> false)))

/// A holder entity, or an anonymous record with a field that can hold a node or a holder.
and private holderWith (seen: HashSet<string>) (t: FSharpType) : bool =
    attempt false (fun () ->
        let t = stripAbbrev t

        if t.IsAnonRecordType then
            seen.Add("{|" + String.concat ";" t.AnonRecordTypeDetails.SortedFieldNames + "|}")
            && Seq.exists (holdsWith seen) t.GenericArguments
        elif t.HasTypeDefinition then
            holderEntityWith seen t.TypeDefinition
        else
            false)

and private holdsWith (seen: HashSet<string>) (t: FSharpType) : bool = canBeNode t || holderWith seen t

/// A holder type, after abbreviations: its values are followed by type, and a read of a field that can hold a node
/// names every node the project stores into that field of any value of the type.
let private isHolder (t: FSharpType) : bool = holderWith (HashSet()) t

let private isHolderEntity (e: FSharpEntity) : bool = holderEntityWith (HashSet()) e

/// A value of this type can be a node or a holder: the type rule's test.
let private mayHold (t: FSharpType) : bool = canBeNode t || isHolder t

/// The key of a holder type's field sets: the generic definition's FullName, so one field set serves every
/// instantiation; for an anonymous record, its sorted field names, which two anonymous types with the same names share.
let private typeKey (t: FSharpType) : string =
    attempt "" (fun () ->
        let t = stripAbbrev t

        if t.IsAnonRecordType then
            "{|" + String.concat ";" t.AnonRecordTypeDetails.SortedFieldNames + "|}"
        else
            t.TypeDefinition.FullName)

/// The keys of a class's project base classes that are holders, nearest first: a subclass value is a value of each, and
/// carries their field sets.
let rec private holderBases (e: FSharpEntity) : string list =
    attempt [] (fun () ->
        match e.BaseType |> Option.map stripAbbrev with
        | Some b when b.HasTypeDefinition && isHolderEntity b.TypeDefinition ->
            b.TypeDefinition.FullName :: holderBases b.TypeDefinition
        | _ -> [])

/// The keys of a class's project base classes, holders or not, nearest first: `this` in the constructor and members of
/// each may be a value of the class.
let rec private projectBases (e: FSharpEntity) : string list =
    attempt [] (fun () ->
        match e.BaseType |> Option.map stripAbbrev with
        | Some b when b.HasTypeDefinition && b.TypeDefinition.Assembly.FileName.IsNone ->
            b.TypeDefinition.FullName :: projectBases b.TypeDefinition
        | _ -> [])

/// A type defined in the project. False when it cannot be read.
let private isProjectType (t: FSharpType) : bool =
    attempt false (fun () ->
        let t = stripAbbrev t
        t.HasTypeDefinition && t.TypeDefinition.Assembly.FileName.IsNone)

/// The holder refs of a value of holder type t built in the project: its type's, then its project base holders'.
let private holdersOf (t: FSharpType) : NodeRef list =
    let bases =
        attempt [] (fun () ->
            let t = stripAbbrev t
            if t.HasTypeDefinition then holderBases t.TypeDefinition else [])

    [ for k in typeKey t :: bases -> Holder k ]

/// For a field of a holder that can hold a node or a holder: the key of its declaring entity, whatever the type of the
/// value it is read through.
let private holderField (f: FSharpField) : string option =
    attempt None (fun () ->
        match f.DeclaringEntity with
        | Some d when mayHold f.FieldType && isHolderEntity d -> Some d.FullName
        | _ -> None)

/// The type is a holder, or mentions one through abbreviations, generic arguments, functions and tuples. True when the
/// type cannot be read.
let rec private mentionsHolder (t: FSharpType) : bool =
    attempt true (fun () ->
        if t.IsAbbreviation then mentionsHolder t.AbbreviatedType
        elif t.IsGenericParameter then false
        else isHolder t || Seq.exists mentionsHolder t.GenericArguments)

/// A project record, union or struct, or a sealed project class: a value of it is of exactly that type, so an interface
/// slot or a virtual member called on it runs that type's own implementation.
let private exactlyTyped (e: FSharpEntity) =
    attempt false (fun () ->
        e.Assembly.FileName.IsNone
        && (e.IsFSharpRecord
            || e.IsFSharpUnion
            || e.IsValueType
            || (e.IsClass
                && e.Attributes
                   |> Seq.exists (fun a ->
                       a.AttributeType.TryFullName = Some "Microsoft.FSharp.Core.SealedAttribute"
                       && (a.ConstructorArguments.Count = 0
                           || (match snd a.ConstructorArguments[0] with
                               | :? bool as b -> b
                               | _ -> false))))))

/// A project entity that declares no Equals, GetHashCode or CompareTo of its own (explicit interface implementations
/// included) but compiler-generated ones, and neither does any base class up to System.Object or System.ValueType.
let rec private ownEqualityGenerated (e: FSharpEntity) : bool =
    attempt false (fun () ->
        let custom (m: FSharpMemberOrFunctionOrValue) =
            not m.IsCompilerGenerated
            && (let n = m.CompiledName

                [ "Equals"; "GetHashCode"; "CompareTo" ]
                |> List.exists (fun s -> n = s || n.EndsWith("." + s, StringComparison.Ordinal)))

        e.Assembly.FileName.IsNone
        && not (Seq.exists custom e.MembersFunctionsAndValues)
        && (match e.BaseType |> Option.map stripAbbrev with
            | None -> true
            | Some b ->
                match fullNameOf b with
                | Some("System.Object" | "System.ValueType") -> true
                | _ -> b.HasTypeDefinition && ownEqualityGenerated b.TypeDefinition))

/// Structural equality, hashing and comparison of values of type t run no code but compiler-generated members,
/// Object's, FSharp.Core's and Ranvier's (a node's are by reference): nothing that may keep an argument. A type
/// parameter, obj, an interface, a project class that is not sealed (a subclass may override Equals), or another
/// assembly's type may run anything, and so may a Ranvier type that is not a node over arguments that may. seen breaks
/// cycles. False when the type cannot be read.
let rec private plainEqualityWith (seen: HashSet<string>) (t: FSharpType) : bool =
    attempt false (fun () ->
        let t = stripAbbrev t
        let args () = Seq.forall (plainEqualityWith seen) t.GenericArguments

        if t.IsGenericParameter || seen.Count > 64 then
            false
        elif t.IsFunctionType then
            true
        elif t.IsTupleType || t.IsStructTupleType || t.IsAnonRecordType then
            args ()
        elif not t.HasTypeDefinition then
            false
        else
            let e = t.TypeDefinition

            if e.IsArrayType then
                args ()
            elif e.IsEnum || e.IsMeasure then
                true
            // A value of an interface may be any class's that implements it, whose own Equals runs: Ranvier's interfaces
            // (INode, IReactive, ITryReactive) too, which a project class may implement.
            elif e.IsInterface then
                false
            elif e.Assembly.SimpleName = "Ranvier" then
                // A node compares by reference; any other Ranvier type may compare its arguments.
                isNodeEntity e || args ()
            elif e.Assembly.FileName.IsNone then
                // Equals is virtual: only a type no subclass can override is checked by its own members.
                exactlyTyped e
                // Met again inside itself: its members are already being checked.
                && (not (seen.Add(t.Format(FSharpDisplayContext.Empty)))
                    || ownEqualityGenerated e
                    // A class compares by reference; a record, union or struct by its fields.
                    && (not (e.IsFSharpRecord || e.IsFSharpUnion || e.IsValueType)
                        || (let instantiate (ft: FSharpType) =
                                if e.GenericParameters.Count = 0 then
                                    ft
                                else
                                    ft.Instantiate(List.zip (List.ofSeq e.GenericParameters) (List.ofSeq t.GenericArguments))

                            let fieldTypes =
                                if e.IsFSharpUnion then
                                    [ for c in e.UnionCases do
                                          for f in c.Fields -> f.FieldType ]
                                else
                                    [ for f in e.FSharpFields do
                                          if not f.IsStatic then
                                              f.FieldType ]

                            fieldTypes |> List.forall (fun ft -> plainEqualityWith seen (instantiate ft)))))
            else
                match e.TryFullName with
                | Some name when plainData.Contains name -> args ()
                | _ -> false)

let private plainEquality (t: FSharpType) : bool = plainEqualityWith (HashSet()) t

/// Accessible to the whole assembly, so outside it to a friend assembly (InternalsVisibleTo) too: public or internal,
/// inside entities that are public or internal.
let private wideIn (a: FSharpAccessibility) (declaring: FSharpEntity option) =
    let wide (a: FSharpAccessibility) = a.IsPublic || a.IsInternal

    let rec entityWide (e: FSharpEntity) =
        wide e.Accessibility
        && (match e.DeclaringEntity with
            | Some p -> entityWide p
            | None -> true)

    wide a
    && (match declaring with
        | Some e -> entityWide e
        | None -> true)

/// Code outside the assembly may store into this field: it is mutable and accessible outside the assembly, to a friend
/// assembly included. Unreadable counts as settable.
let private fieldSettable (f: FSharpField) =
    attempt true (fun () -> f.IsMutable && wideIn f.Accessibility f.DeclaringEntity)

/// For the getter or setter of an instance auto-property (member val) of a holder class whose backing field can hold a
/// node or a holder: the class and the backing field, X@ for X.
let private autoProperty (m: FSharpMemberOrFunctionOrValue) : (FSharpEntity * FSharpField) option =
    attempt None (fun () ->
        if
            m.Assembly.FileName.IsNone
            && m.IsInstanceMember
            && (m.IsPropertyGetterMethod || m.IsPropertySetterMethod)
        then
            let name = m.CompiledName.Substring 4 + "@"

            match m.DeclaringEntity with
            | Some e when isHolderEntity e ->
                e.FSharpFields
                |> Seq.tryFind (fun f -> f.IsCompilerGenerated && not f.IsStatic && f.Name = name)
                |> Option.filter (fun f -> mayHold f.FieldType)
                |> Option.map (fun f -> e, f)
            | _ -> None
        else
            None)

/// Code outside the assembly may set the auto-property whose getter is m: it has a setter accessible outside the
/// assembly, to a friend assembly included. Unreadable counts as settable.
let private propertySettable (m: FSharpMemberOrFunctionOrValue) =
    attempt true (fun () ->
        let setter = "set_" + m.CompiledName.Substring 4

        match m.DeclaringEntity with
        | Some e ->
            e.MembersFunctionsAndValues
            |> Seq.exists (fun s -> s.IsPropertySetterMethod && s.CompiledName = setter && wideIn s.Accessibility s.DeclaringEntity)
        | None -> true)

/// The compiler-generated Equals, GetHashCode and CompareTo of a project type. They read every field and keep nothing:
/// the walk does not visit them (their Definition is kept).
let private generatedEquality (v: FSharpMemberOrFunctionOrValue) =
    attempt false (fun () ->
        v.IsCompilerGenerated
        && v.IsMember
        && (match v.CompiledName with
            | "Equals"
            | "GetHashCode"
            | "CompareTo" -> true
            | _ -> false)
        && (match v.DeclaringEntity with
            | Some e -> e.Assembly.FileName.IsNone
            | None -> false))

/// The symbol is a Ranvier symbol, or its type mentions a Ranvier entity. Or it is a holder type, a member or field of
/// one (a constructor, an auto-property accessor), an anonymous holder's field, or its type mentions a holder:
/// extracting the code that uses it may add a Store or a holder escape, which other units read.
let private touchesRanvier (model: ApiModel) (symbol: FSharpSymbol) : bool =
    attempt true (fun () ->
        match symbol with
        | :? FSharpGenericParameter -> false
        | :? FSharpMemberOrFunctionOrValue as m ->
            (ApiModel.roleOf model m).IsSome
            || mentionsRanvier m.FullType
            || mentionsHolder m.FullType
            || (m.DeclaringEntity |> Option.exists isHolderEntity)
        | :? FSharpField as f ->
            (f.DeclaringEntity |> Option.exists isRanvierEntity)
            || mentionsRanvier f.FieldType
            || mentionsHolder f.FieldType
            || (f.DeclaringEntity |> Option.exists isHolderEntity)
            || (f.IsAnonRecordField
                && (let _, fieldTypes, _ = f.AnonRecordFieldDetails
                    Array.exists mayHold fieldTypes))
        | :? FSharpUnionCase as u ->
            mentionsRanvier u.ReturnType
            || u.Fields |> Seq.exists (fun f -> mentionsRanvier f.FieldType || mentionsHolder f.FieldType)
        | :? FSharpParameter as p -> mentionsRanvier p.Type || mentionsHolder p.Type
        | :? FSharpActivePatternCase as a -> mentionsRanvier a.Group.OverallType || mentionsHolder a.Group.OverallType
        | :? FSharpEntity as e ->
            isRanvierEntity e
            || isHolderEntity e
            || (e.IsFSharpAbbreviation && (mentionsRanvier e.AbbreviatedType || mentionsHolder e.AbbreviatedType))
        | _ -> symbol.Assembly.SimpleName = "Ranvier")

/// The symbol is of a view assembly, or its type mentions a view-assembly type: extracting the code that uses it may add
/// a binding, an instance or props value, or an exposure (§5.2), which other units read.
let private touchesView (symbol: FSharpSymbol) : bool =
    let ofView (e: FSharpEntity) = ViewModel.isViewAssembly e.Assembly.SimpleName

    attempt true (fun () ->
        match symbol with
        | :? FSharpGenericParameter -> false
        | :? FSharpMemberOrFunctionOrValue as m ->
            ViewModel.isViewAssembly m.Assembly.SimpleName || ViewModel.mentionsView m.FullType
        | :? FSharpField as f -> (f.DeclaringEntity |> Option.exists ofView) || ViewModel.mentionsView f.FieldType
        | :? FSharpUnionCase as u ->
            ViewModel.mentionsView u.ReturnType
            || u.Fields |> Seq.exists (fun f -> ViewModel.mentionsView f.FieldType)
        | :? FSharpParameter as p -> ViewModel.mentionsView p.Type
        | :? FSharpActivePatternCase as a -> ViewModel.mentionsView a.Group.OverallType
        | :? FSharpEntity as e -> ofView e || (e.IsFSharpAbbreviation && ViewModel.mentionsView e.AbbreviatedType)
        | _ -> ViewModel.isViewAssembly symbol.Assembly.SimpleName)

/// True only when no use is of a Ranvier symbol, of a holder type or its members and fields, of a view-assembly symbol,
/// or of a symbol whose type mentions a Ranvier entity, a holder or a view-assembly type (through generic arguments,
/// function types, tuples and abbreviations): the walk would add no node event, no Store, no holder escape and no
/// instance, props or exposure event. Pass the uses whose range starts in the span.
/// It is also false when the span uses a project member or module value defined outside it: a skipped unit would hide
/// that call, and with it the context the callee runs in.
let canSkip (model: ApiModel) (uses: FSharpSymbolUse[]) : bool =
    let defined =
        HashSet<FSharpSymbol>(
            uses |> Seq.filter (fun su -> su.IsFromDefinition) |> Seq.map (fun su -> su.Symbol),
            HashIdentity.Structural
        )

    // Unknown counts as in the project here: the answer that forbids the skip.
    let callsOut (su: FSharpSymbolUse) =
        not su.IsFromDefinition
        && match su.Symbol with
           | :? FSharpMemberOrFunctionOrValue as m ->
               inProjectOr true m
               && attempt true (fun () -> m.IsModuleValueOrMember)
               && not (defined.Contains m)
           | :? FSharpActivePatternCase as a -> inProjectOr true a && not (defined.Contains a)
           | _ -> false

    uses
    |> Array.forall (fun su -> not (touchesRanvier model su.Symbol || touchesView su.Symbol || callsOut su))

let private sameFile (file: string) (r: range) =
    String.Equals(r.FileName, file, StringComparison.OrdinalIgnoreCase)

/// Where a member or value is written in this file: its implementation location, else its declaration, else its body.
let private locationOf (file: string) (v: FSharpMemberOrFunctionOrValue) (fallback: range) : range =
    match attempt None (fun () -> v.ImplementationLocation) with
    | Some r when sameFile file r -> r
    | _ ->
        match attempt None (fun () -> Some v.DeclarationLocation) with
        | Some r when sameFile file r -> r
        | _ -> fallback

/// The source an expression spans in this file: its range joined with every subexpression's. FCS gives a let the range
/// of its binding, not of the body after it.
let private extentOf (file: string) (e: FSharpExpr) : range =
    let rec go (acc: range) (x: FSharpExpr) =
        let acc =
            match attempt None (fun () -> Some x.Range) with
            | Some r when sameFile file r -> Range.unionRanges acc r
            | _ -> acc

        attempt [] (fun () -> x.ImmediateSubExpressions) |> List.fold go acc

    go e.Range e

/// For each span (first line, last line), the ImplementationFile leaves (MemberOrFunctionOrValue, InitAction, or a
/// holder entity's Entity) whose range starts inside it, in source order. A holder entity's leaf is Entity(e, []) at its
/// declaration, for its FieldDecls; its members are leaves of their own. A leaf no span covers joins the unit of the
/// nearest span starting before it, else the first unit, so no leaf is lost; with no spans, all leaves form one unit at
/// the first leaf's line.
let units
    (impl: FSharpImplementationFileContents)
    (spans: (int * int)[])
    : (int * FSharpImplementationFileDeclaration list)[] =
    let leaves = ResizeArray<int * int * FSharpImplementationFileDeclaration>()

    let rec collect (d: FSharpImplementationFileDeclaration) =
        match d with
        | FSharpImplementationFileDeclaration.Entity(e, subs) ->
            match attempt None (fun () -> if isHolderEntity e then Some e.DeclarationLocation else None) with
            | Some r -> leaves.Add(r.StartLine, r.StartColumn, FSharpImplementationFileDeclaration.Entity(e, []))
            | None -> ()

            List.iter collect subs
        | FSharpImplementationFileDeclaration.MemberOrFunctionOrValue(v, _, body) ->
            let r = locationOf impl.FileName v body.Range
            leaves.Add(r.StartLine, r.StartColumn, d)
        | FSharpImplementationFileDeclaration.InitAction action ->
            leaves.Add(action.Range.StartLine, action.Range.StartColumn, d)

    List.iter collect impl.Declarations
    let ordered = leaves |> Seq.sortBy (fun (l, c, _) -> l, c) |> Seq.toArray

    if spans.Length = 0 then
        if ordered.Length = 0 then
            [||]
        else
            let first, _, _ = ordered[0]
            [| first, [ for _, _, d in ordered -> d ] |]
    else
        let owner (line: int) =
            match spans |> Array.tryFindIndex (fun (first, last) -> line >= first && line <= last) with
            | Some i -> i
            | None ->
                spans
                |> Array.indexed
                |> Array.filter (fun (_, (first, _)) -> first <= line)
                |> Array.sortByDescending (fun (_, (first, _)) -> first)
                |> Array.tryHead
                |> Option.map fst
                |> Option.defaultValue 0

        let byUnit = Array.init spans.Length (fun _ -> ResizeArray<FSharpImplementationFileDeclaration>())

        for l, _, d in ordered do
            byUnit[owner l].Add d

        spans |> Array.mapi (fun i (first, _) -> first, List.ofSeq byUnit[i])

/// What a value computed in a run depends on: the nodes its computation read, whether it ran code the walk cannot see,
/// and whether it is a reference made anew. Run is the innermost Tracked frame it was computed in; a value from
/// another run is fixed while this one re-runs, so only a same-run taint reaches a written value.
type private Taint =
    { Reads: NodeRef list
      Opaque: bool
      Fresh: bool
      Run: Frame option }

/// What a local name stands for during the walk, with the taint of the value bound to it.
type private Named =
    /// Bind events were emitted under this key; the name reads as Bound key.
    | LBound of SymbolKey * Taint
    /// The name stands for this flow directly: a parameter, a tuple, a closure, a beta-reduced argument.
    | LFlow of Flow * Taint
    /// A let mutable: Binds under the key. Reading it in a value is opaque: an assignment later in the walk, a loop's
    /// next iteration for one, may feed it.
    | LMutable of SymbolKey
    /// A function of a let rec: it was walked once as an opaque lambda, and applying it is opaque.
    | LRecFn
    /// The builder variable of a node CE the walk is inside (spec §6.3.1): its builder's members take their roles from
    /// this CE. A closure made inside the CE, a row's reader among them, keeps it.
    | LCe of CeScope
    /// The first parameter of a lambda walked as code the graph cannot see: Param(Local lambda, 0), whatever its unseen
    /// callers give and the instances Ranvier.View lends it (Lends). Reading it in a value is opaque, as an unbound name is.
    | LUnseen of NodeRef

/// What an expression's value may carry. Fn holds compiler objects, and lives only during the walk.
and private Flow =
    | Refs of NodeRef list
    | Tup of Flow list
    /// A lambda not run yet, with the scope it closes over. Id tells closure instances apart.
    | Fn of lambda: FSharpExpr * env: ImmutableDictionary<FSharpMemberOrFunctionOrValue, Named> * id: int

/// A node CE being walked: one walk of its body.
and private CeScope =
    { /// The builder variable of the CE's Run(Delay ...).
      Builder: FSharpMemberOrFunctionOrValue
      /// The CE's node: its Create site. None for row, which makes none.
      Node: Site option
      /// The frames at the Run call.
      Outer: Frame list
      /// The bound Run's probe, the walk of what runs once at Run in the caller's frames. A reactive bind ends it, and
      /// a structural member's lambdas run in it on some runs only.
      Probe: bool
      /// row: the frames its bind sources are read in, inside a continuation, where the reader was called.
      Resume: Frame list option
      /// memoTable: its probe runs no let! continuation and no structural member's lambda (TableRunner builds each
      /// outside an evaluation as a thunk), and each key's slot runs all of the body.
      Table: bool
      State: CeState }

/// What the walks of one node CE find.
and private CeState() =
    /// comparer, option or withComparer: the node has a custom comparer.
    member val Custom = false with get, set
    /// The memos a return! ends the probe on: the bound Run's value may be one of them.
    member val Tails: NodeRef list = [] with get, set

type private Env = ImmutableDictionary<FSharpMemberOrFunctionOrValue, Named>

type private Ctx =
    { Frames: Frame list
      Certainty: Certainty
      /// The straight-line block a write is in: a body, branch, loop body or handler.
      Block: Site
      Env: Env }

let private isEnvValue (ctx: Ctx) (e: FSharpExpr) =
    match e with
    | Value v -> ctx.Env.ContainsKey v
    | _ -> false

/// The run a value is computed in: the innermost Tracked frame, if any.
let private runOf (ctx: Ctx) = ctx.Frames |> List.tryFind (fun f -> f.IsTracked)

let private untainted (ctx: Ctx) =
    { Reads = []
      Opaque = false
      Fresh = false
      Run = runOf ctx }

let private merge (ctx: Ctx) (taints: Taint list) =
    { Reads = taints |> List.collect (fun t -> t.Reads) |> List.distinct
      Opaque = taints |> List.exists (fun t -> t.Opaque)
      Fresh = taints |> List.exists (fun t -> t.Fresh)
      Run = runOf ctx }

let private lambdaParts (e: FSharpExpr) =
    match e with
    | Lambda(p, b) -> Some(p, b)
    | DebugPoint(_, Lambda(p, b)) -> Some(p, b)
    | _ -> None

/// A write's value being walked: the nodes it reads, and whether it runs code other than FSharp.Core and reads.
type private ValueScope() =
    member val Reads: NodeRef list = [] with get, set
    member val Opaque = false with get, set

let private core = "Microsoft.FSharp.Core.Operators."

let private coreKey (m: FSharpMemberOrFunctionOrValue) =
    attempt "" (fun () ->
        (match m.DeclaringEntity with
         | Some e -> e.FullName + "."
         | None -> "")
        + m.CompiledName)

let private passThrough =
    set
        [ core + "Identity"
          core + "Box"
          core + "Unbox"
          "Microsoft.FSharp.Core.LanguagePrimitives.IntrinsicFunctions.UnboxGeneric"
          "Microsoft.FSharp.Core.LanguagePrimitives.IntrinsicFunctions.UnboxFast" ]

let private primitives = "Microsoft.FSharp.Core.LanguagePrimitives."

/// FSharp.Core's structural equality, hashing and comparison with FSharp.Core's own comparers: they keep nothing, and
/// run only their arguments' own Equals, GetHashCode and CompareTo. The typed tree names the Generic* functions under
/// LanguagePrimitives, and inlined code their HashCompare intrinsics. A *WithComparer* function is not one: it gives
/// its arguments to the caller's comparer.
let private structural (key: string) =
    not (key.Contains("WithComparer", StringComparison.Ordinal))
    && (key.StartsWith(primitives + "HashCompare.Generic", StringComparison.Ordinal)
        || List.contains
            key
            [ core + "op_Equality"
              core + "op_Inequality"
              core + "Hash"
              core + "Compare"
              primitives + "GenericEquality"
              primitives + "GenericEqualityER"
              primitives + "GenericHash"
              primitives + "GenericLimitedHash"
              primitives + "GenericComparison" ])

let private isOption (t: FSharpType) =
    match fullNameOf t with
    | Some("Microsoft.FSharp.Core.FSharpOption`1" | "Microsoft.FSharp.Core.FSharpValueOption`1") -> true
    | _ -> false

let private integral =
    set
        [ "System.SByte"; "System.Byte"; "System.Int16"; "System.UInt16"; "System.Int32"; "System.UInt32"
          "System.Int64"; "System.UInt64"; "System.IntPtr"; "System.UIntPtr" ]

let rec private strip (e: FSharpExpr) =
    match e with
    | DebugPoint(_, x) -> strip x
    | _ -> e

let private lazyCreate = "Microsoft.FSharp.Control.LazyExtensions.Create"
let private lazyForce = "Microsoft.FSharp.Control.LazyExtensions.Force"

/// F# makes three bindings of a recursive value v (let rec v = e, v not a function): a thunk f of e, its lazy
/// lz = Lazy.Create f, and v = lz.Force(); e reads v as lz.Force(). Given the right-hand side of each binding, each such
/// (f, f's right-hand side, lz, v). In a function, f's right-hand side is fun () -> e; at module level, f is a function
/// whose body is e.
let private recursiveValues
    (binds: (FSharpMemberOrFunctionOrValue * FSharpExpr) list)
    : (FSharpMemberOrFunctionOrValue * FSharpExpr * FSharpMemberOrFunctionOrValue * FSharpMemberOrFunctionOrValue) list =
    let isCore name (m: FSharpMemberOrFunctionOrValue) = isFSharpCore m && coreKey m = name

    let named (u: FSharpMemberOrFunctionOrValue) (x: FSharpExpr) =
        match strip x with
        | Value named' -> named'.Equals u
        | _ -> false

    attempt [] (fun () ->
        [ for lz, e in binds do
              match strip e with
              | Call(None, m, _, _, [ Value f ]) when isCore lazyCreate m ->
                  let thunk = binds |> List.tryFind (fun (u, _) -> u.Equals f)

                  let forced =
                      binds
                      |> List.tryFind (fun (_, x) ->
                          match strip x with
                          | Call(Some o, m, _, _, _) -> isCore lazyForce m && named lz o
                          | _ -> false)

                  match thunk, forced with
                  | Some(_, made), Some(v, _) -> yield f, made, lz, v
                  | _ -> ()
              | _ -> () ])

let private isNonzeroInt (e: FSharpExpr) =
    match strip e with
    | Const(v, _) ->
        match v with
        | :? int32 as i -> i <> 0
        | :? int64 as i -> i <> 0L
        | :? int16 as i -> i <> 0s
        | :? sbyte as i -> i <> 0y
        | :? byte as i -> i <> 0uy
        | :? uint16 as i -> i <> 0us
        | :? uint32 as i -> i <> 0u
        | :? uint64 as i -> i <> 0UL
        | :? nativeint as i -> i <> 0n
        | :? unativeint as i -> i <> 0un
        | _ -> false
    | _ -> false

/// For a call to interface slot m on receiver: the receiver with UnboxGeneric and Coerce stripped, when its static type
/// is exactly typed (exactlyTyped), and that type's own implementation of the slot, found through its
/// ImplementedAbstractSignatures. None when m is not an interface's slot, or the implementation is not one member.
let private slotImplementation
    (m: FSharpMemberOrFunctionOrValue)
    (receiver: FSharpExpr)
    : (FSharpExpr * FSharpMemberOrFunctionOrValue) option =
    let rec inner (x: FSharpExpr) =
        match x with
        | DebugPoint(_, y)
        | Coerce(_, y) -> inner y
        | Call(None, u, _, _, [ y ]) when isFSharpCore u && coreKey u = primitives + "IntrinsicFunctions.UnboxGeneric" ->
            inner y
        | _ -> x

    attempt None (fun () ->
        match m.DeclaringEntity with
        | Some slotOwner when m.IsDispatchSlot && slotOwner.IsInterface ->
            let x = inner receiver
            let t = stripAbbrev x.Type

            if t.HasTypeDefinition && exactlyTyped t.TypeDefinition then
                let owner = Some slotOwner.FullName

                let implementations =
                    t.TypeDefinition.MembersFunctionsAndValues
                    |> Seq.filter (fun impl ->
                        impl.ImplementedAbstractSignatures
                        |> Seq.exists (fun s -> s.Name = m.CompiledName && fullNameOf s.DeclaringType = owner))
                    |> List.ofSeq

                match implementations with
                | [ impl ] -> Some(x, impl)
                | _ -> None
            else
                None
        | _ -> None)

/// A range as a Site, with the caller's spelling of the path when the range is in that file.
let private siteIn (file: string) (r: range) : Site =
    { File = (if sameFile file r then file else r.FileName)
      Line = r.StartLine
      Column = r.StartColumn
      EndLine = r.EndLine
      EndColumn = r.EndColumn }

let private keyOf (file: string) (m: FSharpMemberOrFunctionOrValue) : SymbolKey =
    match attempt "" (fun () -> m.XmlDocSig) with
    | "" -> Local(siteIn file (attempt Range.range0 (fun () -> m.DeclarationLocation)))
    | sig' -> Global sig'

/// Accessible outside the assembly: public, inside public entities only.
let private isPublic (m: FSharpMemberOrFunctionOrValue) =
    let rec entityPublic (e: FSharpEntity) =
        e.Accessibility.IsPublic
        && (match e.DeclaringEntity with
            | Some p -> entityPublic p
            | None -> true)

    attempt true (fun () ->
        m.Accessibility.IsPublic
        && (match m.DeclaringEntity with
            | Some e -> entityPublic e
            | None -> true))

/// Accessible to the whole assembly, so to a friend assembly too: public or internal, inside entities that are public
/// or internal. Unreadable counts as accessible.
let private isAssemblyWide (m: FSharpMemberOrFunctionOrValue) =
    let wide (a: FSharpAccessibility) = a.IsPublic || a.IsInternal

    let rec entityWide (e: FSharpEntity) =
        wide e.Accessibility
        && (match e.DeclaringEntity with
            | Some p -> entityWide p
            | None -> true)

    attempt true (fun () ->
        wide m.Accessibility
        && (match m.DeclaringEntity with
            | Some e -> entityWide e
            | None -> true))

/// A member reached through dispatch: an override, an interface implementation or a dispatch slot. A dispatched call
/// is opaque to the walk, and code outside the project graph (string, a collection, the host) may make one. A readable
/// module function or value never is; anything whose flags cannot be read counts as dispatched.
let private isDispatched (m: FSharpMemberOrFunctionOrValue) =
    attempt true (fun () ->
        m.IsMember
        && (m.IsOverrideOrExplicitInterfaceImplementation
            || m.IsDispatchSlot
            || not (Seq.isEmpty m.ImplementedAbstractSignatures)))

let private isEntryPoint (m: FSharpMemberOrFunctionOrValue) =
    attempt false (fun () ->
        m.Attributes
        |> Seq.exists (fun a -> a.AttributeType.TryFullName = Some "Microsoft.FSharp.Core.EntryPointAttribute"))

let private noLocals: Env =
    ImmutableDictionary.Create<FSharpMemberOrFunctionOrValue, Named>(HashIdentity.Structural)

/// A function argument of a Ranvier.View call, walked (Walker.ViewLambda).
type private Walked =
    { /// The lambda's site.
      At: Site
      /// The flow of its innermost body.
      Result: Flow
      /// The type of its innermost body.
      ResultType: FSharpType
      /// Where the body was walked.
      Inner: Ctx
      /// Every parameter Ranvier.View gives at once was found: the body's result is what Ranvier.View gets.
      Complete: bool }

/// The type rule for a parameter whose value the walk does not follow: unknown when its type can hold a node or is a
/// holder.
let private ruled (p: FSharpMemberOrFunctionOrValue) : Flow =
    if attempt true (fun () -> mayHold p.FullType) then
        Refs [ Unknown("the value " + attempt "" (fun () -> p.DisplayName)) ]
    else
        Refs []

/// How many arguments Ranvier.View gives a function of this declared parameter type at once: each curried parameter up
/// to a result that is not a function, or that is a thunk (unit -> _), which it keeps and runs later (a placed hook's
/// cleanup). None when the type is not a function or cannot be read.
let private appliedCount (declared: FSharpType) : int option =
    attempt None (fun () ->
        let rec go (n: int) (t: FSharpType) =
            let t = stripAbbrev t

            if t.IsFunctionType && fullNameOf t.GenericArguments[0] <> Some "Microsoft.FSharp.Core.Unit" then
                go (n + 1) t.GenericArguments[1]
            else
                n

        match go 0 declared with
        | 0 -> None
        | n -> Some n)

/// The Ranvier.View members whose component's instance Ranvier.View builds itself, from a class or static members.
let private componentBuilders =
    set
        [ for entity in [ "Ranvier.View.Dsl.Builders"; "Ranvier.View.Sugar.Builders" ] do
              for name in [ "ofMembers"; "ofClass" ] -> entity + ".Component." + name ]

type private Walker(model: ApiModel, file: string) =
    let events = ResizeArray<Event>()
    let mutable opaque = false
    let mutable nextFn = 0
    /// Applications of local closures walked inline; past it, applying one is opaque.
    let mutable inlineBudget = 512
    /// Closures walked as opaque lambdas, by closure and frames, with what each walk read: a write's value that uses
    /// the closure again gets those reads.
    let walkedOpaque = Dictionary<int * Frame list, ValueScope>()
    /// The written values and the let initializers being walked, innermost on top: each read and each opaque call
    /// is recorded in all of them.
    let values = Stack<ValueScope>()
    /// The argument flows each target of the enclosing decision trees receives, innermost tree on top.
    let targets = Stack<ResizeArray<(Flow * Taint) list>[]>()
    /// Keys whose node was chosen at run time (by a branch, or by assignment), with the run that chose it.
    let chosen = Dictionary<SymbolKey, Frame option>()
    /// The parameters of the declarations walked: a name of one carries exactly what the declaration's callers give it.
    let declParams = HashSet<FSharpMemberOrFunctionOrValue>(HashIdentity.Structural)
    /// The lazies of the recursive values walked (recursiveValues): forcing one gives the value.
    let recursiveLazies = HashSet<FSharpMemberOrFunctionOrValue>(HashIdentity.Structural)

    let site = siteIn file

    let emit (e: Event) = events.Add e

    let callsOpaque () =
        for v in values do
            v.Opaque <- true

    /// A name's value used here carries what its computation read, when it was computed in this run.
    let replay (ctx: Ctx) (t: Taint) =
        if t.Run = runOf ctx then
            for v in values do
                v.Reads <- t.Reads @ v.Reads

                if t.Opaque then
                    v.Opaque <- true

    let isChosen (ctx: Ctx) (refs: NodeRef list) =
        List.length (List.distinct refs) > 1
        || refs
           |> List.exists (fun r ->
               match r with
               | Bound k ->
                   match chosen.TryGetValue k with
                   | true, run -> run = runOf ctx
                   | _ -> false
               | _ -> false)

    let isValueRead (m: FSharpMemberOrFunctionOrValue) =
        match ApiModel.roleOf model m with
        | Some(ReadsTracked | ReadsUntracked) ->
            List.contains (attempt "" (fun () -> m.CompiledName)) [ "get_Value"; "get_Peek"; "Peek" ]
        | _ -> false

    /// The value of e may be a reference made anew on each run: under the default cutoff, which compares references,
    /// writing it always wakes the readers. A read of a node or of a name fixed before this run is not new.
    let rec fresh (ctx: Ctx) (locals: (FSharpMemberOrFunctionOrValue * bool) list) (e: FSharpExpr) : bool =
        attempt true (fun () ->
            match e with
            | DebugPoint(_, x)
            | TypeLambda(_, x) -> fresh ctx locals x
            | Coerce(_, x) -> (stripAbbrev x.Type).TypeDefinition.IsValueType || fresh ctx locals x
            | Const _
            | DefaultValue _ -> false
            | Value v ->
                match locals |> List.tryFind (fun (u, _) -> u.Equals v) with
                | Some(_, f) -> f
                | None ->
                    match ctx.Env.TryGetValue v with
                    | true, LFlow(Refs rs, _) when rs |> List.exists (fun r -> r.IsParam) -> true
                    | true, (LBound(_, t) | LFlow(_, t)) -> t.Fresh && t.Run = runOf ctx
                    | true, _ -> true
                    | _ -> not (moduleValue v) || v.IsMutable
            | Let((v, b, _), body) -> fresh ctx ((v, fresh ctx locals b) :: locals) body
            | Sequential(_, x)
            | LetRec(_, x)
            | TryFinally(x, _, _, _) -> fresh ctx locals x
            | IfThenElse(_, t, f) -> fresh ctx locals t || fresh ctx locals f
            | TryWith(x, _, _, _, h, _, _) -> fresh ctx locals x || fresh ctx locals h
            | DecisionTree(_, ts) ->
                ts |> List.exists (fun (vars, body) -> fresh ctx ([ for v in vars -> v, true ] @ locals) body)
            | NewUnionCase(_, _, []) -> false
            | TupleGet(_, _, x)
            | UnionCaseGet(x, _, _, _)
            | AnonRecordGet(x, _, _)
            | FSharpFieldGet(Some x, _, _) -> fresh ctx locals x
            | Call(Some _, m, _, _, _) when isValueRead m -> false
            | Call(None, m, _, _, []) when moduleValue m -> m.IsMutable
            | Call(None, m, _, _, [ x ]) when isFSharpCore m && coreKey m = core + "Box" ->
                (stripAbbrev x.Type).TypeDefinition.IsValueType || fresh ctx locals x
            | Call(None, m, _, _, [ x ]) when isFSharpCore m && passThrough.Contains(coreKey m) -> fresh ctx locals x
            | _ -> true)

    let branch (ctx: Ctx) (x: FSharpExpr) =
        { ctx with
            Certainty = May
            Block = site x.Range }

    /// A node CE's body that may or may not run in each of the node's evaluations: its events from index start on that
    /// run in that body, whose innermost tracked frame is Tracked(node, false), happen on some runs only.
    let mayInRun (start: int) (node: Site) =
        let inRun (frames: Frame list) =
            List.tryFind (fun (f: Frame) -> f.IsTracked) frames = Some(Tracked(node, false))

        for i in start .. events.Count - 1 do
            match events[i] with
            | Read(t, at, Must, fs) when inRun fs -> events[i] <- Read(t, at, May, fs)
            | Write(t, at, Must, v, block, fs) when inRun fs -> events[i] <- Write(t, at, May, v, block, fs)
            | Event.Call(g, args, at, Must, fs) when inRun fs -> events[i] <- Event.Call(g, args, at, May, fs)
            | _ -> ()

    /// The CE on builder variable b cannot be modelled: its body calls a member of the builder the model does not list,
    /// or makes a timer-gated node (spec §6.3.1). True when the tree cannot be read.
    let rec ceOpaque (b: FSharpMemberOrFunctionOrValue) (x: FSharpExpr) : bool =
        attempt true (fun () ->
            let here =
                match x with
                | Call(obj, m, _, _, _) ->
                    match ApiModel.roleOf model m, Option.map strip obj with
                    | Some TimerGated, _ -> true
                    | Some(InCe _), _ -> false
                    | _, Some(Value v) -> v.Equals b
                    | _ -> false
                | _ -> false

            here || List.exists (ceOpaque b) x.ImmediateSubExpressions)

    let describe (e: FSharpExpr) =
        attempt "an expression the walk does not resolve" (fun () ->
            match e with
            | Call(_, m, _, _, _) -> "the result of " + m.DisplayName
            | Application _ -> "the result of a function value"
            | Value v -> "the value " + v.DisplayName
            | FSharpFieldGet(_, _, f) -> "the field " + f.Name
            | _ -> "an expression the walk does not resolve")

    member _.Events = events

    member _.Opaque
        with get () = opaque
        and set v = opaque <- v

    /// The flow of e, and the taint of its value: what its computation read, whether it ran opaque code, whether it
    /// is a fresh reference.
    member w.Tainted(ctx: Ctx, e: FSharpExpr) : Flow * Taint =
        let scope = ValueScope()
        values.Push scope

        let flow =
            try
                w.Walk(ctx, e)
            finally
                values.Pop() |> ignore

        flow,
        { Reads = List.distinct scope.Reads
          Opaque = scope.Opaque
          Fresh = fresh ctx [] e
          Run = runOf ctx }

    /// The flow of e. Type rule: a value the walk cannot resolve whose type can hold a node or is a holder is Unknown.
    member w.Walk(ctx: Ctx, e: FSharpExpr) : Flow =
        match w.WalkCore(ctx, e) with
        | Refs [] when not (isEnvValue ctx e) && attempt true (fun () -> mayHold e.Type) -> Refs [ Unknown(describe e) ]
        | f -> f

    member w.WalkCore(ctx: Ctx, e: FSharpExpr) : Flow =
        let at () = site e.Range
        let discard (x: FSharpExpr) = w.Walk(ctx, x) |> ignore

        match e with
        | DebugPoint(_, x)
        | TypeLambda(_, x)
        | Coerce(_, x) -> w.Walk(ctx, x)
        | Value v -> w.ValueOf(ctx, v)
        // Every instance of a project class is built by the project's constructors: `this` in its constructor and in its
        // let functions is a holder built in the project, of its class and of its base holder classes. It may be a
        // subclass instance: Join escapes the subclasses with the class (Extends), also when the class holds no node.
        | ThisValue t when isHolder t || isProjectType t -> Refs(holdersOf t)
        | Const _
        | DefaultValue _
        | ThisValue _
        | BaseValue _
        | WitnessArg _ -> Refs []
        | Lambda _ -> Fn(e, ctx.Env, w.NextFn())
        | Let((v, b, _), body) ->
            let flow, taint = w.Tainted(ctx, b)
            w.Walk(w.BindLocal(ctx, v, flow, taint, isEnvValue ctx b), body)
        | LetRec(binds, body) ->
            match recursiveValues [ for v, b, _ in binds -> v, b ] with
            | [ f, thunk, lz, v ] when binds.Length = 3 && (lambdaParts thunk).IsSome ->
                w.Walk(w.RecursiveValue(ctx, f, snd (lambdaParts thunk).Value, lz, v), body)
            | _ ->
                let inner = w.BindRec(ctx, [ for v, _, _ in binds -> v ], [ for _, b, _ in binds -> b ])
                w.Walk(inner, body)
        | Sequential(a, b) ->
            discard a
            w.Walk(ctx, b)
        | IfThenElse(c, t, f) ->
            discard c
            w.Union(ctx, [ w.Walk(branch ctx t, t); w.Walk(branch ctx f, f) ])
        | DecisionTree(d, ts) -> w.DecisionTree(ctx, d, ts)
        | DecisionTreeSuccess(i, args) ->
            let flows = args |> List.map (fun a -> w.Tainted(ctx, a))

            if targets.Count > 0 then
                let received = targets.Peek()

                if i < received.Length then
                    received[i].Add flows

            Refs []
        | Call(obj, m, typeArgs, methodArgs, args) -> w.Call(ctx, e, obj, m, typeArgs @ methodArgs, args)
        | NewObject(ctor, typeArgs, args) ->
            // An element or builder of a checked Ranvier.View release is classified as a call is (ruling T5-1b).
            let view =
                lazy (attempt None (fun () -> ViewModel.classify ctor [ for a in args -> a.Type ] e.Type))

            match ApiModel.roleOf model ctor with
            | None when not (inProject ctor) && view.Value.IsSome ->
                w.View(ctx, at (), None, ctor, typeArgs, args, view.Value.Value, e.Type)
            | None when inProject ctor && isHolder e.Type ->
                // The constructor body's stores and the call's parameters carry the arguments. Its value is what the
                // constructor returns: a holder of its class, or unknown when it has no Definition.
                w.ProjectCall(ctx, at (), None, ctor, args, false, true)
            | None when inProject ctor -> w.ProjectCall(ctx, at (), None, ctor, args, true, false)
            // A Ranvier constructor the model lists (MemoTableAt, MemoTableTryAt); any other is Opaque.
            | Some role -> w.Ranvier(ctx, e, at (), None, args, role)
            | None -> w.OpaqueCall(ctx, at (), None, args)
        | Application(f, _, args) ->
            let ff = w.Walk(ctx, f)
            w.Apply(ctx, at (), ff, args |> List.map (fun a -> w.Argument(ctx, a)))
        | NewTuple(_, args) -> Tup [ for a in args -> w.Walk(ctx, a) ]
        | TupleGet(_, i, x) ->
            match w.Walk(ctx, x) with
            | Tup items when i < items.Length -> items[i]
            | f -> Refs(w.RefsOf(ctx, f))
        | NewUnionCase(t, _, [ x ]) when isOption t -> w.Walk(ctx, x)
        | UnionCaseGet(x, t, _, _) when isOption t -> w.Walk(ctx, x)
        | NewRecord(t, args) when isHolder t ->
            let fields =
                attempt [] (fun () -> [ for f in (stripAbbrev t).TypeDefinition.FSharpFields do if not f.IsStatic then f.Name, f.FieldType ])

            w.Construct(ctx, at (), t, fields, args)
        | NewAnonRecord(t, args) when isHolder t ->
            let fields =
                attempt [] (fun () ->
                    let t = stripAbbrev t
                    List.zip (List.ofArray t.AnonRecordTypeDetails.SortedFieldNames) (List.ofSeq t.GenericArguments))

            w.Construct(ctx, at (), t, fields, args)
        | AnonRecordGet(x, t, i) when isHolder t ->
            match attempt None (fun () -> Some((stripAbbrev t).AnonRecordTypeDetails.SortedFieldNames[i], (stripAbbrev t).GenericArguments[i])) with
            | Some(name, fieldType) when mayHold fieldType -> w.ReadField(ctx, x, typeKey t, name, false)
            | _ ->
                discard x
                Refs []
        // A field's key is its declaring entity's, whatever the type of the value it is read through.
        | FSharpFieldGet(Some x, _, field) when (holderField field).IsSome ->
            // A mutable field holds what code earlier in the run stored, which the walk does not follow.
            if attempt true (fun () -> field.IsMutable) then
                callsOpaque ()

            w.ReadField(ctx, x, (holderField field).Value, field.Name, fieldSettable field)
        | FSharpFieldSet(Some x, _, field, value) when (holderField field).IsSome ->
            callsOpaque ()
            let into = w.RefsOf(ctx, w.Walk(ctx, x)) |> List.distinct
            w.StoreInto(ctx, at (), into, (holderField field).Value, field.Name, value)
            Refs []
        | NewUnionCase(_, _, args)
        | NewRecord(_, args)
        | NewAnonRecord(_, args)
        | NewArray(_, args) -> w.EscapeArgs(ctx, at (), args)
        | ILAsm(_, _, args) ->
            callsOpaque ()
            w.EscapeArgs(ctx, at (), args)
        | UnionCaseGet(x, _, _, _)
        | UnionCaseTest(x, _, _)
        | UnionCaseTag(x, _)
        | AnonRecordGet(x, _, _) ->
            discard x
            Refs []
        | TypeTest(_, x) ->
            // Which node a parameter holds is the caller's choice. In the caller's run, a test of its type is data
            // from the caller that no read carries.
            let rec holdsParam (f: Flow) =
                match f with
                | Refs rs -> rs |> List.exists (fun r -> r.IsParam)
                | Tup items -> List.exists holdsParam items
                | Fn _ -> false

            if holdsParam (w.Walk(ctx, x)) && runOf ctx = None then
                callsOpaque ()

            Refs []
        | FSharpFieldGet(obj, _, field) ->
            // A mutable field holds what code earlier in the run stored, which the walk does not follow.
            if attempt true (fun () -> field.IsMutable) then
                callsOpaque ()

            Option.iter discard obj
            Refs []
        | ILFieldGet(obj, _, _) ->
            callsOpaque ()
            Option.iter discard obj
            Refs []
        | FSharpFieldSet(obj, _, _, x)
        | ILFieldSet(obj, _, _, x) ->
            callsOpaque ()
            Option.iter discard obj
            w.EscapeArg(ctx, at (), x)
            Refs []
        | ValueSet(v, x) ->
            w.Assign(ctx, v, x)
            Refs []
        | AddressOf x ->
            // A byref: the callee may read or store any value through it.
            callsOpaque ()

            match strip x with
            | Value v ->
                match ctx.Env.TryGetValue v with
                | true, (LBound(key, _) | LMutable key) ->
                    emit (Bind(key, Unknown "a byref to it was taken"))
                    chosen[key] <- runOf ctx
                | _ -> ()
            | _ -> ()

            w.Walk(ctx, x)
        | AddressSet(a, x) ->
            callsOpaque ()
            discard a
            w.EscapeArg(ctx, at (), x)
            Refs []
        | WhileLoop(guard, body, _) ->
            let loop = { ctx with Frames = Loop :: ctx.Frames }
            w.Walk(loop, guard) |> ignore
            w.Walk(branch loop body, body) |> ignore
            Refs []
        | FastIntegerForLoop(lo, hi, body, _, _, _) ->
            discard lo
            discard hi
            let loop = { ctx with Frames = Loop :: ctx.Frames }

            let inner =
                match body with
                | Lambda(_, b) -> b
                | b -> b

            w.Walk(branch loop inner, inner) |> ignore
            Refs []
        | TryWith(body, _, filter, _, handler, _, _) ->
            let fb = w.Walk(ctx, body)
            w.Walk(branch ctx filter, filter) |> ignore
            w.Union(ctx, [ fb; w.Walk(branch ctx handler, handler) ])
        | TryFinally(body, fin, _, _) ->
            let fb = w.Walk(ctx, body)
            discard fin
            fb
        | NewDelegate(_, x) ->
            w.EscapeArg(ctx, at (), x)
            Refs []
        | Quote x ->
            // Quoted code runs only where something evaluates it: opaque, and what it names escapes.
            opaque <- true
            callsOpaque ()
            w.OpaqueBody(ctx, at (), x, ctx.Env)
            Refs []
        | ObjectExpr(objType, baseCall, overrides, interfaces) ->
            callsOpaque ()
            let built = w.Walk(ctx, baseCall)
            let before = events.Count

            for o in overrides @ List.collect snd interfaces do
                w.OpaqueBody(ctx, at (), o.Body, ctx.Env)

            // An object expression that captures a node: its methods run where the walk cannot see.
            if events.Count > before then
                opaque <- true

            // Over a project holder class, the object is a value of that holder, built by the base constructor call.
            if attempt false (fun () -> isHolder objType) then
                Refs(w.RefsOf(ctx, built))
            else
                Refs []
        | TraitCall(_, name, _, _, _, args) ->
            callsOpaque ()

            for a in args do
                w.Expose a.Type

            let refs = args |> List.collect (fun a -> w.RefsOf(ctx, w.Walk(ctx, a)))
            w.EscapeRefs(ctx, at (), refs)

            if not refs.IsEmpty then
                emit (Read(Unknown("trait call " + name), at (), May, ctx.Frames))

            Refs []
        | _ ->
            // A form this walk does not model: anything inside may run, and any node in it escapes.
            callsOpaque ()

            for x in e.ImmediateSubExpressions do
                w.Expose x.Type
                w.Escape(ctx, at (), w.Walk({ ctx with Certainty = May }, x))

            Refs []

    /// A name's flow. Inside a written value or a let initializer it also carries its value's taint (a same-run local),
    /// or makes the value opaque (a parameter, a lambda's argument, a mutable: what feeds them is not in this walk).
    member w.ValueOf(ctx: Ctx, v: FSharpMemberOrFunctionOrValue) : Flow =
        match ctx.Env.TryGetValue v with
        | true, LBound(key, taint) ->
            replay ctx taint
            Refs [ Bound key ]
        | true, LFlow(f, taint) ->
            replay ctx taint
            f
        | true, LMutable key ->
            callsOpaque ()
            Refs [ Bound key ]
        | true, LUnseen r ->
            callsOpaque ()
            Refs [ r ]
        | true, LRecFn
        // A builder is not a node.
        | true, LCe _ -> Refs []
        | _ when moduleValue v ->
            // An immutable module value is fixed once the module is initialised; a mutable one is not.
            if attempt true (fun () -> v.IsMutable) then
                callsOpaque ()

            if attempt true (fun () -> mayHold v.FullType) then
                Refs [ Bound(keyOf file v) ]
            else
                Refs []
        | _ ->
            callsOpaque ()
            Refs []

    /// Binds a local to the flow and taint of its value. followed: the value is a name the walk follows, so the flow is
    /// that name's, as Walk's type rule takes it (a builder's token value, which is not a node).
    member w.BindLocal(ctx: Ctx, v: FSharpMemberOrFunctionOrValue, flow: Flow, taint: Taint, followed: bool) : Ctx =
        let key () =
            Local(site (attempt Range.range0 (fun () -> v.DeclarationLocation)))

        // The type rule, for a name: one that may hold a node but has no flow is Unknown.
        let flow =
            match flow with
            | Refs [] when not followed && attempt true (fun () -> mayHold v.FullType) ->
                Refs [ Unknown("the value " + attempt "" (fun () -> v.DisplayName)) ]
            | f -> f

        let bindAll (k: SymbolKey) (refs: NodeRef list) =
            for r in List.distinct refs do
                emit (Bind(k, r))

        // A create bound here is named by the local, for NodeInfo.Label. A name the compiler made (matchValue,
        // patternInput) is no let of the source.
        let name (refs: NodeRef list) =
            if not (attempt true (fun () -> v.IsCompilerGenerated)) then
                let n = attempt "" (fun () -> v.DisplayName)

                if n <> "" then
                    for r in List.distinct refs do
                        match r with
                        | Node s -> emit (Named(s, n))
                        | _ -> ()

        let local =
            match flow with
            | _ when attempt true (fun () -> v.IsMutable) ->
                let k = key ()
                let refs = w.RefsOf(ctx, flow)
                bindAll k refs
                name refs
                chosen[k] <- runOf ctx
                LMutable k
            | Refs [] -> LFlow(flow, taint)
            | Refs rs ->
                let k = key ()
                bindAll k rs
                name rs

                if isChosen ctx rs then
                    chosen[k] <- runOf ctx

                LBound(k, taint)
            | Tup _
            | Fn _ -> LFlow(flow, taint)

        { ctx with Env = ctx.Env.SetItem(v, local) }

    member w.BindRec(ctx: Ctx, binds: FSharpMemberOrFunctionOrValue list, exprs: FSharpExpr list) : Ctx =
        let env = binds |> List.fold (fun (env: Env) v -> env.SetItem(v, LRecFn)) ctx.Env
        let inner = { ctx with Env = env }

        for b in exprs do
            match lambdaParts b with
            | Some _ -> w.RefsOf(inner, Fn(b, env, w.NextFn())) |> ignore
            | None -> w.Escape(inner, site b.Range, w.Walk(inner, b))

        inner

    /// A recursive value in a function (recursiveValues): its binding forces the lazy, which runs the thunk's body made
    /// now, here, once. Inside made, the lazy is the value's name. Gives the context with the value bound.
    member w.RecursiveValue
        (
            ctx: Ctx,
            f: FSharpMemberOrFunctionOrValue,
            made: FSharpExpr,
            lz: FSharpMemberOrFunctionOrValue,
            v: FSharpMemberOrFunctionOrValue
        ) : Ctx =
        let key = Local(site (attempt Range.range0 (fun () -> v.DeclarationLocation)))
        recursiveLazies.Add lz |> ignore
        let env = ctx.Env.SetItem(f, LRecFn).SetItem(lz, LFlow(Refs [ Bound key ], untainted ctx))
        let flow, taint = w.Tainted({ ctx with Env = env }, made)
        let refs = w.RefsOf(ctx, flow) |> List.distinct

        for r in refs do
            emit (Bind(key, r))

        if refs.IsEmpty && attempt true (fun () -> mayHold v.FullType) then
            emit (Bind(key, Unknown("the value " + attempt "" (fun () -> v.DisplayName))))

        { ctx with Env = env.SetItem(v, LBound(key, taint)) }

    member _.NextFn() =
        nextFn <- nextFn + 1
        nextFn

    member w.Assign(ctx: Ctx, v: FSharpMemberOrFunctionOrValue, x: FSharpExpr) : unit =
        let flow = w.Walk(ctx, x)

        match ctx.Env.TryGetValue v with
        | true, (LMutable key | LBound(key, _)) ->
            for r in w.RefsOf(ctx, flow) do
                emit (Bind(key, r))
        | false, _ when moduleValue v ->
            for r in w.RefsOf(ctx, flow) do
                emit (Bind(keyOf file v, r))
        | _ -> w.Escape(ctx, site x.Range, flow)

    member w.Union(ctx: Ctx, flows: Flow list) : Flow =
        match flows with
        | [] -> Refs []
        | [ f ] -> f
        | _ ->
            let tuples =
                flows
                |> List.choose (fun f ->
                    match f with
                    | Tup items -> Some items
                    | _ -> None)

            match tuples with
            | first :: _ when tuples.Length = flows.Length && tuples |> List.forall (fun t -> t.Length = first.Length) ->
                Tup [ for i in 0 .. first.Length - 1 -> w.Union(ctx, tuples |> List.map (fun t -> t[i])) ]
            | _ -> Refs(flows |> List.collect (fun f -> w.RefsOf(ctx, f)) |> List.distinct)

    member w.DecisionTree(ctx: Ctx, d: FSharpExpr, ts: (FSharpMemberOrFunctionOrValue list * FSharpExpr) list) : Flow =
        let received = Array.init ts.Length (fun _ -> ResizeArray<(Flow * Taint) list>())
        targets.Push received

        try
            w.Walk(ctx, d) |> ignore
        finally
            targets.Pop() |> ignore

        let results =
            ts
            |> List.mapi (fun i (vars, body) ->
                let bound =
                    vars
                    |> List.indexed
                    |> List.fold
                        (fun c (j, v) ->
                            // A target's variable is the union of what each success passes it, with their taints.
                            let args = [ for args in received[i] do if j < args.Length then args[j] ]
                            w.BindLocal(c, v, w.Union(c, List.map fst args), merge c (List.map snd args), false))
                        (branch ctx body)

                w.Walk(bound, body))

        w.Union(ctx, results)

    /// The nodes a flow carries. A closure in it may be run by whoever gets the value: it is walked as an opaque lambda.
    member w.RefsOf(ctx: Ctx, flow: Flow) : NodeRef list =
        match flow with
        | Refs rs -> rs
        | Tup items -> items |> List.collect (fun f -> w.RefsOf(ctx, f))
        | Fn(lambda, env, id) ->
            match walkedOpaque.TryGetValue((id, ctx.Frames)) with
            | true, walked ->
                for v in values do
                    v.Reads <- walked.Reads @ v.Reads
                    v.Opaque <- v.Opaque || walked.Opaque
            | _ ->
                let rec body (e: FSharpExpr) =
                    match e with
                    | Lambda(_, b) -> body b
                    | _ -> e

                let l = site lambda.Range

                // The first parameter is what the lambda's callers give: Ranvier.View lends it an instance when the
                // lambda reaches a binding, handler or hook through a parameter (Lends).
                let env =
                    match lambda with
                    | Lambda(p, _) when attempt true (fun () -> mayHold p.FullType) -> env.SetItem(p, LUnseen(Param(Local l, 0)))
                    | _ -> env

                let walked = ValueScope()
                walkedOpaque[(id, ctx.Frames)] <- walked
                values.Push walked

                try
                    w.OpaqueBody(ctx, l, body lambda, env)
                finally
                    values.Pop() |> ignore

            []

    /// Walks code that runs where the walk cannot see, any number of times: a Lambda frame, May, its result escapes.
    member w.OpaqueBody(ctx: Ctx, at: Site, body: FSharpExpr, env: Env) : unit =
        let inner =
            { Frames = Lambda at :: ctx.Frames
              Certainty = May
              Block = site body.Range
              Env = env }

        w.Escape(inner, site body.Range, w.Walk(inner, body))

    member w.EscapeRefs(ctx: Ctx, at: Site, refs: NodeRef list) : unit =
        for r in List.distinct refs do
            match r with
            // An unknown value's nodes escaped where they were stored.
            | Unknown _ -> ()
            | _ -> emit (Escape(r, at, ctx.Frames))

    member w.Escape(ctx: Ctx, at: Site, flow: Flow) : unit = w.EscapeRefs(ctx, at, w.RefsOf(ctx, flow))

    /// An argument of an application: its flow, its taint and its type.
    member w.Argument(ctx: Ctx, a: FSharpExpr) : Flow * Taint * FSharpType =
        let flow, taint = w.Tainted(ctx, a)
        flow, taint, a.Type

    /// Applies a function's flow to arguments' flows and taints.
    member w.Apply(ctx: Ctx, at: Site, f: Flow, args: (Flow * Taint * FSharpType) list) : Flow =
        match f, args with
        | _, [] -> f
        | Fn(lambda, env, _), (a, taint, _) :: rest when inlineBudget > 0 ->
            match strip lambda with
            | Lambda(p, body) ->
                // A local closure applied here runs here: beta-reduce, in the caller's frames. The parameter stands
                // for the argument, taint included.
                inlineBudget <- inlineBudget - 1

                let a =
                    match a with
                    | Refs [] when attempt true (fun () -> mayHold p.FullType) ->
                        Refs [ Unknown("the value " + attempt "" (fun () -> p.DisplayName)) ]
                    | a -> a

                let result = w.Walk({ ctx with Env = env.SetItem(p, LFlow(a, taint)) }, body)
                w.Apply(ctx, at, result, rest)
            | _ -> w.ApplyOpaque(ctx, at, f, args)
        | _ -> w.ApplyOpaque(ctx, at, f, args)

    /// A function value the walk cannot see into: it may keep or use its arguments.
    member w.ApplyOpaque(ctx: Ctx, at: Site, f: Flow, args: (Flow * Taint * FSharpType) list) : Flow =
        callsOpaque ()
        w.Escape(ctx, at, f)

        for a, _, t in args do
            w.Expose t
            w.Escape(ctx, at, a)

        Refs []

    member w.Call
        (
            ctx: Ctx,
            e: FSharpExpr,
            obj: FSharpExpr option,
            m: FSharpMemberOrFunctionOrValue,
            typeArgs: FSharpType list,
            args: FSharpExpr list
        ) : Flow =
        let at = site e.Range
        // What a project function returns is followed when it is a holder or a view value.
        let holderResult = attempt true (fun () -> isHolder e.Type || ViewModel.isViewValue e.Type)
        // How a checked Ranvier.View release runs each argument; None for any other member, walked as before.
        let view =
            lazy (attempt None (fun () -> ViewModel.classify m [ for a in args -> a.Type ] e.Type))

        match ApiModel.roleOf model m with
        | Some role -> w.Ranvier(ctx, e, at, obj, args, role)
        | None when view.Value.IsSome -> w.View(ctx, at, obj, m, typeArgs, args, view.Value.Value, e.Type)
        | None when isFSharpCore m -> w.Core(ctx, e, at, obj, m, typeArgs, args)
        | None when obj.IsNone && args.IsEmpty && moduleValue m -> w.ValueOf(ctx, m)
        | None when obj.IsSome && (autoProperty m).IsSome -> w.AutoProperty(ctx, at, obj.Value, m, args)
        | None when inProject m && not (attempt true (fun () -> m.IsDispatchSlot)) ->
            w.ProjectCall(ctx, at, obj, m, args, false, holderResult)
        | None ->
            match obj |> Option.bind (slotImplementation m) with
            // A slot called on an exactly typed project value runs that type's own member.
            | Some(receiver, implementation) -> w.ProjectCall(ctx, at, Some receiver, implementation, args, false, holderResult)
            | None -> w.OpaqueCall(ctx, at, obj, args)

    /// A call into a checked Ranvier.View release (§5.2): each argument walked as Ranvier.View runs it. Its value is the
    /// template, part or component it builds: a ViewOf of the key resultType is over (ruling T5-1), or no node.
    member w.View
        (
            ctx: Ctx,
            at: Site,
            obj: FSharpExpr option,
            m: FSharpMemberOrFunctionOrValue,
            typeArgs: FSharpType list,
            args: FSharpExpr list,
            call: ViewCall,
            resultType: FSharpType
        ) : Flow =
        callsOpaque ()

        // The view values composed into what this call builds, with the key each is over, and the values Ranvier.View
        // hands to the composed values over a key: props to a component, an instance to a template.
        let composed = ResizeArray<SymbolKey option * NodeRef list>()
        let handed = ResizeArray<SymbolKey * NodeRef list>()
        // What the value this call builds is built from (ruling T5-6): the composed values, and the results of the thunks
        // and loop bodies it runs (a builder's Delay and For give what their lambda gives).
        let parts = ResizeArray<NodeRef>()

        // The refs of a view value of type t that goes into what this call builds. An array of view values the walk does
        // not follow is unknown, as the type rule makes any other value of a view value type.
        let partsOf (t: FSharpType) (flow: Flow) =
            let key = ViewModel.viewKey t

            let refs =
                match w.RefsOf(ctx, flow) |> List.distinct with
                | [] when key.IsSome -> [ Unknown "a view value the walk does not follow" ]
                | refs -> refs

            parts.AddRange refs
            key, refs

        // A view value composed here: its refs, which the instance and the handed values go to.
        let compose (t: FSharpType) (flow: Flow) = composed.Add(partsOf t flow)

        // An element or a builder is composed into the template; any other receiver goes to code outside the project.
        match obj with
        | Some o when ViewModel.isViewType o.Type -> compose o.Type (w.Walk(ctx, o))
        | Some o -> w.EscapeArg(ctx, at, o)
        | None -> ()

        // How many arguments Ranvier.View gives argument i's function at once, from its declared type.
        let declared = attempt [] (fun () -> [ for g in m.CurriedParameterGroups do for p in g -> p.Type ])

        let applied (i: int) (fallback: int) =
            if declared.Length = args.Length then
                defaultArg (appliedCount declared[i]) fallback
            else
                fallback

        let instanceFirst (i: int) (p: FSharpMemberOrFunctionOrValue) =
            if i = 0 then w.InstanceParam(call, p) else ruled p

        // What Ranvier.View gives argument a at curried position i that the project built: the instance first.
        let instanceGiven (a: FSharpExpr) (i: int) =
            if i = 0 then w.InstanceGiven(call, a) else None

        // A value Ranvier.View hands, by key, to the view values composed here (Props false, Instance): bound, and handed.
        let give (key: SymbolKey) (flow: Flow) =
            let refs = w.RefsOf(ctx, flow) |> List.distinct

            for r in refs do
                emit (Bind(key, r))

            handed.Add((key, refs))

        args
        |> List.iteri (fun i a ->
            match List.tryItem i call.Args with
            | Some(ViewArg.Binding readsResult) -> w.ViewBinding(ctx, at, a, call, readsResult)
            | Some ViewArg.Handler ->
                // Its instance, then its event.
                match
                    w.ViewLambda(ctx, at, a, applied i 2, (fun l -> Handler l :: ctx.Frames), Must, instanceFirst, instanceGiven a, ignore)
                with
                | Some walked -> w.Escape(walked.Inner, walked.At, walked.Result)
                | None -> ()
            | Some ViewArg.RunsOnce ->
                match w.ViewOnce(ctx, at, a, applied i 1, instanceFirst, instanceGiven a) with
                | Some walked -> w.Escape(walked.Inner, walked.At, walked.Result)
                | None -> ()
            | Some ViewArg.Setup ->
                // Its Setup context, then its props. What it returns is the instance, which Ranvier.View hands to the
                // template it is given.
                let param (i: int) (p: FSharpMemberOrFunctionOrValue) =
                    if i = 1 then w.PropsParam(call, p) else ruled p

                let props (i: int) =
                    if i = 1 then call.PropsType |> Option.map (fun t -> Bound(PropsOf t)) else None

                let given =
                    w.Gives(InstanceOf, call.Instance, w.ViewOnce(ctx, at, a, applied i 2, param, props), "an instance a setup the walk does not see returns")

                for t in Option.toList call.Instance do
                    handed.Add((InstanceOf t, given))
            | Some(ViewArg.Props false) ->
                let flow = w.Walk(ctx, a)

                match call.PropsType with
                | Some t when attempt None (fun () -> ViewModel.typeKey a.Type) = Some t ->
                    // Ranvier.View hands the props to the component's setup.
                    give (PropsOf t) flow
                | _ ->
                    w.Expose a.Type
                    w.Escape(ctx, at, flow)
            | Some(ViewArg.Props true) ->
                let given =
                    w.Gives(PropsOf, call.PropsType, w.ViewOnce(ctx, at, a, applied i 1, instanceFirst, instanceGiven a), "props a factory the walk does not see returns")

                for t in Option.toList call.PropsType do
                    handed.Add((PropsOf t, given))
            | Some ViewArg.AtBuild -> partsOf resultType (w.Slot(ctx, at, false, Slot.Loop, a)) |> ignore
            | Some ViewArg.Now -> partsOf resultType (w.Slot(ctx, at, false, Slot.RunsNow, a)) |> ignore
            | Some ViewArg.Instance ->
                let flow = w.Walk(ctx, a)

                match attempt None (fun () -> ViewModel.typeKey a.Type) |> Option.orElse call.Instance with
                | Some t -> give (InstanceOf t) flow
                | None ->
                    w.Expose a.Type
                    w.Escape(ctx, at, flow)
            | Some ViewArg.Composed ->
                // A ParamArray's array composes each element (ruling T5-1b).
                match strip a with
                | NewArray(_, elements) ->
                    for x in elements do
                        compose x.Type (w.Walk(ctx, x))
                | _ -> compose a.Type (w.Walk(ctx, a))
            | Some ViewArg.Unmodelled
            | None -> w.EscapeArg(ctx, at, a))

        // A value handed by key goes to the view values composed over that key; with none, to code the walk cannot see.
        for key, values in handed do
            let receivers =
                [ for k, refs in composed do
                      if k = Some key then
                          yield! refs ]

            if receivers.IsEmpty then
                w.EscapeRefs(ctx, at, values)
            else
                for view in receivers do
                    for value in values do
                        w.HandTo(ctx, at, view, value)

        // The instance this call's templates and parts get (the call's instance type, and the one each composed view value
        // is over) goes to every view value composed here: when one may be unseen code's, every instance of the type
        // escapes.
        for key, refs in composed do
            let own =
                match key with
                | Some(InstanceOf _ as k) -> [ k ]
                | _ -> []

            let instances = [ for t in Option.toList call.Instance -> InstanceOf t ] @ own |> List.distinct

            for view in refs do
                for k in instances do
                    w.HandTo(ctx, at, view, Bound k)

        // A component whose instance Ranvier.View builds itself, from a class or from static members: the templates over
        // its type get an instance the walk does not see. A type the call does not name is left without, so unknown.
        if componentBuilders.Contains(coreKey m) then
            let types = Option.toList call.Instance @ List.choose (fun t -> attempt None (fun () -> ViewModel.typeKey t)) typeArgs

            for t in List.distinct types do
                emit (Bind(InstanceOf t, Unknown "a component whose instance Ranvier.View builds"))

        // A view value is project-built only when everything it is built from is (ruling T5-6): when a part may be unseen
        // code's, so may the whole.
        match ViewModel.viewKey resultType with
        | Some k -> Refs(ViewOf k :: List.ofSeq parts |> List.distinct)
        | None -> Refs []

    /// a names a parameter of the declaration being walked: its flow is the parameter's, which stands for exactly what the
    /// declaration's callers give. Any other expression's flow may have lost a closure (a branch that chose a lambda).
    member _.IsParamName(ctx: Ctx, a: FSharpExpr) : bool =
        match strip a with
        | Value v when declParams.Contains v ->
            match ctx.Env.TryGetValue v with
            | true, LFlow(Refs(_ :: _ as rs), _) -> rs |> List.forall (fun r -> r.IsParam)
            | _ -> false
        | _ -> false

    /// value goes to the view value view: a Hands event, unless view is a ViewOf, which the project built.
    member _.HandTo(ctx: Ctx, at: Site, view: NodeRef, value: NodeRef) : unit =
        match view with
        | ViewOf _ -> ()
        | _ -> emit (Hands(view, value, at, ctx.Frames))

    /// A binding (§5.2): the lambda is a Binding node at its site, Many through its Lambda frame, whose body Ranvier.View
    /// runs tracked on each run, with the instance. readsResult: Ranvier.View reads the Value of what it returns (Dsl.from);
    /// otherwise it keeps what it returns.
    member w.ViewBinding(ctx: Ctx, at: Site, a: FSharpExpr, call: ViewCall, readsResult: bool) : unit =
        let start (l: Site) =
            emit (Create(l, NodeKind.Binding, false, May, Lambda l :: ctx.Frames))

        let frames (l: Site) = Tracked(l, true) :: Lambda l :: ctx.Frames

        let gives (i: int) =
            if i = 0 then w.InstanceGiven(call, a) else None

        match w.ViewLambda(ctx, at, a, 1, frames, Must, (fun _ p -> w.InstanceParam(call, p)), gives, start) with
        | Some walked ->
            if readsResult then
                w.Reads(walked.Inner, walked.At, walked.Inner.Frames, w.RefsOf(walked.Inner, walked.Result) |> List.distinct)
            else
                w.Escape(walked.Inner, walked.At, walked.Result)
        | None -> ()

    /// A function Ranvier.View runs once, untracked, at a time the walk does not know: a placed hook, Dsl.view, a setup, a
    /// props factory. As ViewLambda.
    member w.ViewOnce
        (
            ctx: Ctx,
            at: Site,
            a: FSharpExpr,
            count: int,
            param: int -> FSharpMemberOrFunctionOrValue -> Flow,
            gives: int -> NodeRef option
        ) : Walked option =
        w.ViewLambda(ctx, at, a, count, (fun l -> Untracked :: Lambda l :: ctx.Frames), May, param, gives, ignore)

    /// The instance Ranvier.View gives a function argument as its first parameter: the instances of the call's instance
    /// type, unless the argument's first parameter is of another type (a thunk's unit). None when the call names none.
    member _.InstanceGiven(call: ViewCall, a: FSharpExpr) : NodeRef option =
        let first =
            attempt None (fun () ->
                let t = stripAbbrev a.Type
                if t.IsFunctionType then ViewModel.typeKey t.GenericArguments[0] else None)

        match call.Instance, first with
        | Some t, Some k when k <> t -> None
        | Some t, _ -> Some(Bound(InstanceOf t))
        | None, _ -> None

    /// What a setup or a props factory returns becomes the values of key of the type named (InstanceOf T, PropsOf P),
    /// which Ranvier.View hands to the template or component it is given: Binds, no escape, and the refs bound, which
    /// the caller hands on. A result with no ref, of a type that may hold a node, gives an unknown value (ruling T5-4).
    /// When the walk does not see the result (no lambda, or fewer parameters than Ranvier.View gives), the key gets an
    /// unknown value and the result escapes; with no type named, the result escapes.
    member w.Gives(key: string -> SymbolKey, named: string option, walked: Walked option, why: string) : NodeRef list =
        match walked, named with
        | Some walked, Some t when walked.Complete ->
            match w.RefsOf(walked.Inner, walked.Result) |> List.distinct with
            | [] when attempt true (fun () -> mayHold walked.ResultType) ->
                emit (Bind(key t, Unknown why))
                []
            | refs ->
                for r in refs do
                    emit (Bind(key t, r))

                refs
        | Some walked, _ ->
            w.Escape(walked.Inner, walked.At, walked.Result)

            for t in Option.toList named do
                emit (Bind(key t, Unknown why))

            []
        | None, _ ->
            for t in Option.toList named do
                emit (Bind(key t, Unknown why))

            []

    /// A function argument Ranvier.View runs: the lambda's first count curried parameters bound by param (from their
    /// position), and its innermost body walked in frames (from the lambda's site) with certainty; start runs before the
    /// body. gives is what Ranvier.View passes at a position that the project built (an instance, props): what a
    /// position the walk does not bind receives escapes. None when the argument is not a lambda: it goes to code outside
    /// the project, and so does what Ranvier.View gives it, unless the argument is a parameter passed on, whose lambdas
    /// the instance is lent to (Lends).
    member w.ViewLambda
        (
            ctx: Ctx,
            at: Site,
            a: FSharpExpr,
            count: int,
            frames: Site -> Frame list,
            certainty: Certainty,
            param: int -> FSharpMemberOrFunctionOrValue -> Flow,
            gives: int -> NodeRef option,
            start: Site -> unit
        ) : Walked option =
        // Ranvier.View gives these positions' values to a function the walk does not see.
        let unseen (first: int) =
            for i in first .. count - 1 do
                match gives i with
                | Some v -> w.EscapeRefs(ctx, at, [ v ])
                | None -> ()

        match w.Walk(ctx, a) with
        | Fn(lambda, env, _) when (lambdaParts lambda).IsSome ->
            let l = site lambda.Range

            // The parameters come from outside this run: their taint is opaque, and fixed while the run repeats.
            let given: Taint =
                { Reads = []
                  Opaque = true
                  Fresh = false
                  Run = None }

            let rec peel (i: int) (env: Env) (x: FSharpExpr) =
                match lambdaParts x with
                | Some(p, body) when i < count -> peel (i + 1) (env.SetItem(p, LFlow(param i p, given))) body
                | _ -> i, env, x

            let peeled, env, body = peel 0 env lambda
            start l
            // The rest go to the function the lambda returns.
            unseen peeled

            let inner =
                { Frames = frames l
                  Certainty = certainty
                  Block = site body.Range
                  Env = env }

            Some
                { At = l
                  Result = w.Walk(inner, body)
                  ResultType = body.Type
                  Inner = inner
                  Complete = (peeled = count) }
        | other ->
            callsOpaque ()
            w.Expose a.Type
            w.Escape(ctx, at, other)

            match other, gives 0 with
            | Refs fns, Some instance when w.IsParamName(ctx, a) ->
                for fn in fns do
                    emit (Lends(fn, instance, at, ctx.Frames))

                unseen 1
            | _ -> unseen 0

            None

    /// A parameter that takes the call's instance: the instances of its type, when it is of the call's instance type;
    /// unknown when the view model cannot name that type (ruling T1-f).
    member _.InstanceParam(call: ViewCall, p: FSharpMemberOrFunctionOrValue) : Flow =
        match call.Instance with
        | Some t when attempt None (fun () -> ViewModel.typeKey p.FullType) = Some t -> Refs [ Bound(InstanceOf t) ]
        | Some _ -> ruled p
        | None -> Refs [ Unknown "an instance whose type the view model cannot name" ]

    /// A setup's props parameter: the props given to components over its type.
    member _.PropsParam(call: ViewCall, p: FSharpMemberOrFunctionOrValue) : Flow =
        match call.PropsType with
        | Some t when attempt None (fun () -> ViewModel.typeKey p.FullType) = Some t -> Refs [ Bound(PropsOf t) ]
        | _ -> ruled p

    /// A call to the getter or setter of an instance auto-property whose backing field can hold a node or a holder: a
    /// read of the backing field, or a store into it.
    member w.AutoProperty(ctx: Ctx, at: Site, receiver: FSharpExpr, m: FSharpMemberOrFunctionOrValue, args: FSharpExpr list) : Flow =
        let owner, field = (autoProperty m).Value
        let key = attempt "" (fun () -> owner.FullName)

        if attempt false (fun () -> m.IsPropertyGetterMethod) then
            for a in args do
                w.Walk(ctx, a) |> ignore

            if attempt true (fun () -> field.IsMutable) then
                callsOpaque ()

            w.ReadField(ctx, receiver, key, field.Name, propertySettable m)
        else
            callsOpaque ()
            let into = w.RefsOf(ctx, w.Walk(ctx, receiver)) |> List.distinct

            match List.rev args with
            | value :: rest ->
                for a in List.rev rest do
                    w.Escape(ctx, at, w.Walk(ctx, a))

                w.StoreInto(ctx, at, into, key, field.Name, value)
            | [] -> ()

            Refs []

    /// Code outside the project and FSharp.Core: node arguments escape, lambda arguments become Lambda frames.
    member w.OpaqueCall(ctx: Ctx, at: Site, obj: FSharpExpr option, args: FSharpExpr list) : Flow =
        callsOpaque ()
        w.EscapeArgs(ctx, at, Option.toList obj @ args)

    /// A Ranvier call the walk does not model: a member the model does not list, a timer-gated source, a node builder's
    /// member outside its CE, or a CE shape the model does not classify. It may read a node, tracked, in the computation
    /// it runs in, which then reads something unknown: Join resolves where the frames run, and gives an untracked one no
    /// computation. Otherwise it is an opaque call.
    member w.Unmodelled(ctx: Ctx, at: Site, obj: FSharpExpr option, args: FSharpExpr list) : Flow =
        emit (Read(Unknown "a Ranvier member the model does not list", at, May, ctx.Frames))
        w.OpaqueCall(ctx, at, obj, args)

    member w.Core
        (
            ctx: Ctx,
            e: FSharpExpr,
            at: Site,
            obj: FSharpExpr option,
            m: FSharpMemberOrFunctionOrValue,
            typeArgs: FSharpType list,
            args: FSharpExpr list
        ) : Flow =
        let key = coreKey m

        match key, args with
        | k, [ x; f ] when k = core + "op_PipeRight" ->
            let fx = w.Argument(ctx, x)
            w.Apply(ctx, at, w.Walk(ctx, f), [ fx ])
        | k, [ f; x ] when k = core + "op_PipeLeft" ->
            let ff = w.Walk(ctx, f)
            w.Apply(ctx, at, ff, [ w.Argument(ctx, x) ])
        | k, _ when k = core + "Ignore" ->
            for a in args do
                w.Walk(ctx, a) |> ignore

            Refs []
        | k, [ x ] when passThrough.Contains k -> w.Walk(ctx, x)
        | k, [ x ] when k = core + "Fst" || k = core + "Snd" ->
            match w.Walk(ctx, x) with
            | Tup [ a; b ] -> if k = core + "Fst" then a else b
            | f -> Refs(w.RefsOf(ctx, f))
        | k, [ a; b ] when k = core + "op_BooleanAnd" || k = core + "op_BooleanOr" ->
            w.Walk(ctx, a) |> ignore
            w.Walk({ ctx with Certainty = May }, b) |> ignore
            Refs []
        // A recursive value's lazy, forced: the value, made when its binding forced it (RecursiveValue).
        | k, _ when
            k = lazyForce
            && (match Option.map strip obj with
                | Some(Value lz) -> recursiveLazies.Contains lz
                | _ -> false)
            ->
            w.Walk(ctx, obj.Value)
        | _ ->
            // An FSharp.Core call runs what it is given: equality, hashing, comparison and ToString dispatch to a
            // value, and a function value is applied. It is plain only when every type is plain data (a type parameter
            // is not) and every function given is a lambda the walk has seen. When the types cannot be read, the call
            // is opaque.
            let plain =
                attempt false (fun () ->
                    e.Type :: [ for a in Option.toList obj @ args -> a.Type ] @ typeArgs
                    |> List.forall (fun t -> not (mentionsOr true mayRunCodeOrHoldState true t)))

            if not plain then
                callsOpaque ()

            // Structural equality, hashing and comparison keep nothing: a holder given to them does not escape, when
            // its own Equals, GetHashCode and CompareTo, and those of its fields, are generated or Object's (a node's
            // are by reference).
            let kept (a: FSharpExpr) =
                not (structural key && attempt false (fun () -> isHolder a.Type && plainEquality a.Type))

            for a in Option.toList obj @ args do
                match w.Walk(ctx, a) with
                | _ when not (kept a) -> ()
                | Fn _ as f ->
                    w.Expose a.Type
                    w.Escape(ctx, at, f)
                | f ->
                    // A function value the walk has not seen into, such as a parameter or a call's result.
                    if attempt true (fun () -> (stripAbbrev a.Type).IsFunctionType) then
                        callsOpaque ()

                    w.Expose a.Type
                    w.Escape(ctx, at, f)

            Refs []

    member w.EscapeArgs(ctx: Ctx, at: Site, args: FSharpExpr list) : Flow =
        for a in args do
            w.EscapeArg(ctx, at, a)

        Refs []

    /// An argument given to code the graph cannot see: its nodes escape, and so do the templates and components its
    /// type names.
    member w.EscapeArg(ctx: Ctx, at: Site, a: FSharpExpr) : unit =
        w.Expose a.Type
        w.Escape(ctx, at, w.Walk(ctx, a))

    /// Outside code may reach a value of type t (§5.2): it may mount a template over T in it with an instance of its own,
    /// and render a component over P in it with props of its own. A component hides its instance.
    member w.Expose(t: FSharpType) : unit = w.ExposeKeys(ViewModel.templateKeys t)

    member _.ExposeKeys(keys: SymbolKey list) : unit =
        for k in keys do
            match k with
            | InstanceOf _ -> emit (Bind(k, Unknown "a template given to code the graph cannot see"))
            | _ -> emit (Bind(k, Unknown "a component given to code the graph cannot see"))

    /// A record or anonymous-record construction of holder type t, whose fields are (name, type) in argument order:
    /// for each field that can hold a node or a holder, a Store of its argument into the new holder. Any other argument
    /// escapes, as before. Its value is a holder of t. When fields and arguments cannot be paired, nothing is followed.
    member w.Construct(ctx: Ctx, at: Site, t: FSharpType, fields: (string * FSharpType) list, args: FSharpExpr list) : Flow =
        if fields.Length <> args.Length then
            w.EscapeArgs(ctx, at, args)
        else
            let key = typeKey t

            for (name, fieldType), a in List.zip fields args do
                if attempt true (fun () -> mayHold fieldType) then
                    w.StoreInto(ctx, at, [ Holder key ], key, name, a)
                else
                    w.EscapeArg(ctx, at, a)

            Refs [ Holder key ]

    /// x.field with x of holder type key: a FieldRead from each ref of x's flow, or from an Unknown when it has none.
    member w.ReadField(ctx: Ctx, x: FSharpExpr, key: string, field: string, settable: bool) : Flow =
        match w.RefsOf(ctx, w.Walk(ctx, x)) |> List.distinct with
        | [] -> Refs [ FieldRead(Unknown(describe x), key, field, settable) ]
        | refs -> Refs [ for r in refs -> FieldRead(r, key, field, settable) ]

    /// A store of value into field of holder type key, through each ref of into: a Store of each ref of the value's
    /// flow, which does not escape. A constant or default value (null) stores no node.
    member w.StoreInto(ctx: Ctx, at: Site, into: NodeRef list, key: string, field: string, value: FSharpExpr) : unit =
        let flow = w.Walk(ctx, value)

        let rec constant (x: FSharpExpr) =
            match x with
            | DebugPoint(_, y)
            | Coerce(_, y) -> constant y
            | Const _
            | DefaultValue _ -> true
            | _ -> false

        let stored = if constant value then [] else w.RefsOf(ctx, flow) |> List.distinct

        let into =
            if into.IsEmpty then
                [ Unknown "a holder the walk does not resolve" ]
            else
                into

        for i in into do
            for r in stored do
                emit (Store(i, key, field, r, at))

    /// A call to a project function: a Call event that Join follows. A node passed to a parameter whose declared type
    /// does not mention Ranvier (generic, obj, SRTP) also escapes: such a callee may be skipped or opaque to the walk. A
    /// holder passed to a holder-typed parameter does not, nor does the receiver of a holder's member, which is the
    /// callee's parameter 0 (its `this`), typed as the declaring entity. Its value, when the call's type is a holder
    /// (holderResult), is what the callee returns.
    member w.ProjectCall
        (
            ctx: Ctx,
            at: Site,
            obj: FSharpExpr option,
            m: FSharpMemberOrFunctionOrValue,
            args: FSharpExpr list,
            stores: bool,
            holderResult: bool
        ) : Flow =
        callsOpaque ()
        let key = keyOf file m
        let all = Option.toList obj @ args

        // A view value passed to a parameter typed as one flows into the callee, as a holder does.
        let typedAs (t: FSharpType) =
            mentionsOr false (isRanvierObjectOr false) false t
            || attempt false (fun () -> isHolder t)
            || ViewModel.mentionsViewValue t

        let declared =
            let ps =
                attempt [] (fun () -> [ for g in m.CurriedParameterGroups do for p in g -> typedAs p.Type ])

            let ps = if ps.Length = args.Length then ps else List.replicate args.Length false

            match obj with
            | Some _ -> attempt false (fun () -> m.DeclaringEntity |> Option.exists isHolderEntity) :: ps
            | None -> ps

        // A template or component passed where the callee's declared type does not name it (a type parameter, obj):
        // the callee's own walk cannot tell it reaches code the graph cannot see. The receiver counts as such an argument.
        let declaredKeys =
            let ps =
                attempt [] (fun () -> [ for g in m.CurriedParameterGroups do for p in g -> ViewModel.templateKeys p.Type ])

            let ps = if ps.Length = args.Length then List.map Some ps else List.replicate args.Length None

            match obj with
            | Some _ -> None :: ps
            | None -> ps

        for a, keys in List.zip all declaredKeys do
            let named = defaultArg keys []

            w.ExposeKeys(ViewModel.templateKeys a.Type |> List.filter (fun k -> not (List.contains k named)))

        let argRefs =
            List.zip all declared
            |> List.mapi (fun i (a, declaredTyped) ->
                match w.Walk(ctx, a) with
                | Fn(lambda, _, _) as f ->
                    emit (LambdaArg(site lambda.Range, key, i, ctx.Frames))
                    w.RefsOf(ctx, f) |> ignore
                    None
                | f ->
                    let refs = w.RefsOf(ctx, f) |> List.distinct
                    // A function value passed on (a Param of the caller): the callee may run it anywhere. When the
                    // declared type cannot be read, the node escapes.
                    let isFunction = attempt true (fun () -> (stripAbbrev a.Type).IsFunctionType)
                    let typed = declaredTyped && not isFunction

                    match refs with
                    | _ when isFunction && not (w.IsParamName(ctx, a)) ->
                        // A function value that is neither a lambda here nor a parameter passed on (a call's result, a
                        // closure a branch chose): the callee's parameter may hold a function the graph cannot see. Its
                        // refs and unknown, through a name bound here.
                        w.EscapeRefs(ctx, at, refs)
                        let k = Local(site a.Range)

                        for r in refs do
                            emit (Bind(k, r))

                        emit (Bind(k, Unknown "a function value the walk does not follow"))
                        Some(Bound k)
                    | [] -> None
                    | [ r ] when not (isChosen ctx refs) ->
                        if stores || not typed then
                            w.EscapeRefs(ctx, at, refs)

                        Some r
                    | _ when typed && not stores && attempt false (fun () -> ViewModel.isViewValue a.Type) ->
                        // A view value built from several parts (ruling T5-6) is no choice between nodes: the callee
                        // gets all of them, through a name bound here to each.
                        let k = Local(site a.Range)

                        for r in refs do
                            emit (Bind(k, r))

                        Some(Bound k)
                    | _ ->
                        // Which node the callee gets was decided in this run, by data the Call cannot carry.
                        w.EscapeRefs(ctx, at, refs)
                        Some(Unknown "an argument that may be one of several nodes"))

        emit (Call(key, argRefs, at, ctx.Certainty, ctx.Frames))
        if holderResult then Refs [ Bound(Returns key) ] else Refs []

    member w.Ranvier(ctx: Ctx, e: FSharpExpr, at: Site, obj: FSharpExpr option, args: FSharpExpr list, role: Role) : Flow =
        let receiver () =
            match obj with
            | Some o -> w.RefsOf(ctx, w.Walk(ctx, o)) |> List.distinct
            | None -> []

        let others (skip: int option) =
            args
            |> List.iteri (fun i a ->
                if Some i <> skip then
                    w.Escape(ctx, at, w.Walk(ctx, a)))

        // The nodes the argument at index i may be.
        let refsAt (i: int) =
            match List.tryItem i args with
            | Some a -> w.RefsOf(ctx, w.Walk(ctx, a)) |> List.distinct
            | None -> []

        // A write of target whose value is the last of values.
        let writeLast (target: NodeRef list) (values: FSharpExpr list) =
            match List.tryLast values with
            | Some value -> w.WriteTo(ctx, at, target, value, None)
            | None -> w.Writes(ctx, at, target, Computed([], true))

        // An optional argument left out: None, no lambda.
        let omitted (a: FSharpExpr) =
            match strip a with
            | NewUnionCase(t, _, []) -> isOption t
            | _ -> false

        match role with
        | Creates(kind, slots, custom) ->
            emit (Create(at, kind, custom, ctx.Certainty, ctx.Frames))

            if isTable e.Type then
                emit (Table at)

            callsOpaque ()
            w.EscapeRefs(ctx, at, receiver ())

            args
            |> List.iteri (fun i a ->
                match slots |> List.tryFind (fun (j, _) -> j = i) with
                // The computation's value is kept in the node.
                | Some(_, slot) when not (omitted a) -> w.Escape(ctx, at, w.Slot(ctx, at, true, slot, a))
                | _ -> w.Escape(ctx, at, w.Walk(ctx, a)))

            if fullNameOf e.Type = Some "Microsoft.FSharp.Core.Unit" then
                Refs []
            else
                Refs [ Node at ]
        | ReadsTracked
        | ReadsUntracked ->
            let target = receiver ()
            others None
            let frames = if role = ReadsUntracked then Untracked :: ctx.Frames else ctx.Frames
            w.Reads(ctx, at, frames, target)
            Refs []
        | ReadsArg(index, tracked) ->
            w.EscapeRefs(ctx, at, receiver ())
            let target = refsAt index
            others (Some index)
            w.Reads(ctx, at, (if tracked then ctx.Frames else Untracked :: ctx.Frames), target)
            Refs []
        | WritesValue ->
            writeLast (receiver ()) args
            Refs []
        | Posts index ->
            // A write of the target, the receiver or the argument at index, whose value is the other argument.
            match index with
            | None -> writeLast (receiver ()) args
            | Some i ->
                w.EscapeRefs(ctx, at, receiver ())
                let target = refsAt i
                writeLast target [ for j, a in List.indexed args do if j <> i then yield a ]

            emit (Posted at)
            Refs []
        | Bridges certainty ->
            emit (Create(at, NodeKind.Binding, false, ctx.Certainty, ctx.Frames))
            callsOpaque ()
            w.EscapeRefs(ctx, at, receiver ())
            let source = refsAt 0
            let target = refsAt 1

            for a in List.skip (min 2 args.Length) args do
                w.Escape(ctx, at, w.Walk(ctx, a))

            // Each run of the bridge reads the source, then posts the source's value: the same reference, so only a
            // float may not settle. A source the walk cannot resolve may be anything.
            let run =
                { ctx with
                    Frames = Tracked(at, true) :: ctx.Frames
                    Certainty = Must
                    Block = at }

            w.Reads(run, at, run.Frames, source)

            let unsettled =
                match List.tryItem 1 args |> Option.bind (fun a -> postedType a.Type) with
                | Some t -> isFloat t
                | None -> true

            w.Writes({ run with Certainty = certainty }, at, target, Computed(source, unsettled || source.IsEmpty))
            emit (Posted at)
            Refs []
        | WrapsReceiver ->
            others None

            match obj with
            | Some o -> w.Walk(ctx, o)
            | None -> Refs []
        | ResolvesPort index ->
            // The target's port is the target only when the target is a Signal or a SignalPort: a project class may
            // implement ISignalTarget with a ResolvePort of its own.
            match (match index with
                   | None -> obj
                   | Some i -> List.tryItem i args)
                with
            | Some target when isSignalOrPort target ->
                others index
                w.Walk(ctx, target)
            | _ -> w.Unmodelled(ctx, at, obj, args)
        | Updates ->
            // Signal.update s f in 0.2.6, Signal.update f s in 0.2.7: the target is the argument typed Signal, which
            // f, a function, never is.
            let isSignal (x: FSharpExpr) =
                attempt false (fun () -> fullNameOf x.Type = Some "Ranvier.Signal`1")

            let targetAndFunction =
                match args with
                | [ s; f ] when isSignal s -> Some(s, f)
                | [ f; s ] when isSignal s -> Some(s, f)
                | _ -> None

            match targetAndFunction with
            | Some(s, f) ->
                let target = w.RefsOf(ctx, w.Walk(ctx, s)) |> List.distinct
                w.Reads(ctx, at, Untracked :: ctx.Frames, target)

                match w.Walk(ctx, f) with
                | Fn(lambda, env, _) when (lambdaParts lambda).IsSome ->
                    // f runs now, in the caller's frames, on the target's current value: WriteTo counts the target
                    // among the value's reads.
                    let p, body = (lambdaParts lambda).Value
                    // The type rule, as BindLocal applies it: in a signal that holds a node, p is an unknown node.
                    let current =
                        if attempt true (fun () -> mayHold p.FullType) then
                            Refs [ Unknown("the value " + attempt "" (fun () -> p.DisplayName)) ]
                        else
                            Refs []

                    let env = env.SetItem(p, LFlow(current, untainted ctx))
                    w.WriteTo({ ctx with Env = env }, at, target, body, Some p)
                | other ->
                    callsOpaque ()
                    w.Escape(ctx, at, other)
                    w.Writes(ctx, at, target, Computed([], true))
            | _ -> w.OpaqueCall(ctx, at, obj, args) |> ignore

            Refs []
        | Scope(index, slot) ->
            w.EscapeRefs(ctx, at, receiver ())
            others (Some index)

            match List.tryItem index args with
            | Some a ->
                let result = w.Slot(ctx, at, false, slot, a)

                if slot = Slot.Deferred then
                    w.Escape(ctx, at, result)
                    Refs []
                else
                    result
            | None -> Refs []
        | PassesThrough index ->
            w.EscapeRefs(ctx, at, receiver ())
            others (Some index)

            match List.tryItem index args with
            | Some a -> w.Walk(ctx, a)
            | None -> Refs []
        | Runs slots ->
            w.EscapeRefs(ctx, at, receiver ())
            w.RunSlots(ctx, ctx, at, slots, args)
        | BindsToken(index, _) ->
            w.EscapeRefs(ctx, at, receiver ())
            others (Some index)

            match List.tryItem index args with
            // The token's value (the Owner root made) is a new object on each run, and not a node.
            | Some a -> w.Slot(ctx, at, false, Slot.RunsNow, a, (Refs [], { untainted ctx with Fresh = true }))
            | None -> Refs []
        | NoNodeEffect ->
            for a in Option.toList obj @ args do
                w.Walk(ctx, a) |> ignore

            Refs []
        | RunsCe(ce, bound) -> w.RunCe(ctx, e, at, obj, args, ce, bound)
        | InCe inner ->
            match w.CeOf(ctx, obj) with
            | Some scope -> w.CeMember(ctx, at, scope, args, inner)
            // Called by hand, outside a CE whose Run the walk recognised.
            | None -> w.Unmodelled(ctx, at, obj, args)
        | Wraps(index, comparer) ->
            let ces =
                [ for KeyValue(_, named) in ctx.Env do
                      match named with
                      | LCe scope when scope.Node.IsSome -> yield scope
                      | _ -> () ]

            // Outside a node CE, a key comparer would be lost on the way to the CE that binds it.
            if comparer && ces.IsEmpty then
                w.OpaqueCall(ctx, at, obj, args)
            else
                if comparer then
                    // The CE that binds the wrapper is among those it is written in.
                    for scope in ces do
                        scope.State.Custom <- true

                others (Some index)

                match List.tryItem index args with
                | Some a -> w.Walk(ctx, a)
                | None -> Refs []
        | BindsSource
        | Merges
        | ReturnsMemo
        | Configures
        | SetsComparer
        | RunsInNode _
        | TimerGated
        | Opaque -> w.Unmodelled(ctx, at, obj, args)

    /// Runs each lambda argument in its slot, from slotCtx, and escapes each other argument. Its value is the lambdas'.
    member w.RunSlots(ctx: Ctx, slotCtx: Ctx, at: Site, slots: (int * Slot) list, args: FSharpExpr list) : Flow =
        let results =
            args
            |> List.mapi (fun i a ->
                match slots |> List.tryFind (fun (j, _) -> j = i) with
                | Some(_, slot) -> Some(w.Slot(slotCtx, at, false, slot, a))
                | None ->
                    w.Escape(ctx, at, w.Walk(ctx, a))
                    None)

        w.Union(ctx, List.choose id results)

    /// The node CE whose builder variable obj is.
    member _.CeOf(ctx: Ctx, obj: FSharpExpr option) : CeScope option =
        match Option.map strip obj with
        | Some(Value v) ->
            match ctx.Env.TryGetValue v with
            | true, LCe scope -> Some scope
            | _ -> None
        | _ -> None

    /// A node builder's Run (spec §6.3.1). The CE is Run(Delay(fun () -> body)) on one builder variable. Another
    /// shape, a delayed type that carries a timer or that the model does not classify, or a body that calls a member of
    /// the builder the model does not list or makes a timer-gated node, is Opaque.
    member w.RunCe
        (ctx: Ctx, e: FSharpExpr, at: Site, obj: FSharpExpr option, args: FSharpExpr list, ce: Ce, bound: bool)
        : Flow =
        let onBuilder (b: FSharpMemberOrFunctionOrValue) (x: FSharpExpr) =
            match strip x with
            | Value v -> v.Equals b
            | _ -> false

        let shape =
            match Option.map strip obj, args with
            | Some(Value b), [ Call(Some d, delay, _, _, [ lambda ]) ] when
                onBuilder b d && ApiModel.roleOf model delay = Some(InCe(PassesThrough 0))
                ->
                lambdaParts lambda |> Option.map (fun (_, body) -> b, lambda, body)
            | _ -> None

        // However the header was built, a timing operation's state is in the delayed type Run takes.
        let timed (lambda: FSharpExpr) =
            let isTimedHeader (t: FSharpEntity) =
                attempt true (fun () -> t.TryFullName = Some ApiModel.timedHeader)

            mentionsOr true isTimedHeader false lambda.Type

        // The header, For over the custom operations, is the delayed body's top step. Where it runs is the Run
        // overload's (ApiModel.headerRuns). AtRun: once, now, in the caller's frames, and the CE's body is the For's
        // lambda. InNode: in the node's evaluations (and a bound Run's probe), as part of the body, where Configures
        // walks it.
        let parts =
            match shape with
            | Some(b, lambda, body) when not (timed lambda || ceOpaque b body) ->
                match ApiModel.headerRuns lambda.Type, strip body with
                | Some HeaderRuns.AtRun, Call(Some o, m, _, _, [ h; rest ]) when
                    onBuilder b o && ApiModel.roleOf model m = Some(InCe Configures)
                    ->
                    lambdaParts rest |> Option.map (fun (_, inner) -> b, lambda, Some h, inner)
                | Some(HeaderRuns.InNode | HeaderRuns.Nowhere), _ -> Some(b, lambda, None, body)
                | _ -> None
            | _ -> None

        match parts with
        | Some(b, lambda, header, body) ->
            let state = CeState()
            // memoTable: Run probes the body up to its first let! (TableRunner.ResolveGraph), and each key's slot runs
            // all of it (EvalSlot).
            let table = isTable e.Type

            let scope node probe =
                { Builder = b
                  Node = node
                  Outer = ctx.Frames
                  Probe = probe
                  Resume = None
                  Table = table
                  State = state }

            let walk (s: CeScope) (frames: Frame list) (certainty: Certainty) (block: Site) =
                w.Walk(
                    { Frames = frames
                      Certainty = certainty
                      Block = block
                      Env = ctx.Env.SetItem(b, LCe s) },
                    body
                )

            // The CE's value is kept in its node. Run's value is the node, unless Run returns unit, or, when a probe
            // ends on return! m, m. posts: the targets a bridge's node posts the body's value to.
            let create (kind: NodeKind) (posts: NodeRef list option) (walks: unit -> Flow list) =
                let created = events.Count
                emit (Create(at, kind, false, ctx.Certainty, ctx.Frames))

                if table then
                    emit (Table at)

                callsOpaque ()

                for h in Option.toList header do
                    w.Escape(ctx, at, w.Walk({ ctx with Env = ctx.Env.SetItem(b, LCe(scope (Some at) false)) }, h))

                // What a bridge posts is computed from what its body reads.
                let posted = ValueScope()

                if posts.IsSome then
                    values.Push posted

                let results =
                    try
                        walks ()
                    finally
                        if posts.IsSome then
                            values.Pop() |> ignore

                for result in results do
                    w.Escape(ctx, at, result)

                mayInRun (created + 1) at

                match posts with
                | Some targets ->
                    // The node's act posts the body's value when it differs from the last one posted. A value that is not
                    // by value may be a new reference on each run.
                    let unsettled =
                        match obj |> Option.bind (fun o -> postedType o.Type) with
                        | Some t ->
                            attempt true (fun () ->
                                not (
                                    (fullNameOf t |> Option.exists byValue.Contains)
                                    || (stripAbbrev t).TypeDefinition.IsEnum
                                ))
                        | None -> true

                    let run =
                        { ctx with
                            Frames = Tracked(at, false) :: ctx.Frames
                            Certainty = May
                            Block = site body.Range }

                    w.Writes(run, at, targets, Computed(List.distinct posted.Reads, posted.Opaque || unsettled))
                    emit (Posted at)
                | None -> ()

                if state.Custom then
                    events[created] <- Create(at, kind, true, ctx.Certainty, ctx.Frames)

                if fullNameOf e.Type = Some "Microsoft.FSharp.Core.Unit" then
                    Refs []
                else
                    Refs(Node at :: List.distinct state.Tails)

            // A node and its evaluations. A bind's read is Must at the top of the body; the rest of a body that runs on
            // some evaluations only is made May by mayInRun.
            let node (kind: NodeKind) (slot: Slot) (posts: NodeRef list option) =
                let inNode every =
                    match slot with
                    | Slot.Untracked -> Untracked :: Tracked(at, false) :: ctx.Frames
                    | Slot.Tracked when every -> Tracked(at, true) :: ctx.Frames
                    | _ -> Tracked(at, false) :: ctx.Frames

                let top = if slot = Slot.TrackedMay then May else Must
                let evaluation every = walk (scope (Some at) false) (inNode every) top (site body.Range)

                let walks () =
                    if bound then
                        // Run probes the body now, in the caller's frames, up to the first reactive bind; a dynamic
                        // node runs all of it again in each evaluation. A probe cannot tell which the node is. A
                        // table's slot always runs all of it.
                        [ walk (scope (Some at) true) ctx.Frames ctx.Certainty ctx.Block; evaluation table ]
                    else
                        // A cold body may still reach a let!, through a member that leaves the phase open (Combine).
                        [ evaluation true ]

                create kind posts walks

            match ce with
            // The reader runs where it is called, or, given to code the walk cannot see, as an opaque lambda.
            | Ce.Reader -> Fn(lambda, ctx.Env.SetItem(b, LCe(scope None false)), w.NextFn())
            // Its result is the initial value, not a write.
            | Ce.Signal ->
                create NodeKind.Signal None (fun () -> [ walk (scope (Some at) false) ctx.Frames ctx.Certainty ctx.Block ])
            | Ce.Node(kind, slot) -> node kind slot None
            // An effect whose act posts to the builder's target: the builder is its target's port (ApiModel.ports).
            | Ce.Bridge ->
                let target =
                    match obj with
                    | Some o -> w.RefsOf(ctx, w.Walk(ctx, o)) |> List.distinct
                    | None -> []

                node Effect Slot.Tracked (Some target)
        // A CE shape, delayed type or body the model does not classify.
        | _ -> w.Unmodelled(ctx, at, obj, args)

    /// A node builder's member inside its CE, on the CE's builder.
    member w.CeMember(ctx: Ctx, at: Site, scope: CeScope, args: FSharpExpr list, role: Role) : Flow =
        let others (skip: int) =
            args
            |> List.iteri (fun i a ->
                if i <> skip then
                    w.Escape(ctx, at, w.Walk(ctx, a)))

        // A lambda in the CE's own frames that the node does not run now: an asyncMemo part after an await, or one
        // given to opaque code. A bind below it reads where that lambda runs (ReadTrackedOn, Builders.fs:1345-1361): in
        // the node, untracked, or in whatever computation is current.
        let detached =
            ctx.Frames
            |> List.truncate (max 0 (ctx.Frames.Length - scope.Outer.Length))
            |> List.tryPick (fun f ->
                match f with
                | Frame.Lambda l -> Some l
                | _ -> None)

        // A read by the CE's node, tracked wherever in the CE it is; below a detached lambda, maybe by another.
        let readByNode (x: FSharpExpr) (refs: NodeRef list) =
            match scope.Node, detached with
            | Some n, None -> w.Reads(ctx, site x.Range, Tracked(n, ctx.Certainty = Must) :: scope.Outer, refs)
            | Some n, Some l ->
                w.Reads({ ctx with Certainty = May }, site x.Range, Lambda l :: Tracked(n, false) :: scope.Outer, refs)
            | None, _ -> w.Reads(ctx, site x.Range, defaultArg scope.Resume ctx.Frames, refs)

        // A bind's continuation after tracking closes, and row resumes its reads where the reader was called. Its
        // parameter is the value bound, which the walk does not follow.
        let afterClose (continuation: FSharpExpr) =
            let after, inner =
                match scope.Node, detached with
                | Some n, None -> Untracked :: Tracked(n, false) :: scope.Outer, scope
                | Some n, Some l -> Untracked :: Lambda l :: Tracked(n, false) :: scope.Outer, scope
                | None, _ ->
                    let frames = defaultArg scope.Resume ctx.Frames
                    Untracked :: frames, { scope with Resume = Some frames }

            match w.Walk(ctx, continuation) with
            | Fn(lambda, env, _) when (lambdaParts lambda).IsSome ->
                let _, body = (lambdaParts lambda).Value

                w.Walk(
                    { Frames = after
                      Certainty = May
                      Block = site body.Range
                      Env = env.SetItem(scope.Builder, LCe inner) },
                    body
                )
            | other ->
                callsOpaque ()
                w.Escape(ctx, at, other)
                Refs []

        match role, args with
        | PassesThrough index, _ ->
            others index

            match List.tryItem index args with
            | Some a -> w.Walk(ctx, a)
            | None -> Refs []
        | NoNodeEffect, _ ->
            for a in args do
                w.Walk(ctx, a) |> ignore

            Refs []
        // A table's probe builds each structural step as a thunk (TableRunner): their lambdas run in the slots only.
        | Runs slots, _ when scope.Probe && scope.Table ->
            args
            |> List.iteri (fun i a ->
                if not (slots |> List.exists (fun (j, _) -> j = i)) then
                    w.Escape(ctx, at, w.Walk(ctx, a)))

            Refs []
        // The probe builds the step only, and a structural member runs its lambdas in the node's evaluations. Such a
        // member leaves the step's phase open, so a probe meets one only in a branch or a token's continuation.
        | Runs slots, _ -> w.RunSlots(ctx, (if scope.Probe then { ctx with Certainty = May } else ctx), at, slots, args)
        | BindsToken(index, closed), _ ->
            args
            |> List.iteri (fun i a ->
                if i <> index then
                    match strip a with
                    // The token's value, written on the builder value: memo.previous, memo.previousOr seed.
                    | Call(Some _, m, _, _, xs) when ApiModel.roleOf model m = Some(InCe NoNodeEffect) ->
                        for x in xs do
                            w.Escape(ctx, at, w.Walk(ctx, x))
                    | _ -> w.Escape(ctx, at, w.Walk(ctx, a)))

            match List.tryItem index args with
            // A table's probe does not run the key's continuation: TableRunner.BindKey and BindReturnKey build a thunk
            // outside an evaluation.
            | Some _ when scope.Probe && scope.Table -> Refs []
            | Some k when closed -> afterClose k
            | Some k ->
                // With an ambient graph, a probe does not run a memo token's continuation.
                let slot = if scope.Probe then Slot.MayRunNow else Slot.RunsNow
                // A table's key is data from the reader that asked for it.
                w.Slot(ctx, at, false, slot, k, (Refs [], { untainted ctx with Fresh = true; Opaque = scope.Table }))
            | None -> Refs []
        | BindsSource, [ source; continuation ] ->
            let flow = w.Walk(ctx, source)

            if scope.Probe then
                // The probe stops at the first reactive bind, whose source it builds and does not read.
                Refs []
            else
                // An and! carrier holds each of its sources, and reading it reads every one.
                let rec read (f: Flow) =
                    match f with
                    | Tup items -> List.iter read items
                    | f -> readByNode source (w.RefsOf(ctx, f) |> List.distinct)

                read flow
                afterClose continuation
        // memoTable.key in an and! carrier is no node, and reading the carrier reads nothing for it.
        | Merges, _ ->
            Tup
                [ for a in args ->
                      if fullNameOf a.Type = Some ApiModel.tableKeyToken then
                          w.Walk(ctx, a) |> ignore
                          Tup []
                      else
                          w.Walk(ctx, a) ]
        | ReturnsMemo, [ m ] ->
            let refs = w.RefsOf(ctx, w.Walk(ctx, m)) |> List.distinct

            if scope.Probe then
                scope.State.Tails <- refs @ scope.State.Tails
            else
                readByNode m refs

            Refs []
        // A header the node runs (HeaderRuns.InNode): it runs where the body does, as does the body after it.
        | Configures, [ header; body ] ->
            w.Escape(ctx, at, w.Walk(ctx, header))
            w.Slot(ctx, at, false, Slot.RunsNow, body)
        | SetsComparer, _ ->
            scope.State.Custom <- true

            for a in args do
                w.Escape(ctx, at, w.Walk(ctx, a))

            Refs []
        | RunsInNode(index, slot, comparer), _ ->
            if comparer then
                scope.State.Custom <- true

            others index

            match List.tryItem index args, scope.Node with
            // The node runs it, in its slot, outside the CE's own frames.
            | Some a, Some n -> w.Escape(ctx, at, w.Slot({ ctx with Frames = scope.Outer }, n, true, slot, a))
            | Some a, None -> w.Escape(ctx, at, w.Walk(ctx, a))
            | None, _ -> ()

            Refs []
        // A member, or a shape of its arguments, the model does not list (stream's fold).
        | _ -> w.Unmodelled(ctx, at, None, args)

    /// Runs a lambda argument of a Ranvier call in its slot's frames, and gives its result. The lambda's parameter
    /// holds given when there is one; otherwise it is a value the walk does not follow.
    member w.Slot(ctx: Ctx, at: Site, inCreate: bool, slot: Slot, a: FSharpExpr, ?given: Flow * Taint) : Flow =
        let argSite = site a.Range

        let frames, certainty, keepsBlock =
            match slot with
            | Slot.Tracked -> Tracked(at, true) :: ctx.Frames, Must, false
            | Slot.TrackedMay -> Tracked(at, false) :: ctx.Frames, May, false
            // A create call's untracked slot runs later, inside the node's own run, on some runs only.
            | Slot.Untracked when inCreate -> Untracked :: Tracked(at, false) :: ctx.Frames, May, false
            | Slot.Untracked -> Untracked :: ctx.Frames, ctx.Certainty, true
            | Slot.Batch when inCreate -> Batched :: Tracked(at, false) :: ctx.Frames, May, false
            | Slot.Batch -> Batched :: ctx.Frames, ctx.Certainty, false
            | Slot.RunsNow -> ctx.Frames, ctx.Certainty, true
            | Slot.MayRunNow -> ctx.Frames, May, false
            // As a while loop's guard and body are walked.
            | Slot.LoopGuard -> Loop :: ctx.Frames, ctx.Certainty, true
            | Slot.Loop -> Loop :: ctx.Frames, May, false
            | Slot.Deferred -> Untracked :: Lambda argSite :: ctx.Frames, May, false

        match w.Walk(ctx, a) with
        | Fn(lambda, env, _) ->
            let body, env =
                match strip lambda, given with
                | Lambda(p, b), Some(flow, taint) -> b, env.SetItem(p, LFlow(flow, taint))
                | Lambda(_, b), None -> b, env
                | b, _ -> b, env

            let inner =
                { Frames = frames
                  Certainty = certainty
                  Block = (if keepsBlock then ctx.Block else site body.Range)
                  Env = env }

            w.Walk(inner, body)
        | other ->
            // A computation that is not a lambda here: what it reads is unknown.
            callsOpaque ()

            if frames |> List.exists (fun f -> f.IsTracked) then
                emit (Read(Unknown "a computation given as a function value", argSite, May, frames))

            w.Escape(ctx, argSite, other)
            Refs []

    member w.Reads(ctx: Ctx, at: Site, frames: Frame list, targets: NodeRef list) : unit =
        let read r certainty =
            emit (Read(r, at, certainty, frames))

            for v in values do
                v.Reads <- r :: v.Reads

        match targets with
        | [] -> read (Unknown "an unresolved node") May
        | [ r ] -> read r ctx.Certainty
        | rs ->
            for r in rs do
                read r May

    member w.Writes(ctx: Ctx, at: Site, targets: NodeRef list, value: WrittenValue) : unit =
        // A write inside a write's value: that value is not a plain computation.
        callsOpaque ()
        let write r certainty = emit (Write(r, at, certainty, value, ctx.Block, ctx.Frames))

        match targets with
        | [] -> write (Unknown "an unresolved node") May
        | [ r ] -> write r ctx.Certainty
        | rs ->
            for r in rs do
                write r May

    /// Walks the written value, then emits the write. own is Signal.update's argument, the target's current value.
    member w.WriteTo
        (ctx: Ctx, at: Site, targets: NodeRef list, valueExpr: FSharpExpr, own: FSharpMemberOrFunctionOrValue option)
        : unit =
        let scope = ValueScope()
        values.Push scope

        let result =
            try
                w.Walk(ctx, valueExpr)
            finally
                values.Pop() |> ignore

        // A node written as a value is kept in the target.
        w.Escape(ctx, at, result)

        // Signal.update's argument is the target's current value.
        let reads = List.rev scope.Reads @ (if own.IsSome then targets else []) |> List.distinct

        // A value that may be a new reference on each run, or a float (NaN over NaN wakes the readers), may never
        // settle whatever it reads.
        let unsettled =
            attempt true (fun () ->
                match fullNameOf valueExpr.Type with
                | Some name when byValue.Contains name -> false
                | _ when (stripAbbrev valueExpr.Type).TypeDefinition.IsEnum -> false
                | _ when isFloat valueExpr.Type -> true
                | _ -> fresh ctx [] valueExpr)

        let value =
            match targets with
            | [ t ] when not t.IsUnknown && w.AlwaysDiffers(ctx, t, valueExpr, own) -> AlwaysDiffers
            | _ -> Computed(reads, scope.Opaque || unsettled)

        w.Writes(ctx, at, targets, value)

    /// The target's own value plus or minus a nonzero integer literal, `not` of it, or an item consed onto it.
    member w.AlwaysDiffers
        (ctx: Ctx, target: NodeRef, valueExpr: FSharpExpr, own: FSharpMemberOrFunctionOrValue option)
        : bool =
        let rec refsOf (x: FSharpExpr) =
            match strip x with
            | Coerce(_, y) -> refsOf y
            | Value v ->
                match ctx.Env.TryGetValue v with
                | true, (LBound(k, _) | LMutable k) -> [ Bound k ]
                | true, LFlow(Refs rs, _) -> rs
                | true, _ -> []
                | _ -> if moduleValue v then [ Bound(keyOf file v) ] else []
            | Call(None, m, _, _, []) when moduleValue m -> [ Bound(keyOf file m) ]
            | _ -> []

        let isOwn (x: FSharpExpr) =
            match strip x with
            | Value v -> own |> Option.exists (fun o -> o.Equals v)
            | Call(Some o, m, _, _, _) -> isValueRead m && refsOf o = [ target ]
            | _ -> false

        attempt false (fun () ->
            match strip valueExpr with
            | Call(None, m, _, _, [ a; b ]) when isFSharpCore m ->
                let k = coreKey m
                let plus = k = core + "op_Addition"

                (plus || k = core + "op_Subtraction")
                && (fullNameOf valueExpr.Type |> Option.exists integral.Contains)
                && ((isOwn a && isNonzeroInt b) || (plus && isNonzeroInt a && isOwn b))
            | Call(None, m, _, _, [ a ]) when isFSharpCore m && coreKey m = core + "Not" -> isOwn a
            | NewUnionCase(t, uc, [ _; tail ]) when fullNameOf t = Some "Microsoft.FSharp.Collections.FSharpList`1" ->
                uc.CompiledName = "Cons" && isOwn tail
            | _ -> false)

    /// A top-level member, function or value: its body under Body, ModuleInit (a module value) or EntryPoint (the
    /// [<EntryPoint>] function), and its Definition. A member's `this` is its parameter 0. lazy': the body is a recursive
    /// value's thunk body (recursiveValues), which reads the value through this lazy.
    member w.Declaration
        (
            v: FSharpMemberOrFunctionOrValue,
            curried: FSharpMemberOrFunctionOrValue list list,
            body: FSharpExpr,
            ?lazy': FSharpMemberOrFunctionOrValue
        ) : Definition =
        let key = keyOf file v
        let ps = List.concat curried
        let isFunction = not ps.IsEmpty || attempt false (fun () -> v.IsMember)
        declParams.UnionWith ps

        // A parameter that can hold a node or a holder is a Param. A function-typed parameter flows too: applying,
        // storing or passing it on is an Escape of it. Only a parameter of a node type (ApiModel.nodeTypeNames) carries
        // nothing but a node. Any other (a tuple, an option, obj, a holder, a function, a type parameter, another
        // interface or class, a Ranvier journal or exception among them) may carry data from the caller, so its taint
        // is opaque: a value computed from it is not proven settled.
        let env =
            ps
            |> List.indexed
            |> List.fold
                (fun (env: Env) (i, p) ->
                    if attempt true (fun () -> mayHold p.FullType || (stripAbbrev p.FullType).IsFunctionType) then
                        // Unreadable counts as not a node type: the answer that gives the opaque taint.
                        let isNodeType =
                            attempt false (fun () ->
                                let t = stripAbbrev p.FullType
                                t.HasTypeDefinition && isNodeEntity t.TypeDefinition)

                        let entry: Taint =
                            { Reads = []
                              Opaque = not isNodeType
                              Fresh = false
                              Run = None }

                        env.SetItem(p, LFlow(Refs [ Param(key, i) ], entry))
                    else
                        env)
                noLocals

        let env =
            match lazy' with
            | Some lz ->
                recursiveLazies.Add lz |> ignore

                env.SetItem(
                    lz,
                    LFlow(
                        Refs [ Bound key ],
                        { Reads = []
                          Opaque = false
                          Fresh = false
                          Run = None }
                    )
                )
            | None -> env

        // An unreadable attribute list counts as an ordinary function: its callers then include unknown ones.
        let frames =
            if isEntryPoint v then [ EntryPoint ]
            elif isFunction then [ Body key ]
            else [ ModuleInit ]

        let ctx =
            { Frames = frames
              Certainty = Must
              Block = site body.Range
              Env = env }

        let result = w.Walk(ctx, body)

        if
            isFunction
            && attempt false (fun () ->
                isHolder v.ReturnParameter.Type || ViewModel.isViewValue v.ReturnParameter.Type)
        then
            // What a function returns, when its declared return type is a holder or a view value, is followed through
            // Returns key; a public function's escapes through the public-key rule.
            for r in w.RefsOf(ctx, result) |> List.distinct do
                match r with
                | Node _ -> emit (Escape(r, site body.Range, ctx.Frames))
                | _ -> emit (Bind(Returns key, r))
        elif isFunction then
            // A call's result has no NodeRef: a node returned from a function escapes.
            w.Escape(ctx, site body.Range, result)
        else
            for r in w.RefsOf(ctx, result) |> List.distinct do
                emit (Bind(key, r))

        // A holder class's constructor returns a holder of its class and of its base holder classes: a public one hands
        // a project-built instance to outside code.
        match attempt None (fun () -> if v.IsConstructor then v.DeclaringEntity else None) with
        | Some owner when isHolderEntity owner ->
            let own = attempt "" (fun () -> owner.FullName)

            for k in own :: holderBases owner do
                emit (Bind(Returns key, Holder k))

            // `this` in each base class's constructor and members may be a value of this class.
            for b in projectBases owner do
                emit (Extends(own, b))
        | _ -> ()

        // A value or result of a type that names a template or component: Join makes its instances or props unknown
        // when the declaration is public.
        let given =
            attempt [] (fun () -> ViewModel.templateKeys (if isFunction then v.ReturnParameter.Type else v.FullType))

        for k in given do
            emit (Exposes(key, k))

        w.Define(v, curried, body)

    /// The Definition of a top-level member, function or value.
    member _.Define
        (v: FSharpMemberOrFunctionOrValue, curried: FSharpMemberOrFunctionOrValue list list, body: FSharpExpr)
        : Definition =
        let key = keyOf file v
        let ps = List.concat curried
        let outside = isPublic v || isDispatched v
        let own = attempt "" (fun () -> v.DisplayName)

        { Key = key
          // A constructor's is its type's; its own when the type cannot be read
          Name =
            match attempt None (fun () -> if v.IsConstructor then v.DeclaringEntity else None) with
            | Some owner -> attempt own (fun () -> owner.DisplayName)
            | None -> own
          Params = ps.Length
          Public = outside
          Internal = not outside && isAssemblyWide v
          Site = site (locationOf file v body.Range)
          Span = site (extentOf file body) }

    member w.Init(action: FSharpExpr) : unit =
        let ctx =
            { Frames = [ ModuleInit ]
              Certainty = Must
              Block = site action.Range
              Env = noLocals }

        w.Walk(ctx, action) |> ignore

    /// A FieldDecl for each instance field of a holder entity that can hold a node or a holder, keyed as its Stores
    /// and FieldReads are (holderField). A static field has no field set.
    member _.FieldsOf(e: FSharpEntity) : unit =
        if isHolderEntity e then
            for f in attempt [] (fun () -> List.ofSeq e.FSharpFields) do
                let instance =
                    attempt None (fun () -> if f.IsStatic then None else Some(f.Name, f.DeclarationLocation))

                match holderField f, instance with
                | Some holder, Some(name, r) -> emit (FieldDecl(holder, name, site r))
                | _ -> ()

/// The fragment of one unit: its leaves, from Extract.units, walked in order. A leaf the walk fails on makes the
/// fragment Opaque. Run it on a thread with GraphHost.StackSize.
let extract (model: ApiModel) (file: string) (startLine: int) (leaves: FSharpImplementationFileDeclaration list) : Fragment =
    let w = Walker(model, file)
    let defines = ResizeArray<Definition>()

    // Not walked, Definition kept: the generated equality of a project type keeps nothing, and an auto-property's own
    // getter and setter only read and store its backing field, whose callers in the project are followed and whose
    // callers outside it are what FieldRead's settable stands for.
    let notWalked (v: FSharpMemberOrFunctionOrValue) = generatedEquality v || (autoProperty v).IsSome

    let rec level (ds: FSharpImplementationFileDeclaration list) =
        // A module-level recursive value (recursiveValues): the value is walked as a module value whose initializer is
        // its thunk's body, which its initialization forces; the thunk and the lazy, which F# generates, are not.
        let recursive =
            attempt [] (fun () ->
                recursiveValues
                    [ for d in ds do
                          match d with
                          | FSharpImplementationFileDeclaration.MemberOrFunctionOrValue(v, _, body) -> yield v, body
                          | _ -> () ])

        let generated (v: FSharpMemberOrFunctionOrValue) =
            recursive |> List.exists (fun (f, _, lz, _) -> f.Equals v || lz.Equals v)

        let recursiveOf (v: FSharpMemberOrFunctionOrValue) =
            recursive |> List.tryFind (fun (_, _, _, value) -> value.Equals v)

        let leaf (d: FSharpImplementationFileDeclaration) =
            try
                match d with
                | FSharpImplementationFileDeclaration.MemberOrFunctionOrValue(v, _, _) when generated v -> ()
                | FSharpImplementationFileDeclaration.MemberOrFunctionOrValue(v, curried, _) when (recursiveOf v).IsSome ->
                    let _, made, lz, _ = (recursiveOf v).Value
                    defines.Add(w.Declaration(v, curried, made, lz))
                | FSharpImplementationFileDeclaration.MemberOrFunctionOrValue(v, curried, body) when notWalked v ->
                    defines.Add(w.Define(v, curried, body))
                | FSharpImplementationFileDeclaration.MemberOrFunctionOrValue(v, curried, body) ->
                    defines.Add(w.Declaration(v, curried, body))
                | FSharpImplementationFileDeclaration.InitAction action -> w.Init action
                | FSharpImplementationFileDeclaration.Entity(e, subs) ->
                    w.FieldsOf e
                    level subs
            with _ ->
                w.Opaque <- true

        List.iter leaf ds

    level leaves

    { File = file
      StartLine = startLine
      Events = List.ofSeq w.Events
      Defines = List.ofSeq defines
      Opaque = w.Opaque }
