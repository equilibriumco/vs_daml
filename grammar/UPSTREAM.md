# tree-sitter-daml: upstream

`grammar/tree-sitter-daml` is a fork of **tree-sitter-haskell**.

| | |
|---|---|
| Repository | https://github.com/tree-sitter/tree-sitter-haskell |
| Release | `v0.24.1` |
| Commit | `97288e585b0bd44199720280d067fa35bacd81ff` |
| Taken | 2026-10-14 |
| License | MIT (kept in `tree-sitter-daml/LICENSE`) |
| tree-sitter CLI | `0.27.3`, pinned in `tree-sitter-daml/package.json` (upstream asked for `^0.27.0`) |
| tree-sitter runtime | `v0.27.3` = `a1e07467b9bcfffe154936c496450ef0f7c0e80a`, pinned in `tree-sitter-runtime.txt`; built into the fuzzer and the native library (`native/`). Bump it with the CLI. |

## What was taken

- `grammar.js`, `grammar/*.js`, `src/scanner.c`, `src/unicode.h`, `queries/*.scm`: as they were.
- `test/corpus/*.txt`: moved to `test/corpus/haskell/`, inputs rewritten to Daml's colons (below).

## What was changed

- The language is `daml`: `name: 'daml'` and the root rule `daml` (was `haskell`) in `grammar.js`;
  the scanner's five exported functions `tree_sitter_daml_external_scanner_*` (were
  `tree_sitter_haskell_external_scanner_*`); the root node `(daml` in the inherited test
  expectations (was `(haskell`).
- `tree_sitter_daml_external_scanner_create` is declared with `(void)` (upstream had `()`, which
  before C23 is a different function type from the `void *(*)(void)` the runtime calls it
  through; the undefined-behaviour sanitizer's `-fsanitize=function` stops on that call).
- **Daml's colons** (Haskell's swapped: `:` annotates a type, `::` is list cons):
  `_colon2` in `grammar/lexeme.js` is `:` (the name kept to keep merges simple); in `src/scanner.c` a
  lone `:` is reserved (`lex_symop`), `::` is an ordinary operator and so a constructor operator
  (`valid_symop_two_chars`), and the data-head lookahead stops at a lone `:` (`ctr_top`);
  `queries/highlights.scm` highlights `":"` (was `"::"`). Operators like `:|` or `:::` are unchanged.
- The inputs of the inherited tests were rewritten by `grammar/scripts/swap-colons.mjs` (exactly `:`
  and `::` swapped, also when qualified, `A.:` → `A.::`; strings, characters and comments untouched).
  Expected trees name nodes, not colons, so all of them stayed as they were and all still pass; no
  test had to leave `test/corpus/haskell/`.
- **Daml's constructs** live in our own module, `grammar/daml.js` (templates and their clauses,
  keys, choices, interfaces and their instances, exceptions and `try`/`catch`, the `with` blocks of
  fields, records with `with`). Upstream files are touched only to plug it in, each place marked
  with a `Daml:` comment: `grammar.js` requires the module and spreads it into the rules
  (`...daml`); `declaration` in `grammar/module.js` lists `template_declaration`,
  `interface_declaration` and `exception_declaration` first; `expression` in `grammar/exp.js` has
  `try` next to `case`; the record rules (`_record_fields` in `grammar/data.js`, `_exp_record` in
  `grammar/exp.js`, `_pat_record` in `grammar/pat.js`) take `with` and a block as an alternative to
  braces, and accept `;` between fields in braces; `_exp_signature` (`grammar/exp.js`),
  `field_update` (`grammar/exp.js`) and `field_pattern` (`grammar/pat.js`) have an optional phantom
  before their `:` or `=`. `grammar/externals.js` has five more externals: a layout start,
  `_cmd_layout_start_with`, after `_cmd_layout_start_quote`; the phantoms `_phantom_colon` and
  `_phantom_equals` after `_phantom_deriving`; and `_cmd_choice_body` after `_consym`. Their nodes
  are listed in `grammar/docs/nodes.md`; our tests are under `test/corpus/daml/`.
- **The `with` block in the scanner** (`src/scanner.c`): a symbol `START_WITH` (mirroring the new
  external) and a context sort `WithLayout` (below `MultiWayIfLayout`, so it gets layout
  semicolons). Inside it a `,` or `=` doesn't end the block in parentheses
  (`end_layout_texp_closer`), but an `=` that can't give a field its value ends it anywhere (symbol
  `EQUALS`, the phantom, as after the `..` of `f Con with a; .. = …`); a lone `:` that can't
  annotate the expression before it ends it (`end_layout_colon`, symbol `COLON`, as in
  `key K with a; b : T`); an arrow that can't continue it does (`end_layout_arrow`), and
  `deriving` ends it as it ends GADT layouts (`end_layout_deriving`). It isn't started at all when
  the next word is `controller` followed by a party, a choice's empty `with`
  (`controller_follows`, in `valid_layout_start`). The debug names of the
  context sorts were reordered to match the enum (upstream had `quote` and `multi_way_if` swapped).
