import { test } from 'node:test';
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { mkdtempSync, writeFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import {
  applyEdits, toCliEdit, inverseEdit, randomGenerator, randomEdits, sourceFiles, checkCases, compareTrees,
  retypeEdit, thereAndBack, nodeKind, groupFailures, checkThroughErrors, replayCommand, treeLines, reportsError, parsesWithErrors,
} from './edit-properties.mjs';

test('edits apply one after another, each to the text the one before left', () => {
  const text = 'f = 1\ng = 2\n';
  const edits = [
    { position: 10, delete: 1, insert: '37' },
    { position: 0, delete: 0, insert: 'h = 0\n' },
  ];

  assert.equal(applyEdits(text, edits), 'h = 0\nf = 1\ng = 37\n');
});

test('an edit is given to the CLI as row, byte column, byte count and text', () => {
  const text = 'x = "żółw"\ny = 1\n';

  // After the four letters of "żółw", three of them two bytes long.
  assert.equal(toCliEdit(text, { position: 9, delete: 1, insert: 'X' }), '0,12 1 X');
  assert.equal(toCliEdit(text, { position: 5, delete: 2, insert: '' }), '0,5 4 ');
  assert.equal(toCliEdit(text, { position: 15, delete: 0, insert: '\n  ' }), '1,4 0 \n  ');
});

test('an edit at the very start is on row 0, also when the text starts with a line break', () => {
  assert.equal(toCliEdit('\nf = 1\n', { position: 0, delete: 1, insert: '' }), '0,0 1 ');
  assert.equal(toCliEdit('\nf = 1\n', { position: 1, delete: 0, insert: 'g' }), '1,0 0 g');
});

test('the generator gives the same edits for the same seed', () => {
  const text = 'template T\n  with\n    p : Party\n  where\n    signatory p\n';
  const first = randomEdits(text, randomGenerator(42));
  const again = randomEdits(text, randomGenerator(42));

  assert.deepEqual(first, again);
  assert.ok(first.length >= 1 && first.length <= 3);
});

test('generated edits stay inside the text and never split a character', () => {
  const text = 'a = "😀 ∀ x"\nb = 2\n';
  const rand = randomGenerator(7);
  for (let i = 0; i < 500; i++) {
    let current = text;
    for (const edit of randomEdits(current, rand)) {
      assert.ok(edit.position >= 0 && edit.position + edit.delete <= current.length, JSON.stringify(edit));
      const after = applyEdits(current, [edit]);
      assert.ok(!/[\uD800-\uDBFF](?![\uDC00-\uDFFF])|(?<![\uD800-\uDBFF])[\uDC00-\uDFFF]/.test(after), `split a character: ${JSON.stringify(edit)}`);
      current = after;
    }
  }
});

test('an edit and its inverse give the text back', () => {
  const text = 'f = 1\ng = 2\n';
  const edit = { position: 4, delete: 3, insert: 'x\n  y' };
  const edited = applyEdits(text, [edit]);

  assert.equal(applyEdits(edited, [inverseEdit(text, edit)]), text);
});

// The edited text of the case that shows the inherited layout behaviour: inserting `il` at 1,7 and
// parsing incrementally ends the `case` block at the end of line 2, a parse from scratch only
// before `where`.
const caseBeforeWhere = 'f xs ys = case (xs, ys) of\n  ([], il[]) -> []\n  (_, _) -> xs\n  where\n    g = 1\n';

test('a node may end elsewhere when only whitespace lies between the two ends', () => {
  const incremental = '(daml [0, 0] - [5, 0]\n  match: (match [0, 8] - [2, 14]\n    expression: (case [0, 10] - [2, 14]';
  const full = '(daml [0, 0] - [5, 0]\n  match: (match [0, 8] - [3, 2]\n    expression: (case [0, 10] - [3, 2]';

  assert.deepEqual(compareTrees(incremental, full, caseBeforeWhere), { same: true, tolerated: true });
  assert.deepEqual(compareTrees(full, full, caseBeforeWhere), { same: true, tolerated: false });
});

test('anything but whitespace between the ends, or another start, kind, field or nesting, is a difference', () => {
  const tree = end => `(daml [0, 0] - [5, 0]\n  match: (match [0, 8] - ${end})`;
  const differs = (first, second) => assert.equal(compareTrees(first, second, caseBeforeWhere).same, false, `${first}\n${second}`);

  // Two characters of `where` lie between [3, 2] and [3, 4].
  differs(tree('[2, 14]'), tree('[3, 4]'));
  differs(tree('[3, 2]'), '(daml [0, 0] - [5, 0]\n  match: (match [0, 9] - [3, 2])');
  differs(tree('[3, 2]'), '(daml [0, 0] - [5, 0]\n  match: (case [0, 8] - [3, 2])');
  differs(tree('[3, 2]'), '(daml [0, 0] - [5, 0]\n  body: (match [0, 8] - [3, 2])');
  differs(tree('[3, 2]'), '(daml [0, 0] - [5, 0]\n  match: (match [0, 8] - [3, 2]))');
  differs(tree('[3, 2]'), `${tree('[3, 2]')}\n  (variable [4, 4] - [4, 5])`);
});

test('the columns of a range count bytes', () => {
  // `x = "żółw"` takes 13 bytes, three of the letters two each; two spaces follow.
  const text = 'x = "żółw"  \ny\n';
  const node = end => `(string [0, 4] - ${end})`;

  assert.equal(compareTrees(node('[0, 13]'), node('[0, 15]'), text).same, true);
  assert.equal(compareTrees(node('[0, 12]'), node('[0, 15]'), text).same, false);
});

test('after random edits, an incremental parse gives what a full parse gives, and undoing them the original', () => {
  const files = sourceFiles();
  assert.ok(files.length > 0, 'no Daml files to edit');

  const { failures, exact } = checkCases({ files, seed: 20261014, cases: 40 });

  assert.deepEqual(failures, []);
  assert.ok(exact > 0, 'no case left the text without errors, so nothing was compared exactly');
});

test('retyping puts the original lines back over the lines that differ', () => {
  const text = 'a = 1\nb = (2 + 3)\nc = 4\n';
  // The closing parenthesis of line 1 becomes a line break and an opening one.
  const broken = applyEdits(text, [{ position: 16, delete: 1, insert: '\n  (' }]);

  const retype = retypeEdit(text, broken);

  assert.deepEqual(retype, { position: 6, delete: 'b = (2 + 3\n  (\n'.length, insert: 'b = (2 + 3)\n' });
  assert.equal(applyEdits(broken, [retype]), text);
});

test('retyping spans from the first line that differs to the last', () => {
  const text = 'a = 1\nb = 2\nc = 3\nd = 4\n';
  const broken = applyEdits(text, [{ position: 4, delete: 1, insert: '(' }, { position: 16, delete: 1, insert: ')' }]);

  assert.deepEqual(retypeEdit(text, broken), { position: 0, delete: 18, insert: 'a = 1\nb = 2\nc = 3\n' });
});

test('retyping gives the text back whatever the edits were', () => {
  const text = 'template T\n  with\n    p : Party\n  where\n    signatory p\n\nf = "😀"';
  const rand = randomGenerator(5);
  for (let i = 0; i < 500; i++) {
    const edits = randomEdits(text, rand);
    const broken = applyEdits(text, edits);

    assert.equal(applyEdits(broken, [retypeEdit(text, broken)]), text, JSON.stringify(edits));
  }
});

test('edits are undone one by one, the last first, each where the one before left the text', () => {
  const text = 'f = 1\ng = 2\n';
  const edits = [{ position: 10, delete: 1, insert: '37' }, { position: 0, delete: 0, insert: 'h = 0\n' }];

  assert.deepEqual(thereAndBack(text, edits), {
    forward: ['1,4 1 37', '0,0 0 h = 0\n'],
    undo: ['0,0 6 ', '1,4 2 2'],
    edited: 'h = 0\nf = 1\ng = 37\n',
  });
});

test('the kind of a printed node is read without its field, range and indentation', () => {
  assert.equal(nodeKind('  declarations: (declarations [2, 0] - [4, 0]'), 'declarations');
  assert.equal(nodeKind('    (ERROR [3, 2] - [5, 1]'), 'ERROR');
  assert.equal(nodeKind('      (MISSING variable [3, 5] - [3, 5])))'), 'MISSING variable');
  assert.equal(nodeKind(undefined), 'nothing');
});

test('failures are grouped by the node expected and the node found in its place, most frequent first', () => {
  const failure = (expected, found, file) => ({ file, expected: `  (${expected} [1, 0] - [2, 0]`, found: found && `  (${found} [1, 0] - [1, 9]` });

  const groups = groupFailures([
    failure('import', 'top_splice', 'a.daml'),
    failure('bind', 'function', 'b.daml'),
    failure('import', 'top_splice', 'c.daml'),
    failure('declarations', undefined, 'd.daml'),
  ]);

  assert.deepEqual(groups.map(g => [g.expected, g.found, g.count, g.example.file]), [
    ['import', 'top_splice', 2, 'a.daml'],
    ['bind', 'function', 1, 'b.daml'],
    ['declarations', 'nothing', 1, 'd.daml'],
  ]);
});

test('a text is broken when the CLI names an error after the tree, also one the tree does not show', () => {
  const tree = '(daml [0, 0] - [2, 0]\n  (variable [1, 0] - [1, 1]))\n';

  assert.equal(reportsError(tree), false);
  assert.equal(reportsError(tree + 'a.daml\tParse:    0.21 ms\t   162 bytes/ms\n'), false);
  assert.equal(reportsError(tree + 'a.daml\tParse:    0.22 ms\t   150 bytes/ms\t(ERROR [2, 0] - [3, 8])\n'), true);
  // A made-up token with no name of its own is in no line of the tree.
  assert.equal(reportsError(tree + 'a.daml\tParse:    0.27 ms\t   670 bytes/ms\t(MISSING ";" [2, 2] - [2, 2])\r\n'), true);
});

test('a text the parser gets through only by making up a token counts as broken', () => {
  const work = mkdtempSync(join(tmpdir(), 'daml-made-up-'));
  try {
    const file = join(work, 'unfinished.daml');
    writeFileSync(file, 'import A\nimport B\n  f do\n    x <- g\n');

    // The printed tree has no sign of the layout end the parser made up after the imports.
    assert.doesNotMatch(treeLines([file]).join('\n'), /ERROR|MISSING/);
    assert.equal(parsesWithErrors([file]), true);
  } finally {
    rmSync(work, { recursive: true, force: true });
  }
});

test('every case sent through an error had one, and came back both by undoing and by retyping', () => {
  const files = sourceFiles();
  assert.ok(files.length > 0, 'no Daml files to edit');

  const { cases, ways, tooLong, failures } = checkThroughErrors({ files, seed: 20261220, cases: 6 });

  assert.equal(cases, 6);
  // Undone and retyped, but for the retypings that don't fit on a command line.
  assert.equal(ways + tooLong, 12);
  assert.ok(ways >= 6);
  // What fails here is the limitation being measured; a failure must say how to run it again.
  for (const failure of failures) {
    assert.ok(failure.file && failure.broke.length > 0 && failure.back.length > 0 && ['undo', 'retype'].includes(failure.way), JSON.stringify(failure));
  }
});

test('a copied replay command preserves multiline edits, quotes and shell metacharacters', () => {
  const work = mkdtempSync(join(tmpdir(), 'daml-replay-'));
  try {
    const file = join(work, "a 'quoted' $name `echo` & ż.daml");
    const text = 'f = 1\ng = 2\n';
    writeFileSync(file, text);
    const inserted = '-- "quotes" \'single\' `backticks` $name $(echo) \\path ż 😀\r\n-- next line\n';
    const { forward, undo, edited } = thereAndBack(text, [{ position: 0, delete: 0, insert: inserted }]);
    const full = join(work, 'full.daml');
    writeFileSync(full, edited);
    for (const back of [[], undo, [toCliEdit(edited, retypeEdit(text, edited))]]) {
      const command = replayCommand({ file, broke: forward, back });
      const run = spawnSync(process.platform === 'win32' ? 'powershell.exe' : '/bin/sh',
        process.platform === 'win32' ? ['-NoProfile', '-NonInteractive', '-Command', command] : ['-c', command],
        { cwd: fileURLToPath(new URL('../../', import.meta.url)), encoding: 'utf8' });
      assert.ifError(run.error);
      assert.equal(run.status, 0, run.stderr || run.stdout);
      const lines = run.stdout.split(/\r?\n/).filter(line => /^\s*([a-z_]+: )?\(/.test(line)).map(line => line.trimEnd());
      assert.deepEqual(lines, treeLines([back.length ? file : full]));
    }
  } finally {
    rmSync(work, { recursive: true, force: true });
  }
});
