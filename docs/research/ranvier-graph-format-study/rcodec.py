"""Encode a Ranvier wire graph (GraphProtocol.Graph) in several codecs for the format study.

Every codec but wire-json carries the same facts (the "lean" content): positions, kinds, labels, node flags,
reads with must, writes with targets, value reads, definition, writer, contexts and flags, fields, and every
hazard check with its verdict, message and why. The -wakes variants add one derived fact per write: the memos
and effects it runs again, directly or through memos.
"""
import json, collections

CTX = {"top level": "top", "batch": "batch", "tracked": "tracked", "unknown": "unknown"}
NODE_FLAGS = [("many", "many"), ("escapes", "escapes"), ("unknownReaders", "unseen-readers"),
              ("readsUnknown", "reads-unknown"), ("customComparer", "custom-eq"), ("createdAtInit", "at-init")]
COMPUTATIONS = {"memo", "effect", "async", "boundary", "binding"}


def rewrite_root(obj, real, fake):
    if isinstance(obj, str):
        return obj.replace(real, fake)
    if isinstance(obj, list):
        return [rewrite_root(x, real, fake) for x in obj]
    if isinstance(obj, dict):
        return {k: rewrite_root(v, real, fake) for k, v in obj.items()}
    return obj


class Lean:
    """The wire graph, indexed, with the handle rules of the design (rule 3)."""

    def __init__(self, w, root):
        self.w, self.root = w, root.rstrip("\\") + "\\"
        self.nodes = {n["id"]: n for n in w["nodes"]}
        self.readers = collections.defaultdict(list)
        self.sources = collections.defaultdict(list)
        for r in w["reads"]:
            self.readers[r["source"]].append((r["reader"], r["must"]))
            self.sources[r["reader"]].append((r["source"], r["must"]))
        self.checks = collections.defaultdict(list)
        for h in w["hazards"]:
            self.checks[h["write"]].append(h)
        self.by_file_label = collections.Counter((self.rel(n["at"]["file"]), n["label"]) for n in w["nodes"])
        self.files = sorted({self.rel(x["at"]["file"]) for k in ("nodes", "writes", "fields", "hazards") for x in w[k]})

    def rel(self, path):
        p = path[len(self.root):] if path.lower().startswith(self.root.lower()) else path
        return p.replace("\\", "/")

    @staticmethod
    def pos(at):
        return f"{at['line']}:{at['column'] + 1}"

    def handle(self, nid, from_file=None):
        n = self.nodes.get(nid)
        if n is None:
            return "?"
        f, label, line = self.rel(n["at"]["file"]), n["label"], n["at"]["line"]
        if from_file is not None and f != from_file:
            return f"{label}@{f}:{line}"
        if self.by_file_label[(f, label)] > 1:
            return f"{label}@{line}"
        return label

    def canon(self, nid):
        n = self.nodes[nid]
        return f"{n['label']}@{self.rel(n['at']['file'])}:{n['at']['line']}"

    def wakes(self, write):
        seen, order, frontier = set(write["targets"]), [], list(write["targets"])
        while frontier:
            nxt = []
            for s in frontier:
                for reader, _ in self.readers.get(s, []):
                    if reader not in seen:
                        seen.add(reader)
                        nxt.append(reader)
                        if reader in self.nodes and self.nodes[reader]["kind"] in COMPUTATIONS:
                            order.append(reader)
            frontier = nxt
        return order

    def node_item(self, n):
        f = self.rel(n["at"]["file"])
        reads = [self.handle(s, f) + ("" if must else "?") for s, must in self.sources.get(n["id"], [])]
        return {"at": self.pos(n["at"]), "kind": n["kind"], "label": self.handle(n["id"]),
                "flags": [name for key, name in NODE_FLAGS if n.get(key)], "reads": reads}

    def write_item(self, x, with_wakes):
        f = self.rel(x["at"]["file"])
        targets = [self.handle(t, f) for t in x["targets"]] + (["?"] if x["targetUnknown"] else [])
        frm = [self.handle(t, f) for t in x["valueReads"]] + (["?"] if x["valueOpaque"] else [])
        flags = [name for key, name in (("mayRepeat", "repeats"), ("mayRunUnseen", "unseen"), ("posted", "posted")) if x[key]]
        item = {"at": self.pos(x["at"]), "set": targets, "from": frm, "in": x["definition"],
                "by": self.handle(x["writer"], f) if x["writer"] else None,
                "ctx": [CTX.get(c, c) for c in x["contexts"]], "flags": flags}
        if with_wakes:
            item["wakes"] = [self.handle(t, f) for t in self.wakes(x)]
        return item

    def field_item(self, x):
        f = self.rel(x["at"]["file"])
        return {"at": self.pos(x["at"]), "field": f"{x['holder']}.{x['field']}",
                "holds": [self.handle(t, f) for t in x["nodes"]] + (["?"] if x["unknown"] else [])}

    def check_item(self, h):
        return {"at": self.pos(h["at"]), "code": h["code"], "verdict": h["verdict"], "message": h["message"], "why": h["why"]}

    def per_file(self, with_wakes):
        out = collections.OrderedDict((f, {"nodes": [], "writes": [], "fields": [], "checks": []}) for f in self.files)
        for n in sorted(self.w["nodes"], key=lambda n: (n["at"]["line"], n["at"]["column"])):
            out[self.rel(n["at"]["file"])]["nodes"].append(self.node_item(n))
        for x in sorted(self.w["writes"], key=lambda x: (x["at"]["line"], x["at"]["column"])):
            out[self.rel(x["at"]["file"])]["writes"].append(self.write_item(x, with_wakes))
        for x in sorted(self.w["fields"], key=lambda x: (x["at"]["line"], x["at"]["column"])):
            out[self.rel(x["at"]["file"])]["fields"].append(self.field_item(x))
        order = {"violated": 0, "unknown": 1, "proven": 2}
        for h in sorted(self.w["hazards"], key=lambda h: (order[h["verdict"]], h["at"]["line"], h["at"]["column"], h["code"])):
            out[self.rel(h["at"]["file"])]["checks"].append(self.check_item(h))
        return out

    def counts(self):
        v = collections.Counter(h["verdict"] for h in self.w["hazards"])
        return (f"{self.w['scope']} of {', '.join(p['name'] for p in self.w['projects'])}: {len(self.w['nodes'])} nodes, "
                f"{len(self.w['writes'])} writes, {len(self.w['fields'])} fields; checks {v['violated']} violated, "
                f"{v['unknown']} unknown, {v['proven']} proven")


