// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Exercise the typed binder and the application compiler as independent Wasm
// programs. Neither one supplies the other's expected diagnostics.
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {createRequire} from 'node:module';
import {join, resolve} from 'node:path';
import {pathToFileURL} from 'node:url';
import {checkCompilerNotices} from '../BrowserWasm/notices.mjs';

const [, , directory, browser, ...extra] = process.argv;
if (!directory || (browser && browser !== '--browser') || extra.length)
    throw new Error('Supply the prepared integration directory and optionally --browser.');
const root = resolve(directory);
const single = name => join(root, 'standalone', name);
const assets = {
    'binder.wasm': join(root, 'binding', 'binder.wasm'),
    'give-compiler.wasm': single('give-compiler.wasm'),
    'BrowserWasm.Standalone.mjs': single('BrowserWasm.Standalone.mjs')
};
const prefix = '// 🎸\r\n';
const ticket = 'record Ticket {int units;} int main(int n){return Ticket(n).units;}';
const invoice = `record Row { int amount; }
record Invoice { Row row; }
public int main(int n){return Invoice(Row(n)).row.amount;}`;
const edited = prefix + 'int main(int n){return n + 2;}';
const incomplete = prefix + 'int main(int n){';
const inSample = (call, declarations) =>
    prefix + 'namespace Sample; public int main(int n){return ' + call + ';} ' + declarations;
const first = 'T First<T>(T x,T y){return x;}';
const inferred = inSample('First(n,n + 1)', first);
const explicit = inSample('First<int>(n,n + 1)', first);
const conflicting = inSample('First(n,true)', first);
const wrongInput = inSample('Id<int>(true)', 'T Id<T>(T x){return x;}');
const projected = inSample('Pair<int,Row>(n,Row(n + 4)).last.amount',
    'record Pair<K,V>{K first; V last;} record Row{int amount;}');
const edits = [
    {source: edited, result: [0, 9]},
    {source: inferred, result: [0, 7]},
    {source: conflicting, token: 'First(n,true)'},
    {source: explicit, result: [0, 7]},
    {source: wrongInput, token: 'true'},
    {source: projected, result: [0, 11]},
    {source: projected, input: 2147483647, result: [1, 0]},
    {source: edited.replace('n + 2', 'missing'), token: 'missing'},
    {source: edited.replace('n + 2', 'true'), token: 'true'},
    {source: edited.replace('n + 2', 'n +'), token: ';'},
    {source: incomplete, end: true},
    {source: '', end: true},
    {source: ticket.replace('.units', '.lost'), token: 'lost'},
    {source: ticket, result: [0, 7]},
    {source: invoice, input: -11, result: [0, -11]},
    {source: invoice.replace('.amount', '.missing'), token: 'missing'},
    {source: invoice.replace('Row(n)', 'n'), token: 'n).row.amount'},
    {source: invoice.replace('Row(n)', 'Row(n + 1)'), input: 2147483647, result: [1, 0]},
    {source: 'int main(int n){return n / 0;}', result: [2, 0]},
    {source: 'int main(int n){return n * 2 + 3;}', result: [0, 17]}
];
// Exercise binding beyond the current application profile without asking
// the emitter to accept or reject the same source.
const choice = 'int main(int n){return Resolve(Optional(n > 0, n + 3),Keep,Zero);}' +
    ' int Keep(int n){return n;} int Zero(){return 0;}';
const recover = 'int main(int n){return Resolve(Attempt(12 / n),Keep,Failure);}' +
    ' int Keep(int n){return n;} int Failure(int code){return -code;}';
const partial = 'public int main(int n){return Fold(n,0,Advance);} int Advance(int acc,int i){return acc+i;}';
const bindings = [
    {source: choice, offset: -1},
    {source: choice.replace('Keep,Zero', 'Keep,Absent'), token: 'Resolve'},
    {source: 'int main(int n){return Optional("bad",n).value;}', token: '"bad"'},
    {source: recover, offset: -1},
    {source: prefix + 'int main(int n){return Attempt(12 / n).unknown;}', token: 'unknown'},
    {source: 'T Id<T>(T n){return n;} public int main(int n){return Id(n);}', offset: -1},
    {source: 'ulong main(ulong n){return n + 18446744073709551615UL;}', offset: -1},
    {source: 'ulong main(ulong n){return n + 18446744073709551616UL;}', token: '18446744073709551616UL'},
    {source: 'int main(int n){return ParseInt(Trim(FormatInt(n)));}', offset: -1},
    {source: 'int main(int n){return ParseInt(42);}', token: '42'},
    {source: partial, offset: -2}
];

