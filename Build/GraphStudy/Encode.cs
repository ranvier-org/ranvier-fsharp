using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace GraphStudy;

public static partial class Study
{
    private static int[] TokenCounts(IEnumerable<string> texts)
    {
        // The reference tokenizer owns the vocabulary, BPE merge rules and special-token handling.
        var start = new ProcessStartInfo(OperatingSystem.IsWindows() ? "python" : "python3")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8
        };
        start.ArgumentList.Add("-I");
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("import sys,json,tiktoken; enc=tiktoken.get_encoding('o200k_base'); print(json.dumps([len(enc.encode(s)) for s in json.load(sys.stdin.buffer)]))");
        using var process = Process.Start(start);
        process.StandardInput.Write(Json(Arr(texts))); process.StandardInput.Close();
        var counts = process.StandardOutput.ReadToEnd(); process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException("tiktoken failed to count study tokens");
        return JsonNode.Parse(counts).AsArray().Select(x => (int)x).ToArray();
    }
    public static void Encode(string directory, string path, string root, string name, string scope)
    {
        var graph = Graph.Load(path, root, scope);
        var enc = Path.Combine(directory, "enc", name);
        Directory.CreateDirectory(enc);
        var texts = new List<string>();
        string[] order = ["wire-json", "lean-json", "lean-json-wakes", "yaml", "toon", "text", "text-wakes", "dot", "text2"];
        var sizes = new JsonObject();
        foreach (var codec in order)
        {
            var body = Formats.Encode(graph, codec);
            File.WriteAllText(Path.Combine(enc, codec + ".txt"), body);
            var mini = codec.Contains("json") ? Formats.Encode(graph, codec, true) : body;
            texts.AddRange([mini, mini[(mini.IndexOf('\n') + 1)..], body]);
            sizes[codec] = new JsonObject { ["chars"] = mini.EnumerateRunes().Count(), ["lines"] = body.Count(c => c == '\n') + 1 };
        }
        var counts = TokenCounts(texts);
        for (int i = 0; i < order.Length; i++)
        {
            var codec = order[i]; var size = sizes[codec];
            size["o200k"] = counts[i * 3]; size["o200k_payload"] = counts[i * 3 + 1]; size["o200k_as_read"] = counts[i * 3 + 2];
        }
        var questions = Questions.Generate(graph, root == "-");
        var publicQuestions = new JsonArray(questions.Select(q => (JsonNode)new JsonObject { ["id"] = q.S("id"), ["question"] = q.S("text") }).ToArray());
        var qdir = Path.Combine(directory, "q");
        Save(Path.Combine(qdir, name + ".json"), new JsonObject { ["conventions"] = Legends.Conventions, ["questions"] = publicQuestions });
        Save(Path.Combine(qdir, name + ".key.json"), questions);
        Save(Path.Combine(directory, "enc", name + ".sizes.json"), sizes);
        var indexPath = Path.Combine(directory, "graphs.json"); var index = File.Exists(indexPath) ? Read(indexPath) : new JsonObject();
        index[name] = new JsonObject { ["graph"] = path, ["root"] = root, ["scope"] = string.IsNullOrEmpty(scope) ? null : scope };
        Save(indexPath, index);
        Console.WriteLine($"{name} {graph.Counts()} {questions.Count} questions");
        foreach (var (codec, s) in sizes) Console.WriteLine($"  {codec,-16} {s["chars"],7} chars {s["o200k"],6} o200k tokens ({s["o200k_payload"]} payload)");
    }
}
