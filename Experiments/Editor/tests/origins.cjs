// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// node Experiments/Editor/tests/origins.cjs [Apps.dll Bcl.dll]
const assert = require('node:assert/strict');
const { EventEmitter } = require('node:events');
const { PassThrough } = require('node:stream');
const { spawn, execFileSync } = require('node:child_process');
const path = require('node:path');
const fs = require('node:fs');
const { DebugAdapter } = require('../client/debugAdapter');
const { createState, validOrigins } = require('../client/debugState');
const { highlights } = require('../client/debug');
const tree = require('../client/executionTree');

const root = path.resolve(__dirname, '../../..');
const app = path.join(root, 'app.msf');
const core = path.join(root, 'Core.msf');
const generated = path.join(root, 'generated.msf');
const main = 'int main(){ /* 🌈 */ var a=Wrap(1); var b=Wrap(2); return a+b; }';
const wrap = 'int Wrap(int v){return BclByte(v);}';
const library = 'int BclByte(int x){return x+1;}';
const application = ['// calls', main, '', wrap].join('\r\n');
const source = application + '\n\n' + library.replaceAll(' x', ' __bcl_x');
const second = main.lastIndexOf('Wrap') + 1;
const first = main.indexOf('Wrap') + 1;
const column = library.indexOf('x+1') + 1;
const generatedColumn = source.split('\n').at(-1).indexOf('__bcl_x+') + 1;
const span = (path, line, column, width) => ({ path, line, column, endLine: line, endColumn: column + width });
const node = (id, inputs = []) => ({ id, op: inputs.length ? 'add' : 'const', inputs, success: [], order: [], guards: [] });
const callSite = { calls: ['main', 'Wrap', 'BclByte'], callLines: [2, 4], line: 6, column: generatedColumn,
    endLine: 6, endColumn: generatedColumn + 9 };
const calls = c => [span(app, 2, c, 4), span(app, 4, wrap.indexOf('BclByte') + 1, 7), span(core, 1, column, 3)];
const header = {
    kind: 'program', path: generated, source, manifest: { inputs: [] },
    documents: { [generated]: source, [app]: application, [core]: library },
    graph: { nodes: [node('a'), node('b'), node('result', ['a', 'b'])], outputs: { result: 'result' } },
    sites: { a: callSite, b: callSite, result: { calls: ['main'], callLines: [],
        line: 2, column: main.indexOf('a+b') + 1, endLine: 2, endColumn: main.indexOf('a+b') + 4 } },
    origins: { a: calls(first), b: calls(second), result: [span(app, 2, main.indexOf('a+b') + 1, 3)] }
};
const events = ['a', 'b', 'result'].flatMap(id => [{ kind: 'start', id }, { kind: 'ok', id, value: 1 }]);
events.push({ kind: 'publish', id: 'result', value: 1 }, { kind: 'drain', id: 'result', value: 1 });

class Emitter {
    listeners = new Set();
    event = listener => {
        this.listeners.add(listener);
        return { dispose: () => this.listeners.delete(listener) };
    };
    fire(value) { for (const listener of this.listeners) listener(value); }
    dispose() { this.listeners.clear(); }
}

function fakeHost(program) {
    const child = Object.assign(new EventEmitter(), { stdin: new PassThrough(), stdout: new PassThrough(),
        stderr: new PassThrough(), commands: [] });
    let index = 0;
    const send = data => child.stdout.write(JSON.stringify(data) + '\n');
    send(program);
    send(events[0]);
    child.stdin.setEncoding('utf8').on('data', text => {
        child.commands.push(text);
        setImmediate(() => {
            if (text === 'stop\n' || ++index === events.length) child.emit('close', 0);
            else send(events[index]);
        });
    });
    return child;
}

