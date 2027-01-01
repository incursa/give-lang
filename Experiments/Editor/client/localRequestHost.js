// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const path = require('node:path');
const installed = require('./installedTools');
const {randomUUID} = require('node:crypto');
const {spawn} = require('node:child_process');
const {pendingLookup} = require('./localReadTable');
const limit = 32768;

function requireValue(valid, message='Invalid local host response.') {
    if (!valid) throw new Error(message);
}

// One reply per command. Only one exchange may be outstanding. Closing the
// input on any protocol error lets the in-memory host cancel and drain.
function channel(folder, table) {
    // Up to 4,096 events can carry a 210-character qualified read.
    const receive = table ? 2 << 20 : limit;
    const send = table ? 24 << 20 : limit;
    const child = spawn('dotnet',[path.join(folder,'GiveLocalRequests.dll'),'--editor'],
        {cwd:folder,shell:false,windowsHide:true,stdio:['pipe','pipe','ignore']});
    let pending, failed, closing;
    function abort() {
        failed = true;
        if (pending) {
            clearTimeout(pending.timer);
            pending.reject(new Error('Lost the local request channel.'));
            pending = undefined;
        }
        if (!child.stdin.destroyed && !child.stdin.writableEnded) child.stdin.end();
    }
    const done = new Promise(resolve => {
        child.once('close', code => {
            const ok = closing && !failed && !pending && code === 0;
            abort();
            resolve(ok);
        });
    });
    child.on('error',abort);
    child.stdin.on('error',abort);
    child.stdout.on('error',abort);
    child.stdout.setEncoding('utf8');
    child.stdout.on('data', chunk => {
        if (!pending || failed) return abort();
        pending.text += chunk;
        const end = pending.text.indexOf('\n');
        if (pending.text.length > receive) return abort();
        if (end < 0) return;
        if (end !== pending.text.length-1) return abort();
        try {
            const value = JSON.parse(pending.text);
            clearTimeout(pending.timer);
            pending.resolve(value);
            pending = undefined;
        } catch { abort(); }
    });
    return {
        exchange(line) {
            requireValue(!pending && !failed && !closing && Buffer.byteLength(line) <= send && !/[\r\n]/.test(line));
            return new Promise((resolve,reject) => {
                pending = {resolve,reject,text:'',timer:setTimeout(abort,30000)};
                child.stdin.write(line+'\n');
            });
        },
        async end() {
            if (!closing) {
                closing = true;
                if (!failed) child.stdin.end('close\n');
            }
            const timer = setTimeout(() => { abort(); child.kill(); }, 30000);
            try { requireValue(await done, 'Host cleanup could not be confirmed.'); }
            finally { clearTimeout(timer); }
        }
    };
}

function positions(hello, project) {
    const {registration,hashes:fixture} = project;
    const {entry,operations,host,canPublish,sources} = registration;
    const spans = new Map();
    const source = project.doc.getText();
    requireValue(hello.host === host && hello.canPublish === canPublish && hello.entry === entry && hello.stage === 'ready' &&
        hello.package === fixture['application.json'] &&
        Object.keys(hello.hashes).length === Object.keys(fixture).length &&
        Object.entries(fixture).every(([name,value])=>hello.hashes[name]===value) &&
        JSON.stringify(hello.operations) === JSON.stringify(operations) &&
        Array.isArray(hello.sites) && hello.sites.length <= operations.length);
    for (const s of hello.sites) {
        if (!s || typeof s.provider !== 'string') return new Map();
        const index = operations.indexOf(s.provider);
        const key = s.provider+'@'+s.slot;
        if (s.method !== entry || s.file !== sources[0] || index < 0 || !Number.isSafeInteger(s.slot) ||
            s.slot <= 0 || !Number.isSafeInteger(s.start) || s.start < 0 || !Number.isSafeInteger(s.length) ||
            s.length < 1 || s.start + s.length > source.length || spans.has(key)) return new Map();
        const text = source.slice(s.start,s.start+s.length);
        const point = project.doc.positionAt(s.start);
        if (!text.startsWith(s.provider.split('.').pop()+'(') || !text.endsWith(')') ||
            point.line + 1 !== s.line || point.character + 1 !== s.column) return new Map();
        spans.set(key, {uri:project.doc.uri,line:s.line,column:s.column});
    }
    return spans;
}

