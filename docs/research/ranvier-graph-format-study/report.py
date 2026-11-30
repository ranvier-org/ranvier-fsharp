"""Print the study's markdown tables from scores.json, enc/*.sizes.json, local-meta.jsonl and claude-usage.json."""
import json, collections, os
from pathlib import Path

EXCLUDE = [x for x in os.environ.get("EXCLUDE", "").split(",") if x]

HERE = Path(__file__).resolve().parent
CODECS = ["text2", "text-wakes", "text", "toon", "yaml", "lean-json-wakes", "lean-json", "dot", "wire-json"]
scores = json.load(open(HERE / "scores.json"))
split = scores["split"]

print("### Size (o200k tokens of what a tool would return, legend included)\n")
graphs = ["reactiveapp", "astro", "workbench", "large"]
print("| codec | " + " | ".join(graphs) + " | vs text-wakes, large |")
print("|---|" + "---:|" * (len(graphs) + 1))
sizes = {g: json.load(open(HERE / "enc" / f"{g}.sizes.json")) for g in graphs}
for c in CODECS:
    base = sizes["large"]["text-wakes"]["o200k"]
    print(f"| {c} | " + " | ".join(f"{sizes[g][c]['o200k']:,}" for g in graphs) + f" | {sizes['large'][c]['o200k'] / base:.2f}x |")

print("\n### Accuracy (exact-match share; n questions)\n")
models = sorted({k.split("/")[0] for k in split if not any(e in k for e in EXCLUDE)})
cols = [(m, s) for m in models for s in ("small", "large") if any(k.startswith(f"{m}/") and k.endswith(f"/{s}") for k in split)]
print("| codec | " + " | ".join(f"{m} {s}" for m, s in cols) + " |")
print("|---|" + "---:|" * len(cols))
for c in CODECS:
    cells = []
    for m, s in cols:
        v = split.get(f"{m}/{c}/{s}")
        cells.append(f"{v['exact']:.2f} ({v['n']})" if v else "")
    print(f"| {c} | " + " | ".join(cells) + " |")

print("\n### qwen3.5-9b by question kind, all graphs (exact-match share)\n")
kinds = sorted({k for c in CODECS for k in scores.get(f"qwen3.5-9b/{c}", {}).get("by_kind", {})})
present = [c for c in CODECS if f"qwen3.5-9b/{c}" in scores]
print("| kind | " + " | ".join(present) + " |")
print("|---|" + "---:|" * len(present))
for k in kinds:
    print(f"| {k} | " + " | ".join(f"{scores[f'qwen3.5-9b/{c}']['by_kind'].get(k, float('nan')):.2f}" for c in present) + " |")

usage = json.load(open(HERE / "claude-usage.json"))
print("\n### Claude-side totals per run (subagent tokens, tool calls, seconds)\n")
runs = [k for k in usage if k != "note"]
print("| codec | " + " | ".join(runs) + " |")
print("|---|" + "---:|" * len(runs))
for c in CODECS:
    print(f"| {c} | " + " | ".join(f"{usage[r][c][0]:,} / {usage[r][c][1]} / {usage[r][c][2] / 1000:.0f}" if c in usage[r] else "" for r in runs) + " |")

meta = [m for m in (json.loads(l) for l in open(HERE / "local-meta.jsonl")) if not any(e in m["model"] for e in EXCLUDE)]
print("\n### Local prompt tokens (the model's own tokenizer, questions included)\n")
by = collections.defaultdict(dict)
for m in meta:
    by[(m["model"], m["graph"])][m["codec"]] = m["prompt_tokens"]
keys = sorted(by)
print("| codec | " + " | ".join(f"{m} {g}" for m, g in keys) + " |")
print("|---|" + "---:|" * len(keys))
for c in CODECS:
    print(f"| {c} | " + " | ".join(f"{by[k].get(c, ''):,}" if by[k].get(c) else "" for k in keys) + " |")
