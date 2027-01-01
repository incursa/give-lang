// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// Build only the test images. Run the actual offline templates over file URLs.
const assert = require("node:assert/strict");
const {execFileSync} = require("node:child_process");
const fs = require("node:fs");
const path = require("node:path");
const {pathToFileURL} = require("node:url");
const {chromium} = require("playwright");
const {image, manifest} = require("./browser-contracts.cjs");
const experiments = path.resolve(__dirname, "../..");
const lib = path.join(experiments, "Library/bin/Release/net10.0/Monad.Library.dll");
const numeric = path.join(experiments, "NumericHost");
const checked = path.join(numeric, "bin/Release/net10.0/GiveApp.dll");
const scratch = path.resolve(experiments, "../tmp");
fs.mkdirSync(scratch, {recursive: true});
const work = fs.mkdtempSync(path.join(scratch, "workbench-"));
const read = name => fs.readFileSync(path.join(__dirname, name), "utf8");
function dotnet(args, input) {
    try { return execFileSync("dotnet", args, {input, cwd: work, timeout: 120000}); }
    catch (error) {
        if (error.stdout?.length) console.error(error.stdout.toString().slice(-2048));
        throw error;
    }
}
const cases = [-2147483648, -1, 0, 1, 2, 3, 12, 13, 8454660, 8454661, 286331149, 322122541, 2147483647];
const rows = cases.join("\n") + "\n";

function source(name, text) {
    const file = name + ".gv";
    fs.writeFileSync(path.join(work, file), text);
    fs.writeFileSync(path.join(work, file + ".json"), JSON.stringify({schema: "give.project.v3", source: file}));
    return file;
}

function compile(name, command) {
    const model = path.join(work, name + ".json");
    fs.writeFileSync(model, dotnet([lib, ...command]));
    const expected = dotnet([checked, model], rows).toString().trim().split(/\r?\n/);
    assert.equal(expected.length, cases.length);
    const output = {expected};
    for (const target of ["cil,wasm", "wasm"]) {
        const dir = path.join(work, name + "-" + target.replace(",", "-"));
        dotnet([lib, "compile-plan", "--target", target, model, dir]);
        const bytes = fs.readFileSync(path.join(dir, "GiveNumeric.wasm"));
        const api = JSON.parse(fs.readFileSync(path.join(dir, "api.json")));
        output[target === "wasm" ? "single" : "pair"] = {api, bytes, dir};
    }
    assert.deepEqual(output.pair.bytes, output.single.bytes);
    assert.equal(output.pair.api.planSha256, output.single.api.planSha256);
    return output;
}

function compareCil(builds) {
    // As in target_checks.py, compile one consumer of the paired ABI, then
    // replace only its generated DLL between processes.
    const dir = path.join(work, "consumer");
    const reference = builds[0].pair.dir;
    fs.writeFileSync(path.join(reference, "PublishedCells.g.cs"),
        'internal static class PublishedCells { internal const string Unsigned = "00"; }\n');
    const consumer = [numeric, "--artifacts-path", path.join(work, "out"),
        "-m:1", "-nr:false", "-p:KernelDir=" + reference];
    // The compiled consumer has a different dependency graph from the checked
    // host. Keep its assets isolated so it cannot replace the reference build.
    dotnet(["restore", ...consumer, "--disable-parallel", "-p:NuGetAudit=false"]);
    dotnet(["build", ...consumer, "-c", "Release", "--no-restore", "--no-dependencies",
        "-p:UseSharedCompilation=false", "-o", dir]);
    for (const {expected, pair} of builds) {
        fs.copyFileSync(path.join(pair.dir, "GiveNumeric.dll"), path.join(dir, "GiveNumeric.dll"));
        const result = dotnet([path.join(dir, "GiveApp.dll")], rows);
        assert.deepEqual(result.toString().trim().split(/\r?\n/), expected);
    }
    console.log("PASS paired CIL and checked plans across", cases.length * builds.length, "rows");
}

