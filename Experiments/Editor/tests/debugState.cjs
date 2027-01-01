// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// node Experiments/Editor/tests/debugState.cjs [path/to/Apps.dll]
// Pass the debug-capable CLI to include real compiled programs and transitions.
const assert = require('node:assert/strict');
const { execFileSync } = require('node:child_process');
const path = require('node:path');
const { createState } = require('../client/debugState');

function entries(state, name, frame = 1) {
    const scope = state.scopes(frame).find(s => s.name === name);
    assert.ok(scope, 'Missing scope ' + name);
    const result = state.variables(scope.variablesReference);
    assert.equal(scope.namedVariables, result.length);
    return result;
}

function values(state, name) {
    return Object.fromEntries(entries(state, name).map(v => [v.name, v.value]));
}

function snapshot(state) {
    return {
        frames: state.frames,
        scopes: state.scopes(1).map(s => [s, state.variables(s.variablesReference)])
    };
}

function checkPrefixes(program, events) {
    for (let i = 0; i < events.length; i++) {
        const state = createState(program, events, i);
        const prefix = createState(program, events.slice(0, i + 1));
        assert.deepEqual(snapshot(state), snapshot(prefix));
        const site = program.sites[events[i].id];
        assert.deepEqual(state.frames.map(f => f.name), [...site.calls].reverse());
        assert.deepEqual(state.frames.map(f => f.line), [site.line, ...site.callLines.slice().reverse()]);
        assert.deepEqual(state.frames.map(f => f.id), site.calls.map((_, i) => i + 1));
        for (const frame of state.frames) {
            assert.equal(frame.source.path, program.path);
            assert.ok(frame.line > 0 && frame.column > 0);
            assert.deepEqual(state.scopes(frame.id), state.scopes(1));
        }
        assert.equal(state.frames[0].column, site.column);
        assert.equal(state.frames[0].endLine, site.endLine);
        assert.equal(state.frames[0].endColumn, site.endColumn);
        const refs = new Set();
        for (const scope of state.scopes(1)) {
            assert.ok(scope.variablesReference > 0 && !refs.has(scope.variablesReference));
            refs.add(scope.variablesReference);
            assert.equal(scope.expensive, false);
            for (const variable of entries(state, scope.name)) {
                assert.equal(typeof variable.value, 'string');
                assert.equal(variable.variablesReference, 0);
            }
        }
        assert.deepEqual(state.scopes(0), []);
        assert.deepEqual(state.variables(0), []);
    }
}

