// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// POSIX. Build Editor/server, Library and RecordRunner in Release first.
// A package definition location is not a recorded operation. Exercise both
// real paths independently, including the command that serves the open plan.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const {pathToFileURL} = require('node:url');
const {createHash} = require('node:crypto');
const {spawn, spawnSync} = require('node:child_process');
const profiles = require('../client/profile');
const packageRun = require('../client/packageRun');
const {register} = require('../client/giveReplay');
const root = path.resolve(__dirname,'../../..');
const series = fs.readFileSync(path.join(root,'Experiments/ArrayExamples/Series.gv'),'utf8');
const helper = `public int Pick(int n) {
    var d = Push<int>(Start<int>(), n);
    return Read<int>(d, 0, -1);
}`;
const dll = (project,name)=>path.join(root,'Experiments',project,'bin/Release/net10.0',name+'.dll');
const library = dll('Library','Monad.Library');

function invoke(args,input='',status=0) {
    const r = spawnSync('dotnet',args,{input,encoding:'utf8'});
    assert.ifError(r.error);
    assert.equal(r.status,status,r.stderr);
    if (status) { assert.equal(r.stdout,''); return r.stderr; }
    return r.stdout;
}

function position(text,fragment) {
    const index = text.indexOf(fragment);
    assert(index>=0,fragment);
    const before = text.slice(0,index).split('\n');
    return {line:before.length-1,character:before.at(-1).length};
}

function write(dir,name,text) {
    const file = path.join(dir,name+'.gv');
    fs.writeFileSync(file,text);
    fs.writeFileSync(file+'.json',JSON.stringify({schema:'give.project.v3',source:name+'.gv'}));
    return {file,text,uri:pathToFileURL(file),version:1};
}

// Sequential stdio, one outstanding request. Keep this focused check runnable
// without a VS Code installation or an installed JSON-RPC client.
async function withServer(check) {
    const child=spawn('dotnet',[dll('Editor/server','Monad.LanguageServer')],{stdio:['pipe','pipe','inherit']});
    const stream=child.stdout[Symbol.asyncIterator]();
    let bytes=Buffer.alloc(0), id=0;
    async function more() {
        const next=await stream.next();
        assert(!next.done && bytes.length<(16<<20),'Incomplete or oversized LSP response');
        bytes=Buffer.concat([bytes,next.value]);
    }
    async function send(method,params={},notify=false) {
        const body=JSON.stringify({jsonrpc:'2.0',method,params,id:notify?undefined:++id});
        child.stdin.write('Content-Length: '+Buffer.byteLength(body)+'\r\n\r\n'+body);
        if (notify) return;
        for (;;) {
            while (!bytes.includes('\r\n\r\n')) await more();
            const start=bytes.indexOf('\r\n\r\n')+4;
            const end=start+Number(/^Content-Length: (\d+)/i.exec(bytes.toString('ascii',0,start))[1]);
            while (bytes.length<end) await more();
            const reply=JSON.parse(bytes.subarray(start,end));
            bytes=bytes.subarray(end);
            if (reply.id===undefined) continue;
            assert.equal(reply.id,id);
            if (reply.error) throw Object.assign(new Error(reply.error.message),reply.error);
            return reply.result;
        }
    }
    try {
        await send('initialize',{capabilities:{}});
        await send('initialized',{},true);
        const result=await check(send);
        await send('shutdown');
        await send('exit',{},true);
        return result;
    } finally { child.stdin.end(); profiles.clearPackage(); profiles.projects.clear(); }
}

