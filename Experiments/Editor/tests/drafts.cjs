// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const {once} = require('node:events');

module.exports = async (session, updates) => {
    const sample = 'int main(){ Console.WriteLine("Hello!"); }';
    const heading = 'namespace Learn;\nimport Give.Console;\n\npublic ';
    let doc, text;
    const send = (method, extra={}) => session.sendRequest('monadsharp/'+method, {textDocument:doc, ...extra});
    async function diagnostics(action) {
        const pending = once(updates,'update');
        await action();
        const [reply] = await pending;
        assert.equal(reply.uri,doc.uri);
        assert.equal(reply.version,doc.version);
        return reply.diagnostics;
    }
    function open(uri, value) {
        doc = {uri,version:1};
        text = value;
        return diagnostics(()=>session.sendNotification('textDocument/didOpen',{
            textDocument:{...doc,languageId:'monadsharp',text}
        }));
    }
    function edit(value) {
        ++doc.version;
        text = value;
        return diagnostics(()=>session.sendNotification('textDocument/didChange',{
            textDocument:doc,contentChanges:[{text}]
        }));
    }
    async function close() {
        const done = once(updates,'update');
        await session.sendNotification('textDocument/didClose',{textDocument:doc});
        const [cleared] = await done;
        assert.equal(cleared.uri,doc.uri);
        assert.deepEqual(cleared.diagnostics,[]);
    }
    const choose = profile=>diagnostics(()=>send('selectProfile',{profile}));
    const attach = manifest=>diagnostics(()=>send('giveProject',{manifest}));
    const fixes = (range,only=['quickfix'])=>session.sendRequest('textDocument/codeAction',
        {textDocument:doc,range,context:{diagnostics:[],only}});
    const point = {line:0,character:0};
    async function corrected(range) {
        const items = await fixes(range);
        assert.equal(items.length,1);
        const [fix] = items;
        assert.equal(fix.title,'Complete Give console program');
        assert.equal(fix.kind,'quickfix');
        assert.equal(fix.command,undefined);
        assert.equal(fix.edit.documentChanges.length,1);
        const [change] = fix.edit.documentChanges;
        assert.deepEqual(change.textDocument,doc);
        const lines = [0];
        for (let i=0;i<text.length;++i) if (text[i]==='\n') lines.push(i+1);
        let result = text;
        for (const {range:{start,end},newText} of change.edits.reverse()) {
            assert.deepEqual(start,end); // insertions only
            const at = lines[start.line]+start.character;
            result = result.slice(0,at)+newText+result.slice(at);
        }
        return result;
    }
    for (const uri of ['untitled:Untitled-1','untitled:/Draft.gv','file:///offline/One.gv','file:///offline/Two.give']) {
        assert.deepEqual(await open(uri,''),[]);
        assert.equal(await send('profile'),'give-draft');
        let ds = await edit(sample);
        assert.deepEqual(ds.map(d=>d.code),['GV2021','GV2040']);
        assert(ds.every(d=>d.source==='Give'));
        assert.match(ds[0].message,/namespace Learn;.*import Give.Console;.*public int main/);
        assert.match(ds[1].message,/return 0;/);
        assert.equal(ds[0].range.start.character,sample.indexOf('WriteLine'));
        assert.deepEqual(await fixes(ds[0].range,['refactor']),[]);
        assert.deepEqual(await fixes({start:point,end:point}),[]);
        const repaired = await corrected(ds[0].range);
        assert.equal(repaired,heading+sample.replace(' }',' return 0; }'));
        assert.equal(await corrected(ds[1].range),repaired);
        assert.deepEqual(await edit(repaired),[]);
        assert.deepEqual(await fixes(ds[0].range),[]);
        await assert.rejects(send('run'),e=>e.code===-32803 && /Give Project/.test(e.message));
        await assert.rejects(send('profile',{expectedManifest:null,describeEntry:true}),e=>e.code===-32803);
        if (uri.startsWith('untitled:')) {
            await assert.rejects(send('giveProject',{manifest:'{}'}),e=>e.code===-32602);
        } else {
            const manifest = JSON.stringify({schema:'give.project.v3',source:uri.split('/').pop()});
            assert.deepEqual(await attach(manifest),[]);
            assert.deepEqual(await send('profile',{expectedManifest:manifest,describeEntry:true}),
                {inputs:0,output:'int',consoleApp:true});
            ds = await edit(sample);
            assert.equal(await corrected(ds[0].range),repaired);
            assert.equal((await attach('{}'))[0].code,'GVEDITOR');
            assert.deepEqual(await fixes(ds[0].range),[]);
            assert.deepEqual((await attach(null)).map(d=>d.code),['GV2021','GV2040']);
            await assert.rejects(send('profile',{expectedManifest:manifest}),e=>e.code===-32801);
        }
        assert.deepEqual(await edit('int main(){return 9;}'),[]);
        assert.deepEqual(await choose('integer'),[]);
        assert.equal((await send('run')).reference.values.result,9);
        await choose('auto');
        assert.equal(await send('profile'),'give-draft');
        await assert.rejects(send('run'),e=>e.code===-32803);
        await close();
    }
    await open('untitled:Scratch','');
    const line = '\tConsole.WriteLine("🌊"); // keep this\r\n';
    const block = '// notes\r\nint main(){\r\n'+line+'}\r\n';
    let ds = await edit(block);
    assert.equal(await corrected(ds[0].range),block.replace('int main',heading.replaceAll('\n','\r\n')+
        'int main').replace('}', '\treturn 0;\r\n}'));
    const missing = await edit('int main(){var x=1;}');
    assert(missing.some(d=>d.code==='GV2040' && !d.message.includes('return 0;')));
    for (const d of missing) assert.deepEqual(await fixes(d.range),[]);
    const imported = heading+sample;
    ds = await edit(imported);
    assert.equal(await corrected(ds[0].range),imported.replace(' }',' return 0; }'));
    const declared = 'namespace Demo; public '+sample.replace(' }',' return 7; }');
    ds = await edit(declared);
    assert.equal(await corrected(ds[0].range),declared.replace('public','import Give.Console;\n\npublic'));
    for (const supported of [sample.replace('"Hello!"','7'),
        sample.replace('Console.WriteLine("Hello!");','int x = 5; Console.WriteLine("Value: " + x);'),sample.replace('WriteLine','Write'),
        sample.replace('Console.WriteLine("Hello!");','int c = Console.Read(); Console.WriteLine(c);')]) {
        ds = await edit(supported);
        assert(ds.length);
        const proposal = await corrected(ds[0].range);
        assert(proposal.includes('import Give.Console;'));
        assert.deepEqual(await edit(proposal),[]);
    }
    for (const bad of ['int main(){ /* Console.WriteLine("x"); */ }',sample.replace('"Hello!"','int[](7)'),
        sample.replace('"Hello!"','"Value: " + true'), sample.replace('"Hello!"','1 + " items"'),
        sample.replace('WriteLine','Missing'),sample.slice(0,-1),'int spare(){return 1;} '+sample]) {
        ds = await edit(bad);
        assert(ds.length);
        for (const d of ds) assert.deepEqual(await fixes(d.range),[]);
    }
    await close();
    for (const uri of ['untitled:Legacy.msf','file:///offline/Legacy.msf']) {
        assert.deepEqual(await open(uri,'int main(){return 7;}'),[]);
        assert.equal(await send('profile'),'integer');
        assert.equal((await send('run')).reference.values.result,7);
        await close();
    }
    console.log('PASS untitled and loose Give drafts, compiler-checked console fix, saved-project gate and explicit legacy use');
};
