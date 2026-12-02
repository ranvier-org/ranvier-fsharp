# Changelog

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
