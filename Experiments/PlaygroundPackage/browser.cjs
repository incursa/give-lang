// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// Serve only the Booklet fixture on loopback. A real browser must resolve
// the descriptor below a non-root path and stream the module over HTTP.
const assert = require('node:assert/strict');
const {execFile} = require('node:child_process');
const {promisify} = require('node:util');
const fs = require('node:fs');
const http = require('node:http');
const os = require('node:os');
const path = require('node:path');
const check = require('./check.cjs');

async function browserTest(browser) {
    const directory = path.join(__dirname,'Booklet');
    const source = path.resolve(__dirname,'../../examples/print/Booklet.gv');
    const digest = await check();
    const tests = JSON.parse(fs.readFileSync(source+'.tests.json','utf8'));
    assert.equal(tests.cases.length,9);
    const page = `<!doctype html><title>Waiting</title>
<script type="module">
try {
    const response = await fetch('./program.json');
    const program = await response.json();
    const module = await WebAssembly.compileStreaming(fetch(new URL(program.url,response.url)));
    const {run} = (await WebAssembly.instantiate(module)).exports;
    for (const row of ${JSON.stringify(tests.cases)}) {
        const [status,value] = run(BigInt(row.input));
        const expected = row.failure ? {Overflow:1,Contract:4}[row.failure] : 0;
        if (status !== expected || typeof value !== 'bigint' || (!status && String(value) !== row.value))
            throw new Error('Unexpected result for ' + row.input);
    }
    document.title = 'Passed all orders';
} catch (error) {
    document.title = String(error);
}
</script>`;
    const folder = '/examples/print/';
    const files = new Map([
        [folder,['text/html; charset=utf-8',page]],
        [folder+'program.json',['application/json',fs.readFileSync(path.join(directory,'program.json'))]],
        [folder+digest+'/GiveNumeric.wasm',['application/wasm',fs.readFileSync(path.join(directory,digest,'GiveNumeric.wasm'))]]
    ]);
    const server = http.createServer((request,response)=>{
        const file = files.get(request.url);
        if (!file) return response.writeHead(404).end();
        response.writeHead(200,{'Content-Type':file[0]}).end(file[1]);
    });
    const profile = fs.mkdtempSync(path.join(os.tmpdir(),'Give browser '));
    try {
        await new Promise((resolve,reject)=>server.once('error',reject).listen(0,'127.0.0.1',resolve));
        const url = 'http://127.0.0.1:'+server.address().port+folder;
        const result = await promisify(execFile)(browser,[
            '--headless','--disable-background-networking','--no-first-run','--no-default-browser-check',
            '--disable-sync','--disable-gpu','--user-data-dir='+profile,
            '--virtual-time-budget=15000','--dump-dom',url
        ],{timeout:120000,windowsHide:true});
        if (result.stderr) process.stderr.write(result.stderr);
        assert.match(result.stdout,/<title>Passed all orders<\/title>/);
        console.log('PASS browser streamed the packaged Booklet module and ran all 9 cases');
    } finally {
        server.close();
        fs.rmSync(profile,{recursive:true,force:true,maxRetries:5,retryDelay:200});
    }
}

if (process.argv.length !== 3) throw new Error('Usage: node browser.cjs CHROMIUM_EXECUTABLE');
browserTest(process.argv[2]).catch(error=>{console.error(error); process.exitCode=1;});
