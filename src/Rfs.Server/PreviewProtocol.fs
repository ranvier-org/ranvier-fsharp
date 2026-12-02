/// <summary>
/// The wire format of the Ranvier.View preview commands the server answers through workspace/executeCommand:
/// ranvier.preview.list and ranvier.preview.generate.
/// </summary>
/// <remarks>
/// One file, compiled into the server, which serializes these values with Newtonsoft, and into the VS Code extension,
/// where fickl compiles each anonymous record to the plain object VS Code parses from the answer. So the types hold
/// anonymous records, arrays, strings, ints and bools only, a string may be null, and nothing is an option. A reader
/// treats a missing field as its default: a new field does not bump Version, a changed or removed one does.
/// </remarks>
module Rfs.PreviewProtocol

/// The version of this format, in every answer's protocol field.
[<Literal>]
let Version = 1

/// Answers a ListRequest with a ListAnswer: the previewable components of one file.
[<Literal>]
let ListCommand = "ranvier.preview.list"

/// Answers a GenerateRequest with a GenerateAnswer: the props file of one component.
[<Literal>]
let GenerateCommand = "ranvier.preview.generate"

/// A type a props file needs and cannot write for the user.
type Missing =
    {| path: string
       typeName: string
       reason: string |}

/// A previewable component.
type Component =
    {| // Namespace.Module.name for a value or function, the full name for a type.
       key: string
       label: string
       // "value", "function", "members" or "class".
       // A "function" with no args is a function of unit, called with ().
       shape: string
       at: Rfs.GraphProtocol.Range
       // The props type as the user writes it, or null for unit props.
       propsType: string
       // A props file can be written for it now.
       generatable: bool
       missing: Missing[]
       // Null, or "generic": the component is not previewable as it stands.
       reason: string |}

/// The project a component belongs to.
type Project =
    {| path: string
       name: string
       targetFramework: string
       // "<package id>/<version>" of Ranvier.View, or null when the project does not reference it.
       ranvierView: string
       // The same form for Ranvier.View.WebCore.Hmr, or null.
       hmr: string
       cssBindings: bool |}

type ListRequest =
    {| uri: string
       scope: string |}

type ListAnswer =
    {| protocol: int
       project: Project
       components: Component[] |}

type GenerateRequest =
    {| uri: string
       key: string
       stylesheets: string[] |}

type GenerateAnswer =
    {| protocol: int
       key: string
       // The props file, or null when none was made.
       text: string
       hash: string
       reason: string
       // The configured stylesheets that were not used, and why.
       stylesheets: {| name: string; reason: string |}[] |}
