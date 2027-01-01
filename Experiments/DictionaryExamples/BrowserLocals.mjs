// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import assert from "node:assert/strict";
import {readFileSync} from "node:fs";
import {openBrowserCompiler} from "./OpenBrowserCompiler.mjs";

const {compile, loadProgram} = await openBrowserCompiler(process.argv.slice(2));
const cases = JSON.parse(readFileSync(new URL("BrowserLocals.json", import.meta.url), "utf8"));
let results = 0;
let refused = 0;
for (const sample of cases) {
    const {source, errorAt, runs} = sample;
    const {bytes, offset} = compile(source);
    if (errorAt) {
        const position = source.indexOf(errorAt);
        assert.ok(position >= 0 && position === source.lastIndexOf(errorAt), "Ambiguous diagnostic anchor");
        assert.equal(bytes.length, 0, "Invalid binding produced a program for " + source);
        assert.equal(offset, position, "Wrong local diagnostic for " + source);
        refused++;
        continue;
    }
    assert.equal(offset, -1, "Unexpected local diagnostic for " + source);
    const program = await loadProgram(bytes);
    assert.equal(program.arity, 1);
    for (const [input, expected] of runs) {
        const actual = program.evaluate(input);
        assert.equal(actual.error ?? actual.value, expected, source + " for " + input);
        results++;
    }
}
assert.ok(results && refused);
console.log(`PASS ${results} local binding results and ${refused} diagnostic locations`);
