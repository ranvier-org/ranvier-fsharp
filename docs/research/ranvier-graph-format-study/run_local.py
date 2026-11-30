"""Ask a local Ollama model the study questions over each encoded graph, one call per graph and codec.

python run_local.py <ollama-model> <dir-name> <graphs,...> <codecs,...> [num_ctx]
Writes ans/<dir-name>/<graph>/<codec>.json and appends token counts to local-meta.jsonl.
"""
import json, sys, time, urllib.request
from pathlib import Path

HERE = Path(__file__).resolve().parent


def chat(model, prompt, num_ctx):
    body = {"model": model, "messages": [{"role": "user", "content": prompt}], "stream": False, "format": "json",
            "think": False, "options": {"num_ctx": num_ctx, "temperature": 0, "num_predict": 4096}}
    req = urllib.request.Request("http://localhost:11434/api/chat", data=json.dumps(body).encode(), headers={"Content-Type": "application/json"})
    with urllib.request.urlopen(req, timeout=1800) as r:
        return json.load(r)


def main():
    model, name, graphs, codecs = sys.argv[1], sys.argv[2], sys.argv[3].split(","), sys.argv[4].split(",")
    num_ctx = int(sys.argv[5]) if len(sys.argv) > 5 else 40960
    for g in graphs:
        q = json.load(open(HERE / "q" / f"{g}.json"))
        for c in codecs:
            out = HERE / "ans" / name / g / f"{c}.json"
            if out.exists():
                continue
            out.parent.mkdir(parents=True, exist_ok=True)
            enc = (HERE / "enc" / g / f"{c}.txt").read_text(encoding="utf-8")
            prompt = (enc + "\n\n---\nAnswer these questions about the graph above, from the text alone. " + q["conventions"] +
                      " Reply with one JSON object mapping each question id to its answer list.\n\n" +
                      "\n".join(f"{x['id']}: {x['question']}" for x in q["questions"]))
            t = time.time()
            try:
                r = chat(model, prompt, num_ctx)
            except Exception as e:
                print(g, c, "failed", e, flush=True)
                continue
            text = r["message"]["content"]
            try:
                ans = json.loads(text)
            except Exception:
                ans = {"_raw": text}
            out.write_text(json.dumps(ans, indent=1), encoding="utf-8")
            meta = {"model": name, "graph": g, "codec": c, "prompt_tokens": r.get("prompt_eval_count"),
                    "output_tokens": r.get("eval_count"), "seconds": round(time.time() - t, 1)}
            with open(HERE / "local-meta.jsonl", "a") as f:
                f.write(json.dumps(meta) + "\n")
            print(meta, flush=True)


if __name__ == "__main__":
    main()
