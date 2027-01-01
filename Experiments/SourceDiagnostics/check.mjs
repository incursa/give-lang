// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import { readFileSync, writeFileSync } from "node:fs";
import { resolve } from "node:path";
import { pathToFileURL } from "node:url";
import { instantiateBrowserWasm as load } from "./BrowserWasm.mjs";
import { verify } from "./verify.mjs";

const [root, mode, ...extra] = process.argv.slice(2);
if (!root || ![undefined, "--ordering", "--html"].includes(mode) || extra.length)
    throw new Error("Expected a compiler root and optional --ordering or --html");
const adapter = pathToFileURL(resolve(root, "Experiments/SelfHosting/WasmCompiler/compiler.mjs"));
const read = name => readFileSync(new URL(name, import.meta.url));
const fixtures = JSON.parse(read("diagnostics.json"));

if (mode === "--html") {
    const files = ["compiler.wasm", "offset.wasm", "line.wasm", "column.wasm", "line-text.wasm", "diagnostics.json"];
    if (fixtures.standalone) files.push("give-compiler.wasm");
    // Keep the page self-contained. Source text never appears as HTML or executable script.
    const data = Object.fromEntries(files.map(name => [name, read(name).toString("base64")]));
    const script = name => JSON.stringify("data:text/javascript;base64," + read(name).toString("base64"));
    const page = `<!doctype html>
<meta charset="utf-8">
<title>Give source diagnostic checks</title>
<output id="out">Running source checks</output>
<script type="module">
import { instantiateBrowserWasm as load } from ${script("BrowserWasm.mjs")};
import { createWasmCompiler } from ${script(adapter)};
import { verify } from ${script("verify.mjs")};
${fixtures.standalone
    ? 'import { createStandaloneCompiler } from ' + script("BrowserWasm.Standalone.mjs") + ';'
    : 'const createStandaloneCompiler = undefined;'}
// Keep the serialized result small for headless browsers.
document.querySelector('script[type="module"]').remove();
const out = document.getElementById("out");
try {
    const data = ${JSON.stringify(data)};
    const read = name => Uint8Array.from(atob(data[name]), c => c.charCodeAt(0));
    const fixtures = JSON.parse(new TextDecoder("utf-8", { fatal: true }).decode(read("diagnostics.json")));
    out.textContent = verify({ load, createWasmCompiler, createStandaloneCompiler, read, fixtures });
} catch (error) {
    out.textContent = "Failed " + error.message;
    throw error;
}
</script>\n`;
    const destination = new URL("diagnostics.html", import.meta.url);
    writeFileSync(destination, page);
    console.log("Open", destination.href, "in a browser to run the offline checks.");
} else {
    const { createWasmCompiler } = await import(adapter);
    const createStandaloneCompiler = fixtures.standalone
        ? (await import("./BrowserWasm.Standalone.mjs")).createStandaloneCompiler : undefined;
    console.log(verify({ load, createWasmCompiler, createStandaloneCompiler, read, fixtures,
        orderingOnly: mode === "--ordering" }));
}
