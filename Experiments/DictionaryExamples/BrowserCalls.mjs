// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import assert from "node:assert/strict";
import {readFileSync} from "node:fs";
import {openBrowserCompiler} from "./OpenBrowserCompiler.mjs";

const {compile, loadProgram} = await openBrowserCompiler(process.argv.slice(2));
const cases = JSON.parse(readFileSync(new URL("BrowserCalls.json", import.meta.url), "utf8"));
let complete = 0;
let blocked = 0;
let controls = 0;
let selected = 0;
let selectedCycles = 0;

function checkCycle(result, declarations, last) {
    const prefix = declarations.slice(0, last).map(line => line + "\n").join("");
    assert.ok(declarations[last].startsWith("int "));
    assert.equal(result.bytes.length, 0, "A cycle published partial output");
    assert.equal(result.offset, prefix.length + "int ".length, "Wrong blocked declaration");
}

// Use the same declarations and expectations as the Give order checks.
// Alternate complete and blocked inputs to exercise recovery after refusal.
for (const sample of cases) {
    const {functions, order, alternate, answer} = sample;
    const source = functions.join("\n");
    const {bytes, offset} = compile(source);
    // Keep original declaration order. Removing an unused cycle can make
    // a smaller input runnable, but the full file must still be refused.
    const ids = new Set(sample.trace.map(([id]) => id));
    assert.equal(ids.size, sample.trace.length);
    const live = functions.filter((_, i) => ids.has(i));
    assert.equal(live.length, ids.size);
    const subset = compile(live.join("\n"));
    const lastBlocked = sample.blocked?.filter(id => ids.has(id)).at(-1);
    if (lastBlocked !== undefined) {
        const last = functions.slice(0, lastBlocked).filter((_, i) => ids.has(i)).length;
        checkCycle(subset, live, last);
        selectedCycles++;
    } else {
        assert.equal(subset.offset, -1, "A reachable function was omitted");
        const program = await loadProgram(subset.bytes);
        assert.deepEqual(program.evaluate(), {status: 0, value: sample.reachableAnswer ?? answer, error: null});
        selected++;
    }
    if (sample.blocked) {
        checkCycle({bytes, offset}, functions, sample.blocked.at(-1));
        blocked++;
        continue;
    }
    assert.equal(offset, -1, "Unexpected diagnostic in " + source);
    const program = await loadProgram(bytes);
    assert.deepEqual(program.evaluate(), {status: 0, value: answer, error: null});
    function ordered(indices) {
        const result = compile(indices.map(i => functions[i]).join("\n"));
        assert.equal(result.offset, -1);
        return result.bytes;
    }
    assert.deepEqual(bytes, ordered(order), "Reordering by the expected schedule changed the image");
    if (alternate) {
        const other = ordered(alternate);
        assert.notDeepEqual(bytes, other, "Changing the order of independent functions had no effect");
        assert.deepEqual((await loadProgram(other)).evaluate(), program.evaluate());
        controls++;
    }
    complete++;
}
assert.ok(complete && blocked && controls && selected && selectedCycles);
console.log(`PASS ${complete} call orders, ${blocked} cycle diagnostics and ${controls} independent-order control`);
console.log(`PASS ${selected} reachable programs and ${selectedCycles} reachable cycle diagnostic`);
