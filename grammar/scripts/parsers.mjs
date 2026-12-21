// The two programs that parse for these scripts. The grammar's tests run on the tree-sitter CLI,
// whose runtime is the upstream release as it is. `daml_parse` takes the same `parse` arguments
// and parses through daml_ts.dll, the library an editor loads, whose runtime is built with the
// patches in grammar/runtime-patches/. A script run with --native uses the second, so the same
// checks and counts can be had for what ships (Windows only; `pwsh native/build.ps1` builds it).
import { existsSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const packageDir = join(here, '..', 'tree-sitter-daml');

export const cli = join(packageDir, 'node_modules', 'tree-sitter-cli', process.platform === 'win32' ? 'tree-sitter.exe' : 'tree-sitter');
export const nativeParser = join(here, '..', '..', 'build', 'native', 'x64', 'Release', 'daml_parse.exe');

/** The parser a command line asks for: `daml_parse` with --native, the CLI otherwise. */
export function chosenParser(argv = process.argv) {
  if (!argv.includes('--native')) return cli;
  if (!existsSync(nativeParser)) {
    throw new Error(`${nativeParser} isn't built: run pwsh native/build.ps1 -Architecture x64`);
  }
  return nativeParser;
}

/** What to call a parser in a report. */
export const parserName = parser => (parser === nativeParser ? 'daml_ts.dll' : 'the tree-sitter CLI');
