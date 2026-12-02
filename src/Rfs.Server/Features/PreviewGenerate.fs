/// <summary>
/// Writes the props file of a previewable component: an F# file the preview host evaluates after the project, which
/// builds the component's props from knobs (Ranvier.View.Preview) and renders the component with them.
/// </summary>
/// <remarks>
/// <para>
/// The value rules apply by path: a record field is <c>parent.field</c>, a union case's field is
/// <c>parent/Case/field</c>, a function argument is <c>arg:name</c>. <c>int</c>, <c>float</c>, <c>decimal</c>,
/// <c>string</c>, <c>bool</c> and <c>char</c>, and an option, list or array of one, are knobs with controls. A union or
/// an enum reads its case's name from a <c>Knob.cases</c> knob and maps it with a match. A signal is a knob signal, an
/// <c>Editable</c> is made over one, and a callback logs its call and returns its result's zero value. Any other value
/// is a read-only knob over its zero value. Interfaces, classes, delegates, other reactive types and open type
/// parameters can't be built, and make the component <c>Unbuildable</c>.
/// </para>
/// <para>
/// A union recurses through a case whose fields contain it outside an option, a list, an array, a seq, a map or a set.
/// It starts at its first case that doesn't, and a union or record met again inside its own fields takes its zero value
/// without knobs, so the text stays finite.
/// </para>
/// <para>
/// A component that is not public, or whose props type is not, can't be named by the file. It is then reached through
/// <c>Reflected</c> and rendered with <c>Preview.renderUntyped</c>, and its records, unions and enums are written by
/// their full names as strings. A value the file must still write a type for (a knob's, a callback's parameter, the
/// element of a list) needs that type to be public.
/// </para>
/// </remarks>
module internal Rfs.Server.Features.PreviewGenerate

open System
open System.Security.Cryptography
open System.Text
open FSharp.Compiler.Symbols
open FSharp.Compiler.Tokenization

/// A props file's text, or the values it can't build.
type Generated =
    | Text of text: string
    | Unbuildable of Rfs.PreviewProtocol.Missing[]

let private attempt (fallback: 'T) (f: unit -> 'T) : 'T =
    try
        f ()
    with _ ->
        fallback

/// A name as source writes it: in double backticks when it is a keyword or not an identifier.
let private ident (name: string) =
    FSharpKeywords.NormalizeIdentifierBackticks name

/// An F# string literal, escaped as the host's stylesheet regex reads it back.
let private literal (s: string) =
    let sb = StringBuilder("\"")

    for c in s do
        let escaped =
            match c with
            | '"' -> "\\\""
            | '\\' -> "\\\\"
            | '\n' -> "\\n"
            | '\r' -> "\\r"
            | '\t' -> "\\t"
            | c when c < ' ' -> "\\u" + (int c).ToString("x4")
            | c -> string c

        sb.Append(escaped) |> ignore

    sb.Append('"').ToString()

let private lowerFirst (name: string) =
    if name.Length = 0 then name else string (Char.ToLowerInvariant name[0]) + name.Substring 1

/// The path that names an entity in source: display names, so a module compiled as CounterModule is Counter.
let rec private entityPath (e: FSharpEntity) : string =
    match e.DeclaringEntity with
    | Some parent -> entityPath parent + "." + ident e.DisplayName
    | None ->
        match e.Namespace with
        | Some ns when ns <> "" -> ns + "." + ident e.DisplayName
        | _ -> ident e.DisplayName

let private valuePath (v: FSharpMemberOrFunctionOrValue) =
    match v.DeclaringEntity with
    | Some e -> entityPath e + "." + ident v.DisplayName
    | None -> ident v.DisplayName

/// The compiled full name Reflected finds a type or module by.
let private keyOf (e: FSharpEntity) =
    e.TryFullName |> Option.defaultWith (fun () -> e.DisplayName)

let private requiresQualifiedAccess (e: FSharpEntity) =
    attempt false (fun () ->
        e.Attributes
        |> Seq.exists (fun a -> a.AttributeType.TryFullName = Some "Microsoft.FSharp.Core.RequireQualifiedAccessAttribute"))

/// Whether the module holds an expression-level item of that name: a union case of a union without
/// RequireQualifiedAccess, an exception, or a value.
let private holdsItem (m: FSharpEntity) (name: string) =
    attempt false (fun () ->
        m.NestedEntities
        |> Seq.exists (fun n ->
            (n.IsFSharpExceptionDeclaration && n.DisplayName = name)
            || (n.IsFSharpUnion
                && not (requiresQualifiedAccess n)
                && n.UnionCases |> Seq.exists (fun c -> c.Name = name)))
        || m.MembersFunctionsAndValues |> Seq.exists (fun v -> v.DisplayName = name))

/// A union case as source writes it: Type.Case, or Module.Case when Module.Type would resolve to an item of the
/// module named like the type, as the case of a single-case union named after its type does.
let private unionCasePath (e: FSharpEntity) (case: string) =
    match e.DeclaringEntity with
    | Some m when m.IsFSharpModule && not (requiresQualifiedAccess e) && holdsItem m e.DisplayName ->
        entityPath m + "." + ident case
    | _ -> entityPath e + "." + ident case

let private ownerOf (v: FSharpMemberOrFunctionOrValue) =
    v.DeclaringEntity |> Option.map keyOf |> Option.defaultValue ""

let private keywordNames =
    dict
        [ "System.Int32", "int"
          "System.Double", "float"
          "System.Decimal", "decimal"
          "System.String", "string"
          "System.Boolean", "bool"
          "System.Char", "char"
          "Microsoft.FSharp.Core.Unit", "unit"
          "System.Int64", "int64"
          "System.Int16", "int16"
          "System.UInt16", "uint16"
          "System.UInt32", "uint32"
          "System.UInt64", "uint64"
          "System.Byte", "byte"
          "System.SByte", "sbyte"
          "System.Single", "float32"
          "System.IntPtr", "nativeint"
          "System.UIntPtr", "unativeint"
          "System.Object", "obj"
          "System.Numerics.BigInteger", "bigint" ]

