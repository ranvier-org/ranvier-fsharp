# Banners

The cards on the README and the docs pages: 1200 x 630, drawn by `og/render.fsx` and written to `og/<key>.png` at 2400 x 1260.

`og/render.fsx` is a copy of the card renderer in the [Ranvier repository's brand folder](https://github.com/ranvier-org/Ranvier/tree/master/brand), with this repository's cards. `tokens/ranvier-brand-tokens.json` and `wordmark/` are copies from that folder too. It is their source, and its README is the brand's reference: the voice, the colours, and what is retired.

| Card | Shown on |
| --- | --- |
| `home` | the README |
| `ranvierautocomplete` | the README and `docs/ranvierautocomplete.md` |
| `vscode` | the README |
| `rfs` | the README and `docs/rfs.md` |
| `libraries` | the README and `docs/libraries.md` |

Render them from the repository root. Geist and Geist Mono load from Google Fonts, so a render needs network access.

```sh
dotnet fsi brand/og/render.fsx              # every card
dotnet fsi brand/og/render.fsx rfs vscode   # the named cards
```

`docs/ranvierautocomplete.md`, `docs/rfs.md` and `docs/libraries.md` are also packages' READMEs on nuget.org, so they load their cards from `raw.githubusercontent.com` on `main`: a card rendered again shows there once it is merged.
