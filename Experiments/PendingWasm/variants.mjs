// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Compile source edits in isolation. Exercise the emitted code directly so
// a scheduling rule in an adapter cannot make the controls pass.
import assert from "node:assert/strict";
import {spawnSync} from "node:child_process";
import {existsSync, mkdtempSync, readFileSync, rmdirSync, unlinkSync, writeFileSync} from "node:fs";
import {tmpdir} from "node:os";
import {join} from "node:path";
import {fixture} from "./wire-test.mjs";
import {run} from "../Runtime/Duplex/host.mjs";

const compiler = process.argv[2];
if (!compiler) throw Error("Expected a path to PendingWasm.dll");
const source = readFileSync(new URL("Prompt.gv", import.meta.url), "utf8");
const dir = mkdtempSync(join(tmpdir(), "give-pending-"));
function compile(name, text, refusal) {
    const input = join(dir, name + ".gv"), output = join(dir, name + ".wasm");
    writeFileSync(input, text, {flag: "wx"});
    try {
        const result = spawnSync("dotnet", [compiler, "--target", "wasm", "--duplex", input, output],
            {windowsHide: true, timeout: 30000, encoding: "utf8"});
        if (result.error) throw result.error;
        if (refusal) {
            assert.equal(result.status, 1, result.stderr);
            assert.match(result.stderr, refusal);
            assert(!existsSync(output));
            return;
        }
        assert.equal(result.status, 0, result.stderr);
        return readFileSync(output);
    } finally {
        unlinkSync(input);
        if (existsSync(output)) unlinkSync(output);
    }
}
const app = bytes => fixture(new WebAssembly.Module(bytes)).instantiate();
const packet = n => Buffer.from([0, 200, ...Buffer.from(String(n))]);
const rejected = [-1, 0];
try {
    const parallel = app(compile("Parallel", source.replace("serial prompt", "par prompt")));
    const {stdin: line, http: get, stdout: prompt, line: label} = parallel.start();
    assert.equal(label, "Quantity?");
    assert(line > 0 && get > 0 && prompt > 0);
    const serial = app(compile("Serial", source.replace("public int main", "public serial int main")));
    const start = serial.start();
    assert(start.stdout > 0);
    assert.deepEqual(start, {stdout: start.stdout, line: "Quantity?"});
    const reading = serial.complete(start.stdout);
    assert(reading.stdin > 0);
    assert.deepEqual(reading, {stdin: reading.stdin});
    const request = serial.complete(reading.stdin, 1, 4);
    assert(request.http > 0);
    assert.deepEqual(request, {http: request.http});
    new Uint8Array(serial.memory.buffer).set(packet(325));
    const price = serial.complete(request.http, 1, 5);
    assert.deepEqual(price, {stdout: price.stdout, line: 300});
    const total = serial.complete(price.stdout);
    assert.deepEqual(total, {stdout: total.stdout, line: 1200});
    assert.deepEqual(serial.complete(total.stdout), [8, 1200]);
    console.log("PASS par allows early input, serial main holds GET until input");

    const edited = source.replace("Quantity?", "数量? ")
        .replace("var discounted = price - 25;", `var second = GetText("price", 16);
    var extra = ParseInt(Require(second.success, second.body));
    var more = ParseInt(Console.ReadLine());
    var discounted = price + extra;
    Console.WriteLine("");`)
        .replace("quantity * discounted", "(quantity + more) * discounted");
    const bytes = compile("Repeated", edited);
    const module = app(bytes);
    const {http: firstGet, stdout: firstWrite, line: text} = module.start();
    assert.equal(text, "数量? ");
    const firstRead = module.complete(firstWrite).stdin;
    const secondRead = module.complete(firstRead, 1, 2).stdin;
    assert(secondRead > 0 && firstRead !== secondRead);
    assert.deepEqual(module.complete(firstRead, 1, 4), rejected);
    new Uint8Array(module.memory.buffer).set(packet(15));
    const secondGet = module.complete(firstGet, 1, 4).http;
    assert(secondGet > 0 && firstGet !== secondGet);
    assert.deepEqual(module.complete(firstGet, 1, 4), rejected);

    async function repeated(first, failure) {
        const inputs = ["2", "4"], prices = [first, 31], lines = [];
        const done = run(bytes, {
            readLine: () => inputs.shift(),
            http: new Map([["price", () => {
                const n = prices.shift();
                if (n === null) throw Error("Transport failed");
                return packet(n);
            }]]),
            writeLine: line => lines.push(line),
            log() {}
        });
        if (failure) await assert.rejects(done, failure);
        else assert.equal(await done, 276);
        assert.deepEqual(inputs, []);
        assert.deepEqual(prices, first === null ? [31] : []);
        assert.deepEqual(lines, ["数量? \n", "\n", ...(failure ? [] : ["46\n", "276\n"])]);
    }
    await repeated(15);
    await repeated("bad", /Invalid HTTP response/);
    await repeated(null, /Provider failure/);
    console.log("PASS repeated reads and GETs, stale replies, Unicode and empty lines, decoder and transport failures");

    compile("Endpoint", source.replace('"price"', '"other"'), /Only GET price/);
    compile("Limit", source.replace('"price", 16', '"price", 32'), /Only GET price/);
    compile("Unsupported", source.replace("price - 25", "price / 2"), /Unsupported pending operation/);
    console.log("PASS refused unsupported expressions and unauthorized GETs before writing an image");
} finally {
    rmdirSync(dir);
}
