// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');

module.exports = async function componentLibrary({open,change,query,send,at}) {
    const folder = path.resolve(__dirname,'../../../examples/collections');
    const load = file => fs.readFile(path.join(folder,file+'.gv'),'utf8');
    const buckets = await open('Buckets.gv',await load('Buckets'));
    const original = await load('buckets/Sorter');
    const sorter = await open('Sorter.gv',original);
    const client = await open('Mirror.gv','namespace Mirror; import Sorter; '+
        'public Queue[] Copy(Ticket[] jobs){return Route(jobs);}');
    const bind = (...files) => send('givePackage',{
        textDocuments:files.map(f=>f.doc),library:{modules:[],recordEntries:[]}});
    const plan = (binding,...files) => send('givePackagePlan',{
        id:binding.id,textDocuments:files.map(f=>f.doc)});
    const definition = async (file,key,owner,name,site) => {
        const where=await query('definition',file,key);
        assert.deepEqual(where,{uri:owner.doc.uri,range:{start:at(owner,site),end:at(owner,site,name.length)}});
    };
    try {
        const first=await bind(sorter,buckets);
        assert.equal(first.valid,true);
        assert.equal(first.entries,0);
        await definition(sorter,'AddItem(groups',buckets,'AddItem','AddItem<T>');
        await assert.rejects(plan(first,sorter,buckets),/No service entries/);
        const second=await bind(buckets,client,sorter);
        assert.equal(second.valid,true);
        assert.equal(second.entries,0);
        await definition(client,'Route(jobs',sorter,'Route','Route(Ticket');
        await change(sorter,original.replace('AddItem(groups','Missing(groups'));
        assert.equal(await query('definition',client,'Route(jobs'),null);
        await assert.rejects(plan(second,buckets,client,sorter),/diagnostics/);
        await change(sorter,'\n'+original);
        await definition(client,'Route(jobs',sorter,'Route','Route(Ticket');
        await assert.rejects(plan(second,buckets,client,sorter),/No service entries/);
        const desk=await open('Dispatch.gv',await load('buckets/Dispatch'));
        const third=await bind(sorter,desk,buckets);
        assert.equal(third.valid,true);
        assert.equal(third.entries,1);
        assert.deepEqual((await plan(third,sorter,desk,buckets)).entries,['Dispatch.main']);
        console.log('PASS component-only libraries, definition, repair, service refusal and scalar consumer');
    } finally {
        await send('givePackage',{textDocuments:[]});
    }
};
