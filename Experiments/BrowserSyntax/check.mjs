// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import assert from "node:assert/strict";
import {readFileSync} from "node:fs";
import {join} from "node:path";
import {pathToFileURL} from "node:url";

const [images, results, compiler, browser] = process.argv.slice(2);
if (!compiler) throw new Error("Supply the syntax modules, check results and compiler artifact directories.");
const client = pathToFileURL(join(images, "syntax.mjs"));
assert.deepEqual(readFileSync(client), readFileSync(new URL("./syntax.mjs", import.meta.url)));
const {createBrowserSyntax, loadBrowserSyntax} = await import(client);
const runtime = join(compiler, "BrowserWasm.mjs");
const adapter = join(compiler, "compiler.mjs");
const {instantiateBrowserWasm} = await import(pathToFileURL(runtime));
const {createWasmCompiler} = await import(pathToFileURL(adapter));
const {loadProgram} = await import(pathToFileURL(join(compiler, "playground.mjs")));
const read = name => readFileSync(join(images, name + ".wasm"));
const generator = read("Generation.BrowserLibrary"), problem = read("Generation.BrowserDiagnostic");
const generate = instantiateBrowserWasm(generator);
const diagnose = instantiateBrowserWasm(problem);
const library = readFileSync(join(images, "Syntax.gv"), "utf8");
assert.deepEqual(generate(0), {status: 0, value: library});
assert.deepEqual(diagnose(0), {status: 0, value: ""});
for (const [example, reason] of [[2, "duplicate kind"], [25, "group signature"]]) {
    assert.deepEqual(diagnose(example), {status: 0, value: reason});
    assert.deepEqual(generate(example), {status: 0, value: ""});
}
assert.deepEqual(generate(-1), {status: 4, value: null});
assert.deepEqual(diagnose(26), {status: 4, value: null});
console.log("PASS browser generator reproduced Syntax.gv and refused malformed schemas.");

const modules = {
    source: read("Pilot.BrowserSource"), preview: read("Pilot.BrowserPreview"),
    occurrence: read("Pilot.BrowserOccurrence"), edit: read("Pilot.BrowserEdit")
};
const requests = [];
const syntax = await loadBrowserSyntax(instantiateBrowserWasm, {request(url) {
    assert.equal(new URL(".", url).href, new URL(".", client).href);
    requests.push(url.href);
    return new Response(readFileSync(url));
}});
assert.equal(new Set(requests).size, 4);
await assert.rejects(loadBrowserSyntax(instantiateBrowserWasm, {request(url) {
    if (url.href.endsWith("Edit.wasm")) return new Response(null, {status: 404});
    return new Response(readFileSync(url));
}}), /Pilot\.BrowserEdit\.wasm .*404/);
await assert.rejects(loadBrowserSyntax(instantiateBrowserWasm, {request(url) {
    if (url.href.endsWith("Source.wasm")) return new Response(modules.preview);
    if (url.href.endsWith("Preview.wasm")) return new Response(modules.source);
    return new Response(readFileSync(url));
}}), TypeError);
console.log("PASS relative module URLs, missing image and swapped source and preview refusals.");
const emit = readFileSync(join(compiler, "compiler.wasm"));
const diagnostic = readFileSync(join(compiler, "offset.wasm"));
const standalone = join(compiler, "BrowserWasm.Standalone.mjs");
const {createStandaloneCompiler} = await import(pathToFileURL(standalone));
const image = readFileSync(join(compiler, "give-compiler.wasm"));
const compileStandalone = createStandaloneCompiler(new WebAssembly.Module(image));
const compileHosted = createWasmCompiler(instantiateBrowserWasm, emit, diagnostic);
function compile(text) {
    const hosted = compileHosted(text);
    const standalone = compileStandalone(text);
    if (hosted.offset === -1) assert.deepEqual(standalone, hosted);
    else {
        // The hosted pair exports only bytes and offset. Check the additional
        // standalone diagnostic against the Give entry for this source below.
        const {diagnostic, ...pair} = standalone;
        assert.deepEqual(pair, hosted, "Standalone and hosted compiler disagreement");
        assert.ok(diagnostic && diagnostic.end >= pair.offset && diagnostic.end <= text.length);
    }
    return standalone;
}
const cases = JSON.parse(readFileSync(join(results, "cases.json"), "utf8"));
const previews = new Map();

function edit(name, marker, skip, replacement) {
    const {steps, text} = previews.get(name);
    const offset = text.lastIndexOf(marker);
    assert.notEqual(offset, -1, name);
    return syntax.edit(steps, text, offset + skip, replacement);
}

