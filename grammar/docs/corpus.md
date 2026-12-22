# The real-world corpus

Checked 2026-12-21 by `grammar/scripts/corpus-gate.mjs` with tree-sitter CLI 0.27.3, grammar at `362923c`,
corpus collected 2026-12-21T10:33:56Z (`grammar/test/real-world/manifest.json`).

**Gate: passed.** 790 of 793 files (99.6%) parse without errors;
at least 99% are required, and every other file must be a known exception below.

## Sources

| Source | Pinned at | SDK | License | Files | Without errors |
|---|---|---|---|---:|---:|
| daml | release/3.8.x `6c1023a` | 3.8 (release/3.8.x, 2026-12-18) | Apache-2.0 | 258 | 256 |
| daml-finance | main `5ba1463` | 2.10.0 | Apache-2.0 | 312 | 312 |
| splice | 0.11.0 `c732018` | 3.5.2 | Apache-2.0 | 214 | 214 |
| samples | working tree | 3.8.0 | Apache-2.0 | 9 | 8 |

## Daml constructs

How often each construct occurs, counted by its nodes in the parse trees.

| Construct | daml | daml-finance | splice | samples | Total |
|---|---:|---:|---:|---:|---:|
| template | 115 | 102 | 118 | 7 | 342 |
| choice | 166 | 149 | 368 | 4 | 687 |
| interface | 9 | 73 | 23 | 1 | 106 |
| interface instance | 6 | 232 | 62 | 4 | 304 |
| exception | 1 | 1 | 0 | 0 | 2 |
| contract key | 8 | 6 | 1 | 2 | 17 |
| try … catch | 1 | 1 | 1 | 0 | 3 |
| record | 975 | 2895 | 5481 | 46 | 9397 |

## Known exceptions

Files that don't parse, and why (`grammar/corpus-exceptions.json`).

| File | Why |
|---|---|
| `daml/sdk/compiler/damlc/daml-prim-src/GHC/Classes.daml` | A compiler primitive run through the C preprocessor before it is parsed: its export list has `#ifdef DAML_BIGNUMERIC` inside the parentheses. User code doesn't do this. |
| `daml/sdk/compiler/damlc/daml-prim-src/GHC/Tuple.daml` | A compiler primitive that declares the built-in tuple types, `data (a,b) = (a,b)`; only the compiler's own primitives may. |
| `samples/samples/broken/daml/SyntaxError.daml` | Deliberately broken: this repository's sample of a file with a syntax error (a `with` without fields and no `where`). |
