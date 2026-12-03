# Which format an agent reads the Ranvier graph best in

> Committed 2026-11-30 from a study for the `rfs ranvier` design
> ([design](../specs/2026-11-30-rfs-ranvier-and-agent-tools-design.md), "The format"). The harness is in
> [`ranvier-graph-format-study/`](ranvier-graph-format-study/). The dumped graphs, encodings and answers lived in a
> session scratchpad and were not kept: the raw graphs hold local paths.

Every figure here is **measured here** unless it says otherwise. One run per cell.

## The question

`rfs ranvier` hands an agent the reactive graph that `GraphExport` gives the VS Code extension as JSON. Which codec
should it use? The aim is an agent that answers graph questions correctly while spending the fewest tokens.

## Method

**Graphs.** These were dumped with the server this branch builds (`ranvierautocomplete`, at `e2f14e3`), over LSP,
with `ranvier.graph` at workspace scope. Each was run on a scratch copy.

| graph | source | nodes | writes | fields | checks |
|---|---|---:|---:|---:|---:|
| reactiveapp | the `tests/fixtures/ReactiveApp` fixture | 71 | 47 | 0 | 27 |
| astro | `AstroShowcase` (2 projects) | 43 | 65 | 24 | 8 |
| workbench | `Ranvier.AnimationWorkbench`: 4 of its 31 projects were analysed | 69 | 21 | 19 | 3 |
| large | the three merged, as one workspace | 183 | 133 | 43 | 38 |

