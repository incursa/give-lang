// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert=require('node:assert/strict');
const {execFileSync}=require('node:child_process');
const {createHash}=require('node:crypto');
const fs=require('node:fs');
const os=require('node:os');
const path=require('node:path');

const source=name=>fs.readFileSync(path.resolve(__dirname,'../../CollectionContracts',name+'.gv'),'utf8');

function pins() {
    const cwd=fs.mkdtempSync(path.join(os.tmpdir(),'give-guarded-members-'));
    const cli=path.resolve(__dirname,'../../Library/bin/Release/net10.0/Monad.Library.dll');
    function pack(namespace,names,dependency,shift='') {
        const files=names.map(name=>{
            const file=path.basename(name)+'.gv';
            fs.writeFileSync(path.join(cwd,file),shift+source(name));
            fs.writeFileSync(path.join(cwd,file+'.json'),JSON.stringify({schema:'give.project.v3',source:file}));
            return file;
        });
        const deps=dependency?['--module',dependency.file,dependency.pin.sha256]:[];
        const bytes=execFileSync('dotnet',[cli,'pack',...deps,namespace,...files],{cwd});
        const sha256=createHash('sha256').update(bytes).digest('hex');
        const file=sha256+'.json';
        fs.writeFileSync(path.join(cwd,file),bytes);
        const docs=JSON.parse(bytes).sources.map((text,i)=>({text,doc:{uri:'give-module:/'+sha256+'/'+i+'.gv.txt'}}));
        return {pin:{sha256,bytes:bytes.toString('base64')},docs,file};
    }
    try {
        const series=pack('Collections',['../ArrayExamples/Series']);
        return {series,changed:pack('Collections',['../ArrayExamples/Series'],null,'// shifted 🎸\r\n'),
            picking:pack('Picking',['SelectBatch','Picking'],series),dispatch:pack('Dispatch',['RouteFilter'],series),
            labels:pack('Labels',['LabelBatch']),readings:pack('Readings',['Readings'])};
    } finally {fs.rmSync(cwd,{recursive:true,force:true});}
}

