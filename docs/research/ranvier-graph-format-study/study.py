"""The format study: encode graphs, generate graded questions, score answers.

python -I study.py encode <graph.json> <root> <name> [scope-file]   -> enc/<name>/<codec>.txt, q/<name>.json, tokens
python -I study.py score                                           -> results table from ans/<model>/<name>/<codec>.json
"""
import json, os, random, re, sys, collections, statistics
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import rcodec as C
CONVENTIONS = (
    "Answer conventions: every answer is a JSON list of strings. Name a node as label@File.fs:line (its label, the "
    "file name it is created in, the line of its create call). Name a write as File.fs:line. Name a hazard check as "
    "CODE File.fs:line. A count is a one-item list such as [\"3\"]; a single word is a one-item list. Use [] when "
    "nothing matches.")


def base(f):
    return re.split(r"[\\/]", f)[-1].lower()


def shown(f):
    return re.split(r"[\\/]", f)[-1]


class Q:
    def __init__(self, g: C.Lean, seed=7, hard=False):
        self.g, self.rng, self.qs, self.hard = g, random.Random(seed), [], hard

    def subj(self, nid):
        n = self.g.nodes[nid]
        return f"`{n['label']}` ({shown(n['at']['file'])} line {n['at']['line']})"

    def wat(self, x):
        same_line = [y for y in self.g.w["writes"] if y["at"]["file"] == x["at"]["file"] and y["at"]["line"] == x["at"]["line"]]
        col = f", column {x['at']['column'] + 1}" if len(same_line) > 1 else ""
        return f"the write at {shown(x['at']['file'])} line {x['at']['line']}{col}"

    def add(self, kind, text, answer, akind):
        if any(q["text"] == text for q in self.qs):
            return
        self.qs.append({"id": f"q{len(self.qs) + 1}", "kind": kind, "text": text, "answer": sorted(set(answer)), "akind": akind})

    def pick(self, items, k):
        items = list(items)
        self.rng.shuffle(items)
        return items[:k]

    def wkey(self, x):
        return f"{base(x['at']['file'])}:{x['at']['line']}"

    def build(self):
        g, N = self.g, self.g.w["nodes"]
        ids = [n["id"] for n in N]
        lines = collections.Counter((n["at"]["file"], n["at"]["line"]) for n in N)
        for n in self.pick([n for n in N if lines[(n["at"]["file"], n["at"]["line"])] == 1], 2):
            self.add("kind-at", f"What kind of node is created at {shown(n['at']['file'])} line {n['at']['line']}?", [n["kind"]], "word")
        named = [n for n in N if not re.match(r"^\w+ at line \d+$", n["label"])]
        for n in self.pick(named, 2):
            same = [m for m in N if m["label"] == n["label"]]
            self.add("find", f"Where is every node labelled `{n['label']}` created? Answer each as File.fs:line.",
                     [f"{base(m['at']['file'])}:{m['at']['line']}" for m in same], "write")
        for nid in self.pick([i for i in ids if g.readers.get(i)], 2):
            self.add("readers", f"Which nodes read {self.subj(nid)} directly?", [g.canon(r) for r, _ in g.readers[nid] if r in g.nodes], "node")
        for nid in self.pick([i for i in ids if len(g.sources.get(i, [])) >= 2] or [i for i in ids if g.sources.get(i)], 2):
            self.add("sources", f"Which nodes does {self.subj(nid)} read directly, on every run or on some runs?",
                     [g.canon(s) for s, _ in g.sources[nid] if s in g.nodes], "node")
        some = [i for i in ids if any(not m for _, m in g.sources.get(i, []))]
        for nid in self.pick(some, 1):
            self.add("some-runs", f"Which of the reads of {self.subj(nid)} happen on some runs only? Name the nodes it reads that way.",
                     [g.canon(s) for s, m in g.sources[nid] if not m and s in g.nodes], "node")
        targets = collections.defaultdict(list)
        for x in g.w["writes"]:
            for t in x["targets"]:
                targets[t].append(x)
        for nid in self.pick([t for t in targets if t in g.nodes and len(targets[t]) >= 2] or list(targets), 2):
            self.add("writes-to", f"List every write to {self.subj(nid)}, as File.fs:line.", [self.wkey(x) for x in targets[nid]], "write")
        deep = [x for x in g.w["writes"] if len(g.wakes(x)) >= 2]
        shallow = [x for x in g.w["writes"] if len(g.wakes(x)) == 1]
        for x in self.pick(deep, 2) + self.pick(shallow, 1):
            self.add("wakes", f"Which memos and effects run again, directly or through memos, after {self.wat(x)} runs?",
                     [g.canon(t) for t in g.wakes(x)], "node")
        sig = {i for i in ids if g.nodes[i]["kind"] in ("signal", "editable")}

        def deps(nid):
            seen, todo, out = {nid}, [nid], set()
            while todo:
                cur = todo.pop()
                for s, _ in g.sources.get(cur, []):
                    if s in seen or s not in g.nodes:
                        continue
                    seen.add(s)
                    if s in sig:
                        out.add(s)
                    else:
                        todo.append(s)
            return out
        through = [i for i in ids if g.nodes[i]["kind"] in C.COMPUTATIONS and any(g.nodes.get(s, {}).get("kind") == "memo" for s, _ in g.sources.get(i, []))]
        for nid in self.pick(through or [i for i in ids if deps(i)], 2):
            self.add("deps", f"Which signals does {self.subj(nid)} depend on, directly or through memos?", [g.canon(s) for s in deps(nid)], "node")
        H = g.w["hazards"]
        if H:
            self.add("violated", "List every violated hazard check, as CODE File.fs:line.",
                     [f"{h['code']} {base(h['at']['file'])}:{h['at']['line']}" for h in H if h["verdict"] == "violated"], "check")
            once = collections.Counter((h["write"], h["code"]) for h in H)
            cands = [h for h in H if once[(h["write"], h["code"])] == 1]
            by_v = collections.defaultdict(list)
            for h in cands:
                by_v[h["verdict"]].append(h)
            for v in ("unknown", "proven", "violated"):
                for h in self.pick(by_v[v], 1):
                    x = next(y for y in g.w["writes"] if y["id"] == h["write"])
                    self.add("verdict", f"What is the verdict of the {h['code']} check on {self.wat(x)}? One word.", [h["verdict"]], "word")
        for x in self.pick([x for x in g.w["writes"] if len(x["contexts"]) > 1] or g.w["writes"], 1) + self.pick(g.w["writes"], 1):
            self.add("contexts", f"In which contexts may {self.wat(x)} run? Use the words top level, batch, tracked, unknown.",
                     x["contexts"], "word")
        for x in self.pick([x for x in g.w["writes"] if x["definition"]], 1):
            self.add("definition", f"Which definition holds {self.wat(x)}? Its name only.", [x["definition"]], "word")
        for x in self.pick([x for x in g.w["writes"] if x["writer"] in g.nodes], 1):
            self.add("writer", f"Which computation's tracked body runs {self.wat(x)}?", [g.canon(x["writer"])], "node")
        esc = [n for n in N if n["escapes"]]
        if 0 < len(esc) <= 15:
            self.add("flag", "Which nodes escape (a reference to them reaches code the graph cannot see)?", [g.canon(n["id"]) for n in esc], "node")
        files = collections.Counter(base(n["at"]["file"]) for n in N if n["kind"] == "effect")
        shown_of = {base(n["at"]["file"]): shown(n["at"]["file"]) for n in N}
        if files:
            f = self.pick(files, 1)[0]
            self.add("count", f"How many effects are created in {shown_of[f]}?", [str(files[f])], "word")
        many = [n for n in N if n["many"]]
        if 0 < len(many) <= 15:
            self.add("flag", "Which nodes stand for many instances (their create call may run more than once)?", [g.canon(n["id"]) for n in many], "node")
        if self.hard:
            self.harder(targets, deps)
        return self.qs

    def harder(self, targets, deps):
        """Joins and longer walks, for the large graph: the kinds a whole-graph read gets wrong first."""
        g, N = self.g, self.g.w["nodes"]
        wakers = collections.defaultdict(list)
        for x in g.w["writes"]:
            for t in g.wakes(x):
                wakers[t].append(x)
        for nid in self.pick([t for t in wakers if len(wakers[t]) >= 2], 3):
            self.add("wakers", f"Which writes make {self.subj(nid)} run again, directly or through memos? Answer each as File.fs:line.",
                     [self.wkey(x) for x in wakers[nid]], "write")
        deep = [x for x in g.w["writes"] if len(g.wakes(x)) >= 3]
        for x in self.pick(deep, 3):
            self.add("wakes", f"Which memos and effects run again, directly or through memos, after {self.wat(x)} runs?",
                     [g.canon(t) for t in g.wakes(x)], "node")
        dup = collections.Counter(n["label"] for n in N)
        for n in self.pick([n for n in N if dup[n["label"]] > 1 and g.readers.get(n["id"])], 2):
            self.add("readers", f"Which nodes read {self.subj(n['id'])} directly?", [g.canon(r) for r, _ in g.readers[n["id"]] if r in g.nodes], "node")
        multi = [i for i in g.nodes if g.nodes[i]["kind"] in C.COMPUTATIONS and len(deps(i)) >= 2]
        for nid in self.pick(multi, 2):
            self.add("deps", f"Which signals does {self.subj(nid)} depend on, directly or through memos?", [g.canon(s) for s in deps(nid)], "node")
        tracked = collections.Counter(base(x["at"]["file"]) for x in g.w["writes"] if "tracked" in x["contexts"])
        shown_of = {base(x["at"]["file"]): shown(x["at"]["file"]) for x in g.w["writes"]}
        for f in self.pick([f for f in tracked if tracked[f] >= 2], 1):
            self.add("count", f"How many writes in {shown_of[f]} may run in a tracked context?", [str(tracked[f])], "word")
        files = {base(h["at"]["file"]) for h in g.w["hazards"] if h["verdict"] == "violated"}
        self.add("files", "Which files have at least one violated hazard check? File names only.", sorted(files), "word")


