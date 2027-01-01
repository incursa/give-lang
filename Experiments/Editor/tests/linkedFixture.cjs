// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// A minimal VS Code port shared by compiler and runtime recording tests.
const assert = require('node:assert/strict');
const path = require('node:path');
const {execFileSync,spawnSync} = require('node:child_process');
const {pathToFileURL} = require('node:url');
const {register} = require('../client/giveReplay');

function compile(...args) {
    const tool = path.join(__dirname,'../client/server/tools/Monad.Library.dll');
    const input = args[0] === 'linked-trace' ? args.pop() : '';
    return execFileSync('dotnet',[tool,...args],{input,encoding:'utf8'});
}

function barrier() {
    const b = {};
    b.entered = new Promise(resolve => { b.enter = resolve; });
    b.released = new Promise(resolve => { b.release = resolve; });
    return b;
}

class Emitter {
    callbacks = new Set();
    event = fn => {
        this.callbacks.add(fn);
        return {dispose:() => this.callbacks.delete(fn)};
    };
    fire(value) { for (const fn of [...this.callbacks]) fn(value); }
    dispose() { this.callbacks.clear(); }
}

function file(fsPath) {
    return {scheme:'file',fsPath,toString:() => pathToFileURL(fsPath).href};
}

function fixture() {
    const sessions = [],docs = [],edits = new Emitter(),closed = new Emitter();
    const opens = new Emitter(),disk = new Emitter(),saves = new Emitter(),creates = new Emitter(), selections = [];
    const api = {
        Uri:{file,parse:value=>({scheme:'give-module',path:new URL(value).pathname,toString:()=>value})},
        EventEmitter:Emitter, ProgressLocation:{Notification:1},
        RelativePattern:class {}, Selection:class { constructor(...v) { this.span=v; } },
        DebugAdapterInlineImplementation:class { constructor(adapter) { this.adapter=adapter; } },
        env:{}, workspace:{
            textDocuments:docs, isTrusted:true, getWorkspaceFolder:()=>undefined,
            onDidOpenTextDocument:opens.event,onDidCloseTextDocument:closed.event,
            onDidChangeTextDocument:edits.event,
            createFileSystemWatcher:()=>({onDidChange:saves.event,onDidCreate:creates.event,
                onDidDelete:disk.event,dispose(){}}),
            openTextDocument:async uri=>docs.find(d=>d.uri.toString()===uri.toString())
        },
        window:{
            withProgress:async (options,f)=>f({},{}),
            showQuickPick:async choices=>choices[0],
            async showTextDocument(document) {
                return this.activeTextEditor = {document,
                    revealRange(range) { selections.push([document.uri.toString(),...range.span]); }};
            }
        },
        debug:{
            registerDebugAdapterDescriptorFactory(type,f) {
                assert.equal(type,'give-replay');
                this.factory=f;
            },
            async startDebugging(folder,configuration) {
                const session = {id:'session'+sessions.length,configuration};
                const {adapter} = this.factory.createDebugAdapterDescriptor(session);
                assert.throws(()=>this.factory.createDebugAdapterDescriptor(session));
                const messages=[];
                adapter.onDidSendMessage(m=>messages.push(m));
                let seq=0;
                const send=async(command,args={},success=true)=>{
                    const id=++seq;
                    await adapter.handleMessage({type:'request',seq:id,command,arguments:args});
                    const reply=messages.find(m=>m.request_seq===id);
                    assert.equal(reply?.success,success,command+': '+reply?.message);
                    return reply.body;
                };
                const stack=async()=> {
                    const reply=await send('stackTrace');
                    assert.equal(reply.totalFrames,1);
                    return reply.stackFrames[0];
                };
                const vars=async()=>Object.fromEntries((await send('variables',{variablesReference:1}))
                    .variables.map(v=>[v.name,v.value]));
                const ended=()=>messages.filter(m=>m.event==='terminated').length;
                sessions.push({session,send,stack,vars,ended,adapter,messages});
                this.activeDebugSession=session;
                return true;
            }
        }
    };
    const start=register(api,{subscriptions:[]});
    const begin=async s=>{
        await s.send('initialize');
        await s.send('launch',s.session.configuration);
        await s.send('configurationDone');
    };
    return {api,docs,sessions,edits,closed,disk,saves,creates,selections,start,begin};
}

// A timeout, signal or missing executable cannot satisfy a test that
// expects the tool itself to reject the selected sources.
function runFolderTool(args,options) {
    const result=spawnSync('dotnet',args,{encoding:'utf8',...options});
    if (result.error) throw result.error;
    assert.equal(result.signal,null,result.stderr);
    assert.notEqual(result.status,null,result.stderr);
    return result;
}

module.exports = {compile, barrier, file, fixture, runFolderTool};
