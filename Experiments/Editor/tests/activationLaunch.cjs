// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// POSIX. Exercise saved-project dispatch through the real checkout launcher,
// RecordRunner and inline adapter without starting a window.
const assert = require('node:assert/strict');
const {spawnSync} = require('node:child_process');
const fs = require('node:fs');
const path = require('node:path');
const os = require('node:os');
const profiles = require('../client/profile');
const {runCommand} = require('../client/give');
const {register} = require('../client/giveReplay');

const root = path.resolve(__dirname,'../../..');
const dir = fs.realpathSync(fs.mkdtempSync(path.join(os.tmpdir(),'give-launch-')));
const file = path.join(dir,'Visits.gv');
const manifest = JSON.stringify({schema:'give.project.v3',source:path.basename(file)});
const text = `namespace Visits;
private int Step(int n,int i){return 10/n;}
public int main(int seed){
    var a=Fold(2,2,Step);
    var b=Fold(2,seed,Step);
    return a+b;
}`;
const lines=text.split('\n');
const doc={version:1,fileName:file,uri:{scheme:'file',fsPath:file,toString:()=>file},
    getText:()=>text,lineCount:lines.length,lineAt:i=>({text:lines[i]})};
const calls=path.join(dir,'calls');
const flags=()=>fs.readFileSync(calls,'utf8').trim().split('\n');
const priorPath=process.env.PATH;

