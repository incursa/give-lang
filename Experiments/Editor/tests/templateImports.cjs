// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const {execFileSync} = require('node:child_process');
const {createHash} = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');

module.exports = async function templateImports({session, updates, open, change, query, send, at}) {
    const root = path.resolve(__dirname,'../../..');
    const original = fs.readFileSync(path.join(root,'examples/collections/Page.gv'),'utf8');
    const page = await open('Page.gv',original);
    // The local basename matches the sealed unit’s diagnostic path. Only
    // its local declarations may navigate back to this file URI.
    const freight = await open('Give.Collections[0].gv',`namespace Freight;
import Give.Collections;
private int T(){return 0;}
private int b(){return 1;}
private const Page<int> Bins = Page<int>(1,2,3,4,5,6,7,8);
private const int First = At<int>(Bins,0,-1);
public int Price(int i){return At<int>(With<int>(Bins,i,9),0,First) + Bins.b;}`);
    const labels = await open('Labels.gv',`namespace Labels;
import Give.Collections;
private const Page<string> Names = Page<string>("a","b","c","d","e","f","g","h");
public string Get(int i){return With<string>(Names,i,"ok").a + At<string>(Names,i,"?");}`);
    const hidden = await open('Hidden.gv','namespace Hidden; public int Plain(){return 9;}');
    const extra = await open('More.gv','namespace Freight; public int Sample(){return At<int>(Page<int>(1,2,3,4,5,6,7,8),3,0);}');
    const named = await open('Named.gv','namespace At; import Give.Collections; public int Plain(){return 9;}');
    const files = [page,freight,labels,hidden];
    const versions = () => files.map(file=>({...file.doc}));
    const hover = async (doc,token) => (await query('hover',doc,token))?.contents.value;
    const refs = (doc,token,includeDeclaration=true) => session.sendRequest('textDocument/references',{textDocument:doc.doc,
        position:at(doc,token),context:{includeDeclaration}});
    const latest = new Map();
    const save = update => latest.set(update.uri,update.diagnostics);
    const bind = () => send('givePackage',{textDocuments:versions(),library:{modules:[],recordEntries:[]}});
    async function declaration(doc,token,name,owner=page) {
        const location = await query('definition',doc,token);
        assert.equal(location?.uri,owner.doc.uri,token);
        assert.deepEqual(location.range.start,at(owner,name),token);
    }
    async function suggestions(file,token) {
        const items = await query('completion',file,token);
        assert.doesNotMatch(JSON.stringify(items),/\.of_|_of_|G4_Page_/);
        return Object.fromEntries(items.map(i=>[i.label,i.detail]));
    }
    // Explicit byte comparison only. Server URIs are synthetic. The CLI
    // sees isolated copies, including edits never saved to the example.
    function expected() {
        fs.mkdirSync(path.join(root,'tmp'),{recursive:true});
        const dir = fs.mkdtempSync(path.join(root,'tmp/editor-imports.'));
        try {
            const paths = files.map(f=>{
                const file = path.join(dir,path.basename(f.doc.uri));
                fs.writeFileSync(file,f.text);
                return file;
            });
            fs.writeFileSync(paths[0]+'.json',JSON.stringify({schema:'give.project.v3',source:'Page.gv'}));
            // Bootstrap once through the checkout launcher and use that
            // same CLI binary for the pin and unsaved-source checks.
            const compiler = path.join(root,'Experiments/Library/bin/Release/net10.0/Monad.Library.dll');
            const direct = page.text === original
                ? execFileSync(path.join(root,'give'),['package',...paths],{cwd:root})
                : execFileSync('dotnet',[compiler,'package',...paths],{cwd:root});
            const bytes = execFileSync('dotnet',[compiler,'pack','Give.Collections',paths[0]],{cwd:root});
            const sha256 = createHash('sha256').update(bytes).digest('hex');
            const modulePath = path.join(dir,'module.json');
            fs.writeFileSync(modulePath,bytes);
            assert.deepEqual(JSON.parse(bytes).sources,[page.text]);
            const compiled = execFileSync('dotnet',[compiler,'package','--module',modulePath,sha256,...paths.slice(1)],{cwd:root});
            assert.deepEqual(compiled,direct);
            return {direct,pin:{sha256,bytes:bytes.toString('base64')},
                owner:{doc:{uri:'give-module:/'+sha256+'/0.gv.txt'},text:page.text}};
        } finally { fs.rmSync(dir,{recursive:true,force:true}); }
    }

    async function verified(first) {
        assert.match(await hover(page,'Page<T> {'),/public record Page<T>/);
        assert.match(await hover(page,'At<T>'),/public generic helper/);
        assert.equal(await hover(freight,'Page<int> Bins'),'Give · record Page<int> · closed');
        assert.equal(await hover(freight,'At<int>(With'),'Give · int At<int>(Page<int> items, int i, int fallback) · closed');
        assert.equal(await hover(freight,'First)'),'Give · '+first+' · const int First');
        assert.equal(await hover(freight,'b;}'),'Give · int Page<int>.b');
        assert.equal(await hover(labels,'a +'),'Give · string Page<string>.a');
        assert.match(await hover(labels,'With<string>'),/^Give · Page<string> With<string>\(Page<string> items, int i, string \w+\) · closed$/);
        await declaration(freight,'At<int>(Bins','At<T>');
        await declaration(freight,'Page<int> Bins','Page<T> {');
        await declaration(labels,'Page<string>("a"','Page<T> {');
        await declaration(freight,'b;}','b; T');
        await declaration(labels,'a +','a; T');
        await declaration(labels,'With<string>','With<T>');
        const uses = await refs(freight,'At<int>(Bins');
        assert.deepEqual(new Set(uses.map(u=>u.uri)),new Set([page.doc.uri,freight.doc.uri,labels.doc.uri]));
        assert.deepEqual(await refs(page,'At<T>'),uses);
        assert((await refs(labels,'a +')).some(u=>u.uri===page.doc.uri && u.range.start.line===at(page,'a; T').line));
        const sig = await query('signatureHelp',freight,'i,9)');
        assert.equal(sig.activeParameter,1);
        assert.match(sig.signatures[0].label,/^Page<int> With<int>\(Page<int> items, int i, int \w+\)$/);
        assert.equal((await suggestions(labels,'a +')).b,'string · Page<string> field');
        assert.equal((await suggestions(freight,'int>(With')).Page,'Imported record Page<T>');
        assert.match((await suggestions(freight,'With<int>')).At,/T At<T>\(Page<T> items/);
        const scope = await suggestions(hidden,'9;');
        assert(!scope.Page && !scope.With && !scope.At);
    }

    updates.on('update',save);
    try {
        assert.equal(await query('definition',freight,'At<int>'),null);
        // Inspection grants neither an approval nor a runnable package ID.
        // The two Freight sources share the namespace import. A namespace
        // spelling matching a template is not a use of that declaration.
        const inspect = await send('givePackage',{textDocuments:[...versions(),extra.doc,named.doc]});
        assert(inspect.valid,JSON.stringify([...latest]));
        assert.equal(inspect.id,undefined);
        await declaration(extra,'At<int>','At<T>');
        assert.equal(await query('definition',named,'At;'),null);
        assert.equal(await hover(named,'At;'),undefined);
        await assert.rejects(send('givePackagePlan',{textDocuments:versions(),id:''}),e=>e.code===-32801);
        const {valid,id} = await bind();
        assert(valid,JSON.stringify([...latest]));
        const plan = (textDocuments=versions()) => send('givePackagePlan',{textDocuments,id});
        await verified(1);
        const baseline = await plan();
        assert.deepEqual(baseline.entries,['Freight.Price','Hidden.Plain','Labels.Get']);
        const initial = expected();
        assert.deepEqual(Buffer.from(baseline.bytes,'base64'),initial.direct);
        const stale = versions();
        await change(page,original.replace('items.a','items.absent'));
        await assert.rejects(plan(stale),e=>e.code===-32801);
        await assert.rejects(plan(),e=>e.code===-32602);
        const [problem] = latest.get(page.doc.uri);
        assert.equal(problem.code,'GV2082');
        assert.deepEqual(problem.range.start,at(page,'absent'));
        assert.equal(await query('definition',freight,'At<int>'),null);
        assert.equal(await query('definition',labels,'a +'),null);
        assert.equal(await hover(freight,'At<int>'),undefined);
        assert.equal((await suggestions(freight,'With<int>')).At,undefined);
        await change(page,'// moved 🎸\r\n'+original.replace('items.a','items.h'));
        await change(page,'',true);
        await verified(8);
        const edited = await plan();
        assert.notEqual(edited.bytes,baseline.bytes);
        const moved = expected();
        assert.deepEqual(Buffer.from(edited.bytes,'base64'),moved.direct);
        await change(page,original);
        await verified(1);
        assert.deepEqual(await plan(),baseline);

        // Page.gv remains open but is no longer selected. Only the exact
        // authenticated read-only view may supply template locations.
        const clients = versions().slice(1);
        const seal = pin=>send('givePackage',{textDocuments:clients,library:{modules:[pin],recordEntries:[]}});
        const pinnedPlan = id=>send('givePackagePlan',{textDocuments:clients,id});
        let prior;
        for (const [artifact,first] of [[initial,1],[moved,8]]) {
            const result = await seal(artifact.pin);
            assert(result.valid,JSON.stringify([...latest]));
            if (prior) await assert.rejects(pinnedPlan(prior),e=>e.code===-32801);
            prior = result.id;
            await assert.rejects(plan(),e=>e.code===-32801);
            await declaration(freight,'First)','First =',freight);
            await declaration(freight,'At<int>(Bins','At<T>',artifact.owner);
            await declaration(freight,'Page<int> Bins','Page<T> {',artifact.owner);
            await declaration(labels,'a +','a; T',artifact.owner);
            assert.equal(await hover(freight,'First)'),'Give · '+first+' · const int First');
            const uses = await refs(freight,'At<int>(Bins');
            assert.deepEqual(new Set(uses.map(u=>u.uri)),new Set([artifact.owner.doc.uri,freight.doc.uri,labels.doc.uri]));
            const calls = await refs(freight,'At<int>(Bins',false);
            assert.deepEqual(calls,uses.filter(u=>u.uri!==artifact.owner.doc.uri));
            assert.deepEqual(Buffer.from((await pinnedPlan(result.id)).bytes,'base64'),artifact.direct);
        }
        await assert.rejects(seal({...initial.pin,sha256:moved.pin.sha256}),e=>e.code===-32602);
        await declaration(labels,'a +','a; T',moved.owner);
        assert.deepEqual(await pinnedPlan(prior),edited);
        await send('givePackage',{textDocuments:[]});
        await assert.rejects(plan(),e=>e.code===-32801);
        assert.equal(await query('definition',labels,'With<string>'),null);
        assert.equal(fs.readFileSync(path.join(root,'examples/collections/Page.gv'),'utf8'),original);
    } finally {
        updates.off('update',save);
        await send('givePackage',{textDocuments:[]});
    }
    console.log('PASS source and pinned templates, two consumers, scoped references, stale plan and CLI parity');
};