def prune(obj):
    """Drop empty lists, nulls and false values: flags only when set."""
    if isinstance(obj, dict):
        return {k: prune(v) for k, v in obj.items() if v not in (None, [], False, "", {})}
    if isinstance(obj, list):
        return [prune(x) for x in obj]
    return obj


LEAN_LEGEND = (
    "Ranvier reactive graph. Positions are line:col, both 1-based, in the file the item is listed under. A node is named "
    "by its label; label@line when two nodes in one file share the label; label@File.fs:line for a node in another file. "
    "Node reads: the nodes it reads; a trailing ? means on some runs only. Node flags: many (stands for many instances), "
    "escapes, unseen-readers, reads-unknown, custom-eq, at-init. A write: set = the nodes it writes (? = one the graph "
    "cannot name); from = the nodes its value reads; in = the definition holding it; by = the computation whose tracked "
    "body runs it; ctx = where it may run (top = top level, batch, tracked, unknown); flags repeats, unseen (may run "
    "where the graph cannot see), posted.{wakes} checks: hazard checks on writes (RVR001 feedback, RVR002 unbatched, "
    "RVR003 dead write), verdict violated, unknown (why says why) or proven. Absent keys and flags are false or empty.")
WAKES = " wakes = the memos and effects that run again after the write, directly or through memos."


def legend(with_wakes):
    return LEAN_LEGEND.replace("{wakes}", WAKES if with_wakes else "")


def enc_wire(g, indent):
    return ("Ranvier reactive graph, wire JSON. Ranges: 1-based line, 0-based column. Node ids are "
            "n:<path>:<line>:<col>:<endLine>:<endCol>, write ids w:..., field ids f:.... reads: source is read by reader "
            "on every run (must) or some runs. writes: targets are node ids, writer is the computation whose tracked body "
            "runs the write, contexts are where it may run. hazards: one check per write and target, verdict violated, "
            "unknown (why says why) or proven.\n" + json.dumps(g.w, indent=indent, ensure_ascii=False))