function sequential() {
    const steps = "? group ? group +";
    const original = syntax.preview(steps);
    const first = original.text.indexOf("*/)") + 2;
    const second = original.text.lastIndexOf("*/)") + 2;
    assert.equal(compile(original.text).offset, first);
    const one = syntax.edit(steps, original, first, "12", false);
    const moved = compile(one.text).offset;
    assert.equal(moved, second + 2);
    assert.equal(one.events[syntax.locate(steps, one, moved)].token.missing, true);
    assert.throws(() => syntax.edit(steps, one, second, "30"), {status: 4});
    assert.throws(() => syntax.locate(steps, one.text, moved), {status: 4});
    assert.throws(() => syntax.locate(steps, {...one}, moved), TypeError);
    assert.throws(() => syntax.locate("x", one, moved), TypeError);
    const result = syntax.edit(steps, one, moved, "30");
    const other = syntax.edit(steps, one, moved, "71");
    assert.notEqual(result.text, other.text);
    assert.ok(other.text.includes("(/* value */12) + (/* value */71)"));
    assert.equal(one.events.filter(e => e.token.missing).length, 1);
    assert.deepEqual(syntax.preview(steps), original);
    return result;
}

const edits = {
    sequential,
    edited: () => edit("shared", "p.x", 2, "y"),
    filled: () => edit("missing", "*/;", 2, "12"),
    repaired: () => edit("skipped", "@0", 0, "19"),
    smaller: () => edit("range", "2147483648", 9, "7")
};

function checkPositions(doc, lines) {
    const positions = [];
    for (let line = 0; line < lines.length; line++) {
        const start = lines[line], end = lines[line + 1] ?? doc.text.length + 1;
        for (let i = start; i < end; i++) {
            const expected = {line, column: i - start};
            assert.deepEqual(syntax.positionAt(doc, i), expected);
            assert.equal(syntax.offsetAt(doc, line, i - start), i);
            positions.push(expected);
        }
        assert.throws(() => syntax.offsetAt(doc, line, end - start), RangeError);
    }
    for (const [i, event] of doc.events.entries()) {
        assert.deepEqual(syntax.range(doc, i), {start: positions[event.start], end: positions[event.end]});
        assert.deepEqual(syntax.range(doc, i, true),
            {start: positions[event.fullStart], end: positions[event.fullEnd]});
    }
    assert.throws(() => syntax.offsetAt(doc, lines.length, 0), RangeError);
}

let programs = 0, errors = 0;
for (const {name, steps, preview, lines, offset, x, y, expected, change, errorSlot, checkoutSpan} of cases) {
    const initial = steps ? syntax.preview(steps) : edits[name]();
    const doc = change ? syntax.edit(steps, initial, change.offset, change.text) : initial;
    assert.deepEqual(doc, preview, name + " source map");
    checkPositions(doc, lines);
    if (steps && !change) {
        previews.set(name, {steps, text: doc.text});
        if (doc.events.some(e => e.token.missing || e.token.skipped))
            assert.throws(() => syntax.source(steps), {status: 4});
        else assert.equal(syntax.source(steps), doc.text, name);
    }
    const result = compile(doc.text);
    assert.equal(result.offset, offset, name + " offset");
    if (offset !== -1) {
        assert.equal(result.bytes.length, 0, name);
        const {code, message, end} = result.diagnostic;
        assert.deepEqual(Buffer.from(`${offset} ${end - offset} ${code} ${message}`),
            readFileSync(join(results, name + ".diagnostic")), name + " diagnostic");
        const selected = syntax.locate(steps, doc, result.offset);
        const row = doc.events[selected];
        assert.equal(row.slot, errorSlot, name);
        assert.equal(row.start - row.token.skipped.length, offset);
        assert.equal(row.token.missing, ["missing", "nestedHole", "groupedHole", "groupedSumHole", "missingType", "missingIndex"].includes(name));
        if (name === "badGenericField" || name === "arrayArgument") {
            assert.equal(checkoutSpan.start, row.start);
            assert.equal(checkoutSpan.end, name === "badGenericField" ? row.end : row.start);
            assert.equal(end, row.end);
            assert.equal(code, name === "badGenericField" ? "GB203" : "GB214");
        } else if (checkoutSpan) {
            assert.equal(checkoutSpan.start, checkoutSpan.end);
            const other = doc.events[syntax.locate(steps, doc, checkoutSpan.start)];
            assert.equal(other.slot, "close");
            assert.equal(other.start, checkoutSpan.start);
        }
        const {start} = syntax.range(doc, selected);
        assert.equal(syntax.offsetAt(doc, start.line, start.column) - row.token.skipped.length, result.offset);
        if (name === "badGenericField") {
            const restored = syntax.edit(steps, doc, offset, "value");
            assert.deepEqual(restored, initial);
            assert.deepEqual(Buffer.from(compile(restored.text).bytes), readFileSync(join(results, "nestedGeneric.wasm")));
        }
        errors++;
        continue;
    }
    assert.deepEqual(Buffer.from(result.bytes), readFileSync(join(results, name + ".wasm")), name + " bytes");
    const program = await loadProgram(result.bytes);
    assert.equal(program.arity, 2);
    const value = program.evaluate(x, y);
    if (expected === null) {
        assert.deepEqual(value, {status: 1, value: 0, error: "Overflow"});
        assert.throws(() => program.main(x, y), WebAssembly.RuntimeError);
    } else {
        assert.deepEqual(value, {status: 0, value: expected, error: null}, name);
        assert.equal(program.main(x, y), expected, name);
    }
    programs++;
}
assert.ok(programs > 0 && errors > 0);
console.log("PASS " + programs + " hosted and standalone modules and " + errors + " refusals matched the reference runs.");

