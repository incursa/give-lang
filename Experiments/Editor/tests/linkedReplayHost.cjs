// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// The packaged test runs in a disposable VS Code workspace with a private
// user profile. The only executable here is the installed extension's tool.
const assert = require('node:assert/strict');
const {execFileSync} = require('node:child_process');
const {createHash} = require('node:crypto');
const fs = require('node:fs/promises');
const path = require('node:path');

module.exports = async function linkedReplayHost(api,until,root,extension) {
    const box = process.env.GIVE_BOX;
    const calls = () => fs.readFile(path.join(box,'calls'),'utf8');
    const original = await calls();
    const dir = await fs.mkdtemp(path.join(root,'tmp/linked replay '));
    const samples = path.resolve(__dirname,'../../../examples/learn/Temperature');
    const cmd = (name,...args) => api.commands.executeCommand(name,...args);
    const source = [
        'namespace TemperatureComparison;', 'import ThermalUnits;', '// Two readings 📐', 'public int main(int n) {',
        '    var first = ReadingFahrenheitTenths(CelsiusReadingTenths(n));',
        '    var second = ReadingFahrenheitTenths(CelsiusReadingTenths(n + 5));',
        '    return first - second;', '}', ''
    ].join('\r\n');
    async function open(folder,name,body) {
        const file = path.join(dir,folder,name);
        await fs.mkdir(path.dirname(file),{recursive:true});
        await fs.writeFile(file,body);
        await fs.writeFile(file+'.json',JSON.stringify({schema:'give.project.v3',source:name})+'\n');
        const doc=await api.workspace.openTextDocument(api.Uri.file(file));
        assert.equal(doc.getText(),body);
        return doc;
    }
    const a=await open('left','Compare.gv',source), b=await open('right','Compare.gv',source);
    const single=await open('right','Reading.gv',await fs.readFile(path.join(samples,'Reading.gv'),'utf8'));
    const unit=await fs.readFile(path.join(samples,'ThermalUnits.gv'),'utf8');
    const shadow=api.Uri.file(path.join(dir,'0.gv.txt'));
    await fs.writeFile(shadow.fsPath,unit);
    const local=await api.workspace.openTextDocument(shadow);
    assert.equal(local.languageId,'plaintext');

    const uri=api.Uri.file(path.join(box,'linked-thermal.json'));
    const pack=async body=>{
        const caller=path.join(dir,'ThermalUnits.gv');
        await fs.writeFile(caller,body);
        await fs.writeFile(caller+'.json',JSON.stringify({schema:'give.project.v3',source:'ThermalUnits.gv'}));
        const bytes=execFileSync('dotnet',[path.join(extension,'server/tools/Monad.Library.dll'),
            'pack','ThermalUnits',caller]);
        await fs.writeFile(uri.fsPath,bytes);
        return {uri,sha256:createHash('sha256').update(bytes).digest('hex')};
    };
    const pin=await pack(unit);
    assert.equal(pin.sha256,'0982eb6f21bdf6ea2756e85b480dc98814a06b31bf12213f63816f4c16770dc9');
    const address = version => 'give-module:/'+version.sha256+'/0.gv.txt';
    const {sessions,show,view,capture,finish,selected,toggle,dispose} = require('./linkedSession.cjs')(api,until);
    const bind = async (doc,version=pin)=>{
        await show(doc);
        const reply=await cmd('monadsharp.bindGiveLibrary',{sources:[doc.uri],modules:[version],recordEntries:[]});
        assert.equal(reply?.valid,true);
    };
    const narrowed='Narrow(numerator / Five)';
    const site = async (s,doc,lib,value,visit) => {
        const frame=await s.frame(), data=await s.info();
        assert.deepEqual([frame.source.path,frame.line,frame.column,frame.endLine,frame.endColumn],
            [lib.uri.toString(),14,12,14,36]);
        assert.deepEqual([data.Value,data['Recorded visit'],data.Activation],[value,String(visit),'1']);
        assert.equal(data['Lexical site 1'],'Compare.gv:'+(visit+4)+':'+(visit===1?17:18));
        const call='ReadingFahrenheitTenths(CelsiusReadingTenths('+(visit===1?'n':'n + 5')+'))';
        await until('pinned Narrow',()=>selected(lib,narrowed));
        await cmd('monadsharp.showGiveReplaySite');
        await until('exact spelling of call '+visit,()=>selected(doc,call));
        assert.equal(doc.offsetAt(api.window.activeTextEditor.selection.start),source.indexOf(call));
        await cmd('monadsharp.showGiveReplaySite');
        await until('return to verified operation',()=>selected(lib,narrowed));
        assert.equal((await s.info()).Event,data.Event);
    };
    const sub=new api.SourceBreakpoint(new api.Location(a.uri,new api.Position(6,11)));
    try {
        await bind(a);
        const virtual=address(pin);
        let lib=await view(pin,unit);
        await show(lib);
        await cmd('workbench.action.closeActiveEditor');
        // A closed tab may retain a cached text model. Check the visible
        // lifetime, then re-open and revalidate the exact URI and text.
        await until('close virtual library',()=>!api.window.tabGroups.all.some(group=>
            group.tabs.some(tab=>tab.input?.uri?.toString()===virtual)));
        await show(local);
        lib=await view(pin,unit);
        assert.equal(local.languageId,'plaintext');
        assert.equal(lib.uri.toString(),virtual);
        await toggle(lib,14,true);
        api.debug.addBreakpoints([sub]);
        const normal=await capture(a,5);
        const request=normal.requests.find(r=>r.arguments.source.path===virtual);
        assert(request && (request.arguments.source.sourceReference ?? 0)===0);
        assert(normal.replies.some(r=>r.request_seq===request.seq && r.body.breakpoints[0].verified));
        const recorded=await normal.info();
        assert.deepEqual([recorded.Entry, recorded.Input, recorded['Module SHA-256']],
            ['TemperatureComparison.main','5',pin.sha256]);
        // The second Compare.gv shares both the source and the plan. The
        // selected session must bind a breakpoint only in the left copy.
        const caller=normal.requests.find(r=>r.arguments.source.path===a.uri.fsPath &&
            r.arguments.breakpoints?.some(bp=>bp.line===7));
        assert(caller && normal.replies.some(r=>r.request_seq===caller.seq &&
            r.body?.breakpoints.some(bp=>bp.verified && bp.line===7)));
        const model=recorded['Plan SHA-256'];
        assert.equal(model,'209e35d392ba031ddce83f0a7807f088769d0433c1947a73f68ba6e3d1caaa41');
        assert(!await normal.verified(local.uri.fsPath,14,12));
        assert(!await normal.verified(b.uri.fsPath,7,12));
        for (const n of [1,2]) {
            const value=n===1?'329':'338';
            // The library line evaluates division and then narrowing.
            assert.equal((await normal.step('continue')).reason,'breakpoint');
            assert.match((await normal.info()).Operation,/ Div$/);
            assert.equal((await normal.step('continue')).reason,'breakpoint');
            await site(normal,a,lib,value,n);
        }
        assert.equal((await normal.step('continue')).reason,'breakpoint');
        assert.equal((await normal.frame()).source.path,a.uri.fsPath);
        assert.equal((await normal.info()).Result,'-9');
        await normal.step('reverseContinue');
        await site(normal,a,lib,'338',2);
        await normal.step('reverseContinue');
        await normal.step('reverseContinue');
        await site(normal,a,lib,'329',1);
        await toggle(lib,14,false);
        await until('pin breakpoint clear reaches adapter',()=>normal.requests.some(r=>
            r.arguments.source.path===virtual && !r.arguments.breakpoints?.length &&
            normal.replies.some(s=>s.request_seq===r.seq && s.success)));
        // Removing the library line leaves the caller's own set intact.
        assert.equal((await normal.step('continue')).reason,'breakpoint');
        assert.equal((await normal.info()).Result,'-9');
        assert.equal(await calls(),original+'plan\n'.repeat(2));
        api.debug.removeBreakpoints([sub]);
        await finish(normal);

        const fault=await capture(a,1193046294);
        assert.equal((await fault.step('continue')).reason,'exception');
        assert.deepEqual([(await fault.info()).Value,(await fault.info()).Operation],['Overflow','main #15 Narrow']);
        assert.equal((await fault.frame()).source.path,virtual);
        assert(!await fault.verified(a.uri.fsPath,6,1)); // no second call
        assert(!await fault.verified(a.uri.fsPath,7,12)); // propagation only
        await fault.step('next');
        const failure=await fault.info();
        assert.deepEqual([failure.Event,failure.Phase,failure.Operation,failure['Run failed']],
            ['16/16','propagated','main #32 Sub','Overflow']);
        await finish(fault);

        // One genuine capture finishes while another directory is bound.
        // The first response may arrive only after the replacement is live.
        await fs.writeFile(path.join(box,'hold-linked'),'1',{flag:'wx'});
        await show(a);
        const late=cmd('monadsharp.replayGiveLinked',{input:'5'});
        await until('completed old linked trace',()=>fs.stat(path.join(box,'linked-ready')).then(()=>true,()=>false));
        await cmd('monadsharp.detachGivePackage');
        await bind(b);
        const peer=await capture(b,5);
        await fs.writeFile(path.join(box,'release-linked'),'1',{flag:'wx'});
        assert.equal(await late,undefined);
        assert.equal(sessions.length,3);
        assert(!await peer.verified(a.uri.fsPath,7,12));
        assert(await peer.verified(b.uri.fsPath,7,12));
        assert.equal((await peer.info())['Plan SHA-256'],model);
        await peer.step('continue');
        assert.equal((await peer.frame()).source.path,b.uri.fsPath);
        assert.equal((await peer.info()).Result,'-9');
        const editor=await show(b);
        assert(await editor.edit(edit=>edit.replace(new api.Range(2,2,2,3),'\t')));
        await until('source edit retires peer',()=>peer.ended);
        const restored=await show(b);
        if (api.window.state.focused) {
            await cmd('undo');
            await until('undo changed comment',()=>b.getText()===source);
        } else {
            // Background windows do not own Undo. Restore this file only.
            assert(await restored.edit(edit=>edit.replace(new api.Range(2,2,2,3),' ')));
        }
        assert.equal(b.getText(),source);
        assert.equal(peer.ended,true);
        if (b.isDirty) assert(await b.save());
        await bind(b);
        const before=await capture(b,5);
        assert.notEqual(before.session.configuration.capture,peer.session.configuration.capture);
        const movedSource='// moved 📐\n'+unit;
        const replacement=await pack(movedSource);
        assert.notEqual(replacement.sha256,pin.sha256);
        await until('pin replacement retires active session',()=>before.ended);
        await bind(single,replacement);
        const moved=await view(replacement,movedSource);
        const last=await capture(single,5);
        assert(!await last.verified(virtual,14,12));
        assert(await last.verified(address(replacement),15,12));
        await last.step('continue');
        const end=await last.info();
        assert.deepEqual([end.Event,end.Result,end.Operation],['15/15','329','main #15 Narrow']);
        await until('single conversion ends in moved library',()=>selected(moved,narrowed));
        await finish(last);
        assert.equal(await calls(),original+'plan\n'.repeat(8)); // two packs, six captures
        // The saved pin can be valid while VS Code normalizes mixed
        // line endings. Such a view cannot authenticate a recorded span.
        const mixedSource='// moved 📐\r\n'+unit;
        const mixed=await pack(mixedSource);
        await bind(single,mixed);
        const count=sessions.length;
        assert.equal(await cmd('monadsharp.replayGiveLinked',{input:'5'}),undefined);
        assert.equal(sessions.length,count);
        const normalized=await api.workspace.openTextDocument(api.Uri.parse(address(mixed)));
        assert.equal(normalized.getText(),movedSource);
        assert.notEqual(normalized.getText(),mixedSource);
        assert.equal(normalized.languageId,'plaintext');
        await show(single);
        assert.equal(await cmd('monadsharp.replayGiveLinked',{input:'5'}),undefined);
        assert.equal(sessions.length,count);
        assert.equal(await calls(),original+'plan\n'.repeat(9));
        const logs=path.join(box,'profile/logs');
        for (const filename of await fs.readdir(logs,{recursive:true})) {
            if (!filename.endsWith('-MonadSharp.log')) continue;
            const messages=(await fs.readFile(path.join(logs,filename),'utf8')).split('\n');
            assert(!messages.some(m=>m.includes('"method":"textDocument/didOpen"') && m.includes('"uri":"give-module:')));
        }
        console.log('PASS installed linked replay, F9 on pinned code, two lexical sites, reverse, faults, twins, late reply and pin change');
    } finally {
        const points=api.debug.breakpoints.filter(bp=>bp===sub || bp.location?.uri.toString()===address(pin));
        if (points.length) api.debug.removeBreakpoints(points);
        await dispose();
        await cmd('monadsharp.detachGivePackage');
    }
};
