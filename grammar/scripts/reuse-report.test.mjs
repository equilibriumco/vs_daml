import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { countLog, parserSizes, repeated, kindsOfCode, parseLog, markdown } from './reuse-report.mjs';
import { editAt, fixture, typicalEdits } from './perf.mjs';

const log = [
  'Warning: You have not configured any parser directories!',
  'new_parse',
  'process version:0, version_count:1, state:1, row:0, col:0',
  'lex_external state:2, row:0, column:0',
  "  consume character:'f'",
  'lexed_lookahead sym:variable, size:1',
  'shift state:12',
  'process version:1, version_count:2, state:12, row:0, col:2',
  'lexed_lookahead sym:=, size:1',
  'process version:0, version_count:3, state:14, row:0, col:4',
  'lexed_lookahead sym:integer, size:1',
  'reduce sym:literal, child_count:1',
  'accept',
  'done',
  'parse_after_edit',
  'process version:0, version_count:1, state:1, row:0, col:0',
  'reuse_node symbol:header',
  'process version:0, version_count:2, state:5, row:2, col:0',
  'cant_reuse_node_is_fragile tree:declarations_repeat1',
  'cant_reuse_node symbol:_token1, first_leaf_symbol:_token1',
  'reusable_node_has_different_external_scanner_state symbol:haddock',
  'cant_reuse_node_has_changes tree:_token1',
  'lexed_lookahead sym:variable, size:2',
  'reuse_node symbol:signature',
  'done',
].join('\n');

test('the log is counted parse by parse: the full parse, then one after each edit', () => {
  const [full, edit, ...rest] = countLog(log);

  assert.deepEqual(rest, []);
  assert.deepEqual(full, { kind: 'full', tokens: 3, reused: 0, fragile: 0, refused: 0, steps: 3, forkedSteps: 2 });
  assert.deepEqual(edit, { kind: 'edit', tokens: 1, reused: 2, fragile: 1, refused: 3, steps: 2, forkedSteps: 1 });
});

test('a log without a parse in it is an error, not a file that reused everything', () => {
  assert.throws(() => countLog('Error: could not load the parser'), /no parse/);
});

test('the sizes of the generated parser are read from its defines', () => {
  const source = '#define LANGUAGE_VERSION 15\n#define STATE_COUNT 17910\n#define LARGE_STATE_COUNT 3259\n#define SYMBOL_COUNT 598\n';

  assert.deepEqual(parserSizes(source), { states: 17910, largeStates: 3259, symbols: 598 });
  assert.throws(() => parserSizes('int main(void) { return 0; }'), /STATE_COUNT/);
});

test('a kind of code is its unit many times over, edited in the middle one', () => {
  const kind = { name: 'k', unit: 'f = one\n\n', at: 'one', offset: 3, insert: 'x' };

  const { text, edit } = repeated(kind, 5);

  assert.equal(text, 'module Repeated where\n\n' + 'f = one\n\n'.repeat(5));
  // The third of the five units: two lines of header, two units of two lines before it.
  assert.equal(edit, '6,7 0 x');
});

test('every kind of code parses without errors, so its counts are about reuse and not recovery', () => {
  for (const kind of kindsOfCode) {
    const { text, edit } = repeated(kind, 3);
    const run = parseLog(text, edit);

    assert.equal(run.status, 0, `${kind.name}: ${run.summary}`);
    const sections = countLog(run.log);
    assert.equal(sections.length, 2, kind.name);
    assert.ok(sections[1].tokens > 0, `${kind.name}: the edit lexed nothing again`);
  }
});

test('the report names every edit with its share of tokens lexed again', () => {
  const full = { kind: 'full', tokens: 200, reused: 0, fragile: 0, refused: 0, steps: 400, forkedSteps: 100 };
  const text = markdown({
    cli: '0.27.3',
    lines: 5050,
    fixtureRuns: [{ name: 'a letter typed', full, edit: { kind: 'edit', tokens: 50, reused: 7, fragile: 9, refused: 2, steps: 90, forkedSteps: 30 } }],
    kindRuns: [{
      name: 'scripts', full,
      edit: { kind: 'edit', tokens: 150, reused: 1, fragile: 30, refused: 0, steps: 300, forkedSteps: 200 },
      library: { kind: 'edit', tokens: 10, reused: 4, fragile: 30, refused: 5, steps: 20, forkedSteps: 0 },
    }],
    sizes: { states: 17910, largeStates: 3259, symbols: 598, parserBytes: 27857047, libraryBytes: undefined },
  });

  // The last column is the same edit through the library; here only the second run has it.
  assert.match(text, /\| a letter typed \| 50 \| 200 \| 25\.0% \| 7 \| 9 \| 2 \| not built \|/);
  assert.match(text, /\| scripts \| 150 \| 200 \| 75\.0% \| 30 \| 25\.0% \| 10 \(5\.0%\) \|/);
  assert.match(text, /100 of 400 \(25\.0%\)/);
  assert.match(text, /\| States \| 17910 \|/);
  assert.match(text, /\| `parser\.c` \| 26\.6 MiB \|/);
  assert.match(text, /\| `daml_ts\.dll` \(x64\) \| not built \|/);
});

test('a typed letter makes the parser lex only a few percent of a 5 000-line file again', () => {
  const text = readFileSync(fixture, 'utf8');
  const run = parseLog(text, editAt(text, typicalEdits[0]));
  const [full, edit] = countLog(run.log);

  assert.equal(run.status, 0, run.summary);
  // 43.7% when the parser read every statement and declaration several ways at once; 1.7% since the scanner tells it.
  assert.ok(edit.tokens < 0.05 * full.tokens, `${edit.tokens} of ${full.tokens} tokens lexed again`);
  assert.ok(full.forkedSteps < 0.05 * full.steps, `${full.forkedSteps} of ${full.steps} steps with several readings`);
});