def enc_lean_json(g, with_wakes, indent):
    body = {"graph": g.counts(), "files": prune(g.per_file(with_wakes))}
    return legend(with_wakes) + "\n" + json.dumps(body, indent=indent, ensure_ascii=False)


def yaml_scalar(s):
    if isinstance(s, bool):
        return "true" if s else "false"
    if isinstance(s, int):
        return str(s)
    plain = s and not any(c in s for c in ":#,[]{}&*!|>'\"%@`?") and s.strip() == s and not s[0] in "-"
    return s if plain else json.dumps(s, ensure_ascii=False)


def yaml_emit(obj, indent=0):
    pad = "  " * indent
    lines = []
    if isinstance(obj, dict):
        for k, v in obj.items():
            key = yaml_scalar(k)
            if isinstance(v, dict):
                lines.append(f"{pad}{key}:")
                lines.extend(yaml_emit(v, indent + 1))
            elif isinstance(v, list) and v and isinstance(v[0], dict):
                lines.append(f"{pad}{key}:")
                for item in v:
                    sub = yaml_emit(item, indent + 2)
                    sub[0] = "  " * (indent + 1) + "- " + sub[0].lstrip()
                    lines.extend(sub)
            elif isinstance(v, list):
                lines.append(f"{pad}{key}: [{', '.join(yaml_scalar(x) for x in v)}]")
            else:
                lines.append(f"{pad}{key}: {yaml_scalar(v)}")
    return lines


def enc_yaml(g, with_wakes):
    body = {"graph": g.counts(), "files": prune(g.per_file(with_wakes))}
    return legend(with_wakes) + "\n" + "\n".join(yaml_emit(body))


def toon_cell(v):
    if isinstance(v, list):
        v = ";".join(v)
    v = "" if v is None else str(v)
    return json.dumps(v, ensure_ascii=False) if any(c in v for c in ',"\n') or v != v.strip() else v


def enc_toon(g, with_wakes):
    pf = g.per_file(with_wakes)
    tables = [("nodes", ["at", "kind", "label", "flags", "reads"]),
              ("writes", ["at", "set", "from", "in", "by", "ctx", "flags"] + (["wakes"] if with_wakes else [])),
              ("fields", ["at", "field", "holds"]),
              ("checks", ["at", "code", "verdict", "message", "why"])]
    out = [legend(with_wakes) + " Tables are TOON: name[rows]{columns}, one row per line, list cells joined by ;.",
           f"graph: {toon_cell(g.counts())}"]
    for name, cols in tables:
        rows = [(f, item) for f, d in pf.items() for item in d[name]]
        if not rows:
            continue
        out.append(f"{name}[{len(rows)}]{{file,{','.join(cols)}}}:")
        out.extend("  " + ",".join([toon_cell(f)] + [toon_cell(item.get(c)) for c in cols]) for f, item in rows)
    return "\n".join(out)


def enc_text(g, with_wakes):
    """The design's compact text format: one line per item, violated first, flags only when set."""
    pf = g.per_file(with_wakes)
    multi = len(pf) > 1
    out = [legend(with_wakes) + " Items: `l:c kind label [flags] [<- reads]`; `l:c set targets [from reads] [in def] "
           "[by writer] [ctx] [flags] [-> wakes]`; `l:c field H.f holds nodes`; `l:c CODE verdict: message [why: reason]`.",
           g.counts()]

    def node_line(n):
        s = f"{n['at']} {n['kind']} {n['label']}"
        if n["flags"]:
            s += " " + " ".join(n["flags"])
        if n["reads"]:
            s += " <- " + ", ".join(n["reads"])
        return s

    def write_line(x):
        s = f"{x['at']} set {', '.join(x['set'])}"
        if x["from"]:
            s += " from " + ", ".join(x["from"])
        if x["in"]:
            s += " in " + x["in"]
        if x["by"]:
            s += " by " + x["by"]
        s += " [" + ", ".join(x["ctx"]) + "]"
        if x["flags"]:
            s += " " + " ".join(x["flags"])
        if with_wakes and x.get("wakes"):
            s += " -> " + ", ".join(x["wakes"])
        return s

    def check_line(h):
        s = f"{h['at']} {h['code']} {h['verdict']}: {h['message']}"
        if h["why"]:
            s += f" why: {h['why']}"
        return s

    def section(title, key, fmt, keep=lambda i: True):
        rows = [(f, i) for f, d in pf.items() for i in d[key] if keep(i)]
        if not rows:
            return
        out.append(title + ":")
        last = None
        for f, i in rows:
            if multi and f != last:
                out.append(f"  {f}")
                last = f
            out.append(("    " if multi else "  ") + fmt(i))

    if not multi and pf:
        out[1] = f"{next(iter(pf))}: " + out[1]
    section("violated", "checks", check_line, lambda h: h["verdict"] == "violated")
    section("nodes", "nodes", node_line)
    section("writes", "writes", write_line)
    section("fields", "fields", lambda x: f"{x['at']} field {x['field']} holds {', '.join(x['holds'])}")
    section("checks", "checks", check_line, lambda h: h["verdict"] != "violated")
    return "\n".join(out)


