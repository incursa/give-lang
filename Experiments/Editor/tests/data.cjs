// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const { spawn } = require('node:child_process');
const { EventEmitter, once } = require('node:events');
const path = require('node:path');
const rpc = require('../client/node_modules/vscode-jsonrpc/node');

const server = process.argv[2] ?? path.join(__dirname, '../client/server/Monad.LanguageServer.dll');
async function test() {
    const proc = spawn('dotnet', [server], { stdio: ['pipe', 'pipe', 'inherit'] });
    const exit = once(proc, 'exit');
    const session = rpc.createMessageConnection(new rpc.StreamMessageReader(proc.stdout),
        new rpc.StreamMessageWriter(proc.stdin));
    const updates = new EventEmitter();
    session.onNotification('textDocument/publishDiagnostics', p => updates.emit('diagnostics', p));
    session.listen();
    const uri = 'untitled:data-λ.msf';
    let text, version = 0;
    async function edit(source) {
        text = source;
        const next = once(updates, 'diagnostics');
        const textDocument = { uri, version: ++version };
        if (version === 1)
            await session.sendNotification('textDocument/didOpen', {
                textDocument: { ...textDocument, languageId: 'monadsharp', text }
            });
        else await session.sendNotification('textDocument/didChange', { textDocument, contentChanges: [{ text }] });
        const [update] = await next;
        assert.equal(update.uri, uri);
        assert.equal(update.version, version);
        return update.diagnostics;
    }
    function at(fragment = '', delta = 0) {
        const index = fragment ? text.indexOf(fragment) : text.length;
        assert.ok(index >= 0, 'Missing ' + fragment);
        const lines = text.slice(0, index + delta).split(/\r\n|\r|\n/);
        return { line: lines.length - 1, character: lines.at(-1).length };
    }
    const request = (method, params = {}) => session.sendRequest(method, { textDocument: { uri, version }, ...params });
    const query = (name, position = at(), params = {}) => request('textDocument/' + name, { position, ...params });
    const references = (position, includeDeclaration) => query('references', position, { context: { includeDeclaration } });
    const symbols = () => request('textDocument/documentSymbol');
    const labels = async position => (await query('completion', position)).map(item => item.label);
    const help = async (label, active, position) => {
        const info = await query('signatureHelp', position);
        assert.equal(info?.signatures[0].label, label);
        assert.equal(info.activeSignature, 0);
        assert.equal(info.activeParameter, active);
        return info.signatures[0].parameters.map(p => p.label);
    };

    try {
        await session.sendRequest('initialize', { capabilities: {
            textDocument: { documentSymbol: { hierarchicalDocumentSymbolSupport: true } }
        } });
        await session.sendNotification('initialized', {});
        const example = name => require('node:fs').readFileSync(
            path.join(__dirname, '../../Data/examples', name + '.msf'), 'utf8');
        const hover = async position => (await query('hover', position))?.contents.value;
        const definition = async position => (await query('definition', position))?.range.start;
        const quote = example('quote').replace(/\r?\n/g, '\r\n');
        for (const file of ['hex', 'inventory', 'serial', 'quote', 'postage'])
            assert.deepEqual(await edit(example(file)), [], file);
        assert.deepEqual(await edit(quote), []);
        assert.equal(await request('monadsharp/profile'), 'data');
        await assert.rejects(request('monadsharp/profile', {textDocument: {uri, version:version-1}}),
            e => e.code === -32801);
        assert.deepEqual((await symbols()).map(s => s.name), ['main', 'Quote']);
        assert.match(await hover(at('Quote(')), /text Quote\(int units, text remote\)/);
        assert.match(await hover(at('ParseInt')), /int ParseInt\(text value\)/);
        assert.match(await hover(at('amount)')), /int amount/);
        assert.match(await hover(at('total)')), /int total/);
        assert.match(await hover(at('return bulk', 7)), /text bulk/);
        assert.deepEqual(await definition(at('Quote(')), at('text Quote', 5));
        assert.deepEqual(await definition(at('units <')), at('int units', 4));
        assert.deepEqual(await definition(at('amount)')), at('amount ='));
        assert.deepEqual(await definition(at('total)')), at('total ='));
        assert.equal((await references(at('units <'), true)).length, 4);
        assert.equal((await references(at('units ='), true)).length, 2);
        await help('text Quote(int units, text remote)', 1, at('units, remote', 7));
        for (const method of ['flow', 'run', 'trace'])
            await assert.rejects(request('monadsharp/' + method, { id: 'main/remote' }),
                e => e.code === -32803 && /Inspect Data Program/.test(e.message));
        assert.deepEqual(await edit(example('serial')), []);
        assert.match(await hover(at('serial')), /earlier siblings/);

        const header = 'text main(text source){';
        assert.deepEqual(await edit('serial ' + header + 'var x=Trim(source);return x;}'), []);
        assert.deepEqual(await edit(header + 'serial work {var x=Trim(source);} return x;}'), []);
        assert.ok((await edit('serial ' + header + 'return source;}')).some(d => d.code === 'MS5100'));
        const values = header + 'var rows=SplitLines(source);var raw=Utf8(source);var n=Length(source);';
        const initializer = values + 'var result=';
        await edit(header + 'var result=');
        const offered = await query('completion');
        for (const [name, arg, result, variable] of [
            ['Count', 'lines', 'int', 'rows'], ['ByteCount', 'bytes', 'int', 'raw'],
            ['Length', 'text', 'int', 'source'], ['ParseInt', 'text', 'int', 'source'],
            ['FormatInt', 'int', 'text', 'n']
        ]) {
            const signature = result + ' ' + name + '(' + arg + ' value)';
            assert.equal(offered.find(s => s.label === name)?.detail, signature);
            await edit(initializer + name + '(');
            await help(signature, 0);
            assert.deepEqual(await labels(), [variable]);
        }
        for (const internal of ['Select', 'Add', 'Sub', 'Less', 'Copy', 'Const', 'Mod', 'Div', 'Mul'])
            assert.ok(!offered.some(s => s.label === internal));
        await edit(header + 'var remote=ReadText(');
        assert.deepEqual(await labels(), ['input']);
        await help('text ReadText(input.name)', 0);
        await edit(header + 'var x=ReadText(input.price);var y=ReadText(input.');
        assert.deepEqual((await labels()).sort(), ['price', 'rate']);

        // Both tokens in the literal are distinct from the same-spelled parameter/local.
        const collision = 'text main(text input){var rate=input;var remote=ReadText(input /*🌊*/ .rate);' +
            'var answer=Concat(rate,remote);return answer;}';
        assert.deepEqual(await edit(collision), []);
        for (const pos of [at('input /*'), at('.rate', 1)]) {
            assert.equal(await definition(pos), undefined);
            assert.deepEqual(await references(pos, true), []);
            assert.match(await hover(pos), /Host text input · input.rate/);
        }
        assert.equal(await request('monadsharp/hostArgument', { position: at('.rate', 1) }), null);
        assert.equal((await references(at('text input', 5), true)).length, 2);
        assert.equal((await references(at('var rate', 4), true)).length, 2);
        assert.deepEqual(await definition(at('=input', 1)), at('text input', 5));

        const calc = 'int Calc(int units, text remote){';
        const mixed = values + 'var answer=FormatInt(n);return answer;}\n';
        await edit(mixed + calc + 'if (');
        assert.deepEqual(await labels(), ['units']);
        await edit(mixed + calc + 'var base=12;var amount=units * (');
        assert.deepEqual((await labels()).sort(), ['base', 'units']);
        const first = mixed + calc + 'if (units < 10){var early=units*12;return early;}';
        await edit(first);
        assert.deepEqual(await labels(), ['else']);
        const inner = first + ' else {var outer=units; if(outer < 12){var small=1;return small;}';
        await edit(inner);
        assert.deepEqual(await labels(), ['else']);
        await edit(inner + ' else ');
        assert.deepEqual(await labels(), ['if']);
        await edit(inner + ' else if(outer < 20){return ');
        assert.deepEqual((await query('completion')).filter(c => c.kind === 6).map(c => c.label).sort(), ['outer','units']);
        assert.deepEqual(await definition(at('outer < 20')), at('outer='));
        await edit(first + ' else { var price=ParseInt(remote);var bulk=units*(price+1);var alias=bulk;return ');
        const choices = await query('completion');
        assert.deepEqual(choices.filter(c => c.kind === 6).map(c => c.label).sort(), ['alias', 'bulk', 'price', 'units']);
        assert.ok(choices.some(c => c.label === 'ParseInt'));
        assert.ok(!choices.some(c => c.label === 'FormatInt'));
        assert.deepEqual(await definition(at('=bulk', 1)), at('bulk='));
        assert.match(await hover(at('alias=')), /int alias/);
        await edit(mixed + 'int Calc(');
        assert.deepEqual((await labels()).sort(), ['bytes', 'int', 'lines', 'text']);
        const complete = calc + 'var rate=ParseInt(remote);var total=units*rate;return total;}\n';
        await edit(complete + initializer + 'Calc(n, ');
        await help('int Calc(int units, text remote)', 1);
        assert.deepEqual(await labels(), ['source']);
        assert.deepEqual(await definition(at('=Calc', 1)), at('int Calc', 4));
        await edit(complete + values + 'var output=Calc(n,source);var result=FormatInt(');
        assert.deepEqual((await labels()).sort(), ['n', 'output']);
        await edit(complete + initializer + 'Calc(n, /* , 🪐 */');
        await help('int Calc(int units, text remote)', 1);
        await edit(complete + initializer + 'Calc(n, // ,');
        assert.deepEqual(await labels(), []);
        assert.equal(await query('signatureHelp'), null);

        const invalid = header + '/* 🪐 */ var bad=FormatInt(source);return bad;}';
        const mismatch = (await edit(invalid)).find(d => d.code === 'MS5108');
        assert.deepEqual(mismatch?.range, { start: at('FormatInt(source', 10), end: at('FormatInt(source', 16) });
        assert.deepEqual(await definition(at('FormatInt(source', 10)), at('source'));
        assert.ok((await edit(collision.replace('input /*', 'output /*'))).some(d => d.code === 'MS5115'));

        // Valid legacy helper names take precedence over newly introduced operations.
        for (const name of ['Count', 'Length', 'ReadText']) {
            const old = header + 'var txt=' + name + '(source);return txt;}\ntext ' + name + '(text arg){return arg;}';
            assert.deepEqual(await edit(old), []);
            assert.equal(await request('monadsharp/profile'), 'text');
            await help('text ' + name + '(text arg)', 0, at('(source)', 1));
            assert.deepEqual(await definition(at('=' + name, 1)), at('text ' + name, 5));
            assert.deepEqual(await definition(at('(source)', 1)), at('source'));
            assert.match(await hover(at('txt;')), /text txt/);
            assert.equal((await query('completion', at('=' + name, 1))).find(i => i.label === name)?.detail,
                'text ' + name + '(text arg)');
            await edit(old + '\ntext Broken(');
            await help('text ' + name + '(text arg)', 0, at('(source)', 1));
        }
        assert.deepEqual(await edit('int main(){var n=1;return n;}'), []);
        assert.equal(await request('monadsharp/profile'), 'integer');
        assert.equal((await request('monadsharp/run')).reference.values.result, 1);
        assert.deepEqual(await edit(quote), []);

        const explain = position => request('monadsharp/explainData', position ? { position } : {});
        const slice = span => {
            assert.equal(span.start + span.length, span.end);
            assert.ok(span.start >= 0 && span.length > 0 && span.end <= text.length);
            return text.slice(span.start, span.end);
        };
        const verifySnapshot = info => {
            assert.equal(info.uri, uri);
            assert.equal(info.version, version);
            assert.equal(info.complete, true);
            assert.equal(info.profile, 'data');
            assert.deepEqual(info.diagnostics, []);
            assert.match(info.basis, /Static/);
            const slots = [info.input, ...info.graph.nodes];
            assert.equal(info.input.op, 'Source');
            assert.equal(slots[info.graph.result].demand, 'required');
            for (const [id, node] of slots.entries()) {
                assert.equal(node.id, id);
                assert.ok(['required', 'possible', 'unused'].includes(node.demand));
                assert.ok(['int', 'text', 'bytes', 'lines'].includes(node.kind));
                assert.equal(typeof node.settlementRequired, 'boolean');
                assert.ok(node.reason.length);
                slice(node.span);
                node.callSites.forEach(slice);
                assert.equal(node.dependencies.length, node.inputs.length + node.after.length + node.guards.length);
                for (const edge of node.dependencies) {
                    assert.ok(edge.id >= 0 && edge.id < id);
                    assert.equal(typeof edge.required, 'boolean');
                }
            }
            return slots;
        };
        const pending = (info, diagnostics) => {
            assert.equal(info.uri, uri);
            assert.equal(info.version, version);
            assert.equal(info.complete, false);
            assert.deepEqual(info.diagnostics, diagnostics);
            assert.equal(info.graph, null);
            assert.equal(info.input, null);
            assert.deepEqual(info.matches, []);
        };

        // Coordinates refer to the open snapshot, including CRLF and supplementary characters.
        assert.deepEqual(await edit('/* 🪐 */ ' + quote), []);
        const baseline = await explain(at('var remote'));
        const slots = verifySnapshot(baseline);
        assert.equal(slice(baseline.input.span), 'source');
        assert.deepEqual(baseline.input.range.start, at('source'));
        assert.deepEqual((await explain(at('source'))).matches, [0]);
        const read = slots.find(n => n.op === 'ReadText');
        assert.equal(read.resource, 'rate');
        assert.equal(read.demand, 'possible');
        assert.equal(read.settlementRequired, false);
        assert.deepEqual(baseline.matches, [read.id]);
        assert.deepEqual(baseline.context.references, []);
        assert.deepEqual((await explain(at('input.rate'))).matches, [read.id]);
        assert.deepEqual((await explain(at('units, remote', 7))).matches, [read.id]);
        const select = slots[baseline.graph.result];
        assert.equal(select.op, 'Select');
        assert.deepEqual(select.dependencies, [
            { id: select.inputs[0], role: 'condition', required: true },
            { id: select.inputs[1], role: 'then', required: false },
            { id: select.inputs[2], role: 'else', required: false }
        ]);
        assert.equal(slots[select.inputs[0]].demand, 'required');
        for (const [id, role] of [[select.inputs[1], 'guardTrue'], [select.inputs[2], 'guardFalse']]) {
            assert.equal(slots[id].demand, 'possible');
            assert.equal(slots[id].dependencies[0].role, role);
            assert.equal(slots[id].dependencies[0].id, select.inputs[0]);
            assert.deepEqual(slots[id].callSites.map(slice), ['Quote(units, remote)']);
        }
        assert.deepEqual((await explain(at('FormatInt(total)'))).matches, [select.inputs[2]]);
        assert.deepEqual((await explain(at('Quote('))).matches,
            slots.filter(n => n.callSites.length).map(n => n.id));
        assert.deepEqual((await explain()).matches, []);
        assert.deepEqual((await explain(at())).matches, []);
        await assert.rejects(explain({line: 999, character: 0}), e => e.code === -32602);

        const oldVersion = version;
        await edit(example('serial'));
        await assert.rejects(request('monadsharp/explainData', { textDocument: { uri, version: oldVersion } }),
            e => e.code === -32801);
        const ordered = await explain(at('serial'));
        const orderedSlots = verifySnapshot(ordered);
        assert.deepEqual(ordered.matches, [ordered.graph.result]);
        const orderedRead = orderedSlots.find(n => n.op === 'ReadText');
        assert.equal(orderedRead.demand, 'required');
        assert.ok(orderedSlots[ordered.graph.result].dependencies.some(edge =>
            edge.role === 'after' && edge.id === orderedRead.id && edge.required));
        assert.ok(orderedSlots.some(n => n.guards.length && n.demand === 'possible' && n.settlementRequired));

        // Multiple occurrences share a definition but retain distinct, outermost-first caller paths.
        const nested = header + 'var a=Wrap(source);var b=Wrap(source);var c=Concat(a,b);return c;}\n' +
            'text Wrap(text arg){var y=Leaf(arg);return y;}\n' +
            'text Leaf(text arg){var size=Length(arg);var sum=size+size;var result=FormatInt(sum);return result;}';
        assert.deepEqual(await edit(nested), []);
        const expanded = await explain(at('size+size', 4));
        const occurrences = verifySnapshot(expanded);
        assert.equal(expanded.matches.length, 2);
        const adds = expanded.matches.map(i => occurrences[i]);
        assert.notDeepEqual(adds[0].callSites[0], adds[1].callSites[0]);
        for (const op of adds) {
            assert.equal(op.op, 'Add');
            assert.deepEqual(op.callSites.map(slice), ['Wrap(source)', 'Leaf(arg)']);
            assert.deepEqual(op.dependencies, Array(2).fill({id: op.inputs[0], role: 'input', required: true}));
        }
        assert.deepEqual((await explain(at('text Leaf', 5))).matches, occurrences.slice(1, 7).map(n => n.id));
        assert.deepEqual((await explain(at('main('))).matches, [expanded.graph.result]);
        const singleCall = await explain(at('Wrap(source)'));
        assert.equal(singleCall.matches.length, 3);
        assert.ok(singleCall.matches.every(id => occurrences[id].callSites[0].start === nested.indexOf('Wrap(source)')));

        const passthrough = header + 'var unused=ReadText(input.rate);var alias=source;return alias;}';
        assert.deepEqual(await edit(passthrough), []);
        const zero = await explain(at('return alias', 7));
        assert.equal(zero.graph.result, 0);
        assert.deepEqual(zero.matches, [0]);
        assert.equal(verifySnapshot(zero)[1].demand, 'unused');

        const wide = count => header + Array.from({length: count}, (_, i) =>
            'var size' + i + '=Length(source);').join('') + 'return source;}';
        assert.deepEqual(await edit(wide(256)), []);
        assert.equal(verifySnapshot(await explain()).length, 257);
        const tooMany = await edit(wide(257));
        assert.ok(tooMany.some(d => d.code === 'MS5111'));
        pending(await explain(), tooMany);

        // Editing clears the graph, but lexical references in the unfinished expression still resolve.
        const partial = header + 'var units=ParseInt(source);var bill=Quote(units, ';
        const syntaxErrors = await edit(partial);
        assert.ok(syntaxErrors.length > 0);
        for (const d of syntaxErrors) assert.deepEqual(d.range, { start: at(), end: at() });
        const recovered = await explain(at());
        pending(recovered, syntaxErrors);
        assert.equal(recovered.context.function, 'main');
        assert.equal(recovered.context.binding, 'bill');
        assert.equal(recovered.context.references.length, 1);
        assert.equal(recovered.context.referencesTruncated, false);
        assert.equal(slice(recovered.context.references[0].definition), 'units');
        assert.equal(recovered.context.references[0].definition.start, partial.indexOf('units'));
        assert.equal((await explain(at('units,'))).context.symbol.kind, 'Local');
        const semanticErrors = await edit(invalid);
        pending(await explain(at('FormatInt')), semanticErrors);
        const broken = header + 'var n=Length(source);return source';
        const local = await edit(broken + '\r\ntext Next(text arg){return arg;}');
        assert.ok(local.length && local.every(d => d.range.start.line === 0 && d.range.end.line === 0));
        pending(await explain(at('Next')), local);
        assert.deepEqual(await edit(header + 'return source;}'), []);
        assert.equal(verifySnapshot(await explain()).length, 1);

        // Invalid hexadecimal input must not force an unused conversion on the default path.
        const discarded = header + 'var ignored=Unhex(source);return source;}';
        assert.deepEqual(await edit(discarded), []);
        assert.equal(await request('monadsharp/profile'), 'data');
        const deferred = await explain(at('Unhex'));
        assert.equal(deferred.graph.result, 0);
        assert.equal(verifySnapshot(deferred)[1].demand, 'unused');
        assert.deepEqual(deferred.matches, [1]);
        const legacy = header + 'var x=Length(source);return x;} text Length(text x){return x;}';
        assert.deepEqual(await edit(legacy), []);
        assert.equal(await request('monadsharp/profile'), 'text');
        pending(await explain(), []);
        assert.deepEqual(await edit('int main(){return 1;}'), []);
        pending(await explain(), []);
        assert.deepEqual(await edit(quote), []);
        verifySnapshot(await explain());
        // Changing the analyzer does not edit the buffer or increment its version.
        async function chooseProfile(profile) {
            const next = once(updates,'diagnostics');
            const result = await request('monadsharp/selectProfile',{profile});
            const [published] = await next;
            assert.equal(published.uri,uri);
            assert.equal(published.version,version);
            assert.deepEqual(result,{uri,version,selection:profile,profile:await request('monadsharp/profile')});
            return published.diagnostics;
        }
        assert.ok((await chooseProfile('text')).length);
        assert.equal(await request('monadsharp/profile'),'text');
        assert.equal(await hover(at('ParseInt')),undefined);
        assert.equal((await explain()).complete,false);
        await edit(header+'var value=');
        const strict = await labels();
        assert(strict.includes('Trim') && !strict.includes('ReadText') && !strict.includes('Length'));
        assert.deepEqual(await edit(discarded),[]);
        assert.equal(await request('monadsharp/profile'),'text');
        assert.deepEqual(await chooseProfile('data'),[]);
        assert.equal((await explain()).complete,true);
        await edit('text Helper(text source){var value=');
        assert((await labels()).includes('ReadText'));
        assert.equal(await request('monadsharp/profile'),'data');
        for (const profile of ['Data',null,'library',{}])
            await assert.rejects(request('monadsharp/selectProfile',{profile}),e=>e.code===-32602);
        for (const textDocument of [{uri,version:version-1},{uri,version,selection:'integer'}])
            await assert.rejects(request('monadsharp/selectProfile',{profile:'text',textDocument}),e=>e.code===-32801);
        assert.equal(await request('monadsharp/profile'),'data');
        assert.ok((await edit('int main(){return 1;}')).length);
        assert.deepEqual(await chooseProfile('integer'),[]);
        assert.equal((await request('monadsharp/run')).reference.values.result,1);
        assert.ok((await edit(quote)).length);
        assert.equal(await request('monadsharp/profile'),'integer');
        assert.deepEqual(await chooseProfile('auto'),[]);
        assert.equal(await request('monadsharp/profile'),'data');
        await chooseProfile('text');
        const closing = once(updates, 'diagnostics');
        await session.sendNotification('textDocument/didClose', { textDocument: { uri } });
        assert.deepEqual((await closing)[0].diagnostics, []);
        await assert.rejects(explain(), e => e.code === -32602);
        version = 0;
        assert.deepEqual(await edit(quote),[]);
        assert.equal(await request('monadsharp/profile'),'data');
        console.log('PASS explicit profiles, catalog filtering, analyzer mismatches, stale selection and close reset');
    } finally {
        await session.sendRequest('shutdown');
        await session.sendNotification('exit');
        assert.equal((await exit)[0], 0);
        session.dispose();
        proc.kill();
    }
}
const timeout = setTimeout(() => { console.error('Data protocol timeout'); process.exit(1); }, 30000);
test().then(() => console.log('PASS mixed data diagnostics, arm completions, navigation, profile compatibility and static dependencies'))
    .catch(error => { console.error(error); process.exitCode = 1; })
    .finally(() => clearTimeout(timeout));
