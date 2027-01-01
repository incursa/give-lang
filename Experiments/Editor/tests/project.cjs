// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const {appPaths} = require('../client/extension');
const {createProject} = require('../client/gettingStarted');
const profiles = require('../client/profile');

// The editor title is evaluated before the extension has started or
// collected any contexts. A draft must never default to Run Reference.
function menus() {
    const {commands,menus} = require('../client/package.json').contributes;
    const command = (list,id)=>list.find(c=>c.command==='monadsharp.'+id);
    const title = menus['editor/title'];
    const create = command(commands,'createProject');
    assert.equal(create.title,'Give: Create or Save as Give Project');
    assert.equal(command(title,'createProject').when,create.enablement);
    assert(create.enablement.includes('resourceScheme == untitled && resourceExtname != .msf'));
    assert(create.enablement.includes('resourceExtname == .gv || resourceExtname == .give'));
    for (const key of ['isWorkspaceTrusted','!remoteName','resourcePath not in monadsharp.giveFiles',
        'resourcePath not in monadsharp.overrideFiles']) assert(create.enablement.includes(key));
    for (const list of [title,commands,menus.commandPalette]) {
        const run = command(list,'run');
        const condition = run.when ?? run.enablement;
        assert(condition.includes('(resourceExtname == .msf || resourcePath in monadsharp.overrideFiles)'));
        assert(condition.includes('resourcePath not in monadsharp.giveFiles'));
    }
    for (const id of ['runGive','replayGive','replayGiveBuild','replayGiveRun']) {
        const enabled = command(commands,id).enablement;
        const target = id === 'runGive' ? 'runnableGiveFiles' :
            id === 'replayGiveBuild' ? 'buildGiveFiles' : id === 'replayGiveRun' ? 'runHistoryGiveFiles' : 'standaloneGiveFiles';
        assert.equal(enabled,'isWorkspaceTrusted && resourcePath in monadsharp.' + target);
        assert(command(title,id).when.includes(enabled));
    }
}

// Pause at the launch boundary to exercise overlapping commands and edits.
// Test the real launcher separately with a private executable below.
const runnerModule = require('../client/giveRunner');
const {launch} = runnerModule;
let launched, count = 0;
runnerModule.launch = options=>new Promise((resolve,reject)=>{
    ++count;
    launched({options,resolve,reject});
});
const {runCommand,projectSync} = require('../client/give');
runnerModule.launch = launch;

class Uri {
    constructor(fsPath,scheme='file') { Object.assign(this,{fsPath,scheme}); }
    static file(file) { return new Uri(file); }
    static joinPath(dir,file) { return new Uri(path.join(dir.fsPath,file)); }
    toString() { return this.scheme + ':' + this.fsPath; }
}
function document(uri,text) {
    const isUntitled = uri.scheme === 'untitled';
    return {uri,isUntitled,isDirty:isUntitled,languageId:'monadsharp',fileName:uri.fsPath,
        version:1,getText:()=>text};
}

