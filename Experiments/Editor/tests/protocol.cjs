// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const { spawn } = require('node:child_process');
const { once } = require('node:events');
const fs = require('node:fs');
const assert = require('node:assert/strict');
const path = require('node:path');
const rpc = require('../client/node_modules/vscode-jsonrpc/node');

function positionOf(text, fragment, delta = 0) {
    const start = text.indexOf(fragment);
    assert.ok(start >= 0, 'Missing ' + fragment);
    const before = text.slice(0, start + delta).split('\n');
    return { line: before.length - 1, character: before.at(-1).length };
}

async function resourceHovers(edit, request) {
    const source = [
        'record Pair { int standard; int total; }',
        'serial int main() {',
        '    var seed = 8;',
        '    var input = Pair(seed, seed);',
        '    var output = Pair(seed, seed);',
        '    var fetched = read(input /*🍎*/.standard /* end */);',
        '    var saved = write(output.total, input.standard);',
        '    var again = write(output.total, output.total);',
        '    var amount = Read(input.standard);',
        '    var legacy = read(standard);',
        '    return amount;',
        '}',
        'int Read(int x) { return x; }'
    ].join('\r\n');
    assert.deepEqual(await edit(source), []);
    const lookup = (method, position) => request('textDocument/' + method, { position });
    const hover = position => lookup('hover', position);
    const definition = position => lookup('definition', position);
    const at = (fragment, delta = 0) => positionOf(source, fragment, delta);

    // A qualified literal and a bound field can have identical spelling in the same call.
    for (const [start, name, expected] of [
        [at('input /*'), 'input', /Host input · input\.standard\nReads the integer/],
        [at('standard /*'), 'standard', /Host input · input\.standard\nReads the integer/],
        [at('output.total, input'), 'output', /Host output · output\.total\nWrites the second argument/],
        [at('total, output'), 'total', /Host output · output\.total\nWrites the second argument/]
    ]) {
        const end = { ...start, character: start.character + name.length };
        const info = await hover({ ...start, character: end.character - 1 });
        assert.equal(info.contents.kind, 'plaintext');
        assert.match(info.contents.value, expected);
        assert.match(info.contents.value, /Inside main · serial/);
        assert.deepEqual(info.range, { start, end });
        assert.equal(await definition(start), null);
    }
    for (const site of [
        at('/*🍎*/', 2), at('.standard /*'), at('/* end */'),
        at('read(standard)', 5), at('read(input'), at('write(output')
    ])
        assert.equal(await hover(site), null);

    for (const [site, field] of [
        [at(', input.standard', ', input.'.length), 'standard'],
        [at(', output.total', ', output.'.length), 'total'],
        [at('Read(input.standard)', 'Read(input.'.length), 'standard']
    ]) {
        assert.match((await hover(site)).contents.value, new RegExp('^Field ' + field + '\\nRead-only field of type int'));
        assert.deepEqual((await definition(site)).range.start, at('int ' + field, 4));
    }
    assert.match((await hover(at(', input.standard', 2))).contents.value, /^Local input/);
    assert.match((await hover(at('main()'))).contents.value, /May read standard[\s\S]*May write total/);

    // A failed binding must invalidate host hovers too, even at otherwise legal sites.
    for (const invalid of [source.replace('read(input', 'read(output'), source.replace('write(output', 'write(input')]) {
        assert.ok((await edit(invalid)).some(d => d.code === 'MS3014'));
        assert.equal(await hover(positionOf(invalid, 'standard /*')), null);
        assert.equal(await hover(positionOf(invalid, 'total, input')), null);
    }

    const incomplete = source.replace('.standard /* end */', '.');
    assert.ok((await edit(incomplete)).some(d => d.code.startsWith('MS2')));
    assert.equal(await hover(positionOf(incomplete, 'input /*')), null);

    // Hovers remain available when graph inspection exceeds the editor budget.
    const large = 'int main(){var x=read(input.standard);' +
        Array.from({length: 256}, (_, i) => 'var a' + i + '=1;').join('') +
        'var y=write(output.total, x);return y;}';
    assert.deepEqual(await edit(large), []);
    assert.match((await hover(positionOf(large, 'input.standard'))).contents.value, /^Host input/);
    assert.match((await hover(positionOf(large, 'output.total'))).contents.value, /^Host output/);
    await assert.rejects(request('monadsharp/flow'), /256 nodes/);

    // A v0 call can target a user function named read. Its argument is a result port.
    const legacy = 'fn main(){let input=call pair();let x=call read(input.standard);return{v=x.v};}' +
        'fn pair(){let n=1;return{standard=n};}fn read(x){return{v=x};}';
    assert.deepEqual(await edit(legacy), []);
    assert.match((await hover(positionOf(legacy, 'read('))).contents.value, /^Function read/);
    assert.match((await hover(positionOf(legacy, 'standard)'))).contents.value, /^ResultPort standard/);
}

