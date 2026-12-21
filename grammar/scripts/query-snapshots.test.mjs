import { test } from 'node:test';
import assert from 'node:assert/strict';
import { existsSync, readFileSync } from 'node:fs';
import { parseCaptures, formatCaptures, fixtures, runQuery, patternsSetting, indentLevels, indentProperties, formatLevels, snapshot } from './query-snapshots.mjs';

test('captures are read from both shapes the CLI prints', () => {
  const output = [
    'C:/work/Main.daml',
    '  pattern: 0',
    '    capture: fold, start: (2, 0), end: (5, 0)',
    '  pattern: 1',
    '    capture: 0 - fold, start: (6, 6), end: (6, 11), text: `y = x`',
  ].join('\n');

  assert.deepEqual(parseCaptures(output), [
    { name: 'fold', pattern: 0, start: { row: 2, column: 0 }, end: { row: 5, column: 0 } },
    { name: 'fold', pattern: 1, start: { row: 6, column: 6 }, end: { row: 6, column: 11 } },
  ]);
});

test('a snapshot line names the capture, its range and the text it starts with, in source order', () => {
  const source = 'module Main where\n\nimport DA.List\nimport DA.Map\n';
  const captures = [
    { name: 'fold', start: { row: 3, column: 0 }, end: { row: 3, column: 13 } },
    { name: 'fold', start: { row: 2, column: 0 }, end: { row: 4, column: 0 } },
  ];

  assert.equal(formatCaptures(captures, source), [
    '@fold 3:1-5:1 import DA.List',
    '@fold 4:1-4:14 import DA.Map',
    '',
  ].join('\n'));
});

for (const fixture of fixtures()) {
  test(`${fixture.query}: ${fixture.name} matches its snapshot`, () => {
    assert.ok(existsSync(fixture.expected), `no snapshot; run node grammar/scripts/query-snapshots.mjs --update and review it`);
    const actual = snapshot(fixture);
    assert.equal(actual, readFileSync(fixture.expected, 'utf8').replace(/\r\n/g, '\n'));
  });
}

test('the patterns that set a property are found by their place in the query', () => {
  const query = [
    '; a comment with (brackets) and a "quote',
    '[(a) (b)] @indent.begin',
    '((c) @indent.begin',
    '  (#set! indent.start_at_same_line))',
    '(d "(" @x)',
    '((e) @indent.begin (#set! indent.start_at_same_line))',
  ].join('\n');

  assert.deepEqual([...patternsSetting(query, 'indent.start_at_same_line')], [1, 3]);
});

test('a line is one level in for every block around it that starts on an earlier line', () => {
  const source = 'a\n  b\n    c\n\n  d e\nf\n';
  const begin = (pattern, startRow, startColumn, endRow, endColumn) =>
    ({ name: 'indent.begin', pattern, start: { row: startRow, column: startColumn }, end: { row: endRow, column: endColumn } });
  const captures = [
    begin(0, 0, 0, 4, 5),
    // Starts on the line of `b`: counts for `c`, and for `b` itself only when its pattern says so.
    begin(1, 1, 2, 2, 5),
    // A second block starting on that line counts no more than the first.
    begin(0, 1, 2, 2, 5),
    // A block of one line gives no level.
    begin(0, 4, 2, 4, 5),
  ];

  assert.deepEqual(indentLevels(captures, source), [0, 1, 2, undefined, 1, 0]);
  assert.deepEqual(indentLevels(captures, source, { sameLine: new Set([1]) }), [0, 2, 2, undefined, 1, 0]);
});

test('a block of one line counts when its pattern says so, and a comment keeps its indentation', () => {
  const source = 'a\n  b\n  -- c\n';
  const captures = [
    { name: 'indent.begin', pattern: 0, start: { row: 0, column: 0 }, end: { row: 2, column: 6 } },
    { name: 'indent.begin', pattern: 1, start: { row: 1, column: 2 }, end: { row: 1, column: 3 } },
    { name: 'indent.auto', pattern: 2, start: { row: 2, column: 2 }, end: { row: 2, column: 6 } },
  ];
  const sameLine = new Set([1]);

  assert.deepEqual(indentLevels(captures, source, { sameLine }), [0, 1, undefined]);
  assert.deepEqual(indentLevels(captures, source, { sameLine, immediate: new Set([1]) }), [0, 2, undefined]);
});

test('the levels are listed line by line, with a mark where the line is written at another level', () => {
  assert.equal(formatLevels([0, 1, undefined, 1], 'a\n  b\n\n    c\n'), [
    '  1 0  a',
    '  2 1    b',
    '  4 1!     c',
    '',
  ].join('\n'));
});

test("a template's fields and its body are two levels in, a choice's fields four", () => {
  const fixture = fixtures().find(f => f.query === 'indents');
  const source = readFileSync(fixture.source, 'utf8').replace(/\r\n/g, '\n');
  const lines = source.split('\n');
  const levels = indentLevels(runQuery('indents', fixture.source), source, indentProperties(fixture.queryFile));
  const levelOf = text => levels[lines.findIndex(l => l.trim() === text)];

  assert.equal(levelOf('with'), 1);
  assert.equal(levelOf('owner : Party'), 2);
  assert.equal(levelOf('where'), 1);
  assert.equal(levelOf('signatory owner'), 2);
  assert.equal(levelOf('choice Split : ()'), 2);
  assert.equal(levelOf('part : Decimal'), 4);
  assert.equal(levelOf('controller owner'), 3);
  assert.equal(levelOf('let rest = amount - part'), 4);
  // An exception has the same shape, and so has a function's `where`.
  assert.equal(levelOf('why : Text'), 2);
  assert.equal(levelOf('message why'), 2);
  assert.equal(levelOf('go [] = 0'), 2);
});

test('every query without a CLI test of its own has fixtures', () => {
  const queries = new Set(fixtures().map(f => f.query));
  assert.ok(queries.has('folds'), 'folds');
  assert.ok(queries.has('indents'), 'indents');
});
