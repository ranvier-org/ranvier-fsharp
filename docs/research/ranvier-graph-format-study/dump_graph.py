"""Drive ranvierautocomplete over stdio LSP and dump ranvier.graph answers.

usage: python -I dump_graph.py <server.exe> <root> <out.json> <open-file> [timeout-s]
Writes {"status": ..., "workspace": <graph>, "files": {path: <graph>}} to out.json.
"""
import json, os, subprocess, sys, threading, time, queue
from pathlib import Path


def uri(p: str) -> str:
    return Path(p).resolve().as_uri()


class Lsp:
    def __init__(self, exe, log):
        self.p = subprocess.Popen([exe], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=log)
        self.next_id = 1
        self.pending = {}
        self.lock = threading.Lock()
        threading.Thread(target=self._read, daemon=True).start()

    def _send(self, msg):
        body = json.dumps(msg).encode("utf-8")
        with self.lock:
            self.p.stdin.write(b"Content-Length: %d\r\n\r\n" % len(body) + body)
            self.p.stdin.flush()

    def _read(self):
        f = self.p.stdout
        while True:
            headers = {}
            while True:
                line = f.readline()
                if not line:
                    return
                line = line.decode("ascii").strip()
                if not line:
                    break
                k, v = line.split(":", 1)
                headers[k.strip().lower()] = v.strip()
            body = f.read(int(headers["content-length"]))
            msg = json.loads(body)
            if "id" in msg and "method" in msg:  # a server request: answer it
                result = None
                if msg["method"] == "workspace/configuration":
                    result = [SETTINGS for _ in msg["params"]["items"]]
                self._send({"jsonrpc": "2.0", "id": msg["id"], "result": result})
            elif "id" in msg:
                q = self.pending.pop(msg["id"], None)
                if q:
                    q.put(msg)

    def request(self, method, params, timeout=600):
        q = queue.Queue()
        i = self.next_id
        self.next_id += 1
        self.pending[i] = q
        self._send({"jsonrpc": "2.0", "id": i, "method": method, "params": params})
        msg = q.get(timeout=timeout)
        if "error" in msg:
            raise RuntimeError(f"{method}: {msg['error']}")
        return msg.get("result")

    def notify(self, method, params):
        self._send({"jsonrpc": "2.0", "method": method, "params": params})

    def execute(self, command, args=None):
        params = {"command": command}
        if args is not None:
            params["arguments"] = args
        return self.request("workspace/executeCommand", params)


SETTINGS = {"AutomaticWorkspaceInit": True, "RanvierAnalysis": True, "RanvierCache": False}


def main():
    exe, root, out, open_file = sys.argv[1:5]
    timeout = int(sys.argv[5]) if len(sys.argv) > 5 else 900
    root = str(Path(root).resolve())
    log = open(out + ".server.log", "wb")
    lsp = Lsp(exe, log)
    lsp.request("initialize", {
        "processId": os.getpid(), "rootUri": uri(root), "rootPath": root,
        "capabilities": {"workspace": {"configuration": False}},
        "initializationOptions": SETTINGS,
    })
    lsp.notify("initialized", {})
    for f in open_file.split(";"):
        text = Path(f).read_text(encoding="utf-8")
        lsp.notify("textDocument/didOpen", {"textDocument": {"uri": uri(f), "languageId": "fsharp", "version": 0, "text": text}})
    open_file = open_file.split(";")[0]

    start = time.time()
    last, stable = None, 0
    while time.time() - start < timeout:
        time.sleep(3)
        status = lsp.execute("ranvier.status")
        if not status or not status.get("projects"):
            continue
        key = (status["stamp"], tuple((p["name"], p["built"]) for p in status["projects"]))
        built = all(p["built"] for p in status["projects"])
        stable = stable + 1 if key == last else 0
        last = key
        print(f"{time.time() - start:6.0f}s stamp={status['stamp']} built={built} " +
              ", ".join(f"{p['name']}:{p['nodes']}n/{p['writes']}w" for p in status["projects"]), flush=True)
        if built and stable >= int(os.environ.get('STABLE', '3')) and time.time() - start > int(os.environ.get('MINWAIT', '0')):
            break

    result = {"status": status}
    result["workspace"] = lsp.execute("ranvier.graph", [{"scope": "workspace", "uri": uri(open_file), "maxNodes": 2000}])
    files = sorted({n["at"]["file"] for n in result["workspace"]["nodes"]} | {w["at"]["file"] for w in result["workspace"]["writes"]})
    result["files"] = {f: lsp.execute("ranvier.graph", [{"scope": "file", "uri": uri(f), "maxNodes": 2000}]) for f in files}
    Path(out).write_text(json.dumps(result), encoding="utf-8")
    print(f"wrote {out}: {len(result['workspace']['nodes'])} nodes, {len(result['workspace']['writes'])} writes, "
          f"{len(result['workspace']['hazards'])} hazards, {len(files)} files", flush=True)
    try:
        lsp.request("shutdown", None, timeout=30)
        lsp.notify("exit", None)
    except Exception:
        pass
    time.sleep(2)
    if lsp.p.poll() is None:
        lsp.p.kill()


if __name__ == "__main__":
    main()
