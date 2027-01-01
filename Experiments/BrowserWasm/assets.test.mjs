// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import assert from "node:assert/strict";
import {createHash} from "node:crypto";
import test from "node:test";
import {loadCompiler} from "./bind.mjs";
import {image, standaloneImage} from "./fixtures.mjs";

const bytes = standaloneImage();
const expected = {length: bytes.length, sha256: createHash("sha256").update(bytes).digest("hex")};
const single = {
    profile: "standalone", assets: {"give-compiler.wasm": expected},
    createStandaloneCompiler: () => () => ({bytes: image(), offset: -1})
};
const pair = {
    profile: "values", assets: {"compiler.wasm": expected, "offset.wasm": expected},
    createWasmCompiler() {}, instantiateBrowserWasm() {}
};

test("check both compiler entries before starting a download", async t => {
    const network = t.mock.method(globalThis, "fetch", () => { throw new Error("Unexpected download"); });
    for (const invalid of [
        null, Object.create(expected), {...expected, sha256: 0}, {...expected, sha256: "0".repeat(63)},
        {...expected, length: 0}, {...expected, length: 0.5}, {...expected, length: 8 * 1024 * 1024 + 1}
    ]) {
        const assets = {...pair.assets, "offset.wasm": invalid};
        await assert.rejects(loadCompiler({...pair, assets}), /Invalid compiler package metadata for offset.wasm/);
    }
    await assert.rejects(loadCompiler({...single, assets: pair.assets}), /file list/);
    await assert.rejects(loadCompiler({...single, createStandaloneCompiler: 1}), /adapter/);
    assert.equal(network.mock.callCount(), 0);
});

test("accept a complete decoded compiler stream and omit request credentials and referrers", async t => {
    const requests = [];
    t.mock.method(globalThis, "fetch", async (url, options) => {
        requests.push([url.href, options]);
        const body = new ReadableStream({start(controller) {
            for (let i = 0; i < bytes.length; i += 3) controller.enqueue(bytes.slice(i, i + 3));
            controller.close();
        }});
        return new Response(body, {headers: {"Content-Length": "7", "Content-Encoding": "gzip"}});
    });
    const compile = await loadCompiler(single);
    assert.deepEqual(compile("int main(int n){return 42;}"), image());
    assert.equal(requests.length, 1);
    const [[url, options]] = requests;
    assert.equal(url, new URL("give-compiler.wasm", import.meta.url).href);
    const {signal, ...policy} = options;
    assert.equal(signal.aborted, false);
    assert.deepEqual(policy, {mode: "same-origin", redirect: "error", credentials: "omit", referrerPolicy: "no-referrer"});
});

test("snapshot the validated manifest before either request can change it", async t => {
    const entry = {...expected};
    const bundle = {...single, assets: {"give-compiler.wasm": entry}};
    t.mock.method(globalThis, "fetch", () => {
        entry.length = 1;
        entry.sha256 = "0".repeat(64);
        bundle.createStandaloneCompiler = () => { throw new Error("Unexpected adapter"); };
        return new Response(bytes);
    });
    const compile = await loadCompiler(bundle);
    assert.deepEqual(compile("int main(int n){return 42;}"), image());
});

test("reject partial and misrouted responses even if the bytes match", async t => {
    let next;
    t.mock.method(globalThis, "fetch", () => next);
    for (const [init, pattern] of [
        [{status: 206}, /Partial response.*give-compiler.wasm.*206/],
        [{headers: {"Content-Range": "bytes 0-1/*"}}, /Partial response.*give-compiler.wasm/],
        [{headers: {"Content-Type": "TEXT/HTML; charset=utf-8"}}, /HTML.*give-compiler.wasm/],
        ...["-1", "+1", "1,1", "1e2", "0x10", "", "9007199254740992"].map(length =>
            [{headers: {"Content-Length": length}}, /Invalid Content-Length.*give-compiler.wasm/]),
        [{headers: {"Content-Length": "1"}}, /Incomplete give-compiler.wasm/],
        [{headers: {"Content-Length": String(bytes.length + 1)}}, /exceeds its packaged length/]
    ]) {
        next = new Response(bytes, init);
        await assert.rejects(loadCompiler(single), pattern);
        assert.equal(next.bodyUsed, false);
    }
});

test("bound decoded bytes and report unreadable streams without trusting headers", async t => {
    let next;
    t.mock.method(globalThis, "fetch", () => next);
    const locked = new Response(bytes);
    const reader = locked.body.getReader();
    const broken = new Response(new ReadableStream({start(controller) {
        controller.enqueue(bytes.slice(0, 7));
        controller.error(new Error("transport detail"));
    }}));
    const long = new Response(new ReadableStream({start(controller) {
        controller.enqueue(bytes);
        controller.enqueue(Uint8Array.of(1));
        // The host must stop here without waiting for EOF.
    }}), {headers: {"Content-Encoding": "br", "Content-Length": "5"}});
    try {
        for (const [response, pattern] of [
            [locked, /Cannot read give-compiler.wasm/], [broken, /Cannot read give-compiler.wasm/],
            [new Response(bytes.subarray(1), {headers: {"Content-Length": String(bytes.length)}}), /Incomplete/],
            [long, /exceeds its packaged length/], [new Response(new Uint8Array(bytes.length)), /digest mismatch/]
        ]) {
            next = response;
            await assert.rejects(loadCompiler(single), pattern);
            if (next !== locked) assert.equal(next.body.locked, false);
        }
    } finally { reader.releaseLock(); }
});

test("abort the companion download on failure and keep the first file diagnostic", async t => {
    for (const bad of Object.keys(pair.assets)) {
        const calls = [];
        let aborted = 0;
        const network = t.mock.method(globalThis, "fetch", (url, {signal}) => {
            const name = url.pathname.split("/").at(-1);
            calls.push(name);
            if (name === bad) return new Response(null, {status: 404});
            return new Promise((_, reject) => signal.addEventListener("abort", () => {
                aborted++;
                reject(new Error("later failure"));
            }, {once: true}));
        });
        await assert.rejects(loadCompiler(pair), error => {
            assert.ok(error.message.includes(bad));
            assert.match(error.message, /HTTP 404/);
            return true;
        });
        assert.deepEqual(calls, Object.keys(pair.assets));
        assert.equal(aborted, 1);
        network.mock.restore();
    }
});

test("identify the compiler file on digest failure and allow a fresh load", async t => {
    t.mock.method(globalThis, "fetch", () => new Response(bytes));
    const digest = t.mock.method(crypto.subtle, "digest", async () => { throw new Error("provider detail"); });
    await assert.rejects(loadCompiler(single), /Cannot verify give-compiler.wasm.*Web Crypto/);
    digest.mock.restore();
    assert.equal(typeof await loadCompiler(single), "function");
});