async function test(dir) {
    const log = [], errors = [], warnings = [], choices = [], actions = [];
    let answer;
    const context = {extensionPath:path.resolve(__dirname,'../client')};
    const root = path.resolve(__dirname,'../../..');
    const folder = {uri:Uri.file(root)};
    const api = {Uri,env:{},ExtensionMode:{Test:3},ProgressLocation:{Notification:15},
        workspace:{isTrusted:true,textDocuments:[],getWorkspaceFolder:()=>folder,
            openTextDocument:async uri=>document(uri,await fs.readFile(uri.fsPath,'utf8'))},
        commands:{executeCommand:async(...args)=>actions.push(args)},
        window:{visibleTextEditors:[],showSaveDialog:async()=>undefined,showWarningMessage:m=>warnings.push(m),
            showErrorMessage:async(m,...buttons)=>{ errors.push(m); choices.push(buttons); return answer; },
            withProgress:({title},task)=>{
                log.push(title);
                return task({report:({message})=>log.push(message)},{isCancellationRequested:false,onCancellationRequested:()=>({dispose(){}})});
            }}};
    const messages = {append:s=>log.push(s),appendLine:s=>log.push(s),show:()=>log.push('visible')};
    const text = 'int main(){ Console.WriteLine("Hello! 💡"); }\r\n';
    const draft = document(new Uri('Untitled-1','untitled'),text);
    const file = name=>Uri.file(path.join(dir,name));
    const create = (destination,doc=draft)=>createProject(api,context,appPaths,doc,destination);
    const run = (doc,client={},replay=false)=>runCommand(api,context,client,appPaths,doc,'hi',replay,messages);
    const exists = async uri=>fs.readFile(uri.fsPath,'utf8');
    const target = file('First.gv');
    const json = file('First.gv.json');
    for (const doc of [draft,document(file('Plain.gv'),''),document(file('Plain.give'),'')]) {
        assert.throws(()=>profiles.guard(doc,'integer'),/Save as Give Project/);
        assert.equal(await run(doc),undefined);
        assert.match(errors.pop(),/Save as Give Project/);
    }
    for (const scheme of ['file','untitled']) profiles.guard(document(new Uri('Legacy.msf',scheme),''),'integer');
    profiles.members.add(draft);
    await assert.rejects(create(target),/without a project/);
    profiles.clearPackage();
    api.workspace.isTrusted = false;
    await assert.rejects(create(target),/trusted/);
    api.workspace.isTrusted = true;
    api.env.remoteName = 'remote';
    await assert.rejects(create(target),/local/);
    delete api.env.remoteName;
    await assert.rejects(create(new Uri(target.fsPath,'https')),/local/);
    await assert.rejects(create(Uri.file(path.join(root,'..','Escaped.gv'))),/trusted folder/);
    assert.equal(await create(),undefined);
    api.window.showSaveDialog = async()=>{ ++draft.version; return target; };
    await assert.rejects(create(),/current local/);
    api.workspace.textDocuments = [document(json,'unsaved')];
    await assert.rejects(create(target),/open/);
    api.workspace.textDocuments = [];
    assert.deepEqual(await fs.readdir(dir),[]);
    await fs.symlink(dir,file('link').fsPath,'dir');
    await assert.rejects(create(file('link/Escape.gv')),/symbolic links/);
    await fs.writeFile(json.fsPath,'old');
    await assert.rejects(create(target),/already exists/);
    assert.equal(await exists(json),'old');
    await assert.rejects(exists(target),{code:'ENOENT'});
    await fs.unlink(json.fsPath);
    await fs.writeFile(target.fsPath,'untouched');
    await assert.rejects(create(target),/already exists/);
    assert.equal(await exists(target),'untouched');
    await assert.rejects(exists(json),{code:'ENOENT'});

    const dirty = {...document(target,text),isDirty:true};
    const saved = await create(file('Copy.gv'),dirty);
    assert.equal(dirty.isDirty,true);
    assert.equal(await exists(target),'untouched');
    assert.equal(saved.getText(),text);
    const manifest = await fs.readFile(saved.fileName+'.json','utf8');
    assert.deepEqual(JSON.parse(manifest),{schema:'give.project.v3',source:'Copy.gv'});
    profiles.projects.set(saved,manifest);
    const client = {sendRequest:async(method,params)=>{
        assert.equal(method,'monadsharp/profile');
        assert.equal(params.expectedManifest,manifest);
        return {inputs:1,consoleApp:true};
    }};
    api.workspace.isTrusted = false;
    await run(saved,client);
    assert.match(errors.pop(),/trusted/);
    api.workspace.isTrusted = true;
    assert.equal(count,0);
    async function start() {
        const started = new Promise(resolve=>{ launched=resolve; });
        const result = run(saved,client);
        const child = await Promise.race([started,result.then(()=>assert.fail(errors.at(-1) || 'No launch'))]);
        assert.deepEqual(child.options,{cwd:root,source:saved.fileName,extensionPath:context.extensionPath,
            replay:false,consoleApp:true,input:'hi'});
        return {...child,result};
    }
    const first = await start();
    assert(log.includes('visible') && log.some(m=>m.includes('Starting give run')));
    await run(saved,client,true);
    assert.match(warnings.pop(),/already running/);
    assert.equal(count,1);
    first.resolve({exit:1,result:'normal console output\n'});
    assert.equal(await first.result,'normal console output\n');
    assert(log.includes('Process exited with status 1'));
    const failed = await start();
    api.window.visibleTextEditors = [{document:saved}];
    answer = 'Retry Run';
    failed.reject(new Error('Build failed'));
    assert.equal(await failed.result,undefined);
    assert.match(errors.pop(),/Build failed/);
    assert.deepEqual(choices.pop(),['Show Problems','Retry Run']);
    assert.deepEqual(actions.pop(),['monadsharp.runGive',saved.uri]);
    answer = 'Show Problems';
    const late = await start();
    ++saved.version;
    late.resolve({exit:0,result:'obsolete'});
    assert.equal(await late.result,undefined);
    assert.match(errors.pop(),/Save the source/);
    assert(!log.includes('obsolete'));
    assert.deepEqual(actions.pop(),['workbench.actions.view.problems']);
    profiles.projects.delete(saved);
    console.log('PASS Give drafts, trust, preserved copies, conflicts, launch feedback, exclusion, exit, timeout and stale output');
}

