# Parsing: what an edit costs

Written by `node grammar/scripts/reuse-report.mjs --out grammar/docs/performance.md`; don't edit it by hand.
Counts from the parser's own log (tree-sitter CLI 0.27.3), so they are the same on every machine. The
timings these counts explain are measured by `node grammar/scripts/perf.mjs`.

## After a typical edit

The 5049-line file of the speed check (`test/fixtures/perf/large-5k.daml`). An old node is reused,
or not: because it is *fragile* (built while the parser weighed several readings), or for another
reason (the edit touched it, the scanner's state differs, it doesn't fit the parser's state).

| Edit | Tokens lexed again | Of | Share | Nodes reused | Fragile | Refused otherwise |
|---|---:|---:|---:|---:|---:|---:|
| a letter typed in a choice body | 618 | 35544 | 1.7% | 738 | 553 | 544 |
| a new statement in a do block | 620 | 35544 | 1.7% | 739 | 553 | 534 |
| a line deleted in a do block | 502 | 35544 | 1.4% | 747 | 555 | 519 |
| a letter typed in a function | 497 | 35544 | 1.4% | 711 | 552 | 510 |
| a field added to a template | 509 | 35544 | 1.4% | 725 | 552 | 532 |

A full parse of that file holds more than one reading in 420 of 35544 (1.2%) of its steps.

## By kind of code

One letter typed in the middle of a file that is one piece of code fifty times over.

| Code | Tokens lexed again | Of | Share | Fragile | Steps with several readings (full parse) |
|---|---:|---:|---:|---:|---:|
| `data` declarations | 106 | 2308 | 4.6% | 90 | 0.0% |
| templates with a choice | 14 | 3408 | 0.4% | 41 | 0.0% |
| functions | 326 | 5608 | 5.8% | 291 | 13.4% |
| scripts (`do` with `<-`) | 2378 | 4808 | 49.5% | 49 | 0.0% |

## The generated parser

| | |
|---|---:|
| States | 17917 |
| Large states | 3258 |
| Symbols | 602 |
| `parser.c` | 26.4 MiB |
| `daml_ts.dll` (x64) | 5.6 MiB |
