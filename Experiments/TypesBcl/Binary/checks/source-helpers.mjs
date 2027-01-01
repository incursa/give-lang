// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Compile the library declarations as Give source in the single-file playground.
// Module imports and qualified namespaces are exercised by the package checks.
import assert from "node:assert/strict";
import {readFileSync} from "node:fs";

// Select whole declarations and retain their exact spelling, including comments.
// Stop before separate operations that require contracts, bytes or text slices.
function declarations(file, first, next) {
    const source = readFileSync(new URL("../../" + file, import.meta.url), "utf8");
    const start = source.indexOf(first);
    const end = next ? source.indexOf(next) : source.length;
    assert(start >= 0 && end > start, file);
    return source.slice(start, end);
}

function samples(texts) {
    return texts.reduceRight((other, text, index) =>
        `if (sample == ${index}) { ${JSON.stringify(text)} } else { ${other} }`, '""');
}

// Index JavaScript strings by UTF-16 units. Build the scalar index separately
// and accept only offsets that fall on entries in this table.
function locate(text, start, length) {
    const offset = new Map([[0, 0]]);
    let units = 0;
    for (const c of text) {
        units += c.length;
        offset.set(units, offset.size);
    }
    if (length < 0 || !offset.has(start) || !offset.has(start + length))
        return [0, -1, -1, -1, -1, -1, -1];

    const lines = [0];
    for (const br of text.matchAll(/\r\n?|\n/g)) {
        if (br.index + br[0].length > start) break;
        lines.push(br.index + br[0].length);
    }
    const base = lines.at(-1);
    const row = text.slice(base).split(/[\r\n]/, 1)[0];
    return [1, offset.get(start), offset.get(start + length), lines.length - 1,
        start - base, offset.get(base), offset.get(base + row.length)];
}

export async function checkSourceHelpers(compilers, loadProgram, bounds) {
    let count = 0;
    async function program(name, body) {
        const source = "namespace Sample;\n" + body;
        const result = compilers[0](source);
        assert.equal(result.offset, -1, name + " failed at " + result.offset);
        for (const compile of compilers.slice(1))
            assert.deepEqual(compile(source), result, name);
        const app = await loadProgram(result.bytes);
        return (args, value) => {
            const got = app.evaluate(...args);
            assert.deepEqual([got.status, got.value], [0, value], name + " " + args.join(","));
            count++;
        };
    }

    const step = await program("digit",
        declarations("Binary/ByteFields.gv", "public int SignedLebDigit", "private bytes WriteGroups") +
        "public int main(int n) { return SignedLebDigit(n); }");
    for (const n of bounds) step([n], (n & 127) | (n < -64 || n > 63 ? 128 : 0));

    const cases = [
        ["", 0, 0, 0], ["0", 1, 0, 1], ["00042", 1, 42, 5], ["2147483647", 1, 2147483647, 10],
        ["2147483648", 0, 0, 9], ["2147483649", 0, 0, 9], ["-1", 0, 0, 0], ["1_2", 0, 0, 1],
        ["7🎸", 0, 0, 1], ["9\u0661", 0, 0, 1]
    ];
    const decimal = await program("decimal",
        declarations("ScalarText/DecimalDigits.gv", "public record DecimalWord") + `
public int main(int sample, int sign, int part) {
    var input = ${samples(cases.map(c => c[0]))};
    var n = ParseDecimalDigits(input, sign < 0);
    if (part == 0) { return if (n.ok) { 1 } else { 0 }; }
    return if (part == 1) { n.value } else { n.stop };
}`);
    for (const [i, [text, ok, value, stop]] of cases.entries()) {
        for (const sign of [-1, 1]) {
            const expected = text === "2147483648" && sign < 0 ?
                [1, -2147483648, 10] : [ok, value === 0 ? 0 : sign * value, stop];
            expected.forEach((v, part) => decimal([i, sign, part], v));
        }
    }

    const texts = ["", "a🎸\r\nb\re\u0301\n", "\r\n🎸\r", "🎸🎸"];
    const site = await program("location",
        declarations("ScalarText/Positions.gv", "public int Utf16Width", "public int IndexOfCharFrom") +
        declarations("ScalarText/TextWindow.gv", "public record TextLocation", "public record TextWindow") + `
public int main(int sample, int start, int length, int part) {
    var input = ${samples(texts)};
    var p = TryTextLocation(input, start, length);
    if (part == 0) { return if (p.ok) { 1 } else { 0 }; }
    if (part == 1) { return p.first; }
    if (part == 2) { return p.limit; }
    if (part == 3) { return p.line; }
    if (part == 4) { return p.column; }
    return if (part == 5) { p.rowFirst } else { p.rowLimit };
}`);
    for (const [i, text] of texts.entries()) {
        const positions = [-2147483648, 2147483647];
        for (let n = -1; n <= text.length + 1; n++) positions.push(n);
        for (const start of positions)
            for (const length of positions)
                locate(text, start, length).forEach((v, part) => site([i, start, length, part], v));
    }
    console.log("PASS", count, "evaluations of three Give source programs on", compilers.length, "compiler paths");
}
