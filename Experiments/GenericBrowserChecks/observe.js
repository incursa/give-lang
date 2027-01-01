// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";

// This function runs inside the browser. The compiler only receives the
// source and the first input. The remaining answers never enter the worker.
function observe(probe, reply, positivePassed) {
    function requireFact(ok, message) {
        if (!ok) throw new Error(message);
    }
    requireFact(reply && typeof reply === "object", "Missing worker response");
    if ("problem" in reply) throw new Error("Worker problem: " + reply.problem);
    if ("arity" in reply) throw new Error("Wrong entry arity: " + reply.arity);
    if ("offset" in reply) {
        const at = reply.offset;
        requireFact(Object.keys(reply).length === 1 && Number.isInteger(at) &&
            at >= 0 && at <= probe.source.length, "Invalid refusal");
        if (!probe.reject) return {state: "unsupported", at};
        // Refusing both programs at an unsupported construct is no evidence
        // that the invalid operand or control transfer was checked.
        if (!positivePassed) return {state: "unverified", at};
        requireFact(at === probe.reject.start,
            "Diagnostic at " + at + ", expected UTF-16 offset " + probe.reject.start);
        return {state: "refused", at};
    }

    requireFact(!probe.reject, "Worker emitted a program for an invalid source");
    const {bytes, result} = reply;
    requireFact(bytes instanceof Uint8Array && WebAssembly.validate(bytes), "Invalid WebAssembly");
    const module = new WebAssembly.Module(bytes);
    requireFact(WebAssembly.Module.imports(module).length === 0, "Unexpected host imports");
    const exports = WebAssembly.Module.exports(module);
    requireFact(exports.length === 2 && exports.every(x => x.kind === "function") &&
        exports.map(x => x.name).sort().join(",") === "main,run", "Expected only main and run");
    const {main, run} = new WebAssembly.Instance(module).exports;
    requireFact(main.length === 1 && run.length === 1, "Expected one integer input");
    const faults = [null, "Overflow", "DivisionByZero", "Bounds"];
    const first = probe.samples[0];
    requireFact(result && result.status === first.status && result.value === first.expected &&
        result.error === faults[first.status], "Wrong worker result " + JSON.stringify(result));

    // Revisit the first input after faults and other inputs on the same instance.
    for (const {input, expected, status} of [...probe.samples, first]) {
        const pair = run(input);
        requireFact(Array.isArray(pair) && pair.length === 2 && pair[0] === status && pair[1] === expected,
            "run(" + input + ") expected [" + status + "," + expected + "], got " + pair);
        if (status === 0) {
            requireFact(main(input) === expected, "Wrong main(" + input + ")");
        } else {
            let trapped = false;
            try { main(input); }
            catch (error) {
                if (!(error instanceof WebAssembly.RuntimeError)) throw error;
                trapped = true;
            }
            requireFact(trapped, "Expected main(" + input + ") to trap");
        }
    }
    return {state: "executed", samples: probe.samples.length};
}

// The direct adapter returns both fields. Check the success sentinel and
// the empty payload on refusal before converting to the worker contract.
async function observeStandalone(probe, {bytes, offset}, loadProgram, positivePassed) {
    if (!(bytes instanceof Uint8Array)) throw new Error("Missing compiler bytes");
    if (!bytes.length) return observe(probe, {offset}, positivePassed);
    if (offset !== -1) throw new Error("Compiler published bytes alongside a diagnostic");
    if (probe.reject) throw new Error("Compiler emitted a program for an invalid source");
    const program = await loadProgram(bytes);
    const result = program.evaluate(probe.samples[0].input);
    return observe(probe, {bytes, result}, positivePassed);
}

// Match the shared editor's structured refusal against this exact edit.
// The earlier static bundle only exposes a single SyntaxError format.
function refusalOffset(error, source, Refusal) {
    if (Refusal) {
        if (!(error instanceof Refusal)) throw error;
        const point = error.locationFor(source);
        if (!point || error.locationFor(source + " ") !== null)
            throw new Error("Refusal is missing or refers to a different edit");
        const lines = source.slice(0, point.offset).split(/\r\n?|\n/);
        if (point.line !== lines.length || point.column !== lines.at(-1).length + 1)
            throw new Error("Wrong editor line or UTF-16 column");
        return point.offset;
    }
    const match = error instanceof SyntaxError &&
        /^Give rejected the program at UTF-16 offset (\d+)$/.exec(error.message);
    if (!match) throw error;
    return Number(match[1]);
}

async function verifyExecution(probe, execute) {
    const faults = [null, "Overflow", "DivisionByZero", "Bounds"];
    for (const sample of probe.samples) {
        const {output, diagnostics} = await execute(BigInt(sample.input));
        const expected = sample.status === 0 ? String(sample.expected) : "";
        const valid = Array.isArray(diagnostics) && (sample.status === 0 ? diagnostics.length === 0 :
            diagnostics.length === 1 && diagnostics[0] === faults[sample.status]);
        if (output !== expected || !valid)
            throw new Error(probe.id + "(" + sample.input + ") got " + JSON.stringify({output, diagnostics}));
    }
}

if (typeof module !== "undefined") module.exports = {observe, observeStandalone, refusalOffset, verifyExecution};
