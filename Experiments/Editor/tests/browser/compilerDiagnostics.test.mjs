// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import assert from 'node:assert/strict';
import {test} from 'node:test';
import {createCompilerBackend} from '../../browser/compilerBackend.mjs';
import {CompilerRefusal, watchDiagnostics} from '../../browser/compilerDiagnostics.mjs';
import linked from '../../client/linkedLocations.js';

const url = './same.wasm';
const refused = offset => ({bytes:new Uint8Array(), offset});
const image = {bytes:Uint8Array.of(1), offset:-1};
const never = () => assert.fail('Unexpected compiler or loader call.');

async function rejected(source, offset) {
    const backend = createCompilerBackend(text => {
        assert.equal(text, source);
        return refused(offset);
    }, never);
    const error = await backend.compile({url, source}).then(never, reason => reason);
    assert(error instanceof CompilerRefusal);
    return error;
}

test('source points include zero, EOF and UTF-16 columns across all three line endings', async () => {
    const source = 'A🎸\t?\r\nB\re\u0301\n';
    for (const [offset, line, column] of [
        [0,1,1], [1,1,2], [3,1,4], [4,1,5], [5,1,6],
        [7,2,1], [8,2,2], [9,3,1], [10,3,2], [11,3,3], [12,4,1]
    ]) {
        const error = await rejected(source, offset);
        const point = error.locationFor(source);
        assert.deepEqual(point, {offset, line, column});
        assert(Object.isFrozen(point));
        assert.equal(error.locationFor(source + ' '), null);
        assert(error.message.includes('line ' + line + ', column ' + column));
        assert(error.message.includes('UTF-16 offset ' + offset));
    }
    const empty = await rejected('', 0);
    assert.deepEqual(empty.locationFor(''), {offset:0, line:1, column:1});
    assert.match(empty.message, /empty/);
    assert.match((await rejected('x\r\n', 3)).message, /end of the source/);
});

test('the compiler point and the editor agree after supplementary trivia', async () => {
    const source = 'int main(int n) {\r\n  /*🎸*/ return missing;\r\n}';
    const error = await rejected(source, 35);
    assert.deepEqual(error.locationFor(source), {offset:35, line:2, column:17});
    assert.match(error.message, /near "missing;"/);
    const span = linked.ranges([source])(0, 35, 7);
    assert.deepEqual([span.line, span.column], [2, 17]);
    // A repeated name elsewhere cannot redirect a reported point.
    const repeated = 'missing;\nmissing;';
    assert.deepEqual((await rejected(repeated, 9)).locationFor(repeated), {offset:9, line:2, column:1});
});

test('missing, split and out-of-range offsets never turn into a guessed caret', async () => {
    const source = 'A🎸\r\nB';
    for (const offset of [undefined, null, '1', true, -1, 1.5, NaN, Infinity, 2, 4, 7, 2 ** 53]) {
        const error = await rejected(source, offset);
        assert.equal(error.locationFor(source), null);
        assert.match(error.message, /no usable source location/);
        assert.doesNotMatch(error.message, /column|offset|near/);
    }
});

test('a source excerpt is bounded, scalar-safe, and does not copy the next line', async () => {
    const source = 'a'.repeat(31) + '💡' + 'z'.repeat(4096) + '\r\nanother line';
    const {message} = await rejected(source, 0);
    assert(message.includes('💡'));
    assert(!message.includes('z'));
    assert(!message.includes('another line'));
    assert.doesNotMatch(message, /[\uD800-\uDFFF]/u);
    assert.doesNotMatch((await rejected('bad\r\nnext', 0)).message, /next/);
    assert.match((await rejected('\t\u0000', 0)).message, /\\t\\u0000/);
});

