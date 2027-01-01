// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const {randomUUID} = require('node:crypto');
const installed = require('./installedTools');
const {selectHttp} = require('./linkedReplay');
const {HttpAdapter,curl,expired} = require('./httpAdapter');
const host = require('./httpWorker');

const type = 'give-http';
const choose = 'Open the saved caller, bind one library and choose Give: Debug Local HTTP.';
const copy = 'monadsharp.copyGiveHttpRequest';

// Registration is exclusive to the trusted private folder session. The
// command owns the child from compile through shutdown. Only a one-use
// random handle crosses into a VS Code launch configuration.
async function register(api, context, folder) {
    const {debug,window,commands} = api;
    const status = window.createStatusBarItem(api.StatusBarAlignment.Left,20);
    status.command = copy;
    let active;

    function valid(config) {
        return active?.pending && !active.closing && config?.type === type &&
            config.request === 'launch' && config.capture === active.ticket &&
            config.name === active.name && !config.noDebug && !config.__restart &&
            !['preLaunchTask','postDebugTask','serverReadyAction','program','runtimeExecutable','args','env','cwd']
                .some(k=>Object.hasOwn(config,k));
    }
    async function launch() {
        if (active) {
            void window.showWarningMessage('Stop the current Give HTTP session before starting another.');
            return false;
        }
        const doc = window.activeTextEditor?.document;
        if (!doc) { void window.showErrorMessage(choose); return false; }
        const state = active = {ticket:randomUUID()};
        let selection, worker, adapter;
        const retire = reason=>{
            if (active !== state) return;
            active = undefined;
            status.hide();
            if (reason) void window.showWarningMessage('Give HTTP · '+reason);
        };
        const end = state.end = reason=>{
            if (state.closing) return state.closed;
            state.closing = true;
            if (adapter) return state.closed = adapter.finish(reason);
            selection?.dispose();
            return state.closed = Promise.resolve(worker?.close()).then(()=>retire(reason));
        };
        try {
            folder.check();
            selection = selectHttp(api,doc);
            if (!selection.helper || selection.pin) throw new Error(choose);
            selection.attach(()=>{ if (!adapter?.done) void end(expired); });
            const paths = selection.paths();
            if (paths.length !== 2 || await folder.file(doc.uri) !== paths[0].path ||
                await folder.file(selection.helper.uri) !== paths[1].path ||
                await installed(context.extensionPath,host.tool) !== folder.tools)
                throw new Error(choose);
            await selection.check();
            worker = host.start(folder,paths,reason=>void end(reason));
            const map = selection.httpMap(await worker.ready());
            await selection.check();
            state.name = 'Give HTTP · '+map.entry;
            if (state.closing) return false;
            adapter = state.adapter = new HttpAdapter(api,selection,map,worker,state.ticket,url=>{
                status.text = '$(radio-tower) Give HTTP · '+url.slice(7);
                status.tooltip = 'Copy a curl request to '+url+'/run · Stop Debugging closes the server';
                status.show();
            },retire);
            state.pending = true;
            const started = await debug.startDebugging(api.workspace.getWorkspaceFolder(doc.uri),{
                type,request:'launch',name:state.name,capture:state.ticket,internalConsoleOptions:'openOnSessionStart'
            });
            state.pending = false;
            if (!started || !state.session || adapter.done) {
                await end();
                return false;
            }
            return true;
        } catch (error) {
            await end(error.message || choose);
            return false;
        }
    }
    function descriptor(session) {
        if (!session.id || !valid(session.configuration) || !active.adapter.selection.current())
            throw new Error(choose);
        folder.check();
        active.pending = false;
        active.session = session.id;
        return new api.DebugAdapterInlineImplementation(active.adapter);
    }
    async function copyRequest() {
        const adapter = active?.adapter;
        if (!adapter?.url || adapter.done) return;
        try {
            await adapter.check();
            await api.env.clipboard.writeText(curl(adapter.url));
            window.setStatusBarMessage('Copied a POST for 12. Paste into a terminal and change the input to try another number.',6000);
        } catch (error) { void window.showWarningMessage('Give HTTP · '+error.message); }
    }
    const close = ()=>active?.end();
    context.subscriptions.push(status,
        debug.registerDebugConfigurationProvider(type,{
            resolveDebugConfiguration(_workspace,config) {
                return valid(config) ? config : null;
            }
        }),
        debug.registerDebugAdapterDescriptorFactory(type,{createDebugAdapterDescriptor:descriptor}),
        debug.onDidTerminateDebugSession(session=>{ if (session.id === active?.session) void close(); }),
        commands.registerCommand('monadsharp.debugGiveHttp',launch),
        commands.registerCommand(copy,copyRequest),
        {dispose:()=>void close()});
    await commands.executeCommand('setContext','monadsharp.folderSession',true);
    return close;
}

module.exports = {register};
