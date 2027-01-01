// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import assert from 'node:assert/strict';
import {execFileSync} from 'node:child_process';
import {existsSync, readFileSync} from 'node:fs';
import {resolve} from 'node:path';
import {createStandaloneCompiler} from '../../Library/BrowserWasm.Standalone.mjs';
import {instantiateBrowserWasm} from '../../Library/BrowserWasm.mjs';
import {createWasmCompiler} from '../../SelfHosting/WasmCompiler/compiler.mjs';
import {createCompiler} from '../../SelfHosting/WasmCompiler/host.mjs';
import {cases} from './cases.mjs';
import {observe} from './observe.mjs';
import {page, webkit, chromium} from './browser.mjs';

const [directory, ...options] = process.argv.slice(2);
if (!directory || options.some(option => !['--node-only', '--managed'].includes(option)))
    throw new Error('Supply BrowserIntegration or WasmCompiler standalone artifacts and optionally --managed or --node-only');
const output = resolve(directory);
const data = name => readFileSync(resolve(output, name));
const selfHosting = existsSync(resolve(output, 'browser.json'));
const model = selfHosting ? 'browser.json' : 'compiler.json';
const trials = cases.map(({name, source, inputs}) => ({name, source, inputs}));
assert.ok(trials.length && new Set(trials.map(t => t.name)).size === trials.length);
const artifacts = resolve(import.meta.dirname, '../../../tmp/recursion-generics/reference');
const env = {...process.env, DOTNET_PROCESSOR_COUNT: '1'};
execFileSync('dotnet', ['build', resolve(import.meta.dirname, 'Reference.csproj'), '-c', 'Release',
    '-m:1', '-nr:false', '-p:RestoreDisableParallel=true', '--artifacts-path', artifacts],
    {env, stdio: 'inherit'});
function driver(...args) {
    const dll = resolve(artifacts, 'bin/Reference/release/Reference.dll');
    return execFileSync('dotnet', [dll, ...args],
        {env, encoding: 'utf8', input: JSON.stringify(trials), maxBuffer: 64 << 20})
        .trimEnd().split('\n').map(row => JSON.parse(row));
}
const reference = driver();
assert.equal(reference.length, trials.length);
const programs = reference.filter(r => r.offset === -1);
const calls = programs.flatMap(r => r.results);
const summary = `${programs.length} programs, ${calls.length} calls, ${calls.filter(([s]) => s).length} faults, ` +
    `${reference.length - programs.length} refusals`;
for (const [i, {first, ...result}] of reference.entries()) {
    const {name, expected, inputs} = cases[i];
    assert.deepEqual(result, expected, name + ' reference ' + (first ?? JSON.stringify(result)));
    assert.equal(result.offset === -1, inputs.length > 0, name);
}
console.log('PASS checked and prepared reference, ' + summary);

const image = data(selfHosting ? 'give-compiler.wasm' : 'standalone/give-compiler.wasm');
const standalone = createStandaloneCompiler(new WebAssembly.Module(image));
const pair = file => data(selfHosting ? file : 'bundle/' + file);
const paired = createWasmCompiler(instantiateBrowserWasm, pair('compiler.wasm'), pair('offset.wasm'));
function compare(label, rows, baseline) {
    assert.equal(rows.length, reference.length, label);
    for (const [i, {image, ...row}] of rows.entries()) {
        const {code, first, ...expected} = reference[i];
        const context = label + ' ' + expected.name + ' ' + (first ?? 'accepted');
        assert.deepEqual(row, expected, context + ' got ' + JSON.stringify(row));
        assert.equal(!!image, row.offset === -1, context);
        if (baseline) assert.ok(image === baseline[i].image, context + ' program bytes changed');
    }
    console.log('PASS ' + label + ', ' + summary);
}

const baseline = observe(standalone, trials);
compare('Node ' + process.version + ' standalone', baseline);
compare('Node two-entry', observe(paired, trials), baseline);
if (selfHosting) {
    const kernel = file => new WebAssembly.Instance(new WebAssembly.Module(data(file))).exports;
    const compile = createCompiler(JSON.parse(data(model)), kernel('digit.wasm'), kernel('integers.wasm'));
    compare('Node package adapter', observe(compile, trials), baseline);
}
if (options.includes('--managed')) {
    const managed = driver(resolve(output, model));
    assert.equal(managed.length, baseline.length);
    for (const [i, {name, offset, image}] of baseline.entries())
        assert.deepEqual(managed[i], {name, offset, image: image ?? ''}, name + ' managed compiler');
    console.log('PASS checked and prepared Give compiler, ' + managed.length + ' images and offsets');
}
if (options.includes('--node-only')) {
    console.log('WebKit and Chromium untested');
} else {
    const file = page(output, image, trials);
    for (const engine of [webkit, chromium]) {
        const {agent, rows, error} = await engine(file);
        if (error) throw new Error(engine.name + ' ' + error);
        compare(engine.name + ' ' + agent, rows, baseline);
    }
}
