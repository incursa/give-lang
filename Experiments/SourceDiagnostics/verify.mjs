// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// The offline page and Node exercise the same compiler images and fixtures.
function check(condition, message) {
    if (!condition) throw new Error(message);
}

function result(actual, status, value, label) {
    check(Object.getPrototypeOf(actual) === Object.prototype && Reflect.ownKeys(actual).length === 2 &&
        Object.hasOwn(actual, "status") && Object.hasOwn(actual, "value") &&
        Object.is(actual.status, status) && Object.is(actual.value, value),
        label + " expected " + JSON.stringify({ status, value }) + ", got " + JSON.stringify(actual));
}

function refuses(call, type, label, reason) {
    try { call(); }
    catch (error) {
        if (error instanceof type && (!reason || reason.test(error.message))) return;
        throw error;
    }
    throw new Error("Expected refusal for " + label);
}

function sameBytes(actual, expected, label) {
    check(actual instanceof Uint8Array && actual.length === expected.length &&
        actual.every((byte, i) => byte === expected[i]), label + " returned different bytes");
}

export function verify({ load, createWasmCompiler, createStandaloneCompiler, read, fixtures, orderingOnly }) {
    const { points, examples, standalone } = fixtures;
    const cases = orderingOnly ? examples.filter(example => example.ordering) : examples;
    check(cases.length > 0 && points.length > 0, "Expected source cases and positions");
    const image = read("compiler.wasm");
    const diagnostics = read("offset.wasm");
    const compile = createWasmCompiler(load, image, diagnostics);
    refuses(() => createWasmCompiler(load, diagnostics, image), TypeError, "swapped compiler entries");
    const line = load(read("line.wasm"));
    const column = load(read("column.wasm"));
    const lineText = load(read("line-text.wasm"));
    let single;
    if (standalone) {
        const module = new WebAssembly.Module(read("give-compiler.wasm"));
        check(WebAssembly.Module.imports(module).length === 0, "Unexpected standalone imports");
        single = createStandaloneCompiler(module);
        refuses(() => createStandaloneCompiler(new WebAssembly.Module(image)), TypeError, "hosted module");
    }

    // Keep malformed input distinct from valid source with a compiler diagnostic.
    // In particular, encoding lone surrogates with replacement would move markers.
    for (const invalid of [undefined, null, 3, false, {}, [], "a\ud800b", "\udfff", "\ud800\ud800"]) {
        refuses(() => compile(invalid), Error, "hosted input", /Give status 5$/);
        if (single) refuses(() => single(invalid), TypeError, "standalone input");
        for (const entry of [line, column, lineText]) result(entry(invalid, 0), 5, null, "source type");
    }
    for (const entry of [line, column, lineText]) {
        for (const offset of [-1, 3, -2147483648, 2147483647])
            result(entry("\u{1f3b8}", offset), 4, null, "offset outside source");
        for (const offset of [null, false, "1", NaN, 1.5, 2 ** 32, -(2 ** 32)])
            result(entry("text", offset), 5, null, "offset type");
        result(entry("", 0), 0, entry === lineText ? "" : 0, "empty source after failure");
    }
    function locate(point, label) {
        result(line(point.text, point.offset), 0, point.line, label + " line");
        result(column(point.text, point.offset), 0, point.column, label + " column");
        result(lineText(point.text, point.offset), 0, point.lineText, label + " source line");
    }
    for (const point of points) locate(point, "offset " + point.offset);

    const mismatches = [];
    const accepted = [];
    for (const example of cases) {
        const { name, text, offset: expected } = example;
        const { bytes, offset } = compile(text);
        check(bytes instanceof Uint8Array, name + " expected compiler bytes");
        const other = single?.(text);
        if (single) {
            check(other.offset === offset, name + " standalone offset " + other.offset + " differs from hosted " + offset);
            sameBytes(other.bytes, bytes, name);
        }
        if (example.result === null) {
            check(bytes.length === 0, name + " published code on rejection");
            if (offset !== expected) {
                mismatches.push(name + " expected " + expected + ", got " + offset);
                continue;
            }
            const point = points.find(p => p.text === text && p.offset === offset);
            check(point, name + " missing reference location");
            locate(point, name);
        } else {
            check(offset === -1 && expected === -1, name + " reported an error for valid source");
            const instance = new WebAssembly.Instance(new WebAssembly.Module(bytes));
            check(instance.exports.main() === example.result, name + " returned the wrong result");
            accepted.push({ name, bytes, standalone: other?.bytes, snapshot: bytes.slice() });
        }
    }
    check(mismatches.length === 0, mismatches.join("\n"));
    check(accepted.length > 0 && accepted.length < cases.length, "Expected both success and refusal cases");
    // A later request must not overwrite a program already returned to the editor.
    for (const program of accepted) {
        sameBytes(program.bytes, program.snapshot, program.name);
        if (single) sameBytes(program.standalone, program.snapshot, program.name);
    }
    return "Passed " + points.length + " positions and " + cases.length + " compiler cases on " +
        (standalone ? "hosted and standalone browser Wasm." : "hosted browser Wasm.");
}