async function check() {
    fs.writeFileSync(file,text);
    fs.writeFileSync(file+'.json',manifest);
    profiles.projects.set(doc,manifest);
    // Record the actual flag, without duplicating the input or the result.
    fs.writeFileSync(path.join(dir,'dotnet'),`#!/bin/sh
case "$1" in */RecordRunner.dll) printf '%s\\n' "$2" >> "$GIVE_TEST_LOG" ;; esac
PATH=$GIVE_TEST_PATH exec dotnet "$@"
`,{mode:0o700});
    Object.assign(process.env,{GIVE_TEST_LOG:calls,GIVE_TEST_PATH:priorPath,PATH:dir+':'+priorPath});
    const prior=spawnSync(path.join(root,'give'),['trace',file,'-'],{input:'2',encoding:'utf8',
        env:{...process.env,GIVE_EDITOR_ACTIVATIONS:'0',GIVE_EDITOR_ROOT:''}});
    assert.ifError(prior.error);
    assert.equal(prior.status,0,prior.stderr);
    const legacy=JSON.parse(prior.stdout);
    assert(!('activations' in legacy));
    assert.deepEqual(flags(),['--trace']);

    const listen=()=>({dispose(){}});
    const sent=[],errors=[];
    let factory,adapter,seq=0,trace;
    const api={env:{},ExtensionMode:{Test:3},ProgressLocation:{Notification:15},
        workspace:{isTrusted:true,textDocuments:[doc],getWorkspaceFolder(){},
            onDidChangeTextDocument:listen,onDidCloseTextDocument:listen},
        EventEmitter:class {event=f=>{this.fire=f;};dispose(){}},
        DebugAdapterInlineImplementation:class {constructor(a){adapter=a;}},
        debug:{registerDebugAdapterDescriptorFactory(_,f){factory=f;},startDebugging(_,configuration){
            factory.createDebugAdapterDescriptor({configuration});
            adapter.onDidSendMessage(m=>sent.push(m));
            return true;
        }},
        window:{showErrorMessage:async m=>errors.push(m),
            withProgress:(_,work)=>work({report(){}},{onCancellationRequested:listen})}};
    const context={extensionPath:path.resolve(__dirname,'../client'),subscriptions:[]};
    const replay=register(api,context);
    const client={sendRequest:async(method,args)=>{
        assert.equal(method,'monadsharp/profile');
        assert.equal(args.expectedManifest,manifest);
        return {inputs:1,consoleApp:false};
    }};
    function launch(cwd) {
        return runCommand(api,context,client,()=>({source:file,cwd}),doc,'2',true,
            {appendLine(){},show(){}},(source,t)=>{trace=t;return replay(source,t);});
    }
    function send(command,args={}) {
        sent.length=0;
        adapter.handleMessage({type:'request',seq:++seq,command,arguments:args});
        assert.equal(sent[0].success,true,sent[0].message);
        return sent[0].body;
    }
    function inspect() {
        const frame=send('stackTrace').stackFrames[0];
        const vars=send('variables',{variablesReference:1}).variables;
        return {frame,...Object.fromEntries(vars.map(v=>[v.name,v.value]))};
    }
    assert(await launch(root),errors.join('\n'));
    assert.deepEqual(flags(),['--trace','--trace-activations']);
    const {activations,eventActivations,activationTruncated,...same}=trace;
    assert.deepEqual(same,legacy);
    assert(!activationTruncated);
    send('initialize'); send('launch'); send('configurationDone');
    const frames=[inspect()];
    for (let i=1;i<trace.events.length;i++) {
        send('next');
        frames.push(inspect());
    }
    const divs=frames.filter(f=>f.frame.name.endsWith(' Div'));
    assert.equal(divs.length,4);
    assert.deepEqual(divs.map(f=>f.Activation),['2','3','4','5']);
    assert.equal(divs[0].Value,divs[2].Value);
    assert.deepEqual([divs[0].frame.line,divs[0].frame.column],[divs[2].frame.line,divs[2].frame.column]);
    assert.notEqual(divs[0]['Caller slot'],divs[2]['Caller slot']);
    for (let i=frames.length-2;i>=0;i--) {
        send('stepBack');
        assert.deepEqual(inspect(),frames[i]);
    }
    adapter.dispose();
    assert.deepEqual(flags(),['--trace','--trace-activations']);

    // Feed either real recording back through a stand-in for an older or
    // mismatched checkout. Neither a fallback launch nor a DAP session is
    // allowed for a broken response.
    const stdout=path.join(dir,'reply'), ack=path.join(dir,'ack');
    fs.writeFileSync(path.join(dir,'give'),`#!/bin/sh
echo reply >> "$GIVE_TEST_LOG"
cat ack >&3
if [ -e change ]; then cp change Visits.gv; fi
cat reply
`,{mode:0o700});
    async function response(header,body,reason) {
        adapter=undefined;
        const count=flags().length;
        fs.writeFileSync(ack,header);
        fs.writeFileSync(stdout,JSON.stringify(body));
        const opened=await launch(dir);
        assert.equal(flags().length,count+1);
        if (reason) {
            assert(!opened && !adapter);
            assert.match(errors.pop(),reason);
        } else {
            assert(opened);
            adapter.dispose();
        }
    }
    const header='give.editor.activations.v1\n';
    const valid={activations,eventActivations,activationTruncated,...same};
    await response('',legacy);
    await response(header,legacy,/does not match/);
    await response('',valid,/does not match/);
    await response(header.slice(0,-1),valid,/acknowledgement/);
    await response(header+'extra',valid,/acknowledgement/);
    await response(header,{...valid,stage:'compiler'},/does not match/);
    await response(header,{...valid,eventActivations:[]},/activation metadata/);
    fs.writeFileSync(path.join(dir,'change'),text.replace('10/n','20/n'));
    await response(header,valid,/Save the source and project/);
    assert.deepEqual(errors,[]);
    console.log('PASS saved scalar launch, legacy and activation flags, caller slots, rewind and mixed-tool refusals');
}

check().finally(()=>{
    profiles.projects.delete(doc);
    process.env.PATH=priorPath;
    delete process.env.GIVE_TEST_LOG;
    delete process.env.GIVE_TEST_PATH;
    fs.rmSync(dir,{recursive:true,force:true});
}).catch(error=>{console.error(error);process.exitCode=1;});
