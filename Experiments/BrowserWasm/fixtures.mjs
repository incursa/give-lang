// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Independent, engine-valid fixtures for the two public entry points.
import {strict as assert} from "node:assert";

function size(n) { return n < 128 ? [n] : [128 | (n & 127), ...size(n >>> 7)]; }

export function image({input = 127, arity = 1, mainArity = arity, reverse,
        runType = 127, mainType = 127, status = 0, value = 42,
        wrongIndex, extra, imported, start, memory, table, global, trap, loop} = {}) {
    const bytes = [0, 97, 115, 109, 1, 0, 0, 0];
    const section = (id, data) => bytes.push(id, ...size(data.length), ...data);
    const parameters = n => [...size(n), ...Array(n).fill(input)];
    section(1, [start ? 3 : 2, 96, ...parameters(arity), 2, 127, runType, 96, ...parameters(mainArity), 1, mainType,
        ...start ? [96, 0, 0] : []]);
    if (imported) section(2, [1, 1, 97, 1, 98, 0, 1]);
    section(3, [start ? 3 : 2, 0, 1, ...start ? [2] : []]);
    if (table) section(4, [1, 112, 0, 0]);
    if (memory) section(5, [1, ...Array.isArray(memory) ? memory : [1, 1, 1]]);
    if (global) section(6, [1, 127, 1, 65, global === true ? 0 : global, 11]);
    const run = Number(Boolean(imported)), main = run + 1;
    const checked = [3, ...Buffer.from("run"), 0, wrongIndex ? main : run];
    const plain = [4, ...Buffer.from("main"), 0, main];
    section(7, [extra ? 3 : 2, ...reverse ? [...plain, ...checked] : [...checked, ...plain],
        ...extra ? [1, 120, 0, run] : []]);
    if (start) section(8, [main + 1]);
    function constant(type) {
        if (type === 125) return [67, 0, 0, 0, 0];
        return [type === 126 ? 66 : 65, value];
    }
    function body(instructions) { return [instructions.length + 2, 0, ...instructions, 11]; }
    const runCode = trap ? [0] : loop ? [3, 64, 12, 0, 11, 0] : [65, status & 127, ...constant(runType)];
    section(10, [start ? 3 : 2, ...body(runCode), ...body(constant(mainType)), ...start ? body([0]) : []]);
    const raw = Uint8Array.from(bytes);
    assert.ok(WebAssembly.validate(raw), "Invalid test fixture");
    return raw;
}

// Include an unexported identity on the sequence type and vary the
// declarations independently of the Give emitter. Every fixture validates.
export function sequenceImage({cell = 126, mutable = 1, repeat, port = [0x63, 0], expose} = {}) {
    const bytes = [0, 97, 115, 109, 1, 0, 0, 0];
    const section = (id, data) => bytes.push(id, data.length, ...data);
    const array = [0x5e, cell, mutable], first = repeat ? 2 : 1;
    section(1, [first + 3, ...array, ...repeat ? array : [],
        96, 1, ...port, 1, ...port, 96, 1, ...expose ? port : [127], 2, 127, 127, 96, 1, 127, 1, 127]);
    section(3, [3, first, first + 1, first + 2]);
    section(7, [2, 3, ...Buffer.from("run"), 0, 1, 4, ...Buffer.from("main"), 0, 2]);
    section(10, [3, 4, 0, 32, 0, 11, 6, 0, 65, 0, 65, 42, 11, 4, 0, 65, 42, 11]);
    const raw = Uint8Array.from(bytes);
    assert.ok(WebAssembly.validate(raw), "Invalid sequence fixture");
    return raw;
}

// Encode section and segment sizes independently so the test can cross
// a Wasm page boundary without depending on the compiler or its encoder.
export function literalImage(words, {limits = [1, 1, 1], offset = 0, passive, repeat, tail = [], heap} = {}) {
    const data = Buffer.alloc(words.length * 4);
    for (const [i, value] of words.entries()) data.writeUInt32LE(value, i * 4);
    const mode = passive ? [1] : [0, 65, offset, 11];
    const segment = [...mode, ...size(data.length + tail.length), ...data, ...tail];
    const body = repeat ? [2, ...segment, ...segment] : [1, ...segment];
    const raw = Uint8Array.from([...image({memory: limits, global: heap}), 11, ...size(body.length), ...body]);
    assert.ok(WebAssembly.validate(raw), "Invalid literal fixture");
    return raw;
}