def norm_items(items, akind, g):
    out = set()
    for it in items:
        s = str(it).strip().strip("`").strip()
        if akind == "word":
            out.add(s.lower())
        elif akind == "write":
            m = re.search(r"([^\\/:@\s]+\.fsi?)\s*:\s*(\d+)", s)
            out.add(f"{m.group(1).lower()}:{m.group(2)}" if m else s.lower())
        elif akind == "check":
            m = re.search(r"(RVR\d+)\D+?([^\\/:@\s]+\.fsi?)\s*:\s*(\d+)", s)
            out.add(f"{m.group(1)} {m.group(2).lower()}:{m.group(3)}" if m else s)
        else:
            m = re.match(r"^(.*?)@.*?([^\\/:@\s]+\.fsi?)\s*:\s*(\d+)", s)
            key = None
            if m:
                label, f, line = m.group(1).strip(), m.group(2).lower(), int(m.group(3))
                at = [n for n in g.w["nodes"] if base(n["at"]["file"]) == f and n["at"]["line"] == line]
                hit = [n for n in at if n["label"] == label] or (at if len(at) == 1 else [])
                key = g.canon(hit[0]["id"]) if hit else None
            else:
                hit = [n for n in g.w["nodes"] if n["label"] == s]
                key = g.canon(hit[0]["id"]) if len(hit) == 1 else None
            out.add(key.lower() if key else "?" + s.lower())
    return out


