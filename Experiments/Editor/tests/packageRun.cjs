// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const execFile = require('node:util').promisify(require('node:child_process').execFile);
const {createHash} = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');
const {pathToFileURL} = require('node:url');

const root = path.resolve(__dirname,'../../..');
// Both the stdio suite and the VS Code extension host construct these modules.
// Keep the host event loop free while the checkout builds and packs each input.
const give = async (...args) =>
    (await execFile(path.join(root,'give'),args,{cwd:root,encoding:'buffer'})).stdout;
const entry = 'Incursa.Ids.Read';
const alphabet = '0123456789ABCDEFGHJKMNPQRSTVWXYZ';
async function fixture(dir) {
    fs.mkdirSync(dir,{recursive:true});
    const write = (name,text) => {
        const file = path.join(dir,name);
        fs.writeFileSync(file,text);
        return file;
    };
    const copy = file => write(path.basename(file),fs.readFileSync(path.join(root,file)));
    const sources = ['Codec','Parse'].map(n => copy('examples/fastid/library/' + n + '.gv'));
    sources.push(write('Consumer.gv',`namespace Incursa.Ids;
public ParsedId Read(string input) {
    var parsed = TryParse(input);
    return ParsedId(parsed.ok, parsed.value, Alphabet);
}`));
    const manifest = name => write(name + '.json',JSON.stringify({schema:'give.project.v3',source:name}));
    manifest('Consumer.gv');
    const specs = [['Incursa.Parsing','Parsing/Integers.gv'],['Give.Characters','Characters/Characters.gv']];
    const modules = [];
    for (const [name,source] of specs) {
        const file = copy('Experiments/TypesBcl/' + source);
        manifest(path.basename(file));
        const bytes = await give('pack',name,file);
        modules.push({file:write(name + '.json',bytes),sha256:createHash('sha256').update(bytes).digest('hex')});
    }
    return {sources,modules};
}

async function protocol(session) {
    const dir = fs.mkdtempSync(path.join(root,'tmp/editor-pins.'));
    const docs = [];
    try {
        const {sources,modules} = await fixture(dir);
        async function open(file) {
            const doc = {uri:pathToFileURL(file).href,version:1};
            docs.push(doc);
            await session.sendNotification('textDocument/didOpen',{textDocument:{...doc,languageId:'monadsharp',text:fs.readFileSync(file,'utf8')}});
            if (fs.existsSync(file+'.json')) await session.sendRequest('monadsharp/giveProject',{
                textDocument:doc,manifest:fs.readFileSync(file+'.json','utf8')});
        }
        for (const file of sources) await open(file);
        const pins = modules.map(({file,sha256}) => ({sha256,bytes:fs.readFileSync(file).toString('base64')}));
        const bind = (items = pins) => session.sendRequest('monadsharp/givePackage',{
            textDocuments:docs, library:{modules:items,recordEntries:[entry]}});
        const {id,valid} = await bind();
        assert.equal(valid,true);
        const run = (textDocuments = docs) => session.sendRequest('monadsharp/givePackagePlan',{textDocuments,id});
        const original = await run();
        assert.deepEqual(original.entries,[entry]);
        const expected = await give('package','--record-entry',entry,...modules.flatMap(m=>['--module',m.file,m.sha256]),...sources);
        assert.deepEqual(Buffer.from(original.bytes,'base64'),expected);
        await assert.rejects(bind([{...pins[0],sha256:pins[1].sha256}]),e=>e.code===-32602);
        await assert.rejects(bind([pins[0],pins[0]]),e=>e.code===-32602);
        assert.deepEqual(await run(),original);
        await assert.rejects(run(docs.slice(1)),e=>e.code===-32801);
        await assert.rejects(run([docs[0],...docs]),e=>e.code===-32801);
        const stale = docs.map(d=>({...d}));
        const change = (text, doc = docs[0]) => session.sendNotification('textDocument/didChange',
            {textDocument:{uri:doc.uri,version:++doc.version},contentChanges:[{text}]});
        const codec = fs.readFileSync(sources[0],'utf8');
        await change(codec.replace('Alphabet =','Missing ='));
        await assert.rejects(run(stale),e=>e.code===-32801);
        await assert.rejects(run(),e=>e.code===-32602);
        await change(codec.replace(alphabet,'new' + alphabet));
        assert.notEqual((await run()).bytes,original.bytes);
        await change(codec);
        assert.deepEqual(await run(),original);
        assert.equal((await bind()).valid,true);
        await assert.rejects(run(),e=>e.code===-32801);
        // Rebind the exact same consumer against editable source namespaces.
        const integers = path.join(dir,'Integers.gv');
        await open(integers);
        await open(path.join(dir,'Characters.gv'));
        const source = await bind([]);
        assert.equal(source.valid,true);
        const editable = () => session.sendRequest('monadsharp/givePackagePlan',{textDocuments:docs,id:source.id});
        const before = await editable();
        const library = fs.readFileSync(integers,'utf8');
        await change(library.replace('TryParseInt64(', 'BadName('),docs[3]);
        await assert.rejects(editable(),e=>e.code===-32602);
        await change(library.replace('ReadInt64(input, false)', 'ReadInt64(input, true)'),docs[3]);
        assert.notEqual((await editable()).bytes,before.bytes);
        await change(library,docs[3]);
        assert.deepEqual(await editable(),before);
        console.log('PASS FastId pinned plan matches CLI, stale binding and edits rejected, editable library repair');
    } finally {
        for (const doc of docs) await session.sendNotification('textDocument/didClose',{textDocument:doc});
        fs.rmSync(dir,{recursive:true,force:true});
    }
}
module.exports = {fixture,protocol,entry,alphabet};
