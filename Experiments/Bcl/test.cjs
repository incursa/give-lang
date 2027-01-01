// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Compile real app packages. Check their two hosts against independent integer calculations.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { spawnSync } = require('node:child_process');
require('../Apps/browser.js');

const root = path.resolve(__dirname, '../..');
const bin = path.join(__dirname, 'bin/Release/net10.0');
const driver = path.join(bin, 'Bcl.dll');
const host = path.join(bin, 'Apps.dll');
fs.mkdirSync(path.join(root, 'tmp'), {recursive: true});
const work = fs.mkdtempSync(path.join(root, 'tmp/bcl-test-'));
const byte = x => Math.max(0, Math.min(x, 255));
const pack = (r, g, b) => byte(r) * 65536 + byte(g) * 256 + byte(b);
const rgb = x => [(x >>> 16) & 255, (x >>> 8) & 255, x & 255];
let paired = 0, wasmOnly = 0;

function dotnet(args, reject) {
    const run = spawnSync('dotnet', args, { encoding: 'utf8', timeout: 30000 });
    if (run.error) throw run.error;
    assert.equal(run.status, reject ? 1 : 0, run.stderr || run.stdout);
    if (reject) assert.match(run.stderr, reject);
    return run.stdout;
}

function fixture(name, calls) {
    const file = path.join(work, name + '.msf');
    const inputs = ['a', 'b', 'c'].map(name => ({name, label: name, value: 0}));
    const lines = ['int main() {', ...inputs.map(i => 'var ' + i.name + ' = read(input.' + i.name + ');')];
    for (const [key, expression] of Object.entries(calls)) {
        lines.push('var v_' + key + ' = ' + expression + ';');
        lines.push('var w_' + key + ' = write(output.' + key + ', v_' + key + ');');
    }
    // Exercise a parameter collision, a local collision and a collision with the generated spelling.
    lines.unshift('type x(int);');
    lines.push('return a;', '}', 'int red(){return 1;}', 'int __bcl_x(){return 2;}',
        '// int BclMin(int x, int y) without a final newline');
    fs.writeFileSync(file, lines.join('\r\n'));
    const outputs = Object.fromEntries(Object.keys(calls).map(k => [k, k]));
    fs.writeFileSync(path.join(work, name + '.app.json'),
        JSON.stringify({ title: name, description: name, inputs, outputs }));
    return file;
}

function compile(file) {
    const dir = path.join(work, path.basename(file, '.msf'));
    const out = path.join(dir, 'composed.msf');
    dotnet([driver, 'build', file, out]);
    const original = fs.readFileSync(file, 'utf8');
    const source = fs.readFileSync(out, 'utf8');
    assert.ok(source.startsWith(original + '\n\n'));
    dotnet([driver, 'build', file, out]);
    assert.equal(fs.readFileSync(out, 'utf8'), source);
    dotnet([host, 'build', out, dir]);
    const { graph, manifest, sites } = JSON.parse(fs.readFileSync(path.join(dir, 'app.json')));
    const lines = source.split(/\r\n?|\n/);
    assert.equal(Object.keys(sites).length, graph.nodes.length);
    for (const node of graph.nodes) {
        const site = sites[node.id];
        assert.equal(site.function, node.function);
        assert.equal(site.calls.at(-1), node.function);
        assert.equal(site.callLines.length, site.calls.length - 1);
        assert.ok(site.line > 0 && site.endLine <= lines.length);
        for (const [i, line] of site.callLines.entries())
            assert.ok(lines[line - 1].includes(site.calls[i + 1] + '('), node.id);
    }
    assert.ok(Object.values(sites).some(s => s.calls.length >= 3));
    const mod = new WebAssembly.Module(fs.readFileSync(path.join(dir, 'app.wasm')));
    assert.deepEqual(WebAssembly.Module.imports(mod), []);
    const evaluate = new WebAssembly.Instance(mod).exports.eval;
    return async (values, result, expected, both = true) => {
        const check = report => {
            const writes = report.events.filter(e => e.kind === 'ok' && e.resource in manifest.outputs);
            const successes = Object.entries(expected).filter(([, v]) => v !== null);
            const failures = Object.keys(expected).length - successes.length;
            assert.equal(report.result, result);
            assert.equal(report.success, failures === 0);
            assert.equal(writes.length, successes.length);
            assert.deepEqual(Object.fromEntries(writes.map(e => [e.resource, e.value])), Object.fromEntries(successes));
            assert.deepEqual(report.events.filter(e => e.kind === 'failed').map(e => e.error),
                Array(failures).fill('explicit'));
        };
        check(await runApp(graph, manifest, evaluate, values));
        if (both) {
            const args = Object.entries(values).map(([k, v]) => k + '=' + v);
            check(JSON.parse(dotnet([path.join(dir, 'Apps.dll'), '--json', ...args])));
            paired++;
        } else wasmOnly++;
    };
}

