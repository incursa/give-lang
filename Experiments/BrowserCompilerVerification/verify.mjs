// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import assert from "node:assert/strict";
import { createHash } from "node:crypto";
import { readFileSync, writeFileSync } from "node:fs";
import { outcomes, verifyImage, verifyRefusal } from "./parity.mjs";
import { join } from "node:path";
import { pathToFileURL } from "node:url";

// Run the same raw ABI probe in both engines. Neither gets the answers.
function observe(programs) {
    return programs.map(({ name, image, inputs }) => {
        const bytes = Uint8Array.from(atob(image), c => c.charCodeAt(0));
        if (!WebAssembly.validate(bytes)) throw new Error(name + ": invalid image");
        const module = new WebAssembly.Module(bytes);
        if (WebAssembly.Module.imports(module).length) throw new Error(name + ": unexpected import");
        const names = WebAssembly.Module.exports(module).map(e => e.kind + ":" + e.name).sort();
        if (names.join(",") !== "function:main,function:run") throw new Error(name + ": wrong exports");
        const { run, main } = new WebAssembly.Instance(module).exports;
        return inputs.map(args => {
            if (run.length !== args.length || main.length !== args.length) throw new Error(name + ": wrong arity");
            const pair = run(...args);
            let result;
            try {
                result = main(...args);
            } catch (error) {
                if (!(error instanceof WebAssembly.RuntimeError)) throw error;
                result = "trap";
            }
            return [pair, result];
        });
    });
}

function compare(label, suite, actual) {
    assert.equal(actual.length, suite.length, label + " module count");
    const counts = outcomes.map(() => 0);
    for (const [i, sample] of suite.entries()) {
        assert.equal(actual[i].length, sample.Calls.length, sample.Name + " call count");
        for (const [j, { Args, Status, Value }] of sample.Calls.entries()) {
            assert.ok(Number.isInteger(Status) && Status >= 0 && Status < counts.length, sample.Name + " status");
            if (Status) assert.equal(Value, 0, sample.Name + " fault payload");
            assert.deepEqual(actual[i][j], [[Status, Value], Status === 0 ? Value : "trap"],
                label + " " + sample.Name + "(" + Args.join(",") + ")");
            counts[Status]++;
        }
    }
    if (core && suite.length === modules.length)
        assert.ok(counts.slice(0, 4).every(n => n > 0), "Missing core status");
    const verdict = suite.length === modules.length ? "PASS " : "PARTIAL ";
    console.log(verdict + label + " " + suite.length + "/" + modules.length +
        " modules. OK, " + outcomes.slice(1).join(", ") + ": " + counts.join(", "));
    return counts;
}

const [work, adapter, engine, executable, delivery] = process.argv.slice(2);
assert.ok(delivery === undefined || delivery === "intercept", "Unknown page delivery mode");
const read = name => readFileSync(join(work, name));
const load = name => import(pathToFileURL(join(adapter, name)));
const { loadProgram } = await load("playground.mjs");
const suite = JSON.parse(read("cases.json"));
const { modules, refusals, core } = suite;
assert.equal(typeof core, "boolean");
if (core) assert.ok(modules.length, "Missing execution corpus");
assert.ok(modules.length + refusals.length > 0, "No inputs to verify");

