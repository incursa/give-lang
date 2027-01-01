// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// Build Library and RecordRunner (Release) first. Send both anonymous
// socket frames through the same inherited descriptor as the POSIX launcher.
const fs=require('node:fs');
const path=require('node:path');
const assert=require('node:assert/strict');
const {spawnSync}=require('node:child_process');
const {decode}=require('../client/giveOperations');
const root=path.resolve(__dirname,'../../..');
const dir=fs.mkdtempSync(path.join(require('node:os').tmpdir(),'give-observe-'));
const dll=(project,name)=>process.argv.includes('--published')
    ? path.join(__dirname,'../client/server/tools',name+'.dll')
    : path.join(root,'Experiments',project,'bin/Release/net10.0',name+'.dll');
const compiler=dll('Library','Monad.Library');
const runner=dll('RecordRunner','RecordRunner');

function invoke(args,input) {
    const r=spawnSync('dotnet',args,{input,stdio:['pipe','pipe','pipe','pipe'],maxBuffer:16<<20});
    assert.ifError(r.error);
    assert.equal(r.signal,null);
    return r;
}
function identical(a,b) {
    assert.equal(a.status,b.status);
    assert.deepEqual(a.stdout,b.stdout);
    assert.deepEqual(a.stderr,b.stderr);
    assert.equal(a.output[3].length,0);
}
function check(file,input,code,secret) {
    const text=fs.readFileSync(file,'utf8');
    const manifest=fs.readFileSync(file+'.json','utf8');
    const source={getText:()=>text,positionAt:offset=>{
        const prefix=text.slice(0,offset).split('\n');
        return {line:prefix.length-1,character:prefix.at(-1).length};
    }};
    const build=invoke([compiler,'project-observed',file]);
    assert.equal(build.status,0,build.stderr.toString());
    identical(invoke([compiler,'project-plan',file]),build);
    const plan=path.join(dir,'plan.json');
    fs.writeFileSync(plan,build.stdout);
    const actual=invoke([runner,'--observe',plan,'-'],input);
    identical(invoke([runner,plan,'-'],input),actual);
    assert.equal(actual.status,code,actual.stderr.toString());
    const wire=Buffer.concat([build.output[3],actual.output[3]]).toString('utf8');
    assert(!wire.includes(secret));
    const result=decode(wire,source,manifest);
    assert(result);
    assert.equal(decode(wire,source,manifest+' '),null);
    assert.equal(decode(wire,{...source,getText:()=>text+' '},manifest),null);
    assert.equal(decode(wire.slice(0,-1),source,manifest),null);
    const [sites,run]=wire.trimEnd().split('\n').map(JSON.parse);
    const modify=delta=>decode(JSON.stringify(sites)+'\n'+JSON.stringify({...run,...delta})+'\n',source,manifest);
    assert.equal(modify({plan:'0'.repeat(64)}),null);
    assert.equal(modify({events:[{...run.events[0],slot:999}]}),null);
    assert.equal(modify({events:[{...run.events[0],phase:'bad'}]}),null);
    assert.equal(modify({events:Array(4097).fill(run.events[0])}),null);
    for(const e of run.events)
        assert.deepEqual(Object.keys(e).sort(),['method','operation','phase','slot']);
    return result;
}

try {
    const prompt=path.join(root,'Experiments/ConsoleChecks/Prompt.gv');
    const secret='sensitive-🪁';
    const p=check(prompt,secret+'\n4\n',0,secret);
    assert(p.success && !p.truncated);
    assert.deepEqual(p.events.filter(e=>e.operation.startsWith('host.')).map(e=>e.line),[5,6,7,8,9,10,11]);
    const fail=check(prompt,'',1,'Name?');
    assert(!fail.success);
    assert.equal(fail.events.find(e=>e.phase==='fault').line,6);
    const receipt=check(path.join(root,'examples/learn/Receipt.gv'),'0',3,'Pencil order');
    assert(receipt.success);
    assert.deepEqual(receipt.events.filter(e=>e.operation.endsWith('WriteLine')).map(e=>e.phase),
        ['settled','skipped','settled']);
    const long=path.join(dir,'Long.gv');
    fs.writeFileSync(long,`namespace LongRun;
import Give.Console;
public int main(int n) {
    var x = 0;
    for(var i = 0; i < n; i++){x = x+1;}
    Console.WriteLine("after-limit" + FormatInt(x));
    return 0;
}
`);
    fs.writeFileSync(long+'.json','{"schema":"give.project.v3","source":"Long.gv"}');
    const capped=check(long,'5000',0,'after-limit');
    assert(capped.truncated && capped.success);
    assert.equal(capped.events.length+capped.unmapped,4096);
    console.log('PASS exact plan/stdout/stderr/exit, one-use recording frames, fault, skipped write, 4096 cap, stale and malformed metadata');
} finally { fs.rmSync(dir,{recursive:true,force:true}); }
