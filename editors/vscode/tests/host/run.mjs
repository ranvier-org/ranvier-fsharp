// Activates dist/extension.js against tests/host/vscode.mjs and a fake server, runs its commands and providers, and
// checks what it asks the server and shows.
import Module from "node:module";
import { readFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import { createVscode } from "./vscode.mjs";
import { runPreviewHarnessTests } from "./preview-harness.test.mjs";
import { createFakeDotnet, runPreviewHostTests } from "./preview-host.test.mjs";
import { runPreviewTests } from "./preview.test.mjs";

const root = join(dirname(fileURLToPath(import.meta.url)), "..", "..");
const manifest = JSON.parse(readFileSync(join(root, "package.json"), "utf8"));
const fixture = JSON.parse(readFileSync(join(root, "tests", "fixtures", "graph.json"), "utf8"));
const fake = createVscode();
const { vscode, calls, server } = fake;

// `dotnet`, spawned through child_process, is fake-preview-host.mjs
const dotnet = createFakeDotnet();
const load = Module._load;
Module._load = function (request, ...rest) {
  if (request === "vscode") return vscode;
  if (request === "child_process" || request === "node:child_process") return dotnet.childProcess;
  return load.call(this, request, ...rest);
};
const extension = Module.createRequire(import.meta.url)(join(root, "dist", "extension.js"));

let failures = 0;
let passes = 0;
const check = (ok, what) => {
  if (ok) passes++;
  else {
    failures++;
    console.error(`FAIL ${what}`);
  }
};
const wait = (ms) => new Promise((r) => setTimeout(r, ms));
const serverCalls = (id) => calls.executed.filter((c) => c.id === id);

// The server: ranvierautocomplete with the analysis on
let stamp = 3;
let analysis = true;
server.commands["ranvier.status"] = () => (analysis ? { protocol: 1, stamp, projects: [{ name: "App", path: "/src/App.fsproj", built: true, complete: true, nodes: 3, writes: 1 }] } : null);
server.commands["ranvier.graph"] = (request) => (analysis ? { ...fixture, stamp, scope: request.scope } : null);
server.commands["ranvier.details"] = (request) => ({ protocol: 1, kind: request.kind, at: request.at, title: "signal count", lines: ["read by 1 memo"], links: [], why: [] });
server.commands["ranvier.hold"] = () => null;
server.commands["ranvier.toggle"] = () => null;
fake.diagnostics.push([vscode.Uri.file("/src/App.fs"), [{ source: "Ranvier", code: "RVR002", message: "two writes", range: new vscode.Range(9, 4, 9, 14) }]]);

const context = { subscriptions: [], extensionUri: vscode.Uri.file("/ext"), extensionPath: "/ext" };
extension.activate(context);

// Every command the manifest contributes is registered, and nothing else
const contributed = manifest.contributes.commands.map((c) => c.command).sort();
const registered = [...calls.registered.keys()].sort();
check(JSON.stringify(contributed) === JSON.stringify(registered), `the registered commands are the contributed ones (${registered.join(", ")})`);
check(context.subscriptions.length > registered.length, "everything is disposed with the extension");

// It finds the server
await wait(700);
check(calls.contexts["ranvier.available"] === true && calls.contexts["ranvier.analysisOn"] === true, "the server is found, with the analysis on");
check(calls.statusBar.visible && calls.statusBar.text.includes("3") && calls.statusBar.text.includes("$(warning) 1"), `the status bar counts nodes and hazards (${calls.statusBar.text})`);

// The graph view
await vscode.commands.executeCommand("ranvier.graph.show");
const panel = calls.panels[0];
check(!!panel && panel.viewType === "ranvier.graph", "Show Reactive Graph opens the view");
check(/script-src 'nonce-[A-Za-z0-9]{32}'/.test(panel.webview.html) && panel.webview.html.includes("/ext/dist/webview.js"), "its page loads the webview script under a nonce");
check(panel.options.enableScripts === true && panel.options.retainContextWhenHidden === false, "scripts on, no retained context by default");
check(serverCalls("ranvier.graph").length === 1 && serverCalls("ranvier.graph")[0].args[0].scope === "file", "it asks for the file's graph");
check(serverCalls("ranvier.graph")[0].args[0].uri === "file:///src/App.fs" && serverCalls("ranvier.graph")[0].args[0].maxNodes === 400, "of the active file, within maxNodes");

panel.webview.onDidReceiveMessage.fire({ tag: "ready" });
await wait(10);
const graphMessage = panel.posted.find((m) => m.tag === "graph");
check(graphMessage?.graph?.stamp === 3 && graphMessage.options.renderLimit === 600, "once ready the view gets the graph and its options");

panel.webview.onDidReceiveMessage.fire({ tag: "details", id: "n1", kind: "node", at: fixture.nodes[0].at });
await wait(10);
check(panel.posted.some((m) => m.tag === "details" && m.id === "n1" && m.details.lines[0] === "read by 1 memo"), "a details request is answered");

panel.webview.onDidReceiveMessage.fire({ tag: "reveal", at: fixture.nodes[0].at });
await wait(10);
const revealed = calls.shown.at(-1);
check(revealed?.options?.selection?.start?.line === 5 && revealed.options.selection.start.character === 4, "a reveal opens the source at the 0-based line");

panel.webview.onDidReceiveMessage.fire({ tag: "export", format: "mermaid" });
await wait(20);
check(calls.opened.some((o) => o.language === "markdown" && o.content.startsWith("```mermaid\nflowchart LR\n")), "a Mermaid export opens as Markdown");
check(calls.clipboard?.startsWith("```mermaid"), "and is copied");

// The Store keeps the answer while the stamp stays
await vscode.commands.executeCommand("ranvier.graph.show");
check(serverCalls("ranvier.graph").length === 1, "the same graph is not asked for again while the stamp stays");

// A save after an edit: the status is asked until the stamp moves, then the open view fetches again
stamp = 4;
vscode.workspace.onDidSaveTextDocument.fire(fake.fsharpDocument("/src/App.fs"));
await wait(600);
check(serverCalls("ranvier.graph").length === 2, "a save that moved the stamp fetches the graph again");
check(panel.posted.filter((m) => m.tag === "graph").at(-1)?.graph?.stamp === 4, "and the view gets it");

// The view keeps its last graph in the workspace folder's .ionide/ranvier, and a new view draws it until the server answers
await wait(2200);
const savedBytes = fake.files.get("/src/.ionide/ranvier/view.json");
const saved = savedBytes && JSON.parse(new TextDecoder().decode(savedBytes));
check(saved?.graph?.stamp === 4 && saved.scope === "file" && saved.uri === "file:///src/App.fs" && saved.savedAt > 0, "the last graph is saved in .ionide/ranvier/view.json");
check(new TextDecoder().decode(fake.files.get("/src/.ionide/ranvier/.gitignore") ?? new Uint8Array()) === "*\n", "beside a .gitignore");
panel.dispose();
// The Store forgets the graph once the stamp moves: the next view asks the server, which takes its time
stamp = 5;
vscode.workspace.onDidSaveTextDocument.fire(fake.fsharpDocument("/src/App.fs"));
await wait(600);
const answer = server.commands["ranvier.graph"];
let release;
server.commands["ranvier.graph"] = (request) => new Promise((resolve) => (release = () => resolve(answer(request))));
// show ends once the server answers: started here, awaited after the answer is let go
const showing = vscode.commands.executeCommand("ranvier.graph.show");
await wait(20);
const reopened = calls.panels.at(-1);
reopened.webview.onDidReceiveMessage.fire({ tag: "ready" });
await wait(20);
const fromFile = reopened.posted.filter((m) => m.tag === "graph");
check(fromFile.length === 1 && fromFile[0].saved === saved?.savedAt && fromFile[0].graph.stamp === 4, `a new view draws the saved graph first (${fromFile.length})`);
release?.();
await showing;
await wait(20);
const live = reopened.posted.filter((m) => m.tag === "graph").at(-1);
check(live?.graph?.stamp === 5 && !live.saved, "then the server's answer, as live");
server.commands["ranvier.graph"] = answer;

// An answer from before the server built the graph (a project loading: unbuilt, no node) leaves the saved graph drawn
// and is not saved; once the stamp moves, the view asks again by itself
await wait(2200);
reopened.dispose();
stamp = 6;
vscode.workspace.onDidSaveTextDocument.fire(fake.fsharpDocument("/src/App.fs"));
await wait(600);
const unbuilt = { name: "App", path: "/src/App.fsproj", built: false, complete: false, nodes: 0, writes: 0 };
server.commands["ranvier.graph"] = (request) => ({ ...answer(request), nodes: [], reads: [], writes: [], fields: [], hazards: [], projects: [unbuilt] });
const loading = vscode.commands.executeCommand("ranvier.graph.show");
await wait(20);
const third = calls.panels.at(-1);
third.webview.onDidReceiveMessage.fire({ tag: "ready" });
await loading;
await wait(50);
const whileLoading = third.posted.filter((m) => m.tag === "graph");
check(whileLoading.length >= 1 && whileLoading.every((m) => m.saved > 0 && m.graph.nodes.length > 0), `the saved graph stays while the server builds (${whileLoading.length})`);
check(JSON.parse(new TextDecoder().decode(fake.files.get("/src/.ionide/ranvier/view.json"))).graph.nodes.length > 0, "and the unbuilt answer is not saved");
server.commands["ranvier.graph"] = answer;
stamp = 7;
await wait(2300);
const afterBuild = third.posted.filter((m) => m.tag === "graph").at(-1);
check(afterBuild?.graph?.stamp === 7 && afterBuild.graph.nodes.length > 0 && !afterBuild.saved, "once the stamp moves the view draws the built graph");

// The views below are the last one opened
panel.posted = third.posted;
panel.webview = third.webview;

// Scope switch from the view
panel.webview.onDidReceiveMessage.fire({ tag: "scope", scope: "workspace" });
await wait(10);
check(serverCalls("ranvier.graph").at(-1).args[0].scope === "workspace", "the view's scope buttons ask for that scope");

// Focus at a position selects the vertex there
await vscode.commands.executeCommand("ranvier.graph.focus", "file:///src/App.fs", 6, 6);
await wait(10);
check(panel.posted.filter((m) => m.tag === "graph").at(-1)?.select === "n:/src/App.fs:6:4:6:14", "focus selects the vertex at the position");

// The Ranvier diagnostics get actions
const actions = vscode.languages.providers.codeActions.provideCodeActions(fake.editor.document, null, { diagnostics: fake.diagnostics[0][1] }, null);
check(actions.length === 2 && actions[0].command.command === "ranvier.graph.focus" && actions[1].command.command === "ranvier.node.details", "a Ranvier diagnostic offers the graph and the details");
check(JSON.stringify(actions[0].command.arguments) === JSON.stringify(["file:///src/App.fs", 10, 4]), "at the diagnostic's position");
const none = vscode.languages.providers.codeActions.provideCodeActions(fake.editor.document, null, { diagnostics: [{ source: "F# Compiler", range: new vscode.Range(0, 0, 0, 1) }] }, null);
check(none.length === 0, "other diagnostics get none");

// The lens and the hover are off by default
const lenses = await vscode.languages.providers.codeLens.provideCodeLenses(fake.editor.document, null);
check(Array.isArray(lenses) && lenses.length === 0, "no lens by default");
const hover = await vscode.languages.providers.hover.provideHover(fake.editor.document, new vscode.Position(5, 6), null);
check(hover === null || hover === undefined, "no hover by default");
fake.config["ranvier.codeLens.showInGraph"] = true;
fake.config["ranvier.hover.details"] = true;
vscode.workspace.onDidChangeConfiguration.fire({ affectsConfiguration: (s) => s === "ranvier" });
const lensesOn = await vscode.languages.providers.codeLens.provideCodeLenses(fake.editor.document, null);
check(lensesOn.length === 3 && lensesOn[0].command.command === "ranvier.graph.focus", `with the setting a lens per node (${lensesOn.length})`);
const hoverOn = await vscode.languages.providers.hover.provideHover(fake.editor.document, new vscode.Position(5, 6), null);
check(hoverOn?.contents?.value?.includes("read by 1 memo"), "with the setting the hover has the details");

// The tree: the active file's vertices, then their edges
const provider = calls.tree.options.treeDataProvider;
const top = await provider.getChildren(undefined);
// ranvier.graph.showFields is off by default: the nodes and the write, not the field
check(top.length === 4, `the tree lists the file's vertices (${top.length})`);
const first = provider.getTreeItem(top.find((e) => e.Vertex === "n:/src/App.fs:6:4:6:14"));
check(first.label === "count" && first.contextValue === "ranvier.vertex" && first.command.command === "ranvier.reveal", "a vertex item opens its source");
const writeItem = provider.getTreeItem(top.find((e) => e.Vertex === "w:/src/App.fs:10:4:10:14"));
check(writeItem.description === "write → count · hazard", `write tree item names target without repeating line (${writeItem.description})`);
const groups = await provider.getChildren(top.find((e) => e.Vertex === "n:/src/App.fs:6:4:6:14"));
check(groups.map((g) => provider.getTreeItem(g).label).join(",") === "written by,read by", "its edges are grouped by kind");
const readers = await provider.getChildren(groups[1]);
check(readers.length === 1 && provider.getTreeItem(readers[0]).label === "doubled", "a group opens onto its vertices");

// Hints and the analysis switch
fake.quickPickAnswers.push((items) => items.find((i) => i.label === "bindings"), (items) => items.find((i) => i.label === "hold"));
await vscode.commands.executeCommand("ranvier.hints.configure");
const hintUpdate = calls.updates.find((u) => u.key === "FSharp.ranvierHints");
check(hintUpdate?.value?.bindings === "hold" && hintUpdate.target === 1, "configuring a switch writes FSharp.ranvierHints to the user settings");
await vscode.commands.executeCommand("ranvier.hints.hold", "everything");
check(serverCalls("ranvier.hold").at(-1)?.args[0] === "everything", "hold passes the keybinding's switch to the server");
await vscode.commands.executeCommand("ranvier.analysis.toggle");
check(calls.updates.some((u) => u.key === "FSharp.ranvierAnalysis" && u.value === true), "the analysis switch writes FSharp.ranvierAnalysis");

// Hazards
fake.quickPickAnswers.push((items) => items[0]);
await vscode.commands.executeCommand("ranvier.hazards.show");
check(calls.quickPicks.at(-1).items[0].label.includes("RVR002"), "the hazard picker lists the published hazards");

// A slow answer for a key the view has since left does not overwrite the later one
const fast = server.commands["ranvier.graph"];
server.commands["ranvier.graph"] = (request) =>
  request.scope === "file" ? new Promise((r) => setTimeout(() => r(fast(request)), 150)) : fast(request);
stamp = 5;
await vscode.commands.executeCommand("ranvier.graph.refresh");
panel.webview.onDidReceiveMessage.fire({ tag: "scope", scope: "file" });
await wait(5);
panel.webview.onDidReceiveMessage.fire({ tag: "scope", scope: "project" });
await wait(250);
check(panel.posted.filter((m) => m.tag === "graph").at(-1)?.graph?.scope === "project", "the slow file answer is dropped once the view is on the project");
check(panel.posted.filter((m) => m.tag === "graph").at(-1)?.fit === true, "a new key is a new view, fitted");

// A request in flight when the stamp moves is not shared with the requests after the move
server.commands["ranvier.graph"] = (request) => new Promise((r) => setTimeout(() => r(fast(request)), 150));
const before = serverCalls("ranvier.graph").length;
stamp = 6;
await vscode.commands.executeCommand("ranvier.graph.refresh");
stamp = 7;
await vscode.commands.executeCommand("ranvier.graph.refresh");
await wait(300);
check(serverCalls("ranvier.graph").length - before === 2, `the move asks again rather than reuse the old flight (${serverCalls("ranvier.graph").length - before})`);
check(panel.posted.filter((m) => m.tag === "graph").at(-1)?.graph?.stamp === 7, "and the view ends on the new stamp");
server.commands["ranvier.graph"] = fast;

// While a project's first graph is being built, the status is asked again until it is
const building = server.commands["ranvier.status"];
let built = false;
server.commands["ranvier.status"] = () => ({ ...building(), projects: [{ name: "App", path: "/src/App.fsproj", built, complete: true, nodes: built ? 3 : 0, writes: 0 }] });
await vscode.commands.executeCommand("ranvier.graph.refresh");
const asked = serverCalls("ranvier.status").length;
built = true;
stamp = 7;
await wait(2300);
check(serverCalls("ranvier.status").length > asked, "a building project is watched");
check(calls.statusBar.text.includes("3") && !calls.statusBar.text.includes("spin"), `and the status bar shows it built (${calls.statusBar.text})`);
server.commands["ranvier.status"] = building;

// With the analysis off, the view says so
analysis = false;
await vscode.commands.executeCommand("ranvier.graph.refresh");
await wait(10);
check(calls.contexts["ranvier.analysisOn"] === false, "the analysis is seen off");
check(panel.posted.filter((m) => m.tag === "error").at(-1)?.message?.includes("analysis is off"), "the view says the analysis is off");
check(calls.statusBar.text.includes("off"), "so does the status bar");

// Without the server's commands, the status bar says so
delete server.commands["ranvier.status"];
delete server.commands["ranvier.graph"];
await vscode.commands.executeCommand("ranvier.graph.refresh");
await wait(10);
check(calls.statusBar.text.includes("no server"), `a server without the commands is named (${calls.statusBar.text})`);

// The preview harness writer
await runPreviewHarnessTests({ vscode, fake, check });

// The preview lens and commands, through the extension
await runPreviewTests({ root, vscode, fake, calls, server, check, dotnet, extension, manifest });

// The preview host manager
await runPreviewHostTests({ vscode, check, dotnet });

console.log(`host: ${passes} passed, ${failures} failed`);
process.exit(failures === 0 ? 0 : 1);
