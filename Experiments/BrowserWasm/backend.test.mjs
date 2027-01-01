// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import test from "node:test";
import assert from "node:assert/strict";
import {BrowserCompiler} from "./backend.mjs";
import {execute} from "./image.mjs";
import {image, locations} from "./fixtures.mjs";

const original = {url: "/shared.wasm", source: "int main(int n) { return 42; }"};
const edited = {...original, source: "int main(int n) { return 13; }"};

// Test just the transport here. The browser checks use the real worker.
function harness(timeoutMs) {
    const workers = [], messages = [];
    const backend = new BrowserCompiler({timeoutMs, start() {
        const worker = {
            postMessage(data) {
                messages.push(structuredClone(data));
            },
            respond(message, answer) {
                const {id, kind} = message;
                this.onmessage({data: {id, kind, ...answer}});
            },
            terminate() { this.stopped = true; }
        };
        workers.push(worker);
        return worker;
    }});
    function reply(answer, index = -1) {
        workers.at(-1).respond(messages.at(index), answer);
    }
    function run() {
        const {bytes, input} = messages.at(-1);
        reply({value: execute(bytes, input)});
    }
    function compile(source, value = 42) {
        const pending = backend.compile(source);
        reply({value: image({value})});
        return pending;
    }
    return {backend, workers, messages, reply, run, compile};
}

test("edits share a URL, retained programs own their original bytes", async () => {
    const {backend, workers, messages, compile, reply} = harness();
    assert.equal(backend.mode, "self-hosted-compiler-wasm");
    const a = await compile(original);
    const b = await compile(edited, 13);
    assert.deepEqual(messages.map(m => m.source), [original.source, edited.source]);
    assert.ok(messages.every(m => !Object.hasOwn(m, "url")));
    const bad = backend.compile({...edited, source: "bad"});
    reply({error: "Invalid Give at offset zero."});
    await assert.rejects(bad, /offset zero/);
    const one = a(1n), two = b(2n);
    for (const index of [-1, -2]) {
        const {input, bytes} = messages.at(index);
        reply({value: execute(bytes, input)}, index);
    }
    assert.deepEqual(await one, {output: "42", diagnostics: []});
    assert.deepEqual(await two, {output: "13", diagnostics: []});
    assert.equal(workers.length, 1);
    backend.dispose();
    assert.ok(workers[0].stopped);
});

test("supersession, late messages, worker errors and recovery", async () => {
    const {backend, workers, messages, compile, reply, run} = harness();
    const a = await compile(original);
    const abandoned = backend.compile(edited);
    const stale = messages.at(-1);
    const current = backend.compile({...edited, source: "repair"});
    await assert.rejects(abandoned, /superseded/);
    assert.ok(workers[0].stopped);
    workers[0].respond(stale, {value: image({value: 5})});
    reply({value: image({value: 13})});
    const b = await current;
    const rejected = b(0n);
    workers[1].onerror({preventDefault() {}});
    await assert.rejects(rejected, /worker failed/);
    assert.ok(workers[1].stopped);
    const retry = a(0n);
    run();
    assert.deepEqual(await retry, {output: "42", diagnostics: []});
    const closed = a(1n);
    backend.dispose();
    await assert.rejects(closed, /closed/);
});

test("closing or replacing an edit after its reply cannot repopulate the cache", async () => {
    const {backend, messages, workers, reply, compile} = harness();
    const first = backend.compile(original);
    reply({value: image()});
    backend.dispose();
    await assert.rejects(first, /closed/);

    const changed = await compile(edited, 13);
    const old = backend.compile(original);
    assert.equal(messages.length, 3);
    reply({value: image()});
    const fresh = backend.compile(edited);
    await assert.rejects(old, /superseded/);
    assert.equal(await fresh, changed);
    assert.ok(workers.at(-1).stopped);

    const refusal = backend.compile({...original, source: "bad"});
    reply({offset: 0});
    const repair = backend.compile(edited);
    await assert.rejects(refusal, /superseded/);
    assert.equal(await repair, changed);

    const staleRun = changed(7n);
    reply({value: [0, 13]});
    backend.dispose();
    await assert.rejects(staleRun, /closed/);
});

