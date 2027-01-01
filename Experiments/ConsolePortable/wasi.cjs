// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// Optional Node WASI Preview 1 binding. Each instance receives its own
// iovec scratch page, never the memory of an application or another caller.
const { WASI } = require("node:wasi");
function streams({ stdin, stdout }) {
    const wasi = new WASI({ version: "preview1", stdin, stdout, args: [], env: {}, preopens: {} });
    // (module (memory (export "memory") 1))
    const page = new WebAssembly.Instance(new WebAssembly.Module(Uint8Array.of(
        0,97,115,109,1,0,0,0, 5,3,1,0,1, 7,10,1,6,109,101,109,111,114,121,2,0)));
    wasi.initialize(page);
    const memory = page.exports.memory.buffer;
    const header = new DataView(memory);
    const bytes = new Uint8Array(memory, 16);
    header.setUint32(0, 16, true);
    function transfer(name, fd, length) {
        header.setUint32(4, length, true);
        const error = wasi.wasiImport[name](fd, 0, 1, 8);
        if (error) throw new Error(name + " failed with WASI errno " + error);
        const n = header.getUint32(8, true);
        if (n > length) throw new Error("Invalid WASI transfer count.");
        return n;
    }
    const host = {};
    if (stdin !== undefined) host.read = () => {
        const n = transfer("fd_read", 0, bytes.length);
        return n ? bytes.slice(0, n) : null;
    };
    if (stdout !== undefined) host.write = text => {
        const data = new TextEncoder().encode(text);
        for (let offset = 0; offset < data.length;) {
            const chunk = data.subarray(offset, offset + bytes.length);
            bytes.set(chunk);
            const n = transfer("fd_write", 1, chunk.length);
            if (!n) throw new Error("No progress in fd_write.");
            offset += n;
        }
    };
    return host;
}
module.exports = streams;

if (require.main === module) {
    const fs = require("node:fs");
    require("../Text/browser.js");
    require("../PlanBrowser/browser.js");
    require("./text.js");
    require("./console.js");
    const [entry, wasm] = process.argv.slice(2);
    GiveConsole.run(JSON.parse(fs.readFileSync(entry, "utf8")), fs.readFileSync(wasm),
        require("./unicode17.json"), streams({stdin: 0, stdout: 1})).then(report => {
        if (!report.success) throw new Error(report.failures.map(f => f.error).join(", "));
        process.exitCode = report.result;
    }).catch(error => { console.error(error.message); process.exitCode = 1; });
}
