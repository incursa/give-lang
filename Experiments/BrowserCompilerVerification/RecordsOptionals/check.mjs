// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import assert from "node:assert/strict";
import {execFileSync} from "node:child_process";
import {mkdtempSync, readFileSync, writeFileSync} from "node:fs";
import {resolve} from "node:path";
import {fileURLToPath} from "node:url";
import {parseArgs} from "node:util";
import {createStandaloneCompiler} from "../../Library/BrowserWasm.Standalone.mjs";
import {loadProgram} from "../../SelfHosting/WasmCompiler/playground.mjs";
import * as corpus from "./cases.mjs";
import {observe} from "./observe.mjs";

const {values: options} = parseArgs({options: {
    "node-only": {type: "boolean"}, filter: {type: "string"}, compiler: {type: "string"}, managed: {type: "boolean"}
}});
const root = fileURLToPath(new URL("../../../", import.meta.url));
const directory = fileURLToPath(new URL("./", import.meta.url));
const tests = Object.values(corpus).flat().filter(t => !options.filter || t.name.includes(options.filter));
assert.ok(tests.length, "No matching cases");
assert.equal(new Set(tests.map(t => t.name)).size, tests.length, "Duplicate case name");
const inputs = tests.map(({name, source, inputs}) => ({name, source, inputs}));
const env = {...process.env, DOTNET_PROCESSOR_COUNT: "1"};
function dotnet(args, cases) {
    return execFileSync("dotnet", args, {cwd: root, env, stdio: cases ? ["pipe", "pipe", "inherit"] : "inherit",
        input: cases && JSON.stringify(cases), encoding: "utf8", maxBuffer: 32 << 20});
}

function verifyReference(answers) {
    assert.equal(answers.length, tests.length);
    for (const [i, test] of tests.entries()) {
        const actual = answers[i];
        assert.equal(actual.name, test.name);
        if (test.code) {
            const prefix = test.source.slice(0, test.offset);
            const line = prefix.split("\n").length, column = prefix.length - prefix.lastIndexOf("\n");
            const expected = `Trial.gv(${line},${column}): error ${test.code}:`;
            assert.ok(actual.diagnostic?.includes(expected), `${test.name} expected ${expected} got ${actual.diagnostic}`);
        } else {
            assert.deepEqual(actual.calls, test.calls, `${test.name} reference ${actual.diagnostic ?? ""}`);
        }
    }
}

function verify(label, actual, reference, other) {
    assert.equal(actual.length, tests.length, label);
    if (other) assert.equal(other.length, tests.length, label + " comparison count");
    for (const [i, test] of tests.entries()) {
        const row = actual[i], context = label + " " + test.name;
        assert.equal(row.name, test.name, context);
        assert.equal(row.offset, test.offset, context + " refusal offset");
        assert.equal(row.image.length === 0, test.offset >= 0, context + " module presence");
        assert.deepEqual(row.calls, reference[i].calls ?? [], context + " execution");
        if (other) {
            assert.equal(other[i].name, test.name, context + " source order");
            assert.equal(other[i].offset, test.offset, context + " comparison offset");
            assert.ok(row.image === other[i].image, context + " different program bytes");
        }
    }
    writeFileSync(resolve(work, label + ".json"), JSON.stringify(actual));
    console.log(`${label} passed ${tests.length} sources, ${tests.filter(t => t.code).length} refusals, ` +
        `${actual.flatMap(r => r.calls).length} calls`);
}

async function browser(engine, name, executablePath, image) {
    const args = name === "Chromium" ? ["--js-flags=--wasm-num-compilation-tasks=1", "--renderer-process-limit=2"] : [];
    const app = await engine.launch({headless: true, executablePath, args});
    try {
        console.log(name, app.version());
        const page = await app.newPage();
        // Only these in-memory assets are reachable. Neither expected answers
        // nor a reference compiler are available to the worker.
        const assets = new Map([
            ["/", ["text/html", "<!doctype html><title>Give</title>"]],
            ["/compiler.wasm", ["application/wasm", image]],
            ["/adapter.mjs", ["text/javascript", readFileSync(resolve(root, "Experiments/Library/BrowserWasm.Standalone.mjs"))]],
            ["/player.mjs", ["text/javascript", readFileSync(resolve(root, "Experiments/SelfHosting/WasmCompiler/playground.mjs"))]],
            ["/observe.mjs", ["text/javascript", readFileSync(resolve(directory, "observe.mjs"))]],
            ["/worker.mjs", ["text/javascript", readFileSync(resolve(directory, "worker.mjs"))]]
        ]);
        await page.context().route("**/*", route => {
            const {origin, pathname} = new URL(route.request().url());
            const item = origin === "http://127.0.0.1" && assets.get(pathname);
            return item ? route.fulfill({contentType: item[0], body: item[1]}) : route.abort();
        });
        await page.goto("http://127.0.0.1/");
        return await page.evaluate(inputs => new Promise((resolve, reject) => {
            const instance = new Worker("/worker.mjs", {type: "module"});
            const timer = setTimeout(() => reject(new Error("Browser worker timed out")), 180000);
            instance.onerror = e => reject(new Error(e.message || "Worker error"));
            instance.onmessage = ({data}) => {
                clearTimeout(timer);
                instance.terminate();
                if (data.error) reject(new Error(data.error));
                else resolve(data.results);
            };
            instance.postMessage(inputs);
        }), inputs);
    } finally { await app.close(); }
}

dotnet(["build", directory, "-c", "Release", "-m:1", "-nr:false", "-p:UseSharedCompilation=false",
    "-p:RestoreDisableParallel=true", "--verbosity", "quiet"]);
const driver = resolve(root, "tmp/records-optionals/bin/Release/net10.0/RecordsOptionals.dll");
const work = mkdtempSync(resolve(root, "tmp/records-optionals/run-"));
console.log("Evidence", work);
const reference = JSON.parse(dotnet([driver, "reference"], inputs));
verifyReference(reference);
writeFileSync(resolve(work, "reference.json"), JSON.stringify(reference));
writeFileSync(resolve(work, "inputs.json"), JSON.stringify(inputs));
const compiler = resolve(work, "give-compiler.wasm");
const managed = options.managed ? JSON.parse(dotnet([driver, "managed", compiler], inputs)) : undefined;
if (managed) writeFileSync(resolve(work, "managed.json"), JSON.stringify(managed));
else if (!options.compiler) dotnet([driver, "compiler", compiler]);
const image = readFileSync(options.compiler ?? compiler);
if (managed && options.compiler) assert.deepEqual(image, readFileSync(compiler), "Packaged compiler differs");
const node = await observe(createStandaloneCompiler, loadProgram, image, inputs);
verify("Node-" + process.version, node, reference, managed);
if (options["node-only"]) {
    console.log("WebKit and Chromium untested");
} else {
    const {webkit, chromium} = await import("playwright-core");
    for (const [engine, name, path] of [[webkit, "WebKit", env.WEBKIT_EXECUTABLE_PATH],
                                       [chromium, "Chromium", env.CHROMIUM_EXECUTABLE_PATH]]) {
        verify(name, await browser(engine, name, path, image), reference, node);
    }
}