def canon_answer(q, g):
    if q["akind"] == "node":
        return {a.lower() for a in q["answer"]}
    if q["akind"] == "check":
        return {re.sub(r"(RVR\d+) (.+)", lambda m: m.group(1) + " " + m.group(2).lower(), a) for a in q["answer"]}
    return {a.lower() for a in q["answer"]}


def f1(got, want):
    if not got and not want:
        return 1.0
    tp = len(got & want)
    if tp == 0:
        return 0.0
    p, r = tp / len(got), tp / len(want)
    return 2 * p * r / (p + r)


def tokens(text):
    import tiktoken
    return len(tiktoken.get_encoding("o200k_base").encode(text))


def cmd_encode(graph_path, root, name, scope_file=None):
    d = json.load(open(graph_path, encoding="utf-8"))
    g = load_lean({"graph": graph_path, "root": root, "scope": scope_file})
    out = HERE / "enc" / name
    out.mkdir(parents=True, exist_ok=True)
    sizes = {}
    for codec, fn in C.CODECS.items():
        text = fn(g)
        (out / f"{codec}.txt").write_text(text, encoding="utf-8", newline="\n")
        legend_len = len(text.split("\n", 1)[0]) if codec != "dot" else len(text.split("\n", 1)[0])
        mini = C.MINIFIED[codec](g) if codec in C.MINIFIED else text
        sizes[codec] = {"chars": len(mini), "o200k": tokens(mini), "o200k_payload": tokens(mini.split("\n", 1)[1]),
                        "o200k_as_read": tokens(text), "lines": text.count("\n") + 1}
    qs = Q(g, hard=(root == "-")).build()
    (HERE / "q").mkdir(exist_ok=True)
    (HERE / "q" / f"{name}.json").write_text(json.dumps({"conventions": CONVENTIONS, "questions": [
        {"id": q["id"], "question": q["text"]} for q in qs]}, indent=1), encoding="utf-8")
    (HERE / "q" / f"{name}.key.json").write_text(json.dumps(qs, indent=1), encoding="utf-8")
    (HERE / "enc" / f"{name}.sizes.json").write_text(json.dumps(sizes, indent=1), encoding="utf-8")
    print(name, g.counts(), f"{len(qs)} questions")
    for c, s in sizes.items():
        print(f"  {c:16} {s['chars']:7} chars {s['o200k']:6} o200k tokens ({s['o200k_payload']} payload)")


