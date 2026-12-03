// The preview commands of dist/extension.js against the stub server's ranvier.preview.list and ranvier.preview.generate,
// the fake workspace.fs and fake-preview-host.mjs: the contributions, the lens, show (the harness, the props file and the
// host), regeneration on save, the rule for a generated file that fails, and what the panel is told and asks. The
// preview settings' normalisation is checked on Fickl's Settings.js, bundled with `vscode` left to the fake.
import { createHash } from "node:crypto";
import { mkdtempSync, readFileSync, rmSync } from "node:fs";
import Module from "node:module";
import { tmpdir } from "node:os";
import { join, resolve, sep } from "node:path";
import { build } from "esbuild";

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

export async function runPreviewTests({ root, vscode, fake, calls, server, check, dotnet, extension, manifest }) {
  await dotnet.ready;
  const decode = (bytes) => (bytes ? new TextDecoder().decode(bytes) : undefined);
  const sha8 = (s) => createHash("sha256").update(s, "utf8").digest("hex").slice(0, 8);
  const executed = (id) => calls.executed.filter((c) => c.id === id);
  // JSON text with each object's keys sorted: Fickl writes an anonymous record's fields in name order
  const same = (a, b) => {
    const sorted = (v) => (Array.isArray(v) ? v.map(sorted) : v && typeof v === "object" ? Object.fromEntries(Object.keys(v).sort().map((k) => [k, sorted(v[k])])) : v);
    return JSON.stringify(sorted(a)) === JSON.stringify(sorted(b));
  };
  const previewPanels = () => calls.panels.filter((p) => p.viewType === "ranvier.preview");

  // What package.json contributes
  const ids = manifest.contributes.commands.map((c) => c.command);
  for (const id of ["ranvier.preview.show", "ranvier.preview.pick", "ranvier.preview.restart", "ranvier.preview.resetState", "ranvier.preview.needsCapture"])
    check(ids.includes(id), `package.json contributes ${id}`);
  const settings = manifest.contributes.configuration.properties;
  check(settings["ranvier.preview.codeLens"]?.type === "boolean" && settings["ranvier.preview.codeLens"].default === true, "ranvier.preview.codeLens is on by default");
  check(settings["ranvier.preview.target"]?.default === "panel" && JSON.stringify(settings["ranvier.preview.target"].enum) === '["panel","native"]', "ranvier.preview.target is panel or native, panel by default");
  check(JSON.stringify(settings["ranvier.preview.target"]?.enumDescriptions) === JSON.stringify(["The component renders on a canvas in the preview panel.", "The component renders in its own native window."]), "and says what each does");
  check(settings["ranvier.preview.hostVersion"]?.type === "string" && settings["ranvier.preview.hostVersion"].default === "", "ranvier.preview.hostVersion is empty by default");
  check(settings["ranvier.preview.stylesheets"]?.type === "array" && JSON.stringify(settings["ranvier.preview.stylesheets"].default) === "[]", "ranvier.preview.stylesheets is empty by default");
  const logLimit = settings["ranvier.preview.logLimit"];
  check(logLimit?.default === 500 && logLimit.minimum === 50 && logLimit.maximum === 5000, "ranvier.preview.logLimit is 500, within 50..5000");
  const context = manifest.contributes.menus["editor/context"].find((m) => m.command === "ranvier.preview.show");
  check(!!context && /editorLangId == fsharp/.test(context.when) && !/analysisOn/.test(context.when), `an editor/context entry shows the component at the cursor, whatever the analysis (${context?.when})`);

  // Settings.read on the fake configuration: the preview settings' defaults, and how it normalises them
  const scratch = mkdtempSync(join(tmpdir(), "ranvier-settings-"));
  const keys = ["ranvier.preview.codeLens", "ranvier.preview.logLimit", "ranvier.preview.target", "ranvier.preview.stylesheets", "ranvier.preview.hostVersion"];
  const before = Object.fromEntries(keys.map((k) => [k, fake.config[k]]));
  try {
    const outfile = join(scratch, "Settings.cjs");
    await build({
      entryPoints: [join(root, "src/Ranvier.VSCode/fickl-out/Settings.js")],
      outfile, bundle: true, platform: "node", format: "cjs", target: "node20", external: ["vscode"], logLevel: "warning",
    });
    const S = Module.createRequire(import.meta.url)(outfile);
    for (const k of keys) delete fake.config[k];
    const defaults = S.read();
    check(
      defaults.PreviewCodeLens === true && defaults.PreviewLogLimit === 500 && defaults.PreviewTarget === "panel" && defaults.PreviewHostVersion === "" && defaults.PreviewStylesheets.length === 0,
      "Settings.read gives the preview settings' defaults"
    );
    fake.config["ranvier.preview.logLimit"] = 10;
    fake.config["ranvier.preview.target"] = "browser";
    fake.config["ranvier.preview.stylesheets"] = ["styles/app.css", "", "   ", "App.Styles.sheet"];
    fake.config["ranvier.preview.hostVersion"] = "  0.2.1 ";
    const odd = S.read();
    check(odd.PreviewLogLimit === 50, `a logLimit of 10 is read as 50 (${odd.PreviewLogLimit})`);
    check(odd.PreviewTarget === "panel", `a target of "browser" is read as "panel" (${odd.PreviewTarget})`);
    fake.config["ranvier.preview.target"] = "native";
    check(S.read().PreviewTarget === "native", "a target of native is kept");
    check(JSON.stringify(odd.PreviewStylesheets) === '["styles/app.css","App.Styles.sheet"]', `blank stylesheet entries are dropped (${JSON.stringify(odd.PreviewStylesheets)})`);
    check(odd.PreviewHostVersion === "0.2.1", `the hostVersion is trimmed (${JSON.stringify(odd.PreviewHostVersion)})`);
    fake.config["ranvier.preview.logLimit"] = 9999;
    check(S.read().PreviewLogLimit === 5000, "a logLimit of 9999 is read as 5000");
  } finally {
    for (const k of keys) if (before[k] === undefined) delete fake.config[k]; else fake.config[k] = before[k];
    rmSync(scratch, { recursive: true, force: true });
  }

  // A language server without the preview commands (ranvierautocomplete 0.1.10 or earlier): no lens and no request for it, nothing
  // in the log, and each command says which server the preview needs (review Important 4)
  {
    const channel = calls.channels.find((c) => c.name === "Ranvier");
    const linesAt = channel?.lines?.length ?? 0;
    const listsAt = executed("ranvier.preview.list").length;
    const lens = (vscode.languages.providers.codeLenses ?? [])[1];
    const quiet = (await lens?.provideCodeLenses(fake.fsharpDocument("/src/Widgets.fs"), null)) ?? null;
    await lens?.provideCodeLenses(fake.fsharpDocument("/src/Other.fs"), null);
    check(Array.isArray(quiet) && quiet.length === 0 && executed("ranvier.preview.list").length === listsAt, `no preview lens, and no request, without the server's command (${executed("ranvier.preview.list").length - listsAt})`);
    const needs = "The component preview needs ranvierautocomplete 0.1.11 or later as the F# language server: the server that runs has no ranvier.preview.list command.";
    const warningsAt = calls.warnings.length;
    await vscode.commands.executeCommand("ranvier.preview.show", "file:///src/Widgets.fs", "App.Widgets.counter");
    await vscode.commands.executeCommand("ranvier.preview.show");
    await vscode.commands.executeCommand("ranvier.preview.pick");
    await vscode.commands.executeCommand("ranvier.preview.needsCapture", "file:///src/Widgets.fs", "App.Widgets.Gauge");
    const said = calls.warnings.slice(warningsAt);
    check(said.length === 4 && said.every((w) => w === needs), `each command names the server it needs (${JSON.stringify(said)})`);
    check(executed("ranvier.preview.list").length === listsAt && previewPanels().length === 0, "and asks nothing");
    const logged = (channel?.lines ?? []).slice(linesAt).filter((l) => l.includes("ranvier.preview"));
    check(logged.length === 0, `nothing is logged per request (${JSON.stringify(logged)})`);
  }

  // The server: three components in Widgets.fs (one generatable, one needing captured props, one generic), one in
  // Other.fs, and a file of another project
  const project = { path: "/src/App.fsproj", name: "App", targetFramework: "net10.0", ranvierView: "Ranvier.View/0.9.0", hmr: null, cssBindings: false };
  const at = (file, line) => ({ file, line, column: 4, endLine: line, endColumn: 11 });
  const component = (key, label, file, line, more = {}) => ({ key, label, shape: "value", at: at(file, line), propsType: "App.Widgets.CounterProps", generatable: true, missing: [], reason: null, ...more });
  const widgets = [
    component("App.Widgets.counter", "counter", "/src/Widgets.fs", 5),
    component("App.Widgets.Gauge", "Gauge", "/src/Widgets.fs", 12, { shape: "members", generatable: false, missing: [{ path: "engine", typeName: "App.IEngine", reason: "an interface" }] }),
    component("App.Widgets.box", "box", "/src/Widgets.fs", 20, { generatable: false, reason: "generic" }),
  ];
  const others = [component("App.Other.panel", "panel", "/src/Other.fs", 3)];
  const old = [component("Old.view", "view", "/src/Old/Old.fs", 2)];
  // Keys a backticked identifier can give, which cannot name props/<key>.fs (review Minor 4)
  const oddKeys = ["App.Odd.a/b", "App.Odd.a\\b", "App.Odd...up", "App.Odd.a:b", "App.Odd.a*b", "App.Odd.a\tb"];
  server.commands["ranvier.preview.list"] = (request) => {
    const file = vscode.Uri.parse(request.uri).fsPath;
    if (file.startsWith("/src/Lib/")) return { protocol: 1, project: { ...project, path: "/src/Lib/Lib.fsproj", name: "Lib" }, components: [] };
    if (file.startsWith("/src/Old/")) return { protocol: 1, project: { ...project, path: "/src/Old/Old.fsproj", name: "Old", ranvierView: "Ranvier.View/0.1.0" }, components: old };
    if (file.startsWith("/src/Hmr13/")) return { protocol: 1, project: { ...project, path: "/src/Hmr13/Hmr13.fsproj", name: "Hmr13", hmr: "Ranvier.View.WebCore.Hmr/0.1.3" }, components: [component("Hmr13.view", "view", file, 2)] };
    if (file.startsWith("/src/Odd/")) return { protocol: 1, project, components: oddKeys.map((key, i) => component(key, `odd${i}`, file, 2 + i)) };
    if (file.startsWith("/src/Std/")) return { protocol: 1, project: { ...project, path: "/src/Std/Std.fsproj", name: "Std", targetFramework: "" }, components: [component("Std.view", "view", file, 2)] };
    if (request.scope === "project") return { protocol: 1, project, components: [...widgets, ...others] };
    return { protocol: 1, project, components: file === "/src/Widgets.fs" ? widgets : file === "/src/Other.fs" ? others : [] };
  };
  const textOf = (key, tag) => `module RanvierPreview.${key.replaceAll(".", "_")}\n// ${tag}\n`;
  const answer = (request, tag) => ({ protocol: 1, key: request.key, text: textOf(request.key, tag), hash: `hash ${tag}`, reason: null, stylesheets: [] });
  let generated = 0;
  let generate = (request) => answer(request, "first");
  server.commands["ranvier.preview.generate"] = (request) => {
    generated++;
    return generate(request);
  };
  // The server has them now, and answers ranvier.status (with the analysis off): the preview lens is asked for again
  let appeared = 0;
  const appearing = (vscode.languages.providers.codeLenses ?? [])[1]?.onDidChangeCodeLenses?.(() => appeared++);
  server.commands["ranvier.status"] = () => null;
  await vscode.commands.executeCommand("ranvier.graph.refresh");
  appearing?.dispose();
  check(appeared > 0, "once the server answers, the preview lens is asked for again");

  // The lens: one per component, from the list of the file, with the analysis off
  const uri = "file:///src/Widgets.fs";
  const widgetsDoc = fake.fsharpDocument("/src/Widgets.fs");
  const lensProviders = vscode.languages.providers.codeLenses ?? [];
  check(lensProviders.length === 2, `two lens providers, the graph's and the preview's (${lensProviders.length})`);
  const previewLens = lensProviders[1];
  const listsBefore = executed("ranvier.preview.list").length;
  const lenses = (await previewLens?.provideCodeLenses(widgetsDoc, null)) ?? [];
  const titles = lenses.map((l) => l.command?.title);
  check(calls.contexts["ranvier.analysisOn"] === false, "the analysis is off here");
  check(
    JSON.stringify(titles) === JSON.stringify(["▶ Preview", "Preview: needs captured props", "Preview: generic components are not previewable"]),
    `a lens per component, by what it can do (${titles.join(" | ")})`
  );
  check(lenses[0]?.command?.command === "ranvier.preview.show" && JSON.stringify(lenses[0].command.arguments) === JSON.stringify([uri, "App.Widgets.counter"]), "▶ Preview shows the component, by file and key");
  check(lenses[1]?.command?.command === "ranvier.preview.needsCapture" && JSON.stringify(lenses[1].command.arguments) === JSON.stringify([uri, "App.Widgets.Gauge"]), "the captured-props lens says what is missing");
  check(lenses.length === 3 && !lenses[2].command.command, "the generic lens runs nothing");
  check(lenses[0]?.range?.start?.line === 4 && lenses[0].range.start.character === 4, "a lens sits on its component's 0-based line");
  const listed = executed("ranvier.preview.list").slice(listsBefore);
  check(listed.length === 1 && same(listed[0].args, [{ uri, scope: "file" }]),`the lens asks the file's list, the request as the one argument (${JSON.stringify(listed.map((c) => c.args))})`);

  // Turning the setting off
  let lensChanges = 0;
  previewLens?.onDidChangeCodeLenses?.(() => lensChanges++);
  const affects = (s) => s === "ranvier" || s === "ranvier.preview" || s === "ranvier.preview.codeLens";
  fake.config["ranvier.preview.codeLens"] = false;
  vscode.workspace.onDidChangeConfiguration.fire({ affectsConfiguration: affects });
  const listsOff = executed("ranvier.preview.list").length;
  const off = await previewLens?.provideCodeLenses(widgetsDoc, null);
  check(lensChanges > 0, "turning ranvier.preview.codeLens off fires onDidChangeCodeLenses");
  check(Array.isArray(off) && off.length === 0 && executed("ranvier.preview.list").length === listsOff, "and the lens list is empty, the server not asked");
  fake.config["ranvier.preview.codeLens"] = true;
  vscode.workspace.onDidChangeConfiguration.fire({ affectsConfiguration: affects });

  // What a component that needs captured props lacks
  await vscode.commands.executeCommand("ranvier.preview.needsCapture", uri, "App.Widgets.Gauge");
  const need = calls.infos.at(-1) ?? "";
  check(need.includes("Gauge") && need.includes("engine: an interface"), `needsCapture lists what is missing (${need})`);
  await vscode.commands.executeCommand("ranvier.preview.show", uri, "App.Widgets.box");
  check((calls.infos.at(-1) ?? "").includes("generic components are not previewable"), `a generic component is not shown (${calls.infos.at(-1)})`);

  // A project on a Ranvier.View before any preview host: a warning that names the minimum, and nothing started
  const hostsAtOld = dotnet.hosts.length;
  await vscode.commands.executeCommand("ranvier.preview.show", "file:///src/Old/Old.fs", "Old.view");
  check((calls.warnings.at(-1) ?? "").includes("the component preview needs Ranvier.View 0.9.0 or later; this project uses Ranvier.View 0.1.0") && dotnet.hosts.length === hostsAtOld && previewPanels().length === 0, `no known host is a warning (${calls.warnings.at(-1)})`);

  // show: the harness and the props file, then the host
  fake.files.set("/ext/media/preview-hosts.json", new Uint8Array(readFileSync(join(root, "media", "preview-hosts.json"))));

  // A project on an Hmr with no preview mode, and one with no .NET framework: a warning, and no harness, props file or
  // host (review Important 2, Minor 8)
  const harnessFiles = () => [...fake.files.keys()].filter((k) => k.startsWith("/src/.ionide/ranvier/preview/")).length;
  for (const [file, key, expected] of [
    ["file:///src/Hmr13/View.fs", "Hmr13.view", "the project references Ranvier.View.WebCore.Hmr 0.1.3, which has no preview mode; update it to 0.2.0 or later"],
    ["file:///src/Std/View.fs", "Std.view", "the preview needs a project that targets .NET 10 or later, and Std targets no .NET"],
  ]) {
    const filesBefore = harnessFiles();
    const generatedBefore = generated;
    const hostsBefore = dotnet.hosts.length;
    await vscode.commands.executeCommand("ranvier.preview.show", file, key);
    check(
      (calls.warnings.at(-1) ?? "").startsWith(expected) && harnessFiles() === filesBefore && generated === generatedBefore && dotnet.hosts.length === hostsBefore && previewPanels().length === 0,
      `${key} is refused before anything is written (${calls.warnings.at(-1)})`
    );
  }
  for (const key of oddKeys) {
    const filesBefore = harnessFiles();
    const generatedBefore = generated;
    const hostsBefore = dotnet.hosts.length;
    await vscode.commands.executeCommand("ranvier.preview.show", "file:///src/Odd/Odd.fs", key);
    check(
      (calls.warnings.at(-1) ?? "").includes(`its key ${key} cannot name its props file`) && harnessFiles() === filesBefore && generated === generatedBefore && dotnet.hosts.length === hostsBefore && previewPanels().length === 0,
      `the key ${JSON.stringify(key)} is refused before anything is written (${calls.warnings.at(-1)})`
    );
  }
  // An entry ending .css is a file only when the file exists: MyApp.Theme.css, with no such file, is an F# name (a
  // `let css = ...` of a module MyApp.Theme), as the server takes it (review Minor 3)
  fake.config["ranvier.preview.stylesheets"] = ["styles/app.css", "App.Styles.sheet", "App.``odd sheet``", "/abs/theme.CSS", "MyApp.Theme.css"];
  for (const file of [resolve("/src", "styles/app.css"), resolve("/src", "/abs/theme.CSS")]) fake.files.set(file, new TextEncoder().encode("body {}\n"));
  fake.config["ranvier.preview.logLimit"] = 50;
  vscode.workspace.onDidChangeConfiguration.fire({ affectsConfiguration: (s) => s === "ranvier" || s === "ranvier.preview" });
  dotnet.build = { lines: ["Build succeeded."], code: 0 };
  dotnet.host = { protocol: "1.0" };
  const writes = [];
  const writeFile = vscode.workspace.fs.writeFile;
  vscode.workspace.fs.writeFile = async (u, content) => {
    writes.push({ path: u.fsPath, text: decode(content), spawns: dotnet.spawns.length });
    return writeFile(u, content);
  };
  try {
    const hostsBefore = dotnet.hosts.length;
    const spawnsBefore = dotnet.spawns.length;
    generate = (request) => answer(request, "show");
    await vscode.commands.executeCommand("ranvier.preview.show", uri, "App.Widgets.counter");
    const host = dotnet.hosts[hostsBefore];
    const dir = `/src/.ionide/ranvier/preview/App-${sha8("/src/App.fsproj")}`;
    const propsPath = `${dir}/props/App.Widgets.counter.fs`;
    const asked = executed("ranvier.preview.generate").at(-1)?.args;
    const sheets = [resolve("/src", "styles/app.css"), "App.Styles.sheet", "App.odd sheet", resolve("/src", "/abs/theme.CSS"), "MyApp.Theme.css"];
    check(same(asked, [{ uri, key: "App.Widgets.counter", stylesheets: sheets }]),`show asks generate with the stylesheets, CSS files absolute (${JSON.stringify(asked)})`);
    const shownHarness = decode(fake.files.get(`${dir}/Preview.Host.fsproj`)) ?? "";
    check(shownHarness.includes('Include="Ranvier.View.WebCore.Hmr" Version="0.5.0"') && shownHarness.includes('Include="Ranvier.View.Preview" Version="0.2.0"'), "it writes the harness, with the table's host");
    check(decode(fake.files.get(propsPath)) === textOf("App.Widgets.counter", "show"), "and the props file");
    const propsWrite = writes.find((w) => w.path === propsPath);
    check(!!propsWrite && propsWrite.spawns === spawnsBefore, "before the build and the host");
    const argOf = (h, flag) => h?.argv?.[h.argv.indexOf(flag) + 1];
    check(argOf(host, "-open") === "App.Widgets.counter" && argOf(host, "-project") === "/src/App.fsproj", `then starts the host on the component (${host?.argv?.join(" ")})`);
    const panel = previewPanels()[0];
    check(previewPanels().length === 1 && (panel?.title ?? "").includes("counter"), `a preview panel opens, titled with the component (${panel?.title})`);
    check(/script-src 'nonce-[A-Za-z0-9]{32}'/.test(panel?.webview?.html ?? "") && panel.webview.html.includes("/ext/dist/preview.js") && panel.webview.html.includes("/ext/dist/preview.css"), "its page loads the preview script under a nonce, and its stylesheet");
    check(panel?.options?.enableScripts === true, "with scripts on");
    check(panel?.posted?.length === 0, `nothing is posted before the webview says it is ready (${panel?.posted?.length})`);
    panel?.webview.onDidReceiveMessage.fire({ tag: "ready" });
    await wait(10);
    check(panel?.posted?.some((m) => m.tag === "component" && m.key === "App.Widgets.counter" && m.label === "counter" && m.target === "panel"), "and is told the component, with the panel target the table's Hmr 0.5.0 gets");
    if (!host || !panel) {
      check(false, "the rest of the preview tests need a host and a panel");
      return;
    }

    // A save waits for the host's status ready; an unchanged hash writes nothing
    const g0 = generated;
    vscode.workspace.onDidSaveTextDocument.fire(widgetsDoc);
    await wait(150);
    check(generated === g0, "a save before the host's status ready asks nothing yet");
    host.send({ t: "status", state: "ready", ms: 0, diagnostics: [], detail: "" });
    await until(() => generated === g0 + 1, 2000);
    await wait(50);
    check(generated === g0 + 1, "it asks once the host is ready");
    check(writes.filter((w) => w.path === propsPath).length === 1, "and an answer with the same hash is not written");

    // The panel: the host's messages, and what the panel asks of the host
    const knobItem = { path: "count", label: "count", kind: "int", item: null, choices: [], value: "3", readOnly: false, signal: true };
    host.sendMany([
      { t: "knobs", key: "App.Widgets.counter", items: [knobItem], stylesheets: ["App.Styles.sheet"] },
      { t: "knob", path: "count", value: "4" },
      ...Array.from({ length: 55 }, (_, i) => ({ t: "log", path: "onTick", args: [String(i)], at: 1000 + i })),
    ]);
    await until(() => panel.posted.filter((m) => m.tag === "log").length === 55, 3000);
    check(panel.posted.some((m) => m.tag === "knobs" && m.items?.[0]?.value === "3") && panel.posted.some((m) => m.tag === "knob" && m.value === "4"), "the host's knobs reach the panel");
    check(panel.posted.filter((m) => m.tag === "log").length === 55, "and its log");
    panel.webview.onDidReceiveMessage.fire({ tag: "set", path: "count", value: "5" });
    panel.webview.onDidReceiveMessage.fire({ tag: "resize", width: 768, height: 1024, scale: 1 });
    panel.webview.onDidReceiveMessage.fire({ tag: "front" });
    await until(() => host.received.some((m) => m.t === "front"), 2000);
    check(host.received.some((m) => m.t === "set" && m.path === "count" && m.value === "5"), "a knob the panel sets is sent to the host");
    check(host.received.some((m) => m.t === "resize" && m.width === 768 && m.height === 1024 && m.scale === 1), "and so are a resize");
    check(host.received.some((m) => m.t === "front"), "and Bring to front");
    panel.webview.onDidReceiveMessage.fire({ tag: "reveal", file: "/src/Widgets.fs", line: 7, column: 2 });
    await wait(20);
    const shownAt = calls.shown.at(-1);
    check(shownAt?.document?.fileName === "/src/Widgets.fs" && shownAt.options?.selection?.start?.line === 6 && shownAt.options.selection.start.character === 2, "a reveal opens the file at the diagnostic's 1-based line and 0-based column");
    panel.webview.onDidReceiveMessage.fire({ tag: "reveal", file: "/src/Widgets.fs", line: 0, column: 0 });
    await wait(20);
    check(calls.shown.at(-1)?.options?.selection?.start?.line === 0, "a reveal at line 0 opens the first line");
    const unhandled = [];
    const onUnhandled = (e) => unhandled.push(e);
    process.on("unhandledRejection", onUnhandled);
    const openDocument = vscode.workspace.openTextDocument;
    vscode.workspace.openTextDocument = () => Promise.reject(new Error("the file is gone"));
    try {
      panel.webview.onDidReceiveMessage.fire({ tag: "reveal", file: "/src/Gone.fs", line: 3, column: 0 });
      await wait(50);
    } finally {
      vscode.workspace.openTextDocument = openDocument;
      process.off("unhandledRejection", onUnhandled);
    }
    check(unhandled.length === 0 && (calls.warnings.at(-1) ?? "").includes("/src/Gone.fs"), `a reveal that fails is a warning, not an unhandled rejection (${unhandled.length}, ${calls.warnings.at(-1)})`);

    // A hidden webview is gone: nothing is posted until it loads again, and then all it needs is
    panel.visible = false;
    panel.onDidChangeViewState.fire({ webviewPanel: panel });
    const hiddenAt = panel.posted.length;
    host.send({ t: "log", path: "onHidden", args: [], at: 2000 });
    await wait(150);
    check(panel.posted.length === hiddenAt, `nothing is posted while it is hidden (${panel.posted.length - hiddenAt})`);
    panel.visible = true;
    panel.onDidChangeViewState.fire({ webviewPanel: panel });
    panel.webview.onDidReceiveMessage.fire({ tag: "ready" });
    await wait(20);
    const replay = panel.posted.slice(hiddenAt);
    check(replay[0]?.tag === "component" && replay[0].key === "App.Widgets.counter" && replay[0].limit === 50, `a webview that loads again is told the component first, with the log limit (${JSON.stringify(replay[0])})`);
    check(replay.some((m) => m.tag === "host" && m.state === "running"), "then the host's state");
    check(replay.find((m) => m.tag === "knobs")?.items?.[0]?.value === "5", "the knobs, with the values set since");
    const logs = replay.find((m) => m.tag === "logs");
    const entries = logs?.entries ?? [];
    check(!replay.some((m) => m.tag === "log") && entries.length === 50 && entries[0].args[0] === "6" && entries.at(-1).path === "onHidden", `the last ranvier.preview.logLimit log rows, in one message (${entries.length})`);
    check(!!logs && replay.indexOf(logs) === replay.length - 1 && logs.paused === false, "the log last, not paused");
    panel.webview.onDidReceiveMessage.fire({ tag: "clearLog" });
    const clearedAt = panel.posted.length;
    panel.webview.onDidReceiveMessage.fire({ tag: "ready" });
    await wait(20);
    const afterClear = panel.posted.slice(clearedAt);
    check(afterClear.some((m) => m.tag === "logs" && m.entries.length === 0) && !afterClear.some((m) => m.tag === "log"), "a cleared log is not posted again");

    // Identical calls in a row are one row with a count, kept as the view keeps them, so a reload shows the same count
    const sentAt = panel.posted.length;
    host.sendMany([{ t: "log", path: "onFirst", args: [], at: 3000 }, ...Array.from({ length: 60 }, (_, i) => ({ t: "log", path: "onTick", args: ["()"], at: 3001 + i }))]);
    await until(() => panel.posted.slice(sentAt).filter((m) => m.tag === "log").length === 61, 3000);
    const foldedAt = panel.posted.length;
    panel.webview.onDidReceiveMessage.fire({ tag: "ready" });
    await wait(20);
    const folded = panel.posted.slice(foldedAt).find((m) => m.tag === "logs")?.entries ?? [];
    check(
      folded.length === 2 && folded[0].path === "onFirst" && folded[0].count === 1 && folded[1].path === "onTick" && folded[1].count === 60 && folded[1].at === 3060,
      `more identical calls than ranvier.preview.logLimit replay as one row with their count, after the distinct call before them (${JSON.stringify(folded)})`
    );

    // Pause: the extension keeps no call while the drawer is paused, and a reload is still paused
    panel.webview.onDidReceiveMessage.fire({ tag: "pause" });
    const pausedAt = panel.posted.length;
    host.sendMany([{ t: "log", path: "onPaused", args: [], at: 4000 }, { t: "knob", path: "count", value: "6" }]);
    await until(() => panel.posted.slice(pausedAt).some((m) => m.tag === "knob" && m.value === "6"), 2000);
    check(!panel.posted.slice(pausedAt).some((m) => m.tag === "log"), "a call while paused is not posted");
    const reloadAt = panel.posted.length;
    panel.webview.onDidReceiveMessage.fire({ tag: "ready" });
    await wait(20);
    const pausedLogs = panel.posted.slice(reloadAt).find((m) => m.tag === "logs");
    check(pausedLogs?.paused === true && !pausedLogs.entries.some((e) => e.path === "onPaused"), `a reload is still paused, without the calls made meanwhile (${JSON.stringify(pausedLogs?.paused)})`);
    panel.webview.onDidReceiveMessage.fire({ tag: "resume" });
    const resumedAt = panel.posted.length;
    host.send({ t: "log", path: "onResumed", args: [], at: 4001 });
    await until(() => panel.posted.slice(resumedAt).some((m) => m.tag === "log"), 2000);
    check(panel.posted.slice(resumedAt).some((m) => m.tag === "log" && m.path === "onResumed"), "resume posts the calls again");

    // A note repeats the last status (its state, ms and diagnostics) with more detail: a reload replays the status it
    // notes, then the note, and an applied note leaves the fault kept (review Minor 11)
    host.sendMany([
      { t: "status", state: "applied", ms: 300.5, diagnostics: [], detail: "patch: Widgets.fs" },
      { t: "fault", message: "System.Exception: boom\n   at Widgets.setup" },
      { t: "status", state: "applied", ms: 300.5, diagnostics: [], detail: "patch: Widgets.fs; set count: the knob refused it" },
    ]);
    await until(() => panel.posted.some((m) => m.tag === "status" && m.detail?.endsWith("refused it")), 2000);
    const notedAt = panel.posted.length;
    panel.webview.onDidReceiveMessage.fire({ tag: "ready" });
    await wait(20);
    const notedReplay = panel.posted.slice(notedAt);
    const statuses = notedReplay.filter((m) => m.tag === "status").map((m) => m.detail);
    check(JSON.stringify(statuses) === JSON.stringify(["patch: Widgets.fs", "patch: Widgets.fs; set count: the knob refused it"]), `a reload replays the status, then its note (${JSON.stringify(statuses)})`);
    check(notedReplay.some((m) => m.tag === "fault" && m.message.includes("boom")), "and the fault the note did not clear");
    host.send({ t: "status", state: "applied", ms: 310.5, diagnostics: [], detail: "patch: Widgets.fs" });
    await until(() => panel.posted.some((m) => m.tag === "status" && m.ms === 310.5), 2000);
    const clearedFaultAt = panel.posted.length;
    panel.webview.onDidReceiveMessage.fire({ tag: "ready" });
    await wait(20);
    check(!panel.posted.slice(clearedFaultAt).some((m) => m.tag === "fault") && panel.posted.slice(clearedFaultAt).filter((m) => m.tag === "status").length === 1, "a new applied status clears the fault and the note");

    // Three saves 50 ms apart, each answer after 100 ms with another text
    let n = 0;
    let inFlight = 0;
    let most = 0;
    const slow = (request) => {
      const i = ++n;
      inFlight++;
      most = Math.max(most, inFlight);
      return new Promise((r) => setTimeout(() => { inFlight--; r(answer(request, `save ${i}`)); }, 100));
    };
    generate = slow;
    let from = writes.length;
    for (let i = 0; i < 3; i++) {
      vscode.workspace.onDidSaveTextDocument.fire(widgetsDoc);
      if (i < 2) await wait(50);
    }
    await until(() => inFlight === 0 && n > 0, 3000);
    await wait(400);
    const texts = (start) => writes.slice(start).filter((w) => w.path === propsPath).map((w) => w.text);
    const askedTexts = (count, start = 0) => Array.from({ length: count }, (_, i) => textOf("App.Widgets.counter", `save ${start + i + 1}`));
    check(most === 1, "a request in flight makes the next one wait");
    check(n >= 2 && n <= 3, `three saves ask at most three times (${n})`);
    check(JSON.stringify(texts(from)) === JSON.stringify(askedTexts(n)), `one write per distinct answer asked for, in order (${texts(from).length} writes for ${n} answers)`);
    check(decode(fake.files.get(propsPath)) === askedTexts(n).at(-1), "and the file holds the last text");

    // Five saves 10 ms apart, all within one request: the waiting ones make one more request
    const n0 = n;
    from = writes.length;
    for (let i = 0; i < 5; i++) {
      vscode.workspace.onDidSaveTextDocument.fire(widgetsDoc);
      await wait(10);
    }
    await until(() => inFlight === 0 && n > n0 + 1, 3000);
    await wait(300);
    check(n - n0 === 2 && most === 1, `the saves made while a request was in flight make one request (${n - n0})`);
    check(JSON.stringify(texts(from)) === JSON.stringify(askedTexts(2, n0)) && decode(fake.files.get(propsPath)) === askedTexts(2, n0).at(-1), "and the latest answer is the file's");

    // A save of a file of another project asks nothing; one of another file of the project asks again
    generate = (request) => answer(request, "other file");
    const g1 = generated;
    vscode.workspace.onDidSaveTextDocument.fire(fake.fsharpDocument("/src/Lib/Lib.fs"));
    await wait(200);
    check(generated === g1 && executed("ranvier.preview.list").at(-1)?.args?.[0]?.uri === "file:///src/Lib/Lib.fs", "a save in another project asks no props file, once its project is known");
    vscode.workspace.onDidSaveTextDocument.fire(fake.fsharpDocument("/src/Other.fs"));
    await until(() => generated === g1 + 1, 2000);
    check(generated === g1 + 1 && executed("ranvier.preview.generate").at(-1)?.args?.[0]?.key === "App.Widgets.counter", "a save of another file of the project asks the open component's props again");
    await wait(100);

    // A failure naming the props file asks once more; a second one is the generator's bug
    const propsDir = argOf(host, "-props");
    const failingFile = propsDir + sep + "App.Widgets.counter.fs";
    const diagnostics = [`${failingFile}(3,4): error FS0001: This expression was expected to have type 'int'`];
    const failed = (ms, detail = "") => ({ t: "status", state: "failed", ms, diagnostics, detail });
    // The text names unsaved changes too: the server generates from its view of the files, unsaved buffers included
    // (review Minor 7)
    const bugText = "the generated props file does not compile, either because a file of the project has unsaved changes or because of a bug in Ranvier for F#";
    const bugs = () => panel.posted.filter((m) => typeof m.message === "string" && m.message.includes(bugText));
    generate = (request) => answer(request, "regenerated");
    const g2 = generated;
    host.send({ t: "status", state: "failed", ms: 5, diagnostics: ["/src/Widgets.fs(7,2): error FS0039: The value 'x' is not defined"], detail: "" });
    await wait(150);
    check(generated === g2, "a failure in the user's file asks nothing");
    host.send(failed(12.5));
    await until(() => generated > g2, 2000);
    await wait(100);
    check(generated === g2 + 1, `a failure naming props/<key>.fs asks generate once more (${generated - g2})`);
    check(decode(fake.files.get(propsPath)) === textOf("App.Widgets.counter", "regenerated"), "and writes the answer");
    host.send(failed(12.5, "stylesheet App.Styles.sheet: boom"));
    host.send({ t: "status", state: "waiting", ms: 3, diagnostics: [], detail: "waiting for the project to reload" });
    await wait(200);
    check(generated === g2 + 1 && bugs().length === 0, "the same failure repeated with a note, and a waiting status, ask nothing and show no bug");
    host.send(failed(20));
    await until(() => bugs().length > 0, 2000);
    const bug = bugs()[0];
    check(bug?.tag === "fault" && bug.message.includes(failingFile) && bug.path === failingFile, `the next failure on that file shows the generator-bug text with its path (${JSON.stringify(bug)})`);
    check(generated === g2 + 1, "without asking again");
    host.send(failed(30));
    await wait(200);
    check(generated === g2 + 1 && bugs().length === 1, "and the extension stops asking");
    host.send({ t: "status", state: "applied", ms: 40, diagnostics: [], detail: "patch: Widgets.fs" });
    host.send(failed(50));
    await until(() => generated > g2 + 1, 2000);
    check(generated === g2 + 2, "an applied status clears it: the next failure asks again");
    await wait(100);

    // A second save while the retry's request is in flight (a double Ctrl+S): the failure the host repeats meanwhile
    // is of the file that request replaces, so it is no bug; the first failure after the answer is
    host.send({ t: "status", state: "applied", ms: 55, diagnostics: [], detail: "patch: Widgets.fs" });
    let retries = 0;
    let retrying = 0;
    generate = (request) => {
      const i = ++retries;
      retrying++;
      return new Promise((r) => setTimeout(() => { retrying--; r(answer(request, `retry ${i}`)); }, 300));
    };
    const g4 = generated;
    const bugsBefore = bugs().length;
    host.send(failed(60));
    await until(() => generated === g4 + 1, 2000);
    vscode.workspace.onDidSaveTextDocument.fire(widgetsDoc);
    host.send(failed(61));
    await wait(100);
    check(bugs().length === bugsBefore, "a failure while the retry's request is in flight, after a second save, shows no bug");
    await until(() => retrying === 0 && retries === 2, 3000);
    await wait(100);
    check(generated === g4 + 2 && decode(fake.files.get(propsPath)) === textOf("App.Widgets.counter", "retry 2"), `the retry and the save ask once each, and the last answer is written (${generated - g4})`);
    host.send(failed(62));
    await until(() => bugs().length > bugsBefore, 2000);
    check(bugs().length === bugsBefore + 1, "the first failure after the answer is the generator's bug");

    // A props file edited on disk, its generated text unchanged: the retry writes it back
    host.send({ t: "status", state: "applied", ms: 65, diagnostics: [], detail: "patch: Widgets.fs" });
    generate = (request) => answer(request, "retry 2");
    fake.files.set(propsPath, new TextEncoder().encode("// edited by hand\n"));
    const g5 = generated;
    host.send(failed(70));
    await until(() => generated === g5 + 1, 2000);
    await wait(100);
    check(decode(fake.files.get(propsPath)) === textOf("App.Widgets.counter", "retry 2"), `the retry rewrites a props file that differs on disk, though its hash is the one written last (${JSON.stringify(decode(fake.files.get(propsPath)))})`);
    host.send({ t: "status", state: "applied", ms: 75, diagnostics: [], detail: "patch: Widgets.fs" });

    // A failure left alone while the retry's request is in flight is still known: a note that repeats it after the
    // answer is written is no bug, and a new failure after that is
    retries = 0;
    generate = (request) => {
      const i = ++retries;
      retrying++;
      return new Promise((r) => setTimeout(() => { retrying--; r(answer(request, `noted ${i}`)); }, 300));
    };
    const g6 = generated;
    const bugsAtNote = bugs().length;
    host.send(failed(76));
    await until(() => generated === g6 + 1, 2000);
    host.send(failed(77));
    await until(() => retrying === 0 && retries === 1, 3000);
    await wait(100);
    check(decode(fake.files.get(propsPath)) === textOf("App.Widgets.counter", "noted 1"), "the retry's answer is written");
    host.send(failed(77, "knob count: set to 5"));
    await wait(200);
    check(bugs().length === bugsAtNote && generated === g6 + 1, "a note repeating a failure that came while the retry was in flight shows no bug and asks nothing");
    host.send(failed(78));
    await until(() => bugs().length > bugsAtNote, 2000);
    check(bugs().length === bugsAtNote + 1, "a new failure after the regenerated file is evaluated is the generator's bug");
    host.send({ t: "status", state: "applied", ms: 79, diagnostics: [], detail: "patch: Widgets.fs" });

    // A props build that throws (a component's factory throwing on a generated value) is no compile error, and asking
    // for the file again cannot fix it: nothing is asked and no generator bug is shown, and the exception is the fault
    // (the coordinator's item, from the host's erg-N1). Both hosts' shapes.
    const faults = () => panel.posted.filter((m) => m.tag === "fault");
    generate = (request) => answer(request, "after a throw");
    await wait(350);
    const throwAt = generated;
    const bugsAtThrow = bugs().length;
    const hostFault = (message) => ({ t: "fault", message: `System.Exception: ${message}\n   at RanvierPreview.App_Widgets_counter.preview@4` });
    // The fixed host: its fault, then `failed` with a diagnostic of the props file at the trace's line
    const thrown = (ms, line, message, detail) => ({ t: "status", state: "failed", ms, diagnostics: [`${failingFile}(${line},0): ${message}`], detail });
    host.sendMany([hostFault("boom from the props file"), thrown(90.5, 4, "boom from the props file", "the preview of App.Widgets.counter failed to build: boom from the props file")]);
    await wait(300);
    check(generated === throwAt && bugs().length === bugsAtThrow, `the fixed host's build that throws asks nothing and shows no generator bug (${generated - throwAt})`);
    check(faults().at(-1)?.message?.startsWith("System.Exception: boom from the props file"), `the host's fault is the fault (${faults().at(-1)?.message})`);
    // A save that evaluates nothing builds it again: another fault and failure, still nothing asked
    host.sendMany([hostFault("boom from the props file"), thrown(91.5, 4, "boom from the props file", "the preview of App.Widgets.counter failed to build: boom from the props file")]);
    await wait(300);
    check(generated === throwAt && bugs().length === bugsAtThrow, "nor does the same throw again");
    // An open whose preview throws, with no fault of the host's to show: the extension shows the exception
    host.send(thrown(92.5, 1, "boom at open", "App.Widgets.counter: its preview failed to build: boom at open; App.Widgets.counter stays mounted as it was"));
    await until(() => faults().at(-1)?.message?.includes("boom at open"), 2000);
    const ownFault = faults().at(-1);
    check(
      ownFault?.message === "the preview of App.Widgets.counter failed to build: boom at open" && ownFault.path === failingFile && generated === throwAt && bugs().length === bugsAtThrow,
      `an open's throw with no fault of the host's is shown as the fault, nothing asked (${JSON.stringify(ownFault)})`
    );
    // Hmr 0.2.0: a build that throws fails with no diagnostic of the props file
    host.sendMany([hostFault("boom in 0.2.0"), { t: "status", state: "failed", ms: 93.5, diagnostics: [], detail: "eval 1 props files; boom in 0.2.0" }]);
    await wait(300);
    check(generated === throwAt && bugs().length === bugsAtThrow && faults().at(-1)?.message?.includes("boom in 0.2.0"), "0.2.0's build that throws asks nothing either, and its fault shows");
    // A compile error of the props file after them is still asked for once more
    host.send({ t: "status", state: "applied", ms: 94.5, diagnostics: [], detail: "patch: Widgets.fs" });
    host.send(failed(95));
    await until(() => generated === throwAt + 1, 2000);
    await wait(100);
    check(generated === throwAt + 1 && bugs().length === bugsAtThrow, `a compile error after them is asked for once more (${generated - throwAt})`);
    host.send({ t: "status", state: "applied", ms: 96, diagnostics: [], detail: "patch: Widgets.fs" });

    // A regeneration the server cannot answer is logged
    const channel = calls.channels.find((c) => c.name === "Ranvier");
    const logged = (text) => (channel?.lines ?? []).some((l) => l.startsWith("[preview]") && l.includes(text));
    generate = () => null;
    vscode.workspace.onDidSaveTextDocument.fire(widgetsDoc);
    await until(() => logged("was not made again: no loaded project holds"), 2000);
    check(logged("was not made again: no loaded project holds file:///src/Widgets.fs"), "a null answer to a regeneration is logged");
    generate = () => {
      throw new Error("the server went away");
    };
    vscode.workspace.onDidSaveTextDocument.fire(widgetsDoc);
    await until(() => logged("the server went away"), 2000);
    check(logged("was not made again: ranvier.preview.generate failed: the server went away"), "and so is a failed one");
    await wait(50);

    // Another component of the project opens in the running host, in the same panel
    const hostsNow = dotnet.hosts.length;
    const unresolved = [{ name: "App.Styles.gone", reason: "no value App.Styles.gone" }];
    generate = (request) => ({ ...answer(request, "panel"), stylesheets: unresolved });
    const postedAtOpen = panel.posted.length;
    await vscode.commands.executeCommand("ranvier.preview.show", "file:///src/Other.fs", "App.Other.panel");
    await until(() => host.received.some((m) => m.t === "open"), 2000);
    const opened = host.received.find((m) => m.t === "open");
    check(dotnet.hosts.length === hostsNow && opened?.key === "App.Other.panel" && opened.file === propsDir + sep + "App.Other.panel.fs", `another component of the project is opened in the running host (${JSON.stringify(opened)})`);
    check(decode(fake.files.get(`${dir}/props/App.Other.panel.fs`)) === textOf("App.Other.panel", "panel"), "after its props file is written");
    check(previewPanels().length === 1 && panel.title.includes("panel"), `in the same panel (${panel.title})`);
    const atOpen = panel.posted.slice(postedAtOpen);
    check(atOpen.some((m) => m.tag === "component" && m.key === "App.Other.panel"), "which is told the component");
    check(atOpen.some((m) => m.tag === "unresolved" && same(m.unresolved, unresolved)), `and the stylesheets the generator could not resolve (${JSON.stringify(atOpen.find((m) => m.tag === "unresolved"))})`);

    // With no arguments, the component at the cursor: the last one declared at or above its line. The editor's lines
    // are 0-based and the server's 1-based: counter is on 0-based line 4, Gauge on 11
    const active = { document: fake.editor.document, selection: fake.editor.selection };
    fake.editor.document = widgetsDoc;
    const showAt = async (line) => {
      fake.editor.selection = { active: new vscode.Position(line, 0) };
      await vscode.commands.executeCommand("ranvier.preview.show");
    };
    generate = (request) => answer(request, "cursor");
    const gCursor = generated;
    await showAt(3);
    check(generated === gCursor && (calls.infos.at(-1) ?? "").includes("no Ranvier.View component at or above the cursor"), `a cursor above every component previews nothing (${calls.infos.at(-1)})`);
    await showAt(11);
    check(generated === gCursor && (calls.infos.at(-1) ?? "").startsWith("Gauge needs captured props"), `a cursor on a component's own declaration line is that component's (${calls.infos.at(-1)})`);
    await showAt(4);
    fake.editor.document = active.document;
    fake.editor.selection = active.selection;
    check(generated === gCursor + 1 && executed("ranvier.preview.generate").at(-1)?.args?.[0]?.key === "App.Widgets.counter", "show with no arguments previews the component at the cursor, on its declaration line");
    await until(() => host.received.filter((m) => m.t === "open").length === 2, 2000);
    check(host.received.filter((m) => m.t === "open").at(-1)?.key === "App.Widgets.counter", "in the running host");

    // pick: the project's components
    fake.quickPickAnswers.push((items) => items.find((i) => i.key === "App.Other.panel"));
    await vscode.commands.executeCommand("ranvier.preview.pick");
    const pickItems = calls.quickPicks.at(-1)?.items ?? [];
    check(executed("ranvier.preview.list").some((c) => c.args[0].scope === "project" && c.args[0].uri === "file:///src/App.fs"), "pick asks the list of the active file's project");
    check(pickItems.length === 4 && pickItems.some((i) => i.key === "App.Other.panel"), `and offers its components (${pickItems.length})`);
    check(same(executed("ranvier.preview.generate").at(-1)?.args?.[0], { uri: "file:///src/Other.fs", key: "App.Other.panel", stylesheets: sheets }),"the one picked is shown from its own file");

    // resetState and restart
    await vscode.commands.executeCommand("ranvier.preview.resetState");
    await until(() => host.received.some((m) => m.t === "reset"), 2000);
    check(host.received.some((m) => m.t === "reset"), "resetState sends reset");
    panel.webview.onDidReceiveMessage.fire({ tag: "reset" });
    await until(() => host.received.filter((m) => m.t === "reset").length === 2, 2000);
    check(host.received.filter((m) => m.t === "reset").length === 2, "and so does the panel's reset");
    // The restarted host ignores close, so it lives for the 2 s grace after a stop. The preview's props file is gone, as
    // after the folder is deleted: the restart writes it again before the host starts (review Minor 6)
    dotnet.host = { protocol: "1.0", linger: true };
    const hostsRestart = dotnet.hosts.length;
    const postedAtRestart = panel.posted.length;
    const otherProps = `${dir}/props/App.Other.panel.fs`;
    generate = (request) => answer(request, "restarted");
    fake.files.delete(otherProps);
    const spawnsAtRestart = dotnet.spawns.length;
    await vscode.commands.executeCommand("ranvier.preview.restart");
    await until(() => dotnet.hosts.length > hostsRestart, 5000);
    dotnet.host = { protocol: "1.0" };
    const restarted = dotnet.hosts.at(-1);
    const rewritten = writes.find((w) => w.path === otherProps && w.text === textOf("App.Other.panel", "restarted"));
    check(!!rewritten && rewritten.spawns === spawnsAtRestart, `a restart writes a props file that is gone, before the build and the host (${rewritten?.spawns} spawns then, ${spawnsAtRestart} before)`);
    check(host.received.some((m) => m.t === "close") && argOf(restarted, "-open") === "App.Other.panel", `restart closes the host and starts another on the open component (${argOf(restarted, "-open")})`);
    restarted.send({ t: "status", state: "ready", ms: 0, diagnostics: [], detail: "" });
    await until(() => restarted.received.some((m) => m.t === "resize"), 2000);
    check(restarted.received.some((m) => m.t === "resize" && m.width === 768 && m.height === 1024), "once ready, the restarted host is sized as the panel's preset");
    const progress = panel.posted.slice(postedAtRestart).filter((m) => m.tag === "host").map((m) => `${m.state}: ${(m.output ?? []).join(" | ")}`);
    check(progress.some((p) => p.startsWith("building: ") && p.includes("Build succeeded.")), `the build's output shows in the panel as it comes (${progress.join("; ")})`);

    // Closing the panel closes the host; a save then asks nothing
    panel.dispose();
    await until(() => restarted.received.some((m) => m.t === "close"), 2000);
    check(restarted.received.some((m) => m.t === "close"), "closing the panel closes the host");
    const g3 = generated;
    vscode.workspace.onDidSaveTextDocument.fire(widgetsDoc);
    await wait(200);
    check(generated === g3, "and a save asks nothing once the preview is closed");

    // Shown again while the closed host is still on its way out: a new host, once the old one has gone
    await vscode.commands.executeCommand("ranvier.preview.show", uri, "App.Widgets.counter");
    const last = dotnet.hosts.at(-1);
    check(!isAlive(restarted.pid) && !restarted.received.some((m) => m.t === "open"), "show soon after a close waits for the closing host, and sends it nothing");
    check(previewPanels().length === 2 && last !== restarted && isAlive(last.pid) && argOf(last, "-open") === "App.Widgets.counter", "then opens a panel and a new host on the component");

    // Hmr 0.2.0 reports a failed -open inside `ready` alone, and nothing follows it: a ready that comes with no knobs of
    // the open key since the host's hello, and no status after it, says the component did not open (review Minor 1).
    // The fixed host sends the open's status and knobs right after its ready.
    {
      const shown = previewPanels()[1];
      shown.webview.onDidReceiveMessage.fire({ tag: "ready" });
      const didNotOpen = () => shown.posted.filter((m) => m.tag === "fault" && (m.message ?? "").includes("did not open"));
      const ready = { t: "status", state: "ready", ms: 0, diagnostics: [], detail: "" };
      // 0.2.0 opened the component: its knobs came before the ready. They hold no value to restore, so the next hosts
      // get no restore, which the fake would answer with knobs
      last.sendMany([{ t: "knobs", key: "App.Widgets.counter", items: [], stylesheets: [] }, ready]);
      await wait(2300);
      check(didNotOpen().length === 0, "a ready after knobs of the open key is no failure");
      let at = dotnet.hosts.length;
      await vscode.commands.executeCommand("ranvier.preview.restart");
      await until(() => dotnet.hosts.length > at, 5000);
      const fixed = dotnet.hosts.at(-1);
      fixed.sendMany([ready, { t: "status", state: "applied", ms: 40, diagnostics: [], detail: "open: opened App.Widgets.counter, mounted in 9.0 ms" }, { t: "knobs", key: "App.Widgets.counter", items: [], stylesheets: [] }]);
      await wait(2300);
      check(didNotOpen().length === 0 && !fixed.received.some((m) => m.t === "restore"), "the fixed host's ready, then its open's status, is no failure");
      at = dotnet.hosts.length;
      await vscode.commands.executeCommand("ranvier.preview.restart");
      await until(() => dotnet.hosts.length > at, 5000);
      dotnet.hosts.at(-1).send({ ...ready, detail: "fsi warm 900 ms, props 0/1 files: App.Widgets.counter.fs(3,4): boom" });
      await until(() => didNotOpen().length > 0, 4000);
      const silent = didNotOpen()[0];
      check(didNotOpen().length === 1 && (silent?.message ?? "").startsWith("counter did not open"), `a ready with nothing of the open key says the component did not open (${silent?.message})`);
    }

    // A save while the preview starts. Hmr 0.2.0 (here through hostVersion) takes the sources as the build compiled
    // them, so a save after the build started and before `ready` is missed: the panel says so. Hmr 0.4.0 (pinned
    // below) reloads it itself. A save during the build builds once more, with either (the coordinator's item on saves during
    // the build). A save during that second build may be missed by any host, since the compiler can have read the text
    // before it: the panel says to restart if the window does not show it
    {
      const shown = previewPanels()[1];
      const knobsReady = [{ t: "knobs", key: "App.Widgets.counter", items: [], stylesheets: [] }, { t: "status", state: "ready", ms: 0, diagnostics: [], detail: "" }];
      const savedEarly = () => shown.posted.filter((m) => m.tag === "fault" && m.message === "saved while the preview started: restart the preview to see it");
      const savedInBuild = () => shown.posted.filter((m) => m.tag === "fault" && m.message === "saved while the preview built: restart the preview if the window does not show it");
      const buildSpawns = () => dotnet.spawns.filter((s) => s.args[0] === "build").length;
      const restartSaving = async (saveDuringBuild, saveDuringSecondBuild = false) => {
        const at = dotnet.hosts.length;
        const buildsAt = buildSpawns();
        const restarting = vscode.commands.executeCommand("ranvier.preview.restart");
        if (saveDuringBuild) {
          await until(() => buildSpawns() > buildsAt, 5000);
          vscode.workspace.onDidSaveTextDocument.fire(widgetsDoc);
        }
        if (saveDuringSecondBuild) {
          await until(() => buildSpawns() > buildsAt + 1, 5000);
          vscode.workspace.onDidSaveTextDocument.fire(widgetsDoc);
        }
        await restarting;
        await until(() => dotnet.hosts.length > at, 5000);
        return buildSpawns() - buildsAt;
      };
      fake.config["ranvier.preview.hostVersion"] = "0.2.0";
      vscode.workspace.onDidChangeConfiguration.fire({ affectsConfiguration: (s) => s === "ranvier" || s === "ranvier.preview" });
      await restartSaving(false);
      const releasedHarness = decode(fake.files.get(`${dir}/Preview.Host.fsproj`)) ?? "";
      check(
        releasedHarness.includes('Include="Ranvier.View.WebCore.Hmr" Version="0.2.0"') && !releasedHarness.includes("Ranvier.View.Preview"),
        "a hostVersion of 0.2.0 restarts the preview on Hmr 0.2.0, with no Preview reference beside it"
      );
      // A file of a project the previewed one references
      vscode.workspace.onDidSaveTextDocument.fire(fake.fsharpDocument("/src/Lib/Lib.fs"));
      dotnet.hosts.at(-1).sendMany(knobsReady);
      await until(() => savedEarly().length > 0, 2000);
      check(savedEarly().length === 1, "a save while a 0.2.0 host starts is noted in the panel");
      fake.config["ranvier.preview.hostVersion"] = "0.4.0";
      vscode.workspace.onDidChangeConfiguration.fire({ affectsConfiguration: (s) => s === "ranvier" || s === "ranvier.preview" });
      await restartSaving(false);
      vscode.workspace.onDidSaveTextDocument.fire(widgetsDoc);
      dotnet.hosts.at(-1).sendMany(knobsReady);
      await wait(300);
      check(savedEarly().length === 1, "and not for a host that reloads it itself");
      dotnet.build = { lines: ["Build succeeded."], code: 0, delayMs: 400 };
      const built = await restartSaving(true);
      check(built === 2, `a save during the build builds once more before the host starts (${built} builds)`);
      dotnet.hosts.at(-1).sendMany(knobsReady);
      await wait(300);
      check(savedEarly().length === 1 && savedInBuild().length === 0, "and the build took it: nothing to note");
      const builtTwice = await restartSaving(true, true);
      check(builtTwice === 2, `a save during the second build builds no third time (${builtTwice} builds)`);
      dotnet.hosts.at(-1).sendMany(knobsReady);
      await until(() => savedInBuild().length > 0, 2000);
      check(savedInBuild().length === 1 && savedEarly().length === 1, "a save during the second build is noted at the 0.4.0 host's ready");
      dotnet.build = { lines: ["Build succeeded."], code: 0 };
      delete fake.config["ranvier.preview.hostVersion"];
      vscode.workspace.onDidChangeConfiguration.fire({ affectsConfiguration: (s) => s === "ranvier" || s === "ranvier.preview" });
    }

    // Frames in the panel: `-panel` for the setting's panel target on an Hmr that has it, relayed frames, input and
    // clipboard, and the picker's `target` message
    {
      const shown = previewPanels()[1];
      const reconfigure = () => vscode.workspace.onDidChangeConfiguration.fire({ affectsConfiguration: (s) => s === "ranvier" || s === "ranvier.preview" });
      const restartHost = async () => {
        const at = dotnet.hosts.length;
        await vscode.commands.executeCommand("ranvier.preview.restart");
        await until(() => dotnet.hosts.length > at, 5000);
        const next = dotnet.hosts.at(-1);
        await until(() => next.connections > 0, 3000);
        return next;
      };
      const hostMessages = () => shown.posted.filter((m) => m.tag === "host");
      const ready = { t: "status", state: "ready", ms: 3, diagnostics: [], detail: "" };
      dotnet.host = { protocol: "1.1" };

      // Hmr 0.4.0, pinned: panel is the setting's default, and the host predates it
      fake.config["ranvier.preview.hostVersion"] = "0.4.0";
      reconfigure();
      let h = await restartHost();
      check(!h.argv.includes("-panel"), `an Hmr before 0.5.0 gets no -panel (${h.argv.join(" ")})`);
      const noted = () => shown.posted.filter((m) => m.tag === "status" && (m.detail ?? "").includes("opens in a window") && (m.detail ?? "").includes("0.4.0"));
      const notedBefore = noted().length;
      h.send(ready);
      await until(() => noted().length > notedBefore, 2000);
      check(noted().length === notedBefore + 1 && noted().at(-1).state === "ready" && (noted().at(-1).detail ?? "").includes("predates panel frames"), `and the panel says it opens in a window, naming the Hmr (${noted().at(-1)?.detail})`);

      // The shipped table's host (0.5.0) gets -panel by default, with no hostVersion
      delete fake.config["ranvier.preview.hostVersion"];
      reconfigure();
      h = await restartHost();
      check(h.argv.includes("-panel"), `the shipped table's host gets -panel by default (${h.argv.join(" ")})`);

      // Hmr 0.5.0 and the default target
      fake.config["ranvier.preview.hostVersion"] = "0.5.0";
      reconfigure();
      h = await restartHost();
      check(h.argv.includes("-panel"), `target panel on Hmr 0.5.0 passes -panel (${h.argv.join(" ")})`);
      // The setting's native, with a panel-capable Hmr: no -panel
      fake.config["ranvier.preview.target"] = "native";
      reconfigure();
      const windowed = await restartHost();
      check(!windowed.argv.includes("-panel"), "target native in the setting passes no -panel");
      delete fake.config["ranvier.preview.target"];
      reconfigure();
      // The setting changed to panel with no restart: the host that runs is a window by choice, and no note says otherwise
      const notesAt = noted().length;
      windowed.send(ready);
      await wait(150);
      check(noted().length === notesAt, "no note on a window host after the setting changed without a restart");
      h = await restartHost();
      check(h.argv.includes("-panel"), "and the default passes it again");
      const noteCount = noted().length;
      h.send(ready);
      await until(() => hostMessages().some((m) => m.surface === "panel"), 2000);
      check(hostMessages().some((m) => m.state === "running" && m.surface === "panel"), "hello's surface reaches the panel in its host message");
      check(noted().length === noteCount, "and no note on a host that has panel frames");
      shown.webview.onDidReceiveMessage.fire({ tag: "ready" });
      await wait(10);

      // Frames: bytes to the webview as they come, never replayed
      h.sendBinary([9, 8, 7, 6]);
      h.sendBinary([5, 4]);
      await until(() => shown.posted.filter((m) => m.t === "pixels").length === 2, 2000);
      const pixels = shown.posted.filter((m) => m.t === "pixels");
      check(pixels.length === 2 && pixels[0].data instanceof Uint8Array && pixels[0].data.join() === "9,8,7,6" && pixels[1].data.join() === "5,4", `a binary frame reaches the webview as pixels bytes (${JSON.stringify(pixels.map((p) => [...p.data]))})`);

      // Cursor and clipboard
      h.send({ t: "cursor", cursor: "pointer" });
      h.send({ t: "clipboard", text: "copied text" });
      await until(() => calls.clipboard === "copied text", 2000);
      check(calls.clipboard === "copied text", `clipboard writes the clipboard (${calls.clipboard})`);
      check(shown.posted.some((m) => m.t === "cursor" && m.cursor === "pointer"), "cursor reaches the webview");
      const postedAt = shown.posted.length;
      shown.webview.onDidReceiveMessage.fire({ tag: "ready" });
      await wait(10);
      const replayed = shown.posted.slice(postedAt);
      check(replayed.some((m) => m.t === "cursor" && m.cursor === "pointer") && !replayed.some((m) => m.t === "pixels"), "a webview that loads again gets the cursor, and no frame");

      // Input: the protocol's own requests, unchanged
      const mouse = { t: "mouse", action: "down", x: 10.5, y: 4, button: 0, clicks: 1, modifiers: 0 };
      const key = { t: "key", action: "down", key: "a", code: "KeyA", text: "", modifiers: 2, repeat: false };
      const drawn = { t: "drawn" };
      const extra = [{ t: "wheel", x: 1, y: 2, dx: 0, dy: 16, modifiers: 0 }, { t: "focus", focused: true }, { t: "compose", action: "update", text: "e", start: 1, end: 1 }, { t: "paste", text: "p" }, { t: "repaint" }];
      for (const m of [mouse, key, drawn, ...extra]) shown.webview.onDidReceiveMessage.fire(m);
      await until(() => h.received.some((m) => m.t === "repaint"), 2000);
      const got = (t) => h.received.find((m) => m.t === t);
      check(same(got("mouse"), mouse) && same(got("key"), key) && same(got("drawn"), drawn), "mouse, key and drawn reach the pipe unchanged");
      check(extra.every((m) => same(got(m.t), m)), "and so do wheel, focus, compose, paste and repaint");

      // The picker's target: a restart with the other target, the setting not written
      const updatesAt = calls.updates.length;
      shown.webview.onDidReceiveMessage.fire({ t: "target", target: "native" });
      await until(() => dotnet.hosts.length > dotnet.hosts.indexOf(h) + 1, 5000);
      let n = dotnet.hosts.at(-1);
      await until(() => n.connections > 0, 3000);
      check(n !== h && !n.argv.includes("-panel"), `target native restarts the host without -panel (${n.argv.join(" ")})`);
      check(calls.updates.length === updatesAt && fake.config["ranvier.preview.target"] === undefined, "the setting is not written");
      shown.webview.onDidReceiveMessage.fire({ t: "target", target: "panel" });
      await until(() => dotnet.hosts.at(-1) !== n, 5000);
      n = dotnet.hosts.at(-1);
      check(n.argv.includes("-panel"), "and target panel restarts it with -panel again");

      // The kept size: a size already sent is not sent again (a panel that loads again posts Fit anew), and a change of
      // target drops it, so a window does not open at the panel area's Fit size
      const sizes = (host) => host.received.filter((m) => m.t === "resize");
      await until(() => n.connections > 0, 3000);
      n.send(ready);
      await wait(150);
      const base = sizes(n).length;
      shown.webview.onDidReceiveMessage.fire({ tag: "resize", width: 640, height: 480, scale: 1 });
      shown.webview.onDidReceiveMessage.fire({ tag: "resize", width: 640, height: 480, scale: 1 });
      await until(() => sizes(n).length > base, 2000);
      await wait(100);
      check(sizes(n).length === base + 1, `a resize to the size the host has is not sent again (${sizes(n).length - base})`);
      shown.webview.onDidReceiveMessage.fire({ tag: "resize", width: 800, height: 600, scale: 1 });
      await until(() => sizes(n).length === base + 2, 2000);
      check(sizes(n).at(-1).width === 800, "and another size is");
      shown.webview.onDidReceiveMessage.fire({ t: "target", target: "native" });
      await until(() => dotnet.hosts.at(-1) !== n, 5000);
      const inWindow = dotnet.hosts.at(-1);
      await until(() => inWindow.connections > 0, 3000);
      inWindow.send(ready);
      await wait(150);
      check(!inWindow.argv.includes("-panel") && sizes(inWindow).length === 0, `a window host opened by the target picker is sent no Fit size (${sizes(inWindow).length})`);
      shown.webview.onDidReceiveMessage.fire({ t: "target", target: "panel" });
      await until(() => dotnet.hosts.at(-1) !== inWindow, 5000);
      n = dotnet.hosts.at(-1);
      await until(() => n.connections > 0, 3000);
      n.send(ready);
      await wait(150);
      check(n.argv.includes("-panel") && sizes(n).length === 0, `and a panel host after it none either, until the panel posts Fit (${sizes(n).length})`);
      shown.webview.onDidReceiveMessage.fire({ tag: "resize", width: 800, height: 600, scale: 1 });
      await until(() => sizes(n).length === 1, 2000);
      check(sizes(n)[0].width === 800, "which is sent, the size it had before being dropped");

      // The picker beats the setting until the setting changes
      const targetChanged = () => vscode.workspace.onDidChangeConfiguration.fire({ affectsConfiguration: (s) => s === "ranvier" || s === "ranvier.preview" || s === "ranvier.preview.target" });
      fake.config["ranvier.preview.target"] = "native";
      reconfigure();
      const picked = await restartHost();
      check(picked.argv.includes("-panel"), "the picker's target still wins over the setting after other settings change");
      targetChanged();
      const set = await restartHost();
      check(!set.argv.includes("-panel"), `a change of the target setting applies at the next host start (${set.argv.join(" ")})`);
      delete fake.config["ranvier.preview.target"];
      targetChanged();
      n = await restartHost();
      check(n.argv.includes("-panel"), "and so does the next, back to the default");

      // A target that is neither is ignored; a cursor with no cursor and a clipboard with no text are too
      const hostsAtBad = dotnet.hosts.length;
      const postedAtBad = shown.posted.length;
      shown.webview.onDidReceiveMessage.fire({ t: "target", target: "browser" });
      shown.webview.onDidReceiveMessage.fire({ t: "target" });
      n.send({ t: "cursor" });
      n.send({ t: "clipboard" });
      n.send({ t: "cursor", cursor: 4 });
      await wait(300);
      const clipboardBefore = calls.clipboard;
      check(dotnet.hosts.length === hostsAtBad, "a target message with another value restarts nothing");
      check(calls.clipboard === "copied text" && calls.clipboard === clipboardBefore, `a clipboard with no text writes nothing (${calls.clipboard})`);
      check(shown.posted.slice(postedAtBad).filter((m) => m.t === "cursor").length === 0, `and a cursor with no name, or with a number, posts nothing (${JSON.stringify(shown.posted.slice(postedAtBad).filter((m) => m.t === "cursor"))})`);

      // A restart that fails (an Hmr with no preview mode) leaves the host and the note as they were
      fake.config["ranvier.preview.hostVersion"] = "0.1.0";
      reconfigure();
      const notesBeforeFail = noted().length;
      shown.webview.onDidReceiveMessage.fire({ t: "target", target: "native" });
      await wait(300);
      shown.webview.onDidReceiveMessage.fire({ t: "target", target: "panel" });
      await wait(300);
      n.send(ready);
      await wait(150);
      check(dotnet.hosts.at(-1) === n && noted().length === notesBeforeFail, "a failed restart adds no note");
      fake.config["ranvier.preview.hostVersion"] = "0.5.0";
      reconfigure();

      // Input with no host connected is dropped
      n.exit(0);
      await until(() => n.exited, 3000);
      const hostsAtExit = dotnet.hosts.length;
      shown.webview.onDidReceiveMessage.fire({ t: "mouse", action: "move", x: 777, y: 1, button: -1, clicks: 0, modifiers: 0 });
      await wait(200);
      check(dotnet.hosts.length === hostsAtExit && !n.received.some((m) => m.x === 777), "input with no host connected is dropped");

      delete fake.config["ranvier.preview.hostVersion"];
      reconfigure();
      dotnet.host = { protocol: "1.0" };
    }

    // A restart still reading the host table when the panel closes starts no host
    const second = previewPanels()[1];
    second.webview.onDidReceiveMessage.fire({ tag: "ready" });
    let release;
    const gate = new Promise((r) => (release = r));
    const readFile = vscode.workspace.fs.readFile;
    let held = 0;
    vscode.workspace.fs.readFile = async (u) => {
      if (u.fsPath.endsWith("preview-hosts.json")) {
        held++;
        await gate;
      }
      return readFile(u);
    };
    const spawnsAtRace = dotnet.spawns.length;
    const hostsAtRace = dotnet.hosts.length;
    const restarting = vscode.commands.executeCommand("ranvier.preview.restart");
    await until(() => held > 0, 2000);
    second.dispose();
    vscode.workspace.fs.readFile = readFile;
    release();
    await restarting;
    await wait(500);
    check(held === 1 && dotnet.spawns.length === spawnsAtRace && dotnet.hosts.length === hostsAtRace, `a restart whose awaits are pending when the panel closes starts no host (${dotnet.spawns.length - spawnsAtRace} spawns)`);

    // deactivate ends once every host has stopped
    const stopping = extension.deactivate();
    check(typeof stopping?.then === "function", "deactivate returns a promise");
    await stopping;
    check(!isAlive(last.pid), "that ends once the hosts have stopped");
  } finally {
    vscode.workspace.fs.writeFile = writeFile;
  }
}
