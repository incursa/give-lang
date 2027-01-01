// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// node Experiments/Editor/tests/debugAdapter.cjs [path/to/Apps.dll]
const assert = require('node:assert/strict');
const { EventEmitter } = require('node:events');
const { PassThrough } = require('node:stream');
const { spawn } = require('node:child_process');
const { setImmediate: tick } = require('node:timers/promises');
const path = require('node:path');
const { DebugAdapter } = require('../client/debugAdapter');

const file = path.resolve(__dirname, 'debug sample.msf');
const site = (line, calls = ['main'], callLines = []) =>
    ({ line, column: 3, endLine: line, endColumn: 12, calls, callLines, function: calls.at(-1) });
const node = (id, op, inputs = []) => ({ id, op, inputs, guards: [], order: [], success: [] });
const header = {
    kind: 'program', path: file, source: 'sample π',
    graph: { nodes: [
        { ...node('a', 'read'), resource: 'remote' }, node('b', 'const'),
        node('c', 'add', ['b', 'b']), node('d', 'add', ['a', 'c'])
    ], outputs: { result: 'd' } },
    sites: { a: site(2), b: site(10, ['main', 'helper'], [3]),
        c: site(11, ['main', 'helper'], [3]), d: site(4) },
    manifest: { inputs: [{ name: 'remote', value: 2 }], outputs: {} }
};
const trace = [
    ['start', 'a'], ['start', 'b'], ['ok', 'b', 4], ['start', 'c'], ['ok', 'c', 8],
    ['ok', 'a', 2], ['start', 'd'], ['ok', 'd', 10], ['publish', 'd', 10], ['drain', 'd', 10]
].map(([kind, id, value], ms) => ({ kind, id, value, ms }));

// Fake only the VS Code event transport. Stack frames and all variables use the real state projection.
class Emitter {
    event = listener => { this.listener = listener; return { dispose: () => this.dispose() }; };
    fire(message) { this.listener?.(message); }
    dispose() { this.listener = null; }
}

class Client {
    constructor(launch) {
        this.messages = [];
        this.positions = [];
        this.sequence = 0;
        this.adapter = new DebugAdapter({ EventEmitter: Emitter }, launch, (program, events, index) =>
            this.positions.push(program ? { program, index, event: events[index] } : null));
        this.adapter.onDidSendMessage(message => this.messages.push(message));
    }

    async wait(predicate) {
        const end = Date.now() + 5000;
        while (Date.now() < end) {
            const match = this.messages.find(predicate);
            if (match) return match;
            await new Promise(resolve => setTimeout(resolve, 3));
        }
        assert.fail('Missing DAP message, last responses: ' + JSON.stringify(this.messages.slice(-4)));
    }

    async request(command, args = {}, success = true) {
        const seq = ++this.sequence;
        this.adapter.handleMessage({ seq, type: 'request', command, arguments: args });
        const response = await this.wait(m => m.type === 'response' && m.request_seq === seq);
        assert.equal(response.command, command);
        assert.equal(response.success, success, response.message || command);
        return response.body;
    }

    async start(options = {}, initialize = {}) {
        const caps = await this.request('initialize', initialize);
        assert.ok(caps.supportsConfigurationDoneRequest && caps.supportsStepBack && caps.supportsTerminateRequest);
        await this.request('launch', { program: file, ...options });
        await this.wait(m => m.event === 'initialized');
        assert.equal(this.messages.some(m => m.event === 'stopped'), false);
    }

    async move(command, reason = 'step') {
        const after = this.messages.length;
        await this.request(command, command === 'configurationDone' ? {} : { threadId: 1 });
        const message = await this.wait(m => m.seq > after && m.event === 'stopped');
        assert.equal(message.body.reason, reason);
        assert.equal(message.body.threadId, 1);
        return this.positions.at(-1);
    }

    async breaks(lines, source = file) {
        return (await this.request('setBreakpoints', {
            source: { path: source }, breakpoints: lines.map(line => ({ line }))
        })).breakpoints.map(b => b.verified);
    }

    async end(code) {
        await this.wait(m => m.event === 'terminated');
        this.adapter.dispose();
        assert.equal(this.messages.filter(m => m.event === 'terminated').length, 1);
        assert.equal(this.positions.at(-1), null);
        if (code != null) assert.equal(this.messages.find(m => m.event === 'exited').body.exitCode, code);
        assert.deepEqual(this.messages.map(m => m.seq), this.messages.map((_, i) => i + 1));
        const replies = this.messages.filter(m => m.type === 'response').map(m => m.request_seq);
        assert.deepEqual(replies.sort((a, b) => a - b), Array.from({ length: this.sequence }, (_, i) => i + 1));
    }
}