let private postfixNames =
    dict
        [ "Microsoft.FSharp.Core.FSharpOption`1", "option"
          "Microsoft.FSharp.Core.FSharpValueOption`1", "voption"
          "Microsoft.FSharp.Collections.FSharpList`1", "list" ]

let private shortNames =
    dict
        [ "System.Collections.Generic.IEnumerable`1", "seq"
          "Microsoft.FSharp.Collections.FSharpMap`2", "Map"
          "Microsoft.FSharp.Collections.FSharpSet`1", "Set" ]

let rec private arrows (t: FSharpType) : FSharpType list * FSharpType =
    let t = PreviewFind.strip t

    if t.IsFunctionType then
        let domains, range = arrows t.GenericArguments[1]
        t.GenericArguments[0] :: domains, range
    else
        [], t

/// The type as source writes it. With named, None when the file can't name it: an open type parameter, or a type that
/// is not public.
let rec private typeText (named: bool) (t: FSharpType) : string option =
    let t = PreviewFind.strip t

    let all (ts: FSharpType seq) =
        let parts = ts |> Seq.map (typeText named) |> List.ofSeq

        if parts |> List.forall Option.isSome then
            Some(parts |> List.map Option.get)
        else
            None

    if t.IsGenericParameter then
        if named then None else Some("'" + t.GenericParameter.Name)
    elif t.IsMeasureType then
        None
    elif t.IsFunctionType then
        let domains, range = arrows t
        all (domains @ [ range ]) |> Option.map (fun parts -> "(" + String.Join(" -> ", parts) + ")")
    elif t.IsTupleType then
        all t.GenericArguments
        |> Option.map (fun parts -> (if t.IsStructTupleType then "struct (" else "(") + String.Join(" * ", parts) + ")")
    elif t.IsAnonRecordType then
        let names = t.AnonRecordTypeDetails.SortedFieldNames

        all t.GenericArguments
        |> Option.map (fun parts ->
            "{| " + String.Join("; ", List.map2 (fun n p -> ident n + ": " + p) (List.ofArray names) parts) + " |}")
    elif t.HasTypeDefinition then
        let e = t.TypeDefinition
        let args = t.GenericArguments

        if e.IsArrayType then
            all args |> Option.map (fun parts -> parts.Head + "[" + String(',', e.ArrayRank - 1) + "]")
        else
            match e.TryFullName with
            | Some name when args.Count = 0 && keywordNames.ContainsKey name -> Some keywordNames[name]
            | Some name when postfixNames.ContainsKey name ->
                all args |> Option.map (fun parts -> parts.Head + " " + postfixNames[name])
            | Some name when shortNames.ContainsKey name ->
                all args |> Option.map (fun parts -> shortNames[name] + "<" + String.Join(", ", parts) + ">")
            | _ when named && not (PreviewFind.accessibleSymbol e) -> None
            | _ when args.Count = 0 -> Some(entityPath e)
            | _ -> all args |> Option.map (fun parts -> entityPath e + "<" + String.Join(", ", parts) + ">")
    else
        None

/// The type for a reason's text: as source writes it, or as FCS formats it.
let display (t: FSharpType) =
    match attempt None (fun () -> typeText false t) with
    | Some text -> text
    | None -> attempt "?" (fun () -> t.Format(FSharpDisplayContext.Empty))

/// What a value of a type is built as.
type private Kind =
    /// A knob with a control: the knob and the zero value.
    | Knobbed of knob: string * zero: string
    /// Another primitive: its zero literal.
    | Literal of zero: string
    | UnitValue
    | OptionOf of item: FSharpType
    | ValueOptionOf of item: FSharpType
    | ListOf of item: FSharpType
    | ArrayOf of item: FSharpType
    /// seq, Map or Set: the empty value.
    | EmptyOf of zero: string
    | Callback of domains: FSharpType list * range: FSharpType
    | TupleOf of isStruct: bool * items: FSharpType list
    | AnonOf of fields: (string * FSharpType) list
    | RecordOf of entity: FSharpEntity * fields: (string * FSharpType) list
    | UnionOf of entity: FSharpEntity * cases: (string * (string * FSharpType) list) list
    | EnumOf of entity: FSharpEntity * names: string list
    | SignalOf of item: FSharpType
    | EditableOf of item: FSharpType
    /// Another value type: its default.
    | StructOf
    | Opaque of reason: string

let private knobbed =
    dict
        [ "System.Int32", ("Knob.int", "0")
          "System.Double", ("Knob.float", "0.0")
          "System.Decimal", ("Knob.decimal", "0M")
          "System.String", ("Knob.string", "\"\"")
          "System.Boolean", ("Knob.bool", "false")
          "System.Char", ("Knob.char", "'\\000'") ]

let private literals =
    dict
        [ "System.Int64", "0L"
          "System.Int16", "0s"
          "System.UInt16", "0us"
          "System.UInt32", "0u"
          "System.UInt64", "0UL"
          "System.Byte", "0uy"
          "System.SByte", "0y"
          "System.Single", "0.0f"
          "System.IntPtr", "0n"
          "System.UIntPtr", "0un"
          "System.Numerics.BigInteger", "0I" ]

/// A field type of a generic record or union, with the type's arguments in place of its parameters.
let private instantiate (e: FSharpEntity) (t: FSharpType) (field: FSharpType) =
    if e.GenericParameters.Count = 0 || e.GenericParameters.Count <> t.GenericArguments.Count then
        field
    else
        field.Instantiate [ for i in 0 .. e.GenericParameters.Count - 1 -> e.GenericParameters[i], t.GenericArguments[i] ]