// A tiny value-host entry with a single private producer. Its import
// signatures and table layout can vary without invalidating the Wasm.
export function entryImage({module = "give", name = "box", type = 0, repeat, maximum = 1,
        element = 1, exported = 1, memory, wrongSlot, alias} = {}) {
    const bytes = [0, 97, 115, 109, 1, 0, 0, 0];
    const section = (id, data) => bytes.push(id, data.length, ...data);
    section(1, [3, 96, 1, 127, 1, 111, 96, 1, 111, 1, 111, 96, 3, 111, 111, 111, 1, 111]);
    const binding = [module.length, ...Buffer.from(module), name.length, ...Buffer.from(name), 0, type];
    section(2, repeat ? [2, ...binding, ...binding] : [1, ...binding]);
    const two = wrongSlot || alias;
    section(3, two ? [2, 1, wrongSlot ? 0 : 1] : [1, 1]);
    section(4, two ? [1, 112, 1, 2, 2] : [1, 112, 1, 1, maximum]);
    if (memory) section(5, [1, 1, 1, 1]);
    section(7, [1, 3, ...Buffer.from("run"), 0, exported]);
    section(9, [1, 0, 65, 0, 11, ...two ? [2, element, alias ? element : 2] : [1, element]]);
    const identity = [4, 0, 32, 0, 11];
    section(10, [two ? 2 : 1, ...identity, ...wrongSlot ? [4, 0, 208, 111, 11] : alias ? identity : []]);
    const raw = Uint8Array.from(bytes);
    assert.ok(WebAssembly.validate(raw), "Invalid entry fixture");
    return raw;
}

// The one-image compiler transfers input and output through a growable
// window. Keep the public signatures and vary just one layout property.
export function standaloneImage({limits = [0, 16], data = "passive", alias, imported,
        missingStatus, start, diagnostic, privateTypes = [2], slots = [0], storage = [],
        trap, status = 0, size: emittedSize = 0, offsetStatus = 0, offset = 0} = {}) {
    const bytes = [0, 97, 115, 109, 1, 0, 0, 0];
    const section = (id, body) => bytes.push(id, ...size(body.length), ...body);
    section(1, [storage.length ? 4 : 3, 96, 1, 127, ...missingStatus ? [1, 127] : [2, 127, 127],
        96, 0, 0, 96, 1, 110, 1, 110, ...storage]);
    if (imported) section(2, [1, 1, 97, 1, 98, 0, 0]);
    const runIndex = privateTypes.length, wrappers = diagnostic ? 3 : 2;
    const count = runIndex + wrappers + (start ? 1 : 0);
    section(3, [...size(count), ...privateTypes, ...Array(wrappers).fill(0), ...start ? [1] : []]);
    section(4, [1, 112, 1, ...size(slots.length), ...size(slots.length)]);
    section(5, [1, ...limits]);
    section(7, [wrappers + 1, 6, ...Buffer.from("memory"), 2, 0, 3, ...Buffer.from("run"), 0, ...size(runIndex),
        11, ...Buffer.from("errorOffset"), 0, ...size(alias ? runIndex : runIndex + 1),
        ...diagnostic ? [10, ...Buffer.from("diagnostic"), 0, ...size(diagnostic === "alias" ? runIndex : runIndex + 2)] : []]);
    if (start) section(8, size(runIndex + wrappers));
    section(9, [1, 0, 65, 0, 11, ...size(slots.length), ...slots.flatMap(size)]);
    section(12, [1]);
    function pair(code, value) {
        assert.ok([code, value].every(n => Number.isInteger(n) && n >= -64 && n <= 63));
        return missingStatus ? [4, 0, 65, 0, 11] : [6, 0, 65, code & 127, 65, value & 127, 11];
    }
    const run = trap ? [3, 0, 0, 11] : pair(status, emittedSize);
    const bodies = [run, [2, 0, 11], [4, 0, 32, 0, 11]];
    section(10, [...size(count), ...privateTypes.flatMap(t => bodies[t]), ...run, ...pair(offsetStatus, offset), ...diagnostic ? pair(0, 0) : [],
        ...start ? [3, 0, 0, 11] : []]);
    section(11, data === "passive" ? [1, 1, 1, 42] : [1, 0, 65, 0, 11, 1, 42]);
    const raw = Uint8Array.from(bytes);
    assert.ok(WebAssembly.validate(raw), "Invalid standalone compiler fixture");
    return raw;
}

