// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// Run in the disposable workspace created by packaged.py. Both documents
// have identical names. Their expression ranges also coincide on overflow.
const assert = require('node:assert/strict');
const {execFileSync} = require('node:child_process');
const {createHash} = require('node:crypto');
const fs = require('node:fs/promises');
const path = require('node:path');
const {squares,bins,split} = require('./linkedBuildSamples.cjs');

module.exports = async function linkedBuildHost(api,until,root,extension) {
    const box=process.env.GIVE_BOX;
    const dir=await fs.mkdtemp(path.join(root,'tmp/Compiler recording '));
    const command=(name,...args)=>api.commands.executeCommand('monadsharp.'+name,...args);
    const calls=()=>fs.readFile(path.join(box,'calls'),'utf8');
    const before=await calls();
    const replay=require('./linkedSession.cjs')(api,until);
    const {selected,finish,show,view,capture,toggle}=replay;
    const opened=[];
    let recordings=0, terminals=0;
    const watch=api.window.onDidOpenTerminal(t=>{ if (t.name.startsWith('Give')) terminals++; });
    async function open(folder,text,manifest=true) {
        const file=path.join(dir,folder,'Exercise.gv');
        await fs.mkdir(path.dirname(file),{recursive:true});
        await fs.writeFile(file,'\uFEFF'+text);
        if (manifest) await fs.writeFile(file+'.json',JSON.stringify({schema:'give.project.v3',source:'Exercise.gv'}));
        const doc=await api.workspace.openTextDocument(api.Uri.file(file));
        opened.push(doc);
        await show(doc);
        assert.equal(doc.getText(),text);
        return doc;
    }
    async function pack(doc,filename) {
        const bytes=execFileSync(process.env.REAL_DOTNET,[path.join(extension,'server/tools/Monad.Library.dll'),
            'pack','MathTools',doc.fileName]);
        const uri=api.Uri.file(path.join(box,filename));
        await fs.writeFile(uri.fsPath,bytes);
        return {uri,sha256:createHash('sha256').update(bytes).digest('hex')};
    }
    async function edit(doc,original,replacement) {
        const editor=await show(doc), offset=doc.getText().indexOf(original);
        assert(offset>=0);
        assert(await editor.edit(change=>change.replace(
            new api.Range(doc.positionAt(offset),doc.positionAt(offset+original.length)),replacement)));
        assert(await doc.save());
    }
    async function bind(caller,library,pin,valid=true) {
        await show(caller);
        const result=await command('bindGiveLibrary',{sources:pin ? [caller.uri] : [library.uri,caller.uri],
            modules:pin ? [pin] : [],recordEntries:[]});
        assert.equal(result?.valid,valid,'expected the selected library binding in '+caller.fileName);
        return pin ? view(pin,library.getText()) : library;
    }
    async function start(doc) {
        const s=await capture(doc);
        recordings++;
        assert(s.output.some(line=>line.includes('main was not run')));
        assert.equal((await s.info()).Stage,'Compiler evaluation');
        assert.equal(terminals,0);
        assert.equal(await calls(),before+'plan\n'.repeat(recordings));
        // Wait until the user can see the first frame. A custom request
        // can otherwise overtake Code's asynchronous selection of that stop.
        const first=await s.frame();
        assert.equal(first.source.path,doc.fileName);
        await until('initial caller selection',()=>{
            const editor=api.window.activeTextEditor;
            return editor?.document===doc && editor.selection.start.isEqual(new api.Position(first.line-1,first.column-1))
                && editor.selection.end.isEqual(new api.Position(first.endLine-1,first.endColumn-1));
        });
        return s;
    }
    const source=doc=>doc.uri.scheme==='file' ? doc.fileName : doc.uri.toString();
    async function location(s,doc,word,callerDoc) {
        const frame=await s.frame();
        assert.equal(frame.source.path,source(doc));
        assert.deepEqual([frame.line,frame.column,frame.endLine,frame.endColumn],[5,30,5,30+word.length]);
        if (s.stops.at(-1).reason==='exception') {
            // The exception widget can collapse the selection to its start.
            // Check where Code actually opened, then request the full span.
            await until('fault in '+doc.uri.toString(),()=>{
                const editor=api.window.activeTextEditor;
                return editor?.document===doc && doc.offsetAt(editor.selection.start)===90;
            });
            const event=(await s.info()).Event;
            if (callerDoc) {
                await command('showGiveReplaySite');
                await until('faulting initializer',()=>selected(callerDoc,'Square(50000)'));
            }
            await command('showGiveReplaySite');
            assert.equal((await s.info()).Event,event);
        }
        await until('exact compiler stop at '+doc.uri.toString(),()=>selected(doc,word));
        assert.equal(doc.offsetAt(api.window.activeTextEditor.selection.start),90);
    }

    try {
        const {helper}=squares(false,'50000');
        const library=await open('math',helper);
        const module=await pack(library,'square.json');
        const expression='n     *     n';
        for (const host of [false,true]) for (const pinned of [false,true]) {
            const folder=(host ? 'console' : 'scalar')+(pinned ? '-pin' : '-source');
            const caller=await open(folder,squares(host).caller);
            const pin=pinned ? module : undefined;
            const target=await bind(caller,library,pin);
            await toggle(target,5,true);
            await toggle(caller,5,true);
            const s=await start(caller);
            for (const doc of [caller,target]) {
                const sent=s.requests.find(r=>r.arguments.source.path===source(doc));
                assert(sent && s.replies.some(r=>r.request_seq===sent.seq && r.body.breakpoints[0].verified));
            }
            assert.equal((await s.step('continue')).reason,'breakpoint');
            assert.equal((await s.info()).Calculation,'5 × 5 → 25');
            await location(s,target,expression);
            await command('showGiveReplaySite');
            await until('caller initializer',()=>selected(caller,'Square(5)'));
            await command('showGiveReplaySite');
            await until('return to the helper',()=>selected(target,expression));
            assert.equal((await s.step('continue')).reason,'breakpoint');
            await location(s,caller,'Square(5)');
            await s.step('reverseContinue');
            await location(s,target,expression);
            await toggle(target,5,false);
            await toggle(caller,5,false);
            await edit(caller,'Square(5)','Square(50000)');
            await until('caller edit retires the recording',()=>s.ended);
            await bind(caller,library,pin,false);
            const fault=await start(caller);
            assert.equal((await fault.step('continue')).reason,'exception');
            assert.equal((await fault.info()).Calculation,'50000 × 50000 → Overflow');
            await location(fault,target,expression,caller);
            await fault.step('next');
            await location(fault,caller,'Square(50000)');
            const issue=await fault.info();
            assert.equal(issue['Build diagnostic'],'GV2015 at caller 5:30');
            assert.equal(issue.Value,'GV2015');
            await fault.step('stepBack');
            await location(fault,target,expression,caller);
            await edit(caller,'Square(50000)','Square(5)');
            await until('repair retires the recording',()=>fault.ended);
            await bind(caller,library,pin);
            const repaired=await start(caller);
            await repaired.step('continue');
            assert.match((await repaired.info()).Operation,/ Freeze$/);
            assert.equal((await repaired.info()).Value,'25');
            await bind(caller,library,pin);
            await until('same binding replaced',()=>repaired.ended);
        }

        // A real late reply belongs to the old pair even if the replacement
        // has the same filenames, bytes, and entry points.
        const same=squares(false).caller;
        const first=await open('left',same);
        const second=await open('right',same);
        await bind(first,library);
        const count=replay.sessions.length;
        await fs.writeFile(path.join(box,'hold-build'),'1',{flag:'wx'});
        const returning=command('replayGiveBuild',first.uri);
        await until('held compiler recording',()=>fs.stat(path.join(box,'build-ready')).then(()=>true,()=>false));
        await bind(second,library);
        await fs.writeFile(path.join(box,'release-build'),'1',{flag:'wx'});
        assert.equal(await returning,undefined);
        recordings++;
        assert.equal(replay.sessions.length,count);
        const fresh=await start(second);
        assert(!await fresh.verified(source(first),5,30));
        assert(await fresh.verified(source(second),5,30));
        await edit(library,'XY','AB');
        await until('helper change',()=>fresh.ended);
        await edit(library,'AB','XY');
        await bind(second,library,module);
        const sealed=await start(second);
        await fs.appendFile(module.uri.fsPath,' ');
        await until('module change',()=>sealed.ended);

        const skip=await open('skipped',squares(true,'skip').caller);
        await bind(skip,library);
        const skipped=await start(skip);
        const line=skip.getText().split('\n').findIndex(row=>row.includes('Square(50000)'))+1;
        assert(line>0 && !await skipped.verified(source(skip),line,1));
        await skipped.step('continue');
        assert.equal((await skipped.info()).Value,'25');
        await finish(skipped);

        const late=bins(true);
        const counter=await open('counter',late.helper,false);
        const clerk=await open('clerk',late.caller);
        await bind(clerk,counter,undefined,false);
        const prefix=await start(clerk);
        assert(prefix.output.some(line=>line.includes('GV2015 at caller 3:30')));
        assert.equal((await prefix.info())['Build diagnostic'],'GV2015 at caller 3:30');
        assert(!await prefix.verified(source(clerk),3,30));
        await prefix.step('continue');
        const end=await prefix.info();
        assert.equal(end.Event,'4096/4096 (truncated)');
        assert.equal(end.Phase,'value');
        assert.equal(end['Build outcome'],'Failed');
        await fs.writeFile(counter.fileName+'.json',JSON.stringify({schema:'give.project.v3',source:'Exercise.gv'}));
        await until('new library manifest',()=>prefix.ended);

        const long=split();
        const crates=await open('crates',long.helper);
        const screen=await open('screen',long.caller);
        await bind(screen,crates);
        const generated=await start(screen);
        assert(await generated.verified(source(screen),4,26));
        await generated.step('continue');
        assert.match((await generated.info()).Operation,/call.MathTools.CountCrates$/);
        await generated.step('stepBack');
        assert.equal((await generated.frame()).source,undefined);
        const anchor=await generated.info();
        assert.equal(anchor.Origin,'initializer anchor');
        assert.equal(anchor.Value,'133');
        assert.equal(anchor.Source,'Unmapped compiler operation');
        await finish(generated);
        assert.equal(terminals,0);
        assert.equal(await calls(),before+'plan\n'.repeat(recordings));
        console.log('PASS bound compiler sessions',recordings,'exact sites, errors, guards, edits, prefix and generated steps');
    } finally {
        watch.dispose();
        await replay.dispose();
        await command('detachGivePackage');
        for (const doc of opened) if (!doc.isClosed) {
            await show(doc);
            await api.commands.executeCommand('workbench.action.revertAndCloseActiveEditor');
        }
        await fs.rm(dir,{recursive:true,force:true});
    }
};