function pageFile(name, values, suffix = "") {
    const args = ["-IB", "-c", [
        "import json, runpy, sys",
        "page = runpy.run_path('assemble_workbench.py')['browser_page']",
        "sys.stdout.buffer.write(page(sys.argv[1], **json.load(sys.stdin.buffer)).encode())"
    ].join("\n"), name];
    const html = execFileSync(process.env.PYTHON || "python3", args, {
        cwd: __dirname, input: JSON.stringify(values), timeout: 60000
    });
    assert.doesNotMatch(html.toString(), /__[A-Z_]+__/);
    const file = path.join(work, suffix + name);
    fs.writeFileSync(file, html);
    return pathToFileURL(file).href;
}

function upload({api, bytes}) {
    return [{name: "api.json", mimeType: "application/json", buffer: Buffer.from(JSON.stringify(api))},
        {name: "GiveNumeric.wasm", mimeType: "application/wasm", buffer: Buffer.from(bytes)}];
}

async function wait(page, id, text) {
    await page.waitForFunction(([id, text]) => document.getElementById(id).textContent === text, [id, text]);
}

function programs() {
    const bench = source("Bench", "namespace Bench; public int main(int n) { return Require(n >= 0, n * 254); }");
    const table = source("Table", 'namespace Table; private const bytes Values = Unhex("00ff2a");' +
        ' public int main(int n) { return Values[n]; }');
    const units = compile("units", ["project-plan", bench]);
    const prices = compile("prints", ["project-plan", source("Price", read("../Starter/Price.gv"))]);
    const lookup = compile("lookup", ["project-plan", table]);
    const estimate = read("assets/Split/Estimate.gv"), rates = read("../Split/Rates.gv");
    const shop = cost => compile("shop" + cost, ["http-plan", "--source",
        source("Rates", rates.replace("CentsPerSheet = 80;", "CentsPerSheet = " + cost + ";")),
        source("Estimate", estimate)]);
    const old = shop(80), edited = shop(90);
    const builds = [units, prices, lookup, old, edited];
    if (process.argv.includes("--cil")) compareCil(builds);

    return {units, prices, lookup, old, edited, builds, estimate, rates};
}

