# Changelog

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