function synthetic() {
    const node = (id, op, extra) => ({ id, op, inputs: [], guards: [], order: [], success: [], ...extra });
    const nodes = [
        node('a', 'read', { resource: 'first' }),
        node('b', 'read', { resource: 'second' }),
        node('c', 'read', { resource: 'first', order: ['a'] }),
        node('twice', 'add', { inputs: ['a', 'a'] }),
        node('sum', 'add', { inputs: ['a', 'b'] }),
        node('guarded', 'fail', { guards: [{ id: 'a', nonzero: true }] }),
        node('serial', 'const', { success: ['guarded'] }),
        node('choice', 'select', { inputs: ['a', 'b', 'twice'] })
    ];
    const site = { function: 'main', calls: ['main'], callLines: [], line: 2, column: 3, endLine: 2, endColumn: 12 };
    const program = { path: '/source/test.msf', graph: { nodes },
        sites: Object.fromEntries(nodes.map(n => [n.id, site])),
        manifest: { inputs: [{ name: 'first', value: 9999999 }] } };
    const e = (kind, id, value = null, error = null) => ({ kind, id, value, error });
    const events = [
        e('start', 'a'), e('start', 'b'), e('ok', 'a', 0), e('skipped', 'guarded'),
        e('start', 'twice'), e('ok', 'twice', 0), e('start', 'choice'), e('ok', 'choice', 0),
        e('publish', 'choice', 0), e('cancel-request', 'b'), e('canceled', 'b'), e('blocked', 'sum')
    ];
    checkPrefixes(program, events);
    assert.deepEqual(createState(program, []).frames, []);
    assert.deepEqual(createState(program, events, -1).frames, []);
    assert.deepEqual(createState(program, events, events.length).frames, []);

    // Reading even one later transition is a bug, regardless of what the UI displays.
    const timeline = events.slice(0, 2);
    Object.defineProperty(timeline, 2, { get() { throw new Error('Read past cursor'); } });
    const early = createState(program, timeline, 1);
    assert.doesNotMatch(JSON.stringify(snapshot(early)), /9999999/);
    assert.deepEqual(values(early, 'Active reads'), { a: 'first · running', b: 'second · running' });
    assert.deepEqual(values(early, 'Finished values'), {});
    const pending = values(early, 'Blocked dependencies');
    assert.match(pending.guarded, /guard a/);
    assert.match(pending.serial, /serial success of guarded/);
    assert.match(pending.c, /resource order after a/);
    assert.match(pending.choice, /input a/);

    const at = i => createState(program, events, i);
    assert.deepEqual(values(at(4), 'Inputs'), { '[0] a': '0', '[1] a': '0' });
    assert.equal(values(at(4), 'Blocked dependencies').serial, undefined);
    assert.deepEqual(values(at(6), 'Inputs'), { '[0] a': '0', '[2] twice': '0' });
    assert.equal(values(at(8), 'Current operation').Value, '0');
    assert.deepEqual(values(at(9), 'Active reads'), { b: 'second · cancel requested' });
    assert.deepEqual(values(at(10), 'Active reads'), {});
    assert.match(values(at(11), 'Current operation').Reason, /input b canceled/);
    assert.equal(entries(at(11), 'Failures and cancellation').length, 2);
    assert.equal(entries(at(11), 'Finished values').length, 3);

    const failed = [e('start', 'a'), e('start', 'b'), e('failed', 'b', null, 'first error'),
        e('blocked', 'sum'), e('failed', 'a', null, 'late error'), e('blocked', 'guarded')];
    const reasons = values(createState(program, failed), 'Blocked dependencies');
    assert.match(reasons.sum, /input b failed/); // late failure cannot rewrite history
    assert.match(reasons.guarded, /guard a failed/);
    assert.match(reasons.serial, /serial predecessor guarded blocked/);
    assert.equal(reasons.c, undefined); // failed attempt still satisfies resource order

    const ignored = createState(program, [...events.slice(0, 10), e('ok', 'b', -7)]);
    assert.equal(values(ignored, 'Finished values').b, '-7');
    assert.deepEqual(values(ignored, 'Active reads'), {});
    assert.equal(entries(ignored, 'Failures and cancellation').length, 1);
    const queued = createState(program, [e('canceled', 'b', null, 'unused before start')]);
    assert.deepEqual(values(queued, 'Active reads'), {});
    assert.equal(entries(queued, 'Failures and cancellation')[0].value, 'unused before start');
}

function compiled(cli) {
    let count = 0;
    function run(name, ...options) {
        const file = path.resolve(__dirname, '../../../examples/apps', name + '.msf');
        const lines = execFileSync('dotnet', [cli, 'debug', file, ...options], {
            encoding: 'utf8', input: 'next\n'.repeat(1024), timeout: 30000
        });
        const [program, ...events] = lines.trim().split(/\r?\n/).map(JSON.parse);
        assert.equal(program.kind, 'program');
        assert.equal(events.at(-1).kind, 'drain');
        checkPrefixes(program, events);
        count += events.length;
        return (kind, occurrence = 0) => {
            const index = events.findIndex(e => e.kind === kind && occurrence-- === 0);
            assert.ok(index >= 0, name + ' missing ' + kind);
            return createState(program, events, index);
        };
    }

    const trip = run('trip');
    const overlap = trip('start', 2);
    assert.deepEqual(overlap.frames.map(f => [f.name, f.line]), [['CarPrice', 19], ['main', 4]]);
    assert.equal(entries(overlap, 'Active reads').length, 3);
    assert.equal(entries(overlap, 'Finished values').length, 0);
    assert.equal(values(trip('drain'), 'Finished values')['main/shown'], '550');

    const division = run('calculator', 'op=4', 'right=0')('failed');
    assert.deepEqual(division.frames.map(f => f.name), ['division', 'multiplicative', 'positiveop', 'calculate', 'main']);
    assert.equal(values(division, 'Current operation').Error, 'division by zero');
    assert.deepEqual(entries(division, 'Inputs').map(v => v.value), ['6', '0']);

    const serial = run('dashboard-serial', '--fail', 'standard')('drain');
    assert.match(values(serial, 'Blocked dependencies')['main/expressCount'], /serial predecessor main\/standardCount failed/);
    assert.equal(entries(serial, 'Failures and cancellation')[0].value, 'injected');

    const quote = run('quote');
    assert.match(values(quote('cancel-request'), 'Active reads')['main/supplierRate'], /cancel requested/);
    assert.deepEqual(values(quote('canceled'), 'Active reads'), {});
    assert.equal(values(quote('drain'), 'Finished values')['main/shown'], '48');
    console.log('Checked ' + count + ' compiled debugger prefixes across four apps.');
}

synthetic();
console.log('Debugger state unit checks passed.');
if (process.argv[2]) compiled(process.argv[2]);
