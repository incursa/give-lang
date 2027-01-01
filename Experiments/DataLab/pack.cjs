// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

const { readFileSync, writeFileSync, mkdirSync } = require("node:fs");
const { join, dirname, basename } = require("node:path");
const [, , work, output, ...files] = process.argv;
const local = name => readFileSync(join(__dirname, name), "utf8");
const packages = {};
for (const file of files) {
    const name = basename(file, ".msf");
    const read = file => readFileSync(join(work, name, file));
    const { source, graph } = JSON.parse(read("app.json"));
    const wasm = read("app.wasm");
    const valid = span => Number.isInteger(span.start) && Number.isInteger(span.length) &&
        span.start >= 0 && span.length >= 0 && span.start + span.length <= source.length;
    if (source !== readFileSync(file, "utf8") || !WebAssembly.validate(wasm) ||
        graph.nodes.some((node, i) => node.id !== i + 1 || ![node.span, ...node.callSites].every(valid)))
        throw new Error("Mismatched program, invalid Wasm or invalid source map for " + name);
    packages[name] = { source, graph, wasm: wasm.toString("base64") };
}

const parts = {
    STYLE: local("style.css"),
    DATA: JSON.stringify(packages).replaceAll("<", "\\u003c"),
    TEXT: local("../Text/browser.js"),
    HOST: local("../Data/browser.js"),
    SOURCE: local("source.js"),
    EXPLAIN: local("explain.js"),
    CLIENT: local("debugger.js")
};
const html = local("index.html").replace(/\/\*(STYLE|DATA|TEXT|HOST|SOURCE|EXPLAIN|CLIENT)\*\//g, (_, key) => parts[key]);
mkdirSync(dirname(output), { recursive: true });
writeFileSync(output, html);
console.log("Built " + output + " with " + files.length + " programs");
