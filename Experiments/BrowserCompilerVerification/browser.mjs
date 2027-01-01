// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import assert from "node:assert/strict";
import { readFileSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";
import { gzipSync } from "node:zlib";
import { chromium, webkit } from "playwright-core";
import { direct, editorOffset, hosted, outcomes, verifyImage } from "./parity.mjs";

// Bundle the committed page and worker. No test code, example outputs or
// reference compiler go into the page.
export function bundle(work, adapter, engine) {
    const source = file => readFileSync(join(adapter, file), "utf8");
    const data = file => readFileSync(join(work, file));
    const compressed = file => gzipSync(data(file)).toString("base64");
    let page = source("page.html");
    let runtime;
    if (engine === "standalone" || engine === "wasm") {
        const standalone = engine === "standalone";
        runtime = standalone ? data("BrowserWasm.Standalone.mjs").toString()
            : data("BrowserWasm.mjs").toString() + "\n" + source("compiler.mjs");
        const start = standalone
            ? `createStandaloneCompiler(await WebAssembly.compile(await unpack("${compressed("give-compiler.wasm")}")))`
            : `createWasmCompiler(instantiateBrowserWasm,
        await unpack("${compressed("compiler.wasm")}"), await unpack("${compressed("offset.wasm")}"))`;
        page = page.replace(/<!-- GIVE_ENGINE -->[\s\S]*?<!-- GIVE_ENGINE_END -->/, standalone
            ? "<p>The Give compiler has no imports and runs in WebAssembly.</p>"
            : "<p>The Give compiler runs in WebAssembly with a local value host.</p>");
        page = page.replace(/\/\* GIVE_START \*\/[\s\S]*?\/\* GIVE_START_END \*\//, () =>
            `async function start() {
    async function unpack(encoded) {
        const data = new Blob([binary(encoded)]).stream().pipeThrough(new DecompressionStream("gzip"));
        return new Uint8Array(await new Response(data).arrayBuffer());
    }
    return ${start};
}`);
        assert.doesNotMatch(page, /GIVE_START|packageData|createCompiler\(/);
    } else {
        assert.equal(engine, "package");
        runtime = source("host.mjs");
        page = page.replace("GIVE_PACKAGE", compressed("browser.json"))
            .replace("GIVE_DIGIT", data("digit.wasm").toString("base64"))
            .replace("GIVE_INTEGERS", data("integers.wasm").toString("base64"));
    }
    const code = runtime + "\n" + source("playground.mjs");
    page = page.replace("/* GIVE_RUNTIME */", () => code.replace(/^export /gm, ""));
    assert.doesNotMatch(page, /GIVE_PACKAGE|GIVE_DIGIT|GIVE_INTEGERS|GIVE_RUNTIME/);
    if (engine === "standalone") assert.doesNotMatch(page, /instantiateBrowserWasm|createWasmCompiler/);
    const file = join(work, "playground-" + engine + ".html");
    writeFileSync(file, page, { flag: "wx" });
    return pathToFileURL(file).href;
}

// Check editor positions in the textarea's actual UTF-16 coordinates.
async function editor(page, { modules, refusals, core }, errors) {
    const source = page.locator("#source"), input = page.locator("#args");
    const value = page.locator("#value"), download = page.locator("#download");
    const names = new Map([...modules, ...refusals].map(r => [r.Source, r.Name]));
    const ready = () => page.waitForFunction(() => !document.getElementById("run").disabled);
    await ready();
    assert.equal(await value.textContent(), "25", await page.locator("#status").textContent());
    async function submit(text, args) {
        await source.fill(text);
        await input.fill(args);
        assert.equal(await download.getAttribute("href"), null, "Edit retained a stale download");
        await page.locator("#run").click();
        await ready();
    }
    async function edit(text, args, expected) {
        await submit(text, args);
        assert.equal(await value.textContent(), expected, names.get(text) + " (" + args + ") " + await page.locator("#status").textContent());
    }
    async function checkDownload(sample) {
        assert.match(await download.getAttribute("href"), /^blob:/);
        const bytes = await download.evaluate(async a => Array.from(new Uint8Array(await (await fetch(a.href)).arrayBuffer())));
        assert.equal(Buffer.from(bytes).toString("base64"), sample.Image);
    }
    if (core) {
        const find = name => modules.find(m => m.Name === name);
        await edit(find("constant").Source, "", "8128");
        await edit(find("checked-group").Source, "2147483647", "Overflow");
        for (const [args, fault] of [["0,32", "DivisionByZero"], ["0,-1", "Bounds"]]) {
            try { await edit(find("fault-order").Source, args, fault); }
            catch (error) { errors.push("editor fault-order(" + args + "): " + error.message); }
        }
        const text = find("utf16-edit-a").Source;
        await edit(text, "0", "13");
        await checkDownload(find("utf16-edit-a"));
        for (const arg of ["1.5", "2147483648", "-2147483649", "0x10"]) {
            await edit(text, arg, "Invalid input");
            assert.equal(await download.getAttribute("href"), null);
        }
        await edit(text, "2,3", "Check arguments");
        assert.equal(await download.getAttribute("href"), null);
    }
    const edits = refusals;
    const repaired = [], blocked = [], locations = [];
    const faults = new Set();
    let carets = 0;
    for (const bad of edits) {
        try {
            await submit(bad.Source, "");
            const { text, selection, status, label, downloadable } = await source.evaluate(s => ({
                text: s.value, selection: [s.selectionStart, s.selectionEnd],
                status: document.getElementById("status").textContent,
                label: document.getElementById("value").textContent,
                downloadable: document.getElementById("download").hasAttribute("href")
            }));
            const position = at => at == null || at < 0 ? null : editorOffset({ ...bad, At: at }, text);
            const expected = position(bad.At);
            const match = /^UTF-16 offset (\d+)$/.exec(status);
            locations.push({ name: bad.Name, normalized: text !== bad.Source, expected,
                reference: position(bad.ReferenceAt), reported: match ? Number(match[1]) : null,
                selection, label, downloadable });
            assert.equal(label, "Invalid or unsupported source", status);
            assert.notEqual(expected, null);
            assert.equal(status, "UTF-16 offset " + expected);
            assert.deepEqual(selection, [expected, expected]);
            assert.equal(downloadable, false);
            carets++;
        } catch (error) {
            errors.push("editor " + bad.Name + ": " + error.message);
        }
        // Try the corresponding valid edit even after an unexpected result.
        // Matching an offset by rejecting both spellings is weak evidence.
        if (!bad.Repair) continue;
        try {
            const good = modules.find(m => m.Name === bad.Repair);
            if (!good) {
                assert.ok(refusals.some(r => r.Name === bad.Repair && !r.Code), "Missing repair " + bad.Repair);
                blocked.push(bad.Name);
                continue;
            }
            const { Args, Status, Value } = good.Calls[0];
            assert.equal(Status, 0, "Use a successful first call for editor repair");
            await edit(good.Source, Args.join(","), String(Value));
            await checkDownload(good);
            repaired.push(bad.Name);
            // A valid image is still downloadable when a different input
            // traps. Exercise each available fault label in the actual UI.
            for (const row of good.Calls) {
                if (!row.Status || faults.has(row.Status)) continue;
                await edit(good.Source, row.Args.join(","), outcomes[row.Status]);
                await checkDownload(good);
                faults.add(row.Status);
            }
        } catch (error) {
            errors.push("repair after " + bad.Name + ": " + error.message);
        }
    }
    if (core) {
        // Invalidate the request in the same browser turn, before the
        // worker can deliver a response. Only the next edit can publish.
        await source.fill(modules.find(m => m.Name === "utf16-edit-a").Source);
        await input.fill("0");
        const state = await page.evaluate(() => {
            const run = document.getElementById("run");
            run.click();
            const pending = run.disabled;
            const text = document.getElementById("source");
            text.value = "";
            text.dispatchEvent(new Event("input", { bubbles: true }));
            return [pending, run.disabled, document.getElementById("value").textContent];
        });
        assert.deepEqual(state, [true, false, "Ready"]);
        assert.equal(await download.getAttribute("href"), null);
        const repair = modules.find(m => m.Name === "utf16-edit-b");
        await edit(repair.Source, "0", "-13");
        await checkDownload(repair);
    }
    console.log("Editor: " + carets + "/" + edits.length + " UTF-16 carets, " + errors.length + " issues");
    if (repaired.length + blocked.length)
        console.log("Editor repairs: " + repaired.length + " executed and downloaded, " + blocked.length + " unsupported");
    return { carets, requested: edits.length, locations, repaired, blocked, faults: Array.from(faults, n => outcomes[n]) };
}

// This function runs in the browser. Send the worker only fresh text and
// arguments, then return its transferred bytes for independent comparison.
async function compile(requests) {
    const script = document.getElementById("worker").textContent;
    const url = URL.createObjectURL(new Blob([script], { type: "text/javascript" }));
    const worker = new Worker(url);
    const observations = [];
    try {
        for (const request of requests) {
            const result = await new Promise((resolve, reject) => {
                const timer = setTimeout(() =>
                    reject(new Error("Compiler worker timed out at edit " + observations.length)), 20000);
                worker.onerror = e => { clearTimeout(timer); reject(new Error(e.message)); };
                worker.onmessage = e => { clearTimeout(timer); resolve(e.data); };
                worker.postMessage(request);
            });
            observations.push({ ...result, bytes: result.bytes ? Array.from(result.bytes) : undefined });
        }
        return observations;
    } finally {
        worker.terminate();
        URL.revokeObjectURL(url);
    }
}

export async function testBrowser(work, file, browser, suite, observe, engine, delivery) {
    const { modules, refusals } = suite;
    const type = browser === "webkit" ? webkit : chromium;
    const name = type.name();
    const context = await type.launchPersistentContext(join(work, "profile-" + engine + "-" + name), {
        executablePath: browser === name ? undefined : browser,
        args: type === chromium ? ["--js-flags=--wasm-num-compilation-tasks=1", "--num-raster-threads=1"] : [],
        headless: true, offline: true, serviceWorkers: "block", timeout: 120000
    });
    try {
        const page = context.pages()[0] ?? await context.newPage();
        const errors = [];
        page.on("pageerror", error => errors.push(error.message));
        // WebKit can refuse Blob reads in workers with a file origin. Keep
        // this route explicit and serve only the unmodified document, once.
        const url = delivery === "intercept" ? "https://give.invalid/playground.html" : file;
        let served = false;
        await context.route(/^https?:/, route => {
            const request = route.request();
            if (request.url() === url && request.resourceType() === "document" &&
                request.method() === "GET" && !served) {
                served = true;
                return route.fulfill({ path: fileURLToPath(file), contentType: "text/html" });
            }
            errors.push("Unexpected request " + request.url());
            return route.abort();
        });
        await page.goto(url, { waitUntil: "domcontentloaded", timeout: 120000 });
        assert.equal(served, delivery === "intercept");
        console.log(name, context.browser().version(), served ? "intercepted HTTPS" : "file",
            await page.evaluate(() => navigator.userAgent));
        const version = context.browser().version();
        let editorResult;
        try { editorResult = await editor(page, suite, errors); }
        catch (error) { errors.push("editor: " + error.message); }
        const requests = [
            ...modules.map(m => ({ source: m.Source, args: m.Calls[0].Args })),
            ...refusals.map(r => ({ source: r.Source, args: [] }))
        ];
        // Inspect the actual worker responses before comparing exported results.
        // A failing compilation must not discard evidence for later edits.
        const paths = [];
        async function inspect(path, run) {
            try {
                const results = await run();
                assert.equal(results.length, requests.length);
                const programs = [], accepted = [];
                for (const [i, sample] of modules.entries()) {
                    try {
                        programs.push(verifyImage(sample, results[i], path === "worker"));
                        accepted.push(sample);
                    } catch (error) {
                        errors.push(path + " " + sample.Name + ": " + error.message);
                    }
                }
                const rows = await page.evaluate(observe, programs);
                paths.push({ path, accepted, rows, refusals: results.slice(modules.length) });
            } catch (error) {
                errors.push(path + ": " + error.message);
            }
        }
        await inspect("worker", () => page.evaluate(compile, requests));
        if (suite.parity) {
            const sources = requests.map(r => r.source);
            const image = file => readFileSync(join(work, file)).toString("base64");
            if (engine === "standalone") {
                await inspect("direct", () => page.evaluate(direct, { image: image("give-compiler.wasm"), sources }));
            } else if (engine === "wasm") {
                await inspect("direct", () => page.evaluate(hosted, {
                    host: readFileSync(join(work, "BrowserWasm.mjs"), "utf8"),
                    compiler: image("compiler.wasm"), diagnostics: image("offset.wasm"), sources
                }));
            }
        }
        // A successful first response is insufficient. Reuse one fresh
        // worker per control and preserve every failure in request order.
        const repeats = [];
        for (const sample of modules.filter(m => m.Name.startsWith("repeat-"))) {
            const request = { source: sample.Source, args: sample.Calls[0].Args };
            const sequence = [];
            try {
                const responses = await page.evaluate(compile, Array(6).fill(request));
                assert.equal(responses.length, 6);
                for (const [index, response] of responses.entries()) {
                    try {
                        verifyImage(sample, response, true);
                        sequence.push({ size: response.bytes.length });
                    } catch (error) {
                        sequence.push({ problem: response.problem ?? error.message });
                        errors.push(sample.Name + " request " + (index + 1) + ": " + error.message);
                    }
                }
            } catch (error) {
                errors.push(sample.Name + ": " + error.message);
            }
            repeats.push({ name: sample.Name, sequence });
            console.log(sample.Name + ": " + sequence.filter(r => r.size).length + "/6 worker images matched");
        }
        return { name, version, paths, editorResult, repeats, errors };
    } finally {
        await context.close();
    }
}