module.exports = function session(extension, project, {requestId,scenario,input}, ended) {
    const {entry,canPublish,operations,table} = project.registration;
    // Bound the recorded prefix independently of executed work. The same
    // lookup key can be demanded more often than there are rows.
    const maxProviders = table ? 4096 : operations.length;
    const maxCalls = table ? 65536 : operations.length;
    const run = randomUUID();
    let host, opening, closing, sites, snapshot, pending, checking, launched = false;
    async function exchange(command) {
        const message = await host.exchange(command);
        requireValue(!closing && message.run === run && message.requestId === requestId &&
            message.scenario === scenario && message.entry === entry);
        return message;
    }
    async function move(action) {
        requireValue(!closing && host && launched);
        pending = undefined;
        if (action === 'start' || action === 'release') await project.check();
        requireValue(!closing);
        const view = await exchange(action);
        if (table) {
            const reasons = [view.providerError,view.hostLimit,view.giveFailure].filter(x=>x != null);
            requireValue(reasons.length === (view.stage === 'failed' ? 1 : 0) &&
                (view.stage === 'completed' ? typeof view.result === 'string' &&
                    String(Number(view.result) | 0) === view.result : view.result == null));
        }
        requireValue(
            Array.isArray(view.events) && view.events.length <= 4096 &&
            view.events.every(e => e.occurrence === 0 || operations.includes(e.provider)) &&
            Number.isSafeInteger(view.calls) && view.calls >= 0 && view.calls <= maxCalls &&
            (view.truncated || view.calls === view.events.filter(e => e.phase === 'started').length) &&
            view.writes === (canPublish && action === 'release' && view.stage === 'completed' ? 1 : 0));
        if (table && action === 'start') pending = pendingLookup(view,project);
        snapshot = view;
        return view;
    }
    async function open() {
        const folder = await installed(extension, 'GiveLocalRequests.dll');
        await project.check();
        requireValue(!closing);
        host = channel(folder,table);
        const request = {run,requestId,scenario,files:project.files};
        if (table) request.table = {...table,input};
        const ready = await exchange(JSON.stringify(request));
        if (table) requireValue(ready.grantSha256 === table.grantSha256 && ready.input === input &&
            ready.sites?.length === 0 && ready.canPublish === false);
        sites = positions(ready, project);
        return move('start');
    }
    return {
        entry, requestId, canPublish, maxProviders, localTable:Boolean(table),
        get canSwitch() { return pending?.size > 1; },
        start() {
            requireValue(!closing && !launched);
            launched = true;
            return opening = open();
        },
        release: () => move('release'),
        cancel: () => move('cancel'),
        drain: () => move('drain'),
        async location(event) {
            // Match the occurrence in this request. Equal slots in another
            // invocation or an edited project confer no location.
            if (table) {
                const held = pending;
                const site = held?.get(event);
                if (!site || closing) return null;
                try {
                    // The Providers scope requests all peers together. Share an
                    // in-flight check, never a successful result across stops.
                    checking ??= project.check().finally(() => { checking = undefined; });
                    await checking;
                } catch { return null; }
                return !closing && pending === held ? site : null;
            }
            if (!event?.occurrence || closing || !snapshot?.events.some(e =>
                e.occurrence === event.occurrence && e.provider === event.provider &&
                e.slot === event.slot && e.phase === event.phase)) return null;
            try { await project.check(); } catch { return null; }
            return closing ? null : sites.get(event.provider+'@'+event.slot) ?? null;
        },
        close(reason) {
            return closing ??= Promise.resolve().then(async () => {
                project.dispose();
                if (host) await host.end();
                else if (opening) await opening.catch(()=>{});
            }).finally(() => ended(reason));
        }
    };
};
