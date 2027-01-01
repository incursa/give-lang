// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// node Experiments/Editor/tests/dataTrace.cjs [Monad.Data.dll [Monad.LanguageServer.dll]]
const assert = require('node:assert/strict');
const { setup } = require('../client/dataTrace');

const view = 'monadsharp.dataTrace';
const source = [
    'text main(text source) {',
    '  var remote = ReadText(input.rate);',
    '  var n = ParseInt(source); /* 🌈 */ var first = Quote(n, remote); var second = Quote(n, remote);',
    '  return second;',
    '}',
    'text Quote(int n, text remote) {',
    '  if (n < 10) { return FormatInt(n); } else { return remote; }',
    '}'
].join('\r\n');

function span(text, last = false) {
    const start = last ? source.lastIndexOf(text) : source.indexOf(text);
    assert.ok(start >= 0);
    return { start, length: text.length, end: start + text.length };
}

const call = span('Quote(n, remote)', true);
const node = (id, op, kind, inputs, fragment, options) => ({
    id, op, kind, inputs, guards: [], after: [], callSites: [], span: span(fragment), ...options
});
const graph = { result: 6, nodes: [
    node(1, 'ReadText', 'text', [], 'ReadText(input.rate)', { resource: 'rate' }),
    node(2, 'ParseInt', 'int', [0], 'ParseInt(source)'),
    node(3, 'Const', 'int', [], '10', { literal: 10, callSites: [call] }),
    node(4, 'Less', 'int', [2, 3], 'n < 10', { callSites: [call] }),
    node(5, 'FormatInt', 'text', [2], 'FormatInt(n)', { guards: [4], callSites: [call] }),
    node(6, 'Select', 'text', [4, 5, 1], 'if (n < 10)', { callSites: [call] })
] };
const events = [
    ['input', 0, '4', 1], ['start', 1, null, 1], ['start', 2, null, 1], ['ok', 2, '4', 2],
    ['start', 3, null, 1], ['ok', 3, '10', 2], ['start', 4, null, 2], ['ok', 4, '1', 3],
    ['start', 5, null, 2], ['ok', 5, '4', 3], ['start', 6, null, 2], ['ok', 6, '4', 3],
    ['publish', 6, '4', 1], ['cancel-request', 1, null, 0], ['failed', 1, null, 0, 'late provider failure'],
    ['drain', 6, null, 0]
].map(([kind, id, preview, live, error], index) => ({ index, kind, id, preview, live, error }));
const report = { events, success: false, peakLive: 3, result: '4' };

function document(text = source) {
    const starts = [0, ...Array.from(text.matchAll(/\r\n|[\n\r]/g), m => m.index + m[0].length)];
    return {
        uri: { toString: () => 'untitled:input' }, version: 1, isDirty: false, isClosed: false, getText: () => text,
        positionAt(i) {
            const line = starts.findLastIndex(start => start <= i);
            return { line, character: i - starts[line] };
        },
        offsetAt({ line, character }) {
            return starts[line] + character;
        }
    };
}

