// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// Use the checkout compiler and real saved cases. All writes are to a
// fresh directory outside the checkout, including the damaged copies.
const assert = require('node:assert/strict');
const {spawnSync} = require('node:child_process');
const {createHash} = require('node:crypto');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const {test} = require('node:test');

const check = require('./check.cjs');
const root = path.resolve(__dirname, '../..');
const booklet = path.join(root, 'examples/print/Booklet.gv');
test('the shipped Booklet matches the canonical source and Wasm descriptor', async () => {
    await check();
});

const read = file => JSON.parse(fs.readFileSync(file, 'utf8'));
const hash = data => createHash('sha256').update(data).digest('hex');

function folder(t) {
    const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'Give playground '));
    t.after(() => fs.rmSync(dir, {recursive:true,force:true}));
    return dir;
}

function pack(source, destination, refusal) {
    const shell = process.platform === 'win32' ? 'powershell.exe' : 'pwsh';
    const result = spawnSync(shell, ['-NoProfile','-NonInteractive','-File',path.join(__dirname,'Pack.ps1'),
        '-Source',source,'-Destination',destination], {cwd:path.dirname(source), encoding:'utf8', windowsHide:true});
    assert.ifError(result.error);
    const log = result.stdout + result.stderr;
    assert.equal(result.status,refusal ? 1 : 0,log);
    if (refusal) assert.match(log,refusal);
    else assert.equal(result.stderr,'',log);
}

function writeProject(file, text) {
    fs.writeFileSync(file,text);
    fs.writeFileSync(file+'.json',JSON.stringify({schema:'give.project.v3',source:path.basename(file)}));
}

test('a real project streams under a nested URL and a saved edit gets a fresh module', async t => {
    const dir = folder(t), input = path.join(dir,'Print shop.gv');
    const original = fs.readFileSync(booklet,'utf8');
    const text = '// 📐 A quoted "job"\r\n'+original.replace(/\r?\n/g,'\r\n');
    writeProject(input,'\uFEFF'+text);
    const first = path.join(dir,'original');
    pack(input,first);
    const program = read(path.join(first,'program.json'));
    assert.deepEqual(Object.keys(program).sort(),['source','url']);
    assert.equal(program.source,text);
    const url = new URL(program.url,'https://example.invalid/lessons/quote/program.json');
    const wasm = fs.readFileSync(path.join(first,program.url));
    const digest = hash(wasm);
    assert.equal(url.href,'https://example.invalid/lessons/quote/'+digest+'/GiveNumeric.wasm');
    assert.deepEqual(fs.readdirSync(first).sort(),[digest,'program.json'].sort());
    assert.deepEqual(fs.readdirSync(path.join(first,digest)).sort(),['GiveNumeric.wasm','api.json']);
    const api = read(path.join(first,digest,'api.json'));
    assert.equal(api.imageSha256,digest);
    const response = new Response(wasm,{headers:{'Content-Type':'application/wasm'}});
    const module = await WebAssembly.compileStreaming(response);
    assert.deepEqual(WebAssembly.Module.imports(module),[]);
    const {run} = (await WebAssembly.instantiate(module)).exports;
    const cases = read(booklet+'.tests.json');
    assert.equal(cases.schema,'give.tests.v1');
    assert.equal(cases.cases.length,9);
    for (const row of cases.cases) {
        const [status,value] = run(BigInt(row.input));
        if (row.failure) assert.equal(status,{Overflow:1,Contract:4}[row.failure]);
        else assert.deepEqual([status,String(value)],[0,row.value]);
    }
    assert.deepEqual(run(14n),[0,48n]);
    await t.test('verification rejects stale source, bad URLs, damaged images and unrelated files', async () => {
        const copy = path.join(dir,'copy');
        fs.cpSync(first,copy,{recursive:true});
        const info = path.join(copy,'program.json'), file = path.join(copy,program.url);
        const metadata = path.join(copy,digest,'api.json');
        const verify = () => check(copy,input);
        assert.equal(await verify(),digest);
        fs.writeFileSync(info,JSON.stringify({...program,source:'changed'}));
        await assert.rejects(verify,/displayed Give source/);
        fs.writeFileSync(info,JSON.stringify({...program,url:'../GiveNumeric.wasm'}));
        await assert.rejects(verify,/relative/);
        fs.writeFileSync(info,JSON.stringify(program));
        fs.writeFileSync(file,wasm.subarray(1));
        await assert.rejects(verify,/URL digest mismatch/);
        fs.writeFileSync(file,wasm);
        fs.writeFileSync(metadata,JSON.stringify({...api,imageSha256:'0'.repeat(64)}));
        await assert.rejects(verify,/Compiler image digest mismatch/);
        fs.writeFileSync(metadata,JSON.stringify(api));
        await assert.rejects(check(copy,input,input),/Plan digest mismatch/);
        fs.writeFileSync(path.join(copy,'unrelated.txt'),'');
        await assert.rejects(verify,/unrelated\.txt/);
    });
    const second = path.join(dir,'edited');
    writeProject(input,text.replace('Job(pages, 12)','Job(pages, 10)'));
    pack(input,second);
    const edited = read(path.join(second,'program.json'));
    assert.notEqual(edited.url,program.url);
    const next = await WebAssembly.instantiate(fs.readFileSync(path.join(second,edited.url)));
    assert.deepEqual(next.instance.exports.run(14n),[0,40n]);
    assert.deepEqual(run(14n),[0,48n]);
    pack(input,first,/already exists/i);
    assert.equal(hash(fs.readFileSync(path.join(first,program.url))),digest);
    assert.deepEqual(read(path.join(first,'program.json')),program);
});

test('missing, invalid and incompatible inputs never publish a package', t => {
    const dir = folder(t), source = path.join(dir,'Bad.gv'), out = path.join(dir,'out');
    const refuse = (file,pattern) => {
        pack(file,out,pattern);
        assert(!fs.existsSync(out));
    };
    refuse(source,/Bad\.gv/);
    fs.writeFileSync(source,'int main(int n) { return n; }');
    refuse(source,/Bad\.gv\.json/);
    fs.writeFileSync(source+'.json','{"schema":"give.project.v3","source":"Wrong.gv"}');
    refuse(source,/source/i);
    writeProject(source,'int main(int n) { return ; }');
    refuse(source,/(?:MS|GV)\d{4}/);
    writeProject(source,'int main() { return 5; }');
    refuse(source,/int main\(int\)/);
    refuse(path.join(root,'examples/learn/Hello.gv'),/int main\(int\)/);
    assert.deepEqual(fs.readdirSync(dir).sort(),['Bad.gv','Bad.gv.json']);
});
