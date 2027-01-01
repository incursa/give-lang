// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import assert from 'node:assert/strict';
import {getEventListeners} from 'node:events';
import {test} from 'node:test';
import {compileAndRun} from './compiler.mjs';

function observeWorkers(t) {
    const original = Object.getOwnPropertyDescriptor(globalThis, 'Worker');
    t.after(() => {
        if (original) Object.defineProperty(globalThis, 'Worker', original);
        else delete globalThis.Worker;
    });
    const workers = [];
    globalThis.Worker = class {
        constructor(url) {
            assert.equal(url.href, new URL('./compiler.worker.js', import.meta.url).href);
            this.terminated = 0;
            workers.push(this);
        }
        postMessage(request) {
            this.request = structuredClone(request);
        }
        terminate() {
            this.terminated++;
        }
    };
    return workers;
}

const source = 'int main(int n){return n*7;}';
const success = {bytes:Uint8Array.of(0,97,115,109), result:{value:42, status:0, error:null}};

test('an aborted edit cannot replace another result and releases its worker and listener', async t => {
    const workers = observeWorkers(t);
    const controller = new AbortController();
    const {signal} = controller;
    const first = compileAndRun(source, [6], {signal});
    const second = compileAndRun(source.replace('*7', '+7'), [35]);
    assert.equal(workers.length, 2);
    assert.deepEqual(workers[0].request, {source, args:[6]});
    assert.deepEqual(workers[1].request, {source:source.replace('*7', '+7'), args:[35]});
    const reason = new Error('Superseded edit');
    controller.abort(reason);
    workers[0].onmessage({data:{offset:0}});
    await assert.rejects(first, error => error === reason);
    assert.equal(workers[0].terminated, 1);
    assert.equal(getEventListeners(signal, 'abort').length, 0);
    assert.equal(workers[1].terminated, 0);
    workers[1].onmessage({data:success});
    assert.deepEqual(await second, success);
    assert.equal(workers[1].terminated, 1);
    await assert.rejects(compileAndRun(source, [6], {signal}), error => error === reason);
    assert.equal(workers.length, 2);
});

test('slow edits have no implicit deadline', async t => {
    const workers = observeWorkers(t);
    t.mock.timers.enable({apis:['setTimeout']});
    const pending = compileAndRun(source, [6]);
    t.mock.timers.tick(20001);
    workers[0].onmessage({data:success});
    assert.deepEqual(await pending, success);
    assert.equal(workers[0].terminated, 1);
});

test('a timed-out worker terminates and a retry can report a refusal at zero', async t => {
    const workers = observeWorkers(t);
    const {signal} = new AbortController();
    await assert.rejects(compileAndRun(source, [6], {timeoutMs:1, signal}), {name:'TimeoutError'});
    assert.equal(workers[0].terminated, 1);
    assert.equal(getEventListeners(signal, 'abort').length, 0);
    const retry = compileAndRun('', [], {signal});
    workers[1].onmessage({data:{offset:0}});
    assert.deepEqual(await retry, {offset:0});
    assert.equal(workers[1].terminated, 1);
    assert.equal(getEventListeners(signal, 'abort').length, 0);
});

test('transport and compiler errors reject and release the request', async t => {
    const workers = observeWorkers(t);
    const {signal} = new AbortController();
    for (const [event, data, message] of [
        ['onerror', {message:'Worker unavailable'}, /Worker unavailable/],
        ['onerror', {}, /Cannot start Give compiler worker/],
        ['onmessageerror', {}, /Cannot read Give compiler response/],
        ['onmessage', {data:{problem:'Invalid Unicode in source'}}, /Invalid Unicode/]
    ]) {
        const pending = compileAndRun(source, [6], {signal});
        const worker = workers.at(-1);
        worker[event](data);
        await assert.rejects(pending, message);
        assert.equal(worker.terminated, 1);
        assert.equal(getEventListeners(signal, 'abort').length, 0);
    }
});

test('valid EOF diagnostics, arity and checked faults keep their original shape', async t => {
    const workers = observeWorkers(t);
    const eof = '/* 🎸 */\r\n';
    for (const data of [
        {offset:eof.length}, {arity:0}, {arity:2},
        {...success, result:{status:1, value:0, error:'Overflow'}},
        {...success, result:{status:2, value:0, error:'DivisionByZero'}},
        {...success, result:{status:3, value:0, error:'Bounds'}},
        {...success, result:{status:4, value:0, error:'Contract'}},
        {...success, result:{status:5, value:0, error:'InvalidValue'}}
    ]) {
        const request = compileAndRun(eof, [42]);
        const worker = workers.at(-1);
        worker.onmessage({data});
        assert.deepEqual(await request, data);
        assert.equal(worker.terminated, 1);
    }
});

test('a damaged reply cannot be mistaken for a source diagnostic or program', async t => {
    const workers = observeWorkers(t);
    const {signal} = new AbortController();
    for (const data of [
        {}, null, {problem:''}, {offset:-1}, {offset:source.length + 1}, {offset:0, arity:1},
        {arity:-1}, {arity:0.5}, {offset:1, bytes:success.bytes}, {result:success.result},
        {...success, bytes:new Uint8Array()}, {...success, bytes:[1]},
        {...success, result:{status:0, value:1.25, error:null}},
        {...success, result:{status:1, value:42, error:'Overflow'}},
        {...success, result:{status:1, value:0, error:null}},
        {...success, result:{status:1, value:0, error:'Bounds'}},
        {...success, result:{status:4, value:0, error:'Unknown'}},
        {...success, result:{status:4, value:1, error:'Contract'}},
        {...success, result:{status:5, value:0, error:'Contract'}},
        {...success, result:{status:6, value:0, error:'InvalidValue'}}
    ]) {
        const pending = compileAndRun(source, [6], {signal});
        const worker = workers.at(-1);
        worker.onmessage({data});
        await assert.rejects(pending, /Invalid Give compiler response/);
        assert.equal(worker.terminated, 1);
        assert.equal(getEventListeners(signal, 'abort').length, 0);
    }
});