function expected({source, token, end, offset}) {
    if (end) return source.length;
    if (!token) return offset ?? -1;
    const at = source.indexOf(token);
    assert.ok(at >= 0 && at === source.lastIndexOf(token), 'Expected a unique token in ' + source);
    return at;
}

// Playwright runs this same function inside the page. Only inputs
// cross the boundary. The page fetches and instantiates both modules itself.
async function exercise({programs, extraSources, binder, compiler, create}) {
    if (!binder) {
        const fetchModule = async name => WebAssembly.compileStreaming(fetch(name));
        binder = await fetchModule('binder.wasm');
        compiler = await fetchModule('give-compiler.wasm');
        const loader = await import(new URL('BrowserWasm.Standalone.mjs', location.href));
        create = loader.createStandaloneCompiler;
    }
    const translate = create(compiler);
    const {memory, run} = new WebAssembly.Instance(binder).exports;
    const input = new Uint8Array(memory.buffer);
    const encoder = new TextEncoder();
    function diagnose(source) {
        const {read, written} = encoder.encodeInto(source, input);
        if (read !== source.length) throw new Error('Incomplete test input');
        return run(written);
    }
    const rows = [];
    let first;
    for (const {source, input} of programs) {
        const binding = diagnose(source);
        const {offset, bytes} = translate(source);
        const row = {binding, offset, result: null};
        if (bytes.length) {
            const module = new WebAssembly.Module(bytes);
            if (WebAssembly.Module.imports(module).length) throw new Error('Program needs a host');
            const program = new WebAssembly.Instance(module).exports;
            first ??= program;
            row.result = program.run(input);
        }
        rows.push(row);
    }
    const more = extraSources.map(diagnose);
    input.set([0xf0, 0x9f]);
    const malformed = run(2);
    return {rows, more, malformed, repaired: diagnose(programs[0].source), retained: first.run(7)};
}

const inputs = {
    programs: edits.map(({source, input = 7}) => ({source, input})),
    extraSources: bindings.map(row => row.source)
};
const targets = {
    rows: edits.map(row => ({binding: [0, expected(row)], offset: expected(row), result: row.result ?? null})),
    more: bindings.map(row => [0, expected(row)]),
    malformed: [5, 0],
    repaired: [0, -1],
    retained: [0, 9]
};
const binder = new WebAssembly.Module(readFileSync(assets['binder.wasm']));
assert.deepEqual(WebAssembly.Module.imports(binder), []);
assert.deepEqual(WebAssembly.Module.exports(binder), [
    {name: 'memory', kind: 'memory'}, {name: 'run', kind: 'function'}
]);
const compiler = new WebAssembly.Module(readFileSync(assets['give-compiler.wasm']));
const {createStandaloneCompiler: create} = await import(pathToFileURL(assets['BrowserWasm.Standalone.mjs']));
assert.deepEqual(await exercise({...inputs, binder, compiler, create}), targets);
console.log('PASS Node typed binding and independent compilation on', edits.length, 'edits,',
    bindings.length, 'binder controls, malformed input, repair and retained program');