function fake(automatic = true) {
    const child = Object.assign(new EventEmitter(), {
        stdin: new PassThrough(), stdout: new PassThrough(), stderr: new PassThrough(), commands: [],
        close(code) { this.exitCode = code; this.stdout.end(); this.stderr.end(); this.emit('close', code); },
        kill() { this.close(1); },
        send(data) { this.stdout.write(JSON.stringify(data) + '\r\n'); }
    });
    let index = 0;
    child.stdin.setEncoding('utf8').on('data', command => {
        child.commands.push(command);
        if (command === 'stop\n') return child.close(0);
        if (automatic) setImmediate(() => {
            if (child.exitCode != null) return;
            if (++index < trace.length) child.send(trace[index]);
            else child.close(0);
        });
    });
    const bytes = Buffer.from(JSON.stringify(header) + '\r\n' + JSON.stringify(trace[0]) + '\n');
    const split = bytes.indexOf('π') + 1;
    child.stdout.write(bytes.subarray(0, split));
    child.stdout.write(bytes.subarray(split));
    return child;
}

async function stepping() {
    const child = fake();
    const client = new Client(async args => { assert.equal(args.program, file); return child; });
    await client.start();
    assert.equal(child.commands.length, 0);
    assert.deepEqual(await client.breaks([3, 11, 99]), [true, true, false]);
    assert.deepEqual(await client.breaks([2], file + '.other'), [false]);
    assert.equal((await client.move('configurationDone', 'entry')).index, 0);
    assert.equal((await client.request('threads')).threads.length, 1);
    assert.equal((await client.move('continue', 'breakpoint')).index, 1);
    const stack = await client.request('stackTrace', { threadId: 1 });
    assert.deepEqual(stack.stackFrames.map(f => [f.id, f.line]), [[1, 10], [2, 3]]);
    assert.equal((await client.request('stackTrace', { startFrame: 1, levels: 1 })).stackFrames[0].name, 'main');
    const { scopes } = await client.request('scopes', { frameId: 1 });
    const variables = async name => (await client.request('variables', {
        variablesReference: scopes.find(s => s.name === name).variablesReference
    })).variables;
    assert.match((await variables('Active reads'))[0].value, /remote/);
    assert.deepEqual(await variables('Finished values'), []);
    assert.equal((await client.move('stepIn')).index, 2);
    assert.equal((await variables('Finished values'))[0].value, '4');
    assert.equal((await client.move('stepBack')).index, 1);
    assert.deepEqual(await variables('Finished values'), []);
    assert.equal((await client.move('stepIn')).index, 2);
    const select = 'monadsharp/selectEvent';
    const outputCount = () => client.messages.filter(m => m.event === 'output').length;
    const before = outputCount();
    for (const index of [-1, 3, 1.5, null, '1']) await client.request(select, { index }, false);
    await client.request(select, { index: 0 });
    assert.equal(client.positions.at(-1).index, 0);
    assert.equal(client.messages.at(-1).body.reason, 'step');
    assert.deepEqual(await variables('Finished values'), []);
    await client.request(select, { index: 2 });
    assert.equal((await variables('Finished values'))[0].value, '4');
    assert.equal(outputCount(), before);
    assert.equal(child.commands.length, 2);
    assert.deepEqual(await client.breaks([11]), [true]);
    assert.equal((await client.move('continue', 'breakpoint')).index, 3);
    await client.breaks([3]);
    assert.equal((await client.move('reverseContinue', 'breakpoint')).index, 1);
    assert.equal((await client.move('stepOut')).index, 5);
    assert.equal((await client.move('next')).index, 6);
    assert.equal((await client.move('next')).event.kind, 'drain');
    await client.breaks([11]);
    assert.equal((await client.move('reverseContinue', 'breakpoint')).index, 3);
    assert.equal(child.commands.length, trace.length - 1);
    await client.request('continue');
    await client.end(0);
    assert.deepEqual(child.commands, trace.map(() => 'next\n'));
    assert.equal(client.messages.filter(m => m.event === 'output' && m.body.output.startsWith('publish')).length, 1);
}

