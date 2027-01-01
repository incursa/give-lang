// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import assert from "node:assert/strict";
import {readFileSync} from "node:fs";
import {join} from "node:path";
import {pathToFileURL} from "node:url";
import {createBoundCompiler} from "./binding.mjs";

const [directory, backend] = process.argv.slice(2);
const {createStandaloneCompiler} = await import(pathToFileURL(join(backend, "BrowserWasm.Standalone.mjs")));
const load = name => readFileSync(join(directory, name));
function moduleFor(bytes) {
    const module = new WebAssembly.Module(bytes);
    assert.deepEqual(WebAssembly.Module.imports(module), []);
    return module;
}
const binder = moduleFor(load("binding.wasm"));
const compiler = moduleFor(load("compiler.wasm"));
const bind = createStandaloneCompiler(binder);
const emit = createStandaloneCompiler(compiler);
const samples = JSON.parse(load("inputs.json"));
const raw = new WebAssembly.Instance(binder).exports;
const text = new TextEncoder();
let emitted = 0;
let observed;
const compile = createBoundCompiler(source => {
    observed = bind(source);
    return observed;
}, source => {
    emitted++;
    return emit(source);
});

let accepted = 0, refused = 0, unsupported = 0, programs = 0;
for (const {Name, Source, Report, Offset, RequireProgram, Arguments, Result} of samples) {
    const before = emitted;
    const result = compile(Source);
    assert.deepEqual(Buffer.from(observed.bytes), Buffer.from(Report, "base64"), Name + " report");
    const {read, written} = text.encodeInto(Source, new Uint8Array(raw.memory.buffer));
    assert.equal(read, Source.length);
    assert.deepEqual(raw.errorOffset(written), [0, Offset], Name + " offset");
    if (Offset >= 0) {
        assert.equal(emitted, before, Name + " reached emitter");
        assert.equal(result.stage, "binding");
        assert.equal(result.offset, Offset);
        assert.equal(result.bytes.length, 0);
        if (result.binding.status === "unsupported") unsupported++;
        else refused++;
        continue;
    }
    accepted++;
    assert.equal(emitted, before + 1);
    assert.equal(result.stage, "emission");
    assert.equal(result.binding.status, "accepted");
    assert.deepEqual(result.bytes, emit(Source).bytes, Name + " emitter image");
    if (!result.bytes.length) {
        assert.equal(RequireProgram, false, Name + " should produce a program");
        assert.ok(result.offset >= 0 && result.offset <= Source.length);
        console.log("Bound in Give, outside emitter coverage", Name, result.offset);
        continue;
    }
    assert.equal(result.offset, -1);
    const program = new WebAssembly.Instance(moduleFor(result.bytes)).exports;
    assert.deepEqual(program.run(...Arguments), [0, Result], Name + " checked execution");
    assert.equal(program.main(...Arguments), Result, Name + " result");
    programs++;
}
assert.ok(accepted > 0 && refused > 0 && unsupported > 0 && programs > 0);
assert.equal(accepted, emitted);

// Malformed transport must stop before the next stage even when the text is valid.
const sample = samples.find(s => s.RequireProgram);
const valid = Buffer.from(sample.Report, "base64");
const corrupt = [
    valid.subarray(0, 31),
    Uint8Array.from(valid, (b, i) => i === 2 ? 0 : b),
    Uint8Array.from(valid, (b, i) => i === 3 ? 9 : b),
    Uint8Array.from(valid, (b, i) => i === 4 ? 255 : b),
    Uint8Array.from(valid, (b, i) => i === 28 ? 1 : b)
];
for (const bytes of corrupt) {
    const invalid = createBoundCompiler(() => ({bytes, offset: -1}), () => assert.fail("unexpected emission"));
    assert.throws(() => invalid(sample.Source), TypeError);
}
assert.throws(() => compile(null), TypeError);
assert.throws(() => compile("\ud800"), TypeError);
assert.deepEqual(compile(sample.Source).bytes, emit(sample.Source).bytes);
console.log(`PASS standalone binding and emission | ${accepted} accepted, ${refused} refused, ${unsupported} unsupported, ${programs} executed, ${corrupt.length} invalid reports rejected`);
