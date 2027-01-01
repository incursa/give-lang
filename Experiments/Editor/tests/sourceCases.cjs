// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// Use the actual folder command, packaged process and checked-in bin tests.
// The port supplies documents and changes only, never executable arguments.
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const {barrier,file,runFolderTool} = require('./linkedFixture.cjs');
const {hash} = require('../client/linkedLocations');
const {selectCases,selectHttp} = require('../client/linkedReplay');
const profiles = require('../client/profile');
const runner = require('../client/giveRunner');

module.exports = async function check({root,tools,folder,api,docs,invoke,reject,launch,run,lines,cancel,prepare,sessions,start,begin}) {
    const collections=path.resolve(__dirname,'../../../examples/collections');
    const bins='inventory/bins/';
    const frozen=bins+'typed/frozen/';
    async function add(dir,source,basename=path.basename(source)) {
        const origin=path.join(collections,source);
        const location=path.join(root,dir,basename);
        await fs.mkdir(path.dirname(location),{recursive:true});
        const text=await fs.readFile(origin,'utf8');
        const doc={uri:file(location),version:1,languageId:'monadsharp',text,getText:()=>doc.text};
        docs.push(doc);
        await fs.writeFile(location,'\uFEFF'+text);
        const manifest=JSON.stringify({schema:'give.project.v3',source:basename});
        await fs.writeFile(location+'.json',manifest);
        profiles.projects.set(doc,manifest);
        if (source.endsWith('/Counter.gv') || source.endsWith('/Desk.gv'))
            await fs.copyFile(origin+'.tests.json',location+'.tests.json');
        return doc;
    }
    const desk=await add('Desk 📐',bins+'Desk.gv');
    const counter=await add('Counter',bins+'typed/Counter.gv');
    const stock=await add('Rack A',frozen+'Stock.gv','Rack.gv');
    const key=await add('Rack B',frozen+'Locations.gv','Rack.gv');
    const length=await add('Inches','inventory/Length.gv');
    const index=await add('Index','FrozenDictionary.gv');
    const parts=[stock,length,index,key];
    const pathOf=doc=>doc.uri.fsPath;
    const edit=async (doc,text)=>{
        doc.text=text;
        doc.version++;
        await fs.writeFile(pathOf(doc),'\uFEFF'+text);
    };
    const replace=async target=>{
        await fs.copyFile(target,target+'.new');
        await fs.rename(target+'.new',target);
    };
    function bind(main=desk,libs=parts) {
        profiles.clearPackage();
        profiles.binding={id:'inventory',pins:[],views:new Map()};
        for (const doc of [...libs,main]) profiles.members.add(doc);
        api.window.activeTextEditor={document:main};
    }
    function cli(name,main,libs,...args) {
        const result=runFolderTool([path.join(tools,'GiveLocalRequests.dll'),'--package','test','--entry',name,
            ...libs.flatMap(doc=>['--source',pathOf(doc)]),...args,pathOf(main)],{timeout:12000});
        assert.equal(result.status,result.stderr ? 1 : 0,result.stderr);
        return result.stderr || result.stdout;
    }
    let gate,mutate,launches=0;
    runner.launch=async(request,token)=>{
        const caller=api.window.activeTextEditor.document;
        const libs=[...profiles.members].filter(d=>d!==caller);
        assert.deepEqual(request,{folder,cwd:tools,source:pathOf(caller),librarySource:pathOf(libs[0]),folderTest:true,
            ...(libs.length>1 ? {additional:libs.slice(1).map(pathOf)} : {})});
        launches++;
        const reply=await launch(request,token);
        if (gate) {
            gate.enter(token);
            await gate.released;
        }
        if (mutate) {
            const body=JSON.parse(reply.result);
            mutate(body);
            reply.result=JSON.stringify(body);
        }
        return reply;
    };

    bind();
    assert.equal(profiles.canRecordBuild(desk),false);
    assert.throws(()=>selectHttp(api,desk),/one saved library/);
    profiles.binding.pins.push({uri:file(pathOf(key)),sha256:hash(key.text)});
    assert.throws(()=>selectCases(api,desk),/Bind/);
    bind();
    key.isDirty=true;
    await reject(/changed/);
    key.isDirty=false;
    docs.push({uri:file(pathOf(index)+'.json'),isDirty:true});
    await reject(/changed/);
    docs.pop();
    prepare(()=>replace(pathOf(length)));
    await reject(/changed/);
    prepare();
    assert.equal(launches,0);
    const pass=await invoke({sources:[],modules:['bogus']});
    assert.deepEqual([pass.entry,pass.count,pass.mismatch],['Desk.main',11,null]);
    assert.match(pass.packageSha256,/^[a-f0-9]{64}$/);
    assert.equal(pass.planSha256,undefined);
    assert.match(cli('Desk.main',desk,[...parts].reverse()),/PASS Desk.main · 11 cases/);
    bind(counter);
    const other=await invoke();
    assert.deepEqual([other.entry,other.count,other.mismatch],['Counter.main',5,null]);
    assert.notEqual(other.packageSha256,pass.packageSha256);
    assert.match(cli('Counter.main',counter,parts),/PASS Counter.main · 5 cases/);
    assert.match(cli('Stock.Cut',counter,parts),/requires --entry Counter.main/);
    assert.match(cli('Desk.main',desk,parts,'--allow-read',hash('no')),/without modules/);
    assert.match(cli('Desk.main',desk,parts,'--module',pathOf(key),hash(key.text)),/without modules/);
    assert.match(cli('Desk.main',desk,[...parts,length]),/different library/);
    assert.match(cli('Desk.main',desk,[stock,index,length]),/Rack A.*Missing selected source.*Locations/);
    const copy=await add('Other',frozen+'Locations.gv');
    assert.match(cli('Desk.main',desk,[...parts,copy]),/Duplicate namespace Locations .*Rack B.*Other/);
    assert.match(cli('Desk.main',desk,[...parts,counter]),/outside the selected caller/);
    await edit(copy,'This is not a Give library.');
    assert.match(cli('Desk.main',desk,[...parts,copy]),/Other.*Locations\.gv.*GV4001/);
    const manifest=pathOf(key)+'.json';
    await fs.writeFile(manifest,'{"schema":"give.project.v3","source":"Wrong.gv"}');
    assert.match(cli('Desk.main',desk,parts),/Rack B.*Rack\.gv\.json/);
    await fs.writeFile(manifest,profiles.projects.get(key));
    const owner=key.text,library=stock.text;
    await edit(key,owner.replace('ordinal(number)','ordinal(missing)'));
    const wrong=cli('Desk.main',desk,parts);
    assert.match(wrong,/Rack B.*Rack\.gv/);
    assert.doesNotMatch(wrong,/Rack A/);
    await edit(key,owner);
    await edit(stock,library+'\nprivate int Bad(int n) { return Unknown(n); }\n');
    assert.match(cli('Desk.main',desk,parts),/Rack A.*Rack\.gv/);
    await edit(stock,library);
    const original=desk.text;
    await edit(desk,original.replace('import Stock;','import Stock;\nread int Price(int id);'));
    assert.match(cli('Desk.main',desk,parts),/even unused hooks/i);
    await edit(desk,original);
    await edit(stock,library.replace('Inches(13)','Inches(14)'));
    bind();
    assert.deepEqual((await invoke()).mismatch,
        {index:2,input:7,mode:'checked',expected:'3302',actual:'3556'});
    assert.match(cli('Desk.main',desk,parts),/Case 2.*Expected 3302, got 3556/);
    await edit(stock,library);
    bind();
    assert.deepEqual(await invoke(),pass);
    for (const action of [()=>replace(pathOf(key)),()=>replace(pathOf(index)+'.json'),
        ()=>{length.isDirty=true;},()=>bind(),()=>cancel()]) {
        gate=barrier();
        const pending=invoke();
        const token=await gate.entered;
        await action();
        gate.release();
        assert.equal(await pending,false);
        assert(token.isCancellationRequested);
        length.isDirty=false;
        bind();
        gate=null;
    }
    for (mutate of [r=>{r.documents.at(-1).manifestSha256=null;},r=>r.documents.reverse(),
        r=>r.documents.pop(),r=>{r.documents.at(-1).textSha256=hash('other');},r=>{r.packageSha256='';},
        r=>{r.mismatch={index:1,input:1,mode:'checked',expected:'3302',actual:'0'};}])
        await reject(/case report/);
    mutate=null;

    // An ordinary two-source loop can be tested with no scalar replay.
    await edit(desk,original);
    await edit(stock,'namespace Stock;\npublic int Cut(int n) { var s = 0; '+
        'for (var i = 0; i < n; i++) { s = s + i; } return s; }\n');
    await fs.writeFile(pathOf(desk)+'.tests.json',JSON.stringify({schema:'give.tests.v1',cases:[{input:'3',value:'3'}]}));
    bind(desk,[stock]);
    const loop=await invoke();
    assert.equal(loop.count,1);
    assert.equal(loop.mismatch,null);
    assert.match(loop.packageSha256,/^[a-f0-9]{64}$/);
    assert.equal(loop.planSha256,undefined);
    assert.match(cli('Desk.main',desk,[stock]),/PASS Desk.main · 1 case,/);
    function replay(helper=stock) {
        return runFolderTool([path.join(tools,'Monad.Library.dll'),'linked-source-trace',
            pathOf(helper),pathOf(desk),'-'],{input:'3',timeout:10000});
    }
    const refused=replay();
    assert.equal(refused.status,1,refused.stdout);
    assert.match(refused.stderr,/scalar|loop|iteration/i);
    // The scalar eligibility question belongs to the compiler. A dormant
    // helper can leave a replayable body even when its syntax includes a loop.
    for (const body of [
        'public int Cut(int n) { var s = 0; { s = n; } return s; }',
        'public int Cut(int n) { var s = 0; foreach (var i in Append(int[](), n)) { s = s + i; } return s; }',
        'private int Add(int s, int i) { return s+i; } public int Cut(int n) { return Fold(n,0,Add); }',
        'private int Slow(int n) { var s=0; for (var i=0;i<n;i++) { s=s+i; } return s; } public int Cut(int n) { return n; }'
    ]) {
        await edit(stock,'namespace Stock;\n'+body+'\n');
        bind(desk,[stock]);
        const result=await invoke();
        assert.equal(result.count,1,body);
        assert.equal(result.mismatch,null,body);
        const record=replay();
        assert([0,1].includes(record.status));
        assert.equal(!!result.planSha256,record.status===0,body);
    }
    await edit(desk,'namespace Desk;\nimport Length;\nprivate record Offcut { Inches length; }\n'+
        'public int main(int n) { var cut = Offcut(Inches(n)); return ToTenths(cut.length); }\n');
    await fs.writeFile(pathOf(desk)+'.tests.json',JSON.stringify({schema:'give.tests.v1',cases:[{input:'12',value:'3048'}]}));
    bind(desk,[length]);
    const wrapped=await invoke();
    assert.equal(wrapped.count,1);
    assert.equal(wrapped.mismatch,null);
    assert.equal(wrapped.planSha256,undefined);
    assert.match(replay(length).stderr,/GV4004/);
    assert.equal(sessions.length,0);
    assert.equal(profiles.binding.retire.size,0);
    console.log('PASS pure typed bin source sets, exact identity, admission, mismatch, cancellation and test-only loop');
    await edit(desk,original);
    await edit(stock,library);
    await fs.unlink(pathOf(desk)+'.tests.json');
    bind();
    await require('./sourceInput.cjs')({api,tools,folder,desk,counter,stock,parts,bind,edit,replace,run,
        lines,launch,cancel,prepare,sessions,start,begin,deskPackage:pass.packageSha256,counterPackage:other.packageSha256});
};