const {steps, text} = previews.get("shared");
const shared = syntax.preview(steps);
const first = text.indexOf("p.x") + 2, last = text.lastIndexOf("p.x") + 2;
assert.notEqual(syntax.locate(steps, text, first), syntax.locate(steps, text, last));
assert.equal(syntax.locate(steps, text, -1), -1);
assert.equal(syntax.locate(steps, text, text.length), shared.events.length - 1);
assert.equal(shared.events[syntax.locate(steps, text, text.indexOf("🧮") + 1)].token.text, "public");
assert.ok(Object.isFrozen(shared) && Object.isFrozen(shared.events) && Object.isFrozen(shared.events[0].token));
for (const bad of [-1, 0.5, NaN, Infinity, null, "0", undefined]) {
    assert.throws(() => syntax.positionAt(shared, bad), RangeError);
    assert.throws(() => syntax.offsetAt(shared, bad, 0), RangeError);
    assert.throws(() => syntax.offsetAt(shared, 0, bad), RangeError);
    assert.throws(() => syntax.range(shared, bad), RangeError);
}
assert.throws(() => syntax.positionAt(shared, text.length + 1), RangeError);
assert.throws(() => syntax.range(shared, shared.events.length), RangeError);
assert.throws(() => syntax.range(shared, 0, "true"), TypeError);
const other = createBrowserSyntax(instantiateBrowserWasm, modules);
for (const invalid of [text, {...shared}, other.preview(steps)]) {
    assert.throws(() => syntax.positionAt(invalid, 0), TypeError);
    assert.throws(() => syntax.offsetAt(invalid, 0, 0), TypeError);
    assert.throws(() => syntax.range(invalid, 0), TypeError);
}
// Simulate damaged reports from a mismatched producer. Keep a valid Wasm
// signature so the adapter has to reject the observation itself.
const report = instantiateBrowserWasm(modules.preview)(steps).value;
const prefix = text.length + ":" + text;
assert.ok(report.startsWith(prefix));
for (const value of [
    report.slice(0, -1),
    report.replace("namespace", "namespAce"),
    prefix + report.slice(prefix.length).replace(/^-1:/, "0:"),
    prefix + report.slice(prefix.length).replace(/^(?:-?\d+:){4}/, "-1:0:0:1:"),
    report.replace("5:Token", "5:Other")
]) {
    assert.notEqual(value, report);
    const damaged = createBrowserSyntax(() => () => ({status: 0, value}), modules);
    assert.throws(() => damaged.preview(steps), TypeError);
}
console.log("PASS UTF-16 positions, exact node ranges, foreign snapshots and damaged reports.");
for (const bad of ["", "x y", "group", "x @ +", "x ? +", "x 1; +", "x *", "x total", "y pair", "wrap", "unwrap", "payload", "left", "right",
    "x type? id", "int empty @ append 0 at", "x x id", "int empty append", "x empty", "x arrayType", "box", "count", "at"])
    assert.throws(() => syntax.source(bad), {status: 4});
assert.throws(() => syntax.locate(steps, edits.edited().text, first), {status: 4});
assert.throws(() => syntax.locate(steps, text, text.length + 1), {status: 4});
assert.throws(() => syntax.edit(steps, text, last, "x + y"), {status: 4});
assert.throws(() => syntax.edit(steps, text, first - 1, "y"), {status: 4});
assert.throws(() => createBrowserSyntax(instantiateBrowserWasm, {...modules, source: diagnostic}), TypeError);
assert.throws(() => createBrowserSyntax(instantiateBrowserWasm, {...modules, preview: modules.preview.subarray(0, 7)}),
    WebAssembly.CompileError);
assert.deepEqual(syntax.preview(steps), shared);
console.log("PASS browser occurrence identity, recovery, stale snapshots, input and image refusals.");

if (browser) {
    const {smoke} = await import("./smoke.mjs");
    smoke(browser, runtime, adapter, standalone, client, {...modules, emit, diagnostic, image, generator, problem}, library);
}
