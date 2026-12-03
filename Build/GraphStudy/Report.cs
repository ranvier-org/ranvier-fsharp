using System.Globalization;
using System.Text.Json.Nodes;

namespace GraphStudy;

public static partial class Study
{
    public static void Report(string directory)
    {
        var culture = CultureInfo.InvariantCulture;
        var scores = Read(Path.Combine(directory, "scores.json"));
        var split = scores["split"].AsObject();
        var excluded = (Environment.GetEnvironmentVariable("EXCLUDE") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
        bool Include(string key) => !excluded.Any(key.Contains);
        void Row(string label, IEnumerable<string> values) => Console.WriteLine("| " + label + " | " + string.Join(" | ", values) + " |");
        void Heading(string title, string label, IEnumerable<string> columns)
        {
            Console.WriteLine("### " + title + "\n");
            var cols = columns.ToArray();
            Row(label, cols);
            Console.WriteLine("|---|" + string.Concat(Enumerable.Repeat("---:|", cols.Length)));
        }
        string Int(JsonNode number) => ((long)number).ToString("N0", culture);
        string Fixed(JsonNode number) => (double.Parse(number.ToString(), culture)).ToString("F2", culture);
        Heading("Size (o200k tokens of what a tool would return, legend included)", "codec", Graphs.Append("vs text-wakes, large"));
        var sizes = Graphs.ToDictionary(g => g, g => Read(Path.Combine(directory, "enc", g + ".sizes.json")));
        foreach (var c in Codecs)
            Row(c, Graphs.Select(g => Int(sizes[g][c]["o200k"])).Append(((double)sizes["large"][c]["o200k"] / (double)sizes["large"]["text-wakes"]["o200k"]).ToString("F2", culture) + "x"));
        Console.WriteLine();
        var models = split.Select(p => p.Key).Where(Include).Select(k => k.Split('/')[0]).Distinct().Order(StringComparer.Ordinal);
        var columns = (from model in models from size in new[] { "small", "large" } where split.Any(k => k.Key.StartsWith(model + "/", StringComparison.Ordinal) && k.Key.EndsWith("/" + size, StringComparison.Ordinal)) select (model, size)).ToArray();
        Heading("Accuracy (exact-match share; n questions)", "codec", columns.Select(c => c.model + " " + c.size));
        foreach (var c in Codecs) Row(c, columns.Select(col => split[$"{col.model}/{c}/{col.size}"] is JsonNode n ? $"{Fixed(n["exact"])} ({n["n"]})" : ""));
        Console.WriteLine();
        var present = Codecs.Where(c => scores["qwen3.5-9b/" + c] != null).ToArray();
        var kinds = present.SelectMany(c => scores["qwen3.5-9b/" + c]["by_kind"].AsObject().Select(k => k.Key)).Distinct().Order(StringComparer.Ordinal);
        Heading("qwen3.5-9b by question kind, all graphs (exact-match share)", "kind", present);
        foreach (var k in kinds) Row(k, present.Select(c => scores["qwen3.5-9b/" + c]["by_kind"][k] is JsonNode n ? Fixed(n) : "nan"));
        Console.WriteLine();
        var usage = Read(Path.Combine(directory, "claude-usage.json")).AsObject();
        var runs = usage.Select(p => p.Key).Where(k => k != "note").ToArray();
        Heading("Claude-side totals per run (subagent tokens, tool calls, seconds)", "codec", runs);
        foreach (var c in Codecs) Row(c, runs.Select(r => usage[r][c] is JsonArray a ? $"{Int(a[0])} / {a[1]} / {((double)a[2] / 1000).ToString("F0", culture)}" : ""));
        Console.WriteLine();
        var counts = new Dictionary<(string model, string graph, string codec), JsonNode>();
        foreach (var line in File.ReadLines(Path.Combine(directory, "local-meta.jsonl")))
        {
            var m = JsonNode.Parse(line);
            if (Include(m.S("model"))) counts[(m.S("model"), m.S("graph"), m.S("codec"))] = m["prompt_tokens"];
        }
        var keys = counts.Keys.Select(k => (k.model, k.graph)).Distinct().OrderBy(k => k.model, StringComparer.Ordinal).ThenBy(k => k.graph, StringComparer.Ordinal).ToArray();
        Heading("Local prompt tokens (the model's own tokenizer, questions included)", "codec", keys.Select(k => k.model + " " + k.graph));
        foreach (var c in Codecs) Row(c, keys.Select(k => counts.TryGetValue((k.model, k.graph, c), out var n) && n != null && (long)n != 0 ? Int(n) : ""));
    }
}
