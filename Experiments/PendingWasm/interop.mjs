// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Exercise the real driver and grants with three independently compiled entries.
import assert from "node:assert/strict";
import {readFileSync} from "node:fs";
import {join} from "node:path";
import {load, run} from "../Runtime/Duplex/host.mjs";

const folder = process.argv[2] ?? ".";
const bytes = name => readFileSync(join(folder, name + ".wasm"));
const packet = n => Buffer.from([0, 200, ...Buffer.from(String(n))]);
const calculator = bytes("Calculator");
const program = load(calculator);
const stock = load(bytes("Stock"));
const notice = load(bytes("Notice"));
assert.equal(program.manifest.entry, "Calculator.main");
assert.equal(stock.manifest.entry, "Warehouse.main");
assert.deepEqual(stock.manifest.operations.map(op => op.resource), ["http", "stdout", "stdout"]);
assert.deepEqual(notice.manifest.operations.map(op => op.resource), ["stdout"]);

const messages = [];
const writeLine = line => messages.push(line);
assert.equal(await notice.run({writeLine}), 0);
assert.deepEqual(messages.splice(0), ["Dispatch ready\n"]);
const inventory = new Map([["stock", () => packet(18)]]);
assert.equal(await stock.run({writeLine, http: inventory}), 15);
assert.deepEqual(messages.splice(0), ["Available after reservation\n", "15\n"]);
console.log("PASS Notice used only stdout. Warehouse used stock and stdout, returning 15.");

// A host can bind the same image to different providers without changing
// routing or sharing input cursors. Both instances reuse the same IDs.
async function session(input, cents) {
    const lines = [];
    const result = await program.run({
        writeLine: line => lines.push(line),
        readLine: () => String(input),
        http: new Map([["price", async () => packet(cents)]])
    });
    assert.deepEqual(lines, ["Quantity?\n", (cents - 25) + "\n", result + "\n"]);
    return result;
}
assert.deepEqual(await Promise.all([session(2, 325), session(4, 176)]), [600, 604]);
console.log("PASS shared compiled module, private invocation grants and results");

let effects = 0;
const providers = {
    readLine() { effects++; return "4"; },
    writeLine() { effects++; },
    http: new Map([["price", () => { effects++; return packet(325); }]])
};
await assert.rejects(stock.run(providers), /Missing grant.*stock/);
await assert.rejects(program.run({...providers, http: inventory}), /Missing grant.*price/);
await assert.rejects(program.run({...providers, readLine: undefined}), /Missing grant.*ReadLine/);
await assert.rejects(program.run({...providers, writeLine: undefined}), /Missing grant.*WriteLine/);

// Substitute equal-length descriptor fields without modifying Wasm code.
async function refuse(before, after, expected) {
    const copy = Buffer.from(calculator);
    const offset = copy.indexOf(before);
    assert(offset >= 0 && before.length === after.length);
    copy.write(after, offset);
    await assert.rejects(run(copy, providers), expected);
}
await refuse("give.host", "give.none", /one give.host/);
await refuse('"version":1', '"version":2', /Unsupported give.host version/);
await refuse("Give.Console.WriteLine", "Give.Console.WriteElse", /Unsupported operation/);
await refuse("stdout", "stderr", /Unsupported operation/);
await refuse('"maxBytes":16', '"maxBytes":17', /Unsupported HTTP/);
const httpId = program.manifest.operations.find(op => op.resource === "http").id;
const unknown = String(httpId).replace(/.$/, n => String((Number(n) + 1) % 10));
await refuse('"id":' + httpId + ',', '"id":' + unknown + ',', /Unknown, repeated or conflicting/);
assert.equal(effects, 0);
console.log("PASS incompatible contracts, missing grants and invalid second request produced zero host effects");

let reads = 0;
const attempted = [];
await assert.rejects(program.run({
    http: new Map([["price", () => packet(325)]]),
    readLine() { reads++; return "4"; },
    writeLine(line) { attempted.push(line); throw Error("Unavailable output"); }
}), /Provider failure/);
assert.deepEqual(attempted, ["Quantity?\n"]);
assert.equal(reads, 0);
console.log("PASS failed prompt left the buffered line untouched");
