using Rfs.Lsp;
using Rfs.Projects;
using Rfs.Checker;

var sampleProj = Path.GetFullPath(args[0]);
var sampleFile = Path.Combine(Path.GetDirectoryName(sampleProj)!, "Lib.fs");

var pos = new Position(0, 3);
if (Document.offsetOf("abcdef", pos) != 3)
    throw new Exception("Rfs.Lsp Document.offsetOf failed from C#");

var spec = await ProjectSpecModule.load(sampleProj);
using var host = GraphHost.Start("csharp-consumer");
using var graph = await ProjectGraph.Create(host, spec);
var (_, diags) = await graph.SettledDiagnostics(sampleFile);
if (diags.Length != 0)
    throw new Exception($"Expected 0 diagnostics from C# consumer, got {diags.Length}");

Console.WriteLine("OK: CSharpConsumer resolved FSharp.Core + FSharp.Compiler.Service + Ranvier.FSharp.Checker cleanly.");
