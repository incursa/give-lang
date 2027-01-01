// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// node Experiments/Editor/tests/consoleSelection.cjs
// Real command, selection checks, files and cleanup. The server reply and
// launcher are controlled here. No process, terminal or compiler is started.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const {pathToFileURL} = require('node:url');
const {createHash} = require('node:crypto');
const profiles = require('../client/profile');
const runner = require('../client/giveRunner');
const original = runner.launch;
let admit;
runner.launch = (...args) => admit(...args);
const {runCommand} = require('../client/give');
require('../client/consoleProject'); // also captures launch by value, normally loaded lazily
runner.launch = original;

const plan = Buffer.from('opaque checked plan 📐\n');
const reply = {inputs:1,output:'int',consoleApp:true,consoleInput:false,bytes:plan.toString('base64')};
const prefix = 'once 📐\n';
const changed = /Console project changed|Document or profile changed|incorrect module pin/;
const uri = fsPath => ({scheme:'file',fsPath,toString:()=>pathToFileURL(fsPath).href});
const manifest = source => JSON.stringify({schema:'give.project.v3',source});

// Start a real per-document override against a mock profile service. While
// acknowledgement is pending, the binding and file bytes are still identical.
function pendingProfile(doc) {
    let choose, acknowledge, close;
    const api = {
        EventEmitter:class { fire() {} },StatusBarAlignment:{Right:2},
        commands:{registerCommand(_,fn) { choose = fn; },executeCommand() {}},
        workspace:{onDidCloseTextDocument(fn) { close = fn; }},
        window:{activeTextEditor:{document:doc},onDidChangeActiveTextEditor() {},
            createStatusBarItem:()=>({show(){}})}
    };
    profiles.register(api,{subscriptions:[]},{
        onDidChangeState() {},
        sendRequest:(_,p)=>new Promise(resolve=>{
            acknowledge = ()=>resolve({...p.textDocument,selection:p.profile,profile:p.profile});
        })
    },0,()=>{});
    const selection = choose('integer');
    return async () => {
        acknowledge();
        await selection;
        assert.equal(profiles.selection(doc),'integer');
        await close(doc);
    };
}

async function exercise(dir, {rpc, prompt, starting, started, response=reply, replay=false, error, canceled, optional=false, exit=0}) {
    const file = (name,text) => {
        const fileName = path.join(dir,name);
        fs.writeFileSync(fileName,text);
        return {fileName,uri:uri(fileName),languageId:'monadsharp',version:1,isDirty:false,getText:()=>text};
    };
    const main = file('Main.gv','namespace Demo; import Library; import Pinned; import Give.Console;\n' +
        'public int main(int x) { Console.WriteLine(Twice(Next(x))); return 0; }\n');
    const lib = file('Library.gv','namespace Library;\npublic int Next(int x) { return x+1; }\n');
    const pin = file('Pinned.json','sealed module');
    const project = file('Main.gv.json',manifest('Main.gv'));
    profiles.projects.set(main,project.getText());
    if (optional) profiles.projects.set(lib,file('Library.gv.json',manifest('Library.gv')).getText());
    profiles.members.add(main);
    profiles.members.add(lib);
    profiles.binding = {id:'binding',consoleCaller:main,pins:[
        {uri:pin.uri,sha256:createHash('sha256').update(pin.getText()).digest('hex')}
    ]};

    const requests = [], prompts = [], launched = [], output = [], log = [], errors = [];
    let cancel, replayed = 0, late;
    const token = {
        isCancellationRequested:false,
        onCancellationRequested(fn) { cancel = fn; return {dispose() { cancel = undefined; }}; }
    };
    const state = {main,lib,pin,project, cancel() { token.isCancellationRequested = true; cancel?.(); }};
    const api = {env:{},ExtensionMode:{Test:3},ProgressLocation:{Notification:15},
        workspace:{isTrusted:true,textDocuments:[main,lib]},
        window:{
            withProgress:(_,task)=>task({report({message}) {
                if (message.startsWith('Starting')) starting?.(state);
            }},token),
            showErrorMessage:async m=>{ errors.push(m); },
            showInputBox:async (_,t)=>{
                prompts.push(t);
                await prompt?.(state);
                return '17';
            }
        }};
    const client = {async sendRequest(method,params,t) {
        requests.push({method,params,t});
        await Promise.resolve(); // let the command install its cancellation listener
        await rpc?.(state);
        if (token.isCancellationRequested) return new Promise(resolve=>{ late = resolve; });
        return response;
    }};
    const context = {extensionPath:path.join(dir,'extension')};
    const paths = async (_,ctx,doc)=>({source:doc.fileName,cwd:dir});
    const messages = {show(){},append:s=>output.push(s),appendLine:s=>log.push(s)};
    admit = async ({consolePlan,...options},t) => {
        const call = {consolePlan,options,t};
        launched.push(call);
        call.bytes = fs.readFileSync(consolePlan);
        call.mode = fs.statSync(consolePlan).mode;
        call.directory = fs.statSync(path.dirname(consolePlan)).mode;
        await started?.(state);
        return {result:prefix,exit};
    };
    const value = await runCommand(api,context,client,paths,main,undefined,replay,messages,()=>++replayed);
    if (state.finishProfile) await state.finishProfile();
    if (rpc && canceled) {
        assert.equal(typeof late,'function');
        late(reply);
        await new Promise(resolve=>setImmediate(resolve));
    }
    assert.equal(replayed,0);
    assert.deepEqual(requests,replay ? [] : [{method:'monadsharp/giveConsolePlan',params:{
        id:'binding',uri:main.uri.toString(),textDocuments:[main,lib].map(d=>({uri:d.uri.toString(),version:1}))
    },t:token}]);
    assert.deepEqual(prompts,replay || rpc || (response !== reply && !started) ? [] : [token]);
    assert.equal(launched.length,started ? 1 : 0,log.join('\n'));
    assert.deepEqual(output,started ? [prefix] : []);
    assert.equal(value,started && !error ? prefix : undefined);
    if (error) {
        assert.equal(errors.length,1);
        assert.match(errors[0],error);
    } else assert.deepEqual(errors,[]);
    if (canceled) assert(log.some(s=>s.endsWith('Canceled.')));
    if (!started) return;
    const call = launched[0];
    assert.equal(call.t,token);
    assert.deepEqual(call.options,{cwd:dir,extensionPath:context.extensionPath,consoleApp:true,input:'17',connect:undefined});
    assert.deepEqual(call.bytes,plan);
    if (process.platform !== 'win32') {
        assert.equal(call.mode & 0o777,0o600);
        assert.equal(call.directory & 0o077,0);
    }
    assert.equal(fs.existsSync(path.dirname(call.consolePlan)),false);
    if (error) assert(log.some(s=>error.test(s)));
    else assert(log.includes('Process exited with status ' + exit));
}