let private isReactive (t: FSharpType) =
    attempt false (fun () ->
        t.AllInterfaces
        |> Seq.exists (fun i -> PreviewFind.fullNameOf i = Some "Ranvier.IReactive`1"))

let private resolvedKindOf (t: FSharpType) : Kind =
    let t = PreviewFind.strip t

    if t.IsGenericParameter then
        Opaque "a generic parameter"
    elif t.IsFunctionType then
        Callback(arrows t)
    elif t.IsTupleType then
        TupleOf(t.IsStructTupleType, List.ofSeq t.GenericArguments)
    elif t.IsAnonRecordType then
        AnonOf(List.zip (List.ofArray t.AnonRecordTypeDetails.SortedFieldNames) (List.ofSeq t.GenericArguments))
    elif not t.HasTypeDefinition then
        Opaque "a type with no definition"
    elif t.GenericArguments |> Seq.exists _.IsMeasureType then
        Opaque "a unit of measure"
    else
        let e = t.TypeDefinition
        let args = List.ofSeq t.GenericArguments

        if e.IsArrayType then
            ArrayOf args.Head
        else
            match e.TryFullName with
            | Some n when knobbed.ContainsKey n -> Knobbed knobbed[n]
            | Some n when literals.ContainsKey n -> Literal literals[n]
            | Some "Microsoft.FSharp.Core.Unit" -> UnitValue
            | Some "Microsoft.FSharp.Core.FSharpOption`1" -> OptionOf args.Head
            | Some "Microsoft.FSharp.Core.FSharpValueOption`1" -> ValueOptionOf args.Head
            | Some "Microsoft.FSharp.Collections.FSharpList`1" -> ListOf args.Head
            | Some "System.Collections.Generic.IEnumerable`1" -> EmptyOf "Seq.empty"
            | Some "Microsoft.FSharp.Collections.FSharpMap`2" -> EmptyOf "Map.empty"
            | Some "Microsoft.FSharp.Collections.FSharpSet`1" -> EmptyOf "Set.empty"
            | Some "Ranvier.Signal`1" -> SignalOf args.Head
            | Some "Ranvier.Editable`1" -> EditableOf args.Head
            | _ ->
                if e.IsFSharpRecord then
                    RecordOf(e, [ for f in e.FSharpFields -> f.Name, instantiate e t f.FieldType ])
                elif e.IsFSharpUnion then
                    UnionOf(e, [ for c in e.UnionCases -> c.Name, [ for f in c.Fields -> f.Name, instantiate e t f.FieldType ] ])
                elif e.IsEnum then
                    EnumOf(e, [ for f in e.FSharpFields do if f.IsLiteral then yield f.Name ])
                elif e.IsDelegate then
                    Opaque "a delegate"
                elif e.IsInterface then
                    Opaque "an interface"
                elif isReactive t then
                    Opaque "a reactive type other than Signal and Editable"
                elif e.IsValueType then
                    StructOf
                elif e.IsAbstractClass then
                    Opaque "an abstract class"
                else
                    Opaque "a class"

/// What a value of a type is built as; opaque when the checker can't read the type, as for one from a reference that
/// didn't load.
let private kindOf (t: FSharpType) : Kind =
    attempt (Opaque "a type the checker could not resolve") (fun () -> resolvedKindOf t)

/// Whether building a value of t builds one of the record or union target, outside the containers that start empty.
let rec private contains (target: string) (seen: Set<string>) (t: FSharpType) : bool =
    let within (e: FSharpEntity) (types: FSharpType list) =
        let key = keyOf e
        key = target || (not (seen.Contains key) && types |> List.exists (contains target (seen.Add key)))

    match kindOf t with
    | RecordOf(e, fields) -> within e (List.map snd fields)
    | UnionOf(e, cases) -> within e (cases |> List.collect (snd >> List.map snd))
    | TupleOf(_, items) -> items |> List.exists (contains target seen)
    | AnonOf fields -> fields |> List.exists (snd >> contains target seen)
    | Callback(_, range) -> contains target seen range
    | SignalOf item
    | EditableOf item -> contains target seen item
    | _ -> false

/// A union's starting case: its first case whose fields don't contain the union.
let private startCase (e: FSharpEntity) (cases: (string * (string * FSharpType) list) list) =
    let key = keyOf e
    cases |> List.tryFind (fun (_, fields) -> fields |> List.forall (fun (_, t) -> not (contains key Set.empty t)))

/// The knob with a control for a type, and its starting value: the primitives, and an option, list or array of one.
let private knobFor (t: FSharpType) : (string * string) option =
    let item (t: FSharpType) =
        match kindOf t with
        | Knobbed(knob, _) -> Some knob
        | _ -> None

    match kindOf t with
    | Knobbed(knob, zero) -> Some(knob, zero)
    | OptionOf i -> item i |> Option.map (fun k -> "Knob.option " + k, "None")
    | ListOf i -> item i |> Option.map (fun k -> "Knob.list " + k, "[]")
    | ArrayOf i -> item i |> Option.map (fun k -> "Knob.array " + k, "[||]")
    | _ -> None

/// A generated expression, laid out on one line when it fits the rules below, and on several otherwise.
type private Expr =
    | Line of string
    /// <c>fun ... -> ...</c>, in parentheses wherever an item can follow it, since its body would take that item in.
    | Lambda of string
    /// <c>{ A = a; B = b }</c> or the anonymous form: one line for one field on one line.
    | Record of opening: string * closing: string * fields: (string * Expr) list
    /// <c>head(a, b)</c>: one line when every argument is.
    | Call of head: string * args: Expr list
    /// <c>head [| a; b |]</c>: one line for one item on one line.
    | Boxes of head: string * items: Expr list
    | Wrap of before: string * inner: Expr * after: string
    | Match of scrutinee: string * arms: (string * Expr) list