test("duplicate or mixed worker replies cancel the outstanding batch", async () => {
    const {backend, workers, compile, reply, messages, run} = harness();
    const fn = await compile(original);
    for (const answer of [
        {value: [0, 42], error: "contradiction"}, {restart: false, value: [0, 42]},
        {kind: "compile", value: image()}, {value: [0, 42], unknown: 1}, {},
        {restart: true, error: "misplaced restart"}
    ]) {
        const calls = Promise.allSettled([fn(0n), fn(1n)]);
        reply(answer);
        const responses = await calls;
        for (const response of responses) {
            assert.equal(response.status, "rejected");
            assert.match(response.reason.message, /Unexpected/);
        }
        assert.ok(workers.at(-1).stopped);
    }

    const duplicate = fn(2n);
    const prior = workers.at(-1), request = messages.at(-1);
    run();
    run();
    await assert.rejects(duplicate, /Unexpected/);
    const repaired = fn(3n);
    prior.respond(request, {value: [0, 0]});
    run();
    assert.equal((await repaired).output, "42");
    backend.dispose();
});

test("only private fixed-size program bytes can be retained", async () => {
    const {backend, compile, workers, reply, run} = harness();
    const raw = image();
    const shared = new Uint8Array(new SharedArrayBuffer(raw.length));
    const resizable = new Uint8Array(new ArrayBuffer(raw.length, {maxByteLength: raw.length + 1}));
    const view = new Uint8Array(raw.length + 1).subarray(1);
    for (const bytes of [shared, resizable, view]) bytes.set(raw);
    for (const value of [shared, resizable, view, raw.slice(0, 7), new Uint8Array(raw.length)]) {
        const failure = backend.compile(original);
        reply({value});
        await assert.rejects(failure, /bounded Wasm bytes/);
        assert.ok(workers.at(-1).stopped);
    }
    const pending = backend.compile(original);
    reply({value: raw});
    raw.fill(0);
    const saved = await pending;
    const call = saved(0n);
    run();
    assert.equal((await call).output, "42");
    assert.equal(await backend.compile(original), saved);
    await compile(edited);
    backend.dispose();
});

test("transport exceptions release all requests before worker replacement", async () => {
    const {backend, workers, compile, run} = harness();
    const fn = await compile(original);
    const first = fn(1n);
    const worker = workers.at(-1);
    worker.terminate = () => { throw new Error("Cannot close broken transport"); };
    worker.postMessage = () => { throw new Error("Cannot post"); };
    const second = fn(2n);
    for (const reply of await Promise.allSettled([first, second])) {
        assert.equal(reply.status, "rejected");
        assert.match(reply.reason.message, /Cannot send/);
    }
    const next = fn(3n);
    run();
    assert.equal((await next).output, "42");
    backend.dispose();
});

test("only explicit deadlines stop a slow worker", async t => {
    t.mock.timers.enable({apis: ["setTimeout"]});
    for (const timeout of [undefined, 30000]) {
        const {backend, workers, reply} = harness(timeout);
        const pending = backend.compile({...original, source: original.source.padStart(65537)});
        t.mock.timers.tick(20001);
        reply({value: image()});
        assert.equal(typeof await pending, "function");
        assert.equal(workers[0].stopped, undefined);
        backend.dispose();
    }
});

test("timeouts and broken worker messages do not poison the next request", async () => {
    const {backend, workers, messages, compile, reply} = harness(25);
    await assert.rejects(backend.compile(original), /25 ms/);
    assert.ok(workers[0].stopped);
    const a = await compile(original);
    await assert.rejects(a(1n), /run exceeded/);
    const malformed = a(2n);
    reply({id: messages.at(-1).id + 1, value: [0, 12]});
    await assert.rejects(malformed, /Unexpected/);
    const broken = backend.compile(edited);
    workers.at(-1).onmessageerror();
    await assert.rejects(broken, /decode/);
    const restored = a(3n);
    reply({value: [0, 42]});
    assert.equal((await restored).output, "42");
    backend.dispose();
});

