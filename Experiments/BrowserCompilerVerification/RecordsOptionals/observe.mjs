// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// This same function runs in Node and in a dedicated browser worker. Its
// inputs contain only the compiler, the unmodified source and call arguments.
export async function observe(createCompiler, loadProgram, image, inputs) {
    const module = await WebAssembly.compile(image);
    const compile = createCompiler(module);
    // The adapter can infer -1 when a module was emitted. Exercise the
    // diagnostic export on successful edits too, using fresh source bytes.
    const {memory, errorOffset} = new WebAssembly.Instance(module).exports;
    const input = new Uint8Array(memory.buffer);
    const encoder = new TextEncoder();
    const results = [];
    for (const {name, source, inputs: rows} of inputs) {
        try {
            const {bytes, offset} = compile(source);
            if (!bytes.length) {
                results.push({name, offset, image: "", calls: []});
                continue;
            }
            const {read, written} = encoder.encodeInto(source, input);
            if (read !== source.length) throw new Error("Short diagnostic input");
            const diagnostic = errorOffset(written);
            if (!Array.isArray(diagnostic) || diagnostic.length !== 2 ||
                diagnostic[0] !== 0 || diagnostic[1] !== -1)
                throw new Error(`Unexpected diagnostic on success [${diagnostic}]`);
            const program = await loadProgram(bytes);
            const calls = [];
            for (const args of rows) {
                const {status, value} = program.evaluate(...args);
                let trapped = false, result;
                try { result = program.main(...args); }
                catch (error) {
                    if (!(error instanceof WebAssembly.RuntimeError)) throw error;
                    trapped = true;
                }
                if (status ? !trapped : trapped || result !== value)
                    throw new Error(`main and run disagree for [${args}]`);
                calls.push({status, value});
            }
            let binary = "";
            for (const byte of bytes) binary += String.fromCharCode(byte);
            results.push({name, offset, image: btoa(binary), calls});
        } catch (error) {
            throw new Error(name + ": " + error.message, {cause: error});
        }
    }
    return results;
}