let rec private oneLine (e: Expr) : string option =
    match e with
    | Line s -> Some s
    | Lambda s -> Some("(" + s + ")")
    | Record(o, c, [ name, v ]) -> bare v |> Option.map (fun s -> o + name + " = " + s + c)
    | Record _ -> None
    | Call(head, args) ->
        let parts = args |> List.map oneLine

        if parts |> List.forall Option.isSome then
            Some(head + "(" + String.Join(", ", parts |> List.map Option.get) + ")")
        else
            None
    | Boxes(head, []) -> Some(head + " [||]")
    | Boxes(head, [ item ]) -> oneLine item |> Option.map (fun s -> head + " [| " + s + " |]")
    | Boxes _ -> None
    | Wrap(before, inner, after) -> bare inner |> Option.map (fun s -> before + s + after)
    | Match _ -> None

/// One line, with a lambda left bare: for a position nothing follows, such as a record field's value or the inside of
/// parentheses.
and private bare (e: Expr) : string option =
    match e with
    | Lambda s -> Some s
    | _ -> oneLine e

let private indent (n: int) (lines: string list) =
    let pad = String(' ', n)
    lines |> List.map (fun l -> if l = "" then l else pad + l)

let private appendLast (suffix: string) (lines: string list) =
    match List.rev lines with
    | last :: rest -> List.rev ((last + suffix) :: rest)
    | [] -> [ suffix ]

let private prefixFirst (prefix: string) (lines: string list) =
    match lines with
    | first :: rest -> (prefix + first) :: indent prefix.Length rest
    | [] -> [ prefix ]

/// The lines of an expression, each relative to the column its first line starts at.
let rec private render (e: Expr) : string list =
    match oneLine e with
    | Some s -> [ s ]
    | None ->
        // A match inside an argument list or an array needs parentheses to end before the next item.
        let item (e: Expr) =
            match e with
            | Match _ -> render (Wrap("(", e, ")"))
            | _ -> render e

        match e with
        | Line s -> [ s ]
        | Lambda s -> [ "(" + s + ")" ]
        | Record(o, c, fields) ->
            let pad = String(' ', o.Length)

            fields
            |> List.mapi (fun i (name, v) ->
                let lead = (if i = 0 then o else pad) + name + " ="

                // The next field starts on its own line, so a lambda's body can't take it in.
                match bare v with
                | Some s -> [ lead + " " + s ]
                | None -> lead :: indent (o.Length + 2) (render v))
            |> List.concat
            |> appendLast c
        | Call(head, args) ->
            let last = args.Length - 1

            let body =
                args
                |> List.mapi (fun i a -> if i < last then appendLast "," (item a) else item a)
                |> List.concat

            (head + "(") :: indent 4 body @ [ ")" ]
        | Boxes(head, items) ->
            let body =
                items
                |> List.mapi (fun i x -> if i = 0 then prefixFirst "[| " (item x) else indent 3 (item x))
                |> List.concat
                |> appendLast " |]"

            head :: indent 4 body
        | Wrap(before, inner, after) -> render inner |> prefixFirst before |> appendLast after
        | Match(scrutinee, arms) ->
            ("match " + scrutinee + " with")
            :: [ for pattern, body in arms do
                     match oneLine body with
                     | Some s -> yield "| " + pattern + " -> " + s
                     | None ->
                         yield "| " + pattern + " ->"
                         yield! indent 4 (render body) ]

/// A built value. Boxed: an obj holding it (Reflected's records and unions). Typed: an expression whose type is fixed
/// without the expected type, which a boxed position needs.
type private Built = { Expr: Expr; Boxed: bool; Typed: bool }

let private typed (e: Expr) = { Expr = e; Boxed = false; Typed = true }
let private contextual (e: Expr) = { Expr = e; Boxed = false; Typed = false }
let private boxedValue (e: Expr) = { Expr = e; Boxed = true; Typed = true }

let private lineOf (b: Built) =
    oneLine b.Expr |> Option.defaultValue "Unchecked.defaultof<_>"

let private fieldPath (parent: string) (name: string) =
    if parent = "" then lowerFirst name else parent + "." + lowerFirst name

let private casePath (parent: string) (case: string) (name: string) = parent + "/" + case + "/" + lowerFirst name

