// PreviewHost against fake-preview-host.mjs: the build and host command lines, the messages over the pipe, the knob values
// restored after a restart, the exits, the protocol check and stop. `createFakeDotnet` gives run.mjs the `child_process`
// that the extension gets: `dotnet` starts the fake, which reports to this file over a control socket.
import * as realChildProcess from "node:child_process";
import { randomBytes } from "node:crypto";
import { mkdtempSync, rmSync, unlinkSync } from "node:fs";
import Module from "node:module";
import { createServer } from "node:net";
import { tmpdir } from "node:os";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import { build } from "esbuild";

const here = dirname(fileURLToPath(import.meta.url));
const root = join(here, "..", "..");
const fakeScript = join(here, "fake-preview-host.mjs");

const wait = (ms) => new Promise((r) => setTimeout(r, ms));
const until = async (condition, ms = 10000) => {
  const end = Date.now() + ms;
  while (!condition()) {
    if (Date.now() > end) return false;
    await wait(10);
  }
  return true;
};
const isAlive = (pid) => {
  try {
    process.kill(pid, 0);
    return true;
  } catch (e) {
    return e.code === "EPERM";
  }
};

/// The `child_process` the extension gets: `spawn("dotnet", ...)` runs fake-preview-host.mjs with the same arguments and
/// `dotnet.build` or `dotnet.host` as its config, records the call in `dotnet.spawns`, and anything else runs as asked.
/// Each fake host that starts is added to `dotnet.hosts`.
export function createFakeDotnet() {
  const id = randomBytes(6).toString("hex");
  const controlPath = process.platform === "win32" ? `\\\\.\\pipe\\ranvier-fake-control-${id}` : join(tmpdir(), `ranvier-fake-control-${id}.sock`);
  const dotnet = { build: { lines: ["Build succeeded."], code: 0 }, host: {}, spawns: [], hosts: [] };

  const server = createServer((socket) => {
    let host = null;
    let buffered = "";
    socket.on("data", (chunk) => {
      buffered += chunk.toString("utf8");
      let newline;
      while ((newline = buffered.indexOf("\n")) >= 0) {
        const event = JSON.parse(buffered.slice(0, newline));
        buffered = buffered.slice(newline + 1);
        if (event.event === "started") {
          const order = (o) => socket.write(JSON.stringify(o) + "\n");
          host = {
            argv: event.argv, pid: event.pid, path: event.path, received: [], connections: 0, child: 0, exited: false,
            send: (message) => order({ send: message }),
            print: (lines) => order({ print: lines }),
            drop: () => order({ drop: true }),
            exit: (code) => order({ exit: code }),
          };
          dotnet.hosts.push(host);
        } else if (event.event === "received") host.received.push(event.message);
        else if (event.event === "connected") host.connections++;
        else if (event.event === "child") host.child = event.pid;
      }
    });
    socket.on("error", () => {});
    socket.on("close", () => { if (host) host.exited = true; });
  });
  dotnet.ready = new Promise((resolve) => server.listen(controlPath, resolve));
  dotnet.close = () => new Promise((resolve) => server.close(() => resolve()));

  dotnet.childProcess = {
    ...realChildProcess,
    spawn(command, args, options) {
      if (command !== "dotnet") return realChildProcess.spawn(command, args, options);
      dotnet.spawns.push({ command, args: [...args], options });
      const config = args[0] === "build" ? dotnet.build : dotnet.host;
      const env = { ...process.env, ...(options?.env ?? {}), RANVIER_FAKE_CONTROL: controlPath, RANVIER_FAKE_CONFIG: JSON.stringify(config) };
      return realChildProcess.spawn(process.execPath, [fakeScript, ...args], { ...options, env });
    },
  };
  return dotnet;
}

