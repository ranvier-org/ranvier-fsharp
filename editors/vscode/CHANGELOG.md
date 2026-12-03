# Changelog

## 0.1.5

A project on a Ranvier.View before 0.9.0 is told that the component preview needs Ranvier.View
0.9.0 or later. The warning used to suggest `ranvier.preview.hostVersion`, which cannot help there:
every `Ranvier.View.WebCore.Hmr` with a preview mode depends on Ranvier.View 0.9.0 or later. A
Ranvier.View past the listed hosts is still pointed at that setting.

## 0.1.4

The component preview renders in the panel. The host sends frames and has no window of its own, so the component shows beside the editor:
- input from the panel: click, wheel, keys, text composition and paste, copy to the system clipboard, and the component's cursor shapes; Tab and keys stay in the preview while it has focus, and VS Code's own focus keybindings still work;
- **Fit** is the default size, following the panel, and the size presets give a fixed size;
- the setting `ranvier.preview.target`: `panel` (the default) or `native` for the component's own window;
- a target picker in the panel, which switches for this VS Code session without writing the setting;
- a host before Hmr 0.5.0 has no panel frames, so it opens a window, and the panel says so.

It needs ranvierautocomplete 0.1.11 or later (the first release with the `ranvier.preview.list` and `ranvier.preview.generate` commands), the .NET 10 SDK, and a project on Ranvier.View 0.9.0 that targets .NET 10 or later, for which it uses `Ranvier.View.WebCore.Hmr` 0.5.0 and `Ranvier.View.Preview` 0.2.0.

## 0.1.3

The component preview: a Ranvier.View component renders in its own window, with props generated from its props type, and reloads as you save.
- the "▶ Preview" lens, and the commands **Preview the Component at the Cursor**, **Preview a Component…**, **Restart the Preview Host** and **Reset the Preview's State**;
- a panel beside the editor, with the host's status and each reload's time, compile errors linked to their source, a control for each prop, a log of the callbacks' calls, window sizes, and buttons to reset the state and restart the host;
- the settings `ranvier.preview.codeLens`, `ranvier.preview.target`, `ranvier.preview.hostVersion`, `ranvier.preview.stylesheets` and `ranvier.preview.logLimit`;
- a harness project under `.ionide/ranvier/preview/`, so nothing is added to the previewed project.

It needs ranvierautocomplete 0.1.11 or later (the first release with the `ranvier.preview.list` and `ranvier.preview.generate` commands), the .NET 10 SDK, and a project on Ranvier.View 0.9.0 that targets .NET 10 or later, for which it uses `Ranvier.View.WebCore.Hmr` 0.4.0 and `Ranvier.View.Preview` 0.1.1, the host with the preview's audit fixes. Style edits show with the reload: the host takes the rules of each applied style from the running component (a Ranvier.Css.View 0.2.0 or later), with no `ranvier-css-compile`. A project that references Hmr 0.2.0, or `ranvier.preview.hostVersion` set to 0.2.0, still previews, with 0.2.0's limits: opening another component can carry the earlier one's state into it, and a save while the host starts is not shown (the panel says to restart the preview). Hmr 0.2.0 and 0.3.0 still run `ranvier-css-compile` for `styles { }` edits, so those show a few seconds after the reload.

## 0.1.2

The reactive graph layout, side panel and Explorer tree:

- writes of one definition or contiguous top-level lines, and fields of one holder type, stay
  together in source order inside a labelled group box instead of interleaving across a layer;
- Mermaid and Graphviz DOT exports cluster those source groups into subgraphs;
- disconnected subgraphs lay out in reading-order bands (wrapping into shelves on large graphs);
- multi-layer forward edges pass through reserved corridors, feedback edges loop clear of spanned
  columns, and multi-edge ports stagger along box sides;
- write and feedback arrows match their edge colours, the side panel lists sibling writes under
  **Also in …** and omits empty **From** / **To** sections, and the Explorer tree shows each
  write's target without repeating its line number.

## 0.1.1

The Marketplace listing: an icon, a banner, a shorter description and screenshots in the README. The extension itself is unchanged.

## 0.1.0

The first release:
- the reactive graph view, with file, project and workspace scopes, search, kind filters, neighbourhood focus, server details and exports to Mermaid, DOT and JSON;
- the Explorer tree and the status bar item;
- hazard actions and the hazard picker;
- details at the cursor;
- the hint controls;
- the optional code lens, hover and cursor-follow;
- the view's last graph, kept in `.ionide/ranvier/view.json` and drawn in a new view until the server answers.

It needs ranvierautocomplete 0.1.9 or later, which adds the `ranvier.status`, `ranvier.graph` and `ranvier.details` commands.