def cmd_score():
    rows = collections.defaultdict(list)
    detail = []
    for path in sorted((HERE / "ans").glob("*/*/*.json")):
        model, name, codec = path.parts[-3], path.parts[-2], path.stem
        d = json.load(open(HERE / "graphs.json"))[name]
        g = load_lean(d)
        key = json.load(open(HERE / "q" / f"{name}.key.json"))
        try:
            ans = json.loads(path.read_text(encoding="utf-8-sig"))
        except Exception as e:
            print("unreadable", path, e)
            continue
        for q in key:
            got = norm_items(ans.get(q["id"], []) if isinstance(ans.get(q["id"], []), list) else [ans.get(q["id"])], q["akind"], g)
            want = canon_answer(q, g)
            ok, score = got == want, f1(got, want)
            if q["kind"] == "wakes":
                # The question says "memos and effects"; the key holds every computation. Either reading counts.
                kind = {g.canon(i).lower(): n["kind"] for i, n in g.nodes.items()}
                narrow = {a for a in want if kind.get(a) in ("memo", "effect")}
                ok, score = ok or got == narrow, max(score, f1(got, narrow))
            rows[(model, codec)].append((name, q["kind"], ok, score))
            if not ok:
                detail.append(f"{model} {name} {codec} {q['id']} {q['kind']}: want {sorted(want)} got {sorted(got)}")
    (HERE / "score-detail.txt").write_text("\n".join(detail), encoding="utf-8")
    table = {}
    for (model, codec), rs in sorted(rows.items()):
        table[f"{model}/{codec}"] = {"n": len(rs), "exact": sum(r[2] for r in rs) / len(rs), "f1": statistics.mean(r[3] for r in rs),
                                     "by_kind": {k: sum(r[2] for r in rs if r[1] == k) / max(1, sum(1 for r in rs if r[1] == k))
                                                 for k in sorted({r[1] for r in rs})}}
        print(f"{model:10} {codec:16} n={len(rs):3} exact={table[f'{model}/{codec}']['exact']:.2f} f1={table[f'{model}/{codec}']['f1']:.2f}")
    per = collections.defaultdict(list)
    for (model, codec), rs in rows.items():
        for r in rs:
            per[(model, codec, "large" if r[0] == "large" else "small")].append(r)
    table["split"] = {f"{m}/{c}/{s}": {"n": len(rs), "exact": round(sum(r[2] for r in rs) / len(rs), 3),
                                       "f1": round(statistics.mean(r[3] for r in rs), 3)} for (m, c, s), rs in sorted(per.items())}
    kinds = collections.defaultdict(list)
    for (model, codec), rs in rows.items():
        for r in rs:
            if r[0] == "large":
                kinds[(codec, r[1])].append(r[2])
    table["large_by_kind"] = {f"{c}/{k}": round(sum(v) / len(v), 2) for (c, k), v in sorted(kinds.items())}
    (HERE / "scores.json").write_text(json.dumps(table, indent=1), encoding="utf-8")


def load_lean(d):
    g = json.load(open(d["graph"], encoding="utf-8"))
    if d["root"] == "-":
        return C.Lean(g["workspace"], "C:\\src\\")
    fake = "C:\\src\\" + Path(d["root"]).name + "\\"
    real = str(Path(d["root"]).resolve()) + "\\"
    w = g["files"][next(f for f in g["files"] if f.endswith(d["scope"]))] if d.get("scope") else g["workspace"]
    return C.Lean(C.rewrite_root(w, real, fake), fake)


if __name__ == "__main__":
    if sys.argv[1] == "encode":
        cmd_encode(*sys.argv[2:])
        graphs = json.load(open(HERE / "graphs.json")) if (HERE / "graphs.json").exists() else {}
        a = sys.argv[2:]
        graphs[a[2]] = {"graph": a[0], "root": a[1], "scope": a[3] if len(a) > 3 else None}
        (HERE / "graphs.json").write_text(json.dumps(graphs, indent=1))
    else:
        cmd_score()
