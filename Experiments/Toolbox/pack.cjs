// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Build-time only. The page reads no files or URLs after it opens.
const { readFileSync, writeFileSync, mkdirSync } = require("node:fs");
const { join, dirname } = require("node:path");
const { createHash } = require("node:crypto");
require("../Apps/browser.js");

const [, , work, output] = process.argv;
const source = file => readFileSync(join(__dirname, file), "utf8");
const apps = {};
for (const name of ["rgb-pack", "rgb-unpack", "permissions-pack", "permissions-unpack"]) {
    const read = file => readFileSync(join(work, name, file));
    const { version, graph, manifest, wasmHash } = JSON.parse(read("app.json"));
    const bytes = read("app.wasm");
    if (version !== 1 || graph.version !== 1 ||
        createHash("sha256").update(bytes).digest("hex").toUpperCase() !== wasmHash)
        throw new Error("Invalid or mismatched app package for " + name);
    try { bindAppWasm(bytes); }
    catch (error) { throw new Error("Cannot package " + name + ". " + error.message); }
    apps[name] = { graph, manifest, wasmHash, wasm: bytes.toString("base64") };
}

const parts = {
    STYLE: source("style.css"),
    HOST: source("../Apps/browser.js"),
    DATA: JSON.stringify(apps).replaceAll("<", "\\u003c"),
    CLIENT: source("tools.js")
};
const html = source("index.html").replace(/\/\*(STYLE|HOST|DATA|CLIENT)\*\//g, (_, key) => parts[key]);
mkdirSync(dirname(output), { recursive: true });
writeFileSync(output, html);
console.log("Built " + output);
