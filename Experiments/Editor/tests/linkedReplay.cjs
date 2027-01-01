// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// Exercise the registered inline adapter with the actual linked trace bytes.
// The port below can hold a reply between process exit and the debug launch.
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const os = require('node:os');
const profiles = require('../client/profile');
const {compile,barrier,file,fixture} = require('./linkedFixture.cjs');
const {hash} = require('../client/linkedLocations');
const runner = require('../client/giveRunner');
const saved = runner.launch;
const launches = [];
let hold;
runner.launch = async ({pin,source,replay,input}) => {
    assert.equal(replay,'linked');
    const result = compile('linked-trace',pin.file,pin.sha256,source,'-',input);
    launches.push({file:source,result});
    if (hold) {
        const wait = hold;
        hold = undefined;
        wait.enter();
        await wait.released;
    }
    return {result};
};
const {record} = require('../client/linkedReplay');
runner.launch = saved;

async function test(root) {
    const sample=path.resolve(__dirname,'../../../examples/learn/Temperature/ThermalUnits.gv');
    const artifact=compile('pack','ThermalUnits',sample);
    const pin={uri:file(path.join(root,'heat.json')),sha256:hash(artifact)};
    await fs.writeFile(pin.uri.fsPath,artifact);
    const {api,docs,sessions,edits,disk,selections,start,begin}=fixture();
    const open=async (d,input='5')=>{
        const paths=async()=>({cwd:path.dirname(d.uri.fsPath),source:d.uri.fsPath});
        assert(await record(api,{},paths,d,input,start));
        return sessions.at(-1);
    };
    const pathInPin='/'+pin.sha256+'/0.gv.txt';
    const virtual='give-module:'+pathInPin;
    const text=JSON.parse(artifact).sources[0];
    const library={uri:api.Uri.parse(virtual),getText:()=>text};
    docs.push(library);
    const source=['namespace Two;','import ThermalUnits;','public int main(int n){',
        '   var x=ReadingFahrenheitTenths(CelsiusReadingTenths(n));',
        '   var y=ReadingFahrenheitTenths(CelsiusReadingTenths(n+5));',
        '   return x-y;','}'].join('\r\n')+'\r\n// 😃\r\n';
    const manifest='{"schema":"give.project.v3","source":"Compare.gv"}\n';
    async function copy(name) {
        const folder=path.join(root,name);
        await fs.mkdir(folder);
        const filename=path.join(folder,'Compare.gv');
        await fs.writeFile(filename,source);
        await fs.writeFile(filename+'.json',manifest);
        const doc={uri:file(filename),languageId:'monadsharp',version:1,getText:()=>source};
        docs.push(doc);
        profiles.projects.set(doc,manifest);
        return doc;
    }
    const a=await copy('Dir A'), b=await copy('Dir B');
    function bind() {
        profiles.clearPackage();
        profiles.binding={pins:[pin],views:new Map([[pathInPin,text]])};
        profiles.members.add(a);
        profiles.members.add(b);
    }
    bind();
    const left=await open(a),right=await open(b);
    assert.equal(launches[0].result,launches[1].result);
    assert.notEqual(left.session.configuration.capture,right.session.configuration.capture);
    await assert.rejects(start(a,JSON.parse(launches[0].result)),/original library selection/);
    await left.send('launch',right.session.configuration,false);
    assert.equal(left.ended(),1);
    await begin(right);
    const set=(s,source,points)=>s.send('setBreakpoints',{source,breakpoints:points}).then(r=>r.breakpoints);
    const point=[{line:14,column:12}];
    assert((await set(right,{path:virtual},point))[0].verified);
    for (const source of [{path:pathInPin},{path:virtual,sourceReference:1},{path:virtual+'?v=1'},
        {path:virtual+'#section'},{path:virtual.replace(':/', ':///')},{path:virtual.replace('/0.', '/./0.')},
        {path:a.uri.fsPath}])
        assert.equal((await set(right,source,point))[0].verified,false);
    assert((await set(right,{path:b.uri.fsPath},[{line:6,column:11}]))[0].verified);
    await right.send('continue');
    const first=await right.stack();
    assert.deepEqual([first.source.path,first.line,first.column,first.endLine,first.endColumn],[virtual,14,12,14,36]);
    assert.equal((await right.vars()).Value,'329');
    assert.equal((await right.vars())['Lexical site 1'],'Compare.gv:4:10');
    api.window.activeTextEditor={document:library};
    await start.showSite();
    assert.deepEqual(selections.at(-1),[b.uri.toString(),3,9,3,57]);
    await start.showSite();
    assert.deepEqual(selections.at(-1),[virtual,13,11,13,35]);
    await right.send('continue');
    assert.equal((await right.vars()).Value,'338');
    assert.equal((await right.vars())['Lexical site 1'],'Compare.gv:5:10');
    await right.send('continue');
    assert.equal((await right.stack()).source.path,b.uri.fsPath);
    assert.equal((await right.vars()).Result,'-9');
    await right.send('reverseContinue');
    assert.equal((await right.vars()).Value,'338');
    await set(right,{path:b.uri.fsPath},[]);
    await right.send('reverseContinue');
    assert.equal((await right.vars()).Value,'329');
    await right.send('continue');
    assert.equal((await right.vars()).Value,'338');
    assert.equal(launches.length,2);

    const wait=hold=barrier();
    const pending=open(a);
    await wait.entered;
    edits.fire({document:a,contentChanges:[{}]});
    wait.release();
    await assert.rejects(pending,/expired/);
    assert.equal(sessions.length,2);
    assert.equal(right.ended(),0);
    await right.send('reverseContinue');
    assert.equal((await right.vars()).Value,'329');

    const selection=barrier(),before=selections.length;
    const openDoc=api.workspace.openTextDocument;
    api.workspace.openTextDocument=async uri=>{selection.enter();await selection.released;return openDoc(uri);};
    const pendingSite=start.showSite();
    await selection.entered;
    await right.send('continue');
    await right.send('reverseContinue');
    selection.release();
    await pendingSite;
    assert.equal(selections.length,before);
    api.workspace.openTextDocument=openDoc;
    bind();
    assert.equal(right.ended(),1);
    await right.send('stackTrace',{},false);
    assert.throws(()=>api.debug.factory.createDebugAdapterDescriptor(right.session));

    const fault=await open(b,'1193046294');
    await begin(fault);
    await fault.send('continue');
    assert.equal((await fault.vars()).Phase,'fault');
    assert.equal((await fault.vars()).Value,'Overflow');
    assert.equal((await fault.stack()).line,14);
    assert(!(await set(fault,{path:virtual},[{line:14,column:12}]))[0].message);
    assert.equal((await set(fault,{path:b.uri.fsPath},[{line:6,column:11}]))[0].verified,false);
    await fault.send('next');
    assert.equal((await fault.vars()).Phase,'propagated');
    assert.equal((await fault.vars())['Run failed'],'Overflow');
    assert.equal((await fault.stack()).source.path,b.uri.fsPath);
    assert.equal((await fault.vars()).Event,'16/16');
    disk.fire(pin.uri);
    assert.equal(fault.ended(),1);

    // A disk-only edit can leave the plan bytes and open buffer untouched.
    for (const [file,body] of [[a.uri.fsPath,source],[a.uri.fsPath+'.json',manifest],[pin.uri.fsPath,artifact]]) {
        const trial=await open(a);
        await begin(trial);
        await fs.appendFile(file,' ');
        await trial.send('stackTrace',{},false);
        await fs.writeFile(file,body);
        await trial.send('stackTrace',{},false);
        assert.equal(trial.ended(),1);
    }
    const earlier=launches.length;
    await assert.rejects(open(a,'2147483648'),/decimal int/);
    await assert.rejects(open(a,'1\n2'),/decimal int/);
    assert.equal(launches.length,earlier);
    for (const s of sessions) s.adapter.dispose();
    assert.equal(disk.callbacks.size,0);
    assert.equal(edits.callbacks.size,0);
    assert.equal(profiles.binding.retire.size,0);
    profiles.clearPackage();
    console.log('PASS linked replay session identity, held replies, exact sources, breakpoints, fault propagation and expiry');
}

(async()=>{
    const root=await fs.mkdtemp(path.join(os.tmpdir(),'linked replay '));
    try { await test(await fs.realpath(root)); }
    finally { await fs.rm(root,{recursive:true,force:true}); }
})().catch(error=>{ console.error(error); process.exitCode=1; });