def enc_dot(g, with_wakes):
    q = lambda s: json.dumps(s, ensure_ascii=False)
    out = ["// Ranvier reactive graph as Graphviz DOT. Node ids are label@File.fs:line; at is file:line:col, 1-based. "
           "An edge a -> b with no label is a read: b reads a (style=dashed: on some runs only). A box is a write "
           "(id set@File.fs:line:col), with set edges to the nodes it writes and from edges from the nodes its value "
           "reads; in = definition, by = computation whose tracked body runs it, ctx = where it may run, flags repeats, "
           "unseen, posted" + ("; wakes = memos and effects it runs again." if with_wakes else ".") +
           " checks = hazard checks on the write: CODE verdict: message (why).",
           "digraph ranvier {", f"  label={q(g.counts())};"]
    for n in g.w["nodes"]:
        attrs = [f"kind={n['kind']}", f"at={q(g.rel(n['at']['file']) + ':' + g.pos(n['at']))}"]
        flags = [name for key, name in NODE_FLAGS if n.get(key)]
        if flags:
            attrs.append(f"flags={q(' '.join(flags))}")
        out.append(f"  {q(g.canon(n['id']))} [{', '.join(attrs)}];")
    for r in g.w["reads"]:
        if r["source"] in g.nodes and r["reader"] in g.nodes:
            out.append(f"  {q(g.canon(r['source']))} -> {q(g.canon(r['reader']))}" + ("" if r["must"] else " [style=dashed]") + ";")
    for x in g.w["writes"]:
        f = g.rel(x["at"]["file"])
        wid = q(f"set@{f}:{g.pos(x['at'])}")
        attrs = ["shape=box", f"ctx={q(' '.join(CTX.get(c, c) for c in x['contexts']))}"]
        if x["definition"]:
            attrs.append(f"in={q(x['definition'])}")
        if x["writer"] and x["writer"] in g.nodes:
            attrs.append(f"by={q(g.canon(x['writer']))}")
        flags = [name for key, name in (("mayRepeat", "repeats"), ("mayRunUnseen", "unseen"), ("posted", "posted")) if x[key]]
        if flags:
            attrs.append(f"flags={q(' '.join(flags))}")
        if with_wakes:
            wk = [g.canon(t) for t in g.wakes(x)]
            if wk:
                attrs.append(f"wakes={q(', '.join(wk))}")
        checks = ["{} {}: {}{}".format(h["code"], h["verdict"], h["message"], f" ({h['why']})" if h["why"] else "") for h in g.checks.get(x["id"], [])]
        if checks:
            attrs.append(f"checks={q(' | '.join(checks))}")
        out.append(f"  {wid} [{', '.join(attrs)}];")
        for t in x["targets"]:
            if t in g.nodes:
                out.append(f"  {wid} -> {q(g.canon(t))} [label=set];")
        for t in x["valueReads"]:
            if t in g.nodes:
                out.append(f"  {q(g.canon(t))} -> {wid} [label=from];")
    for x in g.w["fields"]:
        for t in x["nodes"]:
            if t in g.nodes:
                out.append(f"  {q(x['holder'] + '.' + x['field'])} -> {q(g.canon(t))} [label=holds];")
    out.append("}")
    return "\n".join(out)