function kernel(file) {
    const module = new WebAssembly.Module(read(file));
    assert.deepEqual(WebAssembly.Module.imports(module), [], file);
    return new WebAssembly.Instance(module).exports;
}
async function compiler() {
    if (engine === "package") {
        const { createCompiler } = await load("host.mjs");
        return createCompiler(JSON.parse(read("browser.json")), kernel("digit.wasm"), kernel("integers.wasm"));
    }
    if (engine === "standalone") {
        const { createStandaloneCompiler } = await import(pathToFileURL(join(work, "BrowserWasm.Standalone.mjs")));
        const bytes = read("give-compiler.wasm");
        assert.ok(WebAssembly.validate(bytes));
        const module = new WebAssembly.Module(bytes);
        assert.deepEqual(WebAssembly.Module.imports(module), []);
        assert.deepEqual(WebAssembly.Module.exports(module).map(e => e.kind + ":" + e.name).sort(),
            ["function:errorOffset", "function:run", "memory:memory"]);
        assert.throws(() => createStandaloneCompiler(new WebAssembly.Module(read("compiler.wasm"))), /import-free/);
        const { memory, run, errorOffset } = new WebAssembly.Instance(module).exports;
        assert.equal(memory.grow(1), 16);
        const view = new Uint8Array(memory.buffer);
        for (const entry of [run, errorOffset]) {
            for (const malformed of [[0x80], [0xc0, 0xaf], [0xe2, 0x82], [0xed, 0xa0, 0x80], [0xf4, 0x90, 0x80, 0x80]]) {
                view.set(malformed);
                assert.deepEqual(entry(malformed.length), [5, 0]);
                assert.deepEqual([...view.subarray(0, malformed.length)], malformed);
            }
            for (const size of [-1, view.length + 1]) assert.deepEqual(entry(size), [5, 0]);
        }
        const encoder = new TextEncoder();
        for (const { Name, Source, At } of refusals) {
            const raw = encoder.encode(Source);
            view.set(raw);
            assert.deepEqual(run(raw.length), [0, 0], Name);
            assert.deepEqual(view.subarray(0, raw.length), raw, Name + " discarded source before diagnostics");
            assert.deepEqual(errorOffset(raw.length), [0, At], Name);
            assert.deepEqual(view.subarray(0, raw.length), raw, Name + " overwrote the rejected edit");
        }
        const emit = createStandaloneCompiler(module);
        for (const source of ["\ud800", "\udc00"]) assert.throws(() => emit(source), /Unicode/);
        assert.ok(emit(" ".repeat((1 << 20) + 1) + "int main(int n){return n;}").bytes.length);
        console.log("PASS import-free compiler ABI, invalid UTF-8 and UTF-16, buffer bounds and memory growth");
        return emit;
    }
    assert.equal(engine, "wasm");
    const { instantiateBrowserWasm } = await import(pathToFileURL(join(work, "BrowserWasm.mjs")));
    const { createWasmCompiler } = await load("compiler.mjs");
    const image = read("compiler.wasm"), diagnostics = read("offset.wasm");
    for (const [bytes, type] of [[image, "bytes"], [diagnostics, "int"]]) {
        assert.ok(WebAssembly.validate(bytes), "Invalid compiler entry");
        const module = new WebAssembly.Module(bytes);
        const imports = WebAssembly.Module.imports(module);
        assert.ok(imports.length && imports.every(i => i.kind === "function" && i.module === "give"));
        const sections = WebAssembly.Module.customSections(module, "give.browser.values");
        assert.equal(sections.length, 1);
        const signature = JSON.parse(new TextDecoder("utf-8", { fatal: true }).decode(sections[0]));
        assert.deepEqual(signature.inputs, ["text"]);
        assert.equal(signature.output, type);
    }

    const start = (a, b) => createWasmCompiler(instantiateBrowserWasm, a, b);
    assert.throws(() => start(diagnostics, image), /signature/);
    assert.throws(() => start(image.subarray(0, -1), diagnostics), WebAssembly.CompileError);
    const limited = instantiateBrowserWasm(image, { maxFrames: 1 });
    const source = modules[0]?.Source ?? refusals[0].Source;
    for (let i = 0; i < 2; i++)
        assert.throws(() => limited(source), /frame budget exceeded/);
    const emit = start(image, diagnostics);
    for (const invalid of ["\ud800", "\udc00", " ".repeat((1 << 20) + 1)])
        assert.throws(() => emit(invalid), /status 5/);
    console.log("PASS compiler Wasm signatures, corrupt images, frame budget, text limit and invalid UTF-16");
    return emit;
}

console.log("Compiler engine: " + engine);
const compile = await compiler();
const inputs = modules.map(sample => verifyImage(sample, compile(sample.Source), false));
const actual = observe(inputs);
if (modules.length) {
    compare("Node " + process.version, modules, actual);
    // The public loader is another consumer, never the source of the expected pair.
    for (const { Name, Image, Calls } of modules) {
        const bytes = Buffer.from(Image, "base64");
        const module = await loadProgram(bytes);
        for (const { Args, Status, Value } of Calls)
            assert.deepEqual(module.evaluate(...Args), { status: Status, value: Value, error: outcomes[Status] }, Name);
        await assert.rejects(loadProgram(bytes.subarray(0, -1)), /Invalid WebAssembly/);
        assert.throws(() => module.evaluate(...Calls[0].Args, 0), RangeError);
    }
    const imports = Buffer.from("0061736d01000000010401600000020701016d01660000", "hex");
    assert.ok(WebAssembly.validate(imports));
    await assert.rejects(loadProgram(imports), /import/);
    console.log("PASS loader, malformed images and arity checks");
}
if (core) {
    const unary = await loadProgram(Buffer.from(modules.find(s => s.Name === "utf16-edit-a").Image, "base64"));
    for (const arg of [1.25, NaN, Infinity, "1", 2147483648, -2147483649])
        assert.throws(() => unary.evaluate(arg), RangeError);

    // A stale image is still a well-formed module with the right export names.
    const stale = inputs.map(p => p.name === "utf16-edit-b"
        ? { ...p, image: inputs.find(q => q.name === "utf16-edit-a").image } : p);
    assert.throws(() => compare("stale", modules, observe(stale)), /stale utf16-edit-b/);
    const missedTrap = structuredClone(actual);
    const fault = modules.findIndex(p => p.Calls.some(c => c.Status !== 0));
    missedTrap[fault][modules[fault].Calls.findIndex(c => c.Status !== 0)][1] = 0;
    assert.throws(() => compare("trap", modules, missedTrap), /trap /);
    const swappedStatus = structuredClone(actual);
    const index = modules[fault].Calls.findIndex(c => c.Status !== 0);
    const status = modules[fault].Calls[index].Status;
    swappedStatus[fault][index][0][0] = status === 1 ? 2 : 1;
    assert.throws(() => compare("status", modules, swappedStatus), /status /);
    console.log("PASS argument, stale image, fault category and missing trap controls");
}