test("worker refusal points belong to one exact edit and survive transport", async () => {
    const {backend, workers, compile, reply} = harness();
    for (const [source, offset, line, column] of locations) {
        const edit = {url: original.url, source};
        const pending = backend.compile(edit);
        edit.source += " ";
        reply({offset});
        await assert.rejects(pending, error => {
            assert.ok(error instanceof SyntaxError);
            assert.equal(error.matches(source), true);
            assert.equal(error.locationFor(edit.source), null);
            assert.deepEqual(error.locationFor(source), {offset, line, column});
            assert.ok(error.message.includes("line " + line + ", column " + column + " (UTF-16 offset " + offset + ")"));
            return true;
        });
    }
    assert.equal(workers.length, 1, "A valid source refusal restarted the compiler");
    await compile(original);
    backend.dispose();
});

test("invalid worker locations cannot move a caret or hide a failed result", async () => {
    const {backend, workers, compile, reply} = harness();
    const source = "🎸\r\n";
    for (const answer of [
        {offset: -1}, {offset: 1}, {offset: 3}, {offset: 5}, {offset: "2"},
        {offset: 0, diagnostic: {code: "GB101", message: "Expected an expression.", end: 1}},
        {offset: 2, diagnostic: {code: "GB101", message: "Expected an expression.", end: 3}},
        {offset: 2, error: "ignored"}, {offset: 0, restart: true}, {offset: 2, value: image()}
    ]) {
        const pending = backend.compile({url: "", source});
        reply(answer);
        await assert.rejects(pending, error => {
            assert.match(error.message, /invalid UTF-16|Unexpected/);
            assert.equal(error.locationFor, undefined);
            return true;
        });
        assert.ok(workers.at(-1).stopped);
    }
    const execute = await compile(original);
    const failed = execute(0n);
    reply({offset: 0});
    await assert.rejects(failed, /Unexpected/);
    assert.ok(workers.at(-1).stopped);
    backend.dispose();
});

test("initialization failures release the worker and disposal cancels every queued call", async () => {
    const {backend, workers, compile, reply} = harness();
    const bad = backend.compile(original);
    reply({restart: true, error: "Cannot initialize the Give compiler."});
    await assert.rejects(bad, /initialize/);
    assert.ok(workers[0].stopped);
    const restored = await compile(original);
    const calls = Array.from({length: 33}, (_, i) => restored(BigInt(i)));
    assert.equal(workers.at(-1).stopped, undefined);
    const rejected = Promise.allSettled(calls);
    backend.dispose();
    assert.ok((await rejected).every(item => item.status === "rejected" && /closed/.test(item.reason.message)));
});

test("no source or integer coercion and no success from a damaged reply", async () => {
    const {backend, workers, messages, compile, reply} = harness();
    for (const source of [null, 1, "x\ud800", "a".repeat((1 << 20) + 1) + "\udc00"])
        await assert.rejects(backend.compile({...original, source}));
    await assert.rejects(backend.compile({source: ""}), /URL/);
    assert.equal(workers.length, 0);
    for (const value of [null, [], new Uint8Array(), new Uint8Array(1024 * 1024 + 1)]) {
        const pending = backend.compile(original);
        reply({value});
        await assert.rejects(pending, /bounded Wasm bytes/);
    }
    const fn = await compile(original);
    const before = messages.length;
    for (const args of [[], [1n, 2n], [null], ["1"], [42], [-2147483649n], [2147483648n]])
        await assert.rejects(fn(...args), /input|bigint/);
    assert.equal(messages.length, before);
    const bad = fn(0n);
    reply({value: [1, 42]});
    await assert.rejects(bad, /zero payload/);
    const ambiguous = fn(0n);
    reply({value: [0, 42], error: ""});
    await assert.rejects(ambiguous, /invalid diagnostic/);
    backend.dispose();
    const unavailable = new BrowserCompiler({start() { throw new Error(); }});
    await assert.rejects(unavailable.compile(original), /module worker/);
    for (const timeoutMs of [0, 2147483648, NaN, -1, "100", 0.5])
        assert.throws(() => new BrowserCompiler({timeoutMs}), /budget/);
});