// Exercise the former editor boundary with legal trivia. Mix a worst-case
// three-byte UTF-8 unit with pairs that count as two UTF-16 units.
export function paddedSource(source, scalar = "字") {
    const space = 16384 - source.length - 4;
    const padding = scalar.repeat(Math.floor(space / scalar.length)) + " ".repeat(space % scalar.length);
    return "/*" + padding + "*/" + source;
}

// Original offsets, line and column use UTF-16 units. The last field is
// the caret after a textarea collapses CRLF and lone CR to LF.
export const locations = [
    ["", 0, 1, 1, 0],
    [" \t\r\n", 4, 2, 1, 3],
    ["int main(int n) {\r\n return n;\r\n", 31, 3, 1, 29],
    ["int main(int n) {\r\n  /*🎸*/ return missing;\r\n}", 35, 2, 17, 34],
    ["int main(int n) {\r\n  /*🎸*/ return n + ;\r\n}", 39, 2, 21, 38],
    ["int main(int n) {\r\n return @;\r\n}", 27, 2, 9, 26],
    ["int main(int n) {\r  return n;\n", 30, 3, 1, 30],
    ["int main(int n){ return 💡; }", 24, 1, 25, 24],
    ["int main(int n) { return n + 1; }\n/*unfinished", 34, 2, 1, 34],
    ["int main(int n) { return missing; } // <b>never markup</b>", 25, 1, 26, 25],
    ["int main(int n){return Length(\"🎸e\u0301\")+missing;}", 38, 1, 39, 38],
    ["int main(int n){return Length(\"🎸\")+ ;}", 37, 1, 38, 37],
    ["int main(int n){return Length(\"🎸\")+n;", 38, 1, 39, 38],
    ["int main(int n){return Length(\"🎸\\n\\t\")+missing;}", 40, 1, 41, 40],
    ["// 🫧\rint main(int n){return missing;}", 29, 2, 24, 29],
    ["/* 🎸 */ int main(int n){return '🎸'+missing;}", 37, 1, 38, 37],
    ["int main(int n){return Length(\"💡\u2028é\")+missing;}", 38, 1, 39, 38],
    ["int main(int n){return Length(\"🎸\")+\r\n /*abc\r💡*/ missing;}", 50, 3, 6, 49],
    ["int main(int n){return Length(\"🎸\u0000é\")+missing;}", 33, 1, 34, 33],
    ["int main(int n){return Length(\"A👩🏾\u200d💻Z\")+missing;}", 43, 1, 44, 43],
    ["int main(int n){return Length(\"🎸\")+9;}\r\n// e\u0301🎸\u200e\rint Other(){return missing;}", 69, 3, 20, 68],
    ["// A👩🏾\u200d💻\r\n\tint main(int n){return Length(\"🇨🇦\")+missing;}", 52, 2, 40, 51],
    [paddedSource("int main(int n){return Length(\"🎸e\u0301\")+missing;}", "💡"), 16375, 1, 16376, 16375]
];

// Keep the original compiler's decision and move it by legal trivia. Include
// composed and decomposed text, a supplementary character and mixed endings.
export function* refusalEdits(sources) {
    const prefixes = ["", "\r\n", "\r", "\t/*e\u0301🎸*/ ", "// 🤍\r\n/*a\r\nb*/\t", "/*é\u2028⚠️*/\n"];
    for (const prefix of prefixes) {
        for (const [index, {file, source, offset}] of sources.entries()) {
            if (!file) yield {index, source: prefix + source, offset: prefix.length + offset};
        }
    }
}