- **Highlights** (`queries/highlights.scm`) keep upstream's order: when several patterns capture
  a node, the last one wins (the tree-sitter CLI and Neovim; Helix needs the opposite order). Our
  changes: a note on that at the top; `let`, `in`, `class`, `instance`, `data`, `newtype`,
  `type` and `deriving` are `@keyword.declaration` (as the Visual Studio extension colours them);
  upstream's `(variable) @type`, which overrode every variable, is `(type/variable) @type`;
  `(comment) @spell` moved before `(comment) @comment`, so that the comment highlight wins; Daml's
  debug and error functions added to those lists; Daml's own captures in a last section; lambda
  parameters captured one by one, as function parameters are (upstream captured the whole
  `patterns` node, so the parameters stayed plain variables). Our highlight tests are under
  `test/highlight/`.
- **Locals** (`queries/locals.scm`) rewritten: upstream's four lines captured whole `signature`
  and `function` nodes as definitions (which never match a name) and had no scopes. Ours declares
  scopes (equations, lambdas, `let … in`, case alternatives, `do`, templates, choices, exceptions),
  definitions (pattern variables, `let`/`where` bindings, the fields after `with`) and references.
- **Tags** (`queries/tags.scm`) are ours (upstream has none), with tests under `test/tags/`;
  `tree-sitter.json` names the injections, locals and tags queries next to the highlights.
- **Folds and indents** (`queries/folds.scm`, `queries/indents.scm`) are ours (upstream has
  none). `tree-sitter test` can't check them, so `test/queries/<query>/*.daml` with reviewed
  `.expected` snapshots are checked by `grammar/scripts/query-snapshots.mjs`.
- **The body of a choice in the scanner** (`src/scanner.c`): a symbol `CHOICE_BODY` (mirroring
  `_cmd_choice_body`, before `UPDATE`), emitted with zero width before a `do` where a choice's body
  may start (`choice_body`, first in `interior`). Haskell lets a `do` block be an argument, so
  without it `controller a :: b` followed by `do` would read as `b do …`.
- **What a statement or a declaration is, told by the scanner** (`src/scanner.c`, the section
  "Daml: lookahead that tells the parser…"; three externals after `_cmd_choice_body`). Upstream
  finds out by trying: a statement of a `do` block is read as `p <- e` and as `e`, a declaration as
  a signature, a function, a pattern binding and a top-level expression, all at once until a later
  token decides. Nodes built in the meantime can't be reused after an edit, so one typed letter
  made the parser lex 44% of a 5 000-line file again. Now the scanner looks ahead from the first
  token and emits a zero-width token:
  - `_cond_bind_statement`, required before the generator of a `do` block (`_bind_statement` in
    `grammar/exp.js`, aliased to `bind` as before; guards and list comprehensions keep
    `generator`). It is emitted when a `<-` follows outside of brackets before the statement ends
    and before any word that brings arrows of its own (`do`, `case`, `if`, `let`, a lambda), or
    when the statement starts with `!` or `~`.
  - `_cond_decl_signature` and `_cond_decl_function`, optional at the start of `signature` and
    `function` (`grammar/decl.js`), emitted for the plain forms only: `f, g : T` without a `=`
    before the declaration ends, and `f x y =` or `f x y |` with arguments made of names, literals
    and brackets. Every other form goes without a token and is read as upstream reads it, so the
    conflicts in `grammar/conflicts.js` stay as they are.

  The expected trees of all inherited and Daml tests are unchanged; `test/corpus/daml/lookahead.txt`
  holds the forms the lookahead decides, its expectations taken from the grammar before the change.
  The lookahead copies what it reads to the scanner's lookahead buffer (newline lookahead skips
  whitespace instead), and it runs last in `interior`: the lexer can't go back, so only a
  zero-width token or nothing may follow it.
- **The newline state is final with the layout token** (`newline_last` in `src/scanner.c`): when a
  line starts with a plain token, the semicolon or layout start a newline gives rise to leaves
  newline mode itself, where upstream emits one more zero-width token just to record that. The
  parser reuses an old node only if the scanner's state before it is the same as now; with the
  recording token invalidated by an edit on the line above, the node after it was compared with
  the state mid-newline, never equal, and skipped whole (see "Whole nodes skipped" below).