/// Builds values of the props, the arguments and the callbacks' results by the value rules, and collects what it can't
/// build. Reflect: the file reaches records, unions and enums through Reflected.
type private Builder(reflect: bool) =
    let missing = ResizeArray<Rfs.PreviewProtocol.Missing>()

    let fail (path: string) (t: FSharpType) (reason: string) =
        missing.Add
            {| path = path
               typeName = display t
               reason = reason |}

        contextual (Line "Unchecked.defaultof<_>")

    // Outside reflect mode every type the props hold is public (F# requires it of a public type's fields), and an open
    // type parameter is reported where its value is built.
    let name (t: FSharpType) =
        if reflect then attempt None (fun () -> typeText true t) else Some(display t)

    let cannotName (path: string) (t: FSharpType) =
        fail path t "a non-public type the file cannot name"

    /// Reflected builds the entity: the file names no type, and Reflected finds the type by its full name.
    let reflected (e: FSharpEntity) = reflect && e.GenericParameters.Count = 0

    member _.Missing = missing.ToArray()

    member _.Fail(path, typeName, reason) =
        missing.Add
            {| path = path
               typeName = typeName
               reason = reason |}

    /// The value as an expression of its type.
    member _.AsTyped (path: string) (t: FSharpType) (b: Built) : Built =
        if not b.Boxed then
            b
        else
            match name t with
            | Some ty -> typed (Wrap("unbox<" + ty + "> (", b.Expr, ")"))
            | None -> cannotName path t

    /// The value as an obj.
    member _.AsBoxed (path: string) (t: FSharpType) (b: Built) : Built =
        if b.Boxed then
            b
        elif b.Typed then
            boxedValue (Wrap("box (", b.Expr, ")"))
        else
            match name t, oneLine b.Expr with
            | Some ty, Some s when not (s.Contains ' ') -> boxedValue (Line("box (" + s + ": " + ty + ")"))
            | Some ty, _ -> boxedValue (Wrap("box ((", b.Expr, "): " + ty + ")"))
            | None, _ -> cannotName path t

    /// The zero value of t, on one line and without knobs.
    member this.Zero (path: string) (t: FSharpType) (outer: string list) : Built =
        let zeroTyped t = this.Zero path t outer |> this.AsTyped path t |> lineOf

        match kindOf t with
        | Knobbed(_, zero)
        | Literal zero -> typed (Line zero)
        | UnitValue -> typed (Line "()")
        | OptionOf _ ->
            match reflect, name t with
            | true, Some ty -> typed (Line("(None: " + ty + ")"))
            // None is null at run time, whatever its type.
            | true, None -> boxedValue (Line "null")
            | false, _ -> contextual (Line "None")
        | ValueOptionOf _ -> contextual (Line "ValueNone")
        | ListOf _ -> contextual (Line "[]")
        | ArrayOf _ -> contextual (Line "[||]")
        | EmptyOf zero -> contextual (Line zero)
        | Callback(domains, range) ->
            let wildcards = domains |> List.map (fun _ -> "_")
            contextual (Lambda("fun " + String.Join(" ", wildcards) + " -> " + zeroTyped range))
        | TupleOf(isStruct, items) ->
            let parts = items |> List.map (fun i -> this.Zero path i outer |> this.AsTyped path i)
            let text = (if isStruct then "struct (" else "(") + String.Join(", ", parts |> List.map lineOf) + ")"
            { Expr = Line text; Boxed = false; Typed = parts |> List.forall _.Typed }
        | AnonOf fields ->
            let parts = fields |> List.map (fun (n, ft) -> n, this.Zero path ft outer |> this.AsTyped path ft)
            let text = "{| " + String.Join("; ", parts |> List.map (fun (n, b) -> ident n + " = " + lineOf b)) + " |}"
            { Expr = Line text; Boxed = false; Typed = parts |> List.forall (snd >> _.Typed) }
        | RecordOf(e, fields) ->
            let key = keyOf e

            if List.contains key outer then
                fail path t "a recursive type with no value that ends"
            elif reflected e then
                let parts = fields |> List.map (fun (_, ft) -> this.Zero path ft (key :: outer) |> this.AsBoxed path ft)

                boxedValue (
                    Line("Reflected.record " + literal key + " [| " + String.Join("; ", parts |> List.map lineOf) + " |]")
                )
            else
                match name t with
                | None -> cannotName path t
                | Some ty ->
                    // The annotation gives the labels their record wherever the value sits. A label qualified by the
                    // type's path instead can resolve to a field of that name, as Handler: Handler does.
                    let parts =
                        fields
                        |> List.map (fun (n, ft) ->
                            ident n + " = " + (this.Zero path ft (key :: outer) |> this.AsTyped path ft |> lineOf))

                    typed (Line("({ " + String.Join("; ", parts) + " }: " + ty + ")"))
        | UnionOf(e, cases) ->
            let key = keyOf e

            if List.contains key outer then
                fail path t "a recursive type with no value that ends"
            else
                match startCase e cases with
                | None -> fail path t "a recursive union with no case that ends"
                | Some(case, fields) ->
                    if reflected e then
                        let parts = fields |> List.map (fun (_, ft) -> this.Zero path ft (key :: outer) |> this.AsBoxed path ft)

                        boxedValue (
                            Line(
                                "Reflected.union "
                                + literal key
                                + " "
                                + literal case
                                + " [| "
                                + String.Join("; ", parts |> List.map lineOf)
                                + " |]"
                            )
                        )
                    elif reflect && (name t).IsNone then
                        cannotName path t
                    else
                        let head = unionCasePath e case

                        let parts =
                            fields |> List.map (fun (_, ft) -> this.Zero path ft (key :: outer) |> this.AsTyped path ft |> lineOf)

                        let text = if parts.IsEmpty then head else head + "(" + String.Join(", ", parts) + ")"
                        { Expr = Line text; Boxed = false; Typed = e.GenericParameters.Count = 0 }
        | EnumOf(e, names) ->
            match names with
            | [] -> this.Default path t
            | first :: _ ->
                if reflected e then
                    boxedValue (Line("System.Enum.Parse(Reflected.resolver " + literal (keyOf e) + ", " + literal first + ")"))
                else
                    typed (Line(entityPath e + "." + ident first))
        | SignalOf item ->
            let zero = this.Zero path item outer

            match name item with
            | Some _ ->
                let value = this.AsTyped path item zero
                { value with Expr = Line("Ranvier.Api.createSignal (" + lineOf value + ")") }
            | None -> this.ReflectedSignal path t item zero
        | EditableOf item ->
            let value = this.Zero path item outer |> this.AsTyped path item
            // The value is made outside the seed, which runs in a pure memo where nothing may be created.
            { value with Expr = Line("(let value = " + lineOf value + " in Ranvier.Api.createEditable (fun _ -> value))") }
        | StructOf -> this.Default path t
        | Opaque reason -> fail path t reason

    member private _.Default (path: string) (t: FSharpType) : Built =
        match name t with
        | Some ty -> typed (Line("Unchecked.defaultof<" + ty + ">"))
        | None -> cannotName path t

    /// A signal of a type the file can't name: made by Reflected from the type's full name, so not a knob.
    member private this.ReflectedSignal (path: string) (t: FSharpType) (item: FSharpType) (zero: Built) : Built =
        let entity =
            match kindOf item with
            | RecordOf(e, _)
            | UnionOf(e, _)
            | EnumOf(e, _) when reflected e -> Some e
            | _ -> None

        match entity with
        | Some e ->
            let value = this.AsBoxed path item zero
            boxedValue (Line("Reflected.signal " + literal (keyOf e) + " (" + lineOf value + ")"))
        | None -> cannotName path t

    /// A read-only knob over the zero value, or the zero value alone when the file can't name the knob's type.
    member private this.ReadOnly (path: string) (t: FSharpType) : Built =
        let zero = this.Zero path t []

        match name t with
        | Some ty ->
            let value = this.AsTyped path t zero
            typed (Line("p.Value(" + literal path + ", Knob.readOnly<" + ty + "> (), " + lineOf value + ")"))
        | None -> zero

    /// The value at path, with knobs. outer: the records and unions being built around it.
    member this.Build (path: string) (t: FSharpType) (outer: string list) : Built =
        match knobFor t with
        | Some(knob, zero) -> typed (Line("p.Value(" + literal path + ", " + knob + ", " + zero + ")"))
        | None ->
            match kindOf t with
            | UnitValue -> typed (Line "()")
            // A knobbed type took its knob above.
            | Knobbed _
            | Literal _
            | OptionOf _
            | ValueOptionOf _
            | ListOf _
            | ArrayOf _
            | EmptyOf _
            | StructOf -> this.ReadOnly path t
            | Callback(domains, range) -> this.Callback path domains range
            | TupleOf(isStruct, items) ->
                let parts =
                    items
                    |> List.mapi (fun i it ->
                        let at = fieldPath path ("item" + string (i + 1))
                        this.Build at it outer |> this.AsTyped at it)

                { Expr = Call((if isStruct then "struct " else ""), parts |> List.map _.Expr)
                  Boxed = false
                  Typed = parts |> List.forall _.Typed }
            | AnonOf fields ->
                let parts =
                    fields
                    |> List.map (fun (n, ft) ->
                        let at = fieldPath path n
                        ident n, this.Build at ft outer |> this.AsTyped at ft)

                { Expr = Record("{| ", " |}", parts |> List.map (fun (n, b) -> n, b.Expr))
                  Boxed = false
                  Typed = parts |> List.forall (snd >> _.Typed) }
            | RecordOf(e, fields) ->
                let key = keyOf e

                if List.contains key outer then
                    this.Zero path t []
                elif reflected e then
                    let parts =
                        fields
                        |> List.map (fun (n, ft) ->
                            let at = fieldPath path n
                            this.Build at ft (key :: outer) |> this.AsBoxed at ft)

                    boxedValue (Boxes("Reflected.record " + literal key, parts |> List.map _.Expr))
                elif reflect && (name t).IsNone then
                    cannotName path t
                else
                    let parts =
                        fields
                        |> List.map (fun (n, ft) ->
                            let at = fieldPath path n
                            ident n, this.Build at ft (key :: outer) |> this.AsTyped at ft)

                    contextual (Record("{ ", " }", parts |> List.map (fun (n, b) -> n, b.Expr)))
            | UnionOf(e, cases) ->
                let key = keyOf e

                if List.contains key outer then
                    this.Zero path t []
                else
                    match startCase e cases with
                    | None -> fail path t "a recursive union with no case that ends"
                    | Some(start, _) ->
                        let isReflected = reflected e

                        if reflect && not isReflected && (name t).IsNone then
                            cannotName path t
                        else
                            let caseValue (case: string, fields: (string * FSharpType) list) : Expr =
                                let build (n, ft) =
                                    let at = casePath path case n
                                    this.Build at ft (key :: outer), at, ft

                                if isReflected then
                                    let head = "Reflected.union " + literal key + " " + literal case

                                    match fields with
                                    | [] -> Line(head + " [||]")
                                    | _ ->
                                        Boxes(head, fields |> List.map (build >> fun (b, at, ft) -> (this.AsBoxed at ft b).Expr))
                                else
                                    let head = unionCasePath e case

                                    match fields with
                                    | [] -> Line head
                                    | _ -> Call(head, fields |> List.map (build >> fun (b, at, ft) -> (this.AsTyped at ft b).Expr))

                            let expr =
                                match cases with
                                | [ only ] -> caseValue only
                                | _ ->
                                    let names = cases |> List.map (fst >> literal)

                                    let scrutinee =
                                        "p.Value("
                                        + literal path
                                        + ", Knob.cases [| "
                                        + String.Join("; ", names)
                                        + " |], "
                                        + literal start
                                        + ")"

                                    let arms =
                                        [ for case, fields in cases do
                                              if case <> start then
                                                  yield literal case, caseValue (case, fields)
                                          yield "_", caseValue (cases |> List.find (fst >> (=) start)) ]

                                    Match(scrutinee, arms)

                            { Expr = expr
                              Boxed = isReflected
                              Typed = isReflected || e.GenericParameters.Count = 0 }
            | EnumOf(e, names) ->
                match names with
                | [] -> this.Default path t
                | first :: _ ->
                    let isReflected = reflected e

                    let caseValue (n: string) =
                        if isReflected then
                            Line("System.Enum.Parse(Reflected.resolver " + literal (keyOf e) + ", " + literal n + ")")
                        else
                            Line(entityPath e + "." + ident n)

                    let scrutinee =
                        "p.Value("
                        + literal path
                        + ", Knob.cases [| "
                        + String.Join("; ", names |> List.map literal)
                        + " |], "
                        + literal first
                        + ")"

                    let arms =
                        [ for n in names do
                              if n <> first then
                                  yield literal n, caseValue n
                          yield "_", caseValue first ]

                    { Expr = Match(scrutinee, arms); Boxed = isReflected; Typed = true }
            | SignalOf item -> this.Signal path t item
            | EditableOf item ->
                let signal = this.Signal path t item

                if signal.Boxed then
                    cannotName path t
                else
                    typed (
                        Line(
                            "(let seed = "
                            + lineOf signal
                            + " in Ranvier.Api.createEditable (fun _ -> seed.Value))"
                        )
                    )
            | Opaque reason -> fail path t reason

    /// A knob signal at path: typed, or made by Reflected when the file can't name its value's type.
    member private this.Signal (path: string) (t: FSharpType) (item: FSharpType) : Built =
        match knobFor item with
        | Some(knob, zero) -> typed (Line("p.Signal(" + literal path + ", " + knob + ", " + zero + ")"))
        | None ->
            let zero = this.Zero path item []

            match name item with
            | Some ty ->
                let value = this.AsTyped path item zero
                typed (Line("p.Signal(" + literal path + ", Knob.readOnly<" + ty + "> (), " + lineOf value + ")"))
            | None -> this.ReflectedSignal path t item zero

    /// A callback that logs its path and arguments, and returns the zero value of its result.
    member private this.Callback (path: string) (domains: FSharpType list) (range: FSharpType) : Built =
        let mutable n = 0
        let mutable named = true

        let parameters =
            [ for d in domains do
                  if PreviewFind.isUnit d then
                      yield "()", None
                  else
                      n <- n + 1
                      let a = "a" + string n

                      if reflect then
                          // A boxed lambda has no expected type, so its parameters carry theirs.
                          match name d with
                          | Some ty -> yield "(" + a + ": " + ty + ")", Some a
                          | None ->
                              named <- false
                              yield a, Some a
                      else
                          yield a, Some a ]

        if not named then
            cannotName path (domains |> List.find (fun d -> not (PreviewFind.isUnit d) && (name d).IsNone))
        else
            let args = parameters |> List.choose snd |> List.map (fun a -> "box " + a)
            let log = "p.Log(" + literal path + ", [|" + (if args.IsEmpty then "" else " " + String.Join("; ", args) + " ") + "|])"

            let body, resultTyped =
                if PreviewFind.isUnit range then
                    log, true
                else
                    let zero = this.Zero path range [] |> this.AsTyped path range
                    "(" + log + "; " + lineOf zero + ")", zero.Typed

            let text = "fun " + String.Join(" ", parameters |> List.map fst) + " -> " + body
            { Expr = Lambda text; Boxed = false; Typed = reflect && resultTyped }

