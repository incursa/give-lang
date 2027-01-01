// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');

async function until(label, predicate) {
    for (let i=0; i<200; ++i) {
        const value = await predicate();
        if (value) return value;
        await new Promise(resolve=>setTimeout(resolve,100));
    }
    throw new Error('Timed out waiting for ' + label);
}

exports.run = async () => {
    const api = require('vscode');
    const box = process.env.GIVE_BOX;
    const root = path.join(box,'workspace');
    // A desktop host may restore the user's login PATH at startup.
    process.env.PATH = box+path.delimiter+process.env.PATH;
    process.env.TMPDIR = box;
    const extension = api.extensions.getExtension('incursa.monadsharp-research');
    assert(extension, 'Missing local extension');
    const expected = api.workspace.isTrusted ?
        path.join(box,'extensions','incursa.monadsharp-research-'+extension.packageJSON.version) :
        path.join(box,'unpacked','extension');
    assert.equal(extension.extensionPath,expected);
    assert.equal(api.workspace.workspaceFolders[0].uri.fsPath, root);
    assert.equal(api.workspace.isTrusted,process.env.GIVE_TRUST_CASE==='1');
    await extension.activate();
    assert((await api.commands.getCommands()).includes('workbench.actions.view.problems'));
    const cmd = (name,...args)=>api.commands.executeCommand(name,...args);
    const inside = name=>api.Uri.file(path.join(root,name));
    const read = file=>fs.readFile(path.join(box,file),'utf8');
    const write = (file,data)=>fs.writeFile(path.join(box,file),data);
    const output = pattern=>api.workspace.textDocuments.some(d=>d.uri.scheme==='output' && pattern.test(d.getText()));
    const draft = await api.workspace.openTextDocument({language:'monadsharp',content:
        'namespace Demo; import Give.Console; public int main(){Console.WriteLine("From package");return 0;}'});
    await api.window.showTextDocument(draft,{preview:false});
    const create = destination=>cmd('monadsharp.createProject',{destination});
    if (!api.workspace.isTrusted) {
        const lenses = await cmd('vscode.executeCodeLensProvider',draft.uri);
        assert(!lenses.some(lens=>lens.command?.command==='monadsharp.createProject'));
        assert.equal(await create(inside('Blocked.gv')),undefined);
        await assert.rejects(read('workspace/Blocked.gv'),{code:'ENOENT'});
        await assert.rejects(read('workspace/Blocked.gv.json'),{code:'ENOENT'});
        await write('workspace/Closed.gv',draft.getText());
        await write('workspace/Closed.gv.json',JSON.stringify({schema:'give.project.v3',source:'Closed.gv'}));
        const closed = await api.workspace.openTextDocument(inside('Closed.gv'));
        await api.window.showTextDocument(closed);
        assert.equal(await cmd('monadsharp.runGive',closed.uri),undefined);
        assert.equal(await cmd('monadsharp.replayGiveBuild',closed.uri),undefined);
        assert.equal(await cmd('monadsharp.replayGiveLinked',{input:'5'}),undefined);
        assert.equal(await cmd('monadsharp.debugLocalRequest'),undefined);
        assert.equal(await read('calls'),'');
        await write('passed','PASS packaged Give in Restricted Mode · no project creation or execution');
        return;
    }
    await write('workspace/TrialControl.gv',draft.getText());
    assert.equal((await api.workspace.openTextDocument(inside('TrialControl.gv'))).languageId,'plaintext');
    const outside = api.Uri.file(path.join(box,'Outside.gv'));
    assert.equal(await create(outside),undefined);
    await assert.rejects(read('Outside.gv'),{code:'ENOENT'});
    await assert.rejects(read('Outside.gv.json'),{code:'ENOENT'});
    await fs.symlink(box,inside('Linked').fsPath,'dir');
    assert.equal(await create(inside('Linked/Outside.gv')),undefined);
    await assert.rejects(read('Outside.gv'),{code:'ENOENT'});
    assert.equal(await create(inside('Trial.gv')),true);
    const editor = api.window.activeTextEditor;
    const doc = editor.document;
    const run = ()=>cmd('monadsharp.runGive',doc.uri);
    assert.equal(doc.uri.fsPath,inside('Trial.gv').fsPath);
    assert.equal(doc.getText(),draft.getText());
    assert.equal(doc.languageId,'monadsharp');
    assert(!draft.isClosed);
    assert.equal(await read('calls'),'');
    await write('mode','wait');
    const pending = run().then(result=>{
        assert(result!==undefined,'The delayed launch failed before reaching the runner');
        return result;
    });
    try {
        await Promise.race([until('paused runner',async()=>await read('calls')==='plan\nrun\n'),
            pending.then(()=>assert.fail('The delayed run finished before release'))]);
        await until('visible progress',()=>output(/Trial\.gv · Starting give run/));
        assert(!output(/From package/));
        assert.equal(await run(),undefined);
        assert.equal(await read('calls'),'plan\nrun\n');
    } finally { await write('release','go'); }
    assert.equal(await pending,'From package\n');
    await until('first result',()=>output(/From package\r?\nProcess exited with status 0/));
    await write('mode','fail');
    assert.equal(await run(),undefined);
    await until('visible failure',()=>output(/status 8[\s\S]*Fixture runner error/));
    await write('mode','run');
    // A new attempt is allowed after an error, but only on the same saved snapshot.
    const launcher = inside('give').fsPath;
    await fs.chmod(launcher,0o600);
    try {
        assert.equal(await run(),undefined);
        await until('launch failure',()=>output(/Give launcher failed/));
    } finally { await fs.chmod(launcher,0o700); }
    assert.equal(await read('calls'),'plan\nrun\n'.repeat(2));
    if (process.env.GIVE_TIMEOUT_CASE === '1') {
        await write('mode','timeout');
        assert.equal(await run(),undefined);
        await until('timeout',()=>output(/timed out after 120 seconds/));
        await write('mode','run');
    }
    assert.equal(await run(),'From package\n');
    const calls = await read('calls');
    assert.equal(calls,'plan\nrun\n'.repeat(process.env.GIVE_TIMEOUT_CASE==='1' ? 4 : 3));
    assert(await editor.edit(e=>e.insert(doc.positionAt(0),'// changed\n')));
    assert.equal(await run(),undefined);
    await until('dirty refusal',()=>output(/Save the source file/));
    assert.equal(await read('calls'),calls);
    // Use the packaged activation and language server. All project files go in
    // this disposable workspace. Each build trace invokes the compiler once.
    const waitFor = predicate=>until('Give 101 in the packaged editor',predicate);
    await require('./giveConsoleHost.cjs')(api,waitFor,root);
    const consoleCalls=calls+'plan\nrun\n'.repeat(5);
    assert.equal(await read('calls'),consoleCalls);
    await require('./buildReplayHost.cjs')(api,waitFor,root);
    assert.equal(await read('calls'),consoleCalls+'plan\nplan\nrun\n'+'plan\n'.repeat(3));
    // No development extension is active. Pack the demo with this VSIX's
    // planner and count real host launches separately from DAP inspection.
    const prior = await read('calls');
    const dir = await fs.mkdtemp(path.join(root,'tmp/held-editor.'));
    require('./localRequestProject.cjs').desktopFixtures(dir,extension.extensionPath);
    await require('./localRequestDesktop.cjs').exercise(api,dir);
    assert.equal(await read('calls'),prior+'plan\n'.repeat(4)+'plan\nreview\n'.repeat(2)+
        'plan\n'.repeat(4)+'review\n'.repeat(6)+'request\n'.repeat(27));
    const previous = await read('calls');
    await require('./temperatureHost.cjs')(api,until,root,extension.extensionPath);
    assert.equal(await read('calls'),previous+'plan\n');
    await require('./linkedReplayHost.cjs')(api,until,root,extension.extensionPath);
    await require('./linkedBuildHost.cjs')(api,until,root,extension.extensionPath);
    await require('./linkedSourceHost.cjs')(api,until,root);
    await require('./bindingWorkHost.cjs')(api,until,root,extension.extensionPath);
    await require('./consoleLibraryHost.cjs')(api,until,root,extension.extensionPath);
    const {command,api:native}=require('./linkedSession.cjs').breakpointChecks;
    const ok = 'PASS packaged Give '+extension.packageJSON.version+' · checkout and link refusal, delayed progress, '+
        'single launch, exit and launch errors, retry, dirty refusal, typed fixes, Console, both replays, four orders, four quotes, seven library, six supplier and six two-bin order requests, automatic package highlighting, linked scalar and compiler replays, bound work inspection and execution, editable price 160 to 180 and overflow, source identity, compiler-only overflow and repair, bound Console history with terminal input, exit 7 and both overflow sites, '+
        command+' focused breakpoint commands, '+native+' background API changes, no builds'+
        (process.env.GIVE_TIMEOUT_CASE==='1' ? ', full runner deadline' : '');
    await write('passed',ok);
};