function host(text) {
    const ctx = { subscriptions: [] };
    const commands = new Map();
    const flags = {};
    const calls = [];
    const doc = document(text);
    const editor = { document: doc, revealRange(selection) {
        assert.equal(selection, this.selection);
        calls.push([doc.offsetAt(selection.start), doc.offsetAt(selection.end)]);
    } };
    const mock = { doc, calls, flags, editor };
    const disposable = { dispose() {} };
    const api = {
        EventEmitter: class { event() {} fire() {} dispose() {} },
        TreeItem: class { constructor(label, collapsibleState) { Object.assign(this, { label, collapsibleState }); } },
        TreeItemCollapsibleState: { None: 0, Collapsed: 1, Expanded: 2 },
        ThemeIcon: class { constructor(id) { this.id = id; } },
        Selection: class { constructor(start, end) { Object.assign(this, { start, end }); } },
        TextEditorRevealType: { InCenterIfOutsideViewport: 1 },
        window: {
            showQuickPick: items => mock.pick(items),
            registerTreeDataProvider(id, provider) {
                assert.equal(id, view);
                mock.provider = provider;
                return disposable;
            },
            async showTextDocument(actual, options) {
                assert.equal(options.preserveFocus, true);
                assert.equal(actual, doc);
                if (mock.beforeOpen) await mock.beforeOpen();
                return editor;
            }
        },
        commands: {
            registerCommand(id, handler) {
                assert.ok(!commands.has(id));
                commands.set(id, handler);
                return { dispose() { commands.delete(id); } };
            },
            async executeCommand(command, ...args) {
                if (command === 'setContext') flags[args[0]] = args[1];
                else if (command === view + '.focus') mock.focused = true;
                else return commands.get(command)(...args);
            }
        },
        workspace: {
            onDidChangeTextDocument(fn) { mock.change = fn; return disposable; },
            onDidCloseTextDocument(fn) { mock.close = fn; return disposable; }
        }
    };
    const trace = setup(api, ctx);
    mock.show = (g = graph, r = report, details) => trace.show(doc, g, r, details);
    mock.explain = (sendRequest, active = doc.positionAt(call.start)) => {
        editor.selection = { active };
        return trace.explain(editor, { sendRequest });
    };
    mock.run = (name, ...args) => api.commands.executeCommand(view + '.' + name, ...args);
    mock.items = label => {
        const rows = mock.provider.getChildren();
        const group = rows.find(row => row.label === label);
        if (label && !group) return [];
        return (label ? mock.provider.getChildren(group) : rows).map(row => mock.provider.getTreeItem(row));
    };
    mock.click = item => api.commands.executeCommand(item.command.command, ...item.command.arguments);
    mock.text = () => {
        const result = [];
        function visit(row) {
            const item = mock.provider.getTreeItem(row);
            result.push([item.label, item.description, item.tooltip].join(' '));
            mock.provider.getChildren(row).forEach(visit);
        }
        mock.provider.getChildren().forEach(visit);
        return result.join('\n');
    };
    mock.dispose = () => {
        ctx.subscriptions.forEach(d => d.dispose());
        assert.equal(commands.size, 0);
    };
    return mock;
}

async function navigation() {
    const h = host();
    await h.run('back');
    await h.show(graph, report, { demand: 'future-policy' });
    assert.equal(h.items().find(row => row.label === 'Demand').description, 'unknown');
    await h.show();
    assert.equal(h.items().find(row => row.label === 'Demand').description, 'unknown');
    const opened = h.calls.length;
    await Promise.all([h.run('back'), h.run('forward')]);
    assert.equal(h.calls.length, opened + 1);
    assert.equal(h.focused, true);
    assert.equal(h.flags[view + '.active'], true);
    assert.equal(h.flags[view + '.canForward'], false);
    assert.equal(h.flags[view + '.canBack'], true);
    assert.match(h.text(), /Failed .*0 live .*peak 3/);
    assert.match(h.text(), /Published .*Select .*publish .*4/);
    assert.match(h.text(), /late provider failure/);
    assert.deepEqual(h.calls.at(-1), [graph.nodes[5].span.start, graph.nodes[5].span.end]);
    assert.deepEqual(h.items('Dependencies').map(i => i.label.split(' · ')[0]),
        ['Condition', 'Chosen value', 'Ignored value']);
    await h.click(h.items('Call sites')[0]);
    assert.deepEqual(h.calls.at(-1), [call.start, call.end]);
    await h.run('forward');
    assert.deepEqual(h.calls.at(-1), [call.start, call.end]);
    await h.run('back');
    assert.match(h.text(), /Current .*ReadText\(input.rate\).*failed/);
    await h.run('back');
    assert.doesNotMatch(h.text(), /late provider failure/);
    assert.match(h.items('In progress')[0].description, /cancel-request/);
    await h.run('back');
    assert.match(h.items('In progress')[0].description, /start/);
    assert.doesNotMatch(h.text(), /cancel-request|late provider failure/);
    await h.click(h.items('Dependencies')[1]);
    assert.match(h.text(), /Current .*FormatInt .*ok/);
    assert.match(h.text(), /Guard ≠ 0/);
    await h.click(h.items('Recorded events')[0]);
    assert.equal(h.flags[view + '.canBack'], false);
    assert.equal(h.flags[view + '.canForward'], true);
    assert.doesNotMatch(h.text(), /late provider failure|Published|peak 3/);
    const count = h.calls.length;
    await h.run('back');
    assert.equal(h.calls.length, count);
    await h.run('forward');
    assert.deepEqual(h.calls.at(-1), [graph.nodes[0].span.start, graph.nodes[0].span.end]);
    await h.click(h.items('Recorded events').at(-1));
    assert.match(h.text(), /late provider failure/);
    h.dispose();
}

