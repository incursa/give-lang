// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const assert = require('node:assert/strict');
const {execFileSync} = require('node:child_process');
const {createHash} = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');
const {pathToFileURL} = require('node:url');

const root = path.resolve(__dirname,'../../..');
const library = path.join(root,'Experiments/Editor/client/server/tools/Monad.Library.dll');
const cli = (...args) => execFileSync('dotnet',[library,...args],{cwd:root});

const steps = 'namespace Lesson.Steps;\nprivate int Twice(int n){return n+n;}\n' +
    'private const int Increment=Twice(5);\npublic int Advance(int x){return x+Increment;}';
const imports = 'namespace Learn;\nimport Give.Console;\nimport Lesson.Steps;\n';
const callers = {
    Show: imports + 'public int main(){Console.WriteLine("Starting program..."); Console.WriteLine("Hello!");' +
        'int x=5; Console.WriteLine("Value of x: "+x); x=Advance(x); Console.WriteLine("New value of x: "+x); return 0;}',
    Report: imports + 'public serial int main(int input){int x=input; Console.WriteLine("Value of x: "+x);' +
        'if(x==2147483647){Console.WriteLine("Skipped"); return 7;}' +
        'else{x=Advance(x); Console.WriteLine("New value of x: "+x); return 0;}}',
    Ask: 'namespace Learn;\nimport Lesson.Steps;\nimport Give.Console;\nprivate const int Seed=Advance(-5);\n' +
        'public serial int main(){Console.Write("First: "); int x=ParseInt(Console.ReadLine());' +
        'Console.WriteLine("Result: "+Advance(x)); Console.Write("Second: "); int y=ParseInt(Console.ReadLine());' +
        'Console.WriteLine("Total: "+(Advance(y)+Seed)); return 0;}',
    Quiet: imports + 'public int main(){return Advance(5);}'
};

