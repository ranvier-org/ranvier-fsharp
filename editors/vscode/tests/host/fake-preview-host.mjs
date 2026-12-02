// A stand-in for `dotnet`, started by the spawn that run.mjs puts behind `require("child_process")`.
//
// `build ...`: prints RANVIER_FAKE_CONFIG's `lines` and exits with its `code`, `delayMs` later.
//
// `<Preview.Host.dll> -pipe <name> ...`: a preview host. It listens on the pipe the real host would create (\\.\pipe\<name>
// on Windows, elsewhere <Path.GetTempPath()>CoreFxPipe_<name>, that is $TMPDIR or /tmp/), sends `hello` to each client,
// and speaks the frames of Ranvier.View.Preview.Protocol. It reports to the test over the control socket
// RANVIER_FAKE_CONTROL, as JSON lines, and takes the test's orders there.
//
// Config: `protocol` (hello's, "1.0" by default), `linger` (ignore `close`), `child` (start a child process that lives
// until killed), `knobs` (the knobs a `restore` is applied to: a value whose JSON type differs from the knob's kind is
// rejected, as a host whose props type changed rejects it), `exitAtStart` (exit with that code before listening).
// A `protocol` of "1.1" adds `surface` to hello: "panel" when the host was started with -panel, else "window".
// Orders: `send` a message, `sendMany` messages in one write, `sendBinary` the bytes as one binary frame, `garbage`
// (a frame of an unknown kind), `print` lines to stdout, `printErr` lines to stderr, `drop` the client's connection,
// `exit` with a code.
import { spawn } from "node:child_process";
import { unlinkSync } from "node:fs";
import { connect, createServer } from "node:net";

const args = process.argv.slice(2);
const config = JSON.parse(process.env.RANVIER_FAKE_CONFIG || "{}");

if (args[0] === "build") {
  for (const line of config.lines ?? []) console.log(line);
  // A build that takes `delayMs` before it exits, so a test can save a file meanwhile
  setTimeout(() => (process.exitCode = config.code ?? 0), config.delayMs ?? 0);
} else {
  runHost();
}

function encode(message) {
  const payload = Buffer.from(JSON.stringify(message), "utf8");
  const header = Buffer.alloc(5);
  header.writeUInt32LE(payload.length, 0);
  header[4] = 0;
  return Buffer.concat([header, payload]);
}

function encodeBinary(bytes) {
  const header = Buffer.alloc(5);
  header.writeUInt32LE(bytes.length, 0);
  header[4] = 1;
  return Buffer.concat([header, Buffer.from(bytes)]);
}

function frameReader(onMessage) {
  let pending = Buffer.alloc(0);
  return (chunk) => {
    pending = Buffer.concat([pending, chunk]);
    while (pending.length >= 5) {
      const length = pending.readUInt32LE(0);
      if (pending.length < 5 + length) break;
      const kind = pending[4];
      const payload = pending.subarray(5, 5 + length);
      pending = pending.subarray(5 + length);
      onMessage(kind === 0 ? JSON.parse(payload.toString("utf8")) : { binary: [...payload] });
    }
  };
}

const kindOf = (json) => {
  const value = JSON.parse(json);
  return typeof value === "number" ? "int" : typeof value === "string" ? "string" : typeof value === "boolean" ? "bool" : "other";
};

function runHost() {
  const name = args[args.indexOf("-pipe") + 1];
  // .NET's Path.GetTempPath() on Unix: $TMPDIR with a trailing slash, else /tmp/
  const temp = process.env.TMPDIR ? (process.env.TMPDIR.endsWith("/") ? process.env.TMPDIR : process.env.TMPDIR + "/") : "/tmp/";
  const path = process.platform === "win32" ? `\\\\.\\pipe\\${name}` : `${temp}CoreFxPipe_${name}`;
  const control = connect(process.env.RANVIER_FAKE_CONTROL);
  let exiting = false;
  const report = (event) => { if (!exiting) control.write(JSON.stringify(event) + "\n"); };
  let client = null;
  const send = (message) => client?.write(encode(message));
  let server = null;
  // Stops taking clients first, so the extension cannot reconnect to a host that is on its way out
  const exit = (code) => {
    if (exiting) return;
    exiting = true;
    server?.close();
    client?.destroy();
    control.end(() => process.exit(code));
  };

  const onMessage = (message) => {
    report({ event: "received", message });
    if (message.t === "close" && !config.linger) {
      exit(0);
    } else if (message.t === "restore") {
      const knobs = config.knobs ?? [];
      const items = knobs.map((knob) => {
        const restored = message.values.find((v) => v.path === knob.path);
        return restored && kindOf(restored.value) === knob.kind ? { ...knob, value: restored.value } : knob;
      });
      const rejected = message.values.filter((v) => !items.some((i) => i.path === v.path && i.value === v.value)).map((v) => v.path);
      if (rejected.length > 0) send({ t: "status", state: "applied", ms: 0, diagnostics: [], detail: `restore: ${rejected.join(", ")} rejected` });
      send({ t: "knobs", key: message.key, items, stylesheets: [] });
    }
  };

  server = createServer((socket) => {
    if (exiting) return socket.destroy();
    client = socket;
    socket.on("data", frameReader(onMessage));
    socket.on("error", () => {});
    socket.on("close", () => { if (client === socket) client = null; });
    send({ t: "hello", protocol: config.protocol ?? "1.0", pid: process.pid, project: args[args.indexOf("-project") + 1], ranvierView: "0.9.0", ...(config.protocol === "1.1" ? { surface: args.includes("-panel") ? "panel" : "window" } : {}) });
    report({ event: "connected" });
  });

  let buffered = "";
  control.on("data", (chunk) => {
    buffered += chunk.toString("utf8");
    let newline;
    while ((newline = buffered.indexOf("\n")) >= 0) {
      const order = JSON.parse(buffered.slice(0, newline));
      buffered = buffered.slice(newline + 1);
      if (order.send) send(order.send);
      if (order.sendMany) client?.write(Buffer.concat(order.sendMany.map(encode)));
      if (order.sendBinary) client?.write(encodeBinary(order.sendBinary));
      if (order.garbage) client?.write(Buffer.from([1, 0, 0, 0, 9, 0]));
      if (order.print) for (const line of order.print) console.log(line);
      if (order.printErr) for (const line of order.printErr) console.error(line);
      if (order.drop) client?.destroy();
      if (order.exit !== undefined) exit(order.exit);
    }
  });
  control.on("error", () => { if (!exiting) process.exit(1); });
  if (process.platform !== "win32") process.on("exit", () => { try { unlinkSync(path); } catch {} });
  control.on("connect", () => {
    report({ event: "started", argv: args, pid: process.pid, path });
    if (config.exitAtStart !== undefined) return exit(config.exitAtStart);
    if (config.child) {
      const child = spawn(process.execPath, ["-e", "setInterval(() => {}, 1000)"], { stdio: "ignore" });
      report({ event: "child", pid: child.pid });
    }
    server.listen(path);
  });
}
