// How much of a file the parser reads again after an edit, and why. Timings (perf.mjs) depend on
// the machine; these counts don't: they come from the parser's own log (`tree-sitter parse -d
// normal`), which says for every old node whether it was reused and, if not, why not. A node built
// while the parser weighed several readings ("fragile") can't be reused. The grammar inherited
// from tree-sitter-haskell weighed several at every declaration and every statement of a `do`
// block, so one typed letter made it lex much of the file again; the scanner now tells it which
// reading is the right one, and these counts show whether that still holds.
//
// Counted: the edits perf.mjs times, on its 5 000-line file; one typed letter in the middle of a
// file made of one kind of code; how often a full parse holds more than one reading; and the size
// of the generated parser. Each edit is counted with the CLI and, when daml_ts.dll is built, with
// that library too: its runtime carries our patches, the CLI's doesn't (parsers.mjs).
//
//   node grammar/scripts/reuse-report.mjs [--out grammar/docs/performance.md]
import { spawnSync } from 'node:child_process';
import { existsSync, mkdtempSync, readFileSync, rmSync, statSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { toCliEdit } from './edit-properties.mjs';
import { editAt, fixture, lineCount, typicalEdits } from './perf.mjs';
import { cli as binary, nativeParser } from './parsers.mjs';

const here = dirname(fileURLToPath(import.meta.url));
const repoRoot = join(here, '..', '..');
const packageDir = join(here, '..', 'tree-sitter-daml');

const startsParse = { new_parse: 'full', parse_after_edit: 'edit' };
const refusals = ['cant_reuse_node ', 'cant_reuse_node_has_changes ', 'reusable_node_has_different_external_scanner_state '];

/**
 * Counts the parser's log parse by parse: the full parse, then one after each edit. For each, the
 * tokens it lexed, the old nodes it reused, those it couldn't because they are fragile, those it
 * refused for another reason, its steps and the steps taken while it held more than one reading.
 */
export function countLog(log) {
  const parses = [];
  let current;
  for (const line of log.split('\n')) {
    // Most of the log is the characters the lexer consumed, indented under their token.
    if (line.startsWith(' ')) continue;
    const kind = startsParse[line.trimEnd()];
    if (kind) {
      current = { kind, tokens: 0, reused: 0, fragile: 0, refused: 0, steps: 0, forkedSteps: 0 };
      parses.push(current);
    } else if (!current) {
      continue;
    } else if (line.startsWith('lexed_lookahead ')) {
      current.tokens++;
    } else if (line.startsWith('reuse_node ')) {
      current.reused++;
    } else if (line.startsWith('cant_reuse_node_is_fragile ')) {
      current.fragile++;
    } else if (refusals.some(r => line.startsWith(r))) {
      current.refused++;
    } else if (line.startsWith('process ')) {
      current.steps++;
      if (Number(/version_count:(\d+)/.exec(line)?.[1]) > 1) current.forkedSteps++;
    }
  }
  if (parses.length === 0) {
    throw new Error(`no parse in the parser's log: ${log.slice(0, 200)}`);
  }
  return parses;
}

/** The table sizes of the generated parser, from the defines at the top of `parser.c`. */
export function parserSizes(source) {
  const define = name => {
    const found = new RegExp(`^#define ${name} (\\d+)`, 'm').exec(source);
    if (!found) throw new Error(`no ${name} in the generated parser`);
    return Number(found[1]);
  };
  return { states: define('STATE_COUNT'), largeStates: define('LARGE_STATE_COUNT'), symbols: define('SYMBOL_COUNT') };
}

// One kind of code each: a unit that is repeated, and the letter typed into the middle unit.
export const kindsOfCode = [
  {
    name: '`data` declarations',
    unit: 'data Colour = Red | Green | Blue\n  deriving (Eq, Show)\n\ndata Point = Point with\n    x : Int\n    y : Int\n  deriving (Eq, Show)\n\n',
    at: 'Green', offset: 5, insert: 'x',
  },
  {
    name: 'templates with a choice',
    unit: 'template Asset\n  with\n    issuer : Party\n    owner : Party\n    name : Text\n  where\n    signatory issuer\n    observer owner\n    ensure name /= ""\n\n' +
      '    choice Give : ContractId Asset\n      with\n        newOwner : Party\n      controller owner\n      do\n        create this with owner = newOwner\n\n',
    at: 'ensure name', offset: 11, insert: 'x',
  },
  {
    name: 'functions',
    unit: 'total : [Int] -> Int\ntotal xs = foldl (+) 0 xs\n\nscale : Int -> [Int] -> [Int]\nscale k xs = map (\\x -> k * x) xs\n\n' +
      'describe : Int -> Text\ndescribe n\n  | n < 0 = "negative"\n  | n == 0 = "zero"\n  | otherwise = "positive"\n\n',
    at: 'scale k xs = map', offset: 10, insert: 'x',
  },
  {
    name: 'scripts (`do` with `<-`)',
    unit: 'setup : Script ()\nsetup = script do\n  alice <- allocateParty "Alice"\n  bob <- allocateParty "Bob"\n  cid <- submit alice do\n' +
      '    createCmd Asset with issuer = alice; owner = alice; name = "gold"\n  newCid <- submit alice do\n    exerciseCmd cid Give with newOwner = bob\n' +
      '  asset <- queryContractId bob newCid\n  assert (isSome asset)\n  pure ()\n\n',
    at: 'queryContractId bob', offset: 19, insert: 'x',
  },
];

/** A module of `times` copies of a kind's unit, and the CLI edit that types into the middle one. */
export function repeated(kind, times) {
  const header = 'module Repeated where\n\n';
  const text = header + kind.unit.repeat(times);
  const middle = header.length + Math.floor(times / 2) * kind.unit.length;
  const position = text.indexOf(kind.at, middle) + kind.offset;
  return { text, edit: toCliEdit(text, { position, delete: 0, insert: kind.insert }) };
}

/** Parses `text`, applies the CLI `edit` and parses again; returns the log of both from `parser`. */
export function parseLog(text, edit, parser = binary) {
  const work = mkdtempSync(join(tmpdir(), 'daml-reuse-'));
  try {
    const file = join(work, 'source.daml');
    writeFileSync(file, text);
    const run = spawnSync(parser, ['parse', file, '--quiet', '-d', 'normal', '--edits', edit], { cwd: packageDir, encoding: 'utf8', maxBuffer: 1 << 29 });
    if (run.status === null || run.error) {
      throw new Error(`tree-sitter parse failed: ${run.error ?? run.signal}`);
    }
    // With --quiet the CLI prints a line only for a file with errors.
    return { status: run.status, log: run.stderr, summary: run.stdout.trim() };
  } finally {
    rmSync(work, { recursive: true, force: true });
  }
}

const percent = (part, whole) => `${(100 * part / whole).toFixed(1)}%`;
// The same edit through the library: its tokens lexed again and their share of the full parse.
const inLibrary = r => (r.library ? `${r.library.tokens} (${percent(r.library.tokens, r.full.tokens)})` : 'not built');
const mebibytes = bytes => (bytes === undefined ? 'not built' : `${(bytes / 1048576).toFixed(1)} MiB`);

/** The report as it is kept in grammar/docs/performance.md. */
export function markdown({ cli, lines, fixtureRuns, kindRuns, sizes }) {
  const full = fixtureRuns[0].full;
  return [
    '# Parsing: what an edit costs',
    '',
    'Written by `node grammar/scripts/reuse-report.mjs --out grammar/docs/performance.md`; don\'t edit it by hand.',
    `Counts from the parser's own log (tree-sitter CLI ${cli}), so they are the same on every machine. The`,
    'timings these counts explain are measured by `node grammar/scripts/perf.mjs`.',
    '',
    'The CLI parses with the upstream runtime. `daml_ts.dll`, the library an editor loads, is built with our',
    'patches to it (`grammar/runtime-patches/`), so the last column of each table counts the same edit through',
    'that library: the tokens it lexed again and their share.',
    '',
    '## After a typical edit',
    '',
    `The ${lines}-line file of the speed check (\`test/fixtures/perf/large-5k.daml\`). An old node is reused,`,
    'or not: because it is *fragile* (built while the parser weighed several readings), or for another',
    'reason (the edit touched it, the scanner\'s state differs, it doesn\'t fit the parser\'s state).',
    '',
    '| Edit | Tokens lexed again | Of | Share | Nodes reused | Fragile | Refused otherwise | In `daml_ts.dll` |',
    '|---|---:|---:|---:|---:|---:|---:|---:|',
    ...fixtureRuns.map(r => `| ${r.name} | ${r.edit.tokens} | ${r.full.tokens} | ${percent(r.edit.tokens, r.full.tokens)} | ${r.edit.reused} | ${r.edit.fragile} | ${r.edit.refused} | ${inLibrary(r)} |`),
    '',
    `A full parse of that file holds more than one reading in ${full.forkedSteps} of ${full.steps} (${percent(full.forkedSteps, full.steps)}) of its steps.`,
    '',
    '## By kind of code',
    '',
    'One letter typed in the middle of a file that is one piece of code fifty times over.',
    '',
    '| Code | Tokens lexed again | Of | Share | Fragile | Steps with several readings (full parse) | In `daml_ts.dll` |',
    '|---|---:|---:|---:|---:|---:|---:|',
    ...kindRuns.map(r => `| ${r.name} | ${r.edit.tokens} | ${r.full.tokens} | ${percent(r.edit.tokens, r.full.tokens)} | ${r.edit.fragile} | ${percent(r.full.forkedSteps, r.full.steps)} | ${inLibrary(r)} |`),
    '',
    '## The generated parser',
    '',
    '| | |',
    '|---|---:|',
    `| States | ${sizes.states} |`,
    `| Large states | ${sizes.largeStates} |`,
    `| Symbols | ${sizes.symbols} |`,
    `| \`parser.c\` | ${mebibytes(sizes.parserBytes)} |`,
    `| \`daml_ts.dll\` (x64) | ${mebibytes(sizes.libraryBytes)} |`,
    '',
  ].join('\n');
}

// The counts of one edit: with the CLI, and with the library when there is one.
function counted(name, text, edit, library) {
  const count = parser => {
    const run = parseLog(text, edit, parser);
    if (run.status !== 0) {
      throw new Error(`${name}: the text has errors after the edit, so its counts would be about recovery: ${run.summary}`);
    }
    const [full, afterEdit] = countLog(run.log);
    return { full, edit: afterEdit };
  };
  return { name, ...count(binary), library: library && count(library).edit };
}

function main() {
  const outIndex = process.argv.indexOf('--out');
  const text = readFileSync(fixture, 'utf8');
  const parser = join(packageDir, 'src', 'parser.c');
  const library = join(repoRoot, 'build', 'native', 'x64', 'Release', 'daml_ts.dll');
  const throughLibrary = existsSync(nativeParser) ? nativeParser : undefined;
  const report = markdown({
    cli: JSON.parse(readFileSync(join(packageDir, 'package.json'), 'utf8')).devDependencies['tree-sitter-cli'],
    lines: lineCount(text),
    fixtureRuns: typicalEdits.map(edit => counted(edit.name, text, editAt(text, edit), throughLibrary)),
    kindRuns: kindsOfCode.map(kind => {
      const { text: source, edit } = repeated(kind, 50);
      return counted(kind.name, source, edit, throughLibrary);
    }),
    sizes: {
      ...parserSizes(readFileSync(parser, 'utf8').slice(0, 4096)),
      parserBytes: statSync(parser).size,
      libraryBytes: existsSync(library) ? statSync(library).size : undefined,
    },
  });
  if (outIndex > 0) {
    writeFileSync(process.argv[outIndex + 1], report);
  } else {
    process.stdout.write(report);
  }
}

if (import.meta.url === pathToFileURL(process.argv[1] ?? '').href) {
  main();
}