/// Whether a stylesheet entry is a CSS file: an absolute path ending in <c>.css</c>. Anything else, even a name ending in
/// <c>.Css</c>, is the full name of an F# value or function.
let isCssFile (entry: string) =
    System.IO.Path.IsPathRooted entry && entry.EndsWith(".css", StringComparison.OrdinalIgnoreCase)

/// A stylesheet entry: a CSS file, a string value, a function of unit to string, or skipped with a reason.
type private Sheet =
    | SheetFile
    | SheetValue of FSharpMemberOrFunctionOrValue
    | SheetFunction of FSharpMemberOrFunctionOrValue
    | Skipped of reason: string

let private sheetOf (name: string, symbol: FSharpMemberOrFunctionOrValue option) : Sheet =
    if isCssFile name then
        SheetFile
    else
        match symbol with
        | None -> Skipped "not found"
        | Some v ->
            let t = attempt None (fun () -> Some(PreviewFind.strip v.FullType))
            let isString (t: FSharpType) = PreviewFind.fullNameOf t = Some "System.String"

            match t with
            | Some t when isString t -> SheetValue v
            | Some t when
                t.IsFunctionType
                && PreviewFind.isUnit t.GenericArguments[0]
                && isString t.GenericArguments[1]
                ->
                SheetFunction v
            | _ -> Skipped "not a string or a function of unit to string"

