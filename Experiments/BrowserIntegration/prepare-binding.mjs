// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Build the single-buffer binder separately from the application compiler.
import {execFileSync} from 'node:child_process';
import {copyFileSync, mkdirSync, writeFileSync} from 'node:fs';
import {dirname, join, resolve} from 'node:path';
import {fileURLToPath} from 'node:url';
import {writeCompilerNotices} from '../BrowserWasm/notices.mjs';

if (process.argv.length !== 3) throw new Error('Supply the prepared integration directory.');
const here = dirname(fileURLToPath(import.meta.url));
const root = resolve(here, '../..');
const output = resolve(process.argv[2], 'binding');
const bound = resolve(process.argv[2], 'bound');
const standalone = resolve(process.argv[2], 'standalone');
const binding = 'Experiments/SelfHosting/Binding/';
// Keep the binder inputs in sync with ReportPackage in Binding/BrowserChecks.cs.
const sources = [
    'examples/collections/Stack.gv',
    'Experiments/TypesBcl/ScalarText/Positions.gv',
    'Experiments/SelfHosting/Lexer.gv',
    'Experiments/SelfHosting/Assemble.gv',
    ...['BinderModel', 'BinderSyntax', 'BinderExpressions', 'BinderRecovery', 'BinderTokens',
        'Binder', 'BinderChecks', 'BinderBodies', 'BinderOperators', 'BinderProducts', 'BinderGenerics',
        'BinderNumbers', 'BinderBuiltins', 'Source']
        .map(name => binding + name + '.gv')
];

function run(...args) {
    return execFileSync('dotnet', args, {cwd: root, windowsHide: true, maxBuffer: 64 << 20});
}

function emit(name, source, ...entries) {
    const library = 'Experiments/Library/bin/Release/net10.0/Monad.Library.dll';
    const checks = 'Experiments/NumericWasmChecks/bin/Release/net10.0/NumericWasmChecks.dll';
    const model = join(output, name + '.json');
    const args = entries.flatMap(entry => ['--entry', entry]);
    writeFileSync(model, run(library, 'package', ...args, ...sources, source), {flag: 'wx'});
    const image = run(checks, '--emit-standalone', model, ...entries);
    const module = new WebAssembly.Module(image);
    if (WebAssembly.Module.imports(module).length) throw new Error('Binder requires a host.');
    console.log('Built', image.length, 'bytes for', entries.join(', '));
    return image;
}

mkdirSync(output);
const probe = emit('binder', 'Experiments/BrowserIntegration/BindingProbe.gv', 'BindingProbe.Diagnose');
writeFileSync(join(output, 'binder.wasm'), probe, {flag: 'wx'});

// The editor receives the report and compiler images, never the probe or models.
const reports = emit('reports', binding + 'BrowserBinding.gv',
    'Frontend.Binding.BindingReport', 'Frontend.Binding.BindingOffset');
mkdirSync(bound);
writeCompilerNotices(bound);
writeFileSync(join(bound, 'give-binding.wasm'), reports, {flag: 'wx'});
for (const name of ['give-compiler.wasm', 'BrowserWasm.Standalone.mjs', 'playground.mjs',
    'compilerBackend.mjs', 'compilerDiagnostics.mjs'])
    copyFileSync(join(standalone, name), join(bound, name));
copyFileSync(join(root, binding, 'binding.mjs'), join(bound, 'binding.mjs'));
copyFileSync(join(here, 'bound.mjs.in'), join(bound, 'entry.mjs'));
