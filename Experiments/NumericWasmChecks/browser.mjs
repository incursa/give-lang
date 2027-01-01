// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import assert from "node:assert/strict";
import {execFileSync} from "node:child_process";
import {fileURLToPath} from "node:url";
import {instantiateBrowserWasm} from "../Library/BrowserWasm.mjs";

const checks = fileURLToPath(new URL("./bin/Release/net10.0/NumericWasmChecks.dll", import.meta.url));
function invoke(args, input) {
    return execFileSync("dotnet", [checks, ...args], {input, maxBuffer: 64 << 20});
}
function lines(data) {
    return data.toString("utf8").trim().split(/\r?\n/).map(line => JSON.parse(line));
}
function load(image) {
    assert.ok(WebAssembly.validate(image));
    const module = new WebAssembly.Module(image);
    assert.deepEqual(WebAssembly.Module.exports(module), [{name: "run", kind: "function"}]);
    for (const binding of WebAssembly.Module.imports(module)) {
        assert.equal(binding.module, "give");
        assert.equal(binding.kind, "function");
    }
    return instantiateBrowserWasm(module);
}

// The compiler itself runs with the Give value host. Every program it
// produces must instantiate with no host at all.
function compiler(packageFile) {
    const examples = [
        ["public int main(){return 42;}", [[[], 0, 42]]],
        ["public int main(int n){return n+1;}", [[[10], 0, 11], [[2147483647], 1, 0]]],
        ["public int main(int a,int b){return a/b;}", [[[17, -5], 0, -3], [[1, 0], 2, 0], [[-2147483648, -1], 1, 0]]],
        ["public int main(int n){return 1<<n;}", [[[3], 0, 8], [[32], 3, 0]]],
        ["record P { int a; bool b; } int Pick(P p){return if(p.b){p.a}else{7};}" +
            "public int main(int n){return Pick(P(1/n,n>0));}", [[[0], 0, 7], [[1], 0, 1]]],
        ["public int main(){return 1+;}"],
        ["/*\u{1f3b8}*/ public int main(){return (3+4;}"],
        ["record A{int n;} record B{int n;} int F(A a){return a.n;} public int main(){return F(B(1));}"],
        ["public int main(int x){return x.unknown;}"],
        ["public int main(){return true;}"],
        ["/*\u{1f3b8}*/\r\npublic int main(int n){return Twice(n);} int Twice(int x){return x*2;}", [[[6], 0, 12]]]
    ];
    const sources = examples.map(([body]) => "namespace Sample; " + body);
    function evaluate(entry) {
        const image = invoke(["--emit-browser", packageFile, entry]);
        const run = load(image);
        const expected = lines(invoke(["--browser-reference", packageFile, entry], JSON.stringify(sources)));
        assert.equal(expected.length, sources.length);
        assert.throws(() => instantiateBrowserWasm(image, {maxFrames: 1})(sources[0]), /frame budget/);
        const results = sources.map((source, i) => {
            const {status, value} = run(source);
            const reference = expected[i];
            assert.equal(status, 0, source);
            assert.equal(reference.status, 0, source);
            assert.deepEqual(value instanceof Uint8Array ? Buffer.from(value) : value,
                typeof reference.value === "string" ? Buffer.from(reference.value, "base64") : reference.value, source);
            return value;
        });
        if (entry === "Browser.main" && process.argv.includes("--stress")) {
            // Delayed loop fields cross many producer frames. A large model
            // can reject an intermediate column, but must not exhaust the
            // native stack or change the result of the next compilation.
            const long = [128, 256, 512].map(n =>
                "namespace X; public int main(int x){return x" + "+1".repeat(n) + ";}");
            const reference = lines(invoke(["--browser-reference", packageFile, entry], JSON.stringify(long)));
            assert.equal(reference.length, long.length);
            for (const [i, source] of long.entries()) {
                const {status, value} = run(source);
                assert.equal(status, reference[i].status);
                assert.equal(value === null ? null : Buffer.from(value).toString("base64"), reference[i].value);
                if (value?.length) {
                    const instance = new WebAssembly.Instance(new WebAssembly.Module(value));
                    assert.deepEqual(instance.exports.run(1), [0, 1 + (128 << i)]);
                }
            }
            console.log("Long expression results matched checked execution at 128, 256 and 512 additions.");
        }
        assert.deepEqual(run(sources[0]), {status: 0, value: results[0]});
        console.log(entry + " matched checked execution for " + results.length + " sources (" + image.length + " bytes).");
        return results;
    }
    const modules = evaluate("Browser.main");
    const offsets = evaluate("Playground.ErrorOffset");
    let calls = 0;
    for (const [i, [body, vectors]] of examples.entries()) {
        if (!vectors) {
            assert.equal(modules[i].length, 0, body);
            assert.ok(offsets[i] >= 0 && offsets[i] <= sources[i].length, body);
            continue;
        }
        assert.equal(offsets[i], -1, body);
        assert.ok(WebAssembly.validate(modules[i]), body);
        const module = new WebAssembly.Module(modules[i]);
        assert.deepEqual(WebAssembly.Module.imports(module), []);
        assert.deepEqual(WebAssembly.Module.exports(module).map(x => x.name).sort(), ["main", "run"]);
        const {main, run} = new WebAssembly.Instance(module).exports;
        for (const [args, status, value] of vectors) {
            assert.deepEqual(run(...args), [status, value], body);
            if (status) assert.throws(() => main(...args), WebAssembly.RuntimeError);
            else assert.equal(main(...args), value);
            calls++;
        }
    }
    console.log(calls + " checked calls through Give-generated modules passed.");
}

