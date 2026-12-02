// Loads dist/webview.js into jsdom, with acquireVsCodeApi recording what the view posts, then drives it with the
// messages the host sends (Messages.ToView) and checks what it draws and asks for. preview.test.mjs does the same for
// the preview panel, dist/preview.js.
import { JSDOM } from "jsdom";
import { readFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import { runPreviewTests } from "./preview.test.mjs";

const root = join(dirname(fileURLToPath(import.meta.url)), "..", "..");
const bundle = readFileSync(join(root, "dist", "webview.js"), "utf8");
const graph = JSON.parse(readFileSync(join(root, "tests", "fixtures", "graph.json"), "utf8"));

let failures = 0;
let passes = 0;
const check = (ok, what) => {
  if (ok) passes++;
  else {
    failures++;
    console.error(`FAIL ${what}`);
  }
};
const tick = () => new Promise((r) => setTimeout(r, 20));

const options = { flow: "LR", iterations: 4, showWrites: true, showFields: true, renderLimit: 600, animate: false };

function start(state) {
  const dom = new JSDOM(`<!doctype html><html><body><div id="app"></div></body></html>`, { runScripts: "outside-only", pretendToBeVisual: true });
  const { window } = dom;
  const posted = [];
  let saved = state;
  window.acquireVsCodeApi = () => ({ postMessage: (m) => posted.push(JSON.parse(JSON.stringify(m))), getState: () => saved, setState: (s) => (saved = s) });
  window.Element.prototype.setPointerCapture = () => {};
  window.eval(bundle);
  const send = async (data) => {
    window.dispatchEvent(new window.MessageEvent("message", { data }));
    await tick();
  };
  const $ = (q) => window.document.querySelector(q);
  const $$ = (q) => [...window.document.querySelectorAll(q)];
  return { window, posted, send, $, $$, saved: () => saved };
}

const ids = {
  count: "n:/src/App.fs:6:4:6:14",
  doubled: "n:/src/App.fs:7:4:7:14",
  log: "n:/src/App.fs:9:4:9:14",
  write: "w:/src/App.fs:10:4:10:14",
  field: "f:/src/App.fs:3:4:3:14",
};

{
  const v = start(undefined);
  await tick();
  check(v.posted[0]?.tag === "ready", "the view says it is ready once mounted");

  await v.send({ tag: "graph", graph, options });
  const drawn = v.$$(".node").map((n) => n.getAttribute("data-id"));
  check(drawn.length === 5, `every vertex is drawn (${drawn.length})`);
  check([ids.count, ids.doubled, ids.log, ids.write, ids.field].every((id) => drawn.includes(id)), "nodes, the write and the field");
  check(v.$$(".edge").length === 4, `every edge is drawn (${v.$$(".edge").length})`);
  check(v.$$(".edge.edge-may-read").length === 1, "the may-read edge is dashed");
  check(v.$(`.node[data-id="${ids.write}"]`).classList.contains("hazard"), "the violated write is marked");
  check(v.$(".overview h2")?.textContent === "Reactive graph · file", "the overview names the scope");
  check(v.$$(".overview .link.hazard").length === 1, "the overview lists the hazard");
  check(v.$$(".chip").length === 5, `a chip per kind present (${v.$$(".chip").length})`);

  // Selecting asks for details once, and the side panel shows the vertex and its neighbours
  v.$(`.node[data-id="${ids.count}"]`).dispatchEvent(new v.window.MouseEvent("click", { bubbles: true }));
  await tick();
  check(v.$(`.node[data-id="${ids.count}"]`).classList.contains("selected"), "a click selects");
  check(v.$(`.node[data-id="${ids.log}"]`).classList.contains("far"), "a vertex not next to it fades");
  check(v.$(".selected h2")?.textContent === "signal count", "the side panel names it");
  const asked = v.posted.filter((m) => m.tag === "details");
  check(asked.length === 1 && asked[0].id === ids.count && asked[0].kind === "node", "the details are asked for once");
  check(v.$$(".selected .links li").length === 3, `its neighbours are listed (${v.$$(".selected .links li").length})`);
  check(v.$(".selected .details .line")?.textContent === "Asking the server…", "until they come");

  await v.send({ tag: "details", id: ids.count, details: { protocol: 1, kind: "node", at: graph.nodes[0].at, title: "signal count", lines: ["read by 1 memo · written in bump (:10)"], links: [], why: [] } });
  check(v.$(".selected .details .line")?.textContent === "read by 1 memo · written in bump (:10)", "the server's text shows");

  v.$(`.node[data-id="${ids.count}"]`).dispatchEvent(new v.window.MouseEvent("dblclick", { bubbles: true }));
  await tick();
  const reveal = v.posted.find((m) => m.tag === "reveal");
  check(reveal?.at?.line === 6, "a double-click asks to open it");

  // A neighbour in the side panel selects it
  v.$$(".selected .links .link").find((b) => b.textContent === "memo doubled")?.click();
  await tick();
  check(v.$(".selected h2")?.textContent === "memo doubled", "a neighbour's link selects it");

  // Filters
  const search = v.$(".search");
  search.value = "doub";
  search.dispatchEvent(new v.window.Event("input", { bubbles: true }));
  await tick();
  check(v.$$(".node").length === 1, `the search keeps what matches (${v.$$(".node").length})`);
  search.value = "";
  search.dispatchEvent(new v.window.Event("input", { bubbles: true }));
  await tick();
  v.$(".chip.kind-write").click();
  await tick();
  check(!v.$(`.node[data-id="${ids.write}"]`), "a kind chip hides that kind");
  check(v.saved()?.hidden?.includes("write"), "the hidden kinds are kept across a reload");
  v.$(".chip.kind-write").click();
  await tick();

  // The toolbar asks the host
  v.$$(".seg").find((b) => b.textContent === "Project").click();
  v.$$(".actions button").find((b) => b.textContent === "DOT").click();
  v.$$(".actions button").find((b) => b.textContent === "Refresh").click();
  await tick();
  check(v.posted.some((m) => m.tag === "scope" && m.scope === "project"), "the scope buttons ask for a scope");
  check(v.posted.some((m) => m.tag === "export" && m.format === "dot"), "the export buttons ask for an export");
  check(v.posted.some((m) => m.tag === "refresh"), "Refresh asks again");

  // Escape clears the selection
  v.$(".app").dispatchEvent(new v.window.KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
  await tick();
  check(!v.$(".selected h2"), "Escape clears the selection");

  // The host selects
  await v.send({ tag: "select", select: ids.log });
  check(v.$(`.node[data-id="${ids.log}"]`).classList.contains("selected"), "a select message selects");
  const logHeadings = v.$$(".selected h3").map((h) => h.textContent);
  check(logHeadings.includes("From") && !logHeadings.includes("To"), "a leaf effect shows From and omits empty To");
  check(v.$(".edge.edge-writes")?.getAttribute("marker-end") === "url(#arrow-write)", "write edges carry the write arrowhead");

  await v.send({ tag: "error", message: "The Ranvier analysis is off." });
  check(v.$(".error")?.textContent === "The Ranvier analysis is off.", "an error shows");
  await v.send({ tag: "graph", graph, options });
  check(!v.$(".error"), "a graph clears it");

  await v.send({ tag: "busy", busy: true });
  check(v.$(".progress").classList.contains("busy"), "busy shows progress");
}

{
  // Past the render limit the view opens on the hazard's neighbourhood, and can draw everything
  const v = start(undefined);
  await tick();
  await v.send({ tag: "graph", graph, options: { ...options, renderLimit: 3 } });
  const note = v.$$(".note span").map((s) => s.textContent).find((t) => t.includes("render limit"));
  check(!!note, "a note says the limit was passed");
  check(v.$$(".node").length < 5 && !!v.$(`.node[data-id="${ids.write}"]`), `it shows the hazard's neighbourhood (${v.$$(".node").length})`);
  v.$$(".note .link").find((b) => b.textContent === "Draw everything").click();
  await tick();
  check(v.$$(".node").length === 5, "Draw everything draws everything");
}

{
  // A truncated, incomplete answer says so
  const v = start(undefined);
  await tick();
  await v.send({ tag: "graph", graph: { ...graph, truncated: true, totalNodes: 9, complete: false }, options });
  const notes = v.$$(".note span").map((s) => s.textContent);
  check(notes.some((t) => t.includes("left out 6 of 9")), "truncation is noted");
  check(notes.some((t) => t.includes("cannot be analysed")), "an incomplete graph is noted");
}

{
  // A reload keeps the selection and the search
  const v = start({ selected: ids.doubled, search: "", hidden: ["field"] });
  await tick();
  await v.send({ tag: "graph", graph, options });
  check(v.$(`.node[data-id="${ids.doubled}"]`)?.classList.contains("selected"), "the saved selection is restored");
  check(!v.$(`.node[data-id="${ids.field}"]`), "the saved hidden kinds are restored");
}

// The fixture with every line moved down by `by` and a new stamp, as an edit above it makes it
const shift = (g, by) => {
  const range = (r) => ({ ...r, line: r.line + by, endLine: r.endLine + by });
  const id = (x) => x.replace(/:(\d+):(\d+):(\d+):(\d+)$/, (_, a, b, c, d) => `:${+a + by}:${b}:${+c + by}:${d}`);
  return {
    ...g,
    stamp: g.stamp + 1,
    nodes: g.nodes.map((n) => ({ ...n, id: id(n.id), at: range(n.at) })),
    reads: g.reads.map((r) => ({ ...r, source: id(r.source), reader: id(r.reader) })),
    writes: g.writes.map((w) => ({ ...w, id: id(w.id), at: range(w.at), targets: w.targets.map(id) })),
    fields: g.fields.map((f) => ({ ...f, id: id(f.id), at: range(f.at), nodes: f.nodes.map(id) })),
    hazards: g.hazards.map((h) => ({ ...h, write: id(h.write), at: range(h.at) })),
  };
};

{
  // A refresh after an edit above the selection: it follows its vertex, and its details are asked for again
  const v = start(undefined);
  await tick();
  await v.send({ tag: "graph", graph, options, fit: true });
  v.$(`.node[data-id="${ids.count}"]`).dispatchEvent(new v.window.MouseEvent("click", { bubbles: true }));
  await tick();
  await v.send({ tag: "graph", graph: shift(graph, 2), options, fit: false });
  const moved = "n:/src/App.fs:8:4:8:14";
  check(v.$(`.node[data-id="${moved}"]`)?.classList.contains("selected"), "the selection follows its vertex to its new line");
  check(v.$$(".node.far").length > 0 && !v.$(`.node[data-id="${moved}"]`).classList.contains("far"), "and only the others fade");
  const asked = v.posted.filter((m) => m.tag === "details");
  check(asked.length === 2 && asked[1].id === moved, `the details are asked for again for the new stamp (${asked.length})`);
  // A vertex that is gone clears the selection
  await v.send({ tag: "graph", graph: { ...graph, stamp: 9, nodes: graph.nodes.filter((n) => n.label !== "count") }, options, fit: false });
  check(!v.$(".node.selected") && !v.$(".node.far"), "a selection whose vertex is gone clears");
}

{
  // A new view draws from its defaults: past the render limit again after Draw everything
  const v = start(undefined);
  await tick();
  const limited = { ...options, renderLimit: 3 };
  await v.send({ tag: "graph", graph, options: limited, fit: true });
  v.$$(".note .link").find((b) => b.textContent === "Draw everything").click();
  await tick();
  await v.send({ tag: "graph", graph: { ...graph, scope: "project" }, options: limited, fit: true });
  check(v.$$(".note span").some((s) => s.textContent.includes("render limit")), "a new view honours the render limit again");
}

{
  // With writes not drawn, a hazard selects the node its write writes
  const v = start(undefined);
  await tick();
  await v.send({ tag: "graph", graph, options: { ...options, showWrites: false }, fit: true });
  v.$(".overview .link.hazard").click();
  await tick();
  check(v.$(`.node[data-id="${ids.count}"]`)?.classList.contains("selected"), "the hazard selects its write's target");
}

{
  // A saved graph says so until the server's answer replaces it, and stays drawn under an error
  const v = start(undefined);
  await tick();
  await v.send({ tag: "graph", graph, options, fit: true, saved: Date.UTC(2026, 10, 30, 16, 42) });
  const savedNote = () => v.$$(".note span").map((s) => s.textContent).find((t) => t.startsWith("Saved at "));
  check(!!savedNote() && savedNote().includes("waiting for the analysis"), `a saved graph is noted (${savedNote()})`);
  check(v.$$(".node").length === 5, "and drawn");
  await v.send({ tag: "error", message: "The Ranvier analysis is off." });
  check(v.$$(".node").length === 5 && !!savedNote() && v.$(".error")?.textContent === "The Ranvier analysis is off.", "an error leaves it drawn, and says why");
  await v.send({ tag: "graph", graph: { ...graph, stamp: graph.stamp + 1 }, options, fit: false });
  check(!savedNote(), "the server's answer clears the note");
}

{
  // Past the render limit with no violated hazard, the view opens on the best-connected vertex. Picking it takes time
  // linear in the graph, so drawing a neighbourhood of a large graph costs less than drawing all of it.
  const copies = (k) => {
    const out = { ...graph, nodes: [], reads: [], writes: [], fields: [], hazards: [] };
    for (let i = 0; i < k; i++) {
      const id = (x) => (x == null ? x : `${x}#${i}`);
      out.nodes.push(...graph.nodes.map((n) => ({ ...n, id: id(n.id) })));
      out.reads.push(...graph.reads.map((r) => ({ ...r, source: id(r.source), reader: id(r.reader) })));
      out.writes.push(...graph.writes.map((w) => ({ ...w, id: id(w.id), targets: w.targets.map(id), writer: id(w.writer) })));
      out.fields.push(...graph.fields.map((f) => ({ ...f, id: id(f.id), nodes: f.nodes.map(id) })));
    }
    return { ...out, totalNodes: out.nodes.length };
  };
  const big = copies(400);
  const draw = async (renderLimit) => {
    const v = start(undefined);
    await tick();
    const t = performance.now();
    v.window.dispatchEvent(new v.window.MessageEvent("message", { data: { tag: "graph", graph: big, options: { ...options, renderLimit }, fit: true } }));
    while (v.$$(".node").length === 0) await new Promise((r) => setTimeout(r, 0));
    const ms = performance.now() - t;
    const drawn = v.$$(".node").length;
    v.window.close();
    return { ms, drawn };
  };
  await draw(100000); // warm-up
  const all = await draw(100000);
  const near = await draw(600);
  check(all.drawn === 2000 && near.drawn > 0 && near.drawn < 600, `all of it, then a neighbourhood (${all.drawn}, ${near.drawn})`);
  check(near.ms < all.ms, `a neighbourhood of 2000 vertices draws faster than all of them (${near.ms.toFixed(0)} ms vs ${all.ms.toFixed(0)} ms)`);
}

{
  // Multi-write definitions render as a grouped container, compact member labels, and sibling links in the side panel
  const wA = { ...graph.writes[0], id: "w:/src/App.fs:20:4:20:14", definition: "resize", at: { file: "/src/App.fs", line: 20, column: 4, endLine: 20, endColumn: 14 } };
  const wB = { ...graph.writes[0], id: "w:/src/App.fs:21:4:21:14", definition: "resize", at: { file: "/src/App.fs", line: 21, column: 4, endLine: 21, endColumn: 14 } };
  const feedback = { ...graph.writes[0], id: "w:/src/App.fs:9:20:9:30", definition: "loop", writer: ids.log, at: { file: "/src/App.fs", line: 9, column: 20, endLine: 9, endColumn: 30 } };
  const groupedGraph = { ...graph, writes: [wA, wB, feedback], hazards: [] };
  const v = start(undefined);
  await tick();
  await v.send({ tag: "graph", graph: groupedGraph, options, fit: true });
  const grp = v.$('.group[data-group="resize"]');
  check(!!grp && grp.classList.contains("kind-write"), "grouped writes draw a write group container");
  check(v.$(`.node[data-id="${wA.id}"] text`)?.textContent?.includes(":20"), "grouped write shows compact line label");
  check(v.$(".edge.back")?.getAttribute("marker-end") === "url(#arrow-back)", "feedback edges carry the back arrowhead");
  v.$(`.node[data-id="${wA.id}"]`).dispatchEvent(new v.window.MouseEvent("click", { bubbles: true }));
  await tick();
  const headings = v.$$(".selected h3").map((h) => h.textContent);
  check(!headings.includes("From") && headings.includes("To") && headings.includes("Also in resize"), `grouped write side panel sections (${headings.join(", ")})`);
  check(v.$$(".selected .links.siblings li").length === 1, "sibling write is listed under Also in resize");
}

// The preview panel
await runPreviewTests({ root, check });

console.log(`webview: ${passes} passed, ${failures} failed`);
process.exit(failures === 0 ? 0 : 1);
