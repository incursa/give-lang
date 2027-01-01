// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// Validate the static files without a web server or any checkout modules.
const assert = require('node:assert/strict');
const {createHash} = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');

const hash = bytes => createHash('sha256').update(bytes).digest('hex');
const text = bytes => new TextDecoder('utf-8',{fatal:true}).decode(bytes);

async function check(directory, source, plan) {
    // The shipped example uses the Git blob's LF text even on CRLF checkouts.
    // For a new build compare the exact snapshot supplied by the packager.
    let expected;
    if (directory === undefined) {
        directory = path.join(__dirname,'Booklet');
        expected = text(fs.readFileSync(path.resolve(__dirname,'../../examples/print/Booklet.gv'))).replace(/\r\n/g,'\n');
    } else expected = text(fs.readFileSync(source));
    const descriptor = JSON.parse(text(fs.readFileSync(path.join(directory,'program.json'))));
    assert.deepEqual(Object.keys(descriptor).sort(),['source','url']);
    assert.equal(typeof descriptor.url,'string');
    const match = /^\.\/([a-f0-9]{64})\/GiveNumeric\.wasm$/.exec(descriptor.url);
    assert(match, 'Expected a relative, content-addressed GiveNumeric.wasm URL.');
    const digest = match[1], image = path.join(directory,digest);
    assert.deepEqual(fs.readdirSync(directory).sort(),[digest,'program.json'].sort());
    assert.deepEqual(fs.readdirSync(image).sort(),['GiveNumeric.wasm','api.json']);
    assert.equal(descriptor.source,expected,'The displayed Give source differs.');
    for (const file of ['program.json',digest,path.join(digest,'api.json'),path.join(digest,'GiveNumeric.wasm')])
        assert(!fs.lstatSync(path.join(directory,file)).isSymbolicLink(),'Package files must be self-contained.');
    const api = JSON.parse(text(fs.readFileSync(path.join(image,'api.json'))));
    assert.deepEqual([api.schema,api.target,api.program,api.file,api.input,api.output,api.cilSha256],
        ['give.compilation.v1','wasm','numeric','GiveNumeric.wasm','int','int',null]);
    assert.match(api.planSha256,/^[a-f0-9]{64}$/);
    if (plan) assert.equal(api.planSha256,hash(fs.readFileSync(plan)),'Plan digest mismatch.');
    const bytes = fs.readFileSync(path.join(image,api.file));
    assert.equal(hash(bytes),digest,'Module URL digest mismatch.');
    assert.equal(api.imageSha256,digest,'Compiler image digest mismatch.');
    const module = await WebAssembly.compileStreaming(new Response(bytes,{
        headers:{'Content-Type':'application/wasm'}
    }));
    assert.deepEqual(WebAssembly.Module.imports(module),[]);
    assert.deepEqual(WebAssembly.Module.exports(module),[{name:'run',kind:'function'}]);
    const instance = await WebAssembly.instantiate(module);
    assert.equal(instance.exports.run.length,1,'Expected exactly one input.');
    return digest;
}

module.exports = check;
if (require.main === module) {
    const args = process.argv.slice(2);
    if (args.length === 1 || args.length > 3) {
        console.error('Usage: node check.cjs [PACKAGE_DIRECTORY SOURCE.gv [PLAN.json]]');
        process.exitCode = 2;
    } else check(...args).then(digest=>console.log('PASS playground WebAssembly SHA-256',digest))
        .catch(error=>{ console.error(error); process.exitCode=1; });
}
