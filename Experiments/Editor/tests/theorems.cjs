// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const {createHash} = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');

module.exports = async function theorems({session, updates, open, change, query, send, at}) {
    const latest = new Map();
    const listen = event => latest.set(event.uri,event);
    const read = name => fs.readFileSync(path.resolve(__dirname,'../../../examples/collections',name),'utf8');
    const hover = async (file,needle) => (await query('hover',file,needle))?.contents.value;
    const outline = async file => (await session.sendRequest('textDocument/documentSymbol',
        {textDocument:file.doc})).map(s=>s.name);
    const refs = async (file,needle,includeDeclaration=true) => (await session.sendRequest('textDocument/references',{
        textDocument:file.doc, position:at(file,needle), context:{includeDeclaration}
    })).map(r=>[r.uri,r.range.start]);
    const bind = (...files) => send('givePackage',{textDocuments:files.map(f=>f.doc)});
    function diagnostics(file) {
        const event = latest.get(file.doc.uri);
        assert.equal(event?.version,file.doc.version);
        return event.diagnostics;
    }
    async function target(file,needle,owner,declaration) {
        const link = await query('definition',file,needle);
        assert.equal(link?.uri,owner.doc.uri,needle);
        assert.deepEqual(link.range.start,at(owner,declaration),needle);
    }
    updates.on('update',listen);
    try {
        const ordinal = read('Ordinals.gv');
        const proof = await open('Ordinals.gv',ordinal);
        const manifest = read('Ordinals.gv.json');
        assert((await send('giveProject',{textDocument:proof.doc,manifest})).valid,JSON.stringify(diagnostics(proof)));
        const title = 'Give · checked theorem OrdinalRead(int[] c, int i) proves c[i] == i · 2 premises · declares rewrite forward';
        assert.equal(await hover(proof,'OrdinalRead('),title);
        assert.deepEqual((await outline(proof)).slice(-3),['OrdinalRead','c','i']);
        await target(proof,'c[i]',proof,'c, int i');
        await target(proof,'i, 1',proof,'i) proves');
        await target(proof,'j]',proof,'j) => c');
        assert.equal(await hover(proof,'j]'),'int j · predicate parameter');
        assert.equal(await hover(proof,'c[j]'),'int[] c · theorem parameter');
        assert.deepEqual(await refs(proof,'j]',false),['j]','j);'].map(t=>[proof.doc.uri,at(proof,t)]));
        await assert.rejects(send('profile',{textDocument:proof.doc,expectedManifest:manifest,describeEntry:true}),
            e=>e.code===-32803 && /no executable/.test(e.message));

        for (const [invalid,code,anchor] of [
            [ordinal.replace('0, i, 1','1, i, 0'),'GV2112','Instantiate('],
            [ordinal.replace('== i {','== 42 {'),'GV2112','Instantiate('],
            [ordinal.replace('rewrite forward','rewrite backward'),'GV2110','backward'],
            [ordinal.replace('int i) proves','long i) proves'),'GV2111','long i)']
        ]) {
            await change(proof,invalid);
            assert.equal(await hover(proof,'OrdinalRead('),undefined);
            assert.equal(await query('definition',proof,'j]'),null);
            assert.deepEqual(await refs(proof,'j]'),[]);
            assert(!(await outline(proof)).includes('OrdinalRead'));
            const issues = diagnostics(proof);
            assert.equal(issues[0]?.code,code,JSON.stringify(issues));
            assert.deepEqual(issues[0].range.start,at(proof,anchor));
        }
        await change(proof,'// moved 🎯\r\n'+ordinal);
        await change(proof,'',true);
        assert.equal(await hover(proof,'OrdinalRead('),title);
        await target(proof,'i, 1',proof,'i) proves');
        assert.deepEqual(diagnostics(proof),[]);

        const progressions = await open('Progressions.gv',read('Progressions.gv'));
        const predicates = await open('Predicates.gv', read('predicates/Predicates.gv'));
        assert((await bind(predicates,progressions)).valid, JSON.stringify(diagnostics(progressions)));
        await target(progressions,'ForAll<int>',predicates,'ForAll<T>');
        assert.doesNotMatch(await hover(progressions,'DoubleRate('), /inferred proof/);
        // The two inline lambdas bind independent row parameters.
        assert.deepEqual(await refs(progressions,'row + 7',false),
            ['row] == row + 7','row + 7'].map(t=>[progressions.doc.uri,at(progressions,t)]));
        await bind();
        await require('./predicateTheorems.cjs')({read,open,change,query,send,refs,diagnostics,bind,hover,target,predicates});
        const lemma = 'public theorem KeepLeft(int x) proves x+0 == x { by AddZero(x); }';
        await change(proof,lemma.replace('public ',''));
        assert.equal(await hover(proof,'KeepLeft('),undefined);
        assert.equal(diagnostics(proof)[0]?.code,'GV2114');
        const first = 'namespace Laws; '+lemma;
        await change(proof,first+' public int main(int x){return x;}');
        assert.match(await hover(proof,'KeepLeft('),/checked theorem .* · lemma$/);
        assert(!(await query('completion',proof,'x;}')).some(i=>i.label==='KeepLeft'));
        assert.equal((await send('profile',{textDocument:proof.doc,expectedManifest:manifest,describeEntry:true})).inputs,1);
        await change(proof,proof.text.replace('AddZero(x)','AddZero(2)'));
        assert.equal(await hover(proof,'KeepLeft('),undefined);
        assert(diagnostics(proof).length);
        await change(proof,'record theorem { int x; } theorem Build(int proves){return theorem(proves);} int main(int by){var rewrite=Build(by);return rewrite.x;}');
        await target(proof,'Build(by)',proof,'Build(int');
        assert.deepEqual(diagnostics(proof),[]);

        const law = await open('ALaw.gv',first);
        const peer = await open('BPeer.gv','namespace Laws; public theorem Peer(int x) proves x+0 == x { by Use(KeepLeft,x); }');
        const use = await open('TheoremConsumer.gv','namespace Trial; import Laws; public theorem Copy(int n) proves n+0 == n { by Use(KeepLeft,n); rewrite forward; }');
        // An unrelated namespace has the same spelling at the same offset.
        const hidden = await open('Unused.gv',first.replace('Laws','Past'));
        const files = [law,peer,use,hidden];
        const snapshot = () => files.map(f=>({...f.doc,sha256:createHash('sha256').update(f.text).digest('hex')}));
        const result = await send('givePackage',{textDocuments:snapshot(),library:{modules:[],recordEntries:[]}});
        assert(result.valid,JSON.stringify(files.map(diagnostics)));
        assert.equal(result.entries,0);
        for (const command of ['givePackagePlan','explainEntrySafety'])
            await assert.rejects(send(command,{textDocuments:snapshot(),id:result.id}),
                e=>e.code===-32803 && /no executable/.test(e.message));
        await target(peer,'KeepLeft,',law,'KeepLeft(');
        await target(use,'KeepLeft,',law,'KeepLeft(');
        assert.equal(await hover(use,'KeepLeft,'),await hover(law,'KeepLeft('));
        assert.deepEqual((await refs(use,'KeepLeft,')).sort(),[law,peer,use].map(f=>[f.doc.uri,at(f,'KeepLeft')]).sort());
        assert.deepEqual(await refs(hidden,'KeepLeft(',false),[]);
        await change(law,first.replace('public','private'));
        assert.equal(await query('definition',use,'KeepLeft,'),null);
        assert.equal(await hover(peer,'KeepLeft,'),undefined);
        assert(files.flatMap(diagnostics).some(d=>d.code==='GV2113'),JSON.stringify(files.map(diagnostics)));
        await change(law,'// moved 🎯\n'+first);
        await target(use,'KeepLeft,',law,'KeepLeft(');
        assert.deepEqual(files.flatMap(diagnostics),[]);
        await change(peer,peer.text.replace('namespace Laws;','namespace Laws; import Past;'));
        await target(peer,'KeepLeft,',law,'KeepLeft(');
        const app = await open('Executable.gv','namespace Engine; public int Run(int n){return n;}');
        const mixed = await bind(...files,app);
        assert(mixed.valid && mixed.entries===1,JSON.stringify(mixed));
        await target(peer,'KeepLeft,',law,'KeepLeft(');
    } finally {
        updates.off('update',listen);
        await bind();
    }
    console.log('PASS verified Give theorems, lexical binders, peer and imported proof references, diagnostics and repair');
};
