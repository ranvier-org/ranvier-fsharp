// Loads dist/preview.js into jsdom, with acquireVsCodeApi recording what the panel posts, then drives it with the
// messages the extension sends (PreviewMessages.ToPanel) and checks what it shows and posts back (FromPanel).
import { JSDOM } from "jsdom";
import { existsSync, readFileSync } from "node:fs";
import { join } from "node:path";

const tick = () => new Promise((r) => setTimeout(r, 20));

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
    return { window, posted, send, $, $$, fire, click };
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
    check(JSON.stringify(sizes) === JSON.stringify(["375×812", "768×1024", "1280×800"]), `the viewport presets (${sizes.join(", ")})`);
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
}
