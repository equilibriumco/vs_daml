import { test } from 'node:test';
import assert from 'node:assert/strict';
import { existsSync } from 'node:fs';
import { cli, nativeParser, chosenParser, parserName } from './parsers.mjs';

test('a script parses with the CLI unless it is asked for the library', () => {
  assert.equal(chosenParser(['node', 'perf.mjs', '--runs', '3']), cli);
  assert.match(cli, /tree-sitter(\.exe)?$/);
});

test('--native picks the tool built with the library, and says how to build it when it is not there', () => {
  const argv = ['node', 'perf.mjs', '--native'];

  if (existsSync(nativeParser)) {
    assert.equal(chosenParser(argv), nativeParser);
  } else {
    assert.throws(() => chosenParser(argv), /native\/build\.ps1/);
  }
  assert.match(nativeParser, /daml_parse\.exe$/);
});

test('a report says which of the two parsed', () => {
  assert.equal(parserName(cli), 'the tree-sitter CLI');
  assert.equal(parserName(nativeParser), 'daml_ts.dll');
});
