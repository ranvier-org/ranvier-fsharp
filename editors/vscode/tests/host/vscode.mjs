// A stand-in for the vscode module: enough of the API for dist/extension.js to activate and run its commands, each call
// recorded. `server` answers the commands the language server would register through Ionide's client.
export function createVscode() {
  const calls = { registered: new Map(), executed: [], contexts: {}, infos: [], warnings: [], panels: [], opened: [], shown: [], updates: [], quickPicks: [], channels: [], clipboard: null };
  const server = { commands: {} };
  const config = {};
  const quickPickAnswers = [];

  // What a webview gets of a posted message: JSON, except that a Uint8Array stays one
  const clone = (m) => JSON.parse(JSON.stringify(m, (k, v) => (v instanceof Uint8Array ? { __u8: [...v] } : v)), (k, v) => (v && v.__u8 ? Uint8Array.from(v.__u8) : v));

  const event = () => {
    const listeners = [];
    const subscribe = (listener) => {
      listeners.push(listener);
      return { dispose() { listeners.splice(listeners.indexOf(listener), 1); } };
    };
    subscribe.fire = (value) => listeners.slice().forEach((l) => l(value));
    return subscribe;
  };

  class Uri {
    constructor(path) { this.scheme = "file"; this.fsPath = path; this.path = path; }
    toString() { return "file://" + this.fsPath; }
    static file(path) { return new Uri(path); }
    static parse(text) { return new Uri(text.replace(/^file:\/\//, "")); }
    static joinPath(base, ...segments) { return new Uri([base.fsPath, ...segments].join("/")); }
  }
  class Position { constructor(line, character) { this.line = line; this.character = character; } }
  class Range {
    constructor(a, b, c, d) {
      if (typeof a === "number") { this.start = new Position(a, b); this.end = new Position(c, d); }
      else { this.start = a; this.end = b; }
    }
  }
  class Selection extends Range {}
  class Disposable { constructor(f) { this.dispose = f; } }
  class EventEmitter { constructor() { this.event = event(); } fire(v) { this.event.fire(v); } dispose() {} }
  class ThemeIcon { constructor(id, color) { this.id = id; this.color = color; } }
  class ThemeColor { constructor(id) { this.id = id; } }
  class MarkdownString {
    constructor(value = "") { this.value = value; }
    appendMarkdown(t) { this.value += t; return this; }
    appendText(t) { this.value += t; return this; }
  }
  class TreeItem { constructor(label, collapsibleState) { this.label = label; this.collapsibleState = collapsibleState; } }
  class CodeAction { constructor(title, kind) { this.title = title; this.kind = kind; } }
  class CodeLens { constructor(range, command) { this.range = range; this.command = command; } }
  class Hover { constructor(contents, range) { this.contents = contents; this.range = range; } }

  const fsharpDocument = (path) => ({ uri: Uri.file(path), fileName: path, languageId: "fsharp" });
  const editor = { document: fsharpDocument("/src/App.fs"), selection: { active: new Position(5, 6) }, revealRange() {} };

  const window = {
    activeTextEditor: editor,
    createOutputChannel: (name) => {
      const channel = { name, lines: [], appendLine(l) { this.lines.push(l); }, show() {}, dispose() {} };
      calls.channels.push(channel);
      return channel;
    },
    createStatusBarItem: (id) => (calls.statusBar = { id, text: "", visible: false, show() { this.visible = true; }, hide() { this.visible = false; }, dispose() {} }),
    createTreeView: (id, options) => (calls.tree = { id, options, visible: true, message: undefined, onDidChangeVisibility: event(), dispose() {} }),
    createWebviewPanel: (viewType, title, showOptions, options) => {
      const panel = {
        viewType, title, options, visible: true, iconPath: undefined,
        posted: [],
        webview: { html: "", cspSource: "vscode-webview:", asWebviewUri: (u) => u, onDidReceiveMessage: event(), postMessage(m) { panel.posted.push(clone(m)); return Promise.resolve(true); } },
        onDidDispose: event(),
        onDidChangeViewState: event(),
        reveal() {},
        dispose() { panel.onDidDispose.fire(); },
      };
      calls.panels.push(panel);
      return panel;
    },
    showInformationMessage: (m) => { calls.infos.push(m); return Promise.resolve(undefined); },
    showWarningMessage: (m) => { calls.warnings.push(m); return Promise.resolve(undefined); },
    showQuickPick: (items, options) => {
      calls.quickPicks.push({ items, options });
      const answer = quickPickAnswers.shift();
      return Promise.resolve(typeof answer === "function" ? answer(items) : answer);
    },
    showInputBox: () => Promise.resolve(undefined),
    showTextDocument: (document, options) => { calls.shown.push({ document, options }); return Promise.resolve(editor); },
    onDidChangeActiveTextEditor: event(),
    onDidChangeTextEditorSelection: event(),
  };

  // The file system behind workspace.fs, by path, and the one workspace folder, /src
  const files = new Map();
  const folder = { uri: Uri.file("/src"), name: "src", index: 0 };
  const workspace = {
    workspaceFolders: [folder],
    getWorkspaceFolder: (uri) => (uri && uri.fsPath && uri.fsPath.startsWith("/src/") ? folder : undefined),
    fs: {
      readFile: async (uri) => {
        if (!files.has(uri.fsPath)) throw Object.assign(new Error(`${uri.fsPath} not found`), { code: "FileNotFound" });
        return files.get(uri.fsPath);
      },
      writeFile: async (uri, content) => { files.set(uri.fsPath, content); },
      // A file of the map is a file (FileType.File); anything else is not found
      stat: async (uri) => {
        if (!files.has(uri.fsPath)) throw Object.assign(new Error(`${uri.fsPath} not found`), { code: "FileNotFound" });
        return { type: 1, ctime: 0, mtime: 0, size: files.get(uri.fsPath).length };
      },
      createDirectory: async () => {},
    },
    getConfiguration: (section) => ({
      get: (key, fallback) => (config[`${section}.${key}`] !== undefined ? config[`${section}.${key}`] : fallback),
      inspect: () => ({ key: section }),
      update: (key, value, target) => { calls.updates.push({ key: `${section}.${key}`, value: JSON.parse(JSON.stringify(value)), target }); config[`${section}.${key}`] = value; return Promise.resolve(); },
    }),
    openTextDocument: (what) => { calls.opened.push(what); return Promise.resolve(what && what.content !== undefined ? { ...what, uri: Uri.file("untitled") } : fsharpDocument(what.fsPath || String(what))); },
    onDidSaveTextDocument: event(),
    onDidChangeTextDocument: event(),
    onDidChangeConfiguration: event(),
  };

  const diagnostics = [];
  const languages = {
    providers: {},
    registerCodeActionsProvider: (selector, provider) => { languages.providers.codeActions = provider; return new Disposable(() => {}); },
    // `codeLens` is the first provider registered (the graph's), `codeLenses` every one in order
    registerCodeLensProvider: (selector, provider) => {
      (languages.providers.codeLenses ??= []).push(provider);
      languages.providers.codeLens ??= provider;
      return new Disposable(() => {});
    },
    registerHoverProvider: (selector, provider) => { languages.providers.hover = provider; return new Disposable(() => {}); },
    getDiagnostics: () => diagnostics,
    onDidChangeDiagnostics: event(),
  };

  const commands = {
    registerCommand: (id, handler) => {
      if (calls.registered.has(id)) throw new Error(`command '${id}' already exists`);
      calls.registered.set(id, handler);
      return new Disposable(() => calls.registered.delete(id));
    },
    executeCommand: async (id, ...args) => {
      calls.executed.push({ id, args: JSON.parse(JSON.stringify(args)) });
      if (id === "setContext") { calls.contexts[args[0]] = args[1]; return undefined; }
      if (calls.registered.has(id)) return calls.registered.get(id)(...args);
      if (server.commands[id]) return server.commands[id](...args);
      throw new Error(`command '${id}' not found`);
    },
    getCommands: async () => [...calls.registered.keys(), ...Object.keys(server.commands)],
  };

  const vscode = {
    version: "1.100.0",
    Uri, Position, Range, Selection, Disposable, EventEmitter, ThemeIcon, ThemeColor, MarkdownString, TreeItem, CodeAction, CodeLens, Hover,
    CodeActionKind: { QuickFix: "quickfix", Empty: "" },
    StatusBarAlignment: { Left: 1, Right: 2 },
    ViewColumn: { Active: -1, Beside: -2, One: 1 },
    TreeItemCollapsibleState: { None: 0, Collapsed: 1, Expanded: 2 },
    TextEditorRevealType: { Default: 0, InCenter: 1, InCenterIfOutsideViewport: 2, AtTop: 3 },
    ConfigurationTarget: { Global: 1, Workspace: 2, WorkspaceFolder: 3 },
    window, workspace, languages, commands,
    env: { clipboard: { writeText: (t) => { calls.clipboard = t; return Promise.resolve(); } } },
  };

  return { vscode, calls, server, config, diagnostics, quickPickAnswers, editor, fsharpDocument, event, files };
}
