// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// Use the real command, checkout launcher, installed tools and inline
// adapter. The simulated editor can delay a reply or a file selection.
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const os = require('node:os');
const path = require('node:path');
const {compile,barrier,file,fixture} = require('./linkedFixture.cjs');
const {squares,bins,split} = require('./linkedBuildSamples.cjs');
const profiles = require('../client/profile');
const {hash} = require('../client/linkedLocations');
const runner = require('../client/giveRunner');
const launch = runner.launch;
const launches = [];
let hold;
runner.launch = async (options,token) => {
    if (options.replay==='linked-build') assert.equal(options.input,undefined);
    else {
        assert.equal(options.replay,'linked');
        assert.equal(typeof options.input,'string');
    }
    assert.equal(options.consolePlan,undefined);
    assert.equal(options.connect,undefined);
    assert.notEqual(!!options.pin,!!options.librarySource);
    const reply = await launch(options,token);
    launches.push(JSON.parse(reply.result));
    if (hold) {
        const wait = hold;
        hold = undefined;
        wait.enter();
        await wait.released;
    }
    return reply;
};
const {runCommand} = require('../client/give');
const {record:recordInput} = require('../client/linkedReplay');
runner.launch = launch;

async function test(dir) {
    const root = path.resolve(__dirname,'../../..');
    const context = {extensionPath:path.resolve(__dirname,'../client')};
    const {api,docs,sessions,edits,closed,disk,saves,creates,selections,start,begin} = fixture();
    const errors = [], output = [];
    const messages = {appendLine:text=>output.push(text),show(){}};
    const token = {onCancellationRequested:()=>({dispose(){}})};
    api.ExtensionMode = {Test:1};
    api.window.withProgress = (options,f)=>f({},token);
    api.window.showErrorMessage = async message=>{errors.push(message);};
    const paths = async (a,c,d)=>({cwd:root,source:d.uri.fsPath});
    let n=0;
    async function project({caller,helper},pinned=false,sidecar=true) {
        profiles.clearPackage();
        docs.length = 0;
        const folder = path.join(dir,String(++n));
        const write = async (name,text,project) => {
            const where = path.join(folder,name);
            await fs.mkdir(where,{recursive:true});
            const filename = path.join(where,'Exercise.gv');
            const d = {fileName:filename,uri:file(filename),languageId:'monadsharp',version:1,getText:()=>text};
            await fs.writeFile(filename,'\uFEFF'+text);
            if (project) {
                const manifest = JSON.stringify({schema:'give.project.v3',source:'Exercise.gv'});
                await fs.writeFile(filename+'.json','\uFEFF'+manifest);
                profiles.projects.set(d,manifest);
            }
            return d;
        };
        const d=await write('caller',caller,true);
        const lib=await write('library',helper,sidecar);
        const binding = {id:'id'+n,pins:[],views:new Map(),
            consoleCaller:caller.includes('import Give.Console;') ? d : undefined};
        profiles.binding=binding;
        docs.push(d);
        profiles.members.add(d);
        let other=lib, location=lib.uri.fsPath;
        if (pinned) {
            const artifact=compile('pack',helper.split('namespace ')[1].split(';')[0],lib.uri.fsPath);
            const pin={uri:file(path.join(folder,'module.json')),sha256:hash(artifact)};
            await fs.writeFile(pin.uri.fsPath,artifact);
            binding.pins.push(pin);
            const key='/'+pin.sha256+'/0.gv.txt';
            binding.views.set(key,JSON.parse(artifact).sources[0]);
            location='give-module:'+key;
            other={uri:api.Uri.parse(location),getText:()=>binding.views.get(key)};
        } else {
            profiles.members.add(lib);
        }
        docs.push(other);
        api.window.activeTextEditor={document:d};
        const record = ()=>runCommand(api,context,{},paths,d,undefined,'build',messages,start);
        const open=async()=>{
            const before=sessions.length;
            assert.equal(await record(),true,errors.at(-1) ?? output.at(-1));
            assert.equal(sessions.length,before+1);
            const s=sessions.at(-1);
            assert.equal(s.session.configuration.name,'Give compiler replay');
            await begin(s);
            assert(s.messages.some(m=>m.event==='output' && m.body.output.includes('main was not run')));
            return s;
        };
        return {record,open,d,lib,location,pin:binding.pins[0]};
    }
    const point=async(s,where,line,column)=> (await s.send('setBreakpoints',{
        source:{path:where},breakpoints:[{line,column}]})).breakpoints[0].verified;
    for (const consoleApp of [false,true]) for (const pin of [false,true]) {
        for (const arg of ['5','50000','skip']) {
            const sample = squares(consoleApp,arg);
            const {open,d,location} = await project(sample,pin);
            const s=await open();
            const count=launches.length;
            // Deliver the previous save after recording. The selected
            // bytes and file version are already current.
            creates.fire(d.uri);
            creates.fire(file(d.fileName+'.json'));
            saves.fire(d.uri);
            assert(await point(s,location,5,30));
            const bad=arg==='50000';
            if (arg==='skip') {
                const skipped=sample.caller.split('\n').findIndex(line=>line.includes('Square(50000)'));
                const column=sample.caller.split('\n')[skipped].indexOf('Square')+1;
                assert.equal(await point(s,d.fileName,skipped+1),!consoleApp);
                assert.equal(await point(s,d.fileName,skipped+1,column),false);
            } else assert(await point(s,d.fileName,5,30));
            await s.send('continue');
            const step=await s.vars(), frame=await s.stack();
            assert.equal(frame.source.path,location);
            assert.equal(frame.line,5);
            assert.equal(frame.column,30);
            assert.equal(frame.endColumn,bad ? 43 : 39);
            assert.equal(step.Stage,'Compiler evaluation');
            assert.match(step.Source,/^Library · .*:5:30$/);
            assert.equal(step['Initializer site'],'Caller · Exercise.gv:5:30');
            assert.equal(step.Calculation,bad ? '50000 × 50000 → Overflow' : '5 × 5 → 25');
            assert.equal(step['Build outcome'],bad ? 'Failed' : 'Succeeded');
            assert.equal(step['Build diagnostic'],bad ? 'GV2015 at caller 5:30' : undefined);
            assert(step[pin ? 'Module SHA-256' : 'Library SHA-256']);
            for (const key of ['Input','Entry','Plan SHA-256','Activation','Result']) assert(!(key in step));
            await start.showSite();
            assert.deepEqual(selections.at(-1),[docs[1].uri.toString(),4,29,4,bad ? 42 : 38]);
            await start.showSite();
            assert.equal(selections.at(-1)[0],d.uri.toString());
            if (arg!=='skip') {
                await s.send('continue');
                assert.equal((await s.stack()).source.path,d.fileName);
                assert.equal((await s.vars()).Value,bad ? 'GV2015' : '25');
                await s.send('reverseContinue');
                assert.equal((await s.stack()).source.path,location);
                assert.equal((await s.vars()).Value,step.Value);
            }
            assert.equal(launches.length,count);
            await s.send('disconnect');
        }
    }
    console.log('PASS compiler replay of scalar and Console callers, two files and pins, shared positions, faults and guards');

    // The same 4,096 visible events can lead to different build outcomes.
    for (const pin of [false,true]) {
        let prefix;
        for (const bad of [false,true]) {
            const {open,d} = await project(bins(bad),pin);
            const s=await open();
            const tape=launches.at(-1);
            assert.equal(tape.events.length,4096);
            assert(tape.truncated);
            assert(!tape.events.some(e=>e.phase==='fault'));
            if (bad) assert.deepEqual(tape.events,prefix);
            prefix=tape.events;
            const vars=await s.vars();
            assert.equal(vars.Event,'1/4096 (truncated)');
            assert.equal(vars['Build outcome'],bad ? 'Failed' : 'Succeeded');
            assert.equal(vars['Build diagnostic'],bad ? 'GV2015 at caller 3:30' : undefined);
            assert.match(output.at(-1),bad ? /GV2015 at caller 3:30/ : /Build succeeded/);
            assert.equal(await point(s,d.fileName,3,30),false);
            await s.send('continue');
            assert.equal((await s.vars()).Event,'4096/4096 (truncated)');
            assert.equal((await s.vars()).Phase,'value');
            await s.send('disconnect');
        }
        const {open,d}=await project(split(),pin);
        const s=await open();
        assert(await point(s,d.fileName,4,26));
        await s.send('continue');
        assert.match((await s.vars()).Operation,/call.MathTools.CountCrates$/);
        await s.send('stepBack');
        const frame=await s.stack(), anchor=await s.vars();
        assert(!frame.source && frame.line===0 && frame.column===0);
        assert.equal(anchor.Origin,'initializer anchor');
        assert.equal(anchor.Value,'133');
        assert.equal(anchor['Initializer site'],'Caller · Exercise.gv:4:26');
        assert.equal(anchor.Source,'Unmapped compiler operation');
        await assert.rejects(start.showSite(),/no recorded source/);
        await s.send('disconnect');
    }
    // Each iteration records five events and each padding constant two.
    // Exactly 4096 is complete if the last marker fit. One more event
    // hides only that marker. The independent verdict must still agree.
    for (const [bad,n,padding,omitted] of [
        [true,818,0,false], [true,817,3,true], [false,817,2,false], [false,818,0,true]
    ]) {
        const {open}=await project(bins(bad,n,padding),omitted);
        const s=await open();
        const tape=launches.at(-1);
        assert.equal(tape.events.length,4096);
        assert.equal(tape.truncated,omitted);
        const last=tape.events.at(-1);
        if (!omitted) assert.equal(last.operation,bad ? 'Diagnostic' : 'Freeze');
        else assert.equal(last.operation,bad ? 'Add' : 'call.MathTools.CountBins');
        await s.send('continue');
        if (bad && !omitted) await s.send('next');
        const info=await s.vars();
        assert.equal(info.Event,'4096/4096'+(omitted ? ' (truncated)' : ''));
        assert.equal(info.Value,bad ? (omitted ? 'Overflow' : 'GV2015') : String(n));
        assert.equal(info['Build outcome'],bad ? 'Failed' : 'Succeeded');
        await s.send('disconnect');
    }
    // No evaluations means no replay session. Keep the diagnostic even
    // when the error occurred before any initializer was selected.
    for (const pin of [false,true]) {
        for (const bad of [false,true]) {
            const sample=squares(false);
            sample.caller=sample.caller.replace('private const int Baseline = Square(5);','')
                .replace('Baseline + Square(input)',bad ? 'MissingName(input)' : 'Square(input)');
            const {record}=await project(sample,pin);
            const before=sessions.length;
            assert.equal(await record(),false);
            assert.equal(sessions.length,before);
            assert.equal(launches.at(-1).success,!bad);
            assert.match(output.at(-2),bad ? /[A-Z]{2,4}\d+ at caller/ : /Build succeeded/);
            assert.equal(output.at(-1),'No constant evaluations to replay.');
        }
    }
    assert.deepEqual(errors,[]);
    console.log('PASS compiler prefix verdict, split operation, empty evaluation and early diagnostics');

    const replace=async filename=>{
        await fs.copyFile(filename,filename+'.new');
        await fs.rename(filename+'.new',filename);
    };
    const stripBom=async filename=>{
        const bytes=await fs.readFile(filename);
        assert.equal(bytes.subarray(0,3).toString('hex'),'efbbbf');
        await fs.writeFile(filename,bytes.subarray(3));
    };
    for (const [pin,sidecar,change] of [
        // The previously absent file appeared and disappeared before a reread.
        [false,false,({lib})=>creates.fire(file(lib.fileName+'.json'))],
        [false,false,({lib})=>fs.writeFile(lib.fileName+'.json','{}')],
        [false,true,({lib})=>fs.unlink(lib.fileName+'.json')],
        [false,true,({lib})=>replace(lib.fileName+'.json')],
        [false,true,({d})=>replace(d.fileName)],
        [true,true,({pin})=>replace(pin.uri.fsPath)],
        [true,true,({d})=>stripBom(d.fileName+'.json')],
        [true,true,({d})=>stripBom(d.fileName)],
        [false,false,({lib})=>stripBom(lib.fileName)],
        [false,true,({d})=>{ d.version++; }],
        [false,true,({lib})=>{ lib.version++; }],
        [false,true,({lib})=>{ lib.isDirty=true; }],
        [false,true,({lib})=>{ profiles.members.delete(lib); profiles.members.add({...lib}); }],
        [false,true,({lib})=>{ closed.fire(lib); }],
        [true,true,()=>profiles.binding.views.clear()],
        [true,true,()=>{ profiles.binding.id='next'; }]
    ]) {
        const p=await project(squares(true),pin,sidecar);
        const s=await p.open();
        const count=launches.length;
        await change(p);
        await s.send('stackTrace',{},false);
        await s.send('setBreakpoints',{breakpoints:[]});
        assert.equal(s.ended(),1);
        assert.equal(launches.length,count);
    }

    // A late result after rebind must not start a standalone capture.
    for (const pin of [false,true]) {
        const p=await project(squares(false),pin);
        const wait=hold=barrier();
        const count=sessions.length, runs=launches.length;
        const delayed=p.record();
        await wait.entered;
        if (pin) {
            const old=profiles.binding;
            profiles.clearPackage();
            profiles.binding={...old};
            profiles.members.add(p.d);
        } else edits.fire({document:p.lib,contentChanges:[{}]});
        wait.release();
        await delayed;
        assert.match(errors.pop(),/expired/);
        assert.equal(sessions.length,count);
        assert.equal(launches.length,runs+1);
    }
    const p=await project(squares(true));
    const active=await p.open();
    await active.send('next');
    const original=api.workspace.openTextDocument;
    const wait=barrier(), before=selections.length;
    api.workspace.openTextDocument=async uri=>{ wait.enter();await wait.released;return original(uri); };
    const pending=start.showSite();
    await wait.entered;
    edits.fire({document:p.lib,contentChanges:[{}]});
    wait.release();
    await assert.rejects(pending,/expired/);
    assert.equal(active.ended(),1);
    assert.equal(selections.length,before);
    api.workspace.openTextDocument=original;
    // Bind once. The same two Exercise.gv files produce a compiler
    // multiplication and a distinct runtime multiplication at the same site.
    const runtime=async (pair,input='4',resolve=paths) =>
        recordInput(api,context,resolve,pair.d,input,start);
    for (const sidecar of [false,true]) {
        const pair=await project(squares(false),false,sidecar);
        const build=await pair.open();
        assert(await point(build,pair.location,5,30));
        await build.send('continue');
        assert.equal((await build.vars()).Value,'25');
        await build.send('disconnect');
        assert(await runtime(pair));
        const run=sessions.at(-1), wires=launches.length;
        await begin(run);
        const first=await run.vars();
        assert.deepEqual([first.Value,first.Entry,first.Input],['25','Learn.main','4']);
        assert.equal(first['Caller SHA-256'],hash(await fs.readFile(pair.d.fileName)));
        assert.equal(first['Library SHA-256'],hash(await fs.readFile(pair.lib.fileName)));
        assert(!('Module SHA-256' in first));
        assert.equal((await run.stack()).source.path,pair.d.fileName);
        assert(await point(run,pair.d.fileName,5,30));
        assert(await point(run,pair.location,5,30));
        await run.send('continue');
        assert.equal((await run.stack()).source.path,pair.location);
        assert.equal((await run.vars()).Value,'16');
        // The simulated workbench still has the caller focused. Select
        // the actual operation, then toggle back to its lexical caller.
        await start.showSite();
        assert.deepEqual(selections.at(-1),[pair.lib.uri.toString(),4,29,4,38]);
        await start.showSite();
        assert.deepEqual(selections.at(-1),[pair.d.uri.toString(),7,22,7,35]);
        await run.send('next');
        assert.equal((await run.vars()).Result,'41');
        await run.send('reverseContinue');
        assert.equal((await run.vars()).Value,'16');
        assert.equal(launches.length,wires);
        if (sidecar) edits.fire({document:pair.lib,contentChanges:[{}]});
        else {
            const manifest=pair.lib.fileName+'.json';
            await fs.writeFile(manifest,'{}');
            creates.fire(file(manifest));
        }
        assert.equal(run.ended(),1);
    }

    const stalePair=await project(squares(false));
    const beforeStale=launches.length;
    await assert.rejects(runtime(stalePair,'4',async (a,c,d)=>({
        cwd:d===stalePair.d ? root : dir, source:d.uri.fsPath
    })),/same Give checkout/);
    assert.equal(launches.length,beforeStale);
    const gate=hold=barrier(), waiting=runtime(stalePair);
    await gate.entered;
    const beforeLate=sessions.length;
    await fs.writeFile(stalePair.lib.fileName,stalePair.lib.getText()); // only the BOM changed
    gate.release();
    await assert.rejects(waiting,/expired/);
    assert.equal(sessions.length,beforeLate);
    const consolePair=await project(squares(true));
    const beforeConsole=launches.length;
    await assert.rejects(runtime(consolePair),/int main/);
    assert.equal(launches.length,beforeConsole);
    console.log('PASS same source compiler and runtime, typed input, separate visits, identity, stale and Console refusal');

    const canceled=await project(squares(false),true);
    const count=sessions.length;
    token.isCancellationRequested=true;
    await canceled.record();
    assert.equal(sessions.length,count);
    assert.match(output.at(-1),/canceled/);
    assert.deepEqual(errors,[]);
    console.log('PASS recording expiry, optional library project, file replacement, BOM, late replies and cancellation');
    for (const s of sessions) s.adapter.dispose();
    profiles.clearPackage();
    profiles.projects.clear();
    for (const emitter of [edits,closed,disk,saves,creates]) assert.equal(emitter.callbacks.size,0);
}

(async()=>{
    const dir=await fs.mkdtemp(path.join(os.tmpdir(),'linked compiler 📐 '));
    try { await test(await fs.realpath(dir)); }
    finally { await fs.rm(dir,{recursive:true,force:true}); }
})().catch(error=>{console.error(error);process.exitCode=1;});