async function pause() {
    const child = fake(false);
    const client = new Client(async () => child);
    await client.start({ stopOnEntry: false }, { linesStartAt1: false, columnsStartAt1: false });
    assert.deepEqual(await client.breaks([1, 0]), [true, false]);
    assert.equal((await client.move('configurationDone', 'breakpoint')).index, 0);
    const { stackFrames } = await client.request('stackTrace');
    assert.deepEqual([stackFrames[0].line, stackFrames[0].column, stackFrames[0].endColumn], [1, 2, 11]);
    const { scopes } = await client.request('scopes', { frameId: 1 });
    const variablesReference = scopes[0].variablesReference;
    await client.request('continue');
    assert.deepEqual(await client.request('stackTrace', { threadId: 1 }), { stackFrames: [], totalFrames: 0 });
    assert.deepEqual(await client.request('scopes', { frameId: 1 }), { scopes: [] });
    assert.deepEqual(await client.request('variables', { variablesReference }), { variables: [] });
    await client.request('stackTrace', { threadId: 2 }, false);
    await client.request('next', {}, false);
    await client.request('monadsharp/selectEvent', { index: 0 }, false);
    assert.equal((await client.move('pause', 'pause')).index, 0);
    assert.ok((await client.request('variables', { variablesReference })).variables.length > 0);
    child.send(trace[1]); // One outstanding scheduler response arrived after pause.
    await tick();
    assert.equal((await client.move('stepIn')).index, 1);
    assert.deepEqual(child.commands, ['next\n']);
    await client.request('disconnect');
    await client.end();
    assert.deepEqual(child.commands, ['next\n', 'stop\n']);
}

async function failures() {
    const rejected = new Client(async () => { throw new Error('Build failed'); });
    await rejected.request('initialize');
    await rejected.request('launch', { program: file }, false);
    await rejected.end();

    let release;
    const late = new Client(() => new Promise(resolve => { release = resolve; }));
    await late.request('initialize');
    const pending = late.request('launch', { program: file }, false);
    await late.request('terminate');
    const child = fake();
    release(child);
    await pending;
    await late.end();
    assert.deepEqual(child.commands, ['stop\n']);

    for (const action of ['malformed', 'close', 'error', 'terminate', 'dispose']) {
        const host = fake(false);
        const client = new Client(async () => host);
        await client.start();
        await client.move('configurationDone', 'entry');
        await client.request('unknown', {}, false);
        await client.request('stackTrace', { threadId: 2 }, false);
        if (action === 'close') host.close(2);
        if (action === 'malformed') host.stdout.write('garbage\n');
        if (action === 'error') host.stdin.emit('error', new Error('closed pipe'));
        if (action === 'terminate') await client.request('terminate');
        if (action === 'dispose') client.adapter.dispose();
        await client.end(action === 'close' ? 2 : undefined);
        if (action !== 'close') assert.equal(host.commands.at(-1), 'stop\n');
    }
}

async function real(dll) {
    const program = path.resolve(__dirname, '../../../examples/apps/quote.msf');
    const client = new Client(async args => spawn('dotnet', [dll, 'debug', args.program]));
    try {
        await client.start({ program, stopOnEntry: false });
        assert.deepEqual(await client.breaks([11], program), [true]);
        const where = await client.move('configurationDone', 'breakpoint');
        assert.equal(where.event.kind, 'start');
        const { stackFrames } = await client.request('stackTrace');
        assert.deepEqual(stackFrames.map(f => f.name), ['quote', 'main']);
        assert.equal(stackFrames[1].line, 11);
        const stepped = await client.move('stepIn');
        assert.equal((await client.move('stepBack')).index, where.index);
        assert.deepEqual((await client.move('stepIn')).event, stepped.event);
        const caller = await client.move('stepOut');
        assert.equal(caller.program.sites[caller.event.id].function, 'main');
        await client.request('continue');
        await client.end(0);
        const output = client.messages.filter(m => m.event === 'output').map(m => m.body.output).join('');
        assert.match(output, /publish .* 48\n/);
        assert.match(output, /drain .* 48\n/);
    } finally {
        client.adapter.dispose();
    }
}

(async () => {
    await stepping();
    await pause();
    await failures();
    console.log('PASS inline adapter: stepping, replay, source and caller stops, pause, cleanup and error paths');
    if (process.argv[2]) {
        await real(path.resolve(process.argv[2]));
        console.log('PASS Apps debug: quote caller breakpoint, exact replay, publication and drain');
    }
})().catch(error => { console.error(error); process.exitCode = 1; });