async function check(options) {
    const dir = fs.realpathSync(fs.mkdtempSync(path.join(os.tmpdir(),'give-selection-')));
    try { await exercise(dir,options); }
    finally {
        profiles.clearPackage();
        profiles.projects.clear();
        fs.rmSync(dir,{recursive:true,force:true});
    }
}

async function main() {
    for (const replay of [true,'build','last']) await check({replay,error:/Replay is unavailable/});
    for (const response of [null, {...reply,consoleInput:true}, {...reply,inputs:2}, {...reply,output:'text'},
        {...reply,bytes:''}, {...reply,bytes:'a!'}, {...reply,bytes:'x'.repeat(4 * Math.ceil((8 << 20) / 3) + 1)}])
        await check({response,error:/checked Console main|Invalid Console plan/});
    const response = {...reply};
    await check({response,prompt:()=>{response.bytes = '';},started:()=>{}});
    for (const phase of ['rpc','prompt']) {
        await check({[phase]:s=>s.cancel(),canceled:true});
        for (const edit of [
            s=>{ s.main.version++; },
            s=>{ s.lib.isDirty = true; },
            s=>{ fs.appendFileSync(s.main.fileName,' '); },
            s=>{ fs.writeFileSync(s.lib.fileName,'\uFEFF'+s.lib.getText()); },
            s=>{ fs.appendFileSync(s.project.fileName,' '); },
            s=>{ fs.writeFileSync(s.lib.fileName+'.json',manifest('Library.gv')); },
            s=>{ fs.appendFileSync(s.pin.fileName,' '); },
            s=>{ profiles.projects.delete(s.main); },
            s=>{ s.finishProfile = pendingProfile(s.lib); },
            s=>{ profiles.members.delete(s.lib); profiles.members.add({...s.lib}); },
            ()=>{ profiles.binding = {...profiles.binding}; }
        ]) {
            try { await check({[phase]:edit,error:changed}); }
            catch (e) { throw new Error(phase + ' · ' + edit,{cause:e}); }
        }
    }
    await check({optional:true,prompt:s=>fs.appendFileSync(s.lib.fileName+'.json',' '),error:changed});
    await check({starting:s=>{ s.lib.version++; },error:changed});
    await check({started:()=>{}});
    const editAfterLaunch = s=>{ s.main.version++; s.lib.isDirty = true; profiles.clearPackage(); };
    await check({optional:true,started:editAfterLaunch,exit:7});
    await check({started:s=>{
        editAfterLaunch(s);
        throw Object.assign(new Error('Give exited with status 2. Fault'),{consoleOutput:prefix});
    },error:/status 2\. Fault/});
    console.log('PASS bound Console Run: saved selection, cancellation, one private plan, output and cleanup');
}

main().catch(error=>{ console.error(error); process.exitCode = 1; });