test('malformed input, contradictory evidence and host failures are distinct from a source refusal', async () => {
    for (const source of [undefined, {}, 3, '\uDC00', 'bad\uD800'])
        await assert.rejects(createCompilerBackend(never, never).compile({url, source}), /Unicode/);
    for (const reply of [undefined, null, {bytes:[]}, {bytes:'module', offset:1},
        {bytes:image.bytes}, {...image, offset:0}, {...image, offset:'-1'}]) {
        await assert.rejects(createCompilerBackend(() => reply, never).compile({url, source:'x'}),
            error => !(error instanceof CompilerRefusal) && /browser compiler/.test(error.message));
    }
    const failure = new Error('Failed to initialize the compiler.');
    await assert.rejects(createCompilerBackend(() => { throw failure; }, never).compile({source:'x'}),
        error => error === failure);
    await assert.rejects(createCompilerBackend(() => image, async () => { throw failure; }).compile({source:'x'}),
        error => error === failure);
});

test('only the one-input shape executes and the input is checked before conversion', async () => {
    for (const arity of [0,2]) {
        const bad = createCompilerBackend(() => image, () => ({arity, evaluate:never}));
        await assert.rejects(bad.compile({source:'x'}), /one integer input/);
    }
    const seen = [];
    const backend = createCompilerBackend(async source => {
        assert.equal(source, 'original');
        return image;
    }, async bytes => {
        assert.equal(bytes, image.bytes);
        return {arity:1, evaluate(n) {
            seen.push(n);
            return n ? {value:n, error:null} : {value:0, error:'DivisionByZero'};
        }};
    });
    const program = {source:'original', get url() { never(); }};
    const pending = backend.compile(program);
    program.source = 'edited';
    const execute = await pending;
    for (const bad of [1, 1.5, '2', null, -2147483649n, 2147483648n, 2n ** 64n])
        assert.throws(() => execute(bad), /32-bit/);
    assert.deepEqual(execute(-2147483648n), {output:'-2147483648', diagnostics:[]});
    assert.deepEqual(execute(0n), {output:'', diagnostics:['DivisionByZero']});
    assert.deepEqual(execute(2147483647n), {output:'2147483647', diagnostics:[]});
    assert.deepEqual(seen, [-2147483648,0,2147483647]);
});

test('invalid program results cannot expose a fault payload or an absent value as output', async () => {
    const load = program => createCompilerBackend(() => image, () => program).compile({url, source:'x'});
    for (const program of [null, {}, {arity:1}, {arity:1, evaluate:42}])
        await assert.rejects(load(program), /invalid.*program/i);
    const malformed = [
        undefined, null, {}, {status:0}, {status:0, value:0}, {value:3},
        {status:1, value:0, error:null}, {status:0, value:0, error:'Overflow'},
        {status:1, value:9, error:'Overflow'}, {status:1, value:0, error:''},
        {status:1, value:0, error:' '}, {status:1, value:0, error:42},
        {status:-1, value:0, error:'Unknown'}, {status:1.5, value:0, error:'Unknown'},
        {status:'0', value:0, error:null}, {status:undefined, value:0, error:null},
        ...[null, NaN, '4', 2n, 1.5, -2147483649, 2147483648].map(value => ({status:0, value, error:null}))
    ];
    const {editor, output, view} = controls('x');
    for (const result of malformed) {
        const execute = await load({arity:1, evaluate:() => result});
        assert.throws(() => execute(0n), /invalid.*result/i);
        assert.equal(await view.runWorker(async () => ({bytes:image.bytes, result})), null);
        assert.match(output.textContent, /invalid worker response/i);
    }
    const broken = createCompilerBackend(() => image, () => ({
        arity:1, evaluate:() => ({status:1, value:0, error:null})
    }));
    assert.equal(await view.run(broken, {url, source:'x'}, 2n), null);
    assert.match(output.textContent, /invalid.*result/i);
    assert.deepEqual(editor.selected, []);
    view.dispose();
});

function controls(value) {
    const editor = Object.assign(new EventTarget(), {value, selected:[],
        setSelectionRange(start, end) { this.selected.push([start, end]); }});
    const output = {textContent:''};
    const view = watchDiagnostics(editor, output);
    return {editor, output, view};
}

