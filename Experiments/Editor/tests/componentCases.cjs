// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const {barrier} = require('./linkedFixture.cjs');
const profiles = require('../client/profile');
const runner = require('../client/giveRunner');

module.exports = async function check({app,library,source,helper,cases,api,bind,component,
        update,lines,launch,folder,tools,sessions}) {
    const collections = path.resolve(__dirname,'../../../examples/collections');
    const read = file=>fs.readFile(path.join(collections,file),'utf8');
    const original = [app.text,library.text,await fs.readFile(cases)];
    const prompt = api.window.showInputBox;
    const suite = await read('buckets/Sorter.gv.tests.json');
    const buckets = await read('Buckets.gv');
    await update(library,buckets);
    await update(app,await read('buckets/Sorter.gv'));
    await fs.writeFile(cases,suite);
    let answer, launches=0, gate, mutate;
    api.window.showInputBox=async options=>{
        assert.equal(options.value,undefined);
        assert.match(options.prompt,/Main\.gv/);
        assert(options.validateInput('Route'));
        assert.equal(options.validateInput('Sorter.Route'),undefined);
        return answer;
    };
    runner.launch=async(request,token)=>{
        assert.deepEqual(request,{folder,cwd:tools,source,librarySource:helper,folderTest:true,component:answer});
        launches++;
        const result=await launch(request,token);
        if (gate) { gate.enter(token); await gate.released; }
        if (mutate) {
            const body=JSON.parse(result.result);
            mutate(body);
            result.result=JSON.stringify(body);
        }
        return result;
    };
    // Neither an argument nor a test document gets to choose an entry.
    for (answer of [undefined,'Route','-h','Sorter.Route\n--help','a.b.c;run'])
        assert.equal(await component('Sorter.Route'),false);
    assert.equal(launches,0);
    answer='Sorter.Route';
    const pass=await component('Other.Route');
    assert.deepEqual(pass,{entry:'Sorter.Route',count:7,mismatch:null});
    assert.equal(launches,1);
    assert.match(lines.at(-1),/PASS Sorter.Route .*7 cases, checked and prepared/);
    for (answer of ['Give.Buckets.Route','Sorter.Absent']) assert.equal(await component(),false);
    answer='Sorter.Route';
    const bad=JSON.parse(suite);
    const ticket=bad.cases[1].value[0].fields.jobs[0].fields;
    ticket.id='9007199254740992';
    await fs.writeFile(cases,JSON.stringify(bad));
    const wrong=(await component()).mismatch;
    assert.deepEqual(wrong,{index:2,mode:'checked',path:'value[0].fields.jobs[0].fields.id',
        expected:'"9007199254740992"',actual:'"9007199254740993"'});
    assert.match(lines.at(-1),/Case 2 of 7 .*fields.id.*9007199254740992.*9007199254740993/);
    ticket.id='9007199254740993';
    ticket.notes.pop();
    await fs.writeFile(cases,JSON.stringify(bad));
    assert.deepEqual((await component()).mismatch,{index:2,mode:'checked',
        path:'value[0].fields.jobs[0].fields.notes.length',expected:'1',actual:'2'});
    ticket.notes.push('a');
    await fs.writeFile(cases,JSON.stringify(bad));
    assert.equal((await component()).mismatch.path,'value[0].fields.jobs[0].fields.notes[1]');
    const saved=JSON.stringify(bad);
    const common='q'.repeat(500)+'🎸'+'a'.repeat(250);
    ticket.notes[1]=common+'AAA';
    bad.cases[1].input[0].fields.notes[1]=common+'BBB';
    await fs.writeFile(cases,JSON.stringify(bad));
    const long=(await component()).mismatch;
    assert.equal(long.path,'value[0].fields.jobs[0].fields.notes[1]');
    assert.match(long.expected,/^\.\.\..*AAA"$/);
    assert.match(long.actual,/^\.\.\..*BBB"$/);
    await fs.writeFile(cases,saved);
    for (mutate of [r=>{r.entry='Sorter.Other';},r=>{r.documents.reverse();},r=>{r.testsSha256='0'.repeat(64);},
        r=>{r.mismatch.index=88;},r=>{r.mismatch.path='value[0].fields.unknown';},
        r=>{r.mismatch.expected='"wrong"';},r=>{r.mismatch.actual='a\nb';}]) {
        assert.equal(await component(),false);
        assert.match(lines.at(-1),/report does not match/);
    }
    mutate=null;
    await fs.writeFile(cases,suite);
    for (const target of [source,source+'.json',helper,cases]) {
        gate=barrier();
        const pending=component();
        const token=await gate.entered;
        await fs.copyFile(target,target+'.new');
        await fs.rename(target+'.new',target);
        gate.release();
        assert.equal(await pending,false);
        assert(token.isCancellationRequested);
        assert.match(lines.at(-1),/changed/);
        gate=null;
        bind();
    }
    await update(app,app.text.replace('import Give.Buckets;', '$&\nread int Provider(int n);'));
    assert.equal(await component(),false);
    assert.match(lines.at(-1),/GV4011/);
    // A public array port already failed the retained layout check.
    // Verify the independent no-host rule with a plain scalar entry.
    await update(app,'namespace Sorter; import Give.Buckets; read int Provider(int n); public int Route(int n){return n;}');
    assert.equal(await component(),false);
    assert.match(lines.at(-1),/hook|pure/i);
    await update(app,await read('buckets/Sorter.gv'));
    assert.deepEqual(await component(),pass);
    assert.equal(sessions.length,0);
    assert.equal(profiles.binding.retire.size,0);
    await update(app,original[0]);
    await update(library,original[1]);
    await fs.writeFile(cases,original[2]);
    api.window.showInputBox=prompt;
    console.log('PASS typed component cases, exact nested mismatch, prompt, snapshot and dormant hook checks');
};