Paths were rewritten to `C:\src\<name>\`, so the wire JSON's paths are as short as a real checkout's.

**Codecs.** Each codec but the wire JSON carries the same facts. Every encoding starts with a one-paragraph legend.

| codec | what it is |
|---|---|
| `wire-json` | `GraphProtocol.Graph` as the server sends it: full paths in every range and id, every flag |
| `lean-json` | JSON with the facts the text format carries: relative paths, `line:col`, label handles, flags only when set |
| `lean-json-wakes` | `lean-json`, plus each write's `wakes` |
| `yaml` | `lean-json`'s content as YAML |
| `toon` | the same content as TOON-style tables, `name[rows]{columns}:` with one row per line |
| `text` | the design's text format, with a `checks:` section for unknown and proven checks |
| `text-wakes` | `text`, plus each write's `-> wakes`: the format the design specifies |
| `text2` | `text-wakes` with unnamed nodes as `<kind>@<line>`, and `; reads`, `; wakes` keywords |
| `dot` | Graphviz DOT: nodes, read edges, write boxes with set and from edges |

`wakes` is derived from the wire graph: the computations reachable from the write's targets along reads.

**Questions.** These were generated from the wire graph, each with its answer key: 25, 22 and 23 for the small
graphs, and 36 for `large`. The kinds:
- **Lookups:** the kind of a node at a line, where a label is defined, a write's contexts and definition, a check's
  verdict.
- **One hop:** a node's readers and sources, some-runs reads, every write to a signal, the writer of a write.
- **Several hops:** what runs again after a write, and which signals a computation depends on through memos.
- **Whole graph:** every violated check, the escaping nodes, the nodes that stand for many, a count.

`large` adds joins: which writes wake a given computation, readers of two nodes that share a label in different
files, a count of tracked writes, and the files with a violated check.

An answer is a JSON list. It is scored by exact match after node, write and check names are normalised to
label, file and line. Partial credit was computed as F1, and agrees with exact match in ranking.

*One key error was found and fixed.* "Which memos and effects run again" was keyed with bindings included. Sonnet left
the bindings out under every codec, so either reading now counts.

**Readers.**
- **haiku and sonnet:** Claude Code subagents. Each read the encoding with the Read tool, then the questions, and wrote
  its answers. Tool calls were limited to those Reads and one Write, so nothing was computed by script. haiku ran on
  `reactiveapp`, `astro` and `large`. sonnet ran on `large` only, the hardest graph.
- **qwen3.5 (9.7B) and qwen3-coder (30.5B MoE):** local Ollama models at `Q4_K_M`, run with temperature 0, thinking
  off and JSON output. The encoding and every question went in one prompt.

**Tokens.**
- **o200k:** counted with `tiktoken`'s `o200k_base`, a stand-in for Claude's tokenizer, which was not measured. The
  count is of what a tool would return, with JSON minified and the legend included.
- **The local models' own counts:** their prompt counts, questions included.
- **Claude-side totals:** each subagent's total, as its task notification reported it.

## Results

### Size (o200k tokens of what a tool would return, legend included)

| codec | reactiveapp | astro | workbench | large | vs text-wakes, large |
|---|---:|---:|---:|---:|---:|
| text2 | 3,474 | 3,963 | 3,080 | 10,162 | 1.00x |
| text-wakes | 3,524 | 3,935 | 3,188 | 10,206 | 1.00x |
| text | 3,224 | 3,377 | 2,724 | 8,857 | 0.87x |
| toon | 3,788 | 3,946 | 3,907 | 12,159 | 1.19x |
| yaml | 5,695 | 6,098 | 4,682 | 16,078 | 1.58x |
| lean-json-wakes | 6,535 | 7,507 | 5,613 | 19,282 | 1.89x |
| lean-json | 6,061 | 6,665 | 5,022 | 17,348 | 1.70x |
| dot | 7,210 | 8,384 | 8,041 | 27,099 | 2.66x |
| wire-json | 24,493 | 25,425 | 21,456 | 71,027 | 6.96x |

### Accuracy (exact-match share; n questions)

| codec | haiku small | haiku large | qwen3-coder-30b small | qwen3-coder-30b large | qwen3.5-9b small | qwen3.5-9b large | sonnet large |
|---|---:|---:|---:|---:|---:|---:|---:|
| text2 |  | 1.00 (36) | 0.46 (70) | 0.56 (36) | 0.51 (70) | 0.28 (36) |  |
| text-wakes | 1.00 (47) | 1.00 (36) | 0.59 (70) | 0.53 (36) | 0.63 (70) | 0.50 (36) | 1.00 (36) |
| text | 1.00 (47) | 1.00 (36) | 0.53 (70) | 0.31 (36) | 0.56 (70) | 0.33 (36) | 1.00 (36) |
| toon | 1.00 (47) | 1.00 (36) | 0.49 (70) | 0.31 (36) | 0.43 (70) | 0.36 (36) | 1.00 (36) |
| yaml | 1.00 (47) | 1.00 (36) | 0.56 (70) | 0.33 (36) | 0.56 (70) | 0.39 (36) | 1.00 (36) |
| lean-json-wakes | 0.98 (47) | 1.00 (36) | 0.54 (70) | 0.39 (36) | 0.77 (70) | 0.47 (36) | 1.00 (36) |
| lean-json | 1.00 (47) | 1.00 (36) | 0.41 (70) | 0.25 (36) | 0.56 (70) | 0.42 (36) | 1.00 (36) |
| dot | 1.00 (47) | 1.00 (36) | 0.51 (70) | 0.33 (36) | 0.50 (70) | 0.31 (36) | 1.00 (36) |
| wire-json | 0.96 (47) | 0.97 (36) | 0.46 (70) |  | 0.39 (70) | 0.25 (36) | 1.00 (36) |

### qwen3.5-9b by question kind, all graphs (exact-match share)

| kind | text2 | text-wakes | text | toon | yaml | lean-json-wakes | lean-json | dot | wire-json |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| contexts | 0.88 | 1.00 | 1.00 | 0.75 | 0.88 | 0.75 | 0.75 | 0.25 | 1.00 |
| count | 0.20 | 0.20 | 0.40 | 0.40 | 0.20 | 0.20 | 0.20 | 0.40 | 0.40 |
| definition | 0.75 | 1.00 | 1.00 | 0.50 | 1.00 | 0.75 | 0.75 | 0.00 | 1.00 |
| deps | 0.22 | 0.33 | 0.11 | 0.22 | 0.11 | 0.33 | 0.22 | 0.00 | 0.00 |
| files | 0.00 | 0.00 | 0.00 | 1.00 | 0.00 | 0.00 | 0.00 | 0.00 | 0.00 |
| find | 0.25 | 0.25 | 0.25 | 0.38 | 0.50 | 0.62 | 0.62 | 1.00 | 0.75 |
| flag | 0.00 | 0.00 | 0.00 | 0.00 | 0.00 | 1.00 | 0.00 | 0.00 | 0.00 |
| kind-at | 0.75 | 1.00 | 1.00 | 0.75 | 1.00 | 0.88 | 1.00 | 1.00 | 0.88 |
| readers | 0.30 | 0.60 | 0.40 | 0.20 | 0.30 | 0.60 | 0.50 | 0.60 | 0.00 |
| some-runs | 0.50 | 0.50 | 0.75 | 0.25 | 0.50 | 0.75 | 0.25 | 0.75 | 0.00 |
| sources | 0.50 | 0.62 | 0.62 | 0.75 | 0.38 | 0.88 | 0.75 | 0.12 | 0.00 |
| verdict | 0.88 | 0.88 | 0.62 | 0.88 | 1.00 | 1.00 | 0.88 | 1.00 | 1.00 |
| violated | 0.25 | 0.75 | 0.75 | 0.75 | 0.50 | 0.25 | 0.25 | 0.50 | 0.00 |
| wakers | 0.00 | 0.00 | 0.00 | 0.00 | 0.00 | 0.00 | 0.00 | 0.00 | 0.00 |
| wakes | 0.21 | 0.57 | 0.07 | 0.00 | 0.14 | 0.86 | 0.07 | 0.07 | 0.00 |
| writer | 0.67 | 1.00 | 1.00 | 0.33 | 1.00 | 1.00 | 1.00 | 1.00 | 0.33 |
| writes-to | 0.38 | 0.25 | 0.25 | 0.12 | 0.62 | 0.62 | 0.62 | 0.25 | 0.00 |

### Claude-side totals per run (subagent tokens, tool calls, seconds)

| codec | haiku/reactiveapp | haiku/astro | haiku/large | sonnet/large |
|---|---:|---:|---:|---:|
| text2 |  |  | 98,772 / 3 / 48 |  |
| text-wakes | 79,538 / 3 / 25 | 80,884 / 3 / 27 | 96,862 / 3 / 45 | 90,200 / 3 / 26 |
| text | 80,827 / 3 / 32 | 82,162 / 3 / 36 | 97,794 / 3 / 57 | 88,457 / 3 / 28 |
| toon | 81,976 / 3 / 32 | 86,223 / 3 / 48 | 105,705 / 3 / 62 | 95,701 / 3 / 29 |
| yaml | 84,258 / 3 / 29 | 86,097 / 3 / 35 | 110,388 / 3 / 57 | 101,186 / 3 / 28 |
| lean-json-wakes | 90,450 / 3 / 26 | 94,980 / 3 / 27 | 134,882 / 3 / 54 | 126,188 / 3 / 29 |
| lean-json | 90,081 / 3 / 30 | 94,708 / 3 / 34 | 132,715 / 3 / 66 | 122,082 / 3 / 32 |
| dot | 85,537 / 3 / 26 | 89,455 / 3 / 41 | 130,610 / 3 / 62 | 120,782 / 3 / 29 |
| wire-json | 132,358 / 3 / 43 | 131,429 / 3 / 46 | 246,351 / 9 / 108 | 230,076 / 7 / 52 |

### Local prompt tokens (the model's own tokenizer, questions included)

| codec | qwen3-coder-30b astro | qwen3-coder-30b large | qwen3-coder-30b reactiveapp | qwen3-coder-30b workbench | qwen3.5-9b astro | qwen3.5-9b large | qwen3.5-9b reactiveapp | qwen3.5-9b workbench |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| text2 | 5,298 | 12,893 | 4,663 | 4,376 | 5,365 | 13,020 | 4,709 | 4,443 |
| text-wakes | 5,288 | 12,992 | 4,713 | 4,521 | 5,355 | 13,121 | 4,759 | 4,590 |
| text | 4,560 | 11,300 | 4,369 | 3,943 | 4,627 | 11,453 | 4,439 | 4,012 |
| toon | 5,051 | 14,647 | 4,909 | 5,193 | 5,147 | 14,914 | 5,026 | 5,295 |
| yaml | 7,221 | 18,409 | 6,816 | 5,876 | 7,752 | 19,716 | 7,267 | 6,251 |
| lean-json-wakes | 11,763 | 29,166 | 9,996 | 8,873 | 13,793 | 34,137 | 11,622 | 10,244 |
| lean-json | 10,467 | 26,282 | 9,284 | 8,039 | 12,317 | 30,860 | 10,790 | 9,317 |
| dot | 10,341 | 32,003 | 8,669 | 10,032 | 10,652 | 32,727 | 8,910 | 10,256 |
| wire-json | 33,769 |  | 32,377 | 28,907 | 37,099 | 102,612 | 35,705 | 31,379 |

## Findings

1. **For haiku and sonnet, the codec does not decide accuracy.** Sonnet answered all 36 `large` questions right under
   all nine codecs. Haiku was right on every compact codec at both sizes, except one miss with `lean-json-wakes`. It
   missed three questions with the wire JSON (0.96 and 0.97). For these readers the choice comes down to cost.
2. **The text format costs least.** On `large`, `text-wakes` is 10.2k o200k tokens:
   - **wire JSON:** 71.0k, 7.0× as many;
   - **compact JSON:** 17.3k–19.3k, 1.7–1.9×;
   - **YAML:** 1.6×;
   - **TOON:** 1.2×;
   - **DOT:** 2.7×.

   The Claude-side totals rank the codecs the same way. Haiku's run on `large` took 97k tokens with `text-wakes`,
   133k with `lean-json` and 246k with the wire JSON. The wire JSON also needed 7–9 Read calls and twice the time
   (108 s against 45 s).
3. **Printing `wakes` is the biggest lever for a weak reader.** On "what runs again after this write", qwen3.5 scored:
   - 0.57 with `text-wakes`, and 0.86 with `lean-json-wakes`;
   - 0.00–0.14 with every codec that left the hop to the model.

   On `large` overall, the two `wakes` codecs scored 0.50 and 0.47. Every codec without `wakes` scored 0.42 or less.
   `wakes` adds about 15% to the text.

   qwen3-coder agrees. On the same questions it scored 0.93 with `text-wakes` and 0.64 with `lean-json-wakes`, against
   0.00–0.21 without `wakes`. On `large` overall it scored 0.53 and 0.39, and 0.33 or less without `wakes`.
4. **For a weak reader, JSON's edge over text is small, and gone at scale.**
   - **Small graphs:** qwen3.5 scored 0.77 with `lean-json-wakes` and 0.63 with `text-wakes`.
   - **`large`:** 0.47 and 0.50, or 0.68 and 0.64 by F1.
   - **Without `wakes`:** text and compact JSON tie on the small graphs, at 0.56 each.

   - **qwen3-coder:** text led at both sizes. It scored 0.59 and 0.53 with `text-wakes`, against 0.54 and 0.39 with
     `lean-json-wakes`.

   JSON costs about twice as many tokens either way.
5. **The wire JSON was the worst codec for every reader that missed anything.** qwen3.5 scored 0.39 on the small
   graphs and 0.25 on `large`. Three of haiku's four misses were with it.
6. **TOON and DOT do not pay.** TOON is the smallest codec after text, yet qwen3.5 scored lower with it than with any
   other compact codec on the small graphs (0.43). DOT is 2.7× the text, and qwen3.5 scored 0.50 and 0.31 with it.
7. **The `text2` revisions made things worse.** qwen3.5 scored 0.51 and 0.28 with them. It copied the `<kind>@<line>`
   handles into answers that asked for one word, such as `binding@Component.fs:886` for "what kind of node".
   qwen3-coder scored 0.46 with them on the small graphs and 0.56 on `large`, a split result, and haiku scored 1.00.
   The revisions bought nothing.
8. **Reverse joins defeat a weak reader under every codec.** qwen3.5 scored 0 on "which writes wake X" with every
   codec, `wakes` included. *Inferred: listing a node's wakers under `at` and `find` would make the question a lookup.
   The design does not list them, and this study did not test it.*

## Decision

Keep the design's text format, with `-> wakes`, and add two things from the study:
- **`by <writer>` on writes:** the study's codecs carried it, so its writer questions could be answered. The
  design's write shape had no place for it.
- **A legend paragraph:** every codec was read with one in front of it. It goes into the `rfs_ranvier` tool
  description and the usage text, sent once per session rather than in every answer.

`rfs ranvier` gives no JSON. The `text2` handles and keywords are not adopted.

## Limits

- **One run per cell.** At 36 questions, a difference under about 0.12 in qwen3.5's scores is within one run's noise.
  *General knowledge: the binomial standard error is about 0.08 near 0.5.*
- **Small real graphs.** They hold 43–71 nodes, and `large` is three of them merged. A single project with
  thousands of nodes was not tested. `graph`'s cap of 200 items per list bounds what an agent reads.
- **The tokenizers.** Claude's tokenizer was not measured. The o200k counts and qwen's own counts rank the codecs
  the same way, except DOT and compact JSON. qwen read JSON with one-space indentation, which costs more than the
  minified JSON the o200k counts are of.
- **Who wrote what.** The questions and their keys are this study's own. One key error was found, and both readings
  are now scored.
- **Coverage.** Haiku did not run on `workbench`, sonnet ran on `large` only, and qwen3-coder skipped the wire JSON
  on `large`: at about 100k tokens it would not fit the context the GPU allowed.

## Rerunning it

From the repository root, use the native build driver. Encoding uses the study's original
Python `tiktoken` package and its `o200k_base` vocabulary.

1. Capture a workspace and its per-file graphs. Pass the open files as a semicolon-separated list.

   ```sh
   ./build.sh graph-study dump <server> <scratch-root> graph-example.json "<file>;<file>"
   ```

2. Encode the graph and generate its questions.

   ```sh
   ./build.sh graph-study encode graph-example.json <scratch-root> example
   ./build.sh graph-study merge --directory <directory-with-three-dumps>
   ./build.sh graph-study encode <directory-with-three-dumps>/graph-large.json - large
   ```

3. Give a Claude subagent `enc/<name>/<codec>.txt` and `q/<name>.json` as described under Readers.
   For Ollama, pass a model, an answer directory name, and comma-separated graph and codec names.

   ```sh
   ./build.sh graph-study local <model> <name> <graphs> <codecs> [context]
   ```

4. Run `./build.sh graph-study score`, then `./build.sh graph-study report`.

The answer keys are in `questions/`. `scores.json` and `local-meta.jsonl` hold every run's results.
