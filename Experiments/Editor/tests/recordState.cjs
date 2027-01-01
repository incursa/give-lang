// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const {execFileSync} = require('node:child_process');
const {createHash} = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');

const root = path.resolve(__dirname,'../../..');
const example = name=>fs.readFileSync(path.join(root,'Experiments/CollectionContracts',name+'.gv'),'utf8');

// Rebuild just the open texts with the binaries from the preceding checks.
// The temporary files never supply the editor's definitions.
function compare(plan,library,client,expected,seal=false) {
    const cwd = fs.mkdtempSync(path.join(root,'tmp/editor-record-state.'));
    try {
        const cli = path.join(root,'Experiments/Library/bin/Release/net10.0/Monad.Library.dll');
        const host = path.join(root,'Experiments/RequestHost/bin/Release/net10.0/RequestHost.dll');
        const compile = (...args)=>execFileSync('dotnet',[cli,...args],{cwd});
        fs.writeFileSync(path.join(cwd,'Receipts.gv'),library);
        fs.writeFileSync(path.join(cwd,'Carry.gv'),client);
        const bytes = Buffer.from(plan.bytes,'base64');
        assert.deepEqual(bytes,compile('package','Receipts.gv','Carry.gv'));
        assert.deepEqual(plan.entries,['Carry.Lines','Carry.Total']);
        fs.writeFileSync(path.join(cwd,'program.json'),bytes);
        const cases = [['Total','0','0'],['Total','3',expected],['Lines','3','[Z=2][Z=2][Z=2]']];
        const input = cases.map(([name,n],i)=>JSON.stringify({id:String(i),entry:'Carry.'+name,args:[n]})).join('\n')+'\n';
        const output = execFileSync('dotnet',[host,'--serve','program.json','--checked','--workers','1'],
            {cwd,input,encoding:'utf8'});
        const rows = output.trim().split('\n').map(line=>JSON.parse(line));
        assert.deepEqual(rows,cases.map(([,,value],i)=>({id:String(i),value,failure:null,calls:[],publication:null})));

        if (!seal) return;
        fs.writeFileSync(path.join(cwd,'Receipts.gv.json'),JSON.stringify({schema:'give.project.v3',source:'Receipts.gv'}));
        const raw = compile('pack','Receipts','Receipts.gv');
        const module = JSON.parse(raw);
        assert.equal(module.schema,'give.module.v16');
        assert.deepEqual(module.sources,[library]);
        const sha256 = createHash('sha256').update(raw).digest('hex');
        fs.writeFileSync(path.join(cwd,'library.json'),raw);
        assert.deepEqual(bytes,compile('package','--module','library.json',sha256,'Carry.gv'));
        return {pin:{bytes:raw.toString('base64'),sha256},
            view:{doc:{uri:'give-module:/'+sha256+'/0.gv.txt'},text:library}};
    } finally { fs.rmSync(cwd,{recursive:true,force:true}); }
}

module.exports = async function recordState({updates,open,change,query,send,at}) {
    const original = example('Receipts');
    const lib = await open('Receipts.gv',original);
    const app = await open('Carry.gv',example('Carry'));
    const latest = new Map();
    const watch = d=>latest.set(d.uri,d.diagnostics);
    const hover = async (doc,token)=>(await query('hover',doc,token))?.contents.value;
    const versions = files=>files.map(f=>({...f.doc}));
    async function bind(files,modules=[]) {
        const {valid,id} = await send('givePackage',{textDocuments:versions(files),library:{modules,recordEntries:[]}});
        assert(valid,JSON.stringify([...latest]));
        return (textDocuments=versions(files))=>send('givePackagePlan',{textDocuments,id});
    }
    async function target(doc,token,owner,decl) {
        const location = await query('definition',doc,token);
        assert.equal(location?.uri,owner.doc.uri,token);
        assert.deepEqual(location.range.start,at(owner,decl),token);
    }
    async function imported(owner) {
        await target(app,'r = Charge',app,'r = Receipt');
        await target(app,'Receipt("',owner,'Receipt {');
        await target(app,'Charge(r',owner,'Charge(string');
        await target(app,'total, "',owner,'total;\n}');
        await target(app,'total;',owner,'total;\n}');
        await target(app,'lines;',owner,'lines;');
        assert.equal(await hover(app,'r = Charge'),'Receipt r');
        assert.equal(await hover(app,'total;'),'Give · int Receipt.total');
        assert.match(await hover(app,'lines;'),/^Give · (string|text) Receipt\.lines$/);
        const names = (await query('completion',app,'total;')).map(c=>c.label);
        assert(names.includes('total') && names.includes('lines') && !names.includes('spare'));
    }
    updates.on('update',watch);
    try {
        const files = [lib,app];
        const plan = await bind(files);
        await imported(lib);
        const first = await plan();
        compare(first,lib.text,app.text,'6');

        // Same field spelling in a different owner. Only the total changes.
        // Forcing the unused seed would instead fail with division by zero.
        const revised = '// unsaved 🎸\n'+original.replace('total + cents','total + Twice(cents)')+`
private record Accumulator { int total; int spare; }
private int Twice(int value) {
    var state = Accumulator(0, 1 / 0);
    for (var i = 0; i < 2; i++) {
        state = Accumulator(state.total + value, state.spare);
    }
    return state.total;
}
`;
        const stale = versions(files);
        await change(lib,revised.replace('state.total + value','state.missing + value'));
        await assert.rejects(plan(stale),e=>e.code===-32801);
        await assert.rejects(plan(),e=>e.code===-32602);
        assert(latest.get(lib.doc.uri).length);
        assert.equal(await query('definition',app,'total;'),null);
        assert.equal(await hover(app,'total;'),undefined);
        await change(lib,revised);
        await change(lib,original,true);
        await imported(lib);
        await target(lib,'state = Accumulator(state',lib,'state = Accumulator(0');
        await target(lib,'total + value',lib,'total; int spare');
        assert.equal(await hover(lib,'total + value'),'Give · int Accumulator.total');
        const repaired = await plan();
        assert.notEqual(first.bytes,repaired.bytes);
        const {pin,view} = compare(repaired,lib.text,app.text,'12',true);

        const pinned = await bind([app],[pin]);
        await assert.rejects(plan(),e=>e.code===-32801);
        await imported(view);
        assert.deepEqual(await pinned(),repaired);
        await change(app,app.text.replace('return r.total;','return r.absent;'));
        await assert.rejects(pinned(),e=>e.code===-32602);
        assert.equal(await query('definition',app,'absent;'),null);
        await change(app,example('Carry'));
        await imported(view);
        assert.deepEqual(await pinned(),repaired);
    } finally {
        updates.off('update',watch);
        await send('givePackage',{textDocuments:[]});
    }
    console.log('PASS loop-carried record navigation, unsaved library repair, checked values and sealed v16 CLI parity');
};