function rejections() {
    const input = path.join(work, 'bad.msf'), output = path.join(work, 'unchanged.msf');
    const sidecar = path.join(work, 'unchanged.app.json');
    fs.writeFileSync(output, 'old source');
    fs.writeFileSync(sidecar, 'old manifest');
    fs.writeFileSync(path.join(work, 'bad.app.json'), '{"title":"X","description":"Y","inputs":[],"outputs":{}}');
    const good = 'int main(){return 1;}';
    for (const [text, error] of [
        ['type BclMax(int);\n' + good, /bad\.msf\(1,6\).*BCL001/],
        [good + '\nint BclAbs(int x){return x;}', /bad\.msf\(2,5\).*BCL001/],
        [good + '/*', /MS1002/],
        ['int main(){return 1;', /MS2\d+/],
        ['int main(){var BclMin=1;return BclMin;}', /MS3035/],
        ['int main(){var x=1;var y=BclMax(x);return y;}', /MS3013/],
        ['type Id(int); int main(){var x=1;var id=Id(x);var y=BclAbs(id);return y;}', /MS3040/],
        ['int main(){var x=1;var y=bclabs(x);return y;}', /MS3011/],
        ['int main(){var n=read(input.missing);return n;}', /Unknown or repeated input/],
        ['fn main(){return {};}', /MS3030/],
        ['int main(){var x=0;' + Array.from({length: 16}, (_, i) =>
            'var v' + i + '=BclMax(x,x);').join('') + 'return x;}', /1\.\.256/]
    ]) {
        fs.writeFileSync(input, text);
        dotnet([driver, 'build', input, output], error);
        assert.equal(fs.readFileSync(output, 'utf8'), 'old source');
        assert.equal(fs.readFileSync(sidecar, 'utf8'), 'old manifest');
    }
    dotnet([driver, 'build', input, input], /separate/);
    fs.writeFileSync(input, good);
    fs.writeFileSync(path.join(work, 'bad.app.json'), '{"title":"X","title":"Y"}');
    dotnet([driver, 'build', input, output], /Duplicate/);
    assert.equal(fs.readFileSync(output, 'utf8'), 'old source');
    assert.equal(fs.readFileSync(sidecar, 'utf8'), 'old manifest');
}

async function test() {
    rejections();
    const adjust = compile(path.join(__dirname, 'sample/brightness.msf'));
    const numbers = compile(fixture('numbers', {
        small: 'BclMin(a,b)', large: 'BclMax(a,b)', sign: 'BclSign(a)', magnitude: 'BclAbs(a)',
        bounded: 'BclClamp(c,a,b)', less: 'BclLess(a,b)', negative: 'BclNegative(a)'
    }));
    const colors = compile(fixture('colors', {
        red: 'BclRed(a)', green: 'BclGreen(a)', blue: 'BclBlue(a)', packed: 'BclPackRgb(a,b,c)',
        color: 'BclRgb24(a)', channel: 'BclByte(a)', upper: 'BclByteUpper(a)', checked: 'BclRequireByte(a)', checkedrgb: 'BclRequireRgb24(a)'
    }));
    const min = -2147483648, max = 2147483647;
    async function run(a, b, c, both) {
        await numbers({a,b,c}, a, {
            small: Math.min(a,b), large: Math.max(a,b), sign: Math.sign(a), magnitude: Math.min(max,Math.abs(a)),
            bounded: a > b ? null : Math.max(a, Math.min(c,b)), less: +(a < b), negative: +(a < 0)
        }, both);
        const [red,green,blue] = rgb(a);
        await colors({a,b,c}, a, {
            red, green, blue, packed: pack(a,b,c), color: a & 0xffffff, channel: byte(a), upper: Math.min(a,255),
            checked: a >= 0 && a <= 255 ? a : null, checkedrgb: a >= 0 && a <= 0xffffff ? a : null
        }, both);
        const expected = pack(red + b, green + b, blue + b);
        await adjust({color:a,offset:b}, expected, {colorcode:expected}, both);
    }
    for (const triple of [[min,max,0],[max,min,1],[min,min,max],[max,max,min],[-1,0,1],[0,0,0],[1,2,-1],
        [255,256,257],[256,-1,255],[0xffffff,0,1],[0x1000000,-255,1],[0x336699,24,100],[-2147483647,0,1]])
        await run(...triple,true);
    let seed = 0x5eed;
    function next() { return seed = (Math.imul(seed,1664525) + 1013904223) | 0; }
    for (let i = 0; i < 512; i++) await run(next(),next(),next(),false);
    console.log('PASS 13 build rejections, 3 package maps, '+paired+' paired CIL/Wasm and '+wasmOnly+' extra Wasm runs');
}

test().catch(error => { console.error(error); process.exitCode = 1; })
    .finally(() => fs.rmSync(work, {recursive:true, force:true}));
