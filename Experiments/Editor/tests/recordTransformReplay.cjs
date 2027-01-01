// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// POSIX, after Release builds of Library and RecordRunner. Capture each case
// once per target, then exercise the inline adapter entirely offline.
const assert = require('node:assert/strict');
const child = require('node:child_process');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const {PassThrough} = require('node:stream');

const chain = Array.from({length:150},(_,i)=>
    '    var v'+i+' = '+(i?'v'+(i-1):'n')+' + 1;').join('\n');
const source = `namespace Replay;
private bool Positive(int start, int divisor) { return start > 0; }
public record Counts { int start; int divisor; requires Positive; }
public record Request { Counts info; bool enabled; text note; }
public record Reply { int amount; text note; }
public Reply main(Request order) {
    return Reply(Choose(order.info, order.enabled), order.note);
}
private int Choose(Counts c, bool enabled) {
    return if (enabled) {
        Grow(c.start) / c.divisor
    } else {
        c.start + Bonus
    };
}
private int Grow(int n) {
${chain}
    return v149;
}
private int Square(int n) { return n * n; }
private const int Bonus = Square(3);
`;
const manifest = JSON.stringify({schema:'give.project.v3',source:'Check.gv'});
const note = 'private-note 🪁';
function document(file,text) {
    const lines=text.split('\n');
    return {uri:{fsPath:file},version:1,lineCount:lines.length,lineAt:i=>({text:lines[i]}),
        getText:()=>text,positionAt(offset) {
            const prefix=text.slice(0,offset).split('\n');
            return {line:prefix.length-1,character:prefix.at(-1).length};
        }};
}

function invoke(project,name,args,input='') {
    const dll = path.resolve(__dirname,'../..',project,'bin/Release/net10.0',name+'.dll');
    const r = child.spawnSync('dotnet',[dll,...args],{input,encoding:'utf8',stdio:['pipe','pipe','pipe','pipe']});
    assert.ifError(r.error);
    assert.equal(r.signal,null);
    return r;
}

