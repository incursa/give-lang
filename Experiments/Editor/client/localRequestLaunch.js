// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const {randomUUID} = require('node:crypto');
const project = require('./localRequestProject');
const session = require('./localRequestHost');
const LocalRequestDebug = require('./localRequestDebug');
const type = 'give-local-request';

function validateId(text) {
    if (typeof text !== 'string' || !/^[1-9][0-9]{0,18}$/.test(text) ||
        (text.length === 19 && text > '9223372036854775807'))
        return 'Enter a positive decimal ID up to 9223372036854775807 without leading zeros.';
}

async function choose(window, guard, suggested) {
    if (guard.registration.table) return require('./localReadTable').choose(window,guard,suggested);
    const {entry,host,fixedId,scenarios} = guard.registration;
    // A command caller can suggest text to edit. A suggestion cannot
    // authorize either starting a host or releasing a held request.
    if (suggested.length && (fixedId != null || suggested.length !== 1 || validateId(suggested[0])))
        throw new Error('Only a caller-entered request ID may have a positive decimal suggestion.');
    const requestId = fixedId ?? await window.showInputBox({
        title:entry+' · request ID', prompt:'Positive 64-bit decimal ID for this local request',
        value:suggested[0], validateInput:validateId
    });
    if (requestId === undefined) return;
    if (validateId(requestId)) throw new Error(validateId(requestId));
    await guard.check();
    const actions = Object.entries(scenarios).map(([scenario,label]) => ({scenario,label}));
    const choice = await window.showQuickPick([{label:'Cancel'},...actions], {
        title:entry+' · '+requestId+' · '+host, placeHolder:'Start a local request in memory. No network.'
    });
    if (actions.includes(choice)) return Object.freeze({requestId,scenario:choice.scenario});
}

