// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Run after build.sh. Exercise the packaged .NET and browser artifacts with
// separate schedulers. Compare settled outcomes without imposing a global order
// on independent work. Timings are observations, never acceptance criteria.
const path = require('node:path');
const fs = require('node:fs');
const assert = require('node:assert/strict');
const { execFile } = require('node:child_process');
const exec = require('node:util').promisify(execFile);
const root = path.resolve(__dirname, '../../tmp/apps');
require('./browser.js');

async function check(name, overrides = {}, fail = null, ignoreCancel = null, maxReads=256) {
    const dir = path.join(root, name);
    const args = ['Apps.dll', '--json', ...Object.entries(overrides).map(([k,v]) => k+'='+v)];
    args.push('--max-reads', String(maxReads));
    if (fail) args.push('--fail', fail);
    if (ignoreCancel) args.push('--ignore-cancel', ignoreCancel);
    const { manifest, graph } = JSON.parse(fs.readFileSync(path.join(dir, 'app.json'), 'utf8'));
    const values = Object.fromEntries(manifest.inputs.map(i => [i.name, i.value]));
    const wasm = fs.readFileSync(path.join(dir, 'app.wasm'));
    const module = new WebAssembly.Module(wasm);
    assert.deepEqual(WebAssembly.Module.imports(module), []);
    const evaluate = new WebAssembly.Instance(module).exports.eval;
    const [browser, cil] = await Promise.all([
        runApp(graph, manifest, evaluate, Object.assign(values, overrides), {fail, ignoreCancel, maxReads}),
        exec('dotnet', args, {cwd:dir, timeout:20000}).then(p => JSON.parse(p.stdout))
    ]);
    const outcomes = report => report.events.map(({id,kind,resource,value,error}) =>
        JSON.stringify([id,kind,resource,value,error])).sort();
    assert.equal(browser.result, cil.result);
    assert.equal(browser.success, cil.success);
    assert.deepEqual(outcomes(browser), outcomes(cil));
    for (const run of [browser, cil]) {
        const pos = (kind, resource) => run.events.findIndex(e =>
            e.kind === kind && (resource === undefined || resource === e.resource));
        assert.equal(pos('drain'), run.events.length-1);
        if (name.startsWith('trip')) {
            let active=0, peak=0;
            for(const e of run.events) if(['flight','hotel','car'].includes(e.resource)){
                if(e.kind==='start') peak=Math.max(peak,++active);
                if(e.kind==='ok'||e.kind==='failed') active--;
            }
            assert.equal(active,0);
            assert.equal(peak,name==='trip-serial'?1:Math.min(3,maxReads));
            assert.equal(run.result,fail?null:550);
            if(fail) assert.equal(pos('start','hotel')<0,name==='trip-serial');
        }
        if (name.startsWith('dashboard')) {
            if (name === 'dashboard-serial' && fail === 'standard')
                assert.equal(pos('start','express'), -1);
            else assert.equal(pos('start','express') < pos(fail?'failed':'ok','standard'), name==='dashboard');
        }
        if (name === 'shared-quote') {
            if (values.units < 10) assert(pos('publish') >= 0 && pos('publish') < pos('ok', 'review'));
            if (values.units < 10 && !values.review)
                assert(pos('cancel-request','remote') > pos('ok','review'));
            else assert.equal(pos('cancel-request'), -1);
        }
    }
    return browser;
}

// At capacity one a ready read wins over an earlier read gated by a constant.
// Re-evaluate demand before spending the next slot.
async function checkAdmission() {
    const dir = fs.mkdtempSync(path.join(root, 'admission-'));
    try {
        const source = path.join(dir, 'order.msf');
        fs.writeFileSync(source, `int main() {
    var unused = Early();
    var needed = read(input.second);
    return needed;
}
serial int Early() {
    var gate = 1;
    var pending = read(input.first);
    return pending;
}`);
        fs.writeFileSync(path.join(dir, 'order.app.json'), JSON.stringify({
            title: 'Read admission', description: 'Ready before gated', outputs: {},
            inputs: [
                {name:'first', label:'Unused', value:1, delayMs:100, provider:'timer'},
                {name:'second', label:'Required', value:22, delayMs:50}
            ]
        }));
        const host = path.join(__dirname, 'bin/Release/net10.0/Apps.dll');
        await exec('dotnet', [host, 'build', source, dir]);
        const result = await check(path.basename(dir), {}, null, null, 1);
        assert.equal(result.result, 22);
        assert.deepEqual(result.events.filter(e => e.resource === 'first').map(e => [e.kind,e.error]),
            [['canceled','unused before start']]);
    } finally {
        fs.rmSync(dir, {recursive:true, force:true});
    }
}

(async () => {
    let count = 0;
    for (const [left, right] of [[6,7], [-7,3], [9,0], [-2147483648,-1], [2147483647,2]]) {
        const a=BigInt(left), b=BigInt(right);
        const expected = [a+b,a-b,a*b,b?a/b:null,b?a%b:null];
        for (let op=1;op<=5;op++) {
            const got = await check('calculator',{left,op,right});
            const value = expected[op-1];
            assert.equal(got.result, value === null ? null : Number(BigInt.asIntN(32,value)));
            assert.equal(got.success, value !== null);
            count++;
        }
    }
    for (const jobs of [
        [['trip'],['trip',{},null,null,2],['trip',{},'flight',null,1],['trip-serial'],['trip-serial',{},'flight']],
        [['slow-quote'],['slow-quote',{},null,null,1],['slow-quote',{number:10}]],
        [['quote'],['quote',{number:10}],['quote',{},'remote','remote']],
        [['dashboard'],['dashboard-serial'],['dashboard',{},'standard'],['dashboard-serial',{},'standard']],
        [['shared-quote'],['shared-quote',{review:0}],['shared-quote',{review:0,units:10}]]
    ]) {
        await Promise.all(jobs.map(args => check(...args)));
        count+=jobs.length;
    }
    await checkAdmission();
    console.log('PASS '+count+' paired CIL and browser Wasm executions across eight programs plus admission test');
})().catch(e => {console.error(e);process.exitCode=1});
