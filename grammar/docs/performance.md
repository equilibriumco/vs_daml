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
| a letter typed in a choice body | 20507 | 46957 | 43.7% | 7852 | 12652 | 2756 |
| a new statement in a do block | 20518 | 46957 | 43.7% | 7853 | 12653 | 2755 |
| a line deleted in a do block | 20509 | 46957 | 43.7% | 7851 | 12658 | 2750 |
| a letter typed in a function | 20507 | 46957 | 43.7% | 7852 | 12664 | 2744 |
| a field added to a template | 20527 | 46957 | 43.7% | 7861 | 12666 | 2760 |

A full parse of that file holds more than one reading in 18476 of 47587 (38.8%) of its steps.

## By kind of code

One letter typed in the middle of a file that is one piece of code fifty times over.

| Code | Tokens lexed again | Of | Share | Fragile | Steps with several readings (full parse) |
|---|---:|---:|---:|---:|---:|
| `data` declarations | 106 | 2509 | 4.2% | 90 | 0.0% |
| templates with a choice | 1274 | 4358 | 29.2% | 882 | 21.8% |
| functions | 3916 | 7109 | 55.1% | 2838 | 46.0% |
| scripts (`do` with `<-`) | 5254 | 7409 | 70.9% | 3576 | 61.9% |

## The generated parser

| | |
|---|---:|
| States | 17910 |
| Large states | 3259 |
| Symbols | 598 |
| `parser.c` | 26.6 MiB |
| `daml_ts.dll` (x64) | 5.6 MiB |