module.exports=async function guardedMembers({session,updates,open,change,query,send,at}) {
    const file=name=>open('Guarded'+path.basename(name)+'.gv',source(name));
    const bind=(files,...modules)=>send('givePackage',{textDocuments:files.map(f=>f.doc),
        library:{modules:modules.map(m=>m.pin),recordEntries:[]}});
    const plan=(id,files)=>send('givePackagePlan',{id,textDocuments:files.map(f=>f.doc)});
    const hover=async(f,key)=>(await query('hover',f,key))?.contents.value;
    const hints=(f,key,n)=>session.sendRequest('textDocument/completion',{textDocument:f.doc,position:at(f,key,n)});
    async function target(f,key,owner,decl) {
        const r=await query('definition',f,key);
        assert.deepEqual([r?.uri,r?.range.start],[owner.doc.uri,at(owner,decl)],key);
        const links=await session.sendRequest('textDocument/references',{textDocument:f.doc,
            position:at(f,key),context:{includeDeclaration:true}});
        assert(links.some(l=>l.uri===r.uri && l.range.start.line===r.range.start.line &&
            l.range.start.character===r.range.start.character),key);
    }
    async function edit(f,old,marked,expected) {
        const before=f.text, pos=marked.indexOf('|');
        assert(pos>=0 && pos===marked.lastIndexOf('|') && before.includes(old));
        const key=marked.slice(0,pos)+marked.slice(pos+1);
        await change(f,before.replace(old,key));
        const items=await hints(f,key,pos);
        assert.deepEqual(items.map(i=>i.label),expected,marked);
        await change(f,before);
        return items;
    }
    const issues=new Map();
    const note=e=>issues.set(e.uri,e.diagnostics);
    updates.on('update',note);
    try {
        const labels=await file('LabelBatch'), signs=await file('BinSigns');
        const readings=await file('Readings'), board=await file('StationBoard');
        const clients=[signs,board];
        const owners=[labels,readings,...clients];
        const src=await bind(owners);
        assert(src.valid);
        await target(labels,'position]',labels,'position;');
        await target(readings,'visited]',readings,'visited;');
        await target(signs,'value}',labels,'value;');
        await target(board,'value}',readings,'value;');
        await edit(labels,'batch.keys[','batch.|[',['valid','keys','values']);
        await edit(labels,'in batch.values)','in batch.|)',['valid','keys','values']);
        await edit(labels,'state.position]','state.|]',['position','found','value']);
        await edit(labels,'state.position]','unknown.|]',[]);
        await edit(labels,'state.position]','state.zi|]',[]);
        const [hint]=await edit(labels,'state.found,','state.fo|,',['found']);
        assert.equal(hint.detail,'bool · Cursor<T> field');
        assert.deepEqual(hint.textEdit.range.start,at(labels,'found, state'));
        await edit(readings,'hit.visited]','hit.|]',['visited','sequence','value']);
        const values=await edit(readings,'hit.value);','hit.|);',['visited','sequence','value']);
        assert.equal(values.at(-1).detail,'T · Lookup<T> field');

        const original=labels.text;
        await change(labels,original.replace('state.position]','state.]'));
        await hints(labels,'state.]',6);
        assert.equal(await query('definition',signs,'Latest<string>'),null);
        await assert.rejects(plan(src.id,owners),e=>e.code===-32602);
        await change(board,board.text.replace('Latest<int>','Missing<int>'));
        assert.deepEqual(await hints(labels,'state.]',6),[]);
        await change(board,source('StationBoard'));
        await change(labels,'// shifted 🎸\r\n'+original);
        await target(signs,'Latest<string>',labels,'Latest<T>');
        const lib=pins();
        async function rejectReads() {
            for(const [f,before,read] of [[signs,'Keys<string>(batch)','batch.keys'],
                [board,'if (!empty)','var count=Count(log.keys); if (!empty)']]) {
                const text=f.text;
                await change(f,text.replace(before,read));
                const offset=read.indexOf('.keys')+1;
                assert.deepEqual(await hints(f,read,offset),[]);
                for(const method of ['definition','hover'])
                    assert.equal(await session.sendRequest('textDocument/'+method,
                        {textDocument:f.doc,position:at(f,read,offset)}),null);
                assert(issues.get(f.doc.uri).some(d=>d.code==='GV2090'));
                await change(f,text);
            }
        }
        await rejectReads();
        assert((await bind(clients,lib.labels,lib.readings)).valid);
        await rejectReads();
        await target(signs,'value}',lib.labels.docs[0],'value;');
        await target(board,'value}',lib.readings.docs[0],'value;');

        // Two wrappers share a dependency. Their Query and Read names are independent.
        const select=await file('SelectBatch'), pick=await file('Picking'), route=await file('RouteFilter');
        const scan=await file('PickQuery'), routes=await file('RouteQuery');
        const readers=[scan,routes];
        assert((await bind([select,pick,route,...readers],lib.series)).valid);
        await edit(select,'Count(kept.values)','Count(kept.|)',['values']);
        await edit(select,'in batch.values)','in batch.|)',['values']);
        await edit(select,'in source.values)','in source.va|)',['values']);
        await target(select,'values) <',lib.series.docs[0],'values;');
        const linked=await bind(readers,lib.dispatch,lib.series,lib.picking);
        assert(linked.valid);
        await target(routes,'Manifest(',lib.dispatch.docs[0],'Manifest(string');
        await target(scan,'PickList(',lib.picking.docs.find(d=>d.text.includes('PickList(')),'PickList(int');
        await target(scan,'capacity, request',scan,'capacity;');
        await target(routes,'key, request',routes,'key;');
        await assert.rejects(bind(readers,lib.changed,lib.dispatch,lib.picking),e=>e.code===-32602);
        await target(routes,'Manifest(',lib.dispatch.docs[0],'Manifest(string');
        assert((await bind(readers,lib.picking,lib.dispatch,lib.series)).valid);
        await assert.rejects(plan(linked.id,readers),e=>e.code===-32801);
    } finally {
        updates.off('update',note);
        await send('givePackage',{textDocuments:[]});
    }
    console.log('PASS checked guarded projections, owner-only reads and independent Query wrappers');
};