// Create can overlap the watcher notification for the new .gv.json.
// Exercise the two acknowledgments in both orders, using actual disk reads.
async function races(dir) {
    const api = {workspace:{isTrusted:true,textDocuments:[]},env:{},window:{
        showErrorMessage(message) { assert.fail(message); }
    }};
    const doc = document(Uri.file(path.join(dir,'Race.gv')),'int main(){return 0;}');
    const manifest = doc.fileName + '.json';
    const value = '{"schema":"give.project.v3","source":"Race.gv"}';
    await fs.writeFile(doc.fileName,doc.getText());
    const replies = [];
    const client = {sendRequest(method,params) {
        assert.equal(method,'monadsharp/giveProject');
        return new Promise(resolve=>replies.push({resolve,manifest:params.manifest}));
    }};
    const snapshots = [];
    const {sync,pending} = projectSync(api,client,async()=>snapshots.push(profiles.projects.get(doc)),{clear(){}});
    const tick = ()=>new Promise(resolve=>setImmediate(resolve));
    async function wait(n) {
        for(let i=0; i<200 && replies.length<n; ++i) await new Promise(resolve=>setTimeout(resolve,5));
        assert.equal(replies.length,n);
    }
    await fs.writeFile(manifest,value);
    let completed = false;
    const create = sync(doc).then(()=>{completed=true;});
    await wait(1);
    assert(!profiles.isGive(doc));
    const watcher = sync(doc);
    await wait(2);
    replies[0].resolve();
    await tick();
    assert(!completed && !profiles.isGive(doc) && !pending.get(doc).ready);
    replies[1].resolve();
    await Promise.all([create,watcher]);
    assert(completed && profiles.isGive(doc) && pending.get(doc).ready);
    assert.deepEqual(snapshots,[value]);

    // Bind may complete between the initial attachment and the OS notification.
    // An unchanged, closed sibling must not detach the new package.
    const binding = profiles.binding = {id:'just-bound'};
    profiles.members.add(doc);
    await sync(doc,true);
    assert.equal(replies.length,2);
    assert.equal(profiles.binding,binding);
    assert(pending.get(doc).ready);

    // A delayed response for a changed sibling cannot resurrect a deletion.
    await fs.writeFile(manifest,value+'\n');
    const edit = sync(doc,true);
    await wait(3);
    await fs.unlink(manifest);
    const remove = sync(doc);
    await wait(4);
    assert.equal(replies[3].manifest,null);
    replies[3].resolve();
    await remove;
    replies[2].resolve();
    await edit;
    assert.equal(profiles.binding,undefined);
    assert(!profiles.members.has(doc));
    assert(profiles.isDraft(doc) && !profiles.isGive(doc));
    assert.deepEqual(snapshots,[value,undefined]);

    // A burst before any read completes needs only one server request.
    await fs.writeFile(manifest,value);
    const burst = Promise.all([sync(doc),sync(doc),sync(doc)]);
    await wait(5);
    assert(!profiles.isGive(doc));
    replies[4].resolve();
    await burst;
    assert(profiles.isGive(doc));
    profiles.projects.delete(doc);
    console.log('PASS project creation joins concurrent watcher checks and ignores late replies after deletion');
}

// The POSIX fixture is private to this test. Its child ignores SIGTERM, so
// canceling only the shell would leave the child running with inherited pipes.
async function runner(dir) {
    if (process.platform === 'win32') return;
    const options = {cwd:dir,source:path.join(dir,'Space Here.gv'),extensionPath:dir,input:'hello',consoleApp:true};
    const script = path.join(dir,'give');
    const token = {onCancellationRequested(fn){ this.cancel = fn; return {dispose(){}}; }};
    await assert.rejects(launch(options,token),/launcher failed.*ENOENT/);
    const install = lines=>fs.writeFile(script,'#!/bin/sh\n'+lines+'\n',{mode:0o700});
    await install(`test "$GIVE_EDITOR_ROOT" = "$PWD" && test "$1" = run && test "$2" = "$PWD/Space Here.gv" && test "$3" = - || exit 126
printf '\\360\\237'
cat >/dev/null
printf '\\222\\241'
exit 1`);
    assert.deepEqual(await launch(options,token),{result:'💡',exit:1});
    await install("echo 'compiler failed' >&2; exit 2");
    await assert.rejects(launch(options,token),/status 2[\s\S]*compiler failed/);
    await install("head -c 4194305 /dev/zero >&2");
    await assert.rejects(launch(options,token),/output exceeded/);
    await install(`trap '' TERM
sleep 10 &
echo $! > child
wait`);
    for (const cancel of [true,false]) {
        const file = path.join(dir,'child');
        const stopped = assert.rejects(launch(options,token,cancel ? 5000 : 1000),cancel ? /canceled/ : /timed out/);
        let pid;
        for (let n=0; n<100 && !pid; ++n) {
            await new Promise(resolve=>setTimeout(resolve,10));
            pid = Number(await fs.readFile(file,'utf8').catch(()=>0));
        }
        if (cancel) token.cancel();
        await stopped;
        assert(pid > 1);
        const alive = ()=>{
            try { process.kill(pid,0); return true; }
            catch (e) { if (e.code !== 'ESRCH') throw e; return false; }
        };
        for (let n=0; n<100 && alive(); ++n) await new Promise(resolve=>setTimeout(resolve,10));
        assert(!alive(),'Canceled launcher left a descendant');
        await fs.unlink(file);
    }
    console.log('PASS Give real POSIX launch, status, UTF-8, stderr bound and group termination on cancel and timeout');
}

(async()=>{
    const tmp = path.resolve(__dirname,'../../../tmp');
    await fs.mkdir(tmp,{recursive:true});
    const dir = await fs.mkdtemp(path.join(tmp,'project-test.'));
    try { menus(); await test(dir); await races(dir); await runner(dir); }
    finally { await fs.rm(dir,{recursive:true,force:true}); }
})().catch(error=>{ console.error(error); process.exitCode=1; });