async function test(dir) {
    const file = path.join(dir,'Check.gv'), plan = path.join(dir,'plan.json');
    fs.writeFileSync(file,source);
    fs.writeFileSync(file+'.json',manifest);
    const evaluation=invoke('Library','Monad.Library',['project-build-trace',file]);
    assert.equal(evaluation.status,0,evaluation.stderr);
    const compiler=JSON.parse(evaluation.stdout);
    assert(compiler.success && !compiler.truncated);
    const refused=invoke('Library','Monad.Library',['project-trace',file]);
    assert.equal(refused.status,1);
    assert.match(refused.stderr,/MS5299.*Retained replay is unavailable/);
    assert.equal(refused.stdout,'');

    const build = invoke('Library','Monad.Library',['project-observed',file]);
    assert.equal(build.status,0,build.stderr);
    assert.equal(JSON.parse(build.stdout).schema,'give.transform.v2');
    fs.writeFileSync(plan,build.stdout);
    function record(start,divisor,enabled,amount) {
        const input = JSON.stringify({type:'Request',fields:{note,enabled,info:{type:'Counts',fields:{divisor,start}}}});
        const r = invoke('RecordRunner','RecordRunner',['--observe',plan,'-'],input);
        assert.equal(r.status,amount===null?1:0,r.stderr);
        if (amount===null) assert.equal(r.stdout,'');
        else assert.deepEqual(JSON.parse(r.stdout),{type:'Reply',fields:{amount,note}});
        assert(!r.output[3].includes('private-note'));
        return {r,input};
    }
    const invalid = record('0','0',true,null);
    const alternate = record('4','0',false,'13');
    const selected = record('4','2',true,'77');
    const divided = record('4','0',true,null);

    // Equivalent compact helper fits a scalar plan. It has point locations
    // and value observations, unlike the retained application's status log.
    const small=source.replace(chain,'    var v149 = n + 150;');
    const compact=path.join(dir,'Compact.gv');
    fs.writeFileSync(compact,small);
    fs.writeFileSync(compact+'.json',manifest.replace('Check.gv','Compact.gv'));
    const scalar=invoke('Library','Monad.Library',['project-trace',compact]);
    assert.equal(scalar.status,0,scalar.stderr);
    assert.equal(JSON.parse(scalar.stdout).plan.schema,'give.scalar.v8');
    const scalarFile=path.join(dir,'scalar.json');
    fs.writeFileSync(scalarFile,scalar.stdout);
    function traceScalar({input}) {
        const r=invoke('RecordRunner','RecordRunner',['--trace',scalarFile,'-'],input);
        assert.equal(r.status,0,r.stderr);
        return JSON.parse(r.stdout);
    }
    const oldContract=traceScalar(invalid);
    assert.equal(oldContract.failure,'Contract');
    assert(!oldContract.events.some(e=>e.operation==='Div'));
    const oldFault=traceScalar(divided);
    assert.equal(oldFault.failure,'DivisionByZero');
    const oldValue=traceScalar(selected);
    assert.equal(oldValue.failure,null);
    assert.equal(oldValue.events.find(e=>e.operation==='Div').value,'77');
    assert(!traceScalar(alternate).events.some(e=>e.operation==='Div'));

    // No tool may be launched on replay, even when revisiting the fault.
    for (const key of Object.keys(launchers))
        child[key] = ()=>assert.fail('Replay attempted '+key);
    const history = require('../client/giveApplication');
    const {register} = require('../client/giveReplay');
    const doc=document(file,source);
    const sent = [];
    let factory, adapter, seq=0;
    const listen = ()=>({dispose(){}});
    const api = {
        workspace:{isTrusted:true,getWorkspaceFolder(){},onDidChangeTextDocument:listen,onDidCloseTextDocument:listen},
        EventEmitter:class { event=callback=>{this.fire=callback;}; dispose(){} },
        SymbolKind:{Function:11},
        commands:{executeCommand:async()=>[{kind:11,name:'main',
            selectionRange:{start:doc.positionAt(source.indexOf('main('))}}]},
        DebugAdapterInlineImplementation:class { constructor(a) {adapter=a;} },
        debug:{registerDebugAdapterDescriptorFactory(_,f){factory=f;},
            startDebugging(_,configuration){
                factory.createDebugAdapterDescriptor({configuration});
                adapter.onDidSendMessage(m=>sent.push(m));
                return true;
            }}
    };
    const replay = register(api,{subscriptions:[]});
    function request(command,args={},ok=true) {
        sent.length=0;
        adapter.handleMessage({seq:++seq,type:'request',command,arguments:args});
        assert.equal(sent[0].success,ok,sent[0].message);
        return sent[0].body;
    }
    async function start(document,trace) {
        assert(await replay(document,trace));
        request('initialize'); request('launch'); request('configurationDone');
    }
    async function open({r,input}) {
        const capture=history.capture(), stream=new PassThrough();
        capture.attach(stream);
        stream.write(build.output[3]);
        stream.end(r.output[3]);
        capture.input(Buffer.byteLength(input));
        const binding={consoleApp:false,inputs:1,output:'Reply'};
        if (r.status) {
            capture.failed(r.status);
            capture.failure(doc,manifest,binding);
        } else {
            capture.output(Buffer.byteLength(r.stdout));
            capture.complete(doc,manifest,binding,r.status,r.stdout);
        }
        const trace=await history.snapshot(api,doc,manifest);
        assert(trace.recorded && !trace.truncated);
        assert(!trace.events.some(e=>e.operation==='Result'));
        assert(!JSON.stringify(trace).includes('private-note'));
        assert(!trace.events.some(e=>e.operation==='Mul'));
        await start(doc,trace);
        return trace;
    }
    function site(line,expression,document=doc) {
        const column=document.lineAt(line-1).text.indexOf(expression)+1;
        assert(column>0);
        return {line,column};
    }
    function check(line,expression,operation) {
        const f=request('stackTrace').stackFrames[0];
        const {column}=site(line,expression);
        assert.deepEqual([f.source.path,f.line,f.column,f.endLine,f.endColumn],
            [file,line,column,line,column+expression.length]);
        assert.match(f.name,operation);
        const fields=request('variables',{variablesReference:1}).variables;
        const vars=Object.fromEntries(fields.map(v=>[v.name,v.value]));
        assert.equal(vars.Source,'Check.gv:'+line+':'+column);
        return vars;
    }
    const breaks=(...breakpoints)=>request('setBreakpoints',{source:{path:file},breakpoints}).breakpoints;

    const changed=document(file,source.replace('Square(3)','Square(4)'));
    await assert.rejects(replay(changed,compiler),/different source/);
    const wire=build.output[3]+selected.r.output[3];
    assert.equal(require('../client/giveOperations').decode(wire,changed,manifest),null);

    // These two recorders supply only a start position.
    function point(document,line,expression,op) {
        const f=request('stackTrace').stackFrames[0];
        const {column}=site(line,expression,document);
        assert.deepEqual([f.source.path,f.line,f.column],[document.uri.fsPath,line,column]);
        assert(f.name.endsWith(' '+op),f.name);
        return Object.fromEntries(request('variables',{variablesReference:1}).variables.map(v=>[v.name,v.value]));
    }
    await start(doc,compiler);
    request('next');
    const square=point(doc,169,'n * n','Mul');
    assert.equal(square.Stage,'Compiler evaluation');
    assert.equal(square.Calculation,'3 × 3 → 9');
    request('next');
    assert.equal(point(doc,170,'Square(3)','Freeze').Value,'9');
    request('stepBack');
    assert.deepEqual(point(doc,169,'n * n','Mul'),square);
    adapter.dispose();

    const previous=document(compact,small);
    await start(previous,oldContract);
    request('continue');
    assert.equal(point(previous,6,'order','Require').Value,'Contract');
    adapter.dispose();

    await start(previous,oldFault);
    request('continue');
    const divide=point(previous,11,'Grow(c.start) / c.divisor','Div');
    assert.equal(divide.Stage,'Scalar execution');
    assert.equal(divide.Value,'DivisionByZero');
    request('stepBack');
    request('next');
    assert.deepEqual(point(previous,11,'Grow(c.start) / c.divisor','Div'),divide);
    adapter.dispose();

    const rejected=await open(invalid);
    assert(!rejected.events.some(e=>['Program.main','Program.Choose','Program.Grow'].includes(e.function)));
    assert(breaks(site(2,'start > 0'))[0].verified);
    request('continue');
    check(2,'start > 0',/Positive #\d+ Greater$/);
    request('continue');
    assert.equal(sent.at(-1).body.reason,'exception');
    const fault=check(6,'order',/RecordEntry #\d+ Require$/);
    assert.equal(fault.Phase,'fault');
    assert.match(fault.Reason,/fault/);
    request('next');
    assert.equal(check(6,'order',/call\.Program\.main$/).Phase,'propagated');
    request('stepBack');
    assert.deepEqual(check(6,'order',/Require$/),fault);
    adapter.dispose();

    const branch=await open(alternate);
    assert(!branch.events.some(e=>e.operation==='Div'||e.function.startsWith('Program.Grow')));
    const [missing,active]=breaks(site(11,'Grow(c.start)'),site(13,'c.start + Bonus'));
    assert(!missing.verified && active.verified);
    // Lazy unselected operands have no event. Do not infer an observed skip.
    assert.match(missing.message,/No operation was recorded/);
    request('continue');
    // The field and its enclosing sum share a start coordinate.
    check(13,'c.start',/Choose #\d+ Field\.0$/);
    request('next');
    check(170,'Square(3)',/Bonus #\d+ Const$/);
    request('next');
    check(13,'Bonus',/call\.Program\.Bonus$/);
    request('next');
    check(13,'c.start + Bonus',/Choose #\d+ Add$/);
    adapter.dispose();

    await open(divided);
    request('continue');
    assert.equal(sent.at(-1).body.reason,'exception');
    const activeFault=check(11,'Grow(c.start) / c.divisor',/Choose #\d+ Div$/);
    assert.equal(activeFault.Stage,'Application process');
    assert.equal(activeFault.Phase,'fault');
    assert.match(activeFault.Reason,/omits error details/);
    request('stepBack');
    check(11,'c.divisor',/Field\.1$/);
    request('next');
    assert.deepEqual(check(11,'Grow(c.start) / c.divisor',/Div$/),activeFault);
    adapter.dispose();

    const good=await open(selected);
    await assert.rejects(replay(doc,branch),/changed/);
    await assert.rejects(history.snapshot(api,doc,manifest+' '),/No completed run/);
    assert.equal(good.events.filter(e=>e.operation==='Add').length,150);
    assert(breaks(site(10,'enabled'),site(166,'v148 + 1')).every(b=>b.verified));
    request('continue');
    const guard=check(10,'enabled',/Choose #\d+ Flag$/);
    request('continue');
    check(166,'v148 + 1',/Grow\.Continuation\.\w+ #\d+ Add$/);
    request('reverseContinue');
    assert.deepEqual(check(10,'enabled',/Flag$/),guard);

    // A dirty buffer can precede the editor change notification.
    doc.isDirty=true;
    request('stepBack',{},false);
    assert.equal(sent.at(-1).event,'terminated');
    await assert.rejects(replay(doc,good),/changed/);
    adapter.dispose();
    console.log('PASS compiler, scalar and retained record replay, nested validator, guarded division, reverse and stale controls');
}

const dir=fs.mkdtempSync(path.join(os.tmpdir(),'give-record-replay-'));
const launchers=Object.fromEntries(['exec','execSync','execFile','execFileSync','spawn','spawnSync','fork']
    .map(key=>[key,child[key]]));
test(dir).catch(error=>{console.error(error);process.exitCode=1;}).finally(()=>{
    Object.assign(child,launchers);
    fs.rmSync(dir,{recursive:true,force:true});
});
