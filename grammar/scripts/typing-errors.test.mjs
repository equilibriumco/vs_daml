import { test } from 'node:test';
import assert from 'node:assert/strict';
import { randomGenerator, sourceFiles } from './edit-properties.mjs';
import { splitTrees, errorStats, cutAt, measure, judge, meanShare } from './typing-errors.mjs';

test('the trees of several files are told apart by the root at the left margin', () => {
  const output = [
    '(daml [0, 0] - [1, 0]',
    '  (header [0, 0] - [0, 14]))',
    'C:/tmp/b.daml\tParse:    0.76 ms\t    52 bytes/ms\t(ERROR [3, 2] - [5, 1])',
    '(ERROR [0, 0] - [2, 0]',
    '  (variable [0, 0] - [0, 1]))',
  ].join('\r\n');

  assert.deepEqual(splitTrees(output), [
    '(daml [0, 0] - [1, 0]\n  (header [0, 0] - [0, 14]))',
    '(ERROR [0, 0] - [2, 0]\n  (variable [0, 0] - [0, 1]))',
  ]);
});

test('the bytes in error are those of the outermost error nodes; missing nodes are counted', () => {
  // `g = (1 +` over two lines, then `h = 2`: the error runs from 1,2 to 3,1.
  const text = 'f = 1\ng = (1 +\n\nh = 2\n';
  const tree = [
    '(daml [0, 0] - [4, 0]',
    '  (bind [1, 0] - [3, 5]',
    '    (ERROR [1, 2] - [3, 1]',
    '      (infix [1, 5] - [3, 1]',
    '        (ERROR [1, 7] - [1, 8])',
    '        right_operand: (variable [3, 0] - [3, 1])))',
    '    match: (match [3, 2] - [3, 5]',
    '      (MISSING variable [3, 5] - [3, 5])))',
    '  (ERROR [3, 5] - [4, 0]))',
  ].join('\n');

  // From byte 8 to byte 17, and the line break at the end.
  assert.deepEqual(errorStats(tree, text), { errorBytes: 9 + 1, missing: 1 });
});

test('columns count bytes, so an error after a two-byte letter is as long as its bytes', () => {
  const text = 'x = "żółw" ??\n';

  assert.deepEqual(errorStats('(daml [0, 0] - [1, 0]\n  (ERROR [0, 14] - [0, 16]))', text), { errorBytes: 2, missing: 0 });
});

test('a tree without errors has none', () => {
  assert.deepEqual(errorStats('(daml [0, 0] - [1, 0]\n  (header [0, 0] - [0, 14]))', 'module A where\n'), { errorBytes: 0, missing: 0 });
});

test('a file is cut where typing could have stopped: inside it, never inside a character', () => {
  const text = 'a = "😀 ∀ x"\nb = 2\n';
  const rand = randomGenerator(3);
  for (let i = 0; i < 300; i++) {
    const cut = cutAt(text, rand);

    assert.ok(cut.length >= 1 && cut.length < text.length, `${cut.length}`);
    assert.ok(text.startsWith(cut));
    assert.ok(!/[\uD800-\uDBFF]$/.test(cut), 'cut inside a character');
  }
});

test('the same seed measures the same cuts', () => {
  const files = sourceFiles().slice(0, 5);
  assert.ok(files.length > 0, 'no Daml files to cut');

  const first = measure({ files, seed: 11, cases: 12 });
  const again = measure({ files, seed: 11, cases: 12 });

  assert.deepEqual(first, again);
  assert.equal(first.cases, 12);
  assert.ok(first.totalBytes > 0);
  assert.ok(first.errorBytes <= first.totalBytes);
  assert.ok(first.shareSum >= 0 && first.shareSum <= 12 * 10000);
  assert.ok(first.mostlyLost <= first.withErrors);
});

test('an average share in error five percent over the baseline fails; lower, or the same, passes', () => {
  const baseline = { seed: 1, cases: 100, files: 764, totalBytes: 50000, errorBytes: 9000, missing: 4, withErrors: 30, mostlyLost: 12, shareSum: 1000 };
  // Bytes in error may grow where a large file is concerned; the average share decides.
  const now = shareSum => ({ ...baseline, shareSum, errorBytes: 20000 });

  assert.equal(judge(now(1000), baseline).passed, true);
  assert.equal(judge(now(1050), baseline).passed, true);
  assert.equal(judge(now(1051), baseline).passed, false);
  assert.equal(judge(now(400), baseline).passed, true);
});

test('a baseline taken with other cuts or another corpus says nothing', () => {
  const baseline = { seed: 1, cases: 100, files: 764, totalBytes: 50000, errorBytes: 9000, missing: 4, withErrors: 30, mostlyLost: 12, shareSum: 1000 };

  for (const other of [{ seed: 2 }, { cases: 50 }, { files: 800 }, { totalBytes: 50001 }]) {
    const verdict = judge({ ...baseline, ...other }, baseline);

    assert.equal(verdict.passed, false, JSON.stringify(other));
    assert.match(verdict.reason, /baseline/);
  }
});

test('the average share is the sum of the pieces\' shares over their number', () => {
  // Hundredths of a percent: 4 pieces, one wholly in error and one by a quarter.
  assert.equal(meanShare({ cases: 4, shareSum: 10000 + 2500 }), '31.25%');
});
