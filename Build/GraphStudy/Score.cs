using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace GraphStudy;

public static partial class Study
{
    private sealed record Grade(string Model, string Codec, string Graph, string Kind, bool Exact, double F1);
    private static HashSet<string> Normalize(IEnumerable<JsonNode> values, string kind, Graph g)
    {
        var result = new HashSet<string>();
        foreach (var value in values)
        {
            var s = (value?.ToString() ?? "None").Trim().Trim((char)96).Trim();
            string normalized = s.ToLowerInvariant();
            if (kind == "write")
            {
                var m = Regex.Match(s, @"([^\\/:@\s]+\.fsi?)\s*:\s*(\d+)");
                if (m.Success) normalized = m.Groups[1].Value.ToLowerInvariant() + ":" + m.Groups[2].Value;
            }
            else if (kind == "check")
            {
                var m = Regex.Match(s, @"(RVR\d+)\D+?([^\\/:@\s]+\.fsi?)\s*:\s*(\d+)");
                normalized = m.Success ? m.Groups[1].Value + " " + m.Groups[2].Value.ToLowerInvariant() + ":" + m.Groups[3].Value : s;
            }
            else if (kind != "word")
            {
                var m = Regex.Match(s, @"^(.*?)@.*?([^\\/:@\s]+\.fsi?)\s*:\s*(\d+)");
                JsonNode hit = null;
                if (m.Success)
                {
                    var at = g.Nodes.Where(n => Questions.Shown(n).Equals(m.Groups[2].Value, StringComparison.OrdinalIgnoreCase) && Graph.Line(n) == int.Parse(m.Groups[3].Value)).ToArray();
                    hit = at.FirstOrDefault(n => n.S("label") == m.Groups[1].Value.Trim()) ?? (at.Length == 1 ? at[0] : null);
                }
                else
                {
                    var labels = g.Nodes.Where(n => n.S("label") == s).Take(2).ToArray();
                    if (labels.Length == 1) hit = labels[0];
                }
                normalized = hit == null ? "?" + normalized : g.Canon(hit.S("id")).ToLowerInvariant();
            }
            result.Add(normalized);
        }
        return result;
    }
    private static double F1(HashSet<string> got, HashSet<string> want) =>
        got.Count + want.Count == 0 ? 1 : 2.0 * got.Intersect(want).Count() / (got.Count + want.Count);
    public static void Score(string directory)
    {
        var grades = new List<Grade>(); var errors = new List<string>(); var ansDir = Path.Combine(directory, "ans");
        var paths = Directory.Exists(ansDir) ? Directory.EnumerateFiles(ansDir, "*.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal) : Enumerable.Empty<string>();
        foreach (var path in paths)
        {
            var parts = Path.GetRelativePath(ansDir, path).Split(Path.DirectorySeparatorChar);
            if (parts.Length != 3) continue;
            var model = parts[0]; var name = parts[1]; var codec = Path.GetFileNameWithoutExtension(parts[2]);
            var d = Read(Path.Combine(directory, "graphs.json"))[name];
            var graph = Graph.Load(d.S("graph"), d.S("root"), d.S("scope"));
            var key = Read(Path.Combine(directory, "q", name + ".key.json")).AsArray();
            JsonNode answers;
            try { answers = Read(path); } catch (JsonException e) { Console.WriteLine($"unreadable {path} {e.Message}"); continue; }
            foreach (var q in key)
            {
                string id = q.S("id"); var answer = answers[id];
                IEnumerable<JsonNode> items = answer is JsonArray a ? a : answers.AsObject().ContainsKey(id) ? [answer] : [];
                var got = Normalize(items, q.S("akind"), graph);
                var want = q.Strings("answer").Select(s => q.S("akind") == "check" ? Regex.Replace(s, @"(RVR\d+) (.+)", m => m.Groups[1].Value + " " + m.Groups[2].Value.ToLowerInvariant()) : s.ToLowerInvariant()).ToHashSet();
                bool exact = got.SetEquals(want); double f1 = F1(got, want);
                if (q.S("kind") == "wakes")
                {
                    var narrow = graph.Nodes.Where(n => n.S("kind") is "memo" or "effect").Select(n => graph.Canon(n.S("id")).ToLowerInvariant()).Where(want.Contains).ToHashSet();
                    exact |= got.SetEquals(narrow); f1 = Math.Max(f1, F1(got, narrow));
                }
                grades.Add(new(model, codec, name, q.S("kind"), exact, f1));
                string Repr(IEnumerable<string> s) => "[" + string.Join(", ", s.Order(StringComparer.Ordinal).Select(x => "'" + x.Replace("\\", "\\\\").Replace("'", "\\'") + "'")) + "]";
                if (!exact) errors.Add($"{model} {name} {codec} {id} {q.S("kind")}: want {Repr(want)} got {Repr(got)}");
            }
        }
        File.WriteAllText(Path.Combine(directory, "score-detail.txt"), string.Join("\n", errors));
        var table = new JsonObject();
        var split = new JsonObject(); var kinds = new JsonObject();
        foreach (var group in grades.GroupBy(r => r.Model + "/" + r.Codec).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            double exact = group.Average(r => r.Exact ? 1.0 : 0), f1 = group.Average(r => r.F1);
            var byKind = new JsonObject();
            foreach (var k in group.GroupBy(r => r.Kind).OrderBy(g => g.Key, StringComparer.Ordinal)) byKind[k.Key] = k.Average(r => r.Exact ? 1.0 : 0);
            table[group.Key] = new JsonObject { ["n"] = group.Count(), ["exact"] = exact, ["f1"] = f1, ["by_kind"] = byKind };
            Console.WriteLine($"{group.Key} n={group.Count()} exact={exact:F2} f1={f1:F2}");
            foreach (var s in group.GroupBy(r => r.Graph == "large" ? "large" : "small").OrderBy(g => g.Key, StringComparer.Ordinal))
                split[group.Key + "/" + s.Key] = new JsonObject { ["n"] = s.Count(), ["exact"] = Math.Round(s.Average(r => r.Exact ? 1.0 : 0), 3), ["f1"] = Math.Round(s.Average(r => r.F1), 3) };
        }
        foreach (var k in grades.Where(r => r.Graph == "large").GroupBy(r => r.Codec + "/" + r.Kind).OrderBy(g => g.Key, StringComparer.Ordinal))
            kinds[k.Key] = Math.Round(k.Average(r => r.Exact ? 1.0 : 0), 2);
        table["split"] = split; table["large_by_kind"] = kinds;
        Save(Path.Combine(directory, "scores.json"), table);
    }
}
