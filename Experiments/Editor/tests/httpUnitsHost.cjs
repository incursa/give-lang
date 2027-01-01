// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// The public workspace task, a private VSIX, and the two snippets in Units.md.
const assert=require('node:assert/strict');
const fs=require('node:fs');
const path=require('node:path');
const hash=s=>require('node:crypto').createHash('sha256').update(s).digest('hex');

module.exports=async(api,{box,dir,start,type,price,failure,stop,until,log})=>{
    const extension=api.extensions.getExtension('incursa.monadsharp-research');
    assert(extension && extension.extensionPath.startsWith(path.join(box,'extensions')+path.sep));
    await extension.activate();
    const {show,selected,capture,dispose}=require('./linkedSession.cjs')(api,until);
    const [library,caller,cases]=JSON.parse(fs.readFileSync(path.join(box,'units.json')));
    const file=name=>path.join(dir,name);
    const cmd=(name,...args)=>api.commands.executeCommand('monadsharp.'+name,...args);
    const project=name=>file(name)+'.json';
    async function create(name,content) {
        const draft=await api.workspace.openTextDocument({language:'monadsharp',content});
        await show(draft);
        const destination=api.Uri.file(file(name));
        assert.equal(await cmd('createProject',{destination}),true);
        const doc=api.window.activeTextEditor.document;
        assert.equal(doc.uri.toString(),destination.toString());
        assert.equal(doc.getText(),content);
        assert.deepEqual(JSON.parse(fs.readFileSync(project(name))),{schema:'give.project.v3',source:name});
        return doc;
    }
    async function edit(doc,from,to) {
        const editor=await show(doc);
        const at=doc.getText().indexOf(from);
        assert(at>=0);
        assert(await editor.edit(e=>e.replace(new api.Range(doc.positionAt(at),doc.positionAt(at+from.length)),to)));
        assert(await doc.save());
        assert.equal(fs.readFileSync(doc.fileName,'utf8'),doc.getText());
    }
    const separate=api.languages.createDiagnosticCollection('independent');
    try {
        assert.deepEqual(fs.readdirSync(dir),[]);
        const units=await create('Length.gv',library);
        const bench=await create('Bench.gv',caller);
        const keep=new api.Diagnostic(new api.Range(0,0,0,1),'Independent check',api.DiagnosticSeverity.Hint);
        separate.set(bench.uri,[keep]);

        // Match the same basename and caret in two folders, with the
        // erroneous library closed. Project-only failures have no location.
        const pair='App/Main.gv', helper='Lib/Main.gv';
        for (const [name,body] of [[pair,caller],[helper,library]]) {
            fs.mkdirSync(path.dirname(file(name)));
            fs.writeFileSync(file(name),body);
        }
        const reject=expected=>start(pair,'../'+helper,expected);
        await reject('Missing caller project '+project(pair));
        fs.writeFileSync(project(pair),JSON.stringify({schema:'give.project.v3',source:'Main.gv'}));
        fs.writeFileSync(project(helper),'{}');
        await reject('Library '+project(helper)+': Expected');
        fs.unlinkSync(project(helper));
        const main=await api.workspace.openTextDocument(api.Uri.file(file(pair)));
        await edit(main,'Inches(n)','Millimetres(n)');
        await reject('Caller '+file(pair)+':6:21: error MS3058');
        await edit(main,'Millimetres(n)','Inches(n)');
        fs.writeFileSync(file(helper),library.replace('TenthsPerInch = 254;','A=;'));
        assert(!api.workspace.textDocuments.some(d=>d.fileName===file(helper)));
        await reject('Library '+file(helper)+':6:21: error MS2004');
        fs.writeFileSync(file(helper),library);
        await edit(main,'import Length;','import Wrong;');
        await reject('Caller '+file(pair)+':2:8: error GV4001');
        await edit(main,'import Wrong;','import Length;');

        await edit(bench,'Inches(n)','Millimetres(n)');
        await start('Bench.gv','Length.gv','Caller '+bench.fileName+':6:21: error MS3058');
        await edit(bench,'Millimetres(n)','Inches(n)');
        const run=await start('Bench.gv','Length.gv');
        assert(api.languages.getDiagnostics(bench.uri).some(d=>d.message===keep.message));
        for (const row of JSON.parse(cases).cases) {
            await type(row.input,row.failure ? failure(row.failure) : price(Number(row.value)));
        }
        await stop(run,true);

        // A separate explicit replay after shutdown, using the exact saved files.
        await show(bench);
        const bound=await cmd('bindGiveLibrary',{sources:[units.uri,bench.uri],modules:[],recordEntries:[]});
        assert.equal(bound?.valid,true);
        const s=await capture(bench,8454661);
        assert.equal((await s.step('continue')).reason,'exception');
        const frame=await s.frame(),info=await s.info();
        assert.deepEqual([frame.source.path,frame.line,frame.column,frame.endColumn],[units.fileName,11,12,43]);
        assert.deepEqual([info.Operation,info.Value,info['Plan SHA-256']],['main #8 Mul','Overflow',run.plan]);
        assert.deepEqual([info['Caller SHA-256'],info['Library SHA-256']],[hash(caller),hash(library)]);
        // When Code opens a fault it can collapse the cursor to the
        // exact start. Then explicitly navigate to both full selections.
        await until('library fault',()=>{
            const view=api.window.activeTextEditor;
            return view?.document===units && view.selection.start.isEqual(new api.Position(10,11));
        });
        await cmd('showGiveReplaySite');
        await until('caller site',()=>selected(bench,'ToTenths(Inches(n))'));
        await cmd('showGiveReplaySite');
        await until('library expression',()=>selected(units,'distance.amount * TenthsPerInch'));
        assert.equal((await s.info()).Event,info.Event);
        await edit(units,'    return','\n    return');
        await until('retired on intervening whitespace',()=>s.ended);
        fs.writeFileSync(path.join(box,'passed'),'PASS blank projects, original file and position in the task terminal, saved repair, six HTTP requests, Ctrl+C, explicit overflow replay, matching plan and stale selection');
    } finally {
        separate.dispose();
        await dispose();
    }
};