async function imported(dir,send) {
    const lib=write(dir,'Series',series);
    const shared=write(dir,'Shared','namespace Helpers;\nimport Collections;\n'+helper);
    const callers=['East','West'].map((name,i)=>write(dir,name,
        'namespace '+name+';\nimport Helpers;\npublic int main(int n) { return Pick(n) + '+(i+1)+'; }'));
    const docs=[lib,shared,...callers];
    const ref=d=>({uri:d.uri.href,version:d.version});
    const read=async (_,d)=>fs.promises.readFile(d.file+'.json','utf8');
    for (const d of docs) {
        await send('textDocument/didOpen',{textDocument:{...ref(d),languageId:'monadsharp',text:d.text}},true);
        const manifest=await read(null,d);
        await send('monadsharp/giveProject',{textDocument:ref(d),manifest});
        profiles.projects.set(d,manifest);
    }
    const bytes=Buffer.from(invoke([library,'pack','Collections',lib.file]));
    const sha256=createHash('sha256').update(bytes).digest('hex');
    const bind=members=>send('monadsharp/givePackage',{textDocuments:members.map(ref),
        library:{modules:members.includes(lib)?[]:[{sha256,bytes:bytes.toString('base64')}],recordEntries:[]}});
    const plan=(id,textDocuments)=>send('monadsharp/givePackagePlan',{id,textDocuments});
    async function definition(from,call,uri,text,declaration) {
        const result=await send('textDocument/definition',{textDocument:ref(from),position:position(from.text,call)});
        const start=position(text,declaration);
        const name=call.slice(0,-1); // Exclude the opening ( or <.
        assert.equal(result.uri,uri);
        assert.deepEqual(result.range,{start,end:{...start,character:start.character+name.length}});
    }

    const binding=await bind(docs);
    assert(binding.valid);
    profiles.binding={id:binding.id,pins:[]};
    for (const d of docs) profiles.members.add(d);
    const original=await plan(binding.id,docs.map(ref));
    assert.equal(Buffer.from(original.bytes,'base64').toString(),invoke([library,'package',...docs.map(d=>d.file)]));
    await definition(shared,'Push<',lib.uri.href,series,'Push<T>');
    const api={env:{},workspace:{isTrusted:true,openTextDocument:async d=>d},
        window:{showTextDocument:async()=>{}},ViewColumn:{Beside:2}};
    for (const [i,d] of callers.entries()) {
        await definition(d,'Pick(',shared.uri.href,shared.text,'Pick(int');
        assert.throws(()=>profiles.guard(d,'give'),/Run Open Package/);
        const result=await packageRun.run(api,{}, {sendRequest:send},async()=>({cwd:root}),d,
            {entry:path.basename(d.file,'.gv')+'.main',input:'["4"]'},read);
        assert.equal(JSON.parse(result).value,String(5+i));
        // Standalone tracing cannot resolve the imported helper.
        assert.match(invoke([library,'project-trace',d.file],'',1),/GV4012/);
    }

    const stale=docs.map(ref);
    const moved=docs.map(ref);
    moved[2].uri=moved[2].uri.replace('East.gv','Away.gv');
    await assert.rejects(plan(binding.id,moved),{code:-32801});
    async function change(text) {
        shared.version++;
        await send('textDocument/didChange',{textDocument:ref(shared),contentChanges:[{text}]},true);
    }
    await change(shared.text.replace('d, 0,','d, 1,'));
    await assert.rejects(plan(binding.id,stale),{code:-32801});
    assert.notEqual((await plan(binding.id,docs.map(ref))).bytes,original.bytes);
    await change(shared.text);
    const pinned=await bind(docs.slice(1));
    assert(pinned.valid);
    await assert.rejects(plan(binding.id,docs.map(ref)),{code:-32801});
    await definition(shared,'Push<','give-module:/'+sha256+'/0.gv.txt',series,'Push<T>');
    await definition(shared,'Read<','give-module:/'+sha256+'/0.gv.txt',series,'Read<T>');
    assert.deepEqual(await plan(pinned.id,docs.slice(1).map(ref)),original);
    return original;
}