test('the textarea maps original boundaries after CRLF normalization and never clamps invalid ones', async () => {
    const source = 'a\r\n🎸\rb\r\n';
    const {editor, output, view} = controls('a\n🎸\nb\n');
    for (const [offset, caret] of [[0,0], [3,2], [5,4], [6,5], [9,7]]) {
        const report = view.begin(source);
        assert(report(await rejected(source, offset)));
        assert.deepEqual(editor.selected.at(-1), [caret, caret]);
    }
    const before = editor.selected.length;
    for (const offset of [2,4,8]) assert(view.begin(source)(await rejected(source, offset)));
    assert.equal(editor.selected.length, before);
    assert.match(output.textContent, /no usable source location/);
    view.dispose();
});

test('a separately loaded compiler can place a point only on its original source', async () => {
    // A worker backend and the editor can load independent copies of the contract.
    const other = await import('../../browser/compilerDiagnostics.mjs?backend');
    const source = 'A\r\n🎸\tmissing';
    const {editor, output, view} = controls('A\n🎸\tmissing');
    const error = new other.CompilerRefusal(source, 6);
    assert(!(error instanceof CompilerRefusal));
    const report = view.begin(source);
    assert(!report(new other.CompilerRefusal(editor.value, 5)));
    assert.equal(output.textContent, '');
    assert(report(error));
    assert.equal(output.textContent, error.message);
    assert.deepEqual(editor.selected, [[5,5]]);
    assert.equal(await view.compile({compile:async () => {
        throw new other.CompilerRefusal(source, source.length);
    }}, {url, source}), null);
    assert.deepEqual(editor.selected.at(-1), [12,12]);
    view.dispose();
});

test('an external point must agree with the text, including surrogate and CRLF boundaries', () => {
    const source = 'A\r\n🎸.';
    const {editor, output, view} = controls('A\n🎸.');
    const refusal = point => Object.assign(new SyntaxError('Worker supplied an inconsistent point.'), {
        name:'CompilerRefusal', matches:value => value === source, locationFor:() => point
    });
    for (const point of [
        null, {}, {offset:2,line:2,column:1}, {offset:4,line:2,column:2},
        {offset:5,line:2,column:2}, {offset:5,line:1,column:3},
        {offset:'5',line:2,column:3}, {offset:7,line:2,column:5}
    ]) {
        assert(view.begin(source)(refusal(point)));
        assert.match(output.textContent, /no usable source location/);
    }
    assert(view.begin(source)(new Error('line 2, column 3 (UTF-16 offset 5)')));
    assert.deepEqual(editor.selected, []);
    view.dispose();
});

test('edits, undo, replaced requests and detached views cannot publish stale diagnostics', async () => {
    const {editor, output, view} = controls('bad');
    const old = view.begin('bad');
    const current = view.begin('bad');
    const error = await rejected('bad', 1);
    assert(current(error));
    assert(!old(await rejected('bad', 0)));
    assert(!current(error));
    assert.equal(output.textContent, error.message);
    assert.throws(() => view.begin('other'), /changed/);
    assert.equal(output.textContent, error.message);
    const pending = view.begin('bad');
    editor.value = 'ok';
    editor.dispatchEvent(new Event('input'));
    editor.value = 'bad';
    editor.dispatchEvent(new Event('input'));
    assert(!pending(error));
    assert.equal(output.textContent, '');
    assert(!view.begin('bad')(await rejected('old', 1)));
    assert.equal(output.textContent, '');
    const last = view.begin('bad');
    view.dispose();
    assert(!last(error));
    assert.throws(() => view.begin('bad'), /disposed/);
    assert.deepEqual(editor.selected, [[1,1]]);
});

