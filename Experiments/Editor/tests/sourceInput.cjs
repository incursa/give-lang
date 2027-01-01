// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const assert=require('node:assert/strict');
const path=require('node:path');
const fs=require('node:fs/promises');
const {barrier,runFolderTool}=require('./linkedFixture.cjs');
const runner=require('../client/giveRunner');
const profiles=require('../client/profile');
const history=require('../client/giveApplication');

module.exports=async function sourceInput({api,tools,folder,desk,counter,stock,parts,bind,edit,replace,run,
    lines,launch,cancel,prepare,sessions,start,begin,deskPackage,counterPackage}) {
    const selected=doc=>doc.uri.fsPath;
    function cli(doc,entry,input,extra=[],file='-') {
        const result=runFolderTool([path.join(tools,'GiveLocalRequests.dll'),'--package','run','--entry',entry,
            ...parts.flatMap(d=>['--source',selected(d)]),...extra,selected(doc),file],
            {input,timeout:10000});
        assert.equal(result.status,result.stderr ? 1 : 0,result.stderr);
        return result.stderr || JSON.parse(result.stdout);
    }
    const [librarySource,...additional]=parts.map(selected);
    let prompts=0,launches=0,value,onPrompt,change,gate;
    api.window.showInputBox=async(options,stop)=>{
        prompts++;
        assert(!stop.isCancellationRequested);
        assert.equal(options.title,'Give · Run With Input');
        assert(options.prompt.includes(selected(api.window.activeTextEditor.document)));
        for (const valid of ['-2147483648','0','2147483647']) assert.equal(options.validateInput(valid),undefined);
        for (const bad of ['','-0','+1','01','1e2','3.1','2147483648']) assert(options.validateInput(bad));
        await onPrompt?.(options);
        return value;
    };
    runner.launch=async(request,token)=>{
        ++launches;
        assert.deepEqual(request,{folder,cwd:tools,source:selected(api.window.activeTextEditor.document),
            librarySource,additional,folderRun:true,input:value});
        const reply=await launch(request,token);
        if (gate) { gate.enter(token); await gate.released; }
        if (change) {
            const body=JSON.parse(reply.result);
            change(body);
            reply.result=JSON.stringify(body);
        }
        return reply;
    };
    for (const supplied of [{input:'1'},1,'01','1\n2','2147483648']) assert.equal(await run(supplied),false);
    assert.equal(prompts,0);
    assert.equal(await run(),false);
    value='07';
    assert.equal(await run(),false);
    value='7';
    onPrompt=()=>replace(selected(parts.at(-1)));
    assert.equal(await run(),false);
    assert.match(lines.at(-1),/changed/);
    onPrompt=()=>bind();
    assert.equal(await run(),false);
    assert.match(lines.at(-1),/changed/);
    onPrompt=undefined;
    prepare(()=>cancel());
    assert.equal(await run(),false);
    prepare();
    assert.equal(launches,0);

    async function check(doc,entry,digest,input,result,failure=null,suggestion) {
        value=input;
        const before=launches, shown=prompts;
        onPrompt=options=>assert.equal(options.value,suggestion);
        const output=await run(suggestion);
        assert.equal(prompts,shown+1);
        assert.equal(launches,before+1);
        assert.deepEqual(output,{entry,packageSha256:digest,mode:'prepared',input:Number(input),result,failure});
        assert(lines.at(-1).endsWith(entry+'('+input+') · '+(failure ?? result)));
        const terminal=cli(doc,entry,input+'\n');
        if (failure) assert(terminal.includes('Give failure: '+failure));
        else assert.equal(terminal,String(result));
    }
    function noReplay(doc=desk) {
        return assert.rejects(history.inputSnapshot(doc),/No complete|changed/);
    }
    const length=parts[1];
    async function review(doc,expected,conversion,guard) {
        const before=launches;
        const trace=await history.inputSnapshot(doc);
        assert(!trace.events.some(e=>e.phase==='skipped'));
        assert(!trace.events.some(e=>e.document===3),'generic template expansions must stay unmapped');
        assert(!trace.events.some(e=>(e.document===1 && e.line===18) || (e.document===2 && e.line===6)),
            'runtime loads must not point at build initializers');
        const linked=history.session(trace);
        assert(await start(doc,trace,linked));
        const replay=sessions.at(-1);
        await begin(replay);
        const info=await replay.vars();
        assert.equal(info['Final result'] ?? info['Final failure'],String(expected));
        const bp=await replay.send('setBreakpoints',{source:{path:selected(length)},breakpoints:[{line:11}]});
        assert.equal(bp.breakpoints[0].verified,conversion);
        if (conversion) {
            // The projection and constant load can share the return line.
            let current;
            for (let hit=0;hit<3;hit++) {
                await replay.send('continue');
                current=await replay.vars();
                if (current.Operation.endsWith(' Mul')) break;
            }
            assert.match(current.Operation,/Length\.ToTenths #\d+ Mul/);
            assert.equal(current.Phase,expected==='Overflow'?'fault':'settled');
            assert.equal(current.Value,undefined);
            const frames=(await replay.send('stackTrace')).stackFrames;
            assert.deepEqual(frames.map(f=>[f.source.path,f.line]),
                [[selected(length),11],[selected(stock),23],[selected(stock),27],[selected(desk),6]]);
            await replay.send('stepBack');
            assert.notEqual((await replay.vars()).Event,current.Event);
            await replay.send('next');
            assert.equal((await replay.vars()).Event,current.Event);
            if (expected==='Overflow') {
                await replay.send('next');
                assert.equal((await replay.vars()).Phase,'propagated');
            }
        } else if (guard) {
            const origin=trace.events.find(e=>e.phase==='fault');
            assert(origin && origin.operation==='Require');
            if (origin!==trace.events[0]) await replay.send('continue');
            const info=await replay.vars();
            assert.equal(info.Phase,'fault');
            assert.equal(info['Final failure'],'Contract');
            const top=(await replay.send('stackTrace')).stackFrames[0];
            if (guard==='bin') {
                assert.equal(top.source,undefined);
                assert.equal(info.Source,'Unmapped runtime operation');
            } else {
                assert.deepEqual([top.source.path,top.line],[selected(stock),21]);
            }
        }
        assert.equal(launches,before,'a replay operation launched the runner');
        return replay;
    }
    await check(desk,'Desk.main',deskPackage,'1',0);
    const zero=await review(desk,0,true);
    await check(desk,'Desk.main',deskPackage,'7',3302,null,'12');
    assert.equal(zero.ended(),1);
    await review(desk,3302,true);
    await check(desk,'Desk.main',deskPackage,'0',null,'Contract');
    await review(desk,'Contract',false,'bin');
    await check(desk,'Desk.main',deskPackage,'1000',null,'Contract');
    await review(desk,'Contract',false,'limit');
    await check(desk,'Desk.main',deskPackage,'12',null,'Overflow');
    const overflow=await review(desk,'Overflow',true);
    await replace(selected(length));
    await overflow.send('stackTrace',{},false);
    assert.equal(overflow.ended(),1);
    await noReplay();
    await check(desk,'Desk.main',deskPackage,'-2147483648',null,'Contract');
    await assert.rejects(fs.stat(selected(desk)+'.tests.json'),{code:'ENOENT'});
    const input=selected(desk)+'.input';
    await fs.writeFile(input,'7\n');
    assert.equal(cli(desk,'Desk.main','',[],input),'3302');
    assert.match(cli(desk,'Desk.main','7\n8\n'),/signed 32-bit/);
    assert.match(cli(desk,'Desk.main','7',['--table',input]),/without modules/);
    assert.match(cli(desk,'Desk.main','bad',[],input+'.missing'),/input\.missing/);
    const old=stock.text;
    // A malformed or clipped observation must leave the terminal outcome
    // visible while retiring the last complete capture.
    for (change of [r=>{delete r.recording;},r=>{r.recording.sha256='0'.repeat(64);}]) {
        await check(desk,'Desk.main',deskPackage,'12',null,'Overflow');
        await noReplay();
    }
    change=undefined;
    value='5000';
    onPrompt=undefined;
    for (const scale of [1,200]) {
        await edit(stock,old.split('private FrozenDictionary')[0]+
            'private int Add(int s,int i) { return s+i; }\n'+
            'public int Cut(int n) { return Fold(n,0,Add)*'+scale+'; }\n');
        bind();
        const capped=await run();
        assert.equal(capped?.result ?? capped?.failure,scale===1 ? 12497500 : 'Overflow',lines.at(-1));
        assert.match(lines.at(-2),/Replay unavailable/);
        await noReplay();
    }
    await edit(stock,old.replace('Inches(13)','Inches(14)'));
    bind();
    value='7'; onPrompt=undefined;
    const updated=await run();
    assert.equal(updated.result,3556);
    assert.notEqual(updated.packageSha256,deskPackage);
    await edit(stock,old);
    bind(counter);
    await check(counter,'Counter.main',counterPackage,'12',2);
    await review(counter,2,false);
    await check(counter,'Counter.main',counterPackage,'2',-1);
    onPrompt=undefined;
    for (const action of [()=>cancel(),()=>replace(selected(parts.at(-1))+'.json'),()=>bind(counter)]) {
        gate=barrier();
        const pending=run();
        const token=await gate.entered;
        await action();
        gate.release();
        assert.equal(await pending,false);
        assert.match(lines.at(-1),/changed|canceled/);
        assert(token.isCancellationRequested);
        await noReplay(counter);
        gate=null;
    }
    for (change of [r=>{r.input=3;},r=>{r.result=null;},r=>{r.failure='Contract';},
        r=>{r.result=2147483648;},r=>{r.failure='MissingRow';r.result=null;},r=>r.documents.reverse(),
        r=>{r.mode='checked';},r=>{r.entry='Stock.Cut';},r=>{delete r.packageSha256;}]) {
        assert.equal(await run(),false);
        assert.match(lines.at(-1),/does not match/);
    }
    change=undefined;
    bind();
    await edit(desk,desk.text.replace('import Stock;','import Stock; read int R(int n);'));
    assert.match(cli(desk,'Desk.main','',[],input+'.missing'),/unused hooks/);
    assert.equal(await run(),false);
    assert.match(lines.at(-1),/unused hooks/);
    const asked=prompts;
    profiles.binding.pins.push({});
    assert.equal(await run(),false);
    assert.equal(prompts,asked);
    assert.equal(sessions.length,6);
    assert(sessions.every(s=>s.ended()===1));
    console.log('PASS one-input prompt, CLI/host, no suite, zero, failures, stale and canceled results');
};