// Use the enclosing protocol suite's diagnostic stream when available.
async function protocol(session, updates = null) {
    fs.mkdirSync(path.join(root,'tmp'),{recursive:true});
    const dir = fs.mkdtempSync(path.join(root,'tmp/editor-console-library.'));
    const opened = [], diagnostics = new Map();
    const watch = p => diagnostics.set(p.uri,p.diagnostics);
    const listener = updates ? null : session.onNotification('textDocument/publishDiagnostics',watch);
    updates?.on('update',watch);
    const doc = ({uri,version}) => ({uri,version});
    async function open(name,text) {
        const file = path.join(dir,name+'.gv');
        const manifest = JSON.stringify({schema:'give.project.v3',source:path.basename(file)});
        fs.writeFileSync(file,text);
        fs.writeFileSync(file+'.json',manifest);
        const d = {uri:pathToFileURL(file).href,version:1,file};
        opened.push(d);
        await session.sendNotification('textDocument/didOpen',{textDocument:{...doc(d),languageId:'monadsharp',text}});
        await session.sendRequest('monadsharp/giveProject',{textDocument:doc(d),manifest});
        return d;
    }
    async function edit(d,text) {
        d.version++;
        await session.sendNotification('textDocument/didChange',{textDocument:doc(d),contentChanges:[{text}]});
    }
    const bind = (files,...modules) => session.sendRequest('monadsharp/givePackage',{
        textDocuments:files.map(doc),library:{modules,recordEntries:[]}});
    const plan = request => session.sendRequest('monadsharp/giveConsolePlan',request);
    const ordinary = ({id,textDocuments}) => session.sendRequest('monadsharp/givePackagePlan',{id,textDocuments});
    const stale = e => e.code === -32801;
    const invalid = e => e.code === -32602;
    try {
        const source = await open('Steps',steps);
        const packed = cli('pack','Lesson.Steps',source.file);
        const moduleFile = path.join(dir,'Steps.json');
        fs.writeFileSync(moduleFile,packed);
        const pin = {bytes:packed.toString('base64'),sha256:createHash('sha256').update(packed).digest('hex')};
        const changed = steps.replace('Twice(5)','Twice(6)');
        const editedHelper = steps.replace('n+n','n+n+1');
        for (const [name,text] of Object.entries(callers)) {
            const caller = await open(name,text);
            const files = [source,caller]; // Selection order must not decide which file owns main.
            const snapshot = (binding,members=files) => ({id:binding.id,textDocuments:members.map(doc),uri:caller.uri});
            const prefix = text.slice(0,text.indexOf('Advance(')).split('\n');
            const position = {line:prefix.length-1,character:prefix.at(-1).length};
            const query = method => session.sendRequest('textDocument/'+method,{textDocument:doc(caller),position});
            async function verify(binding,members,flags,owner) {
                assert.equal(binding.valid,true,JSON.stringify([...diagnostics]));
                assert.equal(binding.consoleCaller,caller.uri);
                assert.equal(binding.documents,members.length);
                assert.equal(binding.entries,1);
                const request = snapshot(binding,members);
                const actual = await plan(request);
                const {bytes,...signature} = actual;
                assert.deepEqual(signature,{inputs:name==='Report'?1:0,output:'int',consoleApp:true,consoleInput:name==='Ask'});
                const expected = cli('console-plan',...flags,caller.file);
                assert.deepEqual(Buffer.from(bytes,'base64'),expected);
                assert.deepEqual(diagnostics.get(caller.uri),[]);
                assert.equal((await query('definition'))?.uri,owner);
                assert.match((await query('hover'))?.contents.value ?? '',/int Advance\(int x\)/);
                await assert.rejects(ordinary(request),invalid);
                return bytes;
            }
            const editable = await bind(files);
            const check = () => verify(editable,files,['--source',source.file],source.uri);
            const first = await check();
            const initial = snapshot(editable);
            if (name==='Show') {
                await assert.rejects(plan({...initial,uri:source.uri}),invalid);
                for (const wrong of [{textDocuments:[doc(caller)]},
                    {textDocuments:[doc(caller),doc(caller)]}])
                    await assert.rejects(plan({...initial,...wrong}),stale);
                await edit(source,steps.replace('Advance','Renamed'));
                await assert.rejects(plan(initial),stale);
                await assert.rejects(plan(snapshot(editable)),invalid);
                assert(diagnostics.get(caller.uri).some(d=>d.message.includes('Advance')));
                assert.equal(await query('definition'),null);
                assert.equal(await query('hover'),null);
                for (const hook of ['read int Fetch();','ordered log int Save(int n);']) {
                    await edit(source,steps.replace('private int',hook+'\nprivate int'));
                    await assert.rejects(plan(snapshot(editable)),invalid);
                    assert(diagnostics.get(source.uri).some(d=>d.code==='GV2023'));
                }
                await edit(source,editedHelper);
                const unsaved = (await plan(snapshot(editable))).bytes;
                assert.notEqual(unsaved,first);
                fs.writeFileSync(source.file,editedHelper);
                assert.equal(await check(),unsaved);
                await edit(source,changed);
                fs.writeFileSync(source.file,changed);
                assert.notEqual(await check(),first);
                await edit(source,steps);
                fs.writeFileSync(source.file,steps);
                assert.equal(await check(),first);
                await assert.rejects(plan(initial),stale);
            }
            const previous = snapshot(editable);
            const sealed = await bind([caller],pin);
            await assert.rejects(plan(previous),stale);
            const pinned = () => verify(sealed,[caller],['--module',moduleFile,pin.sha256],
                'give-module:/'+pin.sha256+'/0.gv.txt');
            const original = await pinned();
            if (name==='Show') {
                await assert.rejects(bind([caller],{...pin,sha256:'0'.repeat(64)}),invalid);
                await edit(source,changed);
                assert.equal((await plan(snapshot(sealed,[caller]))).bytes,original);
                await edit(source,steps);
                const current = snapshot(sealed,[caller]);
                await edit(caller,text.replace('Advance','Missing'));
                await assert.rejects(plan(current),stale);
                await assert.rejects(plan(snapshot(sealed,[caller])),invalid);
                assert(diagnostics.get(caller.uri).some(d=>d.message.includes('Missing')));
                await edit(caller,text);
                assert.equal(await pinned(),original);
                const replaced = snapshot(sealed,[caller]);
                assert.equal((await bind([caller],pin)).valid,true);
                await assert.rejects(plan(replaced),stale);
            }
        }
        const [show,report] = opened.slice(1);
        await assert.rejects(bind([show,report],pin),invalid);
        await session.sendRequest('monadsharp/giveProject',{textDocument:doc(show),manifest:null});
        await assert.rejects(bind([show],pin),invalid);
        const plain = await bind([source]);
        const request = {id:plain.id,uri:source.uri,textDocuments:[doc(source)]};
        assert.deepEqual((await ordinary(request)).entries,['Lesson.Steps.Advance']);
        await assert.rejects(plan(request),invalid);
        console.log('PASS Console source and pinned CLI plans, entry isolation, changed dependencies, diagnostics and repair');
    } finally {
        updates?.off('update',watch);
        listener?.dispose();
        for (const d of opened) await session.sendNotification('textDocument/didClose',{textDocument:doc(d)});
        await session.sendRequest('monadsharp/givePackage',{textDocuments:[]});
        fs.rmSync(dir,{recursive:true,force:true});
    }
}

module.exports = {protocol};
