// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// Real saved pairs, packaged compiler and checkout launcher. Only the window,
// editor and file notifications are simulated. Delay actual replies and opens.
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const os = require('node:os');
const path = require('node:path');
const profiles = require('../client/profile');
const runner = require('../client/giveRunner');
const {hash} = require('../client/linkedLocations');
const {barrier,file,fixture,compile} = require('./linkedFixture.cjs');
const launch = runner.launch;
const root = path.resolve(__dirname,'../../..');
const lesson = path.join(root,'examples/fares');
const view = 'monadsharp.boundWork';

async function check(tmp) {
    const {api,edits,selections,creates,docs,sessions} = fixture();
    const context={extensionPath:path.resolve(__dirname,'../client'),subscriptions:[]};
    const workspace={uri:file(tmp)};
    api.workspace.getWorkspaceFolder=uri=>uri.fsPath.startsWith(tmp+path.sep) ? workspace : undefined;
    const commands=new Map(), errors=[], launches=[];
    api.commands={
        registerCommand(id,fn) { commands.set(id,fn); return {dispose(){}}; },
        executeCommand(id) { assert(['setContext',view+'.focus'].includes(id)); }
    };
    api.CancellationTokenSource=class {
        stop=new api.EventEmitter();
        token={isCancellationRequested:false,onCancellationRequested:this.stop.event};
        cancel(){ this.token.isCancellationRequested=true; this.stop.fire(); }
        dispose(){ this.stop.dispose(); }
    };
    api.TreeItemCollapsibleState={None:0,Collapsed:1,Expanded:2};
    api.TreeItem=class { constructor(label,state){Object.assign(this,{label,state});} };
    let tree,gate,mutate,progress;
    api.window.registerTreeDataProvider=(id,provider)=>{
        assert.equal(id,view); tree=provider; return {dispose(){}};
    };
    api.window.showErrorMessage=e=>errors.push(e);
    api.window.withProgress=(_,fn)=>{
        progress=new api.CancellationTokenSource();
        return fn({},progress.token);
    };
    require('../client/bindingWork').register(api,context,async (_,c,doc)=>({cwd:root,source:doc.uri.fsPath}));
    runner.launch=async (request,token)=>{
        assert.equal(request.replay,'binding');
        assert.equal(!!request.pin,!request.librarySource);
        launches.push(request.runBatch);
        const response=await launch(request,token);
        if (gate) {
            const hold=gate;
            gate=undefined;
            hold.enter(token);
            await hold.released;
        }
        if (mutate) {
            const json=JSON.parse(response.result);
            mutate(json);
            response.result=JSON.stringify(json);
        }
        return response;
    };
    const caller=await fs.readFile(path.join(lesson,'Trip.gv'),'utf8');
    const helper=await fs.readFile(path.join(lesson,'Tariff.gv'),'utf8');
    const batch=await fs.readFile(path.join(lesson,'trips.json'),'utf8');
    const input=file(path.join(tmp,'My inputs.json'));
    const zero=file(path.join(tmp,'Zero.json'));
    await fs.writeFile(input.fsPath,batch);
    await fs.writeFile(zero.fsPath,batch.replace('"3"','"0"'));
    const source=async (folder,text,project)=>{
        const dir=path.join(tmp,folder);
        await fs.mkdir(dir,{recursive:true});
        const uri=file(path.join(dir,'Meter.gv'));
        const doc={uri,getText:()=>text,version:1,languageId:'monadsharp'};
        await fs.writeFile(uri.fsPath,'\uFEFF'+text);
        if (project) {
            const manifest=JSON.stringify({schema:'give.project.v3',source:'Meter.gv'});
            await fs.writeFile(uri.fsPath+'.json',manifest);
            profiles.projects.set(doc,manifest);
        } else await fs.rm(uri.fsPath+'.json',{force:true});
        return doc;
    };
    let main,lib,pin;
    async function bind(pinned=false,text=caller,library=helper) {
        profiles.clearPackage();
        profiles.projects.clear();
        docs.length=0;
        main=await source('caller',text,true);
        lib=await source('library',library,pinned);
        const binding=profiles.binding={id:'same ID',views:new Map(),pins:[]};
        profiles.members.add(main);
        if (pinned) {
            const bytes=compile('pack','Transit',lib.uri.fsPath);
            pin={uri:file(path.join(tmp,'sealed.json')),sha256:hash(bytes)};
            await fs.writeFile(pin.uri.fsPath,bytes);
            binding.pins=[pin];
            const key='/'+pin.sha256+'/0.gv.txt';
            binding.views.set(key,JSON.parse(bytes).sources[0]);
            lib={uri:api.Uri.parse('give-module:'+key),getText:()=>binding.views.get(key)};
        } else profiles.members.add(lib);
        docs.push(main,lib);
        api.window.activeTextEditor={document:main};
    }
    const start=(run=true,data=input)=>{
        api.window.activeTextEditor={document:main};
        return commands.get(run?'monadsharp.runGiveWork':'monadsharp.inspectGiveWork')(data);
    };
    const click=leaf=>{
        const {command,arguments:args}=tree.getTreeItem(leaf).command;
        return commands.get(command)(...args);
    };
    const children=item=>tree.getChildren(item);
    const find=async (item,pattern)=>{
        const result=await children(item);
        const row=result.find(r=>pattern.test(r.label));
        assert(row,pattern+' missing from '+result.map(r=>r.label)+' · '+errors.at(-1));
        return row;
    };
    const replace=async file=>{
        await fs.copyFile(file,file+'.new');
        await fs.rename(file+'.new',file);
    };
    for (const pinned of [false,true]) {
        await bind(pinned);
        const before=launches.length;
        api.window.showOpenDialog=async()=>[input];
        assert(await commands.get('monadsharp.inspectGiveWork')(),errors.at(-1));
        const forecast=await find(null,/Predictions/);
        assert.match(forecast.label,/0 calls executed/);
        assert.equal(forecast.description,'3 validated');
        assert.equal((await children()).length,2);
        const p=await find(forecast,/Div/);
        assert.equal(p.description,'eligible after success');
        assert.equal((await find(p,/Guard conditions/)).description,'#6 Flag nonzero');
        const mul=await find(forecast,/Mul/);
        assert.equal((await find(mul,/Direct operands/)).description,'#10 Div, #9');
        assert.equal((await find(p,/Value/)).description,'cost, rides');
        assert.equal((await find(p,/control/)).description,'cost, rides, eligible');
        const stale=await find(p,/Expression/);
        assert(await click(stale));
        assert.deepEqual(selections.at(-1),[lib.uri.toString(),3,15,3,27]);
        assert(await start(),errors.at(-1));
        assert.deepEqual(await children(forecast),[]);
        assert.equal(await click(stale),false);
        const rows=await children();
        assert.deepEqual(rows.slice(3).map(r=>r.label),['Call 1 → 0','Call 2 → 20','Call 3 → 40']);
        assert.match(rows[0].description,/rides=3/);
        assert.match(rows[5].description,/quantity=4/);
        assert.equal((await find(rows[2],/Div/)).description,'1 executed · 1 reused · 1 skipped');
        assert.match((await find(rows[3],/Div · skipped/)).description,/excluded by guard 6/);
        await find(rows[4],/Div · first execution = 10/);
        const reuse=await find(rows[5],/Div · reused = 10/);
        await find(rows[5],/Mul · recomputed = 40/);
        const call=await find(reuse,/Call site 1/);
        const expression=await find(reuse,/Expression/);
        assert(await click(call));
        assert.deepEqual(selections.at(-1),[main.uri.toString(),7,8,7,50]);
        assert(await click(expression));
        assert.deepEqual(selections.at(-1),[lib.uri.toString(),3,15,3,27]);
        assert.deepEqual(launches.slice(before),[false,true]);
        assert(await start(true,zero));
        assert.equal(await click(expression),false);
        const failed=await children();
        assert.match(failed[0].description,/rides=0/);
        assert.equal(failed[3].label,'Call 1 → 0');
        assert.equal(failed[5].label,'Call 3 → DivisionByZero');
        assert.equal((await find(failed[5],/Div · recomputed/)).description,'prior failure');
        assert.equal((await find(failed[5],/Mul · skipped/)).description,'prerequisite failed');
        assert.equal((await find(failed[2],/Div/)).description,'2 executed · 0 reused · 1 skipped');
        await replace(pinned ? pin.uri.fsPath : zero.fsPath);
        assert.deepEqual(await children(failed[5]),[]);
        await find(null,/expired/);
    }
    console.log('PASS inspection, execution, counts, source and pin navigation, zero divisor, identical replacements');

    const data=file(path.join(tmp,'Rider batches.json'));
    const multiText=await fs.readFile(path.join(lesson,'batches.json'),'utf8');
    await fs.writeFile(data.fsPath,multiText);
    let picker=0;
    const startMany=(limit,run=true)=>{
        api.window.showQuickPick=async (choices,options)=>{
            assert.deepEqual(choices.map(c=>c.limit),[1,2]);
            assert.match(options.title,run ? /Run batches once/ : /zero calls/);
            picker++;
            return choices[limit-1];
        };
        api.window.showOpenDialog=async()=>[data];
        api.window.activeTextEditor={document:main};
        return commands.get(run?'monadsharp.runGiveWork':'monadsharp.inspectGiveWork')();
    };
    const nth=n=>find(null,new RegExp('^Batch '+n+' ·'));
    const decision=async (n,c,label)=>find(await find(await nth(n),new RegExp('^Call '+c+' →')),label);
    const summary=async (limit,run)=>{
        assert.equal((await find(null,/Independent nonempty/)).description,'4');
        assert.match((await find(null,/Worker limit/)).description,new RegExp('^'+limit+' ·'));
        const peak=(await find(null,/Peak active/)).description;
        assert.match(peak,run ? (limit===1 ? /^1 ·/ : /^[12] ·/) : /^0 ·/);
        assert.equal((await find(null,run ? /^Run$/ : /^Inspection only$/)).description,
            (run ? 10 : 0)+' calls executed · 10 validated');
    };
    for (const pinned of [false,true]) {
        await bind(pinned);
        picker=0;
        const before=launches.length;
        assert(await startMany(2,false),errors.at(-1));
        await summary(2,false);
        const forecast=await find(await nth(1),/Predictions · 0 calls executed/);
        assert.equal((await find(forecast,/Div/)).description,'eligible after success');
        assert.equal((await find(await find(await nth(3),/Predictions/),/Div/)).description,'per-call · rides');
        const site=await find(await find(forecast,/Div/),/Expression/);
        assert(await click(site));
        assert.deepEqual(selections.at(-1),[lib.uri.toString(),3,15,3,27]);
        for (const limit of [1,2]) {
            const id=await startMany(limit);
            assert(id,errors.at(-1));
            await summary(limit,true);
            assert.equal(await click(site),false);
            assert.deepEqual(await children(forecast),[]);
            const select=commands.get('monadsharp.boundWork.select');
            for (const addr of [[],[1],[1,4],[0,0],[5,1],[2,3],[1,-1]])
                assert.equal(await select(id,10,0,...addr),false);
            await find(await nth(2),/Call 1 → 30/);
            assert.match((await decision(1,1,/Div · skipped/)).description,/excluded by guard 6/);
            assert.equal((await decision(4,3,/Mul · skipped/)).description,'prerequisite failed');
            for (const [n,c,pattern,total] of [[1,3,/Div · reused = 10/,'1 executed · 1 reused · 1 skipped'],
                [3,2,/Div · recomputed = 10/,'2 executed · 0 reused · 0 skipped'],
                [4,3,/Div · recomputed · DivisionByZero/,'2 executed · 0 reused · 1 skipped']]) {
                const row=await decision(n,c,pattern);
                assert.equal((await find(row,/^Batch$/)).description,total);
                for (const [j,kind] of [/Call site 1/,/Expression/].entries()) {
                    const leaf=await find(row,kind);
                    assert.deepEqual(tree.getTreeItem(leaf).command.arguments,[id,10,j,n,c]);
                    assert(await click(leaf));
                    assert.deepEqual(selections.at(-1),j ? [lib.uri.toString(),3,15,3,27] :
                        [main.uri.toString(),7,8,7,50]);
                }
            }
        }
        assert.deepEqual(launches.slice(before),[false,true,true]);
        assert.equal(picker,3);
        const leaf=await find(await decision(1,3,/Div/),/Expression/);
        await replace(pinned ? pin.uri.fsPath : lib.uri.fsPath);
        assert.equal(await click(leaf),false);
        await find(null,/expired/);
    }
    console.log('PASS multi-batch inspection, worker limits, ordered rows, counts, guard, failure and source/pin selections');

    await bind();
    const plain=JSON.parse(multiText).batches[0];
    const repeated=JSON.stringify({batches:[plain,plain]},null,2).replaceAll('\n','\r\n')
        .replaceAll('"cost"',String.raw`"\u0063ost"`);
    await fs.writeFile(data.fsPath,repeated);
    let captured;
    mutate=report=>{ captured=structuredClone(report); };
    assert(await startMany(2),errors.at(-1));
    mutate=undefined;
    assert.equal(captured.batches[0].batchSha256,captured.batches[1].batchSha256);
    for (const n of [1,2]) {
        await decision(n,2,/Div · first execution/);
        await decision(n,3,/Div · reused/);
    }
    const {read}=require('../client/bindingReport');
    const parse=(edit,workers=2)=>{
        const wire=structuredClone(captured);
        edit(wire,wire.batches[1]);
        return read(wire,captured,[caller,helper],Buffer.from(repeated),true,workers);
    };
    for (const edit of [
        j=>j.workerLimit=1,j=>j.observedPeak=0,j=>j.observedPeak=3,j=>j.possibleConcurrency--,
        j=>j.executedCalls--,j=>j.batchCount++,j=>j.callCount++,j=>j.batches.reverse(),
        j=>j.inputsSha256='a'.repeat(64),j=>j.mode='inspect',j=>j.sources.reverse(),
        (_,b)=>b.index=1,(_,b)=>b.batchSha256='b'.repeat(64),(_,b)=>b.callCount--,
        (_,b)=>b.observations[1].result='21',(_,b)=>b.observations[1].index=3,
        (_,b)=>b.totals[1].reuses++,(_,b)=>b.predictions[1].origins.shift(),
        (_,b)=>b.predictions[1].inputs.reverse(),(_,b)=>b.predictions[1].eligible=false
    ]) assert.throws(()=>parse(edit));
    assert.throws(()=>parse(()=>{},1));
    const replaced=await nth(1);
    await replace(data.fsPath);
    assert.deepEqual(await children(replaced),[]);
    await find(null,/expired/);
    await fs.writeFile(data.fsPath,JSON.stringify({batches:Array.from({length:16},
        ()=>({...plain,calls:[...plain.calls,plain.calls[1]]}))}));
    assert(await startMany(2),errors.at(-1));
    assert.equal((await find(null,/^Run$/)).description,'64 calls executed · 64 validated');
    await decision(16,4,/Div · reused = 10/);
    await fs.writeFile(data.fsPath,JSON.stringify({batches:[{fixed:{}},{fixed:{},calls:[]}]}));
    assert(await startMany(1,false),errors.at(-1));
    assert.match((await find(null,/Peak active/)).description,/^0 ·/);
    assert.equal((await find(null,/Independent nonempty/)).description,'0');
    await fs.writeFile(data.fsPath,multiText);
    const beforeCancel=launches.length;
    assert.equal(await startMany(0),undefined);
    assert.equal(launches.length,beforeCancel);
    await find(null,/expired/);
    api.window.showQuickPick=async choices=>{ await replace(data.fsPath); return choices[1]; };
    assert.equal(await start(true,data),undefined);
    assert.equal(launches.length,beforeCancel);
    await fs.writeFile(data.fsPath,multiText);
    const paused=gate=barrier(), old=startMany(1);
    await paused.entered;
    assert(await startMany(2),errors.at(-1));
    paused.release();
    assert.equal(await old,undefined);
    await summary(2,true);
    mutate=j=>j.workerLimit=1;
    assert.equal(await startMany(2),undefined);
    mutate=undefined;
    await find(null,/expired/);
    console.log('PASS escaped duplicate objects, report mismatches, replacement during worker choice, cancellation and late worker reply');

    const inputs=async data=>fs.writeFile(input.fsPath,JSON.stringify(data));

    // Same basename, same coordinates and UTF-16 span. Two calls to one
    // operation retain separate slots, dependencies, origins and outcomes.
    const head=lines=>lines.join('\r\n').padEnd(150)+'\r\n    return ';
    const local=head(['namespace Client;','import Transit; // 📐','public record Size { long x; long y; }',
        'public long main(Size s) {'])+'Scale(s.x) + Recover(Scale(s.y), 0L);\r\n}\r\n';
    const remote=head(['namespace Transit;','// 📐','','public long Scale(long value) {'])+'value * 2L;\r\n}\r\n';
    assert.equal(local.indexOf('Scale(s.x)'),remote.indexOf('value * 2L'));
    for (const pinned of [true,false]) {
        await bind(pinned,local,remote);
        const jobs={fixed:{x:'9007199254740993'},calls:[{y:'9223372036854775807'},{y:'1'}]};
        await inputs(jobs);
        assert(await start(),errors.at(-1));
        const list=await children();
        assert.equal(list[3].label,'Call 1 → 18014398509481986');
        assert.equal(list[4].label,'Call 2 → 18014398509481988');
        const both=(await children(list[4])).filter(e=>e.label.includes('Mul'));
        assert.equal(both.length,2);
        assert.match(both[0].label,/reused/);
        assert.match(both[1].label,/recomputed/);
        const recovered=await find(list[3],/Mul · first execution · Overflow/);
        assert.equal((await find(recovered,/Handled by/)).description,'Recover');
        const left=await find(both[0],/Call site 1 · Scale\(s.x\)/);
        const right=await find(both[1],/Call site 1 · Scale\(s.y\)/);
        const target=await find(both[0],/Expression · value \* 2L/);
        assert(await click(left));
        assert.deepEqual(selections.at(-1),[main.uri.toString(),4,11,4,21]);
        assert(await click(target));
        assert.deepEqual(selections.at(-1),[lib.uri.toString(),4,11,4,21]);
        assert(await click(right));
        assert.deepEqual(selections.at(-1),[main.uri.toString(),4,32,4,42]);
        jobs.calls[1].y='2';
        await inputs(jobs);
        assert.equal(await click(left),false);
        assert(await start(),errors.at(-1));
        await find(null,/Call 2 → 18014398509481990/);
        assert.equal(await click(right),false);
        const free={fixed:{y:'1'},calls:[{x:'3'},{x:'4'}]};
        await fs.writeFile(data.fsPath,JSON.stringify({batches:[jobs,free]}));
        assert(await startMany(2),errors.at(-1));
        await find(await decision(1,1,/Mul · first execution · Overflow/),/Handled by/);
        const ops=(await children(await find(await nth(2),/Call 2 → 10/))).filter(e=>e.label.includes('Mul'));
        assert.equal(ops.length,2);
        assert.match(ops[0].label,/recomputed/);
        assert.match(ops[1].label,/reused/);
        assert(await click(await find(ops[1],/Call site 1/)));
        assert.deepEqual(selections.at(-1),[main.uri.toString(),4,32,4,42]);
        assert(await click(await find(ops[1],/Expression/)));
        assert.deepEqual(selections.at(-1),[lib.uri.toString(),4,11,4,21]);
        await commands.get('monadsharp.boundWork.clear')();
        await find(null,/expired/);
    }
    console.log('PASS repeated sites, coincident ranges, exact long answers, recovery and changed requests');
    await bind();
    await inputs({fixed:{cost:'30',rides:'3'}});
    assert(await start(false),errors.at(-1));
    assert.equal(await start(),undefined);
    assert.match(errors.at(-1),/at least one call/);
    const bad=JSON.parse(batch);
    bad.calls[2].quantity=4;
    await inputs(bad);
    assert.equal(await start(),undefined);
    assert.match(errors.at(-1),/call 3.quantity/);
    await fs.writeFile(input.fsPath,batch);
    const reject=async ()=>{
        const count=launches.length;
        assert.equal(await start(),undefined);
        assert.equal(launches.length,count);
    };
    lib.isDirty=true;
    await reject();
    lib.isDirty=false;
    docs.push({uri:input,isDirty:true});
    await reject();
    docs.pop();
    api.workspace.isTrusted=false;
    await reject();
    api.workspace.isTrusted=true;
    assert.equal(await start(true,file(path.join(tmp,'..','outside.json'))),undefined);
    for (mutate of [
        j=>j.mode='inspect',j=>j.inputsSha256='0'.repeat(64),j=>j.sources.reverse(),
        j=>j.predictions[1].origins[1].line++,j=>j.predictions[1].eligible=false,
        j=>j.predictions[1].inputs=[10],j=>j.observations[0].work[1].guard=-6,
        j=>j.observations[1].index++,j=>j.observations[1].work[1].action='reused',
        j=>j.observations[2].work[1].value='11',j=>j.totals[1].executions++,
        j=>j.observations.splice(1,1)
    ]) {
        assert.equal(await start(),undefined);
        await find(null,/expired/);
    }
    mutate=undefined;
    console.log('PASS malformed inputs, dirty buffers, trust, report identity and inconsistent histories');

    const hold=()=>gate=barrier();
    for (const invalidate of [
        ()=>edits.fire({document:main,contentChanges:[{}]}),
        ()=>creates.fire(file(lib.uri.fsPath+'.json')),
        ()=>replace(input.fsPath),
        ()=>profiles.clearPackage(),
        ()=>progress.cancel()
    ]) {
        await bind();
        const g=hold(), late=start();
        await g.entered;
        await invalidate();
        g.release();
        assert.equal(await late,undefined);
        await find(null,/expired/);
    }
    await bind();
    const g=hold(), late=start();
    await g.entered;
    assert(await start(true,zero));
    g.release();
    assert.equal(await late,undefined);
    await find(null,/Call 3 → DivisionByZero/);

    const forecast=await find(null,/Predictions/);
    const expression=await find(await find(forecast,/Div/),/Expression/);
    const open=api.workspace.openTextDocument;
    const slow=barrier();
    api.workspace.openTextDocument=async uri=>{
        slow.enter();
        await slow.released;
        return open(uri);
    };
    const pending=click(expression), count=selections.length;
    await slow.entered;
    await bind();
    slow.release();
    assert.equal(await pending,false);
    assert.equal(selections.length,count);
    assert.equal(sessions.length,0);
    console.log('PASS late command, stale open, rebind, optional project, edit and cancellation');
}

(async()=>{
    // An unresolved test barrier alone cannot keep the Node event loop alive.
    process.exitCode=1;
    const tmp=await fs.mkdtemp(path.join(os.tmpdir(),'bound work '));
    try { await check(await fs.realpath(tmp)); process.exitCode=0; }
    finally {
        profiles.clearPackage();
        runner.launch=launch;
        await fs.rm(tmp,{recursive:true,force:true});
    }
})().catch(e=>{console.error(e);process.exitCode=1;});
