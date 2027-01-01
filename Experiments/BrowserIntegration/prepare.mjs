// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Keep the intermediate entry package outside the static browser directory.
// Capture the compiler's stdout as bytes, including on Windows PowerShell.
import {execFileSync} from 'node:child_process';
import {copyFileSync, mkdirSync, writeFileSync} from 'node:fs';
import {dirname, join, resolve} from 'node:path';
import {fileURLToPath} from 'node:url';
import {writeCompilerNotices} from '../BrowserWasm/notices.mjs';

const here = dirname(fileURLToPath(import.meta.url));
const root = resolve(here, '../..');
if (process.argv.length !== 3) throw new Error('Supply a new directory for the integration check.');
const output = resolve(process.argv[2]);
mkdirSync(output);
const model = join(output, 'compiler.json');
const bundle = join(output, 'bundle');
const library = 'Experiments/Library/bin/Release/net10.0/Monad.Library.dll';
const checks = 'Experiments/NumericWasmChecks/bin/Release/net10.0/NumericWasmChecks.dll';
const sources = [
    'examples/collections/Stack.gv',
    'Experiments/TypesBcl/ScalarText/Positions.gv',
    'Experiments/SelfHosting/Lexer.gv',
    'Experiments/SelfHosting/Assemble.gv',
    'Experiments/SelfHosting/Parser.gv',
    ...['Digit', 'Wasm', 'Compiler', 'Browser'].map(name =>
        'Experiments/SelfHosting/WasmCompiler/' + name + '.gv')
];

function run(...args) {
    return execFileSync('dotnet', args, {cwd: root, maxBuffer: 64 << 20, windowsHide: true});
}

writeFileSync(model, run(library, 'package', '--entry', 'Browser.main',
    '--entry', 'Playground.ErrorOffset', ...sources), {flag: 'wx'});
function emit(entry) {
    const image = run(checks, '--emit-browser', model, entry);
    if (!WebAssembly.validate(image)) throw new Error('Invalid Wasm for ' + entry);
    return image;
}
const compiler = emit('Browser.main');
const offset = emit('Playground.ErrorOffset');
mkdirSync(bundle);
writeCompilerNotices(bundle);
writeFileSync(join(bundle, 'compiler.wasm'), compiler, {flag: 'wx'});
writeFileSync(join(bundle, 'offset.wasm'), offset, {flag: 'wx'});
copyFileSync(join(here, '../Library/BrowserWasm.mjs'), join(bundle, 'BrowserWasm.mjs'));
for (const name of ['compiler.mjs', 'playground.mjs'])
    copyFileSync(join(here, '../SelfHosting/WasmCompiler', name), join(bundle, name));
for (const name of ['compilerBackend.mjs', 'compilerDiagnostics.mjs'])
    copyFileSync(join(here, '../Editor/browser', name), join(bundle, name));
copyFileSync(join(here, 'backend.mjs'), join(bundle, 'backend.mjs'));
copyFileSync(join(here, 'entry.mjs.in'), join(bundle, 'entry.mjs'));
console.log('Prepared browser tests in ' + bundle);