function editor() {
    const changed = new Emitter();
    const noop = () => ({ dispose() {} });
    const docs = Object.entries(header.documents).map(([fsPath, text]) => ({
        uri: { fsPath, scheme: 'file' }, text, getText() { return this.text; }, isDirty: false,
        lineAt(i) { return { range: [i, 0, i, this.text.split('\n')[i].length] }; }
    }));
    const editors = docs.map(document => ({ document, setDecorations(_, ranges) { this.ranges = ranges; } }));
    const session = { id: 'test' };
    const api = {
        EventEmitter: Emitter,
        MarkdownString: class { appendText(value) { return value; } },
        Range: class { constructor(...args) { this.coords = args; } },
        Uri: { file: fsPath => ({ fsPath }) },
        workspace: { textDocuments: docs, onDidChangeTextDocument: changed.event,
            openTextDocument: async uri => docs.find(d => d.uri.fsPath === uri.fsPath) },
        debug: { activeDebugSession: session, onDidChangeActiveDebugSession: noop, onDidTerminateDebugSession: noop },
        window: { visibleTextEditors: editors, createTextEditorDecorationType: noop, onDidChangeVisibleTextEditors: noop,
            registerTreeDataProvider: noop, showTextDocument(doc, options) { api.shown = [doc.uri.fsPath, options.selection.coords]; },
            showErrorMessage: assert.fail },
        commands: { registerCommand(_, select) { api.select = select; return noop(); } }
    };
    api.edit = (file, dirty, text = header.documents[file]) => {
        const document = docs.find(doc => doc.uri.fsPath === file);
        Object.assign(document, { isDirty: dirty, text });
        changed.fire({ document });
    };
    api.ranges = file => editors.find(e => e.document.uri.fsPath === file).ranges.map(r => r.range.coords ?? r.range);
    return api;
}

async function run(file, launch, test, api = { EventEmitter: Emitter }, init = {}) {
    const session = api.debug?.activeDebugSession;
    const context = { subscriptions: [] };
    const marks = session && highlights(api, session);
    const update = session && tree.register(api, context);
    const messages = [];
    let seq = 0;
    const client = {};
    const adapter = new DebugAdapter(api, launch, (program, history, index) => {
        Object.assign(client, { program, history, index });
        marks?.update(program, history, index);
        update?.(session, program, history, index);
    });
    adapter.onDidSendMessage(m => messages.push(m));
    async function wait(from, predicate) {
        const deadline = Date.now() + 8000;
        while (Date.now() < deadline) {
            const m = messages.slice(from).find(predicate);
            if (m) return m;
            await new Promise(resolve => setTimeout(resolve, 2));
        }
        assert.fail(JSON.stringify(messages.slice(-4)));
    }
    async function request(command, args = {}) {
        const start = messages.length;
        const id = ++seq;
        adapter.handleMessage({ seq: id, type: 'request', command, arguments: args });
        const response = await wait(start, m => m.request_seq === id);
        assert.equal(response.success, true, response.message);
        return response.body;
    }
    client.request = request;
    client.breaks = async (path, ...breakpoints) =>
        (await request('setBreakpoints', { source: { path }, breakpoints })).breakpoints.map(b => b.verified);
    client.frames = async () => (await request('stackTrace', { threadId: 1 })).stackFrames;
    client.move = async (command, reason = 'step') => {
        const start = messages.length;
        await request(command);
        const stop = await wait(start, m => m.event === 'stopped' || m.event === 'terminated');
        assert.equal(stop.body.reason, reason, JSON.stringify(stop));
        return client.history[client.index];
    };
    if (session) session.customRequest = request;
    try {
        await request('initialize', init);
        await request('launch', { program: file, stopOnEntry: false });
        await test(client);
    } finally {
        adapter.dispose();
        marks?.dispose();
        for (const item of context.subscriptions) item.dispose();
    }
}

