// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

const { readFileSync, writeFileSync, mkdirSync } = require("node:fs");
const { join, dirname } = require("node:path");

const [, , work, output, ...names] = process.argv;
const local = name => readFileSync(join(__dirname, name), "utf8");
const packages = {};
for (const name of names) {
    const read = file => readFileSync(join(work, name, file));
    const { source, steps, result } = JSON.parse(read("app.json"));
    const wasm = read("app.wasm");
    const module = new WebAssembly.Module(wasm);
    const operations = steps.map(step => step.op);
    const imports = WebAssembly.Module.imports(module);
    if (source !== local("../Text/examples/" + name + ".msf") ||
        !Number.isInteger(result) || result < 0 || result > steps.length ||
        !WebAssembly.Module.exports(module).some(e => e.kind === "function" && e.name === "run") ||
        imports.some(i => i.kind !== "function" || i.module !== "bcl" || !operations.includes(i.name)) ||
        operations.some(op => !imports.some(i => i.name === op)))
        throw new Error("Mismatched source, plan or Wasm imports for " + name);
    packages[name] = { source, operations, wasm: wasm.toString("base64") };
}

// Keep source code inert even when a comment contains an HTML closing tag.
const parts = {
    STYLE: local("style.css"),
    DATA: JSON.stringify(packages).replaceAll("<", "\\u003c"),
    HOST: local("../Text/browser.js"),
    CLIENT: local("lab.js")
};
const html = local("index.html").replace(/\/\*(STYLE|DATA|HOST|CLIENT)\*\//g, (_, key) => parts[key]);
mkdirSync(dirname(output), { recursive: true });
writeFileSync(output, html);
console.log("Built " + output + " with " + names.length + " programs");
