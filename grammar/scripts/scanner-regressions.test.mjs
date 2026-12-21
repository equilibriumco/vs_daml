import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { fileURLToPath } from 'node:url';
import { join } from 'node:path';
import { test } from 'node:test';
import { treeLines } from './edit-properties.mjs';

const grammar = fileURLToPath(new URL('../tree-sitter-daml/', import.meta.url));
const binary = join(grammar, 'node_modules', 'tree-sitter-cli',
  process.platform === 'win32' ? 'tree-sitter.exe' : 'tree-sitter');

for (const [name, seed] of [
  ['colons: signature in let', 106],
  ['negative literal: do expressions and bind patterns', 84],
]) {
  test(`scanner restores ${name} after the failing edit batch`, () => {
    const run = spawnSync(binary, ['fuzz', '--iterations', '1', '--include', name], {
      cwd: grammar,
      encoding: 'utf8',
      env: { ...process.env, TREE_SITTER_SEED: String(seed) },
    });
    const output = run.stdout + run.stderr;
    assert.ifError(run.error);
    assert.equal(run.status, 0, output);
    assert.match(output, new RegExp(name));
    // The CLI can exit zero after reporting a failed fuzz case.
    assert.doesNotMatch(output, /Incorrect|Unexpected scope change|failed fuzzing/i);
  });
}

// An open bracket typed after the last import breaks the line, and error recovery closes the
// imports before it. Until tree-sitter 0.27.3 they stayed closed when the bracket was taken out
// again: the runtime reused the nodes recovery had made. Found in a real file with Windows line
// endings and cut down to this; with 0.27.1 and 0.27.2 the second import ends up outside.
test('a bracket typed after the last import and taken out again leaves the imports as they were', () => {
  const text = 'import Daml.Script\r\nimport Utilities\r\nsetup =\r\n  script do\r\n' +
    '    [issuer, owner, newOwner] <- allocateParties ["Bank", "Me", "You"]\r\n' +
    '    -- the first one gives its coin to the second, twice\r\n';
  const work = mkdtempSync(join(tmpdir(), 'daml-undo-'));
  try {
    const file = join(work, 'imports.daml');
    writeFileSync(file, text);
    const original = treeLines([file]);
    const broken = treeLines([file, '--edits', '1,16 0  (']);
    const undone = treeLines([file, '--edits', '1,16 0  (', '--edits', '1,16 2 ']);

    // The imports end with the last of them.
    assert.match(original.join('\n'), /imports: \(imports \[0, 0\] - \[1, 16\]/);
    assert.match(broken.join('\n'), /\(ERROR/);
    assert.deepEqual(undone, original);
  } finally {
    rmSync(work, { recursive: true, force: true });
  }
});
