// PreviewHost against fake-preview-host.mjs: the build and host command lines, the messages over the pipe, the knob values
// restored after a restart, the exits, the protocol check and stop. `createFakeDotnet` gives run.mjs the `child_process`
// that the extension gets: `dotnet` starts the fake, which reports to this file over a control socket.
import * as realChildProcess from "node:child_process";
import { randomBytes } from "node:crypto";
import { mkdtempSync, rmSync, unlinkSync } from "node:fs";
import Module from "node:module";
import { createServer } from "node:net";
import { tmpdir } from "node:os";
import { dirname, join, sep } from "node:path";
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
            printErr: (lines) => order({ printErr: lines }),
            drop: () => order({ drop: true }),
            sendMany: (messages) => order({ sendMany: messages }),
            sendBinary: (bytes) => order({ sendBinary: [...bytes] }),
            garbage: () => order({ garbage: true }),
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

    // One host per project file, by its full path, and on Windows whatever the case
    const host = H.forProject(project.path);
    const roundabout = [scratch, "My App", "..", "My App", "App.fsproj"].join(sep);
    check(host === H.forProject(project.path) && host === H.forProject(roundabout) && host !== H.forProject(project.path + ".other"), "forProject keeps one host per project file");
    if (process.platform === "win32") check(host === H.forProject(project.path.toUpperCase()) && host === H.forProject(project.path.toLowerCase()), "whatever the case on Windows");
    check(host.State === "stopped", `a new host is stopped (${host.State})`);
    const seen = watch(host);

    // start builds the harness, then runs its host with the props folder, the key and a pipe
    dotnet.build = { lines: ["  App -> App.dll", "Build succeeded."], code: 0 };
    dotnet.host = { protocol: "1.0" };
    const first = hostsBefore();
    await host.start(folder, project, "App.Widgets.counter", propsFile, true);
    const fake = dotnet.hosts[first];
    // run.mjs's earlier tests spawn too: the spawns of this folder are this test's
    const buildCall = dotnet.spawns.find((s) => s.args[0] === "build" && s.args[1].startsWith(folder.fsPath));
    check(JSON.stringify(buildCall?.args) === JSON.stringify(["build", join(folder.fsPath, "Preview.Host.fsproj"), "-c", "Debug", "-nologo"]), `the harness is built in Debug (${buildCall?.args?.join(" ")})`);
    const pipe = fake?.argv?.[fake.argv.indexOf("-pipe") + 1] ?? "";
    const argv = [join(folder.fsPath, "bin", "Debug", "net10.0", "Preview.Host.dll"), "-project", project.path, "-props", join(folder.fsPath, "props"), "-open", "App.Widgets.counter", "-pipe", pipe, "-css"];
    check(JSON.stringify(fake?.argv) === JSON.stringify(argv), `the host gets the exact argv, the path with a space as one argument (${JSON.stringify(fake?.argv)})`);
    check(/^ranvier-preview-[0-9a-f]{16}$/.test(pipe), `the pipe is ranvier-preview-<16 hex> (${pipe})`);
    const hostCall = dotnet.spawns.findIndex((s) => s.args[0] !== "build" && s.args[0].startsWith(folder.fsPath));
    check(!!buildCall && dotnet.spawns.indexOf(buildCall) < hostCall, "the build runs before the host");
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
    const otherWindow = "a preview of this project is already running (another window, or a host left from an earlier session)";
    check(locked.State === "failed" && locked.Reason === otherWindow, `a locked harness build fails with the already-running text (${locked.State}: ${locked.Reason})`);
    check(builds(lockedFolder) === 1 && dotnet.hosts.length === hostsAtLock, "with no second build and no host");
    check(JSON.stringify(lockedSeen.states) === JSON.stringify(["building", "failed"]), `building, then failed (${lockedSeen.states.join(", ")})`);
    check(locked.Output.includes("Build FAILED."), "the build's output is kept");

    // A copy that fails for another reason, such as a path past Windows' limit, is no lock: every error line of the harness
    // ends with its project's name, Preview.Host.fsproj (found by the final fix wave's end to end)
    dotnet.build = {
      lines: [`C:\\Program Files\\dotnet\\sdk\\10.0.404\\Microsoft.Common.CurrentVersion.targets(5096,5): error MSB3021: Unable to copy file "C:\\Users\\me\\.nuget\\packages\\ppy.sdl3-cs\\2026.1002.1\\runtimes\\ios\\native\\SDL3.xcframework\\ios-arm64_x86_64-simulator\\SDL3.framework\\Info.plist" to "bin\\Debug\\net10.0\\runtimes\\ios\\native\\SDL3.xcframework\\ios-arm64_x86_64-simulator\\SDL3.framework\\Info.plist". Path: ${lockedFolder.fsPath}\\bin\\Debug\\net10.0\\runtimes\\ios exceeds the OS max path limit. The fully qualified file name must be less than 260 characters. [${lockedFolder.fsPath}\\Preview.Host.fsproj]`, "Build FAILED."],
      code: 1,
    };
    await locked.start(lockedFolder, { ...project, path: join(scratch, "Locked", "Locked.fsproj") }, "Locked.view", "", false);
    check(locked.State === "failed" && locked.Reason === "the preview harness did not build (dotnet build exited with 1)", `a copy past the path limit is a failed build, not a running preview (${locked.Reason})`);
    // MSB3021's lock text, without the process's name
    dotnet.build = {
      lines: [`C:\\Program Files\\dotnet\\sdk\\10.0.404\\Microsoft.Common.CurrentVersion.targets(5096,5): error MSB3021: Unable to copy file "obj\\Debug\\net10.0\\Preview.Host.dll" to "bin\\Debug\\net10.0\\Preview.Host.dll". The process cannot access the file '${lockedFolder.fsPath}\\bin\\Debug\\net10.0\\Preview.Host.dll' because it is being used by another process. [${lockedFolder.fsPath}\\Preview.Host.fsproj]`],
      code: 1,
    };
    await locked.start(lockedFolder, { ...project, path: join(scratch, "Locked", "Locked.fsproj") }, "Locked.view", "", false);
    check(locked.Reason === otherWindow, `a harness file in use is a running preview (${locked.Reason})`);

    // Another build failure is failed with the build's output, and no host either
    dotnet.build = { lines: ["Program.fs(3,1): error FS0039: The value 'x' is not defined. [Preview.Host.fsproj]"], code: 1 };
    await locked.start(lockedFolder, { ...project, path: join(scratch, "Locked", "Locked.fsproj") }, "Locked.view", "", false);
    check(locked.State === "failed" && locked.Reason !== otherWindow && locked.Output.some((l) => l.includes("FS0039")), `another build failure is failed with its output (${locked.Reason})`);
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

    // Exit code 2 (the host cannot start or go on): failed with the host's output and, as the reason, the last lines of
    // its standard error, no restart (review Important 5a). Hmr 0.2.0 prints the reason, then the usage line
    const refused = H.forProject(join(scratch, "Refused", "Refused.fsproj"));
    dotnet.host = { protocol: "1.0" };
    const refusedProject = { ...project, path: join(scratch, "Refused", "Refused.fsproj") };
    const refusedAt = dotnet.hosts.length;
    await refused.start(vscode.Uri.file(join(scratch, "Refused-44444444")), refusedProject, "Refused.view", "", false);
    const refusedFake = dotnet.hosts[refusedAt];
    refusedFake.print(["[hmr] warming up"]);
    refusedFake.printErr(["[hmr] the pipe name is in use", "[hmr] usage: ..."]);
    await until(() => refused.Output.includes("[hmr] usage: ..."));
    refusedFake.exit(2);
    await until(() => refused.State !== "running");
    await wait(500);
    check(refused.State === "failed" && refused.Output.includes("[hmr] the pipe name is in use"), `exit 2 is failed with the host's output (${refused.State})`);
    check(refused.Reason === "the preview host could not start or go on (exit code 2): [hmr] the pipe name is in use | [hmr] usage: ...", `its reason is the end of its standard error (${refused.Reason})`);
    check(dotnet.hosts.length === refusedAt + 1, "and no restart");
    // The fixed host ends its standard error with the reason of a failed warm-up, its trace in the log before it
    const warmAt = dotnet.hosts.length;
    await refused.start(vscode.Uri.file(join(scratch, "Refused-44444444")), refusedProject, "Refused.view", "", false);
    const warmFake = dotnet.hosts[warmAt];
    warmFake.print(["System.InvalidOperationException: FSI did not start", "   at Dev.warm()"]);
    warmFake.printErr(["[hmr] the warm-up failed, so the host exits: FSI did not start"]);
    await until(() => refused.Output.some((l) => l.includes("so the host exits")));
    warmFake.exit(2);
    await until(() => refused.State !== "running");
    check(refused.Reason === "the preview host could not start or go on (exit code 2): [hmr] the warm-up failed, so the host exits: FSI did not start", `a failed warm-up's reason is its last line (${refused.Reason})`);
    // With nothing on standard error, the reason points at the output
    const quietAt = dotnet.hosts.length;
    await refused.start(vscode.Uri.file(join(scratch, "Refused-44444444")), refusedProject, "Refused.view", "", false);
    dotnet.hosts[quietAt].exit(2);
    await until(() => refused.State !== "running");
    check(refused.Reason === "the preview host could not start or go on (exit code 2); its output says why", `with no standard error, the output is named (${refused.Reason})`);

    // Exit code 0 the host chose itself: the window was closed (Minor 13)
    const closedAt = dotnet.hosts.length;
    await refused.start(vscode.Uri.file(join(scratch, "Refused-44444444")), refusedProject, "Refused.view", "", false);
    dotnet.hosts[closedAt].exit(0);
    await until(() => refused.State !== "running");
    check(refused.State === "stopped" && refused.Reason === "the preview window was closed", `exit code 0 reads as the window closed (${refused.State}: ${refused.Reason})`);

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

    // A host that asks for a restart before it is ready, at each start, is not restarted a sixth time
    const looping = H.forProject(join(scratch, "Loop", "Loop.fsproj"));
    dotnet.host = { exitAtStart: 3 };
    const loopAt = dotnet.hosts.length;
    await looping.start(vscode.Uri.file(join(scratch, "Loop-77777777")), { ...project, path: join(scratch, "Loop", "Loop.fsproj") }, "Loop.view", "", false);
    await wait(300);
    check(looping.State === "failed" && looping.Reason === "the preview host asked for a restart 6 times before it was ready" && dotnet.hosts.length - loopAt === 6, `a restart loop fails after 6 hosts (${looping.State}: ${looping.Reason}, ${dotnet.hosts.length - loopAt})`);
    dotnet.host = { protocol: "1.0" };

    // Restarts of a host that was ready are healthy: seven in a row are all followed
    const healthy = H.forProject(join(scratch, "Healthy", "Healthy.fsproj"));
    const healthyAt = dotnet.hosts.length;
    await healthy.start(vscode.Uri.file(join(scratch, "Healthy-99999999")), { ...project, path: join(scratch, "Healthy", "Healthy.fsproj") }, "Healthy.view", "", false);
    for (let i = 0; i < 7 && healthy.State === "running"; i++) {
      dotnet.hosts[healthyAt + i].send({ t: "status", state: "ready", ms: 0, diagnostics: [], detail: "" });
      await until(() => healthy.Ready);
      dotnet.hosts[healthyAt + i].exit(3);
      await until(() => dotnet.hosts.length > healthyAt + i + 1 || healthy.State === "failed");
      await until(() => healthy.State === "running" || healthy.State === "failed");
    }
    check(healthy.State === "running" && dotnet.hosts.length - healthyAt === 8, `seven restarts after ready are followed (${healthy.State}: ${healthy.Reason}, ${dotnet.hosts.length - healthyAt} hosts)`);
    await healthy.stop();

    // Two starts that overlap: the later one wins, and no build or host is left untracked
    const overlap = H.forProject(join(scratch, "Overlap", "Overlap.fsproj"));
    const overlapFolder = vscode.Uri.file(join(scratch, "Overlap-12121212"));
    const overlapProject = { ...project, path: join(scratch, "Overlap", "Overlap.fsproj") };
    const opened = (from) => dotnet.hosts.slice(from).map((h) => h.argv[h.argv.indexOf("-open") + 1]);
    const overlapAt = dotnet.hosts.length;
    let from = dotnet.hosts.length;
    let buildsFrom = builds(overlapFolder);
    await Promise.all([overlap.start(overlapFolder, overlapProject, "A", "", false), overlap.start(overlapFolder, overlapProject, "B", "", false)]);
    await wait(300);
    check(builds(overlapFolder) - buildsFrom === 1 && JSON.stringify(opened(from)) === '["B"]' && overlap.Key === "B" && overlap.State === "running", `two starts with nothing running: the later one alone builds and runs (${builds(overlapFolder) - buildsFrom} builds, ${JSON.stringify(opened(from))}, ${overlap.Key}, ${overlap.State})`);
    from = dotnet.hosts.length;
    buildsFrom = builds(overlapFolder);
    await Promise.all([overlap.start(overlapFolder, overlapProject, "C", "", false), overlap.start(overlapFolder, overlapProject, "D", "", false)]);
    await wait(300);
    check(builds(overlapFolder) - buildsFrom === 1 && JSON.stringify(opened(from)) === '["D"]' && overlap.Key === "D" && overlap.State === "running", `two starts while a host runs: the later one alone builds and runs (${builds(overlapFolder) - buildsFrom} builds, ${JSON.stringify(opened(from))}, ${overlap.Key}, ${overlap.State})`);
    check(await until(() => dotnet.hosts.slice(overlapAt).filter((h) => isAlive(h.pid)).length === 1, 3000), "one host runs");
    // and a stop after a start that waits for the old host ends that start
    from = dotnet.hosts.length;
    const late = overlap.start(overlapFolder, overlapProject, "E", "", false);
    await overlap.stop();
    await late;
    await wait(300);
    check(dotnet.hosts.length === from && overlap.State === "stopped" && builds(overlapFolder) - buildsFrom === 1, `a stop wins over the start before it (${dotnet.hosts.length - from} hosts, ${overlap.State})`);

    // From the restore to status ready, a knobs does not replace the restored values; a knob and a set still update them
    const guarded = H.forProject(join(scratch, "Guard", "Guard.fsproj"));
    const guardedSeen = watch(guarded);
    const guardKnobs = [knobs[0], knobs[1], { ...knobs[0], path: "size", label: "size", value: "2" }];
    const ready = { t: "status", state: "ready", ms: 0, diagnostics: [], detail: "" };
    const restoredBy = (fake) => Object.fromEntries((fake.received[0]?.values ?? []).map((v) => [v.path, v.value]));
    const guardAt = dotnet.hosts.length;
    await guarded.start(vscode.Uri.file(join(scratch, "Guard-13131313")), { ...project, path: join(scratch, "Guard", "Guard.fsproj") }, "Guard.view", "", false);
    const g1 = dotnet.hosts[guardAt];
    g1.send(ready);
    g1.send({ t: "knobs", key: "Guard.view", items: guardKnobs, stylesheets: [] });
    await until(() => guarded.Ready && guardedSeen.messages.some((m) => m.t === "knobs"));
    guarded.send(json({ t: "set", path: "count", value: "4" }));
    await until(() => g1.received.some((m) => m.t === "set"));
    // The next host rejects count and answers the restore with its default, before it is ready
    dotnet.host = { protocol: "1.0", knobs: [{ ...knobs[0], kind: "string", value: "\"\"" }, knobs[1], guardKnobs[2]] };
    g1.exit(3);
    await until(() => dotnet.hosts.length > guardAt + 1 && guardedSeen.messages.filter((m) => m.t === "knobs").length >= 2);
    const g2 = dotnet.hosts[guardAt + 1];
    g2.send({ t: "knob", path: "size", value: "3" });
    guarded.send(json({ t: "set", path: "label", value: "\"z\"" }));
    await until(() => guardedSeen.messages.some((m) => m.t === "knob") && g2.received.some((m) => m.t === "set"));
    dotnet.host = { protocol: "1.0" };
    g2.exit(3);
    await until(() => dotnet.hosts.length > guardAt + 2 && dotnet.hosts[guardAt + 2].received.length > 0);
    const g3 = dotnet.hosts[guardAt + 2];
    const r3 = restoredBy(g3);
    check(r3.count === "4" && r3.label === "\"z\"" && r3.size === "3", `a knobs before ready leaves the restored values, and a knob and a set update them (${JSON.stringify(r3)})`);
    g3.send(ready);
    g3.send({ t: "knobs", key: "Guard.view", items: [{ ...knobs[0], value: "9" }], stylesheets: [] });
    await until(() => guarded.Ready && guardedSeen.messages.some((m) => m.t === "knobs" && m.items.some((i) => i.value === "9")));
    g3.exit(3);
    await until(() => dotnet.hosts.length > guardAt + 3 && dotnet.hosts[guardAt + 3].received.length > 0);
    const r4 = restoredBy(dotnet.hosts[guardAt + 3]);
    check(r4.count === "9" && !("label" in r4) && !("size" in r4), `after status ready, a knobs replaces them (${JSON.stringify(r4)})`);
    await guarded.stop();

    // Knob values are kept per component key: A, then B, then A again in one running host restores A's values after the
    // `applied` of its open, and the knobs the open sends first (A's defaults) do not replace them (review Minor 5)
    const reopen = H.forProject(join(scratch, "Reopen", "Reopen.fsproj"));
    const reopenSeen = watch(reopen);
    const countKnob = { ...knobs[0], value: "3" };
    dotnet.host = { protocol: "1.0", knobs: [countKnob] };
    const reopenAt = dotnet.hosts.length;
    await reopen.start(vscode.Uri.file(join(scratch, "Reopen-16161616")), { ...project, path: join(scratch, "Reopen", "Reopen.fsproj") }, "A.view", "", false);
    const r1 = dotnet.hosts[reopenAt];
    r1.sendMany([{ t: "knobs", key: "A.view", items: [countKnob], stylesheets: [] }, ready]);
    await until(() => reopen.Ready);
    reopen.send(json({ t: "set", path: "count", value: "8" }));
    reopen.send(json({ t: "open", key: "B.view", file: "" }));
    await until(() => r1.received.some((m) => m.t === "open"));
    r1.sendMany([{ t: "knobs", key: "B.view", items: [knobs[1]], stylesheets: [] }, { t: "status", state: "applied", ms: 5, diagnostics: [], detail: "open: opened B.view in 3.0 ms" }]);
    await until(() => reopenSeen.messages.some((m) => m.t === "status" && m.ms === 5));
    await wait(100);
    check(!r1.received.some((m) => m.t === "restore"), "an open of a key with no values remembered sends no restore");
    reopen.send(json({ t: "open", key: "A.view", file: "" }));
    await until(() => r1.received.filter((m) => m.t === "open").length === 2);
    r1.sendMany([{ t: "knobs", key: "A.view", items: [countKnob], stylesheets: [] }, { t: "status", state: "applied", ms: 6, diagnostics: [], detail: "open: opened A.view, mounted in 2.0 ms" }]);
    await until(() => r1.received.some((m) => m.t === "restore"), 2000);
    const reopened = r1.received.find((m) => m.t === "restore");
    check(reopened?.key === "A.view" && JSON.stringify(reopened.values) === JSON.stringify([{ path: "count", value: "8" }]), `after the applied of A's open, its values are restored (${JSON.stringify(reopened)})`);
    // The host answers the restore with A's knobs; a restart of the host then restores them again
    await until(() => reopenSeen.messages.filter((m) => m.t === "knobs" && m.key === "A.view").length === 3);
    r1.exit(3);
    await until(() => dotnet.hosts.length > reopenAt + 1 && dotnet.hosts[reopenAt + 1].received.length > 0);
    const r2 = dotnet.hosts[reopenAt + 1].received[0];
    check(r2?.t === "restore" && r2.key === "A.view" && r2.values?.[0]?.value === "8", `and stay remembered: the next host gets them (${JSON.stringify(r2)})`);
    await reopen.stop();
    dotnet.host = { protocol: "1.0" };

    // A source saved while the harness builds: the compiler may have read it before the save, and the host takes what the
    // build compiled as applied, so the build runs once more before the host starts. A save during that second build
    // builds no third time: it is recorded as saved before ready, as a save while the host starts is, and as saved in the
    // last build, which the compiler may have read before the save (the coordinator's item on saves during the build)
    const saving = H.forProject(join(scratch, "Saving", "Saving.fsproj"));
    const savingFolder = vscode.Uri.file(join(scratch, "Saving-17171717"));
    const savingProject = { ...project, path: join(scratch, "Saving", "Saving.fsproj") };
    const savingStart = () => saving.start(savingFolder, savingProject, "Saving.view", "", false);
    const slowBuild = { lines: ["Build succeeded."], code: 0, delayMs: 400 };
    dotnet.build = slowBuild;
    let savingAt = dotnet.hosts.length;
    let savingBuilds = builds(savingFolder);
    let started = savingStart();
    await until(() => saving.State === "building");
    saving.Saved();
    await started;
    check(builds(savingFolder) - savingBuilds === 2 && dotnet.hosts.length === savingAt + 1 && saving.State === "running", `a save during the build builds once more, then starts the host (${builds(savingFolder) - savingBuilds} builds)`);
    check(saving.SavedBeforeReady === false && saving.SavedInLastBuild === false, "the second build took the save");
    dotnet.hosts[savingAt].sendMany([{ t: "knobs", key: "Saving.view", items: [], stylesheets: [] }, ready]);
    await until(() => saving.Ready);
    saving.Saved();
    await wait(100);
    check(builds(savingFolder) - savingBuilds === 2 && saving.State === "running" && saving.SavedBeforeReady === false, "a save after ready is the host's own reload");
    savingAt = dotnet.hosts.length;
    savingBuilds = builds(savingFolder);
    started = savingStart();
    await until(() => saving.State === "building");
    saving.Saved();
    await until(() => builds(savingFolder) - savingBuilds === 2);
    saving.Saved();
    await started;
    check(builds(savingFolder) - savingBuilds === 2 && saving.SavedBeforeReady === true, `a save during the second build builds no third time, and is saved before ready (${builds(savingFolder) - savingBuilds} builds)`);
    check(saving.SavedInLastBuild === true, "and saved in the last build, which the compiler may have read before the save");
    dotnet.hosts[savingAt].send(ready);
    await until(() => saving.Ready);
    check(saving.SavedBeforeReady === false && saving.SavedInLastBuild === false, "which its ready's listeners read, once");
    dotnet.build = { lines: ["Build succeeded."], code: 0 };
    savingBuilds = builds(savingFolder);
    await savingStart();
    saving.Saved();
    check(saving.SavedBeforeReady === true && builds(savingFolder) - savingBuilds === 1, "a save while the host starts is saved before ready, with no other build");
    check(saving.SavedInLastBuild === false, "but not in the build: the build ended before it");
    await saving.stop();

    // A frame this extension cannot read drops the connection and fails the host, killed at once (this one would
    // linger after a close)
    const garbled = H.forProject(join(scratch, "Garbled", "Garbled.fsproj"));
    dotnet.host = { protocol: "1.0", linger: true };
    const garbledAt = dotnet.hosts.length;
    await garbled.start(vscode.Uri.file(join(scratch, "Garbled-14141414")), { ...project, path: join(scratch, "Garbled", "Garbled.fsproj") }, "Garbled.view", "", false);
    const garbledFake = dotnet.hosts[garbledAt];
    const garbledAtMs = Date.now();
    garbledFake.garbage();
    garbledFake.garbage();
    await until(() => garbled.State === "failed");
    const gone = await until(() => !isAlive(garbledFake.pid), 3000);
    const goneMs = Date.now() - garbledAtMs;
    check(garbled.State === "failed" && String(garbled.Reason).startsWith("the preview host sent a frame this extension cannot read"), `an unreadable frame fails the host (${garbled.Reason})`);
    check(gone && goneMs < 1500 && !garbledFake.received.some((m) => m.t === "close"), `without a close on the broken connection, and the host is killed at once (${goneMs} ms)`);
    dotnet.host = { protocol: "1.0" };

    // A subscriber that throws, and a knobs it cannot read, do not stop the frames after them
    const sturdy = H.forProject(join(scratch, "Sturdy", "Sturdy.fsproj"));
    const sturdySeen = watch(sturdy);
    sturdy.onMessage.AddHandler((_, f) => { if (JSON.parse(f.fields[0]).detail === "boom") throw new Error("a subscriber's bug"); });
    const sturdyAt = dotnet.hosts.length;
    await sturdy.start(vscode.Uri.file(join(scratch, "Sturdy-15151515")), { ...project, path: join(scratch, "Sturdy", "Sturdy.fsproj") }, "Sturdy.view", "", false);
    const applied = (detail) => ({ t: "status", state: "applied", ms: 0, diagnostics: [], detail });
    dotnet.hosts[sturdyAt].sendMany([applied("boom"), { t: "knobs", key: "Sturdy.view", items: null, stylesheets: [] }, applied("after")]);
    await until(() => sturdySeen.messages.some((m) => m.detail === "after"), 3000);
    check(sturdySeen.messages.some((m) => m.detail === "after") && sturdy.State === "running", "a throwing subscriber and an unreadable knobs do not stop the frames after them");
    check(channel.lines.some((l) => l.includes("a subscriber's bug")), "the subscriber's error is logged");
    await sturdy.stop();

    // The Unix pipe path: <Path.GetTempPath()>CoreFxPipe_<name>, where .NET's NamedPipeServerStream listens. .NET reads
    // TMPDIR alone, then /tmp/; Node's os.tmpdir() reads TMP and TEMP too, so a TMP without TMPDIR tells them apart
    if (process.platform === "win32") {
      console.log("SKIP the Unix pipe path (Windows)");
    } else {
      const saved = { TMP: process.env.TMP, TMPDIR: process.env.TMPDIR };
      try {
        const unix = H.forProject(join(scratch, "Unix", "Unix.fsproj"));
        for (const [tmp, tmpDir, expected] of [[scratch, undefined, "/tmp/"], [undefined, scratch, scratch + "/"]]) {
          if (tmp === undefined) delete process.env.TMP; else process.env.TMP = tmp;
          if (tmpDir === undefined) delete process.env.TMPDIR; else process.env.TMPDIR = tmpDir;
          const unixAt = dotnet.hosts.length;
          await unix.start(vscode.Uri.file(join(scratch, "Unix-66666666")), { ...project, path: join(scratch, "Unix", "Unix.fsproj") }, "Unix.view", "", false);
          const unixFake = dotnet.hosts[unixAt];
          const name = unixFake.argv[unixFake.argv.indexOf("-pipe") + 1];
          // The fake reports its connection over the control socket, which can arrive after the hello
          await until(() => unixFake.connections > 0, 2000);
          check(unixFake.path === `${expected}CoreFxPipe_${name}` && unix.State === "running" && unixFake.connections === 1, `with TMP=${tmp} and TMPDIR=${tmpDir}, the host is reached at ${expected}CoreFxPipe_<name> (${unix.State}: ${unixFake.path})`);
          await unix.stop();
        }
      } finally {
        for (const [k, v] of Object.entries(saved)) if (v === undefined) delete process.env[k]; else process.env[k] = v;
      }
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