function checkRefusals(label, observed) {
    assert.equal(observed.length, refusals.length);
    const issues = [];
    let identical = 0;
    for (const [index, expected] of refusals.entries()) {
        try {
            verifyRefusal(expected, observed[index]);
            if (expected.Code && observed[index].offset === expected.ReferenceAt) identical++;
        } catch (error) {
            issues.push(label + " " + expected.Name + ": " + error.message);
        }
    }
    if (refusals.length) console.log(label + " matched Give refusals: " + (refusals.length - issues.length) +
        "/" + refusals.length + ". Identical reference offsets: " + identical + "/" +
        refusals.filter(r => r.Code).length);
    return issues;
}

const issues = checkRefusals("Node", refusals.map(r => compile(r.Source)));
function matchesRefusal(expected, received) {
    try { verifyRefusal(expected, received); return true; }
    catch (error) {
        if (error instanceof assert.AssertionError) return false;
        throw error;
    }
}

// Assert the comparator catches scalar indexing even if both producers
// agree on the same wrong location. A refusal may never leak a module.
for (const r of refusals) {
    if (!matchesRefusal(r, { offset: r.At })) {
        issues.push("Invalid expected offset for " + r.Name);
        continue;
    }
    assert.ok(!matchesRefusal(r, { offset: r.At + 1 }), r.Name);
    assert.ok(!matchesRefusal(r, { offset: r.At, bytes: new Uint8Array([0]) }), r.Name);
    const before = r.Source.slice(0, r.At);
    const scalars = Array.from(before).length;
    if (scalars !== r.At && scalars !== r.ReferenceAt && scalars !== r.KnownAt) {
        assert.ok(!matchesRefusal({ ...r, At: scalars }, { offset: scalars }), r.Name);
    }
}
if (modules.length) {
    const { Source, Image } = modules[0];
    compile(Source).bytes.fill(0);
    assert.equal(Buffer.from(compile(Source).bytes).toString("base64"), Image, "Recompile after edits and caller mutation");
}
if (executable) {
    const { bundle, testBrowser } = await import("./browser.mjs");
    const url = bundle(work, adapter, engine);
    // Keep a single compiler build and run the selected hosts in sequence.
    for (const browser of executable === "both" ? ["webkit", "chromium"] : [executable]) {
        const label = browser === "webkit" ? "WebKit" : "Chromium";
        try {
            const result = await testBrowser(work, url, browser, suite, observe, engine, delivery);
            const paths = [];
            const errors = result.errors.map(error => label + " " + error);
            for (const { path, accepted, rows, refusals: observed } of result.paths) {
                const host = label + " " + path;
                const entry = { path, programs: accepted.map(m => m.Name),
                    offsets: observed.map(r => r.offset ?? null) };
                // Preserve the actual image identity when a source the
                // reference rejects reaches the output of either compiler.
                for (const [index, result] of observed.entries()) {
                    if (!result.bytes?.length) continue;
                    const { Name, Repair } = refusals[index];
                    const image = Buffer.from(result.bytes);
                    const good = modules.find(m => m.Name === Repair);
                    (entry.unexpectedImages ??= []).push({
                        name: Name, size: image.length, sha256: createHash("sha256").update(image).digest("hex"),
                        result: result.result, sameAsRepair: good && image.toString("base64") === good.Image
                    });
                }
                try {
                    if (modules.length) entry.statuses = compare(host, accepted, rows);
                    errors.push(...checkRefusals(host, observed));
                } catch (error) {
                    errors.push(host + ": " + error.message);
                }
                paths.push(entry);
            }
            writeFileSync(join(work, engine + "-" + result.name + ".json"), JSON.stringify({
                version: result.version, origin: delivery ?? "file", editor: result.editorResult,
                paths, repeats: result.repeats, errors
            }, null, 2));
            issues.push(...errors);
        } catch (error) {
            issues.push(label + ": " + error.stack);
        }
    }
} else {
    console.log("UNTESTED browser (Node only)");
}
if (issues.length) throw new Error(issues.join("\n"));