/// The configured stylesheets the file leaves out, and why. A CSS file entry (see isCssFile) is never left out.
let skipped (stylesheets: (string * FSharpMemberOrFunctionOrValue option) list) : {| name: string; reason: string |}[] =
    [| for name, symbol in stylesheets do
           match sheetOf (name, symbol) with
           | Skipped reason -> yield {| name = name; reason = reason |}
           | _ -> () |]

let private stylesheetLine (name: string) (sheet: Sheet) : string option =
    let accessible (v: FSharpMemberOrFunctionOrValue) =
        attempt false (fun () -> PreviewFind.accessibleSymbol v)

    let css =
        match sheet with
        | SheetFile -> Some("System.IO.File.ReadAllText @\"" + name.Replace("\"", "\"\"") + "\"")
        | SheetValue v when accessible v -> Some(valuePath v)
        | SheetValue v -> Some("Reflected.value " + literal (ownerOf v) + " " + literal v.CompiledName + " :?> string")
        | SheetFunction v when accessible v -> Some(valuePath v + " ()")
        | SheetFunction v -> Some("Reflected.call " + literal (ownerOf v) + " " + literal v.CompiledName + " [||] :?> string")
        | Skipped _ -> None

    css |> Option.map (fun css -> "p.Stylesheet(" + literal name + ", fun () -> " + css + ")")

let private templateComponent = " :?> Ranvier.View.Template.TemplateComponent"

