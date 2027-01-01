// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const assert = require('node:assert/strict');
const {execFileSync} = require('node:child_process');
const fs = require('node:fs/promises');
const path = require('node:path');
const {createHash} = require('node:crypto');

// In a private checkout and desktop profile, issue the commands carried by
// the Explorer rows and check both the active document and its selected text.
module.exports = async function bindingWorkHost(api,until,root,extension) {
    const box=process.env.GIVE_BOX;
    assert.equal(path.join(box,'workspace'),root);
    const dir=await fs.mkdtemp(path.join(root,'tmp/Bound work '));
    const lesson=path.join(__dirname,'../../../examples/fares');
    const cmd=(name,...args)=>api.commands.executeCommand('monadsharp.'+name,...args);
    const calls=()=>fs.readFile(path.join(box,'calls'),'utf8');
    const before=await calls();
    const {show,selected,view,dispose}=require('./linkedSession.cjs')(api,until);
    let starts=0, visited=0;
    async function save(name,data) {
        const uri=api.Uri.file(path.join(dir,name));
        await fs.writeFile(uri.fsPath,data);
        return uri;
    }
    async function open(name,text) {
        const uri=await save(name,text ?? await fs.readFile(path.join(lesson,name)));
        await save(name+'.json',text ? JSON.stringify({schema:'give.project.v3',source:name}) :
            await fs.readFile(path.join(lesson,name+'.json')));
        const doc=await api.workspace.openTextDocument(uri);
        await show(doc);
        return doc;
    }
    async function pair(helper,caller,namespace) {
        const artifact=execFileSync(process.env.REAL_DOTNET,[path.join(extension,'server/tools/Monad.Library.dll'),
            'pack',namespace,helper.fileName]);
        const pin={uri:await save(namespace+'.json',artifact),sha256:createHash('sha256').update(artifact).digest('hex')};
        async function bind(pinned) {
            await show(caller);
            const reply=await cmd('bindGiveLibrary',{sources:pinned ? [caller.uri] : [caller.uri,helper.uri],
                modules:pinned ? [pin] : [],recordEntries:[]});
            assert.equal(reply?.valid,true,'expected a valid scalar library consumer');
            assert.equal(reply.entries,pinned ? 0 : 1,'only the editable helper exports a service');
            return pinned ? view(pin,helper.getText()) : helper;
        }
        async function start(mode,uri,workers) {
            await show(caller);
            const id=await cmd(mode+'GiveWork',uri,workers);
            assert(typeof id === 'string' && id.length,'expected a completed binding command · '+mode);
            assert.equal(await calls(),before+'plan\n'.repeat(++starts));
            return id;
        }
        return {pin,bind,start};
    }
    async function pick(id,slot,index,doc,text,...address) {
        assert(await cmd('boundWork.select',id,slot,index,...address));
        await until('verified '+doc.uri.toString()+' · '+text,()=>selected(doc,text));
        visited++;
    }
    try {
        const helper=await open('Tariff.gv'), caller=await open('Trip.gv');
        const {pin,bind,start}=await pair(helper,caller,'Transit');
        const inputs=await fs.readFile(path.join(lesson,'trips.json'),'utf8');
        const marker=await save('inputs.json',inputs);
        const zero=await save('zero.json',inputs.replace('"3"','"0"'));
        const batches=await save('batches.json',await fs.readFile(path.join(lesson,'batches.json')));
        for (const pinned of [false,true]) {
            const library=await bind(pinned);
            const inspect=await start('inspect',marker);
            await pick(inspect,10,1,library,'cost / rides');
            await pick(inspect,10,0,caller,'Fare(trip.cost, trip.rides, trip.quantity)');
            const run=await start('run',marker);
            assert.equal(await cmd('boundWork.select',inspect,10,0),false);
            await pick(run,10,1,library,'cost / rides');
            const failing=await start('run',zero);
            assert.equal(await cmd('boundWork.select',run,10,1),false);
            await pick(failing,10,1,library,'cost / rides');
            const preview=await start('inspect',batches,2);
            await pick(preview,10,1,library,'cost / rides',1,0);
            assert.equal(await cmd('boundWork.select',preview,10,0,1,1),false);
            const one=await start('run',batches,1);
            await pick(one,10,0,caller,'Fare(trip.cost, trip.rides, trip.quantity)',1,3);
            const two=await start('run',batches,2);
            assert.equal(await cmd('boundWork.select',one,10,1,1,3),false);
            for (const [batch,call] of [[1,3],[3,2],[4,3]]) {
                await pick(two,10,1,library,'cost / rides',batch,call);
                await pick(two,10,0,caller,'Fare(trip.cost, trip.rides, trip.quantity)',batch,call);
            }
            const file=pinned ? pin.uri.fsPath : batches.fsPath;
            await fs.copyFile(file,file+'.new');
            await fs.rename(file+'.new',file);
            assert.equal(await cmd('boundWork.select',two,10,1,1,3),false);
            assert.equal(await calls(),before+'plan\n'.repeat(starts));
        }
        await cmd('detachGivePackage');
        const scale=await open('Scale.gv','namespace Units;\npublic long Scale(long value) { return value * 2L; }\n');
        const measure=await open('Measure.gv','namespace Client;\nimport Units;\n'+
            'public record Size { long x; long y; }\n'+
            'public long main(Size s) { return Scale(s.x) + Recover(Scale(s.y), 0L); }\n');
        const sizes=await save('sizes.json',JSON.stringify({batches:[
            {fixed:{x:'9007199254740993'},calls:[{y:'9223372036854775807'},{y:'1'}]},
            {fixed:{y:'1'},calls:[{x:'3'},{x:'4'}]}
        ]}));
        const other=await pair(scale,measure,'Units');
        for (const pinned of [false,true]) {
            const library=await other.bind(pinned);
            const result=await other.start('run',sizes,2);
            await pick(result,7,0,measure,'Scale(s.x)',1,2);
            await pick(result,11,0,measure,'Scale(s.y)',1,1);
            await pick(result,11,1,library,'value * 2L',2,2);
        }
        assert.equal(await calls(),before+'plan\n'.repeat(starts));
        console.log('PASS bound work · '+starts+' compiler commands, '+visited+' exact selections, both replacement refusals');
    } finally {
        await dispose();
        await cmd('boundWork.clear');
        await cmd('detachGivePackage');
        await api.commands.executeCommand('workbench.action.closeAllEditors');
        await fs.rm(dir,{recursive:true,force:true});
    }
};
