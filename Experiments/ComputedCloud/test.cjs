// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Build real app packages, then exercise the console and browser schedulers offline.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { execFileSync } = require('node:child_process');
require('../Apps/browser.js');

const root = path.resolve(__dirname, '../..');
const host = path.join(root, 'Experiments/Apps/bin/Release/net10.0/Apps.dll');
function dotnet(...args) {
    return execFileSync('dotnet', args, { cwd: root, encoding: 'utf8', timeout: 60000 });
}

let wasmCases = 0, cilCases = 0;
function build(directory, name) {
    const dir = path.join(directory, name);
    dotnet(host, 'build', path.join(__dirname, name + '.msf'), dir);
    const { graph, manifest } = JSON.parse(fs.readFileSync(path.join(dir, 'app.json'), 'utf8'));
    const module = new WebAssembly.Module(fs.readFileSync(path.join(dir, 'app.wasm')));
    assert.deepEqual(WebAssembly.Module.imports(module), []);
    const evaluate = new WebAssembly.Instance(module).exports.eval;
    const defaults = Object.fromEntries(manifest.inputs.map(i => [i.name, i.value]));
    const consoleHost = path.join(dir, 'Apps.dll');

    return async function check(values, result, outputs, { cil = true, fail = null } = {}) {
        const context = JSON.stringify({ name, values, fail });
        const browser = await runApp(graph, manifest, evaluate, { ...defaults, ...values }, { fail });
        wasmCases++;
        const verify = report => {
            assert.equal(report.result, result, context);
            assert.equal(report.success, result !== null && !fail, context);
            assert.equal(report.events.at(-1).kind, 'drain', context);
            const writes = report.events.filter(e => Object.hasOwn(manifest.outputs, e.resource));
            const ok = writes.filter(e => e.kind === 'ok');
            assert.equal(ok.length, Object.keys(outputs).length, context);
            assert.deepEqual(Object.fromEntries(ok.map(e => [e.resource, e.value])), outputs, context);
            if (result === null) {
                assert.ok(report.events.some(e => e.kind === 'failed'), context);
                assert.ok(!writes.some(e => e.kind === 'start' || e.kind === 'publish'), context);
            }
            if (fail) assert.ok(report.events.some(e => e.kind === 'failed' && e.resource === fail), context);
        };
        verify(browser);
        if (cil) {
            const args = Object.entries(values).map(([key, value]) => key + '=' + value);
            if (fail) args.push('--fail', fail);
            const consoleRun = JSON.parse(dotnet(consoleHost, '--json', ...args));
            cilCases++;
            verify(consoleRun);
            const events = run => run.events.map(({ id, kind, resource, value, error }) =>
                JSON.stringify([id, kind, resource, value, error])).sort();
            assert.deepEqual(events(browser), events(consoleRun), context);
        }
    };
}

async function colors(directory) {
    const pack = build(directory, 'rgb-pack');
    const unpack = build(directory, 'rgb-unpack');
    const sample = { red: 14, green: 165, blue: 233 };
    await pack({}, 0x0ea5e9, { packed: 0x0ea5e9 });
    await unpack({}, 0x0ea5e9, sample);

    // Independent hexadecimal oracle, including the original three-digit shorthand.
    for (const hex of ['000', 'fff', 'f00', '0f0', '00f', 'aBc', '01020f', '8000ff', 'ff00fe']) {
        const full = hex.length === 3 ? [...hex].map(c => c + c).join('') : hex;
        const packed = parseInt(full, 16);
        const [red, green, blue] = full.match(/../g).map(c => parseInt(c, 16));
        await pack({ red, green, blue }, packed, { packed });
        await unpack({ packed }, packed, { red, green, blue });
    }
    for (const channel of Object.keys(sample))
        for (const value of [-1, 256]) await pack({ [channel]: value }, null, {});
    for (const packed of [-2147483648, -1, 16777216, 2147483647]) await unpack({ packed }, null, {});
    await pack({}, null, {}, { fail: 'green' });
    await unpack({}, 0x0ea5e9, { red: 14, blue: 233 }, { fail: 'green' });
}

// The original tool maps each octal digit to a fixed three-character string.
// Use this table instead of mirroring either program's arithmetic.
const triples = ['---', '--x', '-w-', '-wx', 'r--', 'r-x', 'rw-', 'rwx'];
const names = ['owner', 'group', 'other'].flatMap(who =>
    ['Read', 'Write', 'Execute'].map(what => who + what));
function bits(mode) {
    const text = [...String(mode).padStart(3, '0')].map(d => triples[d]).join('');
    return Object.fromEntries(names.map((name, i) => [name, Number(text[i] !== '-')]));
}

async function permissions(directory) {
    const pack = build(directory, 'permissions-pack');
    const unpack = build(directory, 'permissions-unpack');
    await pack({}, 644, { mode: 644 });
    await unpack({}, 644, bits(644));
    const consoleModes = new Set([0, 1, 7, 8, 70, 80, 123, 421, 640, 644, 700, 755, 777, 778, 800, 999]);
    for (let mode = 0; mode < 1000; mode++) {
        const options = { cil: consoleModes.has(mode) };
        if (/[89]/.test(String(mode))) {
            await unpack({ mode }, null, {}, options);
        } else {
            await unpack({ mode }, mode, bits(mode), options);
            await pack(bits(mode), mode, { mode }, options);
        }
    }
    for (const mode of [-2147483648, -1, 1000, 4755, 2147483647]) await unpack({ mode }, null, {});
    for (const name of names)
        for (const value of [-1, 2]) await pack({ [name]: value }, null, {});
    const surviving = bits(644);
    delete surviving.ownerRead;
    await unpack({}, 644, surviving, { fail: 'ownerRead' });
}

async function main() {
    dotnet('build', 'Experiments/Apps/Apps.csproj', '-c', 'Release', '--nologo');
    fs.mkdirSync(path.join(root, 'tmp'), { recursive: true });
    const directory = fs.mkdtempSync(path.join(root, 'tmp/computed-cloud-'));
    try {
        await colors(directory);
        await permissions(directory);
        console.log('Computed Cloud passed.', cilCases, 'CIL cases,', wasmCases, 'Wasm cases.');
    } finally {
        fs.rmSync(directory, { recursive: true, force: true });
    }
}
main().catch(error => { console.error(error); process.exitCode = 1; });