/// The props file of a component, with the stylesheets of the setting that resolve (B3 resolves the names), or what it
/// can't build. A generic component is unbuildable at its root, before anything its props hold.
let generate (found: PreviewFind.Found) (stylesheets: (string * FSharpMemberOrFunctionOrValue option) list) : Generated =
    let reflect = not found.Accessible
    let builder = Builder reflect

    match found.Reason with
    | Some reason -> builder.Fail("", found.Key, reason)
    | None -> ()

    match found.Shape, found.Symbol with
    | ("value" | "function"), (:? FSharpMemberOrFunctionOrValue)
    | ("members" | "class"), (:? FSharpEntity) -> ()
    | shape, _ -> builder.Fail("", found.Key, "an unknown component shape: " + shape)

    let props =
        found.Props
        |> Option.map (fun t ->
            let root =
                match kindOf t with
                | RecordOf _
                | AnonOf _
                | TupleOf _ -> ""
                | _ -> "props"

            let built = builder.Build root t []

            t,
            (if reflect then
                 builder.AsBoxed root t built
             else
                 builder.AsTyped root t built))

    // A function's arguments: each curried group, its values built at arg:<name>.
    let groups =
        match found.Symbol with
        | :? FSharpMemberOrFunctionOrValue as v when found.Shape = "function" ->
            let mutable index = 0

            [ for group in v.CurriedParameterGroups ->
                  [ for p in group ->
                        index <- index + 1

                        if PreviewFind.isUnit p.Type then
                            None
                        else
                            let at = "arg:" + (p.Name |> Option.defaultValue ("arg" + string index))
                            let built = builder.Build at p.Type []

                            Some(
                                p.Type,
                                if reflect then
                                    builder.AsBoxed at p.Type built
                                else
                                    builder.AsTyped at p.Type built
                            ) ] ]
        | _ -> []

    match builder.Missing with
    | [||] ->
        let statements = ResizeArray<string list>()

        let sheets =
            [ for name, symbol in stylesheets do
                  match stylesheetLine name (sheetOf (name, symbol)) with
                  | Some line -> yield line
                  | None -> () ]

        if not sheets.IsEmpty then
            statements.Add sheets

        match props with
        | Some(t, built) ->
            let binding =
                if reflect then
                    "let props ="
                else
                    "let props: " + display t + " ="

            statements.Add(binding :: indent 4 (render built.Expr))
        | None -> ()

        // Arguments stay inline when each fits on a line, and are bound before the render otherwise.
        let values = groups |> List.collect (List.choose id)
        let inline' = values |> List.forall (fun (_, b) -> (oneLine b.Expr).IsSome)
        let mutable bound = 0

        let argument (t: FSharpType, b: Built) =
            if inline' then
                lineOf b
            else
                bound <- bound + 1
                let local = "arg" + string bound
                let binding = if reflect then "let " + local + " =" else "let " + local + ": " + display t + " ="
                statements.Add(binding :: indent 4 (render b.Expr))
                local

        let v = found.Symbol

        let componentText =
            match found.Shape, v with
            | "value", (:? FSharpMemberOrFunctionOrValue as v) ->
                if reflect then
                    "(Reflected.value " + literal (ownerOf v) + " " + literal v.CompiledName + templateComponent + ")"
                else
                    valuePath v
            | "function", (:? FSharpMemberOrFunctionOrValue as v) ->
                if reflect then
                    let items =
                        match groups with
                        | [ [ None ] ] -> []
                        | _ ->
                            [ for group in groups do
                                  for value in group do
                                      match value with
                                      | Some value -> yield argument value
                                      | None -> yield "box ()" ]

                    let array = if items.IsEmpty then "[||]" else "[| " + String.Join("; ", items) + " |]"

                    "(Reflected.call "
                    + literal (ownerOf v)
                    + " "
                    + literal v.CompiledName
                    + " "
                    + array
                    + templateComponent
                    + ")"
                else
                    let applied =
                        [ for group in groups ->
                              match group |> List.choose id with
                              | [] -> "()"
                              | values -> "(" + String.Join(", ", values |> List.map argument) + ")" ]

                    "(" + valuePath v + " " + String.Join(" ", applied) + ")"
            | shape, (:? FSharpEntity as e) ->
                let maker = if shape = "members" then "ofMembers" else "ofClass"

                if reflect then
                    "(Reflected." + maker + " " + literal (keyOf e) + ")"
                elif shape = "members" then
                    let propsType = found.Props |> Option.map display |> Option.defaultValue "unit"
                    "(Ranvier.View.Dsl.Builders.Component.ofMembers<" + entityPath e + ", " + propsType + "> ())"
                else
                    "(Ranvier.View.Dsl.Builders.Component.ofClass " + entityPath e + ")"
            // An unknown shape is unbuildable at the root, so no text is made.
            | _ -> ""

        let propsText =
            match props, reflect with
            | Some _, _ -> "props"
            | None, false -> "()"
            | None, true -> "(box ())"

        let renderer = if reflect then "Preview.renderUntyped " else "Preview.render "
        statements.Add [ renderer + componentText + " " + propsText ]

        let propsName = found.Props |> Option.map display |> Option.defaultValue "unit"

        let body =
            statements
            |> Seq.map (indent 8)
            |> Seq.reduce (fun a b -> a @ [ "" ] @ b)
            |> appendLast ")"

        let lines =
            [ "// Generated by Ranvier for F# from " + propsName + ". Rewritten when that type changes."
              "module RanvierPreview." + ident (found.Key.Replace('.', '_'))
              ""
              "open Ranvier.View.Preview"
              ""
              "let preview: Preview ="
              "    Preview.create " + literal found.Key + " (fun p ->" ]
            @ body

        Text(String.Join("\n", lines) + "\n")
    | missing -> Unbuildable missing

/// The first 16 lowercase hex digits of the SHA-256 of the text's UTF-8.
let hash (text: string) : string =
    let digest = SHA256.HashData(Encoding.UTF8.GetBytes text)
    Convert.ToHexString(digest).Substring(0, 16).ToLowerInvariant()
