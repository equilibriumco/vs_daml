// Properties of incremental parsing, after random edits to real Daml files (the real-world corpus
// when it has been collected, this repository's samples otherwise): deletions, copied pieces of the
// file, line breaks with indentation and Daml's own words, one to three at a time. `tree-sitter
// parse --edits` applies them to the old tree and parses again.
//
// - When the edited text parses without errors, the incremental tree is the tree a parse from
//   scratch gives, positions included.
// - Undoing the edits, also incrementally, gives back the tree of the original file (when that one
//   parses without errors).
//
// One difference is let through: a node may end elsewhere when only whitespace lies between the
// two ends. The layout scanner inherited from tree-sitter-haskell ends a block before or after the
// line break and indentation that follow it depending on which old subtrees get reused (a `case`
// with a `where` after its alternatives shows it, in unmodified tree-sitter-haskell too). The
// fuzzer harness allows the same; such comparisons are counted.
//
// Where an edit leaves errors, the trees may differ: error recovery depends on which old subtrees
// the parser reuses, and tree-sitter doesn't promise the same recovery both ways (its own fuzzer
// checks only the undo). Those cases are counted, and must still produce a tree.
//
//   node grammar/scripts/edit-properties.mjs [--cases N] [--seed S]    exit code 1 on a mismatch
//
// With --through-errors every case goes through a text with errors, which is where an editor
// spends its time: one to three random edits that leave the file broken, then the way back, once
// by undoing them one by one and once by typing the touched lines again. Both must give the tree
// of the original file. A text is broken also when the parser only made up a token to get through
// it (a closing bracket, the end of a layout), which the printed tree doesn't show. The failures
// are grouped by the node that was expected and the one found in its place.
//
//   node grammar/scripts/edit-properties.mjs --through-errors [--cases N] [--seed S]
// Failure examples print a --replay command to run from the repository root. Its base64url
// payload keeps paths, quotes and multiline edits out of shell syntax.
//
// With --native everything is parsed by daml_ts.dll instead of the CLI (parsers.mjs): the library
// an editor loads, whose runtime carries our patches.
import { spawnSync } from 'node:child_process';
import { existsSync, readFileSync, writeFileSync, mkdtempSync, readdirSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { chosenParser, nativeParser, parserName } from './parsers.mjs';

const here = dirname(fileURLToPath(import.meta.url));
const repoRoot = join(here, '..', '..');
const packageDir = join(here, '..', 'tree-sitter-daml');
const corpusDir = join(here, '..', 'test', 'real-world');
const binary = chosenParser();

/** A small seeded generator (mulberry32), so a failing case can be run again. */
export function randomGenerator(seed) {
  let a = seed >>> 0;
  return () => {
    a = (a + 0x6D2B79F5) >>> 0;
    let t = a;
    t = Math.imul(t ^ (t >>> 15), t | 1);
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

/** Applies { position, delete, insert } edits in order, each to the result of the one before. */
export function applyEdits(text, edits) {
  let result = text;
  for (const { position, delete: count, insert } of edits) {
    result = result.slice(0, position) + insert + result.slice(position + count);
  }
  return result;
}

const utf8Length = text => Buffer.byteLength(text, 'utf8');

// Where the line holding `position` starts. At position 0 there is nothing before to search:
// lastIndexOf would look at the first character and find a line break that comes after.
const lineStartOf = (text, position) => (position === 0 ? 0 : text.lastIndexOf('\n', position - 1) + 1);

/** An edit as `tree-sitter parse --edits` takes it: row,column delete insert, in bytes. */
export function toCliEdit(text, { position, delete: count, insert }) {
  const lineStart = lineStartOf(text, position);
  const row = text.slice(0, lineStart).split('\n').length - 1;
  const column = utf8Length(text.slice(lineStart, position));
  return `${row},${column} ${utf8Length(text.slice(position, position + count))} ${insert}`;
}

const dafmlWords = ['with', 'where', 'do', '->', '(', ')', ' ', 'choice', 'template', ':', '=', '..', 'controller', ',', 'signatory', 'interface', '"', '--', '{-', '-}'];

/** Moves an index off the second half of a surrogate pair, so no character is split. */
export const onBoundary =(text, i) => (i > 0 && i < text.length && /[\uDC00-\uDFFF]/.test(text[i]) ? i - 1 : i);

/** One to three random edits for `text`, each placed in the text the ones before leave. */
export function randomEdits(text, rand) {
  const pick = n => Math.floor(rand() * n);
  const edits = [];
  let current = text;
  const count = 1 + pick(3);
  for (let i = 0; i < count; i++) {
    const position = onBoundary(current, pick(current.length + 1));
    const kind = pick(4);
    let remove = 0;
    let insert = '';
    if (kind === 0) {
      remove = Math.min(1 + pick(20), current.length - position);
    } else if (kind === 1) {
      const from = onBoundary(current, pick(current.length + 1));
      insert = current.slice(from, onBoundary(current, Math.min(current.length, from + 1 + pick(20))));
    } else if (kind === 2) {
      insert = '\n' + ' '.repeat(pick(9));
    } else {
      remove = Math.min(pick(10), current.length - position);
      insert = dafmlWords[pick(dafmlWords.length)];
    }
    remove = onBoundary(current, position + remove) - position;
    const edit = { position, delete: Math.max(0, remove), insert };
    edits.push(edit);
    current = applyEdits(current, [edit]);
  }
  return edits;
}

/** The Daml files to edit: the real-world corpus when it is there, the samples otherwise. */
export function sourceFiles() {
  const manifest = join(corpusDir, 'manifest.json');
  if (existsSync(manifest)) {
    return JSON.parse(readFileSync(manifest, 'utf8')).entries.map(e => join(corpusDir, e.path));
  }
  const found = [];
  const walk = dir => {
    for (const entry of readdirSync(dir, { withFileTypes: true })) {
      if (entry.isDirectory() && entry.name !== '.daml') walk(join(dir, entry.name));
      else if (entry.isFile() && entry.name.endsWith('.daml')) found.push(join(dir, entry.name));
    }
  };
  walk(join(repoRoot, 'samples'));
  return found.sort();
}

// A line of a printed tree: indentation, maybe a field name, then a node. Other lines name the
// file or time the edit, and differ between the two runs.
const treeLine = /^\s*([a-z_]+: )?\(/;

function printed(args) {
  const run = spawnSync(binary, ['parse', ...args], { cwd: packageDir, encoding: 'utf8', maxBuffer: 1 << 28 });
  if (run.status === null || run.error) {
    throw new Error(`tree-sitter parse failed: ${run.error ?? run.signal}`);
  }
  return run.stdout;
}

/** The lines of the trees `tree-sitter parse` prints for `args`, without what it says around them. */
export function treeLines(args) {
  return printed(args).split(/\r?\n/).filter(l => treeLine.test(l)).map(l => l.trimEnd());
}

// After the tree the CLI names the first error, or the first token the parser made up to get past
// one. A made-up token with no name of its own (a closing bracket, the end of a layout) is in no
// line of the printed tree, so this note is the only sign of it.
const errorNote = /\t\((?:ERROR|MISSING)\b[^\n]*\)\s*$/m;

/** Whether what `tree-sitter parse` printed says the text has an error, shown in the tree or not. */
export const reportsError = output => errorNote.test(output);

/** Whether the text `tree-sitter parse` ends up with for `args` has an error. */
export const parsesWithErrors = args => reportsError(printed(args));

// The tree the CLI prints.
const tree = args => treeLines(args).join('\n');

/** The edit that takes `edit`'s result back to the text it was applied to. */
export function inverseEdit(text, { position, delete: count, insert }) {
  return { position, delete: insert.length, insert: text.slice(position, position + count) };
}

/**
 * The one edit that takes `edited` back to `text` the way someone retyping would: the lines that
 * differ, from the first to the last, are replaced by the lines that were there.
 */
export function retypeEdit(text, edited) {
  let same = 0;
  while (same < text.length && same < edited.length && text[same] === edited[same]) same++;
  let tail = 0;
  while (tail < text.length - same && tail < edited.length - same && text[text.length - 1 - tail] === edited[edited.length - 1 - tail]) tail++;
  const start = lineStartOf(text, same);
  // What follows the last difference is the same in both texts, so both ends stop at the same
  // line break.
  const lineBreak = text.indexOf('\n', text.length - tail);
  const rest = lineBreak < 0 ? 0 : text.length - lineBreak - 1;
  return { position: start, delete: edited.length - rest - start, insert: text.slice(start, text.length - rest) };
}

/**
 * `edits` applied to `text` one after another, as the CLI takes them, the text they leave, and the
 * CLI edits that undo them one by one, the last first.
 */
export function thereAndBack(text, edits) {
  const forward = [];
  const backward = [];
  let current = text;
  for (const edit of edits) {
    forward.push(toCliEdit(current, edit));
    const inverse = inverseEdit(current, edit);
    current = applyEdits(current, [edit]);
    backward.unshift({ edit: inverse, before: current });
  }
  // The inverses apply to the text each one finds; replay them to check they do.
  if (applyEdits(current, backward.map(b => b.edit)) !== text) {
    throw new Error("undoing the edits doesn't give the original back");
  }
  let before = current;
  const undo = [];
  for (const { edit } of backward) {
    undo.push(toCliEdit(before, edit));
    before = applyEdits(before, [edit]);
  }
  return { forward, undo, edited: current };
}

const hasErrors = sexp => /\((ERROR|MISSING)\b/.test(sexp);

// A printed node: what comes before its range (indentation, field, kind), the range as rows and
// byte columns, and the parentheses closing it and its parents.
const nodeLine = /^(.*?)\[(\d+), (\d+)\] - \[(\d+), (\d+)\](.*)$/;
const whitespace = new Set([0x20, 0x09, 0x0a, 0x0d]);

/**
 * Compares two printed trees of `text`, line by line. A node may end at a different place when
 * only whitespace lies between the two ends; everything else must match. Returns whether they are
 * the same and whether that took the allowance, or the first two lines that differ.
 */
export function compareTrees(first, second, text) {
  if (first === second) return { same: true, tolerated: false };
  const a = first.split('\n');
  const b = second.split('\n');
  const bytes = Buffer.from(text, 'utf8');
  const lineStarts = [0];
  bytes.forEach((byte, i) => byte === 0x0a && lineStarts.push(i + 1));
  const offset = (row, column) => (lineStarts[row] ?? bytes.length) + Number(column);
  const blank = (x, y) => {
    for (let i = Math.min(x, y); i < Math.max(x, y); i++) if (!whitespace.has(bytes[i])) return false;
    return true;
  };
  for (let k = 0; k < Math.max(a.length, b.length); k++) {
    if (a[k] === b[k]) continue;
    const p = nodeLine.exec(a[k] ?? '');
    const q = nodeLine.exec(b[k] ?? '');
    const onlyEndsDiffer = p && q && p[1] === q[1] && p[2] === q[2] && p[3] === q[3] && p[6] === q[6];
    if (!onlyEndsDiffer || !blank(offset(p[4], p[5]), offset(q[4], q[5]))) {
      return { same: false, first: a[k], second: b[k] };
    }
  }
  return { same: true, tolerated: true };
}

/**
 * Runs `cases` random cases over `files` from `seed`. Returns the failures, each with what is
 * needed to run it again, how many cases left errors in the edited text (checked for a tree only)
 * and how many were compared exactly, and how many comparisons passed only because node ends may
 * differ by whitespace.
 */
export function checkCases({ files, seed, cases }) {
  const rand = randomGenerator(seed);
  const work = mkdtempSync(join(tmpdir(), 'daml-edits-'));
  const failures = [];
  let exact = 0;
  let withErrors = 0;
  let tolerated = 0;
  const originals = new Map();
  try {
    for (let i = 0; i < cases; i++) {
      const file = files[Math.floor(rand() * files.length)];
      const text = readFileSync(file, 'utf8');
      const { forward, undo, edited: current } = thereAndBack(text, randomEdits(text, rand));

      const edited = join(work, 'edited.daml');
      writeFileSync(edited, current);
      const incremental = tree([file, ...forward.flatMap(e => ['--edits', e])]);
      const full = tree([edited]);
      const report = extra => failures.push({ case: i, seed, file, edits: forward, ...extra });
      // Two empty outputs would compare equal; a run that printed no tree is a failure of its own.
      if (!incremental || !full) {
        report({ problem: 'no tree', incremental: Boolean(incremental), full: Boolean(full) });
        continue;
      }
      if (hasErrors(full)) {
        withErrors++;
      } else {
        exact++;
        const result = compareTrees(incremental, full, current);
        if (result.tolerated) tolerated++;
        if (!result.same) report({ problem: 'incremental differs from full', incremental: result.first, full: result.second });
      }

      if (!originals.has(file)) originals.set(file, tree([file]));
      const original = originals.get(file);
      if (!hasErrors(original)) {
        const undone = tree([file, ...forward.flatMap(e => ['--edits', e]), ...undo.flatMap(e => ['--edits', e])]);
        const result = compareTrees(undone, original, text);
        if (result.tolerated) tolerated++;
        if (!result.same) report({ problem: 'undoing the edits differs from the original', undo, undone: result.first, original: result.second });
      }
    }
  } finally {
    rmSync(work, { recursive: true, force: true });
  }
  return { failures, exact, withErrors, tolerated };
}

/** The kind of the node a line of a printed tree shows, or `nothing` where a tree has no such line. */
export function nodeKind(line) {
  return /\(((?:MISSING )?[^\s()[\]]+)/.exec(line ?? '')?.[1] ?? 'nothing';
}

/**
 * Failures by the node that was expected and the node found in its place, the most frequent pair
 * first, each with the first failure that showed it.
 */
export function groupFailures(failures) {
  const groups = new Map();
  for (const failure of failures) {
    const expected = nodeKind(failure.expected);
    const found = nodeKind(failure.found);
    const key = `${expected}\n${found}`;
    const group = groups.get(key) ?? { expected, found, count: 0, example: failure };
    group.count++;
    groups.set(key, group);
  }
  return [...groups.values()].sort((a, b) => b.count - a.count);
}

/** A command that passes the failure's exact edits to tree-sitter without shell quoting. */
export function replayCommand({ file, broke, back }) {
  const payload = Buffer.from(JSON.stringify({ file, edits: [...broke, ...back] })).toString('base64url');
  return `node grammar/scripts/edit-properties.mjs --replay ${payload}${binary === nativeParser ? ' --native' : ''}`;
}

/**
 * Runs `cases` cases over `files` from `seed`, each through a text with errors: one to three edits
 * that break a file which parsed without errors, then back to the original, by undoing them one by
 * one and by typing the touched lines again. Returns the cases run, the ways back compared (two a
 * case, less the retypings left out), how many of those passed only because node ends may differ
 * by whitespace, and the failures.
 */
export function checkThroughErrors({ files, seed, cases, attempts = 20, maxRetype = 20000 }) {
  const rand = randomGenerator(seed);
  const work = mkdtempSync(join(tmpdir(), 'daml-edits-'));
  const edited = join(work, 'edited.daml');
  const failures = [];
  const originals = new Map();
  let done = 0;
  let ways = 0;
  let tolerated = 0;
  let unbroken = 0;
  let tooLong = 0;
  try {
    while (done < cases) {
      // A file with errors of its own, or one no edit breaks, has nothing to go back to.
      if (unbroken > 50 + cases * 5) {
        throw new Error(`no edit left errors in ${unbroken} files; are there files that parse without errors?`);
      }
      const file = files[Math.floor(rand() * files.length)];
      const text = readFileSync(file, 'utf8');
      // No tree is kept for a file with errors of its own, shown in its tree or not.
      if (!originals.has(file)) originals.set(file, parsesWithErrors([file]) ? '' : tree([file]));
      const original = originals.get(file);
      let there;
      for (let i = 0; i < attempts && !there && original; i++) {
        const candidate = thereAndBack(text, randomEdits(text, rand));
        writeFileSync(edited, candidate.edited);
        if (parsesWithErrors([edited])) there = candidate;
      }
      if (!there) {
        unbroken++;
        continue;
      }
      const retype = retypeEdit(text, there.edited);
      if (applyEdits(there.edited, [retype]) !== text) {
        throw new Error(`retyping case ${done} doesn't give the original back`);
      }
      for (const [way, back] of [['undo', there.undo], ['retype', [toCliEdit(there.edited, retype)]]]) {
        // Edits far apart are retyped with all the lines between them, and the edit goes to the
        // CLI on its command line, which Windows ends at 32 767 characters.
        if (way === 'retype' && retype.insert.length > maxRetype) {
          tooLong++;
          continue;
        }
        const result = compareTrees(tree([file, ...[...there.forward, ...back].flatMap(e => ['--edits', e])]), original, text);
        ways++;
        if (result.tolerated) tolerated++;
        if (!result.same) failures.push({ case: done, seed, file, way, broke: there.forward, back, expected: result.second, found: result.first });
      }
      done++;
    }
  } finally {
    rmSync(work, { recursive: true, force: true });
  }
  return { cases: done, ways, tooLong, tolerated, failures };
}

function main() {
  const replayIndex = process.argv.indexOf('--replay');
  if (replayIndex > 0) {
    const { file, edits } = JSON.parse(Buffer.from(process.argv[replayIndex + 1], 'base64url').toString('utf8'));
    const run = spawnSync(binary, ['parse', file, ...edits.flatMap(edit => ['--edits', edit])], {
      cwd: packageDir, stdio: 'inherit',
    });
    if (run.error) throw run.error;
    process.exitCode = run.status ?? 1;
    return;
  }
  const arg = name => {
    const i = process.argv.indexOf(name);
    return i > 0 ? Number(process.argv[i + 1]) : undefined;
  };
  const files = sourceFiles();
  const seed = arg('--seed') ?? Math.floor(Math.random() * 2 ** 31);
  const cases = arg('--cases') ?? 200;
  let failures;
  if (process.argv.includes('--through-errors')) {
    const result = checkThroughErrors({ files, seed, cases });
    failures = result.failures;
    console.log(`${result.cases} cases through a text with errors over ${files.length} files, parsed by ${parserName(binary)}, seed ${seed}: ${result.ways} ways back compared ` +
      `(${result.tooLong} retyping(s) too long for a command line left out), ${result.tolerated} with node ends apart by whitespace only; ${failures.length} failure(s)`);
    for (const group of groupFailures(failures)) {
      const { way } = group.example;
      console.log(`  ${String(group.count).padStart(4)}  expected ${group.expected}, found ${group.found}   e.g. by ${way}: ${replayCommand(group.example)}`);
    }
  } else {
    const result = checkCases({ files, seed, cases });
    failures = result.failures;
    console.log(`${cases} cases over ${files.length} files, parsed by ${parserName(binary)}, seed ${seed}: ${result.exact} compared exactly, ${result.withErrors} left errors, ` +
      `${result.tolerated} comparison(s) with node ends apart by whitespace only; ${failures.length} failure(s)`);
  }
  for (const f of failures) console.error(JSON.stringify(f));
  process.exitCode = failures.length === 0 ? 0 : 1;
}

if (import.meta.url === pathToFileURL(process.argv[1] ?? '').href) main();
