// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// Build tests/asyncHost in Release, then run this file with Node. Test-only
// protocol probe, with no editor registration or authenticated source map.
const assert = require('node:assert/strict');
const {spawn} = require('node:child_process');
const {once} = require('node:events');
const {createInterface} = require('node:readline');
const path = require('node:path');
const root = path.resolve(__dirname, '../../..');
const host = path.join(__dirname, 'asyncHost/bin/Release/net10.0/AsyncHost.dll');

// Simulated DAP has only a log snapshot, no process handle or release channel.
// One logical frame, not an invented call stack. Concurrent providers are peers.
function adapter({events, finished, truncated}) {
    assert.ok(events.length <= 4096);
    let cursor = events.length - 1;
    function inspect() {
        const providers = new Map();
        let status = 'active';
        for (const event of events.slice(0, cursor + 1)) {
            if (event.occurrence) providers.set(event.occurrence, event);
            else if (event.phase === 'cancel-requested') status = event.phase;
            else if (finished && cursor === events.length - 1) status = event.phase;
        }
        return {status: truncated ? 'incomplete' : status, providers};
    }
    return ({command}) => {
        const {status, providers} = inspect();
        switch (command) {
            case 'stackTrace':
                return {stackFrames: [{id:1, name:'Fulfillment.Api.Submit · ' + status, line:0, column:0}]};
            case 'scopes':
                return {scopes: [{name:truncated ? 'Recorded prefix' : 'Provider observations',
                    variablesReference:1, expensive:false}]};
            case 'variables':
                return {variables: [...providers.values()].map(({occurrence, provider, slot, phase}) => ({
                    name:`#${occurrence} ${provider} · slot ${slot} (unmapped)`,
                    value:truncated ? 'last recorded: ' + phase : phase === 'pending' ? waiting : phase,
                    variablesReference:0
                }))};
            case 'next':
            case 'stepBack': {
                const target = cursor + (command === 'next' ? 1 : -1);
                if (!finished || truncated || target < 0 || target >= events.length) return null;
                cursor = target;
                return {};
            }
            default: return null;
        }
    };
}

const waiting = 'pending (awaiting provider)';
function view(dap) {
    const [frame] = dap({command:'stackTrace', arguments:{threadId:1}}).stackFrames;
    assert.equal('source' in frame, false);
    const [scope] = dap({command:'scopes', arguments:{frameId:frame.id}}).scopes;
    const {variables} = dap({command:'variables', arguments:{variablesReference:scope.variablesReference}});
    return [frame.name, ...variables.map(v => [v.name, v.value])];
}

async function exercise(mode, scenario) {
    const child = spawn('dotnet', [host, mode, scenario], {cwd:root, stdio:['pipe','pipe','inherit']});
    const closed = once(child, 'close');
    const lines = createInterface({input:child.stdout})[Symbol.asyncIterator]();
    const capped = scenario === 'cap';
    const stopped = scenario === 'cancel' || scenario === 'late-fault';
    const next = async () => {
        const line = await lines.next();
        assert.equal(line.done, false, 'host stopped early');
        return JSON.parse(line.value);
    };
    const checkpoints = [];
    let prefix = [];
    async function pause(status, stock, price, done = false) {
        if (prefix.length) child.stdin.write('advance\n');
        const before = await next();
        const {snapshot, calls, writes} = before;
        assert.deepEqual([writes, calls], done && !stopped ? [1,3] : [0,2]);
        assert.equal(snapshot.finished, done);
        assert.equal(snapshot.truncated, capped);
        assert.deepEqual(snapshot.events.slice(0, prefix.length), prefix);
        prefix = snapshot.events;
        for (const e of prefix) assert.deepEqual(Object.keys(e).sort(), ['occurrence','phase','provider','slot']);
        const dap = adapter(snapshot);
        const expected = ['Fulfillment.Api.Submit · ' + status,
            ['#1 host.Fulfillment.Api.Available · slot 4 (unmapped)', stock]];
        if (!capped) expected.push(['#2 host.Fulfillment.Api.UnitPrice · slot 6 (unmapped)', price]);
        if (writes && !capped) expected.push(['#3 host.Fulfillment.Api.Publish · slot 22 (unmapped)', 'settled']);
        assert.deepEqual(view(dap), expected);
        for (const command of ['source','restart','continue']) assert.equal(dap({command}), null);
        if (!done || capped) {
            assert.equal(dap({command:'next'}), null);
            assert.equal(dap({command:'stepBack'}), null);
        } else {
            // Walk the complete log back to the two held reads, then forward.
            const history = [view(dap)];
            while (history.length < prefix.length) {
                assert.ok(dap({command:'stepBack'}));
                history.push(view(dap));
            }
            assert.equal(dap({command:'stepBack'}), null);
            // A late price result or fault is visible before request cancellation is final.
            if (stopped) assert.deepEqual(history[1], ['Fulfillment.Api.Submit · cancel-requested', ...expected.slice(1)]);
            history.reverse();
            for (const [i, old] of checkpoints) assert.deepEqual(history[i], old);
            for (const state of history.slice(1)) {
                assert.ok(dap({command:'next'}));
                assert.deepEqual(view(dap), state);
            }
            assert.equal(dap({command:'next'}), null);
        }
        child.stdin.write('inspect\n');
        assert.deepEqual(await next(), before, 'inspection changed live calls, writes or evidence');
        checkpoints.push([prefix.length - 1, expected]);
    }
    try {
        await pause(capped ? 'incomplete' : 'active', capped ? 'last recorded: pending' : waiting, waiting);
        if (stopped) {
            await pause('cancel-requested', waiting, waiting);
            await pause('cancel-requested', 'canceled', waiting);
            await pause('canceled', 'canceled', scenario === 'cancel' ? 'settled' : 'failed', true);
        } else {
            await pause(capped ? 'incomplete' : 'completed', capped ? 'last recorded: pending' : 'settled', 'settled', true);
        }
        child.stdin.end('advance\n');
        assert.deepEqual(await closed, [0, null]);
    } finally {
        if (child.exitCode === null) child.kill();
    }
}

(async () => {
    for (const mode of ['checked','prepared'])
        for (const scenario of ['cancel','late-fault','success','cap']) await exercise(mode, scenario);
    console.log('Fulfillment held snapshot and simulated DAP replay passed (8 requests)');
})().catch(error => { console.error(error); process.exitCode = 1; });
