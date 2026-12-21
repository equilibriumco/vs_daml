// Snapshot tests for the queries `tree-sitter test` can't check itself (folds, indents): each
// fixture under tree-sitter-daml/test/queries/<query>/ is run through `tree-sitter query` with
// queries/<query>.scm, and its captures are compared with the reviewed .expected file next to it.
// For the indents the snapshot also lists the level the captures give every line, counted as
// nvim-treesitter counts it, so a reviewer sees the indentation and not only what was captured.
//
//   node grammar/scripts/query-snapshots.mjs --update    rewrites the .expected files; review the diff
//
// The parser must have been generated (`tree-sitter generate`), as for `tree-sitter test`.
import { spawnSync } from 'node:child_process';
import { readdirSync, readFileSync, writeFileSync, existsSync } from 'node:fs';
import { join, dirname, basename } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const grammarDir = join(here, '..', 'tree-sitter-daml');
const fixturesDir = join(grammarDir, 'test', 'queries');
const cli = join(grammarDir, 'node_modules', 'tree-sitter-cli', 'cli.js');

const captureLine = /capture: (?:\d+ - )?([\w.]+), start: \((\d+), (\d+)\), end: \((\d+), (\d+)\)/;

/**
 * The captures in `tree-sitter query` output, as name, the number of the pattern that made them,
 * start and end (0-based row and column).
 */
export function parseCaptures(output) {
  const captures = [];
  let pattern;
  for (const line of output.split(/\r?\n/)) {
    const p = /^\s*pattern: (\d+)/.exec(line);
    if (p) pattern = Number(p[1]);
    const m = captureLine.exec(line);
    if (m) {
      captures.push({
        name: m[1],
        pattern,
        start: { row: Number(m[2]), column: Number(m[3]) },
        end: { row: Number(m[4]), column: Number(m[5]) },
      });
    }
  }
  return captures;
}

/**
 * The numbers of the patterns in a query's source that set `property`. tree-sitter numbers the
 * top-level forms from 0, which is what its output names a pattern by.
 */
export function patternsSetting(querySource, property) {
  const found = new Set();
  let depth = 0;
  let pattern = -1;
  let start = 0;
  for (let i = 0; i < querySource.length; i++) {
    const c = querySource[i];
    if (c === ';') {
      while (i < querySource.length && querySource[i] !== '\n') i++;
    } else if (c === '"') {
      for (i++; i < querySource.length && querySource[i] !== '"'; i++) if (querySource[i] === '\\') i++;
    } else if (c === '(' || c === '[') {
      if (depth++ === 0) {
        pattern++;
        start = i;
      }
    } else if (c === ')' || c === ']') {
      if (--depth === 0 && querySource.slice(start, i).includes(`#set! ${property}`)) found.add(pattern);
    }
  }
  return found;
}

/**
 * The level the captures give every line of `source`, as nvim-treesitter counts it: one for each
 * `@indent.begin` node around the line's first character that starts on an earlier line, or on
 * the line itself when its pattern is among `sameLine` (those that set
 * `indent.start_at_same_line`). Nodes that start on one line count once, and a node that ends
 * on the line it starts on gives no level unless its pattern is among `immediate` (those that
 * set `indent.immediate`). A blank line has no level, and neither has a line inside an
 * `@indent.auto` node, which keeps the indentation it was written with.
 */
export function indentLevels(captures, source, { sameLine = new Set(), immediate = new Set() } = {}) {
  const around = (c, row, column) =>
    (c.start.row < row || (c.start.row === row && c.start.column <= column)) &&
    (c.end.row > row || (c.end.row === row && c.end.column > column));
  const blocks = captures.filter(c => c.name === 'indent.begin' && (c.start.row !== c.end.row || immediate.has(c.pattern)));
  const kept = captures.filter(c => c.name === 'indent.auto');
  return source.replace(/\r\n/g, '\n').replace(/\n$/, '').split('\n').map((line, row) => {
    const column = line.search(/\S/);
    if (column < 0 || kept.some(c => around(c, row, column))) return undefined;
    const counted = blocks.filter(c => around(c, row, column) && (c.start.row < row || sameLine.has(c.pattern)));
    return new Set(counted.map(c => c.start.row)).size;
  });
}

