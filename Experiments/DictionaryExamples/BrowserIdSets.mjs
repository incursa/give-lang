// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Exercise the offline compiler's public loader using a trusted artifact
// directory. No browser compiler or generated Wasm is part of this library.
import {readFileSync} from "node:fs";
import {openBrowserCompiler} from "./OpenBrowserCompiler.mjs";

const {compile, loadProgram} = await openBrowserCompiler(process.argv.slice(2));

// The single-file compiler accepts a simple namespace. Keep the library
// intact and replace just the caller's namespace and import with that scope.
const source = name => readFileSync(new URL(name, import.meta.url), "utf8");
const library = source("../../examples/collections/IdSets.gv");
const caller = source("IdSetCases.gv");
const header = /^namespace IdSetCases;\s+import IdSets;\s+/;
if (!header.test(caller)) throw new Error("Unexpected ID set caller header");
const input = library + "\n" + caller.replace(header, "");
const {bytes, offset} = compile(input);
if (offset !== -1) throw new Error("ID sets refused at " + offset + " near " + input.slice(offset, offset + 50));
const program = await loadProgram(bytes);
if (program.arity !== 4) throw new Error("Expected four integer arguments");

let checks = 0;
function check(op, ids, item, other, expected) {
    const result = program.evaluate(op, ids, item, other);
    const actual = result.error ?? result.value;
    if (actual !== expected)
        throw new Error(`Operation ${op}(${ids}, ${item}, ${other}): expected ${expected}, got ${actual}`);
    checks++;
}

for (const bits of [0, 1, -1, -2, 0x7fffffff, -2147483648, 0x55555555, ~0x55555555, 0x40018002]) {
    const members = Array.from({length: 32}, (_, id) => id).filter(id => (bits & (1 << id)) !== 0);
    check(4, bits, 0, 0, members.length);
    for (let id = 0; id < 32; id++) {
        check(0, bits, id, 0, 1 << id);
        check(1, bits, id, 0, bits | (1 << id));
        check(2, bits, id, 0, bits & ~(1 << id));
        check(3, bits, id, 0, Number(members.includes(id)));
        check(5, bits, id, 0, members.filter(member => member < id).length);
        check(6, bits, id, 0, members.indexOf(id));
        check(7, bits, id, -99, members[id] ?? -99);
    }
    for (const other of [0, -1, 0x13579bdf, ~0x13579bdf]) {
        check(8, bits, 0, other, bits | other);
        check(9, bits, 0, other, bits & other);
        check(10, bits, 0, other, bits & ~other);
    }
    for (const bad of [-2147483648, -1, 32, 2147483647]) {
        for (const op of [0, 1, 2, 3, 5, 6]) check(op, bits, bad, 0, "Bounds");
        check(7, bits, bad, 42, 42);
    }
}

const invalid = library + "\npublic int main(int id) { return SingleId(id == 0); }";
const refused = compile(invalid);
if (refused.bytes.length !== 0 || refused.offset < library.length || refused.offset >= invalid.length)
    throw new Error("Expected a diagnostic in the invalid caller and no program");
console.log(`PASS ${checks} WebAssembly results and one compiler refusal (${bytes.length} program bytes)`);
