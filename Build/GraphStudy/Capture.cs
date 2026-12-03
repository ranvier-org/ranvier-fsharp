using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace GraphStudy;

public static partial class Study
{
    private sealed class LspCapture : IDisposable
    {
        private readonly Process server;
        private readonly Stream log;
        private readonly Task stderr;
        private int id;
        private static JsonObject Settings() => new() { ["AutomaticWorkspaceInit"] = true, ["RanvierAnalysis"] = true, ["RanvierCache"] = false };
        public LspCapture(string exe, string output)
        {
            log = File.Create(output + ".server.log");
            server = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true });
            stderr = server.StandardError.BaseStream.CopyToAsync(log);
        }
        private void Send(JsonObject msg)
        {
            msg["jsonrpc"] = "2.0";
            var bytes = Encoding.UTF8.GetBytes(Json(msg));
            var stream = server.StandardInput.BaseStream;
            stream.Write(Encoding.ASCII.GetBytes($"Content-Length: {bytes.Length}\r\n\r\n"));
            stream.Write(bytes);
            stream.Flush();
        }
        private async Task<JsonNode> ReadMessage(CancellationToken token)
        {
            var stream = server.StandardOutput.BaseStream;
            var one = new byte[1];
            var header = new List<byte>();
            while (true)
            {
                await stream.ReadExactlyAsync(one, token);
                header.Add(one[0]);
                var n = header.Count;
                if (n >= 4 && header[n - 4] == 13 && header[n - 3] == 10 && header[n - 2] == 13 && header[n - 1] == 10) break;
                if (n > 65536) throw new InvalidDataException("LSP headers exceeded 64 KiB");
            }
            var line = Encoding.ASCII.GetString(header.ToArray()).Split("\r\n").First(s => s.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
            var body = new byte[int.Parse(line.Split(':')[1])];
            await stream.ReadExactlyAsync(body, token);
            return JsonNode.Parse(body);
        }
        private JsonNode Request(string method, JsonNode args, int timeout = 600)
        {
            int request = ++id;
            Send(new JsonObject { ["method"] = method, ["params"] = args, ["id"] = request });
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(timeout));
            while (true)
            {
                var msg = ReadMessage(stop.Token).GetAwaiter().GetResult();
                if (msg["id"] == null) continue;
                if (msg["method"] != null)
                {
                    JsonNode result = null;
                    if (msg.S("method") == "workspace/configuration") result = new JsonArray(msg["params"].Rows("items").Select(_ => (JsonNode)Settings()).ToArray());
                    Send(new JsonObject { ["id"] = msg["id"].DeepClone(), ["result"] = result });
                }
                else if ((int)msg["id"] == request)
                {
                    if (msg["error"] != null) throw new InvalidDataException(method + ": " + Json(msg["error"]));
                    return msg["result"]?.DeepClone();
                }
            }
        }
        public void Notify(string method, JsonNode args) => Send(new JsonObject { ["method"] = method, ["params"] = args });
        public void Init(string root)
        {
            Request("initialize", new JsonObject
            {
                ["processId"] = Environment.ProcessId,
                ["rootUri"] = UriFor(root),
                ["rootPath"] = root,
                ["capabilities"] = new JsonObject { ["workspace"] = new JsonObject { ["configuration"] = false } },
                ["initializationOptions"] = Settings()
            });
            Notify("initialized", new JsonObject());
        }
        public JsonNode Execute(string command, JsonArray args = null)
        {
            var p = new JsonObject { ["command"] = command };
            if (args != null) p["arguments"] = args;
            return Request("workspace/executeCommand", p);
        }
        public void Shutdown() { Request("shutdown", null, 30); Notify("exit", null); }
        public void Dispose()
        {
            try { if (!server.WaitForExit(2000)) server.Kill(true); stderr.GetAwaiter().GetResult(); }
            finally { server.Dispose(); log.Dispose(); }
        }
    }
    private static string UriFor(string path) => new Uri(Path.GetFullPath(path)).AbsoluteUri;
    public static void Dump(string server, string root, string output, string openFiles, int timeout)
    {
        using var lsp = new LspCapture(server, output);
        lsp.Init(Path.GetFullPath(root));
        var paths = openFiles.Split(';');
        foreach (var path in paths) lsp.Notify("textDocument/didOpen", new JsonObject
        {
            ["textDocument"] = new JsonObject
            {
                ["uri"] = UriFor(path),
                ["languageId"] = "fsharp",
                ["version"] = 0,
                ["text"] = File.ReadAllText(path)
            }
        });
        var start = Stopwatch.StartNew();
        string previous = null; int stable = 0;
        JsonNode status = null;
        while (start.Elapsed.TotalSeconds < timeout)
        {
            Thread.Sleep(3000);
            status = lsp.Execute("ranvier.status");
            if (status == null || !status.Rows("projects").Any()) continue;
            var projects = status.Rows("projects").ToArray();
            var key = Json(status["stamp"]) + " " + string.Join("\n", projects.Select(p => p.S("name") + " " + p.Flag("built")));
            stable = key == previous ? stable + 1 : 0;
            previous = key;
            var built = projects.All(p => p.Flag("built"));
            Console.WriteLine($"{start.Elapsed.TotalSeconds,6:F0}s stamp={status["stamp"]} built={built} " + string.Join(", ", projects.Select(p => $"{p["name"]}:{p["nodes"]}n/{p["writes"]}w")));
            if (built && stable >= int.Parse(Environment.GetEnvironmentVariable("STABLE") ?? "3") && start.Elapsed.TotalSeconds > int.Parse(Environment.GetEnvironmentVariable("MINWAIT") ?? "0")) break;
        }
        JsonNode Graph(string scope, string file) => lsp.Execute("ranvier.graph", new JsonArray(new JsonObject { ["scope"] = scope, ["uri"] = UriFor(file), ["maxNodes"] = 2000 }));
        var workspace = Graph("workspace", paths[0]);
        var files = new JsonObject();
        foreach (var file in workspace.Rows("nodes").Concat(workspace.Rows("writes")).Select(n => n["at"].S("file")).Distinct().Order(StringComparer.Ordinal)) files[file] = Graph("file", file);
        Save(output, new JsonObject { ["status"] = status, ["workspace"] = workspace, ["files"] = files });
        Console.WriteLine($"wrote {output}: {workspace.Rows("nodes").Count()} nodes, {workspace.Rows("writes").Count()} writes, {workspace.Rows("hazards").Count()} hazards, {files.Count} files");
        try { lsp.Shutdown(); } catch (Exception e) when (e is IOException or OperationCanceledException or InvalidDataException) { Console.Error.WriteLine(e.Message); }
    }
}