function cases() {
    const statuses = new Set();
    const checked = lines(invoke(["--browser-cases"]));
    const bad = {int: [0.5, NaN, 2147483648, -2147483649, true], char: [-1, 0xd800, 0x110000],
        text: ["\ud800", "\udfff", "x".repeat((1 << 20) + 1)], bytes: [[], new Uint8Array((1 << 20) + 1)],
        bool: [1, "true"]};
    let count = 0;
    for (const {name, wasm, inputs, output, vectors} of checked) {
        const image = Buffer.from(wasm, "base64");
        const run = load(image);
        const decode = (port, value) => port === "bytes" && value !== null ?
            Uint8Array.from(Buffer.from(value, "base64")) : value;
        for (const {args, status, value} of vectors) {
            const actual = args.map((arg, i) => decode(inputs[i], arg));
            const before = structuredClone(actual);
            const result = run(...actual);
            assert.deepEqual(result, {status, value: decode(output, value)}, name + " vector " + count);
            assert.deepEqual(actual, before, name + " modified its inputs");
            if (result.value instanceof Uint8Array) {
                result.value.fill(0xa5);
                assert.deepEqual(run(...actual).value, decode(output, value), name + " exposed shared storage");
            }
            statuses.add(status);
            count++;
        }
        assert.deepEqual(run(null), {status: 5, value: null}, name + " bad arguments");
        for (const arg of bad[inputs[0]]) {
            const args = vectors[0].args.map((x, i) => decode(inputs[i], x));
            args[0] = arg;
            assert.deepEqual(run(...args), {status: 5, value: null}, name + " invalid " + inputs[0]);
        }
        if (name === "Add") {
            assert.throws(() => instantiateBrowserWasm(image, {maxFrames: 0}), RangeError);
            assert.throws(() => instantiateBrowserWasm(image.subarray(0, -1)), WebAssembly.CompileError);
            const other = Uint8Array.of(0, 97, 115, 109, 1, 0, 0, 0);
            assert.throws(() => instantiateBrowserWasm(other), /browser entry module/);
            const altered = Buffer.from(image);
            const index = altered.indexOf("give");
            assert.ok(index >= 0);
            altered[index] = 120;
            assert.throws(() => instantiateBrowserWasm(altered), /Unsupported browser entry import/);
        }
    }
    assert.deepEqual([...statuses].sort(), [0, 1, 2, 3, 4, 5]);
    console.log(checked.length + " browser modules matched " + count + " checked vectors and rejection checks.");
}

if (process.argv[2]) compiler(process.argv[2]);
else cases();