- **Where the imports end, told by the scanner** (`imports_end` in `src/scanner.c`, the external
  `_cond_imports_end` after `_cond_decl_function`; `_imports_then` in `grammar/module.js`).
  Upstream's `imports` takes the semicolon after its last import, which the scanner makes at the
  first declaration, after the comments in between: the node held the comment of the first
  declaration, and folding the imports folded it away. Where the layout semicolon after an import
  is about to be made for a line that doesn't start with `import`, the scanner now emits a
  zero-width token first. The parser ends `imports` there, at its last import, and the comments
  fall out of the node, as children of the root like the comment before the first declaration
  of a file without imports. With explicit semicolons and at the end of the file `imports` is
  upstream's rule. One inherited expectation changed (`pragma: between imports`: the pragma
  before the first declaration is no longer in `imports`). The new tokens are one hidden rule, so
  the parser's stack is as deep as before: error recovery looks back a fixed number of entries.
- **A `<-` ends the fields after `with`** (`end_layout_left_arrow` in `src/scanner.c`), so a
  statement may bind a record pattern without parentheses, `T with a; b <- fetch cid`, which the
  Daml compiler accepts. The lookahead for `_cond_bind_statement` reads past the `;` and `,`
  between fields once it has seen a `with`.
- Our own `package.json` (private, only the pinned CLI), `tree-sitter.json` (file type `.daml`,
  scope `source.daml`), `.gitignore`, `.gitattributes`, `.editorconfig`, `README.md`; our
  copyright line added to `LICENSE`.

## What was left out

- Generated sources (`src/parser.c`, about 26 MiB, `src/grammar.json`, `src/node-types.json`,
  `src/tree_sitter/`): regenerated by `tree-sitter generate`, ignored by git.
- Bindings for Node, Rust, Python, Go, Swift and C, with their build files (`binding.gyp`,
  `Cargo.*`, `setup.py`, `pyproject.toml`, `go.*`, `Package.*`, `CMakeLists.txt`, `Makefile`):
  not used here. The native library for Visual Studio and the WASM build come with their own
  build later; an npm package is optional.
- `examples/`, upstream's GitHub workflows and README.

## Taking upstream changes

1. Clone tree-sitter-haskell at the new release tag next to this repository.
2. Diff the upstream release against the one recorded above (`git diff v0.24.1 <new tag> -- grammar.js grammar src/scanner.c src/unicode.h queries test/corpus`).
3. Apply that diff to `tree-sitter-daml` (test files under `test/corpus/haskell/`; run
   `node grammar/scripts/swap-colons.mjs` on test files that are new upstream, once, since swapping
   twice gives the original back), redo the renames
   above where the diff touches them, and keep the Daml rules (`grammar/daml.js`, the lines that
   plug it in and the scanner's `with` block; `grep -n Daml src/scanner.c grammar/*.js` finds them,
   apart from the two `daml` lines in `grammar.js`).
4. `npx tree-sitter generate` and `npx tree-sitter test` must pass; then update the table above.
## Incremental parsing corrections (2026-10-20)

The scanner records a column dependency on every scan, including scans that emit no layout
token. This prevents reuse of stale layout state after batched indentation edits. Closing an
expression context also looks through whitespace to the next token: restoring `<- action`
after `(-1)` must invalidate the old expression and recover the bind pattern.

`scanner-regressions.test.mjs` replays the failing seeds (106 for `colons: signature in let`,
84 for negative expressions/bind patterns). The native smoke test checks both edit/undo
sequences through the exported API. The grammar's negative-literal conflict also fixes the
full parse of `Fpml.daml`, which is no longer a corpus exception.

## Changed ranges after error recovery (fixed in tree-sitter 0.27.3)

With tree-sitter 0.27.1 and 0.27.2, seed 987 of `cpp: newline after decl in layout with one-way if`
reports an unexpected scope change for `#endif` outside the reported changed ranges, and
unmodified tree-sitter-haskell 0.24.1 fails the same way. The trees are right: an error at
the top of the file leaves the layout scanner in a state that puts the final `#endif` inside
the instance body, and undoing the error moves it back out. The runtime misses the move:
`ts_subtree_get_changed_ranges`, after re-aligning its two iterators by depth, compares the
enclosing `declarations` nodes from the middle and declares them identical.