/**
 * One line of `source` a row: its number, its level, a `!` when it is written at another level
 * (two spaces a level), and the line.
 */
export function formatLevels(levels, source) {
  const lines = source.replace(/\r\n/g, '\n').split('\n');
  const out = [];
  levels.forEach((level, row) => {
    if (level === undefined) return;
    const written = lines[row].search(/\S/);
    out.push(`${String(row + 1).padStart(3)} ${level}${written === 2 * level ? ' ' : '!'} ${lines[row].trimEnd()}`);
  });
  return out.join('\n') + '\n';
}

/**
 * One line per capture, in source order: `@name startLine:startColumn-endLine:endColumn` (1-based,
 * as editors show them) and the source line the capture starts on, from its start, so a reviewer
 * sees what was captured.
 */
export function formatCaptures(captures, source) {
  const lines = source.replace(/\r\n/g, '\n').split('\n');
  const sorted = [...captures].sort((a, b) =>
    a.start.row - b.start.row || a.start.column - b.start.column ||
    b.end.row - a.end.row || b.end.column - a.end.column || a.name.localeCompare(b.name));
  const out = sorted.map(c => {
    const text = (lines[c.start.row] ?? '').slice(c.start.column).trimEnd();
    return `@${c.name} ${c.start.row + 1}:${c.start.column + 1}-${c.end.row + 1}:${c.end.column + 1} ${text}`;
  });
  return out.join('\n') + '\n';
}

/** The fixtures: query name, fixture name, source file and snapshot file. */
export function fixtures() {
  if (!existsSync(fixturesDir)) return [];
  const result = [];
  for (const query of readdirSync(fixturesDir, { withFileTypes: true }).filter(d => d.isDirectory()).map(d => d.name).sort()) {
    for (const file of readdirSync(join(fixturesDir, query)).filter(f => f.endsWith('.daml')).sort()) {
      const source = join(fixturesDir, query, file);
      result.push({ query, name: basename(file, '.daml'), source, expected: source.replace(/\.daml$/, '.expected'), queryFile: join(grammarDir, 'queries', `${query}.scm`) });
    }
  }
  return result;
}

/** Runs queries/<query>.scm over `source` with the pinned CLI and returns its captures. */
export function runQuery(query, source) {
  const run = spawnSync(process.execPath, [cli, 'query', join(grammarDir, 'queries', `${query}.scm`), source], {
    cwd: grammarDir,
    encoding: 'utf8',
  });
  if (run.status !== 0) {
    throw new Error(`tree-sitter query ${query} failed (exit ${run.status}): ${run.stderr}`);
  }
  return parseCaptures(run.stdout);
}

/** The patterns of an indent query that count a block on its own first line, and when it is one line long. */
export function indentProperties(queryFile) {
  const query = readFileSync(queryFile, 'utf8');
  return { sameLine: patternsSetting(query, 'indent.start_at_same_line'), immediate: patternsSetting(query, 'indent.immediate') };
}

/** What a fixture's .expected file holds: its captures, and for the indents the level of every line. */
export function snapshot(fixture) {
  const source = readFileSync(fixture.source, 'utf8');
  const captures = runQuery(fixture.query, fixture.source);
  const text = formatCaptures(captures, source);
  if (fixture.query !== 'indents') return text;
  return text + '\nThe level of every line (`!`: written at another level):\n' + formatLevels(indentLevels(captures, source, indentProperties(fixture.queryFile)), source);
}

if (process.argv[1] && fileURLToPath(import.meta.url) === process.argv[1] && process.argv.includes('--update')) {
  for (const fixture of fixtures()) {
    writeFileSync(fixture.expected, snapshot(fixture));
    console.log(`wrote ${fixture.expected}`);
  }
}