async function test(browser, {units, prices, lookup, old, edited, builds, estimate, rates}) {
    const page = await browser.newPage({offline: true});
    page.setDefaultTimeout(15000);
    const problems = [];
    page.on("pageerror", e => problems.push(e.message));
    page.on("request", r => { if (!r.url().startsWith("file:") && !r.url().startsWith("blob:")) problems.push(r.url()); });
    const url = pageFile("Run in Browser.html", {
        WASM: units.pair.bytes.toString("base64"), DIGEST: units.pair.api.wasmSha256, PLAN: units.pair.api.planSha256
    });
    await page.goto(url);
    const field = id => page.locator("#" + id);
    await wait(page, "value", "3048");
    await field("own").locator("summary").click();
    for (const {single, pair, expected} of builds) {
        for (const item of [single, pair]) {
            await field("files").setInputFiles(upload(item));
            await wait(page, "status", "Ready");
            assert.equal(await field("submit").isEnabled(), true);
            assert.ok((await field("identity").textContent()).endsWith(pair.api.wasmSha256));
            // Compare every status and payload in the browser's JS realm.
            const results = await page.evaluate(async ({encoded, hash, cases}) => {
                const run = await GiveNumeric.bind(Uint8Array.from(atob(encoded), c => c.charCodeAt(0)), hash);
                return cases.map(n => run(BigInt(n)).join(","));
            }, {encoded: item.bytes.toString("base64"), hash: pair.api.wasmSha256, cases});
            assert.deepEqual(results, expected);
        }
    }
    console.log("PASS offline Chromium", browser.version(), "checked vs Wasm,", builds.length * cases.length * 2, "rows");

    async function calculate(n, answer) {
        await field("n").fill(n);
        await field("submit").click();
        await wait(page, "value", answer);
    }
    await calculate("13", "180");
    await calculate("-1", "Contract");
    await calculate("286331149", "Overflow");
    await calculate("2147483648", "Out of range");
    await field("files").setInputFiles(upload(lookup.single));
    await wait(page, "status", "Ready");
    await calculate("2", "42");
    await calculate("3", "Bounds");
    await calculate("0", "0");

    const noInput = image({args: [], body: [65, 0, 66, 42]});
    const start = image({start: true});
    for (const [item, reason] of [
        [{api: units.single.api, bytes: prices.single.bytes}, /digest/],
        [{api: manifest(noInput), bytes: noInput}, /signature/],
        [{api: manifest(start), bytes: start}, /start function/],
        [{api: {...units.single.api, target: "cil"}, bytes: units.single.bytes}, /target wasm/]
    ]) {
        await field("files").setInputFiles(upload(item));
        await wait(page, "value", "Check the pair");
        assert.match(await field("message").textContent(), reason);
        assert.equal(await field("submit").isDisabled(), true);
        assert.equal(await field("identity").textContent(), "");
    }

    const trap = image({body: [0]});
    await field("files").setInputFiles(upload({api: manifest(trap), bytes: trap}));
    await wait(page, "status", "Ready");
    await calculate("1", "Unable to run");
    assert.match(await field("detail").textContent(), /trapped/);

    // Finish a delayed file read after a different selection has won.
    await page.evaluate(() => {
        const original = File.prototype.arrayBuffer;
        File.prototype.arrayBuffer = async function() {
            File.prototype.arrayBuffer = original;
            await new Promise(resolve => { window.releaseRead = resolve; });
            return original.call(this);
        };
    });
    await field("files").setInputFiles(upload(prices.single));
    await wait(page, "status", "Loading");
    await field("reset").click();
    await wait(page, "value", "3048");
    await page.evaluate(() => window.releaseRead());
    await calculate("1", "254");

    // A response from a canceled worker must never replace the new result.
    await page.evaluate(() => {
        const Real = Worker;
        window.Worker = class {
            postMessage() { window.finishOld = () => this.onmessage({data: {result: [0, 99n]}}); }
            terminate() { window.Worker = Real; }
        };
    });
    await calculate("2", "…");
    await calculate("3", "762");
    await page.evaluate(() => window.finishOld());
    assert.equal(await field("value").textContent(), "762");

    await page.evaluate(() => {
        window.Worker = class {
            postMessage() { queueMicrotask(() => this.onmessage({data: {result: [1, 7n]}})); }
            terminate() {}
        };
    });
    await calculate("4", "Unable to run");
    assert.match(await field("detail").textContent(), /Invalid Wasm result/);
    await page.evaluate(() => {
        window.Worker = class { postMessage() {} terminate() { window.stopped = true; } };
    });
    await calculate("5", "Unable to run");
    assert.match(await field("detail").textContent(), /five seconds/);
    assert.ok(await page.evaluate(() => window.stopped));
    await page.evaluate(() => { window.Worker = undefined; });
    await calculate("6", "Unable to run");
    assert.match(await field("detail").textContent(), /Web Workers/);

    const quote = {CALLER: estimate, LIBRARY: rates, OLD_WASM: old.pair.bytes.toString("base64"),
        OLD_HASH: old.pair.api.wasmSha256, NEW_WASM: edited.pair.bytes.toString("base64"),
        NEW_HASH: edited.pair.api.wasmSha256};
    await page.goto(pageFile("Compare prices.html", quote));
    await wait(page, "original", "160¢");
    await wait(page, "edited", "180¢");
    await field("quantity").fill("-1");
    await field("submit").click();
    await wait(page, "original", "Contract");
    await wait(page, "edited", "Contract");
    await page.goto(pageFile("Compare prices.html", {...quote, NEW_HASH: quote.OLD_HASH}, "bad-"));
    await wait(page, "original", "Waiting");
    assert.equal(await field("edited").textContent(), "Waiting");
    assert.equal(await field("submit").isDisabled(), true);
    assert.match(await field("notice").textContent(), /digest/);
    assert.deepEqual(problems, []);
    console.log("PASS file selection, workers, stale replies, faults, recovery and paired price integrity");
}

async function main() {
    const inputs = programs();
    const browser = await chromium.launch({executablePath: process.env.CHROMIUM,
        args: ["--disable-gpu", "--renderer-process-limit=1"]});
    try { await test(browser, inputs); }
    finally { await browser.close(); }
}

main().finally(() => {
    assert.equal(path.dirname(fs.realpathSync(work)), fs.realpathSync(scratch));
    fs.rmSync(work, {recursive: true, force: true});
}).catch(error => { console.error(error); process.exitCode = 1; });
