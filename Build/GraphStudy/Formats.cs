using System.Text;
using System.Text.Json.Nodes;
using static GraphStudy.Study;

namespace GraphStudy;

internal static class Formats
{
    internal static string Quote(string text)
    {
        var s = new StringBuilder("\"");
        foreach (var c in text) s.Append(c switch { '"' => "\\\"", '\\' => "\\\\", '\b' => "\\b", '\f' => "\\f", '\n' => "\\n", '\r' => "\\r", '\t' => "\\t", < ' ' => "\\u" + ((int)c).ToString("x4"), _ => c.ToString() });
        return s.Append('"').ToString();
    }
    internal static string PythonJson(JsonNode n, bool pretty, int depth = 0)
    {
        string List(string open, string close, IEnumerable<string> items)
        {
            var rows = items.ToArray();
            if (rows.Length == 0) return open + close;
            if (!pretty) return open + string.Join(", ", rows) + close;
            var prefix = "\n" + new string(' ', depth + 1);
            return open + prefix + string.Join("," + prefix, rows) + "\n" + new string(' ', depth) + close;
        }
        return n switch
        {
            JsonObject o => List("{", "}", o.Select(p => Quote(p.Key) + ": " + PythonJson(p.Value, pretty, depth + 1))),
            JsonArray a => List("[", "]", a.Select(x => PythonJson(x, pretty, depth + 1))),
            JsonValue v when v.TryGetValue<string>(out var s) => Quote(s),
            _ => Json(n)
        };
    }
    static bool Empty(JsonNode n) => n == null || n is JsonArray { Count: 0 } || n is JsonObject { Count: 0 } || n is JsonValue v && (v.TryGetValue<string>(out var s) && s == "" || v.TryGetValue<bool>(out var b) && !b || v.TryGetValue<int>(out var i) && i == 0);
    static JsonNode Prune(JsonNode n) => n switch
    {
        JsonObject o => new JsonObject(o.Where(p => !Empty(p.Value)).Select(p => KeyValuePair.Create(p.Key, Prune(p.Value)))),
        JsonArray a => new JsonArray(a.Select(Prune).ToArray()),
        _ => n?.DeepClone()
    };
    static string Scalar(string s) => s != "" && !s.Any(c => ":#,[]{}&*!|>'\"%@\u0060?".Contains(c)) && s.Trim() == s && s[0] != '-' ? s : Quote(s);
    static IEnumerable<string> Yaml(JsonObject o, int indent = 0)
    {
        foreach (var (key, n) in o)
        {
            var head = new string(' ', indent * 2) + Scalar(key) + ":";
            if (n is JsonObject child) { yield return head; foreach (var line in Yaml(child, indent + 1)) yield return line; }
            else if (n is JsonArray a && a.FirstOrDefault() is JsonObject)
            {
                yield return head;
                foreach (var item in a)
                {
                    var rows = Yaml(item.AsObject(), indent + 2).ToArray();
                    rows[0] = new string(' ', (indent + 1) * 2) + "- " + rows[0].TrimStart();
                    foreach (var line in rows) yield return line;
                }
            }
            else if (n is JsonArray list) yield return head + " [" + string.Join(", ", list.Select(v => Scalar((string)v))) + "]";
            else yield return head + " " + Scalar(n.ToString());
        }
    }
    static string Toon(JsonNode node)
    {
        var s = node is JsonArray a ? string.Join(";", a.Select(x => (string)x)) : node?.ToString() ?? "";
        return s.Any(c => ",\"\n".Contains(c)) || s != s.Trim() ? Quote(s) : s;
    }
    public static string Encode(Graph g, string codec, bool compact = false)
    {
        bool wakes = codec.EndsWith("-wakes") || codec == "text2";
        var legend = Legends.Legend.Replace("{wakes}", wakes ? Legends.Wakes : "");
        if (codec == "wire-json") return Legends.WireLegend + PythonJson(g.Wire, !compact);
        if (codec == "dot") return Dot(g);
        var files = g.PerFile(wakes, codec == "text2");
        var body = new JsonObject { ["graph"] = g.Counts(), ["files"] = Prune(files) };
        if (codec.StartsWith("lean-json")) return legend + "\n" + PythonJson(body, !compact);
        if (codec == "yaml") return legend + "\n" + string.Join("\n", Yaml(body));
        if (codec == "toon")
        {
            var lines = new List<string> { legend + Legends.TableLegend, "graph: " + Toon(JsonValue.Create(g.Counts())) };
            foreach (var (table, columns) in new (string, string[])[] { ("nodes", ["at", "kind", "label", "flags", "reads"]), ("writes", ["at", "set", "from", "in", "by", "ctx", "flags"]), ("fields", ["at", "field", "holds"]), ("checks", ["at", "code", "verdict", "message", "why"]) })
            {
                var rows = files.SelectMany(p => p.Value.Rows(table).Select(i => (p.Key, i))).ToArray();
                if (rows.Length == 0) continue;
                lines.Add($"{table}[{rows.Length}]{{file,{string.Join(",", columns)}}}:");
                foreach (var (file, item) in rows) lines.Add("  " + string.Join(",", columns.Select(c => Toon(item[c])).Prepend(Toon(JsonValue.Create(file)))));
            }
            return string.Join("\n", lines);
        }
        bool v2 = codec == "text2";
        var output = new List<string> { v2 ? Legends.Text2Legend : legend + Legends.TextLegend, (!v2 && files.Count == 1 ? files.First().Key + ": " : "") + g.Counts() };
        void Section(string title, string key, Func<JsonNode, string> line, Func<JsonNode, bool> keep = null)
        {
            var rows = files.SelectMany(p => p.Value.Rows(key).Where(i => keep == null || keep(i)).Select(i => (p.Key, i))).ToArray();
            if (rows.Length == 0) return;
            output.Add(title + ":");
            string last = null;
            foreach (var (file, item) in rows)
            {
                if (files.Count > 1 && last != file) { output.Add("  " + file); last = file; }
                output.Add((files.Count > 1 ? "    " : "  ") + line(item));
            }
        }
        string Value(JsonNode n, string k, string prefix, string join = ", ")
        {
            string s = n[k] is JsonArray a ? string.Join(join, a.Select(x => (string)x)) : n.S(k);
            return s == "" ? "" : prefix + s;
        }
        string Check(JsonNode n) => n.S("at") + " " + n.S("code") + " " + n.S("verdict") + ": " + n.S("message") + Value(n, "why", v2 ? "; why: " : " why: ");
        Section("violated", "checks", Check, n => n.S("verdict") == "violated");
        Section("nodes", "nodes", n => n.S("at") + " " + n.S("kind") + " " + n.S("label") + Value(n, "flags", " ", " ") + Value(n, "reads", v2 ? "; reads " : " <- "));
        Section("writes", "writes", n => n.S("at") + " set " + string.Join(", ", n.Strings("set")) + Value(n, "from", v2 ? "; from " : " from ") + Value(n, "in", v2 ? "; in " : " in ") + Value(n, "by", v2 ? "; by " : " by ") +
            (v2 ? "; ctx " : " [") + string.Join(", ", n.Strings("ctx")) + (v2 ? "" : "]") + Value(n, "flags", v2 ? "; " : " ", " ") + Value(n, "wakes", v2 ? "; wakes " : " -> "));
        Section("fields", "fields", n => n.S("at") + " field " + n.S("field") + (v2 ? "; holds " : " holds ") + string.Join(", ", n.Strings("holds")));
        Section("checks", "checks", Check, n => n.S("verdict") != "violated");
        return string.Join("\n", output);
    }
    static string Dot(Graph g)
    {
        var lines = new List<string> { Legends.DotLegend + "." + Legends.DotChecks, "digraph ranvier {", "  label=" + Quote(g.Counts()) + ";" };
        string Id(string id) => Quote(g.Canon(id));
        foreach (var n in g.Nodes)
        {
            var attrs = new List<string> { "kind=" + n.S("kind"), "at=" + Quote(g.FileOf(n) + ":" + Graph.Pos(n)) };
            var flags = string.Join(" ", Graph.Flags(n, false)); if (flags != "") attrs.Add("flags=" + Quote(flags));
            lines.Add($"  {Id(n.S("id"))} [{string.Join(", ", attrs)}];");
        }
        foreach (var r in g.Wire.Rows("reads")) if (g.Index.ContainsKey(r.S("source")) && g.Index.ContainsKey(r.S("reader")))
            lines.Add($"  {Id(r.S("source"))} -> {Id(r.S("reader"))}" + (r.Flag("must") ? "" : " [style=dashed]") + ";");
        foreach (var x in g.Writes)
        {
            var wid = Quote("set@" + g.FileOf(x) + ":" + Graph.Pos(x));
            var attrs = new List<string> { "shape=box", "ctx=" + Quote(string.Join(" ", Graph.Contexts(x))) };
            if (x.S("definition") != "") attrs.Add("in=" + Quote(x.S("definition")));
            if (g.Index.ContainsKey(x.S("writer"))) attrs.Add("by=" + Id(x.S("writer")));
            var flags = string.Join(" ", Graph.Flags(x, true)); if (flags != "") attrs.Add("flags=" + Quote(flags));
            var checks = g.Hazards.Where(h => h.S("write") == x.S("id")).Select(h => h.S("code") + " " + h.S("verdict") + ": " + h.S("message") + (h.S("why") == "" ? "" : " (" + h.S("why") + ")")).ToArray();
            if (checks.Length != 0) attrs.Add("checks=" + Quote(string.Join(" | ", checks)));
            lines.Add($"  {wid} [{string.Join(", ", attrs)}];");
            foreach (var t in x.Strings("targets").Where(g.Index.ContainsKey)) lines.Add($"  {wid} -> {Id(t)} [label=set];");
            foreach (var t in x.Strings("valueReads").Where(g.Index.ContainsKey)) lines.Add($"  {Id(t)} -> {wid} [label=from];");
        }
        foreach (var x in g.Wire.Rows("fields"))
            foreach (var t in x.Strings("nodes").Where(g.Index.ContainsKey))
                lines.Add($"  {Quote(x.S("holder") + "." + x.S("field"))} -> {Id(t)} [label=holds];");
        lines.Add("}"); return string.Join("\n", lines);
    }
}