const generic = 'T Id<T>(T x){return x;} public int main(int n){return Id(n);}';
const missing = prefix + 'public int main(int n){return Missing(n);}';
const contract = 'public int main(int n) requires(n>0){return n;}';
const badContract = contract.replace('requires(n', 'requires(result');
const optional = 'public int main(int n){return Optional(n != 0, 42 / n).value;}';
const badField = optional.replace('.value', '.missing');
const caught = 'public int main(int n){return Attempt(8 / (n - 7)).error;}';
const sequence = [
    generic, missing, partial, badContract, contract, invoice, optional, badField, caught,
    inferred, conflicting, explicit, wrongInput, projected, edited
];
const stages = [
    ['emission', 'accepted', '', -1, 0, [0, 7]],
    ['binding', 'refused', 'MS5106', missing.indexOf('Missing'), 7, null],
    ['binding', 'unsupported', '', partial.indexOf('main'), 4, null],
    ['binding', 'refused', 'MS5105', badContract.indexOf('result'), 6, null],
    ['emission', 'accepted', '', -1, 0, [0, 7]],
    ['emission', 'accepted', '', -1, 0, [0, 7]],
    ['emission', 'accepted', '', -1, 0, [0, 6]],
    ['binding', 'refused', 'MS5100', badField.indexOf('missing'), 7, null],
    ['emission', 'accepted', '', -1, 0, [0, 2]],
    ['emission', 'accepted', '', -1, 0, [0, 7]],
    ['binding', 'refused', 'GV2084', conflicting.indexOf('First'), 5, null],
    ['emission', 'accepted', '', -1, 0, [0, 7]],
    ['binding', 'refused', 'MS5108', wrongInput.indexOf('true'), 4, null],
    ['emission', 'accepted', '', -1, 0, [0, 11]],
    ['emission', 'accepted', '', -1, 0, [0, 9]]
];

async function exerciseBound({sequence, compileSource}) {
    if (!compileSource) {
        const entry = await import(new URL('bound/entry.mjs', location.href));
        compileSource = entry.compileSource;
    }
    return sequence.map(source => {
        const {stage, binding, offset, bytes} = compileSource(source);
        const result = bytes.length
            ? new WebAssembly.Instance(new WebAssembly.Module(bytes)).exports.run(7) : null;
        return [stage, binding.status, binding.code, offset, binding.width, result];
    });
}

const bound = name => join(root, 'bound', name);
checkCompilerNotices(bound('.'));
const {createBoundCompiler} = await import(pathToFileURL(bound('binding.mjs')));
const report = create(new WebAssembly.Module(readFileSync(bound('give-binding.wasm'))));
const emit = create(compiler);
const submitted = [];
const compileSource = createBoundCompiler(report, source => {
    submitted.push(source);
    return emit(source);
});
assert.deepEqual(await exerciseBound({sequence, compileSource}), stages);
assert.deepEqual(submitted, [generic, contract, invoice, optional, caught, inferred, explicit, projected, edited]);
assert.deepEqual(readFileSync(bound('give-compiler.wasm')), readFileSync(assets['give-compiler.wasm']));
console.log('PASS binding reports, refusal before emission, generic call and recovery');

if (browser) {
    const {chromium} = createRequire(import.meta.url)('playwright');
    const instance = await chromium.launch({executablePath: process.env.GIVE_CHROMIUM});
    try {
        const page = await instance.newPage({serviceWorkers: 'block'});
        const base = 'https://binding.invalid/';
        for (const name of ['entry.mjs', 'binding.mjs', 'BrowserWasm.Standalone.mjs',
            'compilerBackend.mjs', 'compilerDiagnostics.mjs', 'playground.mjs',
            'give-binding.wasm', 'give-compiler.wasm'])
            assets['bound/' + name] = bound(name);
        const requests = [];
        await page.route('**/*', route => {
            const request = route.request();
            const url = request.url();
            requests.push(url);
            if (!url.startsWith(base) || request.method() !== 'GET') return route.abort();
            const file = url.slice(base.length);
            if (!file) return route.fulfill({contentType: 'text/html', body: '<!doctype html><title>Give</title>'});
            if (!Object.hasOwn(assets, file)) return route.abort();
            return route.fulfill({path: assets[file],
                contentType: file.endsWith('.wasm') ? 'application/wasm' : 'text/javascript'});
        });
        await page.goto(base);
        assert.deepEqual(await page.evaluate(exercise, inputs), targets);
        assert.deepEqual(await page.evaluate(exerciseBound, {sequence}), stages);
        assert.deepEqual(requests.sort(), [base, ...Object.keys(assets).map(name => base + name)].sort());
        console.log('PASS offline binding and compilation in Chromium', instance.version());
    } finally {
        await instance.close();
    }
}
