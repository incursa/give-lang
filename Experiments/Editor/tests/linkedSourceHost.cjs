// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// Exercise both sides of the HTTP price lesson as independent scalar
// recordings. No server or automatic Run is part of a debug command.
const assert = require('node:assert/strict');
const {createHash} = require('node:crypto');
const fs = require('node:fs/promises');
const path = require('node:path');
const hash = s=>createHash('sha256').update(s).digest('hex');

module.exports = async function linkedSourceHost(api,until,root) {
    const dir=await fs.mkdtemp(path.join(root,'tmp/Label Studio '));
    const sample=path.resolve(__dirname,'../../../examples/learn/LabelStudio');
    const calls=()=>fs.readFile(path.join(process.env.GIVE_BOX,'calls'),'utf8');
    const before=await calls();
    const cmd=(name,...args)=>api.commands.executeCommand('monadsharp.'+name,...args);
    const {show,capture,finish,selected,toggle,dispose}=require('./linkedSession.cjs')(api,until);
    const opened=[];
    async function open(name) {
        for (const suffix of ['', '.json'])
            await fs.copyFile(path.join(sample,name+suffix),path.join(dir,name+suffix));
        const doc=await api.workspace.openTextDocument(api.Uri.file(path.join(dir,name)));
        opened.push(doc);
        await show(doc);
        return doc;
    }
    try {
        const library=await open('Sheets.gv'), caller=await open('PrintCost.gv');
        const bind=async()=>{
            await show(caller);
            const reply=await cmd('bindGiveLibrary',{sources:[library.uri,caller.uri],modules:[],recordEntries:[]});
            assert.equal(reply?.valid,true);
        };
        await bind();
        await toggle(library,29,true);
        const observe=async (n,price,plan)=>{
            const s=await capture(caller,n);
            const info=await s.info();
            const request=s.requests.find(r=>r.arguments.source.path===library.fileName &&
                r.arguments.breakpoints?.some(b=>b.line===29));
            assert(request && s.replies.some(r=>r.request_seq===request.seq &&
                r.body?.breakpoints.some(b=>b.verified && b.line===29)));
            assert.deepEqual([info.Entry,info.Input,info['Caller SHA-256'],info['Library SHA-256']],
                ['PrintCost.main',String(n),hash(caller.getText()),hash(library.getText())]);
            assert.equal(info['Plan SHA-256'],plan);
            assert(!('Module SHA-256' in info));
            assert.equal((await s.frame()).source.path,caller.fileName);
            await until('price argument selected',()=>selected(caller,'labels'));
            assert.equal((await s.step('continue')).reason, price==='Overflow' ? 'exception' : 'breakpoint');
            const frame=await s.frame(), stop=await s.info();
            assert.deepEqual([frame.source.path,frame.line,frame.column,frame.endColumn],
                [library.fileName,29,29,48]);
            assert.deepEqual([stop.Value,stop.Operation],[price,'main #22 Mul']);
            if (price==='Overflow') {
                assert(!('Result' in stop));
                return s;
            }
            assert.equal(stop.Result,price);
            await until('real library multiplication',()=>selected(library,'sheets * SheetCents'));
            await cmd('showGiveReplaySite');
            await until('real price caller',()=>selected(caller,'Quote(labels)'));
            assert.equal((await s.info()).Event,stop.Event);
            await s.step('stepBack');
            assert.equal((await s.info()).Value,String(Number(price)/2));
            await s.step('continue');
            assert.equal((await s.info()).Result,price);
            await until('rewound price',()=>selected(library,'sheets * SheetCents'));
            return s;
        };
        const first='235a48b5dc630105babac2773beb382a42eb28a4447a802150554470ba7fb1e5';
        const second='3e325351b5e0f06d73f54f9f9fb2aebce648674df8d71d3a9d2da2e0f899cff8';
        const original=await observe(13,'160',first);
        const editor=await show(library);
        const offset=library.getText().indexOf('AddInk(60)');
        assert(offset>=0);
        assert(await editor.edit(b=>b.replace(new api.Range(
            library.positionAt(offset),library.positionAt(offset+'AddInk(60)'.length)),'AddInk(70)')));
        await until('retire on editable library change',()=>original.ended);
        assert(await library.save());
        await bind();
        await finish(await observe(322122541,'Overflow',second));
        await finish(await observe(13,'180',second));
        await toggle(library,29,false);
        assert.equal(await calls(),before+'plan\n'.repeat(3));
        console.log('PASS three editable price recordings: 160, stale, Overflow, 180 and exact source selection');
    } finally {
        await dispose();
        await cmd('detachGivePackage');
        for (const doc of opened) if (!doc.isClosed) {
            await show(doc);
            await api.commands.executeCommand('workbench.action.revertAndCloseActiveEditor');
        }
        await fs.rm(dir,{recursive:true,force:true});
    }
};