test('a direct compilation can only publish an executable for the current edit', async () => {
    const {editor, output, view} = controls('a\nb');
    const source = 'a\r\nb', program = {url, source};
    const execute = n => ({output:String(n), diagnostics:[]});
    const accepted = await view.compile({compile:async () => execute}, program);
    assert.equal(accepted, execute);
    let finish;
    const pending = view.compile({compile:snapshot => new Promise(resolve => {
        finish = () => {
            assert.deepEqual(snapshot, {url, source});
            resolve(execute);
        };
    })}, program);
    program.source = editor.value = 'edit';
    editor.dispatchEvent(new Event('input'));
    editor.value = 'a\nb';
    editor.dispatchEvent(new Event('input'));
    finish();
    assert.equal(await pending, null);
    const invalid = createCompilerBackend(() => refused(3), never);
    assert.equal(await view.compile(invalid, {url, source}), null);
    assert.match(output.textContent, /line 2, column 1/);
    assert.deepEqual(editor.selected, [[2,2]]);
    assert.deepEqual(accepted(14n), {output:'14', diagnostics:[]});
    await assert.rejects(view.compile({compile:never}, program), /changed/);
    assert.match(output.textContent, /line 2, column 1/);
    assert.equal(await view.compile({compile:async () => ({})}, {url, source}), null);
    assert.match(output.textContent, /executable/);
    assert.deepEqual(editor.selected, [[2,2]]);
    view.dispose();
});

test('switching between direct and worker compilation ignores obsolete replies in both directions', async () => {
    const source = 'same';
    const {editor, output, view} = controls(source);
    const worker = waitingWorker();
    const old = view.runWorker(worker.run.bind(worker));
    let fail;
    const direct = view.compile({compile:() => new Promise((_, reject) => { fail = reject; })}, {url, source});
    assert(worker.signal.aborted);
    worker.resolve(success);
    assert.equal(await old, null);
    assert.equal(await view.runWorker(async () => ({offset:1})), null);
    const message = output.textContent;
    fail(new CompilerRefusal(source, 2));
    assert.equal(await direct, null);
    assert.equal(output.textContent, message);
    assert.deepEqual(editor.selected, [[1,1]]);
    const detached = view.compile({compile:async () => never}, {url, source});
    view.dispose();
    assert.equal(await detached, null);
});

function waitingWorker() {
    let resolve, reject;
    const ready = new Promise((ok, fail) => { resolve = ok; reject = fail; });
    return {
        resolve, reject,
        run(source, args, options) {
            this.source = source;
            this.args = args;
            this.signal = options.signal;
            return ready;
        }
    };
}

const success = {bytes:Uint8Array.of(1), result:{status:0, value:0, error:null}};

test('worker refusals use the submitted text and separate input and execution faults', async () => {
    const {editor, output, view} = controls('a\n🎸bad');
    const run = async result => view.runWorker(async (source, args, {signal}) => {
        assert.equal(source, 'a\n🎸bad');
        assert.deepEqual(args, [14]);
        assert.equal(signal.aborted, false);
        return result;
    }, [14]);
    assert.equal(await run({offset:4}), null);
    assert.match(output.textContent, /line 2, column 3/);
    assert.deepEqual(editor.selected, [[4,4]]);
    assert.equal(await run({offset:0}), null);
    assert.deepEqual(editor.selected, [[4,4],[0,0]]);
    assert.equal(await run({offset:3}), null);
    assert.match(output.textContent, /no usable source location/);
    assert.equal(await run({arity:0}), null);
    assert.match(output.textContent, /expects 0 integer inputs/);
    assert.equal(await run({arity:2}), null);
    assert.match(output.textContent, /expects 2 integer inputs/);
    assert.equal(await run({...success, result:{status:1, value:0, error:'Overflow'}}), null);
    assert.equal(output.textContent, 'Overflow');
    assert.equal(await run(success), success);
    assert.equal(output.textContent, '');
    assert.equal(editor.selected.length, 2);
    view.dispose();
});

