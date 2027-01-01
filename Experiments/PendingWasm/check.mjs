// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import assert from "node:assert/strict";
import {spawn} from "node:child_process";
import {createHash} from "node:crypto";
import {readFileSync} from "node:fs";
import {fileURLToPath} from "node:url";
import {fixture} from "./wire-test.mjs";
import {serve} from "./serve.mjs";

const [image, browser] = process.argv.slice(2);
if (!browser) throw Error("Expected Calculator.wasm and a Chromium executable");
const bytes = readFileSync(image);
const digest = createHash("sha256").update(bytes).digest("hex");
const mod = new WebAssembly.Module(bytes);
assert.deepEqual(WebAssembly.Module.imports(mod), []);
assert.deepEqual(WebAssembly.Module.exports(mod).map(e => e.name), ["memory", "start", "complete"]);
console.log(process.version, bytes.length, "bytes", digest);
const {instantiate, resources} = fixture(mod);
const prompted = resources[0] === "stdout";
assert.deepEqual(resources, prompted
    ? ["stdout", "stdin", "http", "stdout", "stdout"]
    : ["stdin", "http", "stdout"]);

function execute(command, args, onData) {
    return new Promise((resolve, reject) => {
        const child = spawn(command, args, {windowsHide: true, timeout: 15000});
        let output = "", error = "";
        child.stdout.setEncoding("utf8").on("data", text => {
            output += text;
            onData?.(child, output);
        });
        child.stderr.setEncoding("utf8").on("data", text => error += text);
        child.on("error", reject);
        child.stdin.on("error", reject);
        child.on("close", (code, signal) => {
            if (code !== 0) reject(Error([code, signal, error, output].join("\n")));
            else resolve(output);
        });
    });
}

async function compare(cents, preview, total) {
    const {server, origin, requests} = await serve(image, cents);
    try {
        const expected = ["sha256 " + digest,
            ...(prompted ? ["start Console.WriteLine", "Quantity?", "start Give.Http.SendV3",
                "finish Console.WriteLine", "start Console.ReadLine"] : ["start Console.ReadLine", "start Give.Http.SendV3"]),
            "finish Give.Http.SendV3", "start Console.WriteLine", String(preview),
            "finish Console.WriteLine", "finish Console.ReadLine",
            ...(prompted ? ["start Console.WriteLine", String(total), "finish Console.WriteLine"] : []),
            "result " + total];
        let sent = false;
        const desktop = fileURLToPath(new URL("desktop.mjs", import.meta.url));
        const stdout = await execute(process.execPath, ["--single-threaded", desktop, image, origin, "--test"], (child, text) => {
            if (!sent && text.includes("\n" + preview + "\nfinish Console.WriteLine\n")) {
                sent = true;
                child.stdin.end("4\n");
            }
        });
        assert(sent);
        assert.deepEqual(stdout.trim().split(/\r?\n/), expected);
        assert.equal(requests(), 1);
        const html = await execute(browser, [
            "--headless", "--disable-gpu", "--disable-background-networking", "--no-first-run",
            "--js-flags=--single-threaded", "--dump-dom", origin + "/?test"
        ]);
        const events = html.match(/<pre id="trace"[^>]*>([^<]*)<\/pre>/)?.[1];
        assert.deepEqual(events?.trim().split(/\r?\n/), expected);
        assert(html.includes('id="preview">' + preview + " cents"));
        assert(html.includes('id="total">' + total + " cents"));
        if (prompted) assert(html.includes('for="quantity">Quantity?</label>'));
        assert.equal(requests(), 2);
        console.log("PASS desktop and browser, one HTTP GET each:", expected.slice(1).join(" -> "));
    } finally {
        server.close();
        server.closeAllConnections();
    }
}

// Exercise the exports without the host driver. Capture the IDs the
// module issues and replay earlier receipts against later pending writes.
const idle = {}, rejected = [-1, 0];
const terminal = (code, result = 0) => [code, result];
const value = n => [0, 200, ...Buffer.from(String(n))];
function protocol() {
    const app = instantiate();
    const reply = app.complete;
    assert.deepEqual(reply(1), rejected);
    const first = app.start();
    const {stdin: input, http, stdout: prompt} = first;
    assert(http > 0);
    if (prompted) {
        assert(prompt > 0 && prompt !== http);
        assert.deepEqual(first, {stdout: prompt, line: "Quantity?", http});
    } else {
        assert(input > 0 && input !== http);
        assert.deepEqual(first, {stdin: input, http});
    }
    assert.deepEqual(app.start(), rejected);
    for (const id of [0, -1, 999]) assert.deepEqual(reply(id), rejected);
    for (const status of [0, 2, 5]) assert.deepEqual(reply(http, status), rejected);
    function packet(bytes) {
        new Uint8Array(app.memory.buffer).set(bytes);
        return reply(http, 1, bytes.length);
    }
    function flush() {
        if (!prompted) return input;
        const turn = reply(prompt);
        assert(turn.stdin > 0);
        assert.deepEqual(turn, {stdin: turn.stdin});
        return turn.stdin;
    }
    return {reply, http, prompt, packet, flush};
}