export async function runPreviewHostTests({ vscode, check, dotnet }) {
  await dotnet.ready;
  const scratch = mkdtempSync(join(tmpdir(), "ranvier-host-"));
  let H = null;
  try {
    // PreviewHost is not in dist/extension.js until the preview commands use it: bundle it with the Client it logs
    // through and the wire's Frame, one copy of each module
    const out = (p) => JSON.stringify(join(root, "src/Ranvier.VSCode/fickl-out", p).replaceAll("\\", "/"));
    const outfile = join(scratch, "PreviewHost.cjs");
    await build({
      stdin: {
        contents: `export * from ${out("PreviewHost.js")};\nexport { attach } from ${out("Client.js")};\nexport { Frame } from ${out("Ranvier.VSCode.Core/PreviewWire.js")};\n`,
        resolveDir: root,
        loader: "js",
      },
      outfile, bundle: true, platform: "node", format: "cjs", target: "node20", external: ["vscode"], logLevel: "warning",
    });
    H = Module.createRequire(import.meta.url)(outfile);
    const channel = vscode.window.createOutputChannel("Ranvier");
    H.attach(channel, false);

    const json = (message) => new H.Frame(0, [JSON.stringify(message)]);
    const watch = (host) => {
      const seen = { states: [], messages: [], lines: [] };
      host.onState.AddHandler((_, s) => seen.states.push(s));
      host.onMessage.AddHandler((_, f) => seen.messages.push(f.tag === 0 ? JSON.parse(f.fields[0]) : { binary: f.fields[0] }));
      host.onOutput.AddHandler((_, l) => seen.lines.push(l));
      return seen;
    };
    const hostsBefore = () => dotnet.hosts.length;
    const builds = (folder) => dotnet.spawns.filter((s) => s.args[0] === "build" && s.args[1].startsWith(folder.fsPath)).length;

    const folder = vscode.Uri.file(join(scratch, "App-0a1b2c3d"));
    const project = { path: join(scratch, "My App", "App.fsproj"), name: "App", targetFramework: "net10.0", ranvierView: "Ranvier.View/0.9.0", hmr: null, cssBindings: false };
    const propsFile = join(folder.fsPath, "props", "App.Widgets.counter.fs");
    const knobs = [
      { path: "count", label: "count", kind: "int", item: null, choices: [], value: "3", readOnly: false, signal: true },
      { path: "label", label: "label", kind: "string", item: null, choices: [], value: "\"a\"", readOnly: false, signal: false },
      { path: "shown", label: "shown", kind: "readonly", item: null, choices: [], value: "Some 1", readOnly: true, signal: false },
    ];

    // One host per project path
    const host = H.forProject(project.path);
    check(host === H.forProject(project.path) && host !== H.forProject(project.path + ".other"), "forProject keeps one host per project path");
    check(host.State === "stopped", `a new host is stopped (${host.State})`);
    const seen = watch(host);

    // start builds the harness, then runs its host with the props folder, the key and a pipe
    dotnet.build = { lines: ["  App -> App.dll", "Build succeeded."], code: 0 };
    dotnet.host = { protocol: "1.0" };
    const first = hostsBefore();
    await host.start(folder, project, "App.Widgets.counter", propsFile, true);
    const fake = dotnet.hosts[first];
    const buildCall = dotnet.spawns.find((s) => s.args[0] === "build");
    check(JSON.stringify(buildCall?.args) === JSON.stringify(["build", join(folder.fsPath, "Preview.Host.fsproj"), "-c", "Debug", "-nologo"]), `the harness is built in Debug (${buildCall?.args?.join(" ")})`);
    const pipe = fake?.argv?.[fake.argv.indexOf("-pipe") + 1] ?? "";
    const argv = [join(folder.fsPath, "bin", "Debug", "net10.0", "Preview.Host.dll"), "-project", project.path, "-props", join(folder.fsPath, "props"), "-open", "App.Widgets.counter", "-pipe", pipe, "-css"];
    check(JSON.stringify(fake?.argv) === JSON.stringify(argv), `the host gets the exact argv, the path with a space as one argument (${JSON.stringify(fake?.argv)})`);
    check(/^ranvier-preview-[0-9a-f]{16}$/.test(pipe), `the pipe is ranvier-preview-<16 hex> (${pipe})`);
    check(dotnet.spawns.indexOf(buildCall) < dotnet.spawns.findIndex((s) => s.args[0] !== "build"), "the build runs before the host");
    check(JSON.stringify(seen.states) === JSON.stringify(["building", "starting", "running"]), `building, starting, then running (${seen.states.join(", ")})`);
    check(seen.lines.includes("Build succeeded.") && channel.lines.some((l) => l.includes("Build succeeded.")), "the build output reaches onOutput and the Ranvier channel");

    // The host's messages arrive as frames
    fake.send({ t: "status", state: "ready", ms: 0, diagnostics: [], detail: "" });
    fake.send({ t: "knobs", key: "App.Widgets.counter", items: knobs, stylesheets: [] });
    await until(() => seen.messages.some((m) => m.t === "knobs"));
    check(seen.messages[0]?.t === "hello" && seen.messages[0].protocol === "1.0", "hello arrives first");
    check(seen.messages.some((m) => m.t === "knobs" && m.items.length === 3), "and the knobs");
    check(host.Ready === true, "status ready marks the host ready");

    // Frames the extension sends reach the host; the panel's set and the host's knob are remembered
    host.send(json({ t: "set", path: "label", value: "\"b\"" }));
    fake.send({ t: "knob", path: "count", value: "7" });
    await until(() => fake.received.some((m) => m.t === "set") && seen.messages.some((m) => m.t === "knob"));
    check(fake.received.some((m) => m.t === "set" && m.value === "\"b\""), "send writes a frame to the host");

    // Exit code 3: rebuild, restart, and restore the remembered values right after hello. The new host's count is a string
    // knob now, so it rejects 7, and the restore goes on with the label (Review Focus 4)
    dotnet.host = { protocol: "1.0", knobs: [{ ...knobs[0], kind: "string", value: "\"\"" }, knobs[1]] };
    const buildsBefore = builds(folder);
    fake.exit(3);
    await until(() => dotnet.hosts.length > first + 1 && dotnet.hosts[first + 1].received.length > 0);
    const second = dotnet.hosts[first + 1];
    check(builds(folder) === buildsBefore + 1, "exit 3 rebuilds");
    check(second !== undefined && second.argv.includes("App.Widgets.counter"), "then starts the host again");
    const restore = second?.received?.[0];
    const restored = Object.fromEntries((restore?.values ?? []).map((v) => [v.path, v.value]));
    check(restore?.t === "restore" && restore.key === "App.Widgets.counter", `the first message after hello is restore (${JSON.stringify(restore)})`);
    check(restored.count === "7" && restored.label === "\"b\"" && !("shown" in restored), `with the remembered values, readonly ones left out (${JSON.stringify(restored)})`);
    await until(() => seen.messages.filter((m) => m.t === "knobs").length >= 2);
    const after = seen.messages.filter((m) => m.t === "knobs").at(-1);
    check(after?.items?.find((i) => i.path === "label")?.value === "\"b\"" && after.items.find((i) => i.path === "count")?.value === "\"\"", "the rejected value keeps the host's default, the other is restored");
    check(seen.messages.some((m) => m.t === "status" && m.detail === "restore: count rejected"), "the rejection's status reaches onMessage");
    check(host.State === "running", `and the host runs on (${host.State})`);

    // An open waits for status ready on the new host
    host.send(json({ t: "open", key: "App.Widgets.other", file: join(folder.fsPath, "props", "App.Widgets.other.fs") }));
    await wait(300);
    check(!second.received.some((m) => m.t === "open"), "an open before status ready waits");
    second.send({ t: "status", state: "ready", ms: 0, diagnostics: [], detail: "" });
    await until(() => second.received.some((m) => m.t === "open"));
    check(second.received.some((m) => m.t === "open" && m.key === "App.Widgets.other"), "and goes once the host is ready");
    check(host.Key === "App.Widgets.other", `the open key follows the open sent (${host.Key})`);

    // A connection the host drops is made again, with hello and no second restore
    second.drop();
    await until(() => second.connections === 2 && host.State === "running");
    await wait(100);
    check(second.connections === 2 && second.received.filter((m) => m.t === "restore").length === 1, `a dropped connection is made again, without a second restore (${second.connections})`);
    check(seen.messages.filter((m) => m.t === "hello").length === 3 && host.State === "running", "its hello arrives, and the host runs on");

    // stop sends close; a host that exits on it ends at once
    const stopping = Date.now();
    await host.stop();
    const stopTook = Date.now() - stopping;
    check(second.received.some((m) => m.t === "close"), "stop sends close");
    check(stopTook < 1500 && host.State === "stopped", `a host that closes stops at once (${stopTook} ms, ${host.State})`);
    check(await until(() => !isAlive(second.pid), 2000), "and its process is gone");

    // A build that fails on files the host of another window holds: failed, with that text, and no retry
    const locked = H.forProject(join(scratch, "Locked", "Locked.fsproj"));
    const lockedFolder = vscode.Uri.file(join(scratch, "Locked-11111111"));
    const lockedSeen = watch(locked);
    dotnet.build = {
      lines: [`C:\\Program Files\\dotnet\\sdk\\10.0.403\\Microsoft.Common.CurrentVersion.targets(5034,5): error MSB3027: Could not copy "obj\\Debug\\net10.0\\Preview.Host.dll" to "bin\\Debug\\net10.0\\Preview.Host.dll". Exceeded retry count of 10. Failed. The file is locked by: "Preview.Host (4242)" [${lockedFolder.fsPath}\\Preview.Host.fsproj]`, "Build FAILED."],
      code: 1,
    };
    const hostsAtLock = dotnet.hosts.length;
    await locked.start(lockedFolder, { ...project, path: join(scratch, "Locked", "Locked.fsproj") }, "Locked.view", "", false);
    await wait(500);
    check(locked.State === "failed" && locked.Reason === "a preview of this project is running in another window", `a locked harness build fails with the other-window text (${locked.State}: ${locked.Reason})`);
    check(builds(lockedFolder) === 1 && dotnet.hosts.length === hostsAtLock, "with no second build and no host");
    check(JSON.stringify(lockedSeen.states) === JSON.stringify(["building", "failed"]), `building, then failed (${lockedSeen.states.join(", ")})`);
    check(locked.Output.includes("Build FAILED."), "the build's output is kept");

    // Another build failure is failed with the build's output, and no host either
    dotnet.build = { lines: ["Program.fs(3,1): error FS0039: The value 'x' is not defined. [Preview.Host.fsproj]"], code: 1 };
    await locked.start(lockedFolder, { ...project, path: join(scratch, "Locked", "Locked.fsproj") }, "Locked.view", "", false);
    check(locked.State === "failed" && locked.Reason !== "a preview of this project is running in another window" && locked.Output.some((l) => l.includes("FS0039")), `another build failure is failed with its output (${locked.Reason})`);
    dotnet.build = { lines: ["Build succeeded."], code: 0 };

    // A host that lingers after close is killed, with its child processes, 2 s after stop
    const lingering = H.forProject(join(scratch, "Linger", "Linger.fsproj"));
    dotnet.host = { protocol: "1.0", linger: true, child: true };
    const lingerAt = dotnet.hosts.length;
    await lingering.start(vscode.Uri.file(join(scratch, "Linger-22222222")), { ...project, path: join(scratch, "Linger", "Linger.fsproj") }, "Linger.view", "", false);
    const lingerFake = dotnet.hosts[lingerAt];
    await until(() => lingerFake?.child > 0);
    check(lingering.State === "running" && isAlive(lingerFake.pid) && isAlive(lingerFake.child), "a lingering host and its child run");
    const killing = Date.now();
    await lingering.stop();
    const killTook = Date.now() - killing;
    check(lingerFake.received.some((m) => m.t === "close"), "stop sends it close");
    check(killTook >= 1900 && killTook < 5000, `and kills it 2 s later (${killTook} ms)`);
    check(await until(() => !isAlive(lingerFake.pid) && !isAlive(lingerFake.child), 3000), "the host and its child are gone");
    check(lingering.State === "stopped", `the host is stopped (${lingering.State})`);

    // A host of a newer protocol: failed with the text that names what to update, and stopped
    const newer = H.forProject(join(scratch, "Newer", "Newer.fsproj"));
    dotnet.host = { protocol: "2.0" };
    const newerAt = dotnet.hosts.length;
    await newer.start(vscode.Uri.file(join(scratch, "Newer-33333333")), { ...project, path: join(scratch, "Newer", "Newer.fsproj") }, "Newer.view", "", false);
    const newerFake = dotnet.hosts[newerAt];
    check(newer.State === "failed" && newer.Reason === "this extension is too old for the project's Ranvier.View (protocol 2.0); update Ranvier for F#", `a major-2 host fails (${newer.State}: ${newer.Reason})`);
    check(await until(() => newerFake.received.some((m) => m.t === "close") && !isAlive(newerFake.pid), 3000), "and is stopped");
    check(newer.State === "failed", "it stays failed once stopped");
    // and of an older one
    dotnet.host = { protocol: "0.9" };
    await newer.start(vscode.Uri.file(join(scratch, "Newer-33333333")), { ...project, path: join(scratch, "Newer", "Newer.fsproj") }, "Newer.view", "", false);
    check(newer.Reason === "the project's Ranvier.View is too old for this extension (protocol 0.9)", `a major-0 host names the project's Ranvier.View (${newer.Reason})`);
    await until(() => !isAlive(dotnet.hosts.at(-1).pid), 3000);

    // Exit code 2 (arguments, pipe or project refused): failed with the host's output, no restart
    const refused = H.forProject(join(scratch, "Refused", "Refused.fsproj"));
    dotnet.host = { protocol: "1.0" };
    const refusedAt = dotnet.hosts.length;
    await refused.start(vscode.Uri.file(join(scratch, "Refused-44444444")), { ...project, path: join(scratch, "Refused", "Refused.fsproj") }, "Refused.view", "", false);
    const refusedFake = dotnet.hosts[refusedAt];
    refusedFake.print(["[hmr] the pipe name is in use", "[hmr] usage: ..."]);
    await until(() => refused.Output.includes("[hmr] usage: ..."));
    refusedFake.exit(2);
    await until(() => refused.State !== "running");
    await wait(500);
    check(refused.State === "failed" && refused.Output.includes("[hmr] the pipe name is in use"), `exit 2 is failed with the host's output (${refused.State})`);
    check(dotnet.hosts.length === refusedAt + 1, "and no restart");

    // Any other exit: stopped, with the last 50 lines
    const crashed = H.forProject(join(scratch, "Crashed", "Crashed.fsproj"));
    const crashedAt = dotnet.hosts.length;
    await crashed.start(vscode.Uri.file(join(scratch, "Crashed-55555555")), { ...project, path: join(scratch, "Crashed", "Crashed.fsproj") }, "Crashed.view", "", false);
    const crashedFake = dotnet.hosts[crashedAt];
    crashedFake.print(Array.from({ length: 60 }, (_, i) => `line ${i + 1}`));
    await until(() => crashed.Output.includes("line 60"));
    crashedFake.exit(1);
    await until(() => crashed.State !== "running");
    await wait(300);
    check(crashed.State === "stopped" && crashed.Output.length === 50 && crashed.Output[0] === "line 11" && crashed.Output.at(-1) === "line 60", `another exit is stopped with the last 50 lines (${crashed.State}, ${crashed.Output.length})`);
    check(dotnet.hosts.length === crashedAt + 1, "and no restart");

    // A host that asks for a restart at each start is not restarted a sixth time within a minute
    const looping = H.forProject(join(scratch, "Loop", "Loop.fsproj"));
    dotnet.host = { exitAtStart: 3 };
    const loopAt = dotnet.hosts.length;
    await looping.start(vscode.Uri.file(join(scratch, "Loop-77777777")), { ...project, path: join(scratch, "Loop", "Loop.fsproj") }, "Loop.view", "", false);
    await wait(300);
    check(looping.State === "failed" && looping.Reason === "the preview host asked for a restart 6 times within a minute" && dotnet.hosts.length - loopAt === 6, `a restart loop fails after 6 hosts (${looping.State}: ${looping.Reason}, ${dotnet.hosts.length - loopAt})`);
    dotnet.host = { protocol: "1.0" };

    // The Unix pipe path: <tmpdir>/CoreFxPipe_<name>, where .NET's NamedPipeServerStream listens
    if (process.platform === "win32") {
      console.log("SKIP the Unix pipe path (Windows)");
    } else {
      const unix = H.forProject(join(scratch, "Unix", "Unix.fsproj"));
      const unixAt = dotnet.hosts.length;
      await unix.start(vscode.Uri.file(join(scratch, "Unix-66666666")), { ...project, path: join(scratch, "Unix", "Unix.fsproj") }, "Unix.view", "", false);
      const unixFake = dotnet.hosts[unixAt];
      const name = unixFake.argv[unixFake.argv.indexOf("-pipe") + 1];
      // The fake reports its connection over the control socket, which can arrive after the hello
      await until(() => unixFake.connections > 0, 2000);
      check(unixFake.path === join(tmpdir(), `CoreFxPipe_${name}`) && unix.State === "running" && unixFake.connections === 1, `the host is reached at <tmpdir>/CoreFxPipe_<name> (${unixFake.path})`);
      await unix.stop();
    }
  } finally {
    if (H) await H.stopAll();
    const alive = dotnet.hosts.filter((h) => isAlive(h.pid) || (h.child > 0 && isAlive(h.child)));
    check(alive.length === 0, `no fake host is left running (${alive.map((h) => h.pid).join(", ")})`);
    // A killed host leaves its Unix socket file, as a killed .NET host would
    if (process.platform !== "win32") for (const h of dotnet.hosts) try { unlinkSync(h.path); } catch {}
    await dotnet.close();
    rmSync(scratch, { recursive: true, force: true });
  }
}
