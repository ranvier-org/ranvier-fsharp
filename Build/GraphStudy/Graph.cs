using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static GraphStudy.Study;

namespace GraphStudy;

internal sealed class Graph
{
    public JsonNode Wire { get; }
    public string Root { get; }
    public JsonNode[] Nodes { get; }
    public JsonNode[] Writes { get; }
    public JsonNode[] Hazards { get; }
    public Dictionary<string, JsonNode> Index { get; }
    public ILookup<string, JsonNode> Readers { get; }
    public ILookup<string, JsonNode> Sources { get; }
    private readonly ILookup<(string, string), JsonNode> names;
    internal static readonly HashSet<string> Computations = ["memo", "effect", "async", "boundary", "binding"];
    private static readonly (string, string)[] NodeFlags = [("many", "many"), ("escapes", "escapes"), ("unknownReaders", "unseen-readers"), ("readsUnknown", "reads-unknown"), ("customComparer", "custom-eq"), ("createdAtInit", "at-init")];
    private static readonly (string, string)[] WriteFlags = [("mayRepeat", "repeats"), ("mayRunUnseen", "unseen"), ("posted", "posted")];
    public Graph(JsonNode wire, string root)
    {
        Wire = wire; Root = root.TrimEnd('\\') + "\\";
        Nodes = wire.Rows("nodes").ToArray(); Writes = wire.Rows("writes").ToArray(); Hazards = wire.Rows("hazards").ToArray();
        Index = Nodes.ToDictionary(n => n.S("id"));
        Readers = wire.Rows("reads").ToLookup(r => r.S("source"));
        Sources = wire.Rows("reads").ToLookup(r => r.S("reader"));
        names = Nodes.ToLookup(n => (FileOf(n), n.S("label")));
    }
    public static Graph Load(string graph, string root, string scope = null)
    {
        var data = Read(graph);
        if (root == "-") return new Graph(data["workspace"], @"C:\src\");
        string fake = @"C:\src\" + Path.GetFileName(Path.TrimEndingDirectorySeparator(root)) + "\\";
        var w = string.IsNullOrEmpty(scope) ? data["workspace"] : data["files"].AsObject().First(p => p.Key.EndsWith(scope, StringComparison.Ordinal)).Value;
        return new Graph(Rewrite(w, Path.GetFullPath(root) + "\\", fake), fake);
    }
    public string FileOf(JsonNode n)
    {
        var file = n["at"].S("file");
        return (file.StartsWith(Root, StringComparison.OrdinalIgnoreCase) ? file[Root.Length..] : file).Replace('\\', '/');
    }
    public static int Line(JsonNode n) => (int)n["at"]["line"];
    public static int Column(JsonNode n) => (int)n["at"]["column"] + 1;
    public static string Pos(JsonNode n) => Line(n) + ":" + Column(n);
    public string Canon(string id)
    {
        var n = Index[id];
        return n.S("label") + "@" + FileOf(n) + ":" + Line(n);
    }
    public string Handle(string id, string from = null, bool v2 = false)
    {
        if (!Index.TryGetValue(id, out var n)) return "?";
        var file = FileOf(n); var label = n.S("label");
        var m = v2 ? Regex.Match(label, @"^(\w+) at line \d+$") : Match.Empty;
        var shown = m.Success ? m.Groups[1].Value : label;
        if (from != null && from != file) return shown + "@" + file + ":" + Line(n);
        return m.Success || names[(file, label)].Count() > 1 ? shown + "@" + Line(n) : label;
    }
    public IEnumerable<string> Wakes(JsonNode write)
    {
        var pending = new Queue<string>(write.Strings("targets"));
        var seen = pending.ToHashSet();
        while (pending.TryDequeue(out var source))
            foreach (var edge in Readers[source])
            {
                var reader = edge.S("reader");
                if (!seen.Add(reader)) continue;
                pending.Enqueue(reader);
                if (Index.TryGetValue(reader, out var n) && Computations.Contains(n.S("kind"))) yield return reader;
            }
    }
    internal static IEnumerable<string> Flags(JsonNode n, bool write) => (write ? WriteFlags : NodeFlags).Where(f => n.Flag(f.Item1)).Select(f => f.Item2);
    internal static string[] Contexts(JsonNode n) => n.Strings("contexts").Select(c => c == "top level" ? "top" : c).ToArray();
    public string Counts()
    {
        var h = Hazards.ToLookup(x => x.S("verdict"));
        return $"{Wire.S("scope")} of {string.Join(", ", Wire.Rows("projects").Select(p => p.S("name")))}: {Nodes.Length} nodes, {Writes.Length} writes, {Wire.Rows("fields").Count()} fields; checks {h["violated"].Count()} violated, {h["unknown"].Count()} unknown, {h["proven"].Count()} proven";
    }
    public JsonObject PerFile(bool wakes, bool v2 = false)
    {
        var result = new JsonObject();
        foreach (var file in Nodes.Concat(Writes).Concat(Wire.Rows("fields")).Concat(Hazards).Select(FileOf).Distinct().Order(StringComparer.Ordinal))
            result[file] = new JsonObject { ["nodes"] = new JsonArray(), ["writes"] = new JsonArray(), ["fields"] = new JsonArray(), ["checks"] = new JsonArray() };
        void Add(JsonNode n, string key, JsonObject item) => result[FileOf(n)][key].AsArray().Add((JsonNode)item);
        IEnumerable<JsonNode> Ordered(IEnumerable<JsonNode> rows) => rows.OrderBy(Line).ThenBy(Column);
        foreach (var n in Ordered(Nodes))
        {
            var f = FileOf(n); var id = n.S("id");
            Add(n, "nodes", new JsonObject
            {
                ["at"] = Pos(n),
                ["kind"] = n.S("kind"),
                ["label"] = Handle(id, null, v2),
                ["flags"] = Arr(Flags(n, false)),
                ["reads"] = Arr(Sources[id].Select(r => Handle(r.S("source"), f, v2) + (r.Flag("must") ? "" : "?")))
            });
        }
        foreach (var x in Ordered(Writes))
        {
            var f = FileOf(x);
            JsonArray Handles(string key, string unknown) => Arr(x.Strings(key).Select(t => Handle(t, f, v2)).Concat(x.Flag(unknown) ? ["?"] : Array.Empty<string>()));
            var item = new JsonObject
            {
                ["at"] = Pos(x),
                ["set"] = Handles("targets", "targetUnknown"),
                ["from"] = Handles("valueReads", "valueOpaque"),
                ["in"] = x["definition"]?.DeepClone(),
                ["by"] = x.S("writer") == "" ? null : Handle(x.S("writer"), f, v2),
                ["ctx"] = Arr(Contexts(x)),
                ["flags"] = Arr(Flags(x, true))
            };
            if (wakes) item["wakes"] = Arr(Wakes(x).Select(t => Handle(t, f, v2)));
            Add(x, "writes", item);
        }
        foreach (var x in Ordered(Wire.Rows("fields")))
        {
            var holds = x.Strings("nodes").Select(t => Handle(t, FileOf(x), v2)).Concat(x.Flag("unknown") ? ["?"] : Array.Empty<string>());
            Add(x, "fields", new JsonObject { ["at"] = Pos(x), ["field"] = x.S("holder") + "." + x.S("field"), ["holds"] = Arr(holds) });
        }
        var verdicts = new[] { "violated", "unknown", "proven" };
        foreach (var h in Hazards.OrderBy(x => Array.IndexOf(verdicts, x.S("verdict"))).ThenBy(Line).ThenBy(Column).ThenBy(x => x.S("code"), StringComparer.Ordinal))
        {
            var item = new JsonObject { ["at"] = Pos(h) };
            foreach (var k in new[] { "code", "verdict", "message", "why" }) item[k] = h[k]?.DeepClone();
            Add(h, "checks", item);
        }
        return result;
    }
}