// Only this command can create a launch ticket. It is consumed once before
// the adapter can start the named tool. Each command then follows the active
// VS Code session, even if a different request has the same provider slot.
function register(api, context, client, update, appPaths, running) {
    const pending = new Map(), live = new Map();
    const {commands,debug,window} = api;
    const report = e => { void window.showErrorMessage('Give · '+e.message); };
    const status = message => window.setStatusBarMessage('Give · '+message,6000);
    const active = () => live.get(debug.activeDebugSession?.id);
    let choosing = false, disposed = false;

    function refresh() {
        const current = active();
        const stage = current?.adapter.log?.stage;
        const held = stage === 'held' && !current.adapter.closing;
        const release = held && !current.stale && !current.adapter.log.truncated;
        for (const [name,value] of Object.entries({cancel:held,release,switch:current?.adapter.canSwitch,drain:stage === 'draining'}))
            void commands.executeCommand('setContext','monadsharp.localRequest.'+name,!!value);
    }

    function reset(ticket) {
        if (ticket.finished) return;
        ticket.finished = true;
        if (ticket.capture) pending.delete(ticket.capture);
        if (ticket.id) live.delete(ticket.id);
        ticket.listener?.dispose();
        ticket.guard?.dispose();
        refresh();
    }

    async function launch(...suggested) {
        if (disposed || choosing) throw new Error('Finish choosing the current local request first.');
        choosing = true;
        const ticket = {};
        try {
            const stale = () => {
                ticket.stale = true;
                ticket.adapter?.invalidate();
                refresh();
                status('Project changed. Locations and release withdrawn. You can still cancel or stop.');
            };
            ticket.guard = await project(api,context,client,update,running,appPaths,
                window.activeTextEditor?.document,stale);
            const registration = ticket.guard.registration;
            const request = await choose(window,ticket.guard,suggested);
            if (!request || disposed) return false;
            await ticket.guard.check();
            if (disposed || ticket.stale) return false;
            ticket.request = request;
            ticket.name = registration.entry+(registration.table ? '('+request.input+')' : '')+
                ' · '+request.requestId;
            if ([...live.values()].some(t => t.name === ticket.name))
                throw new Error('Stop the existing session for '+ticket.name+' before starting it again.');
            ticket.capture = randomUUID();
            pending.set(ticket.capture,ticket);
            const ok = await debug.startDebugging(api.workspace.getWorkspaceFolder(ticket.guard.doc.uri),
                {type, name:ticket.name, request:'launch',capture:ticket.capture});
            if (!ok || !ticket.adapter || disposed) {
                await ticket.adapter?.close('stop');
                return false;
            }
            return true;
        } catch (error) {
            await ticket.adapter?.close('stop');
            throw error;
        } finally {
            choosing = false;
            pending.delete(ticket.capture);
            if (!ticket.adapter) reset(ticket);
        }
    }

    function descriptor({id,configuration:config}) {
        const ticket = pending.get(config.capture);
        const allowed = ['type','request','name','capture'];
        if (!ticket || !id || live.has(id) || config.name !== ticket.name || disposed ||
            config.type !== type || config.request !== 'launch' || ticket.stale ||
            Object.keys(config).some(k => !allowed.includes(k) && !k.startsWith('__')))
            throw new Error('Use Give: Debug Local Request on a saved, bound example.');
        pending.delete(ticket.capture);
        ticket.id = id;
        const host = session(context.extensionPath,ticket.guard,ticket.request,()=>reset(ticket));
        ticket.adapter = new LocalRequestDebug(api,host);
        live.set(id,ticket);
        ticket.listener = ticket.adapter.onDidSendMessage(m => {
            if (m.type === 'event' && m.event === 'stopped') refresh();
        });
        return new api.DebugAdapterInlineImplementation(ticket.adapter);
    }

    async function act(action) {
        const ticket = active();
        if (!ticket) throw new Error('Select a local request in the Call Stack first.');
        if (action === 'switch') {
            if (ticket.selecting) return false;
            ticket.selecting = true;
            try {
                return await ticket.adapter.switchLookup(items=>window.showQuickPick(items,{
                    title:ticket.name, placeHolder:'Inspect a pending call. All lookups stay on hold.'
                }),()=>!disposed && !ticket.stale && ticket===active());
            } finally { ticket.selecting = false; }
        }
        if (action === 'release') {
            await ticket.guard.check();
            if (ticket.confirming || ticket.adapter.log?.stage !== 'held')
                throw new Error('This request is not waiting for a lookup.');
            if (ticket.guard.registration.canPublish) {
                ticket.confirming = true;
                try {
                    const approve = 'Allow one in-memory publication';
                    if (await window.showQuickPick(['Cancel',approve], {
                        title:ticket.name, placeHolder:'Release the lookups and allow one write to the local journal'
                    }) !== approve) return false;
                    await ticket.guard.check();
                } finally { ticket.confirming = false; }
            }
        }
        if (ticket !== active()) throw new Error('The selected request changed.');
        const view = await ticket.adapter.control(action);
        status(ticket.name+' · '+(view.stage === 'draining' ? 'Cancellation requested. Use Finish Local Cleanup.' :
            [view.stage,view.result,view.publication && 'journal '+view.publication].filter(Boolean).join(' · ')));
        return view.stage;
    }

    const command = (id,run) => commands.registerCommand('monadsharp.'+id+'LocalRequest', (...args) => run(...args).catch(report));
    context.subscriptions.push(
        debug.registerDebugAdapterDescriptorFactory(type, {createDebugAdapterDescriptor:descriptor}),
        debug.onDidChangeActiveDebugSession(refresh),
        debug.onDidTerminateDebugSession(({id}) => { void live.get(id)?.adapter.close('stop'); }),
        command('switch',()=>act('switch')),
        command('debug',launch), command('cancel',()=>act('cancel')),
        command('drain',()=>act('drain')), command('release',()=>act('release')),
        {dispose() {
            disposed = true;
            for (const ticket of pending.values()) reset(ticket);
            for (const ticket of live.values()) void ticket.adapter.close('dispose');
        }});
}

module.exports = {register};
