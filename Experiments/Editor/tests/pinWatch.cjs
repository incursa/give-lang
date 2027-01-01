// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const {createHash} = require('node:crypto');
const fs = require('node:fs/promises');
const os = require('node:os');
const path = require('node:path');
const profiles = require('../client/profile');
const {watchPins} = require('../client/packageRun');

function fixture() {
    const watchers = [];
    const file = fsPath => ({fsPath,scheme:'file'});
    class RelativePattern {
        constructor(base,pattern) {
            assert.equal(pattern,'*');
            this.base = base.fsPath;
        }
    }
    const workspace = {textDocuments:[],createFileSystemWatcher(scope) {
        const events = {};
        const register = kind => callback => {
            events[kind] = callback;
            return {dispose() { delete events[kind]; }};
        };
        const watcher = {scope,events,onDidChange:register('change'),
            onDidCreate:register('create'),onDidDelete:register('delete'),
            dispose() { this.disposed = true; }};
        watchers.push(watcher);
        return watcher;
    }};
    return {Uri:{file},RelativePattern,workspace,watchers};
}

async function test(dir) {
    const api = fixture();
    const body = 'pinned module\n';
    const sha256 = createHash('sha256').update(body).digest('hex');
    const uri = name => api.Uri.file(path.join(dir,name));
    const pins = ['a.json','b.json','other/a.json'].map(name=>({uri:uri(name),sha256}));
    await fs.mkdir(path.join(dir,'other'));
    for (const pin of pins) await fs.writeFile(pin.uri.fsPath,body);
    const seen = [];
    const withdraw = binding => seen.push(binding);
    const disposed = () => {
        for (const watcher of api.watchers) {
            assert(watcher.disposed);
            assert.deepEqual(watcher.events,{});
        }
    };
    await watchPins(api,{pins:[]},withdraw);
    assert.equal(api.watchers.length,0);
    const first = profiles.binding = {pins};
    await watchPins(api,first,withdraw);
    assert.deepEqual(api.watchers.map(w=>w.scope.base),[dir,path.join(dir,'other')]);
    const {change,create,delete:remove} = api.watchers[0].events;
    await change(uri('unrelated.json'));
    await create(pins[0].uri);
    assert.deepEqual(seen,[]);
    await fs.appendFile(pins[0].uri.fsPath,' ');
    // Closing a member or selecting a new profile while the async filesystem
    // check is in flight must not invalidate a subsequent binding.
    const late = change(pins[0].uri);
    profiles.clearPackage();
    await late;
    disposed();
    assert.deepEqual(seen,[]);
    await assert.rejects(watchPins(api,{pins},withdraw),/incorrect module pin/);
    disposed();

    await fs.writeFile(pins[0].uri.fsPath,body);
    const current = {pins};
    await watchPins(api,current,withdraw);
    const events = api.watchers.at(-2).events;
    await fs.unlink(pins[1].uri.fsPath);
    await Promise.all([events.delete(pins[1].uri),events.change(pins[1].uri),remove(pins[1].uri)]);
    assert.equal(seen.length,1);
    assert.equal(seen[0],current);
    disposed();
    await fs.writeFile(pins[1].uri.fsPath,body);
    const next = {pins};
    await watchPins(api,next,withdraw);
    await fs.writeFile(pins[2].uri.fsPath,body+'x');
    await api.watchers.at(-1).events.create(pins[2].uri);
    assert.equal(seen.length,2);
    assert.equal(seen[1],next);
    disposed();
    console.log('PASS selected pin changes, grouping, teardown and replacement during asynchronous validation');
}

(async () => {
    const dir = await fs.mkdtemp(path.join(await fs.realpath(os.tmpdir()),'give-pins-'));
    try { await test(dir); }
    finally { profiles.clearPackage();await fs.rm(dir,{recursive:true,force:true}); }
})().catch(error => { console.error(error);process.exitCode=1; });
