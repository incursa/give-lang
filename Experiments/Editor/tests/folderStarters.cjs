// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const os = require('node:os');
const path = require('node:path');
const {test} = require('node:test');
const {fixture,runFolderTool} = require('./linkedFixture.cjs');
const {register,createProject} = require('../client/gettingStarted');
const {configure} = require('../client/folderSession');

function editor() {
    const {api} = fixture();
    api.Uri = class {
        static file(name) { return new this(name); }
        constructor(fsPath,scheme='file') { Object.assign(this,{fsPath,scheme}); }
    };
    Object.assign(api.workspace,{
        onDidChangeWorkspaceFolders(){},onDidGrantWorkspaceTrust(){},onDidSaveTextDocument(){},
        openTextDocument:async uri=>({uri,text:await fs.readFile(uri.fsPath,'utf8')})
    });
    api.commands={registerCommand(){}};
    api.Range=class {};
    api.CompletionItemKind={Snippet:1};
    api.CompletionItem=class { constructor(label) { this.label=label; } };
    api.SnippetString=class {
        constructor(value) { this.value=value; }
        appendPlaceholder(text) { return this.appendText(text); }
        appendText(text) { this.value+=text; return this; }
    };
    api.languages={
        registerCompletionItemProvider(_selector,provider) { this.provider=provider; },
        registerCodeLensProvider(){}
    };
    return api;
}

test('an empty folder offers the runnable pair, with an explicit save for each draft', async t => {
    const dir=await fs.realpath(await fs.mkdtemp(path.join(os.tmpdir(),'Give lesson ')));
    t.after(()=>fs.rm(dir,{recursive:true,force:true}));
    const api=editor(), root=path.join(dir,'My projects'), runtime=path.join(dir,'dotnet');
    const context={extensionPath:path.join(dir,'extension'),subscriptions:[]};
    const draft=text=>({uri:new api.Uri('Untitled-1','untitled'),languageId:'monadsharp',isUntitled:true,
        version:1,lineCount:1,lineAt:()=>({text}),getText:()=>text});
    const suggest=(text='')=>api.languages.provider.provideCompletionItems(draft(text),
        {line:0,character:text.length,translate(){}});
    const names=text=>suggest(text).map(i=>i.label);
    const activate=()=>register(api,context,null,null,null,()=>{});
    activate();
    assert.deepEqual(names(),['console','hello','main']);
    assert.deepEqual(names('Console.'),['console.WriteLine']);

    // Only the launcher's descriptor activates the private suggestions.
    await fs.mkdir(root);
    api.workspace.workspaceFolders=[{uri:api.Uri.file(root)}];
    const server=path.join(context.extensionPath,'server');
    await fs.mkdir(path.join(server,'tools'),{recursive:true});
    for (const file of [runtime,path.join(server,'Monad.LanguageServer.dll'),path.join(server,'tools/Monad.Library.dll')])
        await fs.writeFile(file,'');
    await fs.writeFile(path.join(context.extensionPath,'give-folder.json'),
        JSON.stringify({schema:'give.folder.v1',root,runtime}));
    await configure(api,context);
    activate();
    assert.deepEqual(names(),['length','bench']);
    assert.deepEqual(names('Ben'),['bench']);
    assert.deepEqual(names('Console.'),['console.WriteLine']);
    assert.match(suggest('console')[0].documentation,/checkout/);
    assert.deepEqual(names('namespace Bench;'),[]);
    assert.deepEqual(await fs.readdir(root),[]);

    const {lib,main,suite}=await require('./units.cjs')();
    const save=(item,destination)=>createProject(api,context,null,draft(item.insertText.value),api.Uri.file(destination));
    const [library,caller]=suggest();
    const outside=path.join(dir,'Outside.gv');
    await assert.rejects(save(library,outside),/this folder/);
    await assert.rejects(save(library,path.join(root,'Length.txt')),/selected Give folder/);
    await assert.rejects(fs.stat(outside),{code:'ENOENT'});
    api.workspace.isTrusted=false;
    await assert.rejects(save(library,path.join(root,'Length.gv')),/trusted/);
    assert.deepEqual(await fs.readdir(root),[]);
    api.workspace.isTrusted=true;
    for (const [item,name,text] of [[library,'Length.gv',lib],[caller,'Bench.gv',main]]) {
        assert(item.documentation.includes(name));
        assert(!item.documentation.includes('Run Give'));
        const source=path.join(root,name);
        assert.equal((await save(item,source)).text,text);
        assert.deepEqual(JSON.parse(await fs.readFile(source+'.json')),{schema:'give.project.v3',source:name});
        await assert.rejects(save(item,source),/already exists/);
    }
    assert.deepEqual((await fs.readdir(root)).sort(),['Bench.gv','Bench.gv.json','Length.gv','Length.gv.json']);
    if (process.argv.includes('--published')) {
        const extension=await fs.realpath(process.env.GIVE_EDITOR_ROOT || path.join(__dirname,'../client'));
        const tools=await require('../client/installedTools')(extension,'GiveLocalRequests.dll');
        const app=path.join(root,'Bench.gv'), helper=path.join(root,'Length.gv');
        const args=action=>[path.join(tools,'GiveLocalRequests.dll'),action,app,helper];
        const request=(action,input='')=>{
            const reply=runFolderTool(args(action),{cwd:tools,input,timeout:120000});
            assert.equal(reply.status,0,reply.stderr);
            assert.equal(reply.stderr,'');
            return JSON.parse(reply.stdout);
        };
        const testArgs=args('--folder-test');
        const missing=runFolderTool(testArgs,{cwd:tools,timeout:120000});
        assert.equal(missing.status,1,missing.stderr);
        assert.equal(missing.stdout,'');
        assert.match(missing.stderr,/Bench\.gv\.tests\.json/);
        await assert.rejects(fs.stat(app+'.tests.json'),{code:'ENOENT'});
        assert.throws(()=>runFolderTool(testArgs,{cwd:path.join(root,'missing'),timeout:10000}),{code:'ENOENT'});
        const run=()=>request('--folder-run','12\n');
        const first=run();
        assert.deepEqual([first.entry,first.result,first.failure],['Bench.main',3048,null]);
        await fs.writeFile(app+'.tests.json',suite);
        const tested=request('--folder-test');
        assert.deepEqual([tested.count,tested.mismatch],[6,null]);
        await fs.writeFile(helper,lib.replace('254','250'));
        assert.equal(run().result,3000);
        assert.deepEqual(request('--folder-test').mismatch,
            {index:1,input:12,mode:'checked',expected:'3048',actual:'3000'});
    }
});
