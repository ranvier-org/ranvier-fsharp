using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GraphStudy;

public static partial class Study
{
    internal static readonly string[] Graphs = ["reactiveapp", "astro", "workbench", "large"];
    internal static readonly string[] Codecs = ["text2", "text-wakes", "text", "toon", "yaml", "lean-json-wakes", "lean-json", "dot", "wire-json"];
    internal static JsonNode Read(string path) => JsonNode.Parse(File.ReadAllText(path));
    internal static string S(this JsonNode value, string key) => (string)value[key] ?? "";
    internal static IEnumerable<JsonNode> Rows(this JsonNode n, string key) => n[key]?.AsArray() ?? [];
    internal static string[] Strings(this JsonNode n, string key) => n.Rows(key).Select(x => (string)x).ToArray();
    internal static bool Flag(this JsonNode n, string key) => (bool?)n[key] == true;
    internal static JsonArray Arr(IEnumerable<string> values) => new(values.Select(x => (JsonNode)JsonValue.Create(x)).ToArray());
    internal static string Json(JsonNode node, bool pretty = false)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = pretty,
            IndentSize = 1,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            NewLine = "\n"
        })) { if (node == null) writer.WriteNullValue(); else node.WriteTo(writer); }
        return Encoding.UTF8.GetString(stream.ToArray());
    }
    internal static void Save(string path, JsonNode value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
        File.WriteAllText(path, Json(value, true));
    }
    internal static JsonNode Rewrite(JsonNode n, string before, string after)
    {
        if (n is JsonValue v && v.TryGetValue<string>(out var s)) return JsonValue.Create(s.Replace(before, after));
        if (n is JsonArray a) return new JsonArray(a.Select(x => Rewrite(x, before, after)).ToArray());
        if (n is JsonObject o) return new JsonObject(o.Select(p => KeyValuePair.Create(p.Key, Rewrite(p.Value, before, after))));
        return n?.DeepClone();
    }
    public static void Merge(string directory)
    {
        JsonNode merged = null;
        foreach (var (graph, root) in new[] { ("reactiveapp", "ReactiveApp"), ("astro", "AstroShowcase"), ("workbench", "AnimationWorkbench") })
        {
            var path = Path.GetFullPath(Path.Combine(directory, "roots", root));
            var part = Rewrite(Read(Path.Combine(directory, "graph-" + graph + ".json"))["workspace"], path + "\\", @"C:\src\" + root + "\\");
            if (merged == null) { merged = part; continue; }
            foreach (var key in new[] { "projects", "nodes", "reads", "writes", "fields", "hazards" })
                foreach (var item in part.Rows(key)) merged[key].AsArray().Add(item.DeepClone());
            merged["complete"] = merged.Flag("complete") && part.Flag("complete");
        }
        merged["totalNodes"] = merged.Rows("nodes").Count();
        Save(Path.Combine(directory, "graph-large.json"), new JsonObject { ["workspace"] = merged, ["files"] = new JsonObject() });
        Console.WriteLine($"{merged["totalNodes"]} nodes, {merged.Rows("writes").Count()} writes, {merged.Rows("hazards").Count()} hazards");
    }
    public static void Local(string directory, string model, string name, string graphs, string codecs, int context)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        foreach (var graph in graphs.Split(','))
        {
            var questions = Read(Path.Combine(directory, "q", graph + ".json"));
            foreach (var codec in codecs.Split(','))
            {
                var path = Path.Combine(directory, "ans", name, graph, codec + ".json");
                if (File.Exists(path)) continue;
                var enc = File.ReadAllText(Path.Combine(directory, "enc", graph, codec + ".txt"));
                var prompt = enc + "\n\n---\nAnswer these questions about the graph above, from the text alone. " + questions.S("conventions") +
                    " Reply with one JSON object mapping each question id to its answer list.\n\n" +
                    string.Join("\n", questions.Rows("questions").Select(q => q.S("id") + ": " + q.S("question")));
                var request = new JsonObject
                {
                    ["model"] = model,
                    ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = prompt }),
                    ["stream"] = false,
                    ["format"] = "json",
                    ["think"] = false,
                    ["options"] = new JsonObject { ["num_ctx"] = context, ["temperature"] = 0, ["num_predict"] = 4096 }
                };
                var timer = Stopwatch.StartNew();
                JsonNode result;
                try
                {
                    using var response = client.PostAsync("http://localhost:11434/api/chat", new StringContent(Json(request), Encoding.UTF8, "application/json")).GetAwaiter().GetResult();
                    response.EnsureSuccessStatusCode();
                    result = JsonNode.Parse(response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
                }
                catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException)
                {
                    Console.WriteLine($"{graph} {codec} failed {e.Message}"); continue;
                }
                var content = result["message"].S("content");
                JsonNode answer;
                try { answer = JsonNode.Parse(content); } catch (JsonException) { answer = new JsonObject { ["_raw"] = content }; }
                Save(path, answer);
                var meta = new JsonObject
                {
                    ["model"] = name,
                    ["graph"] = graph,
                    ["codec"] = codec,
                    ["prompt_tokens"] = result["prompt_eval_count"]?.DeepClone(),
                    ["output_tokens"] = result["eval_count"]?.DeepClone(),
                    ["seconds"] = Math.Round(timer.Elapsed.TotalSeconds, 1)
                };
                File.AppendAllText(Path.Combine(directory, "local-meta.jsonl"), Json(meta) + "\n");
                Console.WriteLine(Json(meta));
            }
        }
    }
}