async function synthetic() {
    const api = editor();
    const child = fakeHost(header);
    await run(generated, async () => child, async c => {
        const points = await c.request('breakpointLocations', { source: { path: app }, line: 2 });
        assert.deepEqual(points.breakpoints.map(p => p.column), [first, second, main.indexOf('a+b') + 1]);
        assert.deepEqual(await c.breaks(app, { line: 2, column: second }, { line: 2, column: second - 1 }), [true, false]);
        assert.deepEqual(await c.breaks(generated, { line: 6 }), [true]);
        await c.breaks(generated);
        assert.deepEqual(await c.breaks(core, { line: 6 }), [false]);
        assert.equal((await c.move('configurationDone', 'breakpoint')).id, 'b');
        const frames = await c.frames();
        assert.deepEqual(frames.map(f => [f.source.path, f.line, f.column, f.endColumn]),
            calls(second).reverse().map(p => [p.path, p.line, p.column, p.endColumn]));
        assert.deepEqual(api.ranges(core), [[0, column - 1, 0, column + 2]]);
        assert.ok(api.ranges(app).some(p => p[0] === 1 && p[1] === second - 1 && p[3] === second + 3));
        assert.deepEqual(api.ranges(generated), []);
        const row = tree.rows(c.program, c.history, c.index)[0];
        assert.match(row.description, /Core\.msf:1:/);
        assert.ok(row.tooltip.includes('app.msf:2:' + second));
        const sent = child.commands.length;
        await api.select('test', 0);
        assert.deepEqual(api.shown, [core, [0, column - 1, 0, column + 2]]);
        assert.equal((await c.frames())[2].column, first);
        await c.breaks(app);
        assert.equal((await c.move('next')).id, 'b');
        assert.equal(child.commands.length, sent);
        assert.deepEqual(await c.breaks(core, { line: 1, column }), [true]);
        api.edit(app, true);
        assert.ok((await c.frames()).every(f => f.source.path === generated));
        assert.deepEqual(api.ranges(core), []);
        assert.equal(api.ranges(generated).length, 3);
        assert.deepEqual(await c.breaks(core, { line: 1 }), [false]);
        await api.select('test', 0);
        assert.equal(api.shown[0], generated);
        api.edit(app, false, application + ' ');
        assert.equal((await c.frames())[0].source.path, generated);
        api.edit(app, false);
        assert.equal((await c.frames())[0].source.path, core);
        api.edit(core, true);
        assert.equal((await c.frames())[0].column, generatedColumn);
        api.edit(generated, true);
        assert.equal((await c.frames())[0].source.sourceReference, 1);
        assert.equal((await c.request('source', { sourceReference: 1 })).content, source);
        assert.deepEqual(api.ranges(generated), []);
        api.edit(generated, false);
        api.edit(core, false);
        assert.equal((await c.move('stepOut')).id, 'result');
    }, api);

    for (const program of [header, { ...header, origins: undefined },
        { ...header, origins: { ...header.origins, a: calls(999) } },
        { ...header, documents: { [generated]: source, [app]: application } }]) {
        await run(generated, async () => fakeHost(program), async c => {
            assert.deepEqual(await c.breaks(generated, { line: 5 }), [true]);
            assert.equal((await c.move('configurationDone', 'breakpoint')).id, 'a');
            const leaf = (await c.frames())[0];
            assert.equal(leaf.source.path, program === header ? core : generated);
            assert.equal(leaf.column, (program === header ? column : generatedColumn) - 1);
        }, { EventEmitter: Emitter }, { linesStartAt1: false, columnsStartAt1: false });
    }
    await run(generated, async () => fakeHost(header), async c => {
        await c.breaks(app, { line: 2 });
        assert.equal((await c.move('configurationDone', 'breakpoint')).id, 'a');
        assert.equal((await c.move('continue', 'breakpoint')).id, 'b');
        assert.equal((await c.move('reverseContinue', 'breakpoint')).id, 'a');
    });
    console.log('PASS original spans, same-line calls, generated breakpoints, history, highlights, navigation and stale fallback');
}
async function compiled(apps, bcl) {
    const tmp = path.join(root, 'tmp');
    fs.mkdirSync(tmp, { recursive: true });
    const scratch = fs.mkdtempSync(path.join(tmp, 'editor-origins-'));
    const input = path.join(scratch, 'input.msf');
    let output = path.join(scratch, 'brightness.msf');
    const libraryFile = path.join(root, 'Experiments/Bcl/Core.msf');
    const launch = async () => spawn('dotnet', [apps, 'debug', output, '--record'], { cwd: root });
    const compose = file => execFileSync('dotnet', [bcl, 'build', file, output], { cwd: root, timeout: 10000 });
    const line = 'int main(){var n=4;var m=300; /* 🌈 */ var one=Wrap(n); var two=Wrap(m);return one+two;}';
    const fixture = ['type x(int);', 'int red(){return 1;}', 'int __bcl_red(){return 2;}', 'int __bcl_x(){return 3;}',
        line, 'int Wrap(int v){var packed=BclPackRgb(v,v,v);return packed;} // tail'].join('\r\n');
    try {
        const brightness = path.join(root, 'Experiments/Bcl/sample/brightness.msf');
        compose(brightness);
        await run(output, launch, async c => {
            assert.deepEqual(await c.breaks(brightness, { line: 8, column: 16 }), [true]);
            await c.move('configurationDone', 'breakpoint');
            assert.ok(validOrigins(c.program));
            assert.equal(c.program.graph.nodes.length, 125);
            const frames = await c.frames();
            assert.equal(frames.at(-1).source.path, brightness);
            assert.equal(frames[0].source.path, libraryFile);
            for (const { id } of c.program.graph.nodes) {
                const state = createState(c.program, [{ id, kind: 'start' }]);
                for (let i = 1; i < state.frames.length; ++i) {
                    const frame = state.frames[i];
                    const text = c.program.documents[frame.source.path].split(/\r?\n/)[frame.line - 1];
                    assert.equal(text.slice(frame.column - 1, frame.endColumn - 1), state.frames[i - 1].name);
                }
            }
        });

        fs.writeFileSync(input, fixture);
        fs.writeFileSync(path.join(scratch, 'input.app.json'), JSON.stringify({
            title: 'Origins', description: 'Two calls', inputs: [], outputs: {}
        }));
        output = path.join(scratch, 'generated.msf');
        compose(input);
        await run(output, launch, async c => {
            assert.deepEqual(await c.breaks(input,
                { line: 5, column: line.indexOf('Wrap') + 1 }, { line: 5, column: line.lastIndexOf('Wrap') + 1 }),
                [true, true]);
            await c.move('configurationDone', 'breakpoint');
            assert.equal((await c.frames()).at(-1).column, line.indexOf('Wrap') + 1);
            await c.move('continue', 'breakpoint');
            const frames = await c.frames();
            assert.equal(frames.at(-1).column, line.lastIndexOf('Wrap') + 1);
            assert.equal(frames[0].source.path, libraryFile);
            assert.equal(frames[0].name, 'BclByte');
            assert.deepEqual(await c.breaks(libraryFile, { line: frames[0].line, column: frames[0].column }), [true]);
            await c.breaks(input);
            await c.move('reverseContinue', 'breakpoint');
            assert.equal((await c.frames())[0].source.path, libraryFile);
        });

        fs.appendFileSync(input, ' stale');
        await run(output, launch, async c => {
            assert.deepEqual(await c.breaks(input, { line: 5 }), [false]);
            assert.deepEqual(await c.breaks(output, { line: 5 }), [true]);
            await c.move('configurationDone', 'breakpoint');
            assert.ok((await c.frames()).every(f => f.source.path === output));
        });
        console.log('PASS compiled brightness, renamed BCL, same-line UTF-16 callers, Core breakpoints and stale input');
    } finally {
        fs.rmSync(scratch, { recursive: true, force: true });
    }
}

(async () => {
    await synthetic();
    if (process.argv[2]) await compiled(path.resolve(process.argv[2]), path.resolve(process.argv[3]));
})().catch(e => { console.error(e); process.exitCode = 1; });
