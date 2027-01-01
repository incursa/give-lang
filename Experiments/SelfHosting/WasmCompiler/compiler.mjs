// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// The two closed entries are built together from the same source snapshot.
// Caller-supplied source is data. Only instantiate trusted compiler images.
export function createWasmCompiler(instantiate, image, diagnostics) {
    function entry(bytes, output) {
        const module = new WebAssembly.Module(bytes);
        const sections = WebAssembly.Module.customSections(module, "give.browser.values");
        if (sections.length !== 1) throw new TypeError("Expected a browser compiler entry");
        const signature = JSON.parse(new TextDecoder("utf-8", {fatal: true}).decode(sections[0]));
        if (signature.output !== output || signature.inputs?.length !== 1 || signature.inputs[0] !== "text")
            throw new TypeError("Unexpected browser compiler signature");
        return instantiate(module);
    }
    const emit = entry(image, "bytes");
    const diagnose = entry(diagnostics, "int");
    function invoke(run, source) {
        const {status, value} = run(source);
        if (status !== 0) throw new Error("Compiler execution failed with Give status " + status);
        return value;
    }
    return source => {
        const bytes = invoke(emit, source);
        if (!(bytes instanceof Uint8Array)) throw new TypeError("Expected compiler output bytes");
        if (bytes.length) return {bytes, offset: -1};
        const offset = invoke(diagnose, source);
        if (!Number.isInteger(offset) || offset < 0 || offset > source.length)
            throw new Error("Invalid compiler diagnostic offset");
        return {bytes, offset};
    };
}
