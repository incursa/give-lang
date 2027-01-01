// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// Observe actual VS Code requests for the same replay adapter in both stages.
const assert = require('node:assert/strict');

const breakpointChecks={command:0,api:0};
module.exports = function linkedSession(api,until) {
    const cmd = (name,...args) => api.commands.executeCommand(name,...args);
    async function show(doc,selection) {
        // Palette commands and F9 act on the active editor. Visibility in
        // a different group is insufficient, especially in a background window.
        const viewColumn=api.window.activeTextEditor?.viewColumn ?? api.ViewColumn.One;
        const shown=await api.window.showTextDocument(doc,{viewColumn,preview:false,selection});
        return until('active editor '+doc.uri.toString(),()=>{
            const active=api.window.activeTextEditor;
            return active?.document===doc && active.viewColumn===shown.viewColumn &&
                (!selection || active.selection.isEqual(selection)) && active;
        });
    }
    const address = version => 'give-module:/'+version.sha256+'/0.gv.txt';
    async function view(version,body) {
        const key=address(version);
        await api.workspace.openTextDocument(api.Uri.parse(key));
        const doc=await until('verified library view',()=>api.workspace.textDocuments
            .find(d=>!d.isClosed && d.uri.toString()===key && d.languageId==='give-pinned'));
        assert.equal(doc.getText(),body);
        return doc;
    }
    const thread={threadId:1};
    const sessions=[];
    const tracker=api.debug.registerDebugAdapterTrackerFactory('give-replay',{
        createDebugAdapterTracker(session) {
            const record={session,stops:[],output:[],requests:[],replies:[],ended:false};
            sessions.push(record);
            return {
                onWillReceiveMessage(m) { if (m.command==='setBreakpoints') record.requests.push(m); },
                onDidSendMessage(m) {
                    if (m.event==='output') record.output.push(m.body.output);
                    if (m.event==='stopped') record.stops.push(m.body);
                    if (m.command==='setBreakpoints') record.replies.push(m);
                }
            };
        }
    });
    const retired=api.debug.onDidTerminateDebugSession(s=>{
        const found=sessions.find(t=>t.session.id===s.id);
        if (found) found.ended=true;
    });
    async function capture(doc,input,last=false) {
        const n=sessions.length;
        await show(doc);
        if (last) assert(await cmd('monadsharp.replayGiveRun',doc.uri),'Console replay launch');
        else if (input === undefined) assert(await cmd('monadsharp.replayGiveBuild',doc.uri),'compiler replay launch');
        else assert(await cmd('monadsharp.replayGiveLinked',{input:String(input)}));
        const item=await until('linked replay starts',()=>sessions[n]?.stops.length && sessions[n]);
        assert.equal(sessions.length,n+1);
        const {session}=item;
        const ask=(command,args=thread)=>session.customRequest(command,args);
        const info=async()=>Object.fromEntries((await ask('variables',{variablesReference:1}))
            .variables.map(v=>[v.name,v.value]));
        const step=async verb=>{
            const count=item.stops.length;
            await ask(verb);
            await until(verb,()=>item.stops.length>count);
            return item.stops.at(-1);
        };
        const frame=async()=>{
            const response=await ask('stackTrace');
            assert.equal(response.totalFrames,1);
            return response.stackFrames[0];
        };
        const verified=async (file,line,column)=>(await ask('setBreakpoints',
            {source:{path:file},breakpoints:[{line,column}]})).breakpoints[0].verified;
        return Object.assign(item,{ask,info,step,frame,verified});
    }
    async function finish(s) {
        if (!s.ended) await api.debug.stopDebugging(s.session);
        await until('debug session closes',()=>s.ended);
    }
    const selected = (doc,word) => {
        const editor = api.window.activeTextEditor;
        return editor?.document === doc && editor.document.getText(editor.selection) === word;
    };
    const toggle = async (doc,line,enabled)=>{
        // Set the cursor as part of the workbench request. Assigning
        // editor.selection locally can race the command on the UI side.
        const uri=doc.uri.toString(), at=new api.Selection(line-1,0,line-1,0);
        const here=()=>api.debug.breakpoints.filter(bp=>
            bp.location?.uri.toString()===uri && bp.location.range.start.line===line-1);
        await show(doc,at);
        assert(['monadsharp','give-pinned'].includes(doc.languageId),doc.languageId);
        const prior=here();
        assert.equal(prior.length,enabled ? 0 : 1,'prior breakpoint on '+uri+':'+line);
        // VS Code's F9 action uses the focused editor. A private test
        // window can be in the background even with an active tab.
        // Choose one path before acting. Never retry a missed command.
        const focused=api.window.state.focused;
        if (focused) {
            await cmd('editor.debug.action.toggleBreakpoint');
        } else if (enabled) {
            api.debug.addBreakpoints([new api.SourceBreakpoint(new api.Location(doc.uri,at.start))]);
        } else {
            api.debug.removeBreakpoints(prior);
        }
        const mode=focused ? 'command' : 'api';
        await until(mode+' breakpoint '+uri+':'+line,()=>here().length===(enabled ? 1 : 0));
        breakpointChecks[mode]++;
    };
    async function dispose() {
        tracker.dispose();
        retired.dispose();
        for (const item of sessions) if (!item.ended) await api.debug.stopDebugging(item.session);
    }
    return {sessions,show,view,capture,last:doc=>capture(doc,undefined,true),finish,selected,toggle,dispose};
};
module.exports.breakpointChecks=breakpointChecks;
