# Parsing: what an edit costs

Written by `node grammar/scripts/reuse-report.mjs --out grammar/docs/performance.md`; don't edit it by hand.
Counts from the parser's own log (tree-sitter CLI 0.27.3), so they are the same on every machine. The
timings these counts explain are measured by `node grammar/scripts/perf.mjs`.

The CLI parses with the upstream runtime. `daml_ts.dll`, the library an editor loads, is built with our
patches to it (`grammar/runtime-patches/`), so the last column of each table counts the same edit through
that library: the tokens it lexed again and their share.

## After a typical edit

The 5049-line file of the speed check (`test/fixtures/perf/large-5k.daml`). An old node is reused,
or not: because it is *fragile* (built while the parser weighed several readings), or for another
reason (the edit touched it, the scanner's state differs, it doesn't fit the parser's state).

| Edit | Tokens lexed again | Of | Share | Nodes reused | Fragile | Refused otherwise | In `daml_ts.dll` |
|---|---:|---:|---:|---:|---:|---:|---:|
| a letter typed in a choice body | 618 | 35545 | 1.7% | 738 | 553 | 544 | 513 (1.4%) |
| a new statement in a do block | 620 | 35545 | 1.7% | 739 | 553 | 534 | 515 (1.4%) |
| a line deleted in a do block | 502 | 35545 | 1.4% | 747 | 555 | 519 | 502 (1.4%) |
| a letter typed in a function | 497 | 35545 | 1.4% | 711 | 552 | 510 | 497 (1.4%) |
| a field added to a template | 509 | 35545 | 1.4% | 725 | 552 | 532 | 509 (1.4%) |

A full parse of that file holds more than one reading in 420 of 35545 (1.2%) of its steps.

## By kind of code

One letter typed in the middle of a file that is one piece of code fifty times over.

| Code | Tokens lexed again | Of | Share | Fragile | Steps with several readings (full parse) | In `daml_ts.dll` |
|---|---:|---:|---:|---:|---:|---:|
| `data` declarations | 106 | 2308 | 4.6% | 90 | 0.0% | 106 (4.6%) |
| templates with a choice | 14 | 3408 | 0.4% | 41 | 0.0% | 14 (0.4%) |
| functions | 326 | 5608 | 5.8% | 291 | 13.4% | 326 (5.8%) |
| scripts (`do` with `<-`) | 2378 | 4808 | 49.5% | 49 | 0.0% | 116 (2.4%) |

## The generated parser

| | |
|---|---:|
| States | 17932 |
| Large states | 3261 |
| Symbols | 605 |
| `parser.c` | 26.4 MiB |
| `daml_ts.dll` (x64) | 5.7 MiB |