Until 0.27.3 a patch of ours, `runtime-patches/changed-ranges-after-realignment.patch`, fixed
that in every runtime we built (the fuzzer and `daml_ts.dll`), while the CLI's bundled runtime
kept failing this seed. tree-sitter 0.27.3 fixes it upstream ("don't trust a changed-ranges
match partway through a node"), so the patch went with the bump to that release. The native
smoke test still replays the sequence and checks that the `#endif` line is in the ranges, and
the seed passes with the CLI.

Replay in the grammar directory:
`TREE_SITTER_SEED=987 npx tree-sitter fuzz --iterations 1 -i "cpp: newline after decl in layout with one-way if"`.
PowerShell uses `$env:TREE_SITTER_SEED='987'` before the command.

## Whole nodes skipped after an edit (tree-sitter runtime, patched in what we build)

Seen once the parser stopped reading statements several ways at once (which had kept it from
reusing anything nearby, and so hid this). After an edit the runtime marks as changed every token
on the edited line and on the first line of each node whose leading whitespace starts on that
line, in practice the next line. Where one of those tokens is zero-width and changes the scanner's
state (the end of a bracket's context, the end of a layout), the old node that starts at the same
position is compared with the scanner's state before that token is lexed again: not equal, and
`ts_parser__reuse_node` then skips the node whole instead of going into it. That node is often
the rest of a block, and the nodes after it follow for the same reason. So an edit above a line
with brackets makes the parser lex to the end of the block or further: with the runtime as
released, a typed letter in a real file costs 2.6% of the tokens at the median and 8.4% at the
90th percentile, with single cases up to two thirds of a file, and half of a file that is only
`do` scripts.

The scanner can't prevent it (`newline_last` removes the most frequent case, a statement or
declaration on the next line). `runtime-patches/descend-on-scanner-state-mismatch.patch` does: the
parser goes into the node where the states differ, as it does for a node an edit touched, so only
the first token is lost and the nodes after it are compared one by one. The fuzzer and
`daml_ts.dll` are built with it. For the same 80 edits in real files: 2.4% at the median, 4.8%
at the 90th percentile, 12.8% at most, never more than without the patch; the file of scripts
2.4% instead of 49.5%. `docs/performance.md` has both counts side by side.

The CLI's runtime is the release, so `tree-sitter test`, `tree-sitter fuzz` and the scripts run
without the patch unless they are given `--native`. What checks the patched runtime: the fuzzer
(incremental parse equal to a full parse, and undo, under the sanitizers), `edit-properties.mjs
--native`, and the library's smoke test, which fails when a typed letter makes the parser lex a
tenth of a file of scripts again. That test also says when the patch can go: when it passes with
a release as it is. Upstream has the same lines on master (2026-12-21) and no report of this.

## Undo after error recovery (went with tree-sitter 0.27.3)

Until tree-sitter 0.27.3, undoing edits through a tree with errors did not always give the
original tree back: the runtime reused nodes that error recovery had produced like any other, as
long as the undone bytes lay outside them. The instance that kept turning up: an edit breaks the
last `import` line, recovery closes the `imports` block before it, and after the undo the parser
keeps that closed block and reads the restored `import` as a top-level expression. Unmodified
tree-sitter-haskell behaved the same. That is why `tree-sitter fuzz` and the fuzzer minute in
`grammar.yml` ran with fixed seeds from 2026-10-20 to 2026-12-21.

Last reproduced on 2026-12-21, with old builds only. The grammar as it was on 2026-10-26, with
its CLI 0.27.1, fails 10 of 5 000 through-error cases, all ten of the import kind. The same ten
fail with 0.27.2 and pass with 0.27.3 on the grammar as it was then, before the scanner told the
parser what a declaration is, so the release fixed it and not a change of ours. It has a dozen
corrections to node reuse, among them "don't reuse a node ended by a zero-width token in a split"
and "make nodes fragile while a finished tree competes". One of the ten, cut down to six lines, is
replayed by `scanner-regressions.test.mjs` and by the smoke test of `daml_ts.dll`.

Looked for on 2026-12-21 with 0.27.3 and today's grammar, and not found:

- `edit-properties.mjs --through-errors`: 45 000 cases with the CLI (89 545 ways back) and 45 000
  through `daml_ts.dll`, whose runtime has our patch (89 498 ways back). In the last 15 000 of
  each a text also counts as broken when the parser only made up a token to get through it, which
  the CLI's tree doesn't show and the search had passed over until then.
- Every `import` line of the six files where it was first seen, and four import lines in each of
  60 more files, broken in twelve ways and brought back by undoing and by retyping: 4 744 ways
  back with each runtime.
- `tree-sitter fuzz --iterations 100` with 600 seeds.
- The fuzzer for fifteen minutes on each of four new libFuzzer seeds (72 014 runs), with the
  patched runtime under AddressSanitizer.

So the property is a gate: `grammar.yml` runs 300 through-error cases on every push and the
nightly 3 000, and everything random in CI takes a new seed every run (the run's number, so a
failure can be run again). What stays true: while the text has errors, the incremental tree and
the tree of a full parse may differ, because recovery depends on which old nodes it finds; only
the way back to a text without errors is held to give the same tree.
A found case replays with `grammar/fuzz/out/daml-fuzzer <saved input>`; the harness prints the
edits in the format `tree-sitter parse --edits` takes.