async function bounded() {
    const h = host();
    const long = 'x'.repeat(98) + '🌈' + 'UNBOUNDED';
    const sourceOnly = { nodes: [], result: 0 };
    const direct = { result: 'SECRET RESULT', success: true, peakLive: 1,
        events: ['input', 'publish', 'drain'].map((kind, index) =>
            ({ kind, index, live: index === 2 ? 0 : 1, id: 0, preview: long })) };
    await h.show(sourceOnly, direct);
    assert.match(h.text(), /Completed .*peak 1/);
    assert.doesNotMatch(h.text(), /UNBOUNDED|SECRET RESULT|[\ud800-\udfff]/u);
    assert.equal(h.calls.length, 0);
    const negative = structuredClone(graph);
    negative.nodes[4].guards = [-4];
    negative.nodes[4].after = [1];
    const previews = structuredClone(report);
    previews.events[7].preview = '0';
    previews.events[14].error = 'failure\n' + long;
    await h.show(negative, previews);
    assert.match(h.items('Dependencies')[1].label, /Chosen value .*ReadText/);
    assert.doesNotMatch(h.text(), /UNBOUNDED|failure\n/);
    await h.click(h.items('Recorded events')[9]);
    assert.match(h.text(), /Guard = 0/);
    assert.match(h.text(), /Prior success/);
    const binary = structuredClone(graph);
    binary.nodes[4].kind = 'bytes';
    previews.events[9].preview = 'not a byte count';
    await h.show(binary, previews);
    assert.doesNotMatch(h.text(), /not a byte count/);
    previews.events[9].preview = '5 bytes';
    await h.show(binary, previews);
    assert.match(h.text(), /5 bytes/);
    h.dispose();
}

async function stale() {
    const h = host();
    await h.show();
    const old = h.items('Recorded events')[1];
    const retired = h.provider.getChildren().find(r => r.label === 'Recorded events').children[1];
    await h.show();
    const count = h.calls.length;
    await h.click(old);
    await h.click(h.provider.getTreeItem(retired));
    assert.equal(h.calls.length, count);
    h.change({ document: document() });
    assert.match(h.text(), /late provider failure/);
    // A newer recording wins even when the earlier navigation resolves last.
    h.beforeOpen = async () => {
        h.beforeOpen = undefined;
        await h.show();
    };
    await h.run('back');
    assert.equal(h.calls.length, count + 1);
    assert.match(h.items()[0].label, /Failed/);
    h.beforeOpen = () => { ++h.doc.version; h.change({ document: h.doc }); };
    await h.run('back');
    assert.equal(h.calls.length, count + 1);
    assert.equal(h.flags[view + '.canBack'], false);
    assert.doesNotMatch(h.text(), /late provider failure/);
    h.beforeOpen = undefined;
    h.doc.isDirty = true;
    assert.throws(() => h.show(), /Save/);
    h.doc.isDirty = false;
    await h.show();
    h.beforeOpen = () => {
        h.doc.isClosed = true;
        h.close(h.doc);
        throw new Error('Closed during navigation');
    };
    await h.run('back');
    assert.equal(h.calls.length, count + 2);
    assert.match(h.text(), /closed/);
    h.doc.isClosed = false;
    const invalid = structuredClone(graph);
    invalid.nodes[0].span = { start: source.length, length: 1 };
    assert.throws(() => h.show(invalid), /span/);
    invalid.nodes[0].span = { start: source.indexOf('🌈') + 1, length: 1 };
    assert.throws(() => h.show(invalid), /span/);
    h.dispose();
}