test('late worker success and failure cannot replace an edit, a later check or a disposed editor', async () => {
    const {editor, output, view} = controls('a');
    const first = waitingWorker(), second = waitingWorker(), third = waitingWorker();
    const original = view.runWorker(first.run.bind(first), [7]);
    assert.equal(first.source, 'a');
    assert.deepEqual(first.args, [7]);
    editor.value = 'b';
    editor.dispatchEvent(new Event('input'));
    assert(first.signal.aborted);
    editor.value = 'a';
    editor.dispatchEvent(new Event('input'));
    first.resolve(success);
    assert.equal(await original, null);
    const replaced = view.runWorker(second.run.bind(second));
    const current = view.begin('a');
    assert(second.signal.aborted);
    assert(current(await rejected('a', 0)));
    const message = output.textContent;
    second.reject(new Error('Old request'));
    assert.equal(await replaced, null);
    assert.equal(output.textContent, message);
    const detached = view.runWorker(third.run.bind(third));
    view.dispose();
    assert(third.signal.aborted);
    third.resolve({offset:1});
    assert.equal(await detached, null);
    assert.deepEqual(editor.selected, [[0,0]]);
    assert.equal(output.textContent, '');
});

// A cancelled request must release its caller even if the underlying work
// ignores the signal. Use one event loop turn, independent of wall time.
async function cancelled(pending) {
    const waiting = Symbol('still waiting');
    assert.equal(await Promise.race([pending, new Promise(resolve => setImmediate(resolve, waiting))]), null);
}

test('editing, replacing and closing settle requests without waiting for the compiler', async () => {
    const {editor, output, view} = controls('old');
    let late;
    const slow = view.compile({compile:() => new Promise((_, reject) => { late = reject; })},
        {url, source:'old'});
    editor.value = 'new';
    editor.dispatchEvent(new Event('input'));
    await cancelled(slow);

    const worker = waitingWorker();
    const replaced = view.runWorker(worker.run.bind(worker));
    const report = view.begin('new');
    await cancelled(replaced);
    assert(worker.signal.aborted);
    assert(report(new CompilerRefusal('new', 2)));
    const message = output.textContent;
    late(new Error('late failure'));
    worker.resolve(success);
    await new Promise(resolve => setImmediate(resolve));
    assert.equal(output.textContent, message);
    assert.deepEqual(editor.selected, [[2,2]]);

    const closing = view.compile({compile:() => new Promise(() => {})}, {url, source:'new'});
    view.dispose();
    await cancelled(closing);
});

test('explicit cancellation leaves the editor usable and rejects late manual reports', async () => {
    const {editor, output, view} = controls('a');
    const worker = waitingWorker();
    const pending = view.runWorker(worker.run.bind(worker));
    view.cancel();
    view.cancel();
    await cancelled(pending);
    assert(worker.signal.aborted);
    const report = view.begin('a');
    view.cancel();
    assert(!report(new CompilerRefusal('a', 0)));
    const execute = () => ({output:'3', diagnostics:[]});
    assert.equal(await view.compile({compile:async () => execute}, {url,source:'a'}), execute);
    worker.reject(new Error('cancelled worker'));
    await new Promise(resolve => setImmediate(resolve));
    assert.equal(output.textContent, '');
    assert.deepEqual(editor.selected, []);
    view.dispose();
    view.cancel();
});

test('a synchronous abort callback cannot overwrite a newer edit or reopen a disposed view', async () => {
    for (const close of [false, true]) {
        const {editor, output, view} = controls('live');
        const pending = view.runWorker((source, args, {signal}) => new Promise(() => {
            signal.addEventListener('abort', () => {
                if (close) view.dispose();
                else view.begin(source)(new CompilerRefusal(source, 2));
            }, {once:true});
        }));
        let calls = 0;
        const overtaken = view.compile({compile() { calls++; return never; }}, {url,source:'live'});
        assert.equal(await overtaken, null);
        await cancelled(pending);
        assert.equal(calls, 0);
        assert.deepEqual(editor.selected, close ? [] : [[2,2]]);
        if (close) assert.equal(output.textContent, '');
        else assert.match(output.textContent, /column 3/);
        view.dispose();
    }
});

