// How much of a file the parser gives up on while it is being typed. Real Daml files (the
// real-world corpus when it has been collected, this repository's samples otherwise) are cut at
// random places, as if typing had stopped there, and parsed: the bytes inside error nodes are what
// an editor would have no structure for. A change to the grammar or the scanner that reads
// finished files as well as before can still read unfinished ones worse; this number shows it.
//
// What is judged is the share of a piece that is in error, averaged over the pieces. The sum of
// the bytes would be decided by a few large files: where the parser gives up on a whole file, one
// of 100 kB outweighs a hundred small ones.
//
//   node grammar/scripts/typing-errors.mjs [--cases N] [--seed S]   measures and prints
//   node grammar/scripts/typing-errors.mjs --check                  exit code 1 when more than 5% over the baseline
//   node grammar/scripts/typing-errors.mjs --update                 writes the baseline
//
// The baseline (grammar/typing-errors-baseline.json) records its seed, its number of cases and the
// corpus it was taken on; --check and --update use those unless told otherwise.
import { existsSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { onBoundary, randomGenerator, sourceFiles, treeLines } from './edit-properties.mjs';

const here = dirname(fileURLToPath(import.meta.url));
export const baselinePath = join(here, '..', 'typing-errors-baseline.json');

/** The trees the CLI printed for several files, one string a file: each starts at the left margin. */
export function splitTrees(output) {
  const trees = [];
  for (const line of output.split(/\r?\n/)) {
    if (line.startsWith('(')) trees.push([line]);
    else if (/^\s+([a-z_]+: )?\(/.test(line)) trees.at(-1)?.push(line.trimEnd());
  }
  return trees.map(lines => lines.join('\n'));
}

const errorLine = /^(\s*)(?:[a-z_]+: )?\(ERROR \[(\d+), (\d+)\] - \[(\d+), (\d+)\]/;
const missingLine = /^\s*(?:[a-z_]+: )?\(MISSING /;

/**
 * The bytes of `text` inside the error nodes of its printed `tree`, and its missing nodes (which
 * have no width, so they are counted). An error inside an error is part of the outer one.
 */
export function errorStats(tree, text) {
  const bytes = Buffer.from(text, 'utf8');
  const lineStarts = [0];
  bytes.forEach((byte, i) => byte === 0x0a && lineStarts.push(i + 1));
  const offset = (row, column) => Math.min(bytes.length, (lineStarts[row] ?? bytes.length) + Number(column));
  let errorBytes = 0;
  let missing = 0;
  let outer = -1; // the indentation of the error node we are inside, or -1
  for (const line of tree.split('\n')) {
    const indentation = line.length - line.trimStart().length;
    if (outer >= 0 && indentation > outer) {
      if (missingLine.test(line)) missing++;
      continue;
    }
    outer = -1;
    const error = errorLine.exec(line);
    if (error) {
      outer = indentation;
      errorBytes += offset(error[4], error[5]) - offset(error[2], error[3]);
    } else if (missingLine.test(line)) {
      missing++;
    }
  }
  return { errorBytes, missing };
}

/** The start of `text` up to a random place inside it, never inside a character. */
export function cutAt(text, rand) {
  if (text.length < 2) return text;
  const cut = onBoundary(text, 1 + Math.floor(rand() * (text.length - 1)));
  // Moved back to the start, the place was inside a first character two units long: keep that one.
  return text.slice(0, cut || 2);
}

/**
 * Cuts `cases` files picked from `files` with `seed` and parses the pieces. Returns the bytes
 * parsed and the bytes in error, the missing nodes, the pieces with an error or a missing node,
 * the pieces at least half in error, and `shareSum`: the share of each piece that is in error, in
 * hundredths of a percent, added up (whole numbers, so it is the same on every machine).
 */
export function measure({ files, seed, cases }) {
  const rand = randomGenerator(seed);
  const work = mkdtempSync(join(tmpdir(), 'daml-typing-'));
  const result = { seed, cases, files: files.length, totalBytes: 0, errorBytes: 0, missing: 0, withErrors: 0, mostlyLost: 0, shareSum: 0 };
  try {
    const pieces = [];
    for (let i = 0; i < cases; i++) {
      // A checkout on Windows may have turned the corpus's line breaks into CR LF; the cuts and
      // the bytes are counted on the text as its repository has it.
      const text = cutAt(readFileSync(files[Math.floor(rand() * files.length)], 'utf8').replace(/\r\n/g, '\n'), rand);
      const path = join(work, `piece-${i}.daml`);
      writeFileSync(path, text);
      pieces.push({ path, text });
    }
    // One process for many files: starting the CLI costs more than parsing a piece.
    for (let from = 0; from < pieces.length; from += 100) {
      const batch = pieces.slice(from, from + 100);
      const list = join(work, 'paths.txt');
      writeFileSync(list, batch.map(p => p.path).join('\n'));
      const trees = splitTrees(treeLines(['--paths', list]).join('\n'));
      if (trees.length !== batch.length) {
        throw new Error(`the CLI printed ${trees.length} trees for ${batch.length} files`);
      }
      batch.forEach(({ text }, i) => {
        const stats = errorStats(trees[i], text);
        const bytes = Buffer.byteLength(text, 'utf8');
        result.totalBytes += bytes;
        result.errorBytes += stats.errorBytes;
        result.missing += stats.missing;
        result.shareSum += Math.round(10000 * stats.errorBytes / bytes);
        if (stats.errorBytes > 0 || stats.missing > 0) result.withErrors++;
        if (2 * stats.errorBytes >= bytes) result.mostlyLost++;
      });
    }
  } finally {
    rmSync(work, { recursive: true, force: true });
  }
  return result;
}

/** The share of a piece that is in error, averaged over the pieces, as a percentage. */
export const meanShare = result => `${(result.shareSum / result.cases / 100).toFixed(2)}%`;

/**
 * Whether the average share in error of `result` is no more than `tolerance` over that of
 * `baseline`. A baseline taken with other cuts or on another corpus can't be compared, which
 * fails too.
 */
export function judge(result, baseline, tolerance = 0.05) {
  for (const key of ['seed', 'cases', 'files', 'totalBytes']) {
    if (result[key] !== baseline[key]) {
      return { passed: false, reason: `the baseline was taken with ${key} ${baseline[key]}, this run has ${result[key]}: update the baseline (--update) once the change is understood` };
    }
  }
  const limit = Math.floor(baseline.shareSum * (1 + tolerance));
  return result.shareSum <= limit
    ? { passed: true, reason: `${meanShare(result)} of a piece in error on average, the baseline has ${meanShare(baseline)}` }
    : { passed: false, reason: `${meanShare(result)} of a piece in error on average, more than ${tolerance * 100}% over the baseline's ${meanShare(baseline)}` };
}

function main() {
  const arg = name => {
    const i = process.argv.indexOf(name);
    return i > 0 ? Number(process.argv[i + 1]) : undefined;
  };
  const check = process.argv.includes('--check');
  const update = process.argv.includes('--update');
  const baseline = existsSync(baselinePath) ? JSON.parse(readFileSync(baselinePath, 'utf8')) : undefined;
  if (check && !baseline) {
    throw new Error(`no baseline at ${baselinePath}; take one with --update`);
  }
  const files = sourceFiles();
  const seed = arg('--seed') ?? baseline?.seed ?? 20261220;
  const cases = arg('--cases') ?? baseline?.cases ?? 500;
  const result = measure({ files, seed, cases });
  console.log(`${cases} files cut at random places (seed ${seed}, ${files.length} files to pick from): ` +
    `${meanShare(result)} of a piece in error on average; ${result.withErrors} piece(s) with an error or a missing node, ` +
    `${result.mostlyLost} at least half in error; ${result.errorBytes} of ${result.totalBytes} bytes in error, ${result.missing} missing node(s)`);
  if (update) {
    writeFileSync(baselinePath, JSON.stringify(result, null, 2) + '\n');
    console.log(`baseline written to ${baselinePath}`);
  }
  if (check) {
    const verdict = judge(result, baseline);
    console.log(`${verdict.passed ? 'ok' : 'FAILED'}: ${verdict.reason}`);
    process.exitCode = verdict.passed ? 0 : 1;
  }
}

if (import.meta.url === pathToFileURL(process.argv[1] ?? '').href) {
  main();
}
