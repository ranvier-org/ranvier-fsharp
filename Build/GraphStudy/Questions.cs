using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static GraphStudy.Study;
using static GraphStudy.Graph;

namespace GraphStudy;

internal static class Questions
{
    public static string Shown(JsonNode n) => n["at"].S("file").Replace('\\', '/').Split('/')[^1];
    public static string Location(JsonNode n) => Shown(n).ToLowerInvariant() + ":" + Line(n);
    public static JsonArray Generate(Graph g, bool hard)
    {
        var result = new JsonArray(); var used = new HashSet<string>(); var rng = new Sampling(7);
        var ns = g.Nodes; var ws = g.Writes; var hs = g.Hazards; var ids = ns.Select(n => n.S("id")).ToArray();
        T[] Pick<T>(IEnumerable<T> items, int n) => rng.Pick(items, n);
        IEnumerable<T> Or<T>(IEnumerable<T> items, IEnumerable<T> fallback) => items.Any() ? items : fallback;
        string Subject(string id) { var n = g.Index[id]; return $"\u0060{n.S("label")}\u0060 ({Shown(n)} line {Line(n)})"; }
        string Write(JsonNode w)
        {
            var same = ws.Count(x => x["at"].S("file") == w["at"].S("file") && Line(x) == Line(w));
            return $"the write at {Shown(w)} line {Line(w)}" + (same > 1 ? $", column {Column(w)}" : "");
        }
        void Add(string kind, string text, IEnumerable<string> answer, string type)
        {
            if (used.Add(text)) result.Add((JsonNode)new JsonObject { ["id"] = "q" + (result.Count + 1), ["kind"] = kind, ["text"] = text, ["answer"] = Arr(answer.Distinct().Order(StringComparer.Ordinal)), ["akind"] = type });
        }
        IEnumerable<string> Canon(IEnumerable<string> values) => values.Where(g.Index.ContainsKey).Select(g.Canon);
        void Readers(string i) => Add("readers", $"Which nodes read {Subject(i)} directly?", Canon(g.Readers[i].Select(r => r.S("reader"))), "node");
        void Wakes(JsonNode w) => Add("wakes", $"Which memos and effects run again, directly or through memos, after {Write(w)} runs?", Canon(g.Wakes(w)), "node");
        HashSet<string> Dependencies(string id)
        {
            var seen = new HashSet<string> { id }; var pending = new Stack<string>(); pending.Push(id); var found = new HashSet<string>();
            while (pending.TryPop(out var cur)) foreach (var edge in g.Sources[cur])
            {
                var s = edge.S("source"); if (!seen.Add(s) || !g.Index.TryGetValue(s, out var n)) continue;
                if (n.S("kind") is "signal" or "editable") found.Add(s); else pending.Push(s);
            }
            return found;
        }
        void Deps(string i) => Add("deps", $"Which signals does {Subject(i)} depend on, directly or through memos?", Canon(Dependencies(i)), "node");
        var locations = ns.ToLookup(n => (n["at"].S("file"), Line(n)));
        foreach (var n in Pick(ns.Where(n => locations[(n["at"].S("file"), Line(n))].Count() == 1), 2))
            Add("kind-at", $"What kind of node is created at {Shown(n)} line {Line(n)}?", [n.S("kind")], "word");
        foreach (var n in Pick(ns.Where(n => !Regex.IsMatch(n.S("label"), @"^\w+ at line \d+$")), 2))
            Add("find", $"Where is every node labelled \u0060{n.S("label")}\u0060 created? Answer each as File.fs:line.", ns.Where(m => m.S("label") == n.S("label")).Select(Location), "write");
        foreach (var i in Pick(ids.Where(g.Readers.Contains), 2)) Readers(i);
        foreach (var i in Pick(Or(ids.Where(i => g.Sources[i].Count() >= 2), ids.Where(g.Sources.Contains)), 2))
            Add("sources", $"Which nodes does {Subject(i)} read directly, on every run or on some runs?", Canon(g.Sources[i].Select(r => r.S("source"))), "node");
        foreach (var i in Pick(ids.Where(i => g.Sources[i].Any(r => !r.Flag("must"))), 1))
            Add("some-runs", $"Which of the reads of {Subject(i)} happen on some runs only? Name the nodes it reads that way.", Canon(g.Sources[i].Where(r => !r.Flag("must")).Select(r => r.S("source"))), "node");
        var targets = ws.SelectMany(w => w.Strings("targets").Select(t => (t, w))).ToLookup(p => p.t, p => p.w);
        foreach (var t in Pick(Or(targets.Where(p => g.Index.ContainsKey(p.Key) && p.Count() >= 2), targets), 2))
            Add("writes-to", $"List every write to {Subject(t.Key)}, as File.fs:line.", t.Select(Location), "write");
        foreach (var w in Pick(ws.Where(w => g.Wakes(w).Count() >= 2), 2).Concat(Pick(ws.Where(w => g.Wakes(w).Count() == 1), 1))) Wakes(w);
        var through = ids.Where(i => Computations.Contains(g.Index[i].S("kind")) && g.Sources[i].Any(r => g.Index.TryGetValue(r.S("source"), out var n) && n.S("kind") == "memo"));
        foreach (var i in Pick(Or(through, ids.Where(i => Dependencies(i).Count > 0)), 2)) Deps(i);
        if (hs.Length > 0)
        {
            Add("violated", "List every violated hazard check, as CODE File.fs:line.", hs.Where(h => h.S("verdict") == "violated").Select(h => h.S("code") + " " + Location(h)), "check");
            var checks = hs.ToLookup(h => (h.S("write"), h.S("code")));
            foreach (var v in new[] { "unknown", "proven", "violated" })
                foreach (var h in Pick(hs.Where(h => h.S("verdict") == v && checks[(h.S("write"), h.S("code"))].Count() == 1), 1))
                {
                    var x = ws.First(w => w.S("id") == h.S("write"));
                    Add("verdict", $"What is the verdict of the {h.S("code")} check on {Write(x)}? One word.", [v], "word");
                }
        }
        foreach (var w in Pick(Or(ws.Where(w => w.Rows("contexts").Count() > 1), ws), 1).Concat(Pick(ws, 1)))
            Add("contexts", $"In which contexts may {Write(w)} run? Use the words top level, batch, tracked, unknown.", w.Strings("contexts"), "word");
        foreach (var w in Pick(ws.Where(w => w.S("definition") != ""), 1))
            Add("definition", $"Which definition holds {Write(w)}? Its name only.", [w.S("definition")], "word");
        foreach (var w in Pick(ws.Where(w => g.Index.ContainsKey(w.S("writer"))), 1))
            Add("writer", $"Which computation's tracked body runs {Write(w)}?", [g.Canon(w.S("writer"))], "node");
        void Flags(string flag, string question)
        {
            var matches = ns.Where(n => n.Flag(flag)).ToArray();
            if (matches.Length is > 0 and <= 15) Add("flag", question, Canon(matches.Select(n => n.S("id"))), "node");
        }
        Flags("escapes", "Which nodes escape (a reference to them reaches code the graph cannot see)?");
        var effects = ns.Where(n => n.S("kind") == "effect").ToLookup(n => Shown(n).ToLowerInvariant());
        foreach (var f in Pick(effects, 1)) Add("count", $"How many effects are created in {Shown(ns.Last(n => Shown(n).ToLowerInvariant() == f.Key))}?", [f.Count().ToString()], "word");
        Flags("many", "Which nodes stand for many instances (their create call may run more than once)?");
        if (hard)
        {
            var wake = ws.SelectMany(w => g.Wakes(w).Select(t => (t, w))).ToLookup(p => p.t, p => p.w);
            foreach (var target in Pick(wake.Where(p => p.Count() >= 2), 3))
                Add("wakers", $"Which writes make {Subject(target.Key)} run again, directly or through memos? Answer each as File.fs:line.", target.Select(Location), "write");
            foreach (var w in Pick(ws.Where(w => g.Wakes(w).Count() >= 3), 3)) Wakes(w);
            var labels = ns.ToLookup(n => n.S("label"));
            foreach (var n in Pick(ns.Where(n => labels[n.S("label")].Count() > 1 && g.Readers.Contains(n.S("id"))), 2)) Readers(n.S("id"));
            foreach (var i in Pick(ids.Where(i => Computations.Contains(g.Index[i].S("kind")) && Dependencies(i).Count >= 2), 2)) Deps(i);
            foreach (var f in Pick(ws.Where(w => w.Strings("contexts").Contains("tracked")).ToLookup(w => Shown(w).ToLowerInvariant()).Where(p => p.Count() >= 2), 1))
                Add("count", $"How many writes in {Shown(ws.Last(w => Shown(w).ToLowerInvariant() == f.Key))} may run in a tracked context?", [f.Count().ToString()], "word");
            Add("files", "Which files have at least one violated hazard check? File names only.", hs.Where(h => h.S("verdict") == "violated").Select(h => Shown(h).ToLowerInvariant()), "word");
        }
        return result;
    }
}