test('an edit before compilation finishes prevents obsolete execution', async () => {
    const {editor, output, view} = controls('current');
    let finish, calls = 0;
    const backend = {compile:() => new Promise(resolve => { finish = resolve; })};
    const pending = view.run(backend, {url, source:'current'}, 11n);
    editor.value = 'replaced';
    editor.dispatchEvent(new Event('input'));
    await cancelled(pending);
    finish(() => { calls++; return {output:'11', diagnostics:[]}; });
    await new Promise(resolve => setImmediate(resolve));
    assert.equal(calls, 0);
    assert.equal(output.textContent, '');
    view.dispose();
});

test('an older input cannot publish a value or fault after another run of the same source', async () => {
    const {editor, output, view} = controls('source');
    const program = {url, source:'source'};
    for (const fail of [false, true]) {
        let finish, started;
        const running = new Promise(resolve => { started = resolve; });
        const backend = {compile:async () => input => {
            if (input === 2n) return {output:'', diagnostics:['Overflow']};
            started();
            return new Promise((resolve, reject) => {
                finish = () => fail ? reject(new Error('Old error')) : resolve({output:'1', diagnostics:[]});
            });
        }};
        const earlier = view.run(backend, program, 1n);
        await running;
        assert.equal(await view.run(backend, program, 2n), null);
        await cancelled(earlier);
        finish();
        await new Promise(resolve => setImmediate(resolve));
        assert.equal(output.textContent, 'Overflow');
        assert.deepEqual(editor.selected, []);
    }
    view.dispose();
});

test('a run separates source refusals, execution diagnostics and malformed results', async () => {
    const {editor, output, view} = controls('a\nb');
    const program = {url, source:'a\r\nb'};
    assert.equal(await view.run(createCompilerBackend(() => refused(3), never), program, 0n), null);
    assert.deepEqual(editor.selected, [[2,2]]);
    const run = value => view.run({compile:async () => () => value}, program, 0n);
    for (const bad of [null, {}, {output:'1'}, {output:0, diagnostics:[]},
        {output:'', diagnostics:[]}, {output:'0', diagnostics:['Overflow']},
        {output:'', diagnostics:['']}, {output:'', diagnostics:[undefined]}]) {
        assert.equal(await run(bad), null);
        assert.match(output.textContent, /invalid.*result/i);
    }
    assert.equal(await run({output:'', diagnostics:['DivisionByZero', 'Check the input.']}), null);
    assert.equal(output.textContent, 'DivisionByZero\nCheck the input.');
    const zero = {output:'0', diagnostics:[]};
    assert.deepEqual(await run(Promise.resolve(zero)), zero);
    assert.equal(output.textContent, '');
    assert.deepEqual(editor.selected, [[2,2]]);
    view.dispose();
});

test('a worker timeout or invalid reply cannot become a source location or output', async () => {
    const {editor, output, view} = controls('int main(int n) { return n; }');
    assert.equal(await view.runWorker(async () => { throw new Error('Compiler timed out.'); }), null);
    assert.equal(output.textContent, 'Compiler timed out.');
    for (const reply of [
        undefined, {}, {offset:0, arity:1}, {...success, offset:0}, {arity:-1},
        {result:success.result}, {...success, bytes:new Uint8Array()},
        {...success, result:{value:0, error:null}},
        {...success, result:{value:0, error:'Overflow'}},
        {...success, result:{status:1, value:0, error:null}},
        {...success, result:{status:0, value:42, error:'Overflow'}},
        {...success, result:{status:0, value:2147483648, error:null}}
    ]) {
        assert.equal(await view.runWorker(async () => reply), null);
        assert.match(output.textContent, /invalid worker response/i);
    }
    editor.value = '\uDC00';
    assert.equal(await view.runWorker(never), null);
    assert.match(output.textContent, /Unicode/);
    assert.deepEqual(editor.selected, []);
    view.dispose();
});
