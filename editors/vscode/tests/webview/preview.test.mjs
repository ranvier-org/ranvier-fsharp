// Loads dist/preview.js into jsdom, with acquireVsCodeApi recording what the panel posts, then drives it with the
// messages the extension sends (PreviewMessages.ToPanel) and checks what it shows and posts back (FromPanel).
// jsdom has no canvas, ImageData, ResizeObserver or matchMedia: start() stubs them with recorders, and runs animation frames only
// when a test calls animate().
import { JSDOM } from "jsdom";
import { existsSync, readFileSync } from "node:fs";
import { join } from "node:path";

const tick = () => new Promise((r) => setTimeout(r, 20));
const wait = (ms) => new Promise((r) => setTimeout(r, ms));

export async function runPreviewTests({ root, check }) {
  const file = join(root, "dist", "preview.js");
  if (!existsSync(file)) {
    check(false, "dist/preview.js is built");
    return;
  }
  const bundle = readFileSync(file, "utf8");

  const start = () => {
    const dom = new JSDOM(`<!doctype html><html><body><div id="app"></div></body></html>`, { runScripts: "outside-only", pretendToBeVisual: true });
    const { window } = dom;
    const posted = [];
    let saved;
    window.acquireVsCodeApi = () => ({ postMessage: (m) => posted.push(JSON.parse(JSON.stringify(m))), getState: () => saved, setState: (s) => (saved = s) });
    // A 2D context that records each putImageData with the canvas's backing size at the time; it throws while the test
    // sets window.failDraws
    const contexts = [];
    const draws = [];
    window.HTMLCanvasElement.prototype.getContext = function (type, options) {
      if (!this.recorder) {
        const canvas = this;
        this.recorder = {
          putImageData: (image, x, y) => {
            if (window.failDraws) throw new window.DOMException("The source width is 0.", "IndexSizeError");
            draws.push({ image, x, y, canvasWidth: canvas.width, canvasHeight: canvas.height });
          },
        };
        contexts.push({ type, options });
      }
      return this.recorder;
    };
    window.ImageData = class {
      constructor(data, width, height) {
        this.data = data;
        this.width = width;
        this.height = height;
      }
    };
    const observers = [];
    window.ResizeObserver = class {
      constructor(callback) {
        this.callback = callback;
        this.targets = [];
        observers.push(this);
      }
      observe(target) {
        this.targets.push(target);
      }
      disconnect() {
        this.targets = [];
      }
    };
    // Resolution queries that record their listeners, and fire none by themselves
    const medias = [];
    window.matchMedia = (query) => {
      const media = {
        media: query,
        matches: false,
        listeners: [],
        addEventListener: (type, listener) => media.listeners.push(listener),
        removeEventListener: (type, listener) => (media.listeners = media.listeners.filter((l) => l !== listener)),
      };
      medias.push(media);
      return media;
    };
    const frames = [];
    window.requestAnimationFrame = (callback) => frames.push(callback);
    const captured = [];
    window.Element.prototype.setPointerCapture = (id) => captured.push(id);
    window.Element.prototype.releasePointerCapture = () => {};
    window.eval(bundle);
    const send = async (data) => {
      window.dispatchEvent(new window.MessageEvent("message", { data }));
      await tick();
    };
    const $ = (q) => window.document.querySelector(q);
    const $$ = (q) => [...window.document.querySelectorAll(q)];
    const fire = async (element, type) => {
      element.dispatchEvent(new window.Event(type, { bubbles: true }));
      await tick();
    };
    const click = async (element) => {
      element.dispatchEvent(new window.MouseEvent("click", { bubbles: true }));
      await tick();
    };
    // Dispatches `event` on `element` and returns it, to read defaultPrevented
    const dispatch = async (element, event) => {
      element.dispatchEvent(event);
      await tick();
      return event;
    };
    // Runs the animation frames requested so far
    const animate = async () => {
      for (const callback of frames.splice(0)) callback(0);
      await tick();
    };
    return { window, posted, send, $, $$, fire, click, dispatch, animate, contexts, draws, observers, medias, captured };
  };

  // A frame's payload: the 36-byte header (PreviewWire.Pixels), then the rectangle's rows; `offset` bytes before it in
  // its buffer, as a Uint8Array over part of a larger buffer arrives
  const pixels = (v, { seq, fullWidth, fullHeight, x = 0, y = 0, width = fullWidth, height = fullHeight, scaleMilli = 1000, kind = 1, offset = 0 }) => {
    const size = 36 + width * height * 4;
    const buffer = new v.window.ArrayBuffer(offset + size);
    const bytes = new v.window.Uint8Array(buffer, offset, size);
    const view = new v.window.DataView(buffer, offset, size);
    bytes[0] = kind;
    [seq, fullWidth, fullHeight, x, y, width, height, scaleMilli].forEach((n, i) => view.setUint32(4 + i * 4, n, true));
    for (let i = 36; i < size; i++) bytes[i] = i & 0xff;
    return bytes;
  };

  const component = { tag: "component", key: "App.Widgets.counter", label: "counter", target: "native", missing: [], limit: 50 };
  const knob = (path, kind, value, more = {}) => ({ path, label: path, kind, item: null, choices: [], value, readOnly: kind === "readonly", signal: false, ...more });
  const items = [
    knob("count", "int", "3", { signal: true }),
    knob("ratio", "float", "0.5"),
    knob("price", "decimal", "1.25"),
    knob("label", "string", '"Clicks"'),
    knob("initial", "char", '"c"'),
    knob("enabled", "bool", "true"),
    knob("mode", "choice", '"Full"', { choices: ["Compact", "Full"] }),
    knob("limit", "option", "3", { item: "int" }),
    knob("tags", "list", '["a","b"]', { item: "string" }),
    knob("engine", "readonly", "{ Speed = 1 }"),
  ];
  const knobs = { tag: "knobs", key: "App.Widgets.counter", items, stylesheets: ["App.Styles.sheet"] };
  const sets = (v) => v.posted.filter((m) => m.tag === "set");
  const viewportOf = (v) => v.$(".toolbar select.viewport")?.value;
  // The requests the panel sends in the wire's own shape, its tag in `t`
  const wire = (v, t) => v.posted.filter((m) => m.t === t);
  const hostIn = (state, surface) => ({ tag: "host", state, output: [], detail: null, surface: state === "running" ? surface : null });

  {
    const v = start();
    await tick();
    check(v.posted[0]?.tag === "ready", "the panel says it is ready once mounted");

    // The toolbar and the placeholder
    await v.send(component);
    check(v.$(".toolbar .label")?.textContent === "counter", `the toolbar names the component (${v.$(".toolbar .label")?.textContent})`);
    const toolbar = v.$(".toolbar")?.textContent ?? "";
    check(toolbar.includes("Generated") && toolbar.includes("Native (window)"), "it shows the props source and the target");
    const sizes = v.$$(".toolbar select.viewport option").map((o) => o.value).filter((x) => x !== "");
    check(JSON.stringify(sizes) === JSON.stringify(["fit", "375×812", "768×1024", "1280×800"]), `Fit and the viewport presets (${sizes.join(", ")})`);
    check(viewportOf(v) === "", `a window's size is its own until a preset is chosen (${viewportOf(v)})`);
    const viewport = v.$(".toolbar select.viewport");
    viewport.value = "768×1024";
    await v.fire(viewport, "change");
    check(v.posted.some((m) => m.tag === "resize" && m.width === 768 && m.height === 1024 && m.scale === 1), "a preset resizes the window");
    await v.click(v.$(".toolbar button.reset"));
    await v.click(v.$(".toolbar button.restart"));
    check(v.posted.some((m) => m.tag === "reset") && v.posted.some((m) => m.tag === "restart"), "reset state and restart host ask the extension");
    check((v.$(".placeholder")?.textContent ?? "").includes("Rendering in its own window"), "the placeholder says where the component renders");
    await v.click(v.$(".placeholder button.front"));
    check(v.posted.some((m) => m.tag === "front"), "Bring to front asks for the window");

    // One control per knob, by kind
    await v.send(knobs);
    const rows = v.$$(".props .knob");
    check(rows.length === items.length, `a row per knob (${rows.length})`);
    check(rows.every((r) => r.querySelectorAll(".control").length === 1), "each with one control");
    const control = (path) => v.$(`.knob[data-path="${path}"] .control`);
    const count = (path, q) => control(path)?.querySelectorAll(q).length ?? -1;
    for (const path of ["count", "ratio", "price"]) check(count(path, "input[type=number]") === 1 && count(path, "input") === 1, `${path}: a number input`);
    for (const path of ["label", "initial"]) check(count(path, "input[type=text]") === 1 && count(path, "input") === 1, `${path}: a text input`);
    check(count("enabled", "input[type=checkbox]") === 1 && count("enabled", "input") === 1, "bool: a checkbox");
    check(count("mode", "select") === 1 && count("mode", "input") === 0, "choice: a select");
    const options = [...control("mode").querySelectorAll("option")].map((o) => o.value);
    check(JSON.stringify(options) === '["Compact","Full"]' && control("mode").querySelector("select").value === "Full", `with its choices, the value selected (${options})`);
    check(count("limit", "input[type=checkbox]") === 1 && count("limit", "input[type=number]") === 1, "option: a checkbox and the item's control");
    check(count("tags", ".item") === 2 && count("tags", ".item input[type=text]") === 2 && count("tags", "button.add") === 1, "list: a row of the item's control per element, and add");
    check(count("tags", ".item button.remove") === 2, "each row with remove");
    check(control("engine")?.querySelector(".readonly")?.textContent === "{ Speed = 1 }" && count("engine", "input") === 0, "readonly: its text as sent");
    check(control("count").querySelector("input").value === "3" && control("label").querySelector("input").value === "Clicks", "the controls show the values");
    check(control("enabled").querySelector("input").checked === true, "a checkbox shows its value");
    check((v.$('.knob[data-path="count"]')?.textContent ?? "").includes("signal"), "a signal knob says so");

    // Edits post `set` with the JSON text
    const number = control("count").querySelector("input");
    number.value = "5";
    await v.fire(number, "change");
    const posted = sets(v).at(-1);
    check(posted?.tag === "set" && posted.path === "count" && posted.value === "5", `a number input posts set (${JSON.stringify(posted)})`);
    const text = control("label").querySelector("input");
    const before = sets(v).length;
    text.value = "Taps";
    await v.fire(text, "input");
    check(sets(v).length === before, "a text input does not post on each key");
    await v.fire(text, "change");
    check(sets(v).at(-1)?.path === "label" && sets(v).at(-1).value === '"Taps"', `but on change, as a JSON string (${sets(v).at(-1)?.value})`);
    const box = control("enabled").querySelector("input");
    box.checked = false;
    await v.fire(box, "change");
    check(sets(v).at(-1)?.path === "enabled" && sets(v).at(-1).value === "false", "a checkbox posts its value");
    const select = control("mode").querySelector("select");
    select.value = "Compact";
    await v.fire(select, "change");
    check(sets(v).at(-1)?.path === "mode" && sets(v).at(-1).value === '"Compact"', "a select posts the choice");
    const some = control("limit").querySelector("input[type=checkbox]");
    some.checked = false;
    await v.fire(some, "change");
    check(sets(v).at(-1)?.path === "limit" && sets(v).at(-1).value === "null", "unchecking an option posts null");
    check(count("limit", "input[type=number]") === 0, "and hides the item's control");
    some.checked = true;
    await v.fire(some, "change");
    check(sets(v).at(-1)?.value === "3", "checking it again posts the value it had");
    await v.click(control("tags").querySelector("button.add"));
    check(sets(v).at(-1)?.path === "tags" && sets(v).at(-1).value === '["a","b",""]', `add posts the list with a new element (${sets(v).at(-1)?.value})`);
    await v.click(control("tags").querySelectorAll("button.remove")[0]);
    check(sets(v).at(-1)?.value === '["b",""]', `remove posts the list without it (${sets(v).at(-1)?.value})`);
    const element = control("tags").querySelector(".item input");
    element.value = "z";
    await v.fire(element, "change");
    check(sets(v).at(-1)?.value === '["z",""]', `an element's edit posts the whole list (${sets(v).at(-1)?.value})`);
    const bad = control("count").querySelector("input");
    const beforeBad = sets(v).length;
    bad.value = "";
    await v.fire(bad, "change");
    check(sets(v).length === beforeBad && bad.value === "5", "an empty number posts nothing and shows the value again");

    // The window changed a signal
    await v.send({ tag: "knob", path: "count", value: "9" });
    check(control("count").querySelector("input").value === "9", "a knob message shows the new value");

    // Stylesheets: the ones used, and the ones the generator could not resolve
    await v.send({ tag: "unresolved", unresolved: [{ name: "App.Styles.missing", reason: "no such value" }] });
    const sheets = v.$(".sheets")?.textContent ?? "";
    check(sheets.includes("App.Styles.sheet"), `the stylesheets used are listed (${sheets})`);
    check(v.$$(".unresolved li").some((li) => li.textContent.includes("App.Styles.missing") && li.textContent.includes("no such value")), "an unresolved stylesheet shows with its reason");
  }

  {
    // The log: identical calls in a row fold, it keeps the limit, it pauses and clears
    const v = start();
    await tick();
    await v.send(component);
    for (let i = 0; i < 3; i++) await v.send({ tag: "log", path: "onIncrement", args: ["()"], at: Date.UTC(2026, 11, 2, 12, 1, 3, 120 + i) });
    let rows = v.$$(".log .log-row");
    check(rows.length === 1 && rows[0].querySelector(".count")?.textContent === "×3", `three identical calls are one row with ×3 (${rows.length}, ${rows[0]?.querySelector(".count")?.textContent})`);
    check((rows[0]?.querySelector(".call")?.textContent ?? "") === "onIncrement ()", `the row shows the call (${rows[0]?.querySelector(".call")?.textContent})`);
    check(/\d\d:\d\d:\d\d\.122/.test(rows[0]?.querySelector(".time")?.textContent ?? ""), `and the time of the last (${rows[0]?.querySelector(".time")?.textContent})`);
    await v.send({ tag: "log", path: "onPick", args: ["3", '"x"'], at: 1 });
    await v.send({ tag: "log", path: "onIncrement", args: ["()"], at: 2 });
    rows = v.$$(".log .log-row");
    check(rows.length === 3 && !rows[1].querySelector(".count")?.textContent, `another call is a row of its own, and the same call after it another (${rows.length})`);
    for (let i = 0; i < 60; i++) await v.send({ tag: "log", path: "onTick", args: [String(i)], at: i });
    rows = v.$$(".log .log-row");
    check(rows.length === 50 && rows[0].querySelector(".call").textContent === "onTick 10", `the log keeps logLimit rows (${rows.length}, ${rows[0]?.querySelector(".call")?.textContent})`);
    await v.click(v.$(".log button.pause"));
    check(v.posted.at(-1)?.tag === "pause", "pause tells the extension");
    await v.send({ tag: "log", path: "onPaused", args: [], at: 3 });
    check(!v.$$(".log .call").some((c) => c.textContent === "onPaused"), "a paused log takes nothing");
    await v.click(v.$(".log button.pause"));
    check(v.posted.at(-1)?.tag === "resume", "resume tells it too");
    await v.send({ tag: "log", path: "onResumed", args: [], at: 4 });
    check(v.$$(".log .call").at(-1)?.textContent === "onResumed", "and takes calls again once resumed");
    await v.click(v.$(".log button.clear"));
    check(v.$$(".log .log-row").length === 0 && v.posted.some((m) => m.tag === "clearLog"), "clear empties it and tells the extension");

    // A new component starts from nothing
    await v.send({ tag: "log", path: "onIncrement", args: ["()"], at: 5 });
    await v.send(knobs);
    await v.send({ ...component, key: "App.Other.panel", label: "panel" });
    check(v.$$(".log .log-row").length === 0 && v.$$(".props .knob").length === 0, "a new component clears the log and the knobs");
    await v.send(knobs);
    check(v.$$(".props .knob").length === 0, "and the knobs of another key are not shown");
  }

  {
    // A reload: the extension's kept log comes in one message, rows with their counts, and whether it is paused
    const v = start();
    await tick();
    await v.send(component);
    await v.send({ tag: "logs", entries: [{ path: "onStart", args: [], at: 1, count: 1 }, { path: "onTick", args: ["()"], at: 2, count: 2000 }], paused: true });
    const rows = () => v.$$(".log .log-row");
    check(rows().length === 2 && rows()[0]?.querySelector(".call")?.textContent === "onStart" && rows()[1]?.querySelector(".count")?.textContent === "×2000", `the kept rows show with their counts (${rows().length})`);
    check((v.$(".log button.pause")?.textContent ?? "").includes("Resume"), "the drawer is still paused");
    await v.send({ tag: "log", path: "onTick", args: ["()"], at: 3 });
    check(rows()[1]?.querySelector(".count")?.textContent === "×2000", "and takes no call");
    await v.click(v.$(".log button.pause"));
    await v.send({ tag: "log", path: "onTick", args: ["()"], at: 4 });
    check(rows().length === 2 && rows()[1]?.querySelector(".count")?.textContent === "×2001", "a call after resume folds into the kept row");
  }

  {
    // An option whose item kind has no zero cannot be turned on; an option of a list starts empty
    const v = start();
    await tick();
    await v.send(component);
    const options = [knob("nested", "option", "null", { item: "option" }), knob("bare", "option", "null"), knob("shown", "option", "null", { item: "readonly" }), knob("rows", "option", "null", { item: "list" })];
    await v.send({ tag: "knobs", key: component.key, items: options, stylesheets: [] });
    const toggle = (path) => v.$(`.knob[data-path="${path}"] input.some`);
    check(toggle("nested")?.disabled === true && toggle("bare")?.disabled === true && toggle("shown")?.disabled === true, "an option of an option, of nothing or of a readonly value cannot be turned on");
    check(toggle("rows")?.disabled === false, "an option of a list can");
    if (toggle("rows")) toggle("rows").checked = true;
    if (toggle("rows")) await v.fire(toggle("rows"), "change");
    check(sets(v).at(-1)?.path === "rows" && sets(v).at(-1).value === "[]", `and starts as an empty list (${sets(v).at(-1)?.value})`);
  }

  {
    // The status line
    const v = start();
    await tick();
    await v.send(component);
    await v.send({ tag: "host", state: "building", output: ["Restore complete"], detail: null });
    check((v.$(".status")?.textContent ?? "").includes("Building"), `the host's build shows (${v.$(".status")?.textContent})`);
    await v.send({ tag: "host", state: "running", output: [], detail: null });
    await v.send({ tag: "status", state: "applied", ms: 96.4, diagnostics: [], detail: "patch: Counter.fs" });
    const applied = v.$(".status")?.textContent ?? "";
    check(applied.includes("96 ms") && applied.includes("Counter.fs"), `applied shows its time and what it reloaded (${applied})`);
    await v.send({ tag: "status", state: "waiting", ms: 3, diagnostics: [], detail: "waiting for the project to reload; stylesheet App.Styles.sheet: boom" });
    check((v.$(".status .status-text")?.textContent ?? "").startsWith("Waiting"), `waiting is told by its state (${v.$(".status .status-text")?.textContent})`);

    const entry = "C:\\a\\Counter.fs(3,4): error FS0001: This expression was expected to have type 'int'";
    await v.send({ tag: "status", state: "failed", ms: 5, diagnostics: [entry, "FSI did not evaluate Counter.fs"], detail: "" });
    const links = v.$$(".status .diagnostics button.link");
    check(links.length === 1 && links[0].textContent.includes("FS0001"), `a positioned diagnostic is a link (${links.length})`);
    check(v.$$(".status .diagnostics li").length === 2 && (v.$(".status .diagnostics")?.textContent ?? "").includes("FSI did not evaluate"), "a prose one is text");
    await v.click(links[0]);
    const reveal = v.posted.filter((m) => m.tag === "reveal").at(-1);
    check(reveal?.file === "C:\\a\\Counter.fs" && reveal.line === 3 && reveal.column === 4, `clicking it posts reveal at the diagnostic (${JSON.stringify(reveal)})`);

    await v.send({ tag: "fault", message: "System.Exception: boom\n   at Counter.setup", path: null });
    check((v.$(".fault")?.textContent ?? "").includes("System.Exception: boom"), "a fault shows its message");
    await v.send({ tag: "status", state: "applied", ms: 40, diagnostics: [], detail: "remount: state reset: Counter.fs starts with a namespace" });
    check(!v.$(".fault") && (v.$(".status")?.textContent ?? "").includes("state reset"), "an applied status clears it, and says the state was reset");
    await v.send({ tag: "fault", message: "the generated props file does not compile; this is a bug in Ranvier for F#: C:\\p\\props\\App.fs", path: "C:\\p\\props\\App.fs" });
    await v.click(v.$(".fault button.link"));
    check(v.posted.filter((m) => m.tag === "reveal").at(-1)?.file === "C:\\p\\props\\App.fs", "a generator bug links to the props file");

    await v.send({ tag: "host", state: "failed", output: ["error MSB3027: Could not copy", "Build FAILED."], detail: "the harness build failed" });
    const host = v.$(".status")?.textContent ?? "";
    check(host.includes("the harness build failed") && host.includes("Build FAILED."), `a failed host shows why and its output (${host})`);
    const restart = v.$(".status button.restart-host");
    check(!!restart, "and a restart button");
    const restarts = v.posted.filter((m) => m.tag === "restart").length;
    if (restart) await v.click(restart);
    check(v.posted.filter((m) => m.tag === "restart").length === restarts + 1, "which asks for a restart");
    await v.send({ tag: "host", state: "stopped", output: [], detail: "the host exited with 1" });
    check((v.$(".status")?.textContent ?? "").includes("stopped") && !!v.$(".status button.restart-host"), "a stopped host says so and offers a restart");
  }

  {
    // The status line reads the released host (Hmr 0.2.0) and the fixed one alike (review Important 5b-5d, Minor 11)
    const v = start();
    await tick();
    await v.send(component);
    await v.send({ tag: "host", state: "running", output: [], detail: null });
    const text = () => v.$(".status .status-text")?.textContent ?? "";
    const detail = () => v.$(".status .status-detail")?.textContent ?? "";
    const note = () => v.$(".status .status-note")?.textContent ?? "";
    const rows = () => v.$$(".status .diagnostics li").map((li) => li.textContent);
    const status = (state, ms, detailText, diagnostics = []) => v.send({ tag: "status", state, ms, diagnostics, detail: detailText });

    // 5c: the open's headline, after a prefix or not, with what follows the key in the detail
    await status("applied", 80.2, "open: opened App.Widgets.counter in 11.1 ms");
    check(text() === "Opened App.Widgets.counter in 11.1 ms" && detail() === "", `0.2.0's open (${text()} | ${detail()})`);
    await status("applied", 81.2, "open: eval 1 props files; opened App.Widgets.counter in 12.0 ms");
    check(text() === "Opened App.Widgets.counter in 12.0 ms" && detail() === "eval 1 props files", `an open after a prefix (${text()} | ${detail()})`);
    await status("applied", 82.2, "open: opened App.Widgets.counter, mounted in 9.5 ms; eval 1 props files");
    check(text() === "Opened App.Widgets.counter, mounted in 9.5 ms" && detail() === "eval 1 props files", `the fixed host's open, a note after the key (${text()} | ${detail()})`);

    // A note repeats the last status's state, ms and diagnostics with more detail: the headline stays, and the note is a
    // line of its own; the status again without the note clears it
    await status("applied", 82.2, "open: opened App.Widgets.counter, mounted in 9.5 ms; eval 1 props files; set count: stored; the preview takes it once its props file loads");
    check(
      text() === "Opened App.Widgets.counter, mounted in 9.5 ms" && detail() === "eval 1 props files" && note() === "set count: stored; the preview takes it once its props file loads",
      `a note keeps the headline (${text()} | ${detail()} | ${note()})`
    );
    await status("applied", 82.2, "open: opened App.Widgets.counter, mounted in 9.5 ms; eval 1 props files");
    check(text().startsWith("Opened") && note() === "", `the status again without its note clears the note (${note()})`);
    await status("applied", 96.4, "patch: Counter.fs");
    check(text() === "Patched in 96 ms" && note() === "", "a new status is the headline");

    // 5b: an error shows once. 0.2.0's detail repeats the diagnostics' text, joined with " | "
    const first = "C:\\a\\Counter.fs(32,22): The type 'int' does not match the type 'string'";
    const second = "C:\\a\\Counter.fs(32,20): The type 'int' does not match the type 'string'";
    const repeated = "Counter.fs(32,22): The type 'int' does not match the type 'string' | Counter.fs(32,20): The type 'int' does not match the type 'string'";
    await status("failed", 81.6, repeated, [first, second]);
    check(text() === "Failed" && detail() === "" && rows().length === 2 && rows().every((r) => r.startsWith("Counter.fs(32,2")), `0.2.0's failure shows its errors once (${detail()} | ${rows().join(" / ")})`);
    // its style note, on the same failure, is a note
    await status("failed", 81.6, `${repeated}; ranvier-css-compile exited with 1`, [first, second]);
    check(detail() === "" && note() === "ranvier-css-compile exited with 1" && rows().length === 2, `its css note shows once, as a note (${detail()} | ${note()})`);
    // a detail that holds more than the diagnostics keeps the rest
    await status("failed", 82.6, `the preview of App.Widgets.counter did not load: ${first.replace("C:\\a\\", "")}`, [first]);
    check(detail() === "the preview of App.Widgets.counter did not load:" && rows().length === 1, `the rest of a detail stays (${detail()})`);
    // the fixed host's one-line detail names the errors by position: unchanged
    await status("failed", 83.6, "Counter.fs(32,22) | Counter.fs(32,20)", [first, second]);
    check(detail() === "Counter.fs(32,22) | Counter.fs(32,20)" && rows().length === 2, `the fixed host's detail passes through (${detail()})`);

    // 5d: a waiting status shows the errors it carries (the fixed host sends a props file's errors with it)
    const props = "C:\\h\\props\\App.Widgets.counter.fs(7,12): The record label 'Title' is not defined.";
    await status("waiting", 4, "waiting for the project to reload", [props]);
    check(text() === "Waiting" && detail() === "waiting for the project to reload" && rows().length === 1 && rows()[0].includes("App.Widgets.counter.fs(7,12)"), `waiting shows its diagnostics (${rows().join(" / ")})`);
    check(v.$$(".status .diagnostics button.link").length === 1, "as links");

    // Minor 11: a note that repeats an applied status does not clear a fault; a new applied status does
    await status("applied", 120.5, "patch: Counter.fs");
    await v.send({ tag: "fault", message: "System.Exception: boom\n   at Counter.setup", path: null });
    await status("applied", 120.5, "patch: Counter.fs; set count: the knob refused \"x\"");
    check(!!v.$(".fault") && note() === "set count: the knob refused \"x\"", `a note keeps the fault (${note()})`);
    await status("applied", 130.5, "patch: Counter.fs");
    check(!v.$(".fault"), "a new applied status clears it");
  }

  {
    // Frames: drawn on the canvas at their rectangle, answered with `drawn`; a repaint for a canvas with no frame
    const v = start();
    await tick();
    await v.send({ ...component, target: "panel" });
    const canvas = v.$(".screen canvas");
    check(!v.$(".placeholder") && !!canvas && !!v.$(".screen textarea"), "a panel target shows a canvas, and no window placeholder");
    await v.send(hostIn("building"));
    check(canvas?.style.display === "none" && (v.$(".status")?.textContent ?? "").includes("Building"), "until a frame comes, the canvas is hidden and the host's state shows");
    check(wire(v, "repaint").length === 0, "a building host is not asked to repaint");
    await v.send(hostIn("running", "panel"));
    check(wire(v, "repaint").length === 1, "a running panel host is asked for a full frame while the canvas holds none");
    await v.send(hostIn("running", "panel"));
    check(wire(v, "repaint").length === 1, "once");

    const first = pixels(v, { seq: 1, fullWidth: 4, fullHeight: 2, scaleMilli: 2000, offset: 8 });
    await v.send({ t: "pixels", data: first });
    check(v.contexts.length === 1 && v.contexts[0].type === "2d" && v.contexts[0].options?.alpha === false, `the canvas draws through an opaque 2D context (${JSON.stringify(v.contexts)})`);
    const drawn = v.draws[0];
    check(drawn?.x === 0 && drawn.y === 0 && drawn.image.width === 4 && drawn.image.height === 2, `a frame is put at its rectangle (${drawn?.x}, ${drawn?.y}, ${drawn?.image.width}×${drawn?.image.height})`);
    check(drawn?.image.data.buffer === first.buffer && drawn.image.data.byteOffset === 8 + 36 && drawn.image.data.length === 32, "straight from the payload's bytes, after its header");
    check(canvas?.width === 4 && canvas?.height === 2, `the canvas's backing size is the full image (${canvas?.width}×${canvas?.height})`);
    check(canvas?.style.width === "2px" && canvas?.style.height === "1px" && canvas?.style.display !== "none", `its CSS size is that over the scale (${canvas?.style.width}×${canvas?.style.height})`);
    check(wire(v, "drawn").length === 1 && wire(v, "drawn")[0].seq === 1 && Object.keys(wire(v, "drawn")[0]).length === 2, `and the frame is answered with drawn (${JSON.stringify(wire(v, "drawn"))})`);

    await v.send({ t: "pixels", data: pixels(v, { seq: 2, fullWidth: 4, fullHeight: 2, x: 1, y: 1, width: 2, height: 1, scaleMilli: 2000 }) });
    const dirty = v.draws[1];
    check(dirty?.x === 1 && dirty.y === 1 && dirty.image.width === 2 && dirty.image.height === 1 && dirty.canvasWidth === 4, `a dirty rectangle is put where it is (${dirty?.x}, ${dirty?.y})`);
    check(wire(v, "drawn").at(-1)?.seq === 2, "and answered");

    await v.send({ t: "pixels", data: pixels(v, { seq: 3, fullWidth: 6, fullHeight: 4, scaleMilli: 1000 }) });
    const resized = v.draws[2];
    check(resized?.canvasWidth === 6 && resized.canvasHeight === 4, `a full frame of a new size resizes the canvas before it draws (${resized?.canvasWidth}×${resized?.canvasHeight})`);
    check(canvas?.style.width === "6px" && canvas?.style.height === "4px", `and its CSS size follows (${canvas?.style.width}×${canvas?.style.height})`);

    const draws = v.draws.length;
    const answers = wire(v, "drawn").length;
    await v.send({ t: "pixels", data: pixels(v, { seq: 4, fullWidth: 6, fullHeight: 4, x: 5, width: 2, height: 1 }) });
    await v.send({ t: "pixels", data: pixels(v, { seq: 5, fullWidth: 6, fullHeight: 4, kind: 2 }) });
    await v.send({ t: "pixels", data: first.subarray(0, 20) });
    check(v.draws.length === draws && wire(v, "drawn").length === answers, "a payload the header rejects draws nothing and is not answered");

    v.window.failDraws = true;
    await v.send({ t: "pixels", data: pixels(v, { seq: 6, fullWidth: 6, fullHeight: 4 }) });
    v.window.failDraws = false;
    check(v.draws.length === draws && wire(v, "drawn").at(-1)?.seq === 6, `a frame the canvas fails to draw is answered all the same (${wire(v, "drawn").at(-1)?.seq})`);
    check(canvas?.style.display !== "none", "and the canvas keeps the frame it holds");

    await v.send(hostIn("running", "panel"));
    check(wire(v, "repaint").length === 1, "a canvas that holds a frame asks for none");
    await v.send(hostIn("building"));
    check(canvas?.style.display === "none", "a host that builds again leaves the canvas with no frame of its run");
    await v.send(hostIn("running", "panel"));
    check(wire(v, "repaint").length === 2, "so the new run is asked for one");
  }

  {
    // A dirty frame of another size than the canvas: the canvas resizes, which clears it, and stays hidden until a whole
    // frame of that size comes
    const v = start();
    await tick();
    await v.send({ ...component, target: "panel" });
    await v.send(hostIn("running", "panel"));
    const canvas = v.$(".screen canvas");
    await v.send({ t: "pixels", data: pixels(v, { seq: 1, fullWidth: 4, fullHeight: 2 }) });
    check(canvas?.style.display !== "none" && canvas?.width === 4, "a whole frame shows the canvas");
    await v.send({ t: "pixels", data: pixels(v, { seq: 2, fullWidth: 8, fullHeight: 6, x: 1, y: 1, width: 2, height: 1 }) });
    check(canvas?.width === 8 && canvas?.height === 6 && canvas?.style.display === "none", `a dirty frame of another full size resizes the canvas and hides it (${canvas?.width}×${canvas?.height}, ${canvas?.style.display})`);
    check(wire(v, "drawn").at(-1)?.seq === 2, "and is answered");
    await v.send({ t: "pixels", data: pixels(v, { seq: 3, fullWidth: 8, fullHeight: 6, x: 3, y: 2, width: 2, height: 2 }) });
    check(canvas?.style.display === "none", "a second dirty frame of that size leaves it hidden");
    await v.send({ t: "pixels", data: pixels(v, { seq: 4, fullWidth: 8, fullHeight: 6 }) });
    check(canvas?.style.display !== "none" && canvas?.style.width === "8px" && canvas?.style.height === "6px", `a whole frame of that size shows it (${canvas?.style.display}, ${canvas?.style.width}×${canvas?.style.height})`);
  }

  {
    // A preset survives a target switch: each new host run is sent its size, a window's too; Fit is not sent to a window
    const v = start();
    await tick();
    v.window.devicePixelRatio = 2;
    await v.send({ ...component, target: "panel" });
    await v.send(hostIn("running", "panel"));
    const viewport = v.$(".toolbar select.viewport");
    viewport.value = "375×812";
    await v.fire(viewport, "change");
    const resizes = () => v.posted.filter((m) => m.tag === "resize");
    check(resizes().length === 1, `a preset posts its size (${resizes().length})`);
    await v.send(hostIn("running", "panel"));
    check(resizes().length === 1, "once a run");
    for (const surface of ["window", "panel", "window"]) {
      const before = resizes().length;
      await v.send(hostIn("building"));
      await v.send(hostIn("running", surface));
      const r = resizes().at(-1);
      check(resizes().length === before + 1 && r.width === 375 && r.height === 812 && r.scale === 2, `a new ${surface} host run is sent the preset (${JSON.stringify(resizes().slice(before))})`);
    }

    const w = start();
    await tick();
    await w.send({ ...component, target: "native" });
    await w.send(hostIn("running", "window"));
    await wait(150);
    check(w.posted.filter((m) => m.tag === "resize").length === 0, "a window host with no preset is sent no size");
  }

  input: {
    // Input: the canvas's pointer and wheel, the textarea's keys, composition, paste and focus; the host's cursor
    const v = start();
    await tick();
    await v.send({ ...component, target: "panel" });
    await v.send(hostIn("running", "panel"));
    await v.send({ t: "pixels", data: pixels(v, { seq: 1, fullWidth: 400, fullHeight: 300, scaleMilli: 2000 }) });
    const canvas = v.$(".screen canvas");
    const keys = v.$(".screen textarea");
    if (!canvas || !keys) {
      check(false, "the panel has a canvas and a textarea to take input");
      break input;
    }
    canvas.getBoundingClientRect = () => ({ left: 10, top: 5, right: 210, bottom: 155, width: 200, height: 150, x: 10, y: 5 });
    const mice = () => wire(v, "mouse");
    const pointer = (type, init) => v.dispatch(canvas, new v.window.PointerEvent(type, { bubbles: true, cancelable: true, pointerId: 7, ...init }));

    await pointer("pointerdown", { clientX: 30, clientY: 25, button: 0, buttons: 1, detail: 1, shiftKey: true });
    let m = mice().at(-1);
    check(m?.action === "down" && m.x === 20 && m.y === 20 && m.button === 0 && m.clicks === 1 && m.modifiers === 1, `a pointer down is a mouse down at its CSS offset in the canvas (${JSON.stringify(m)})`);
    check(v.captured.includes(7), "it captures the pointer");
    check(v.window.document.activeElement === keys && wire(v, "focus").at(-1)?.focused === true, "and focuses the textarea, which posts focus");

    const downs = mice().length;
    await pointer("pointermove", { clientX: 40, clientY: 25, button: -1, buttons: 1 });
    await pointer("pointermove", { clientX: 50, clientY: 30, button: -1, buttons: 1, ctrlKey: true });
    check(mice().length === downs, "a move waits for the animation frame");
    await pointer("pointerleave", { clientX: 300, clientY: 300, button: -1, buttons: 1 });
    check(mice().length === downs, "and a captured pointer does not leave");
    await v.animate();
    const moves = mice().slice(downs);
    check(
      moves.length === 1 && moves[0].action === "move" && moves[0].x === 40 && moves[0].y === 25 && moves[0].button === 0 && moves[0].clicks === 0 && moves[0].modifiers === 2,
      `the moves of a frame are one, the last, with the button held (${JSON.stringify(moves)})`
    );
    await pointer("pointerup", { clientX: 50, clientY: 30, button: 0, buttons: 0, detail: 1 });
    m = mice().at(-1);
    check(m?.action === "up" && m.x === 40 && m.y === 25 && m.button === 0 && m.clicks === 1, `a pointer up is a mouse up (${JSON.stringify(m)})`);
    await pointer("pointermove", { clientX: 60, clientY: 30, button: -1, buttons: 0 });
    await v.animate();
    check(mice().at(-1)?.action === "move" && mice().at(-1).button === -1, "a move with no button held has button -1");
    await pointer("pointerleave", { clientX: 300, clientY: 30, button: -1, buttons: 0 });
    check(mice().at(-1)?.action === "leave", "a pointer that leaves the canvas is a mouse leave");

    await pointer("pointerdown", { clientX: 30, clientY: 25, button: 2, buttons: 2, detail: 0 });
    await pointer("pointerup", { clientX: 30, clientY: 25, button: 2, buttons: 0, detail: 0 });
    await pointer("pointerdown", { clientX: 31, clientY: 25, button: 2, buttons: 2, detail: 0 });
    m = mice().at(-1);
    check(m?.action === "down" && m.button === 2 && m.clicks === 2, `a second press soon after the first is a double click, also when detail is 0 (${JSON.stringify(m)})`);
    await pointer("pointerup", { clientX: 31, clientY: 25, button: 2, buttons: 0, detail: 0 });

    // A drag released outside the canvas: the pointer left while captured, so the up is followed by the leave
    let at = mice().length;
    await pointer("pointerdown", { clientX: 30, clientY: 25, button: 0, buttons: 1, detail: 1 });
    await pointer("pointerup", { clientX: 300, clientY: 25, button: 0, buttons: 0, detail: 1 });
    check(mice().slice(at).map((x) => x.action).join() === "down,up,leave", `a captured pointer released outside the canvas ends with a mouse leave (${mice().slice(at).map((x) => x.action).join()})`);
    at = mice().length;
    await pointer("pointerdown", { clientX: 30, clientY: 25, button: 0, buttons: 1, detail: 1 });
    await pointer("pointerup", { clientX: 40, clientY: 25, button: 0, buttons: 0, detail: 1 });
    check(mice().slice(at).map((x) => x.action).join() === "down,up", `and one released inside it sends no leave (${mice().slice(at).map((x) => x.action).join()})`);

    const lines = await v.dispatch(canvas, new v.window.WheelEvent("wheel", { bubbles: true, cancelable: true, clientX: 20, clientY: 15, deltaX: 1, deltaY: 3, deltaMode: 1, altKey: true }));
    let w = wire(v, "wheel").at(-1);
    check(w?.x === 10 && w.y === 10 && w.dx === 16 && w.dy === 48 && w.modifiers === 4 && lines.defaultPrevented, `a wheel in lines scrolls 16 px a line (${JSON.stringify(w)})`);
    await v.dispatch(canvas, new v.window.WheelEvent("wheel", { bubbles: true, cancelable: true, clientX: 20, clientY: 15, deltaY: 1, deltaMode: 2 }));
    w = wire(v, "wheel").at(-1);
    check(w?.dy === 150, `and in pages, the canvas's CSS height a page (${w?.dy})`);
    await v.dispatch(canvas, new v.window.WheelEvent("wheel", { bubbles: true, cancelable: true, clientX: 20, clientY: 15, deltaY: 7.5, deltaMode: 0 }));
    check(wire(v, "wheel").at(-1)?.dy === 7.5, "and in pixels as it is");

    const key = (type, init) => v.dispatch(keys, new v.window.KeyboardEvent(type, { bubbles: true, cancelable: true, ...init }));
    const keysFrom = (n) => wire(v, "key").slice(n);
    let n = wire(v, "key").length;
    const a = await key("keydown", { key: "a", code: "KeyA" });
    await key("keyup", { key: "a", code: "KeyA" });
    let k = keysFrom(n);
    check(k.map((x) => x.action).join() === "down,char,up" && k.every((x) => x.key === "a" && x.code === "KeyA") && k[1].text === "a", `a printed key is down, char and up (${JSON.stringify(k)})`);
    check(a.defaultPrevented, "with its default prevented, so the textarea stays empty");

    n = wire(v, "key").length;
    await key("keydown", { key: "c", code: "KeyC", ctrlKey: true });
    await key("keyup", { key: "c", code: "KeyC", ctrlKey: true });
    k = keysFrom(n);
    check(k.map((x) => x.action).join() === "down,up" && k[0].modifiers === 2, `Control+C is down and up, with no char (${JSON.stringify(k)})`);

    n = wire(v, "key").length;
    await key("keydown", { key: "@", code: "KeyQ", ctrlKey: true, altKey: true });
    k = keysFrom(n);
    check(k.map((x) => x.action).join() === "down,char" && k[1].text === "@" && k[1].modifiers === 6, `AltGr (Control+Alt) prints (${JSON.stringify(k)})`);

    n = wire(v, "key").length;
    await key("keydown", { key: "a", code: "KeyA", metaKey: true });
    check(keysFrom(n).map((x) => x.action).join() === "down", "Meta+A does not print");

    n = wire(v, "key").length;
    const tab = await key("keydown", { key: "Tab", code: "Tab", shiftKey: true });
    k = keysFrom(n);
    check(k.map((x) => x.action).join() === "down" && k[0].modifiers === 1 && tab.defaultPrevented, `Shift+Tab is forwarded and prevented, so focus stays (${JSON.stringify(k)})`);

    n = wire(v, "key").length;
    await key("keydown", { key: "b", code: "KeyB", repeat: true });
    check(keysFrom(n)[0]?.repeat === true, "a held key repeats");

    n = wire(v, "key").length;
    const composing = await key("keydown", { key: "Process", code: "KeyN", isComposing: true, keyCode: 229 });
    const legacy = await key("keydown", { key: "Process", code: "KeyI", keyCode: 229 });
    await v.dispatch(keys, new v.window.CompositionEvent("compositionupdate", { bubbles: true, data: "ni" }));
    keys.value = "ni";
    await v.dispatch(keys, new v.window.CompositionEvent("compositionend", { bubbles: true, data: "你" }));
    check(wire(v, "key").length === n && !composing.defaultPrevented && !legacy.defaultPrevented, "keys of a composition are not forwarded or prevented");
    const composed = wire(v, "compose");
    check(
      composed.length === 2 && composed[0].action === "update" && composed[0].text === "ni" && composed[0].start === 2 && composed[0].end === 2 && composed[1].action === "commit" && composed[1].text === "你",
      `a composition's update and commit (${JSON.stringify(composed)})`
    );
    check(keys.value === "", "and the textarea is cleared after a commit");
    await v.dispatch(keys, new v.window.CompositionEvent("compositionupdate", { bubbles: true, data: "ni" }));
    await v.dispatch(keys, new v.window.CompositionEvent("compositionend", { bubbles: true, data: "" }));
    const cancelled = wire(v, "compose").at(-1);
    check(wire(v, "compose").length === 4 && cancelled?.action === "cancel" && cancelled.text === "", `a composition that ends with no text is a cancel (${JSON.stringify(cancelled)})`);

    n = wire(v, "key").length;
    const shortcut = await key("keydown", { key: "v", code: "KeyV", ctrlKey: true });
    const paste = new v.window.Event("paste", { bubbles: true, cancelable: true });
    paste.clipboardData = { getData: (type) => (type === "text/plain" ? "pasted text" : "") };
    keys.value = "x";
    await v.dispatch(keys, paste);
    await key("keyup", { key: "v", code: "KeyV", ctrlKey: true });
    check(wire(v, "paste").at(-1)?.text === "pasted text" && paste.defaultPrevented && keys.value === "", `a paste posts its plain text (${JSON.stringify(wire(v, "paste"))})`);
    check(wire(v, "key").length === n && !shortcut.defaultPrevented, `and Control+V is not forwarded: the host sends the paste shortcut itself (${JSON.stringify(keysFrom(n))})`);

    n = wire(v, "key").length;
    const insert = await key("keydown", { key: "Insert", code: "Insert", shiftKey: true });
    const insertPaste = new v.window.Event("paste", { bubbles: true, cancelable: true });
    insertPaste.clipboardData = { getData: (type) => (type === "text/plain" ? "inserted" : "") };
    await v.dispatch(keys, insertPaste);
    await key("keyup", { key: "Insert", code: "Insert", shiftKey: true });
    check(wire(v, "key").length === n && !insert.defaultPrevented && wire(v, "paste").at(-1)?.text === "inserted", `Shift+Insert pastes, and its keys are not forwarded (${JSON.stringify(keysFrom(n))})`);
    n = wire(v, "key").length;
    const copy = await key("keydown", { key: "Insert", code: "Insert", ctrlKey: true });
    await key("keyup", { key: "Insert", code: "Insert", ctrlKey: true });
    k = keysFrom(n);
    check(k.map((x) => x.action).join() === "down,up" && k[0].modifiers === 2 && copy.defaultPrevented, `Control+Insert, a copy, is forwarded (${JSON.stringify(k)})`);

    // A dead key composes in the textarea: the key after it carries the character, once
    n = wire(v, "key").length;
    const dead = await key("keydown", { key: "Dead", code: "BracketLeft" });
    keys.value = "´";
    await v.dispatch(keys, new v.window.InputEvent("input", { bubbles: true, inputType: "insertText", data: "´" }));
    await key("keyup", { key: "Dead", code: "BracketLeft" });
    check(wire(v, "key").length === n && !dead.defaultPrevented, `a dead key is neither forwarded nor prevented, nor is its accent typed (${JSON.stringify(keysFrom(n))})`);
    const accented = await key("keydown", { key: "é", code: "KeyE" });
    await v.dispatch(keys, new v.window.InputEvent("input", { bubbles: true, inputType: "insertText", data: "é" }));
    await key("keyup", { key: "é", code: "KeyE" });
    k = keysFrom(n);
    check(
      k.map((x) => `${x.action}:${x.key}:${x.text}`).join() === "down:é:,char:é:é,up:é:" && accented.defaultPrevented && keys.value === "",
      `the key after it is down, char and up of the composed character, with no second char (${JSON.stringify(k)})`
    );
    n = wire(v, "key").length;
    keys.value = "🙂";
    await v.dispatch(keys, new v.window.InputEvent("input", { bubbles: true, inputType: "insertText", data: "🙂" }));
    k = keysFrom(n);
    check(k.length === 1 && k[0].action === "char" && k[0].text === "🙂" && keys.value === "", `text that comes with no key, as an emoji picker's, is typed once (${JSON.stringify(k)})`);

    keys.blur();
    await tick();
    check(wire(v, "focus").at(-1)?.focused === false, "a blur posts focus false");

    await v.send({ t: "cursor", cursor: "pointer" });
    check(canvas.style.cursor === "pointer" && keys.style.cursor === "pointer", `a cursor message sets the canvas's cursor (${canvas.style.cursor}, ${keys.style.cursor})`);
  }

  {
    // Sizes: Fit is a panel's default and posts the area's size; a preset posts its own. The target picker.
    const v = start();
    await tick();
    v.window.devicePixelRatio = 2;
    await v.send({ ...component, target: "panel" });
    const viewport = v.$(".toolbar select.viewport");
    check(viewport?.value === "fit", `Fit is the size of a panel by default (${viewport?.value})`);
    const area = v.$(".screen");
    const observer = v.observers.find((o) => o.targets.includes(area));
    check(!!observer, "Fit watches the preview area");
    const resizes = () => v.posted.filter((m) => m.tag === "resize");
    observer?.callback([{ target: area, contentRect: { width: 500.2, height: 300.9 } }]);
    observer?.callback([{ target: area, contentRect: { width: 640.7, height: 480.2 } }]);
    check(resizes().length === 0, "a resize waits for the area to settle");
    await wait(150);
    let r = resizes().at(-1);
    check(resizes().length === 1 && r.width === 640 && r.height === 480 && r.scale === 2, `then posts its last size, floored, with the device pixel ratio (${JSON.stringify(resizes())})`);
    observer?.callback([{ target: area, contentRect: { width: 700, height: 500 } }]);
    await wait(150);
    r = resizes().at(-1);
    check(resizes().length === 2 && r.width === 700 && r.height === 500, `and again when the area changes (${JSON.stringify(r)})`);

    viewport.value = "375×812";
    await v.fire(viewport, "change");
    r = resizes().at(-1);
    check(r?.width === 375 && r.height === 812 && r.scale === 2, `a preset posts its size with the device pixel ratio (${JSON.stringify(r)})`);
    observer?.callback([{ target: area, contentRect: { width: 800, height: 600 } }]);
    await wait(150);
    check(resizes().at(-1)?.width === 375, "and holds while the area changes");
    viewport.value = "fit";
    await v.fire(viewport, "change");
    await wait(150);
    r = resizes().at(-1);
    check(r?.width === 800 && r.height === 600 && r.scale === 2, `choosing Fit again posts the area's size (${JSON.stringify(r)})`);

    // A host that starts again opens at its default size: Fit posts the area's size again, once a run
    await v.send(hostIn("running", "panel"));
    await wait(150);
    let posts = resizes().length;
    await v.send(hostIn("building"));
    await v.send(hostIn("running", "panel"));
    await wait(150);
    r = resizes().at(-1);
    check(resizes().length === posts + 1 && r.width === 800 && r.height === 600 && r.scale === 2, `a new host run gets Fit's size, the area unchanged (${JSON.stringify(resizes().slice(posts))})`);
    posts = resizes().length;
    await v.send(hostIn("running", "panel"));
    await wait(150);
    check(resizes().length === posts, "once a run");

    // The device pixel ratio: a query of the current ratio is watched, and a change posts Fit with the new one
    const query = () => v.medias.filter((m) => m.listeners.length > 0);
    // The query was armed when the area mounted, before the test set the ratio
    check(query().length === 1 && query()[0].media === "(resolution: 1dppx)", `Fit watches a query of the device pixel ratio (${query().map((m) => m.media).join()})`);
    const first = query()[0];
    posts = resizes().length;
    v.window.devicePixelRatio = 1.5;
    first.listeners.forEach((l) => l({ matches: false }));
    await wait(150);
    r = resizes().at(-1);
    check(resizes().length === posts + 1 && r.width === 800 && r.height === 600 && r.scale === 1.5, `a change of the ratio alone posts Fit with the new one (${JSON.stringify(resizes().slice(posts))})`);
    check(first.listeners.length === 0 && query().length === 1 && query()[0].media === "(resolution: 1.5dppx)", `and the query of the new ratio is watched (${query().map((m) => m.media).join()})`);

    const target = v.$(".toolbar select.target");
    const offered = [...(target?.options ?? [])].map((o) => `${o.value}:${o.textContent}`);
    check(JSON.stringify(offered) === '["panel:Native (panel)","native:Native (window)"]', `the target picker offers both targets (${offered.join(", ")})`);
    check(target?.value === "panel", "and selects the component's");
    target.value = "native";
    await v.fire(target, "change");
    check(wire(v, "target").length === 1 && wire(v, "target")[0].target === "native" && Object.keys(wire(v, "target")[0]).length === 2, `a change posts target (${JSON.stringify(wire(v, "target"))})`);
    await v.send(hostIn("building"));
    await v.send({ ...component, target: "native" });
    await v.send(hostIn("running", "window"));
    check(target.value === "native" && !!v.$(".placeholder") && !v.$(".screen"), "a native component selects Native (window) and shows the placeholder");
    check(observer?.targets.length === 0, "and the screen's cleanup disconnects Fit's observer");
    check(query().length === 0, "and stops watching the ratio");
  }
}