async function explanations() {
    const h = host();
    const details = { demand: 'prefetch', explanations: events.map(({ index, id }) => ({
        index, id, reason: 'Reason for #' + index, dependencies: index === 15 ? [1, 6] : []
    })) };
    await h.show(graph, report, details);
    assert.match(h.text(), /prefetch/);
    assert.match(h.text(), /Reason for #15/);
    assert.deepEqual(h.items('Event dependencies').map(row => row.label), ['$1 ReadText(input.rate)', '$6 Select']);
    assert.equal(h.items('Graph dependencies').length, 3);
    await h.click(h.items('Event dependencies')[0]);
    assert.deepEqual(h.calls.at(-1), [graph.nodes[0].span.start, graph.nodes[0].span.end]);
    assert.match(h.text(), /Reason for #14/);
    assert.doesNotMatch(h.text(), /Reason for #15/);
    await h.run('back');
    assert.match(h.text(), /Reason for #13/);
    assert.doesNotMatch(h.text(), /late provider failure/);
    for (const change of [{ index: 4 }, { id: 12 }, { dependencies: [-1] }, { dependencies: [99] }]) {
        const bad = structuredClone(details);
        Object.assign(bad.explanations[0], change);
        assert.throws(() => h.show(graph, report, bad), /explanation/);
    }
    assert.throws(() => h.show(graph, report, { explanations: [] }), /explanation/);
    h.dispose();
}

async function staticData() {
    const h = host();
    h.doc.isDirty = true; // An unsaved but version-matched editor snapshot is valid for static analysis.
    const input = { id: 0, op: 'Source', kind: 'text', span: span('source'), dependencies: [],
        demand: 'required', reason: 'Source text' };
    const nodes = graph.nodes.map(node => ({ ...node, demand: node.id === 1 ? 'possible' : 'required',
        reason: 'Static reason for $' + node.id, dependencies: node.inputs.map(id => ({ id, role: 'input', required: true })) }));
    nodes[4].settlementRequired = true;
    nodes[4].demand = 'possible';
    nodes[5].dependencies = [
        { id: 4, role: 'condition', required: true }, { id: 5, role: 'then', required: false },
        { id: 1, role: 'else', required: false }
    ];
    nodes[4].dependencies.push({ id: 4, role: 'guardTrue', required: true }, { id: 1, role: 'after', required: true });
    const response = { uri: h.doc.uri.toString(), version: 1, profile: 'data', complete: true, input,
        graph: { nodes, result: 6 }, matches: [] };
    const send = (method, params) => {
        assert.equal(method, 'monadsharp/explainData');
        assert.deepEqual(params, { textDocument: { uri: response.uri, version: 1 }, position: h.doc.positionAt(call.start) });
        return response;
    };
    const future = { ...nodes[5], demand: 'future', dependencies: [{ id: 4, role: 'condition' }] };
    await h.explain(() => ({ ...response, graph: { nodes: [...nodes.slice(0, 5), future], result: 6 } }));
    assert.match(h.items()[1].description, /unknown/);
    assert.match(h.items('Dependencies')[0].description, /unknown/);
    const getText = h.doc.getText;
    h.beforeOpen = () => { h.doc.getText = () => source + ' '; h.change({ document: h.doc }); };
    await assert.rejects(h.explain(send), /changed/);
    assert.match(h.text(), /Explain again/);
    h.beforeOpen = undefined;
    h.doc.getText = getText;
    const initial = await h.explain(send);
    h.change({ document: h.doc }); // A dirty-state notification without an edit keeps the snapshot.
    assert.equal(initial.selected, 6);
    assert.match(h.text(), /Static reason for \$6/);
    assert.doesNotMatch(h.text(), /Recorded events|Published|live · peak/);
    assert.equal(h.flags[view + '.canBack'], false);
    assert.equal(h.flags[view + '.canForward'], false);
    assert.deepEqual(h.items('Dependencies').map(i => i.label.split(' · ')[0]), ['Condition', 'If nonzero', 'If zero']);
    await h.click(h.items('Dependencies')[2]);
    assert.match(h.text(), /Current .*ReadText.*possible/);
    assert.equal(h.calls.at(-1)[0], graph.nodes[0].span.start);
    await h.click(h.items('Slots')[2]);
    await h.click(h.items('Dependencies')[0]);
    assert.deepEqual(h.calls.at(-1), [input.span.start, input.span.end]);
    await h.run('forward');
    assert.match(h.text(), /Source text/);
    response.matches = [5, 6];
    h.pick = choices => {
        assert.deepEqual(choices.map(c => c.id), [5, 6]);
        assert.match(choices[0].detail, /L3:.* → L7:/);
        return choices[0];
    };
    assert.equal((await h.explain(send)).selected, 5);
    assert.match(h.text(), /Guard ≠ 0/);
    assert.match(h.text(), /possible · must settle/);
    assert.match(h.text(), /Prior success or skip/);
    await h.click(h.items('Call sites')[0]);
    assert.deepEqual(h.calls.at(-1), [call.start, call.end]);
    h.pick = () => undefined;
    assert.equal(await h.explain(send), undefined);
    assert.match(h.text(), /Static reason for \$5/);
    await assert.rejects(h.explain(() => ({ ...response, matches: [99] })), /Invalid data slot/);
    await assert.rejects(h.explain(() => ({ ...response, version: 0 })), /changed/);
    await assert.rejects(h.explain(() => ({ ...response, uri: 'untitled:another' })), /changed/);
    await assert.rejects(h.explain(() => ({ ...response, complete: false, graph: null,
        diagnostics: [{ message: 'Missing operand' }] })), /Missing operand/);
    h.pick = choices => { ++h.doc.version; h.change({ document: h.doc }); return choices[0]; };
    await assert.rejects(h.explain(send), /changed/);
    assert.match(h.text(), /Explain again/);
    const pending = h.explain(async () => {
        h.doc.isDirty = false;
        await h.show();
        return response;
    });
    assert.equal(await pending, undefined);
    assert.match(h.text(), /late provider failure/);
    h.dispose();
}

async function compiled(dll) {
    const path = require('node:path');
    const { spawnSync } = require('node:child_process');
    let visited = 0;
    for (const [name, input, result, flags] of [
        ['quote', '4', '48', ['--delay', '900', '--demand', 'prefetch']],
        ['quote', '4', '48', []],
        ['quote', '4', '48', ['--delay', '1', '--demand', 'eager']],
        ['quote', '10', '140', ['--delay', '1']],
        ['quote', '10', null, ['--delay', '1', '--fail']],
        ['serial', '4', '48', ['--delay', '1']],
        ['inventory', ' Red \n\nRed\nBlue\n', '2', []],
        ['hex', '🌈', '4\nf09f8c88', []]
    ]) {
        const file = path.resolve(__dirname, '../../Data/examples', name + '.msf');
        const run = spawnSync('dotnet', [dll, 'inspect', file, ...flags], { input, encoding: 'utf8', timeout: 15000 });
        assert.equal(run.status, result == null ? 2 : 0, run.stderr || run.error?.message);
        const { source, graph, report, demand, explanations } = JSON.parse(run.stdout);
        assert.equal(report.result, result);
        assert.equal(demand, flags.includes('--demand') ? flags[flags.indexOf('--demand') + 1] : 'deferred');
        const h = host(source);
        await h.show(graph, report, { demand, explanations });
        assert.equal(h.items().find(row => row.label === 'Demand').description, demand);
        assert.ok(h.items()[0].description.endsWith('peak ' + report.peakLive));
        if (!report.success) assert.match(h.text(), /Read failed/);
        if (demand === 'prefetch') assert.match(h.text(), /cancel-request/);
        if (name === 'quote' && input === '4' && demand !== 'prefetch') {
            const read = graph.nodes.find(n => n.op === 'ReadText');
            const started = report.events.some(e => e.kind === 'start' && e.id === read.id);
            assert.equal(started, demand === 'eager');
        }
        if (name === 'hex') assert.match(h.text(), /4 bytes/);
        for (let i = report.events.length - 1; i >= 0; --i) {
            const e = report.events[i];
            assert.ok(h.items()[0].description.startsWith(e.live + ' live'));
            assert.ok(h.items()[1].description.includes(e.kind));
            assert.ok(h.items().some(row => row.label === explanations[i].reason));
            assert.equal(h.items('Event dependencies').length, explanations[i].dependencies.length);
            if (e.id) {
                const slot = graph.nodes[e.id - 1];
                assert.deepEqual(h.calls.at(-1), [slot.span.start, slot.span.end]);
                for (const [j, item] of h.items('Call sites').entries()) {
                    await h.click(h.items('Call sites')[j]);
                    const call = slot.callSites[j];
                    assert.deepEqual(h.calls.at(-1), [call.start, call.end], item.description);
                    assert.equal(source.slice(call.start, call.end), 'Quote(units, remote)');
                }
            }
            ++visited;
            await h.run('back');
        }
        h.dispose();
    }
    console.log('PASS eight compiled recordings, ' + visited + ' event prefixes');
}

async function languageServer(dll) {
    const path = require('node:path');
    const { spawn } = require('node:child_process');
    const { once } = require('node:events');
    const rpc = require(require.resolve('vscode-jsonrpc/node', { paths: [path.join(__dirname, '../client')] }));
    const child = spawn('dotnet', [dll], { stdio: ['pipe', 'pipe', 'inherit'] });
    const exit = once(child, 'exit');
    const connection = rpc.createMessageConnection(new rpc.StreamMessageReader(child.stdout),
        new rpc.StreamMessageWriter(child.stdin));
    connection.listen();
    try {
        await connection.sendRequest('initialize', { capabilities: {} });
        await connection.sendNotification('initialized', {});
        for (const [name, demand] of [['quote', 'possible'], ['serial', 'required']]) {
            const file = path.join(__dirname, '../../Data/examples', name + '.msf');
            const text = '/* 🌈 */\r\n' + require('node:fs').readFileSync(file, 'utf8');
            const h = host(text);
            const { doc } = h;
            doc.isDirty = true;
            const uri = doc.uri.toString();
            await connection.sendNotification('textDocument/didOpen', {
                textDocument: { uri, languageId: 'monadsharp', version: doc.version, text }
            });
            const explainAt = pos => h.explain((method, args) => connection.sendRequest(method, args),
                doc.positionAt(text.indexOf(pos) + 1));
            const result = await explainAt('ReadText');
            assert.equal(result.selected, 1);
            assert.equal(result.graph.nodes[0].demand, demand);
            assert.equal(text.slice(...h.calls.at(-1)), 'ReadText(input.rate)');
            assert.ok(h.text().includes(result.graph.nodes[0].reason));
            h.pick = choices => {
                assert.ok(choices.length > 1);
                return choices.find(c => c.label.endsWith(' Select'));
            };
            const choice = await explainAt('Quote(');
            assert.equal(choice.graph.nodes[choice.selected - 1].op, 'Select');
            await h.click(h.items('Call sites')[0]);
            assert.equal(text.slice(...h.calls.at(-1)), 'Quote(units, remote)');
            await h.click(h.items('Dependencies').find(item => item.label.startsWith('Condition')));
            assert.equal(text.slice(...h.calls.at(-1)), 'units < 10');
            assert.equal((await explainAt('source)')).selected, 0);
            assert.equal(text.slice(...h.calls.at(-1)), 'source');
            await connection.sendNotification('textDocument/didClose', { textDocument: { uri } });
            h.dispose();
        }
        await connection.sendRequest('shutdown');
        await connection.sendNotification('exit');
        assert.equal((await exit)[0], 0);
        console.log('PASS static language server explanations for unsaved quote and serial snapshots');
    } finally {
        connection.dispose();
        if (child.exitCode == null) child.kill();
    }
}

(async () => {
    await navigation();
    await bounded();
    await stale();
    await explanations();
    await staticData();
    if (process.argv[2]) await compiled(process.argv[2]);
    if (process.argv[3]) await languageServer(process.argv[3]);
    console.log('PASS data trace, runtime reasons, static dependencies, source navigation, preview bounds and stale documents');
})().catch(e => { console.error(e); process.exitCode = 1; });