CODECS = {
    "wire-json": lambda g: enc_wire(g, 1),
    "lean-json": lambda g: enc_lean_json(g, False, 1),
    "lean-json-wakes": lambda g: enc_lean_json(g, True, 1),
    "yaml": lambda g: enc_yaml(g, False),
    "toon": lambda g: enc_toon(g, False),
    "text": lambda g: enc_text(g, False),
    "text-wakes": lambda g: enc_text(g, True),
    "dot": lambda g: enc_dot(g, False),
}
# The minified forms a tool would return, for token counts only.
MINIFIED = {
    "wire-json": lambda g: enc_wire(g, None),
    "lean-json": lambda g: enc_lean_json(g, False, None),
    "lean-json-wakes": lambda g: enc_lean_json(g, True, None),
}


UNNAMED = __import__("re").compile(r"^(\w+) at line (\d+)$")


class Lean2(Lean):
    """Text v2 handles: an unnamed node is <kind>@<line>, so a handle never holds a space and always locates itself."""

    def handle(self, nid, from_file=None):
        n = self.nodes.get(nid)
        if n is None:
            return "?"
        m = UNNAMED.match(n["label"])
        if not m:
            return super().handle(nid, from_file)
        f, line = self.rel(n["at"]["file"]), n["at"]["line"]
        if from_file is not None and f != from_file:
            return f"{m.group(1)}@{f}:{line}"
        return f"{m.group(1)}@{line}"


def enc_text2(g):
    """Text v2: keyworded parts after `;`, so every list says what it is; unnamed nodes as kind@line."""
    g2 = Lean2(g.w, g.root)
    pf = g2.per_file(True)
    multi = len(pf) > 1
    out = ["Ranvier reactive graph. Positions are line:col, both 1-based, in the file the item is listed under. A node is "
           "named by its label; an unnamed one by kind@line; label@line when two nodes in one file share a label; "
           "label@File.fs:line or kind@File.fs:line for a node in another file. Items: `l:c kind label [flags][; reads "
           "nodes]` (a trailing ? = read on some runs only); `l:c set nodes[; from nodes][; in definition][; by "
           "computation][; ctx contexts][; flags][; wakes nodes]`; `l:c CODE verdict: message[; why: reason]`. Node flags: "
           "many, escapes, unseen-readers, reads-unknown, custom-eq, at-init. set = nodes written (? = one the graph cannot "
           "name); from = nodes the value reads; by = the computation whose tracked body runs the write; ctx: top (top "
           "level), batch, tracked, unknown; write flags: repeats, unseen, posted; wakes = the memos, effects and bindings "
           "that run again after the write, directly or through memos. Checks: RVR001 feedback, RVR002 unbatched, RVR003 "
           "dead write; verdict violated, unknown or proven.", g2.counts()]

    def node_line(n):
        s = f"{n['at']} {n['kind']} {n['label']}" + (" " + " ".join(n["flags"]) if n["flags"] else "")
        return s + ("; reads " + ", ".join(n["reads"]) if n["reads"] else "")

    def write_line(x):
        s = f"{x['at']} set {', '.join(x['set'])}"
        for key, word in (("from", "from"), ("in", "in"), ("by", "by")):
            if x[key]:
                s += f"; {word} " + (", ".join(x[key]) if isinstance(x[key], list) else x[key])
        s += "; ctx " + ", ".join(x["ctx"])
        if x["flags"]:
            s += "; " + " ".join(x["flags"])
        if x.get("wakes"):
            s += "; wakes " + ", ".join(x["wakes"])
        return s

    def check_line(h):
        return f"{h['at']} {h['code']} {h['verdict']}: {h['message']}" + (f"; why: {h['why']}" if h["why"] else "")

    def section(title, key, fmt, keep=lambda i: True):
        rows = [(f, i) for f, d in pf.items() for i in d[key] if keep(i)]
        if not rows:
            return
        out.append(title + ":")
        last = None
        for f, i in rows:
            if multi and f != last:
                out.append(f"  {f}")
                last = f
            out.append(("    " if multi else "  ") + fmt(i))

    section("violated", "checks", check_line, lambda h: h["verdict"] == "violated")
    section("nodes", "nodes", node_line)
    section("writes", "writes", write_line)
    section("fields", "fields", lambda x: f"{x['at']} field {x['field']}; holds {', '.join(x['holds'])}")
    section("checks", "checks", check_line, lambda h: h["verdict"] != "violated")
    return "\n".join(out)


CODECS["text2"] = enc_text2