function write(turn, expected) {
    assert(turn.stdout > 0);
    assert.deepEqual(turn, {stdout: turn.stdout, line: expected});
    return turn.stdout;
}

function controls() {
    const a = protocol(), b = protocol();
    const ar = a.flush(), br = b.flush();
    const aw = write(a.packet(value(325)), 300);
    assert.deepEqual(a.packet(value(600)), rejected);
    assert.deepEqual(b.reply(br, 1, 5), idle);
    const bw = write(b.packet(value(45)), 20);
    if (prompted) {
        assert.deepEqual(a.reply(a.prompt), rejected);
        const total = write(b.reply(bw), 100);
        assert.deepEqual(b.reply(bw), rejected);
        assert.deepEqual(b.reply(total), terminal(8, 100));
    } else assert.deepEqual(b.reply(bw), terminal(8, 100));
    assert.deepEqual(a.reply(aw), idle);
    const result = a.reply(ar, 1, 4);
    if (prompted) {
        const total = write(result, 1200);
        assert.deepEqual(a.reply(aw), rejected);
        assert.deepEqual(a.reply(total), terminal(8, 1200));
    } else assert.deepEqual(result, terminal(8, 1200));
    assert.deepEqual(a.reply(ar, 1, 4), rejected);

    for (const packet of [[0], [1, 148, 53], [0, 200, 0xff], [0, 200, 65], [0, 200, ...Array(17).fill(49)]]) {
        const bad = protocol(), read = bad.flush();
        assert.deepEqual(bad.packet(packet), idle);
        assert.deepEqual(bad.reply(read, 1, 4), terminal(-4));
    }
    for (const length of [-1, 2147483647]) {
        const bad = protocol(), read = bad.flush();
        assert.deepEqual(bad.reply(bad.http, 1, length), idle);
        assert.deepEqual(bad.reply(read, 1, 4), terminal(-4));
    }
    const failed = protocol(), input = failed.flush();
    assert.deepEqual(failed.reply(failed.http, 3), idle);
    assert.deepEqual(failed.reply(input, 1, 1), terminal(-3));
    const overflow = protocol(), first = overflow.flush();
    assert.deepEqual(overflow.packet(value(-2147483648)), idle);
    assert.deepEqual(overflow.reply(first, 1, 1), terminal(-2));
    const late = protocol(), second = late.flush();
    const pending = write(late.packet(value(325)), 300);
    assert.deepEqual(late.reply(second, 1, 2147483647), idle);
    assert.deepEqual(late.reply(pending), terminal(-2));
    const display = protocol();
    assert.deepEqual(display.reply(display.flush(), 1, 0), idle);
    assert.deepEqual(display.reply(write(display.packet(value(100)), 75), 3), terminal(-3));
    const invalid = protocol();
    assert.deepEqual(invalid.reply(invalid.flush(), 5), idle);
    assert.deepEqual(invalid.reply(write(invalid.packet(value(325)), 300)), terminal(-5));
    console.log("PASS reversed replies, isolation, stale completions, invalid input, HTTP errors, overflow and write settlement");
}

function promptControls() {
    const early = protocol();
    assert.deepEqual(early.packet(value(325)), idle); // price ready before prompt flush
    const both = early.reply(early.prompt);
    const {stdin: read, stdout: price} = both;
    assert(read > 0 && price > 0);
    assert.equal(new Set([early.prompt, early.http, read, price]).size, 4);
    assert.deepEqual(both, {stdin: read, stdout: price, line: 300});
    assert.deepEqual(early.reply(read, 1, 4), idle);
    const total = write(early.reply(price), 1200);
    assert.deepEqual(early.reply(price), rejected);
    assert.deepEqual(early.reply(total, 3), terminal(-3));

    const failed = protocol();
    assert.deepEqual(failed.reply(failed.prompt, 3), idle); // drain HTTP, never request input
    assert.deepEqual(failed.packet(value(325)), terminal(-3));
    const buffered = protocol();
    assert.deepEqual(buffered.packet(value(325)), idle);
    assert.deepEqual(buffered.reply(buffered.prompt, 3), terminal(-3));
    console.log("PASS prompt before read, held price receipt, failed prompt in both orders, failed total receipt");
}
controls();
if (prompted) promptControls();
await compare(325, 300, 1200);
await compare(176, 151, 604);