// Only a single source project supplies runtime line/column information.
// Compile this control independently. Never attach its spans to package bytes.
async function standalone(dir,plan) {
    const src=series.replaceAll('public ','private ')+'\n'+helper+
        '\npublic int main(int n) { return Pick(n) + 1; }\n';
    const {file}=write(dir,'Local',src);
    const bundle=path.join(dir,'trace.json');
    fs.writeFileSync(bundle,invoke([library,'project-trace',file]));
    const trace=JSON.parse(invoke([dll('RecordRunner','RecordRunner'),'--trace',bundle,'-'],'4'));
    assert.equal(trace.events.at(-1).value,'5');
    const lines=src.split('\n');
    const doc={version:1,uri:{fsPath:file},lineCount:lines.length,
        lineAt:i=>({text:lines[i]}),getText:()=>lines.join('\n')};
    const sent=[];
    let factory, adapter, seq=0;
    const listen=()=>({dispose(){}});
    const api={
        workspace:{isTrusted:true,getWorkspaceFolder(){},onDidChangeTextDocument:listen,onDidCloseTextDocument:listen},
        EventEmitter:class { event=handler=>{this.fire=handler;}; dispose(){} },
        DebugAdapterInlineImplementation:class { constructor(a) {adapter=a;} },
        debug:{registerDebugAdapterDescriptorFactory(_,f){factory=f;},
            startDebugging(_,configuration){
                factory.createDebugAdapterDescriptor({configuration});
                adapter.onDidSendMessage(m=>sent.push(m));
                return true;
            }}
    };
    const replay=register(api,{subscriptions:[]});
    await assert.rejects(replay(doc,plan),/scalar recording/);
    await assert.rejects(replay(doc,JSON.parse(Buffer.from(plan.bytes,'base64'))),/scalar recording/);
    assert.equal(adapter,undefined);
    assert(await replay(doc,trace));
    function request(command,args={},ok=true) {
        sent.length=0;
        adapter.handleMessage({type:'request',seq:++seq,command,arguments:args});
        assert.equal(sent[0].success,ok,sent[0].message);
        return sent[0].body;
    }
    function point(fragment) {
        const p=position(src,fragment);
        return {line:p.line+1,column:p.character+1};
    }
    const append=point('Append('), read=point('xs.values[n]');
    const set=path=>request('setBreakpoints',{source:{path},breakpoints:[append,read]}).breakpoints.map(b=>b.verified);
    const frame=()=>request('stackTrace').stackFrames[0];
    function check(at,op,value) {
        const f=frame();
        assert.deepEqual([f.source.path,f.line,f.column],[file,at.line,at.column]);
        assert(f.name.endsWith(' '+op),f.name);
        const vars=request('variables',{variablesReference:1}).variables;
        assert.equal(vars.find(v=>v.name==='Value').value,value);
        return f;
    }

    request('initialize'); request('launch'); request('configurationDone');
    assert.deepEqual(set(file),[true,true]);
    assert.deepEqual(set(path.join(dir,'Series.gv')),[false,false]);
    request('continue');
    const first=check(append,'ColumnAppend.int','48 bytes');
    request('continue');
    // Copy can share the exact expression with the indexed access.
    if (frame().name.endsWith(' Copy')) request('continue');
    check(read,'ColumnGet.int','4');
    request('reverseContinue');
    if (frame().name.endsWith(' Copy')) request('reverseContinue');
    assert.deepEqual(frame(),first);
    lines[read.line-1]=lines[read.line-1].replace('xs.values[n]','xs.values[0]');
    assert.notEqual(doc.getText(),src);
    assert.equal(doc.getText().length,src.length);
    doc.version++;
    request('stackTrace',{},false);
    assert.equal(sent.at(-1).event,'terminated');
    adapter.dispose();
}

const dir=fs.realpathSync(fs.mkdtempSync(path.join(os.tmpdir(),'give-template-')));
withServer(send=>imported(dir,send))
    .then(plan=>standalone(dir,plan))
    .then(()=>console.log('PASS open and pinned template identity, package execution, local replay and stale controls'))
    .catch(error=>{console.error(error);process.exitCode=1;})
    .finally(()=>fs.rmSync(dir,{recursive:true,force:true}));
