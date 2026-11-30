"""Merge the three real workspace graphs into one, as a workspace of three projects would give it."""
import json, sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import rcodec as C

parts = [("graph-reactiveapp.json", "roots/ReactiveApp"), ("graph-astro.json", "roots/AstroShowcase"),
         ("graph-workbench.json", "roots/AnimationWorkbench")]
m = None
for path, root in parts:
    w = json.load(open(path, encoding="utf-8"))["workspace"]
    w = C.rewrite_root(w, str(Path(root).resolve()) + "\\", r"C:\src" + "\\" + Path(root).name + "\\")
    if m is None:
        m = w
    else:
        for k in ("projects", "nodes", "reads", "writes", "fields", "hazards"):
            m[k] = m[k] + w[k]
        m["complete"] = m["complete"] and w["complete"]
m["totalNodes"] = len(m["nodes"])
json.dump({"workspace": m, "files": {}}, open("graph-large.json", "w", encoding="utf-8"))
print(len(m["nodes"]), "nodes", len(m["writes"]), "writes", len(m["hazards"]), "hazards")