async function test() {
    const sample = name => fs.readFileSync(path.join(__dirname, '../../../examples', name + '.msf'), 'utf8');
    const proc = spawn('dotnet', [path.join(__dirname, '../client/server/Monad.LanguageServer.dll')],
        { stdio: ['pipe','pipe','inherit'] });
    const done = once(proc, 'exit');
    const session = rpc.createMessageConnection(new rpc.StreamMessageReader(proc.stdout),
        new rpc.StreamMessageWriter(proc.stdin));
    const updates = new (require('node:events').EventEmitter)();
    session.onNotification('textDocument/publishDiagnostics', p => updates.emit('update', p));
    session.listen();
    const uri = 'untitled:example-λ.msf';
    let version = 0;
    function request(method, params = {}) {
        return session.sendRequest(method, { textDocument: { uri, version }, ...params });
    }
    async function edit(text) {
        const update = once(updates, 'update');
        const textDocument = { uri, version: ++version };
        if (version === 1) await session.sendNotification('textDocument/didOpen', {
            textDocument: { ...textDocument, languageId: 'monadsharp', text }
        });
        else await session.sendNotification('textDocument/didChange', { textDocument, contentChanges: [{text}] });
        const [result] = await update;
        assert.equal(result.uri, uri);
        assert.equal(result.version, version);
        return result.diagnostics;
    }
    try {
        const init = await session.sendRequest('initialize', { capabilities: {} });
        assert.equal(init.capabilities.textDocumentSync, 1);
        await session.sendNotification('initialized', {});
        const order = '// 🍎\r\n' + sample('typed/process-order').replace(/\r?\n/g,'\r\n');
        assert.deepEqual(await edit(order), []);
        const position = positionOf(order, 'ProcessOrder');
        const definition = await request('textDocument/definition', {position});
        assert.equal(definition.range.start.line, positionOf(order, 'serial int').line);
        const hover = () => request('textDocument/hover', {position});
        assert.match((await hover()).contents.value, /Serial body[\s\S]*shipping/);
        const pay = {fault:'main/receipt/validation/paid'};
        const failed = await request('monadsharp/run', pay);
        assert.equal(failed.matchesSource,true);
        assert.ok(failed.waits.find(w=>w.resource==='shipping').success.includes(pay.fault));
        assert.equal(failed.reference.failures.length,1);
        assert.deepEqual(failed.reference.world,{});
        assert.ok(failed.schedule.some(f => f.id.endsWith('/sent') && f.state === 'blocked'));
        const waits = async () => (await request('monadsharp/flow')).nodes.find(n=>n.resource==='shipping').success;
        assert.ok((await waits()).includes(pay.fault));
        assert.deepEqual(await edit(order.replace('serial ','')), []);
        assert.match((await hover()).contents.value, /Default body/);
        assert.deepEqual(await waits(),[]);
        const free = await request('monadsharp/run', pay);
        assert.equal(free.matchesSource,true);
        assert.equal(free.reference.world.shipping,42);
        await assert.rejects(request('monadsharp/run',{textDocument:{uri,version:1}}), e=>e.code===-32801);
        const invalid = order.replace('ProcessOrder(order)', 'ProcessOrder(raw)');
        assert.ok((await edit(invalid)).some(d => d.code.startsWith('MS304')));
        assert.equal(await hover(), null);
        await assert.rejects(request('monadsharp/run'), /MS304/);
        const bad = '/* 🍎 */ @';
        assert.ok((await edit(bad)).some(d => d.range.start.character === bad.indexOf('@')));
        assert.deepEqual(await edit(sample('typed/order-summary')),[]);
        assert.equal((await request('monadsharp/run')).reference.values.result,21);
        assert.deepEqual(await edit(sample('typed/input-flow')),[]);
        const trace = await request('monadsharp/trace',{id:'main/input'});
        assert.deepEqual(trace.nodes.map(n=>n.occurrence.id),['main/input','main/saved/normalized/result','main/saved/stored']);
        const flow = await request('monadsharp/flow');
        assert.ok(flow.nodes.find(n=>n.resource==='audit').success.includes('main/saved/stored'));
        assert.equal(trace.outputs.result,'main/saved/stored');
        assert.deepEqual(await edit(sample('text/sample')),[]);
        const repeated = await request('monadsharp/trace',{id:'main/one'});
        assert.deepEqual(repeated.nodes[1].via.map(v=>v.operand),[0,1]);
        assert.deepEqual(await edit(sample('text/guard')),[]);
        const guard = await request('monadsharp/flow');
        assert.ok(guard.nodes.some(n=>n.guards.length));
        assert.ok(guard.nodes.some(n=>n.order.length));
        await assert.rejects(request('monadsharp/trace',{id:'bad'}), /Unknown/);
        const branchTrace = await request('monadsharp/trace',{id:'main/flag'});
        assert.ok(!branchTrace.nodes.some(n => n.occurrence.id === 'main/after'));
        assert.ok(branchTrace.nodes.some(n => n.occurrence.id.endsWith('/danger')));
        assert.deepEqual(await edit('int main(){var seed = 1;'+
            Array.from({length:256},(_,i)=>'var a'+i+' = 1;').join('')+'return seed;}'),[]);
        await assert.rejects(request('monadsharp/flow'),/256 nodes/);
        await resourceHovers(edit, request);
        const close = once(updates, 'update');
        await session.sendNotification('textDocument/didClose',{textDocument:{uri}});
        assert.deepEqual((await close)[0].diagnostics,[]);
        await assert.rejects(request('monadsharp/run'), /closed/);
        await session.sendRequest('shutdown');
        await session.sendNotification('exit');
        assert.equal((await done)[0],0);
        console.log('PASS stdio language server, edits, host resource hovers, navigation, fault, serial, flow and operand traces');
    } finally { session.dispose(); proc.kill(); }
}
const timeout = setTimeout(()=>{ console.error('LSP timeout'); process.exit(1); }, 30000);
test().finally(()=>clearTimeout(timeout)).catch(e => {console.error(e);process.exitCode=1;});
