// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// node Experiments/Data/browser-test.cjs [--browser]
// --browser also checks the generated applications offline in Chromium (Playwright).
"use strict";
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const { spawnSync } = require("node:child_process");
require("../Text/browser.js");
require("./browser.js");

const driver = path.join(__dirname, "bin/Release/net10.0/Monad.Data.dll");
function dotnet(args, input, expected = 0) {
    const answer = spawnSync("dotnet", args, { input, maxBuffer: 8_388_608, timeout: 60_000 });
    if (answer.error) throw answer.error;
    assert.equal(answer.status, expected, args.join(" ") + "\n" + answer.stderr + answer.stdout.slice(0, 1024));
    return answer.stdout;
}

function compile(work, name, source) {
    const file = source ? path.join(work, name + ".msf") : path.join(__dirname, "examples", name + ".msf");
    if (source) fs.writeFileSync(file, source);
    const dir = path.join(work, name);
    dotnet([driver, "build", file, dir]);
    const bytes = fs.readFileSync(path.join(dir, "app.wasm"));
    const { graph } = JSON.parse(fs.readFileSync(path.join(dir, "app.json"), "utf8"));
    const module = new WebAssembly.Module(bytes);
    assert.deepEqual(WebAssembly.Module.exports(module), [{ name: "eval", kind: "function" }]);
    assert.ok(WebAssembly.Module.imports(module).every(i => i.module === "bcl" && i.kind === "function"));
    return { file, bytes, graph };
}

async function test(work, page) {
    let cases = 0;
    const operations = new Set();
    const app = (name, body, helpers = "") => compile(work, name, "text main(text source){" + body + "}" + helpers);
    async function check({ file, bytes, graph }, input, result, options = {}) {
        const { delay = 0, rate = "13", fail = false, demand, success = result !== null } = options;
        const host = { delay, rate, fail };
        const args = [driver, "run", file, "--json", "--delay", String(delay), "--rate", rate];
        if (fail) args.push("--fail");
        if (demand !== undefined) {
            args.push("--demand", demand);
            host.demand = demand;
        }
        const reference = JSON.parse(dotnet(args, Buffer.from(input), success ? 0 : 2));
        const observed = [];
        const report = await runData(bytes, graph, input, { ...host, observe: event => observed.push(event) });
        const label = path.basename(file) + " (" + (demand ?? "default") + ")";
        assert.deepEqual(report, reference, label + " vs CLI");
        assert.deepEqual(observed, report.events);
        assert.equal(report.result, result);
        assert.equal(report.success, success);
        assert.equal(report.peakLive, Math.max(...observed.map(e => e.live)));
        assert.equal(observed.at(-1).kind, "drain");
        assert.equal(observed.at(-1).live, 0);
        for (const [i, e] of observed.entries()) {
            assert.equal(e.index, i);
            for (const field of [e.preview, e.error])
                if (field !== null) assert.ok(field.length <= 100 && !/[\uD800-\uDFFF]/u.test(field));
            if (e.kind === "start") operations.add(graph.nodes[e.id - 1].op);
            if (e.kind === "publish" && demand !== "eager") assert.equal(e.live, 1);
        }
        if (page) {
            const actual = await page.evaluate(({ bytes, graph, input, options }) =>
                globalThis.runData(new Uint8Array(bytes).buffer, graph, input, options),
                { bytes: [...bytes], graph, input, options: host });
            assert.deepEqual(actual, reference, label + " in Chromium vs CLI");
        }
        cases++;
        return observed;
    }

    const quote = compile(work, "quote");
    const serial = compile(work, "serial");
    const modes = ["deferred", "prefetch", "eager"];
    const readId = quote.graph.nodes.find(n => n.op === "ReadText").id;
    const deferred = await check(quote, "4", "48", { fail: true });
    assert.deepEqual(deferred, await check(quote, "4", "48", { demand: "deferred", fail: true }));
    assert.deepEqual(deferred.filter(e => e.id === readId).map(e => e.kind), ["skipped"]);
    const prefetch = await check(quote, "4", "48", { demand: "prefetch", delay: 900, fail: true });
    const kinds = prefetch.map(e => e.kind);
    assert.ok(kinds.indexOf("publish") < kinds.indexOf("cancel-request"));
    assert.ok(kinds.indexOf("cancel-request") < kinds.indexOf("canceled"));
    const eager = await check(quote, "4", "48", { demand: "eager", delay: 10, fail: true, success: false });
    assert.deepEqual(eager.slice(-3).map(e => e.kind), ["publish", "failed", "drain"]);
    assert.equal(eager.at(-2).id, readId);
    assert.ok(!eager.some(e => e.kind === "cancel-request"));
    for (const demand of modes) {
        const events = await check(serial, "4", "48", { demand, delay: 10 });
        assert.ok(!events.some(e => e.kind === "cancel-request"));
        await check(serial, "4", null, { demand, fail: true });
        await check(quote, "10", "140", { demand, delay: 10 });
    }
    await check(quote, "10", "-20", { rate: "-3" });
    await check(quote, "10", null, { fail: true });
    await check(quote, "10", null, { rate: "-0" });
    await check(quote, "invalid", null, { demand: "prefetch", delay: 900 });
    await check(quote, "invalid", null, { demand: "eager", fail: true });
    // The source itself is publishable before any operation starts. Only eager
    // must execute this independent conversion, and its failure survives drain.
    const unused = app("unused", "var ignored=ParseInt(source);return source;");
    for (const demand of modes) {
        const events = await check(unused, "bad", "bad", { demand, success: demand !== "eager" });
        assert.deepEqual(events.map(e => e.kind), demand === "eager"
            ? ["input", "publish", "start", "failed", "drain"]
            : ["input", "publish", "skipped", "drain"]);
    }
    const retained = app("retained", "var ready=Trim(source);var count=Length(source);return ready;");
    const live = await check(retained, " abc ", "abc", { demand: "eager" });
    assert.equal(live.find(e => e.kind === "publish").live, 2);
    assert.equal(live.at(-2).preview, "5");
    const possible = app("possible", "var cleaned=Trim(source);var n=ParseInt(source);" +
        "if(n){return source;}else{return cleaned;}");
    const trim = possible.graph.nodes.find(n => n.op === "Trim").id;
    for (const demand of modes) {
        const events = await check(possible, "1", "1", { demand });
        assert.deepEqual(events.filter(e => e.id === trim).map(e => e.kind),
            demand === "deferred" ? ["skipped"] : ["start", "ok"]);
    }
    const shared = app("shared", "var first=ReadText(input.first);var second=ReadText(input.second);" +
        "var n=ParseInt(source);if(n){return first;}else{var both=Concat(first,second);return both;}");
    await check(shared, "0", "1313");
    const nested = app("nested", "var n=ParseInt(source);if(n){var r=Pick(n,source);return r;}else{return source;}",
        "text Pick(int n,text raw){if(n<4){var a=Trim(raw);return a;}else{var r=ReadText(input.rate);return r;}}");
    for (const demand of modes) await check(nested, "0", "0", { demand, fail: true });
    await check(nested, "-1", "-1", { fail: true });
    await check(nested, "4", "13");
    await check(compile(work, "inventory"), " one \r\n\r two\none\n\uFEFF", "2");
    await check(compile(work, "hex"), "\uFEFF😀", "7\nefbbbff09f9880");
    const identity = app("identity", "return source;");
    await check(identity, "", "");
    const long = "a".repeat(98) + "😀tail";
    await check(identity, long, long);
    await check(app("length", "var a=Length(source);var b=FormatInt(a);return b;"), long, "104");

    const canonical = app("canonical", "var a=ParseInt(source);var b=FormatInt(a);return b;");
    for (const input of ["-2147483648", "2147483647", "0"]) await check(canonical, input, input);
    for (const input of ["-2147483649", "2147483648", "-0", "+3", "01", "0\n", "", "1\0", "1e1"])
        await check(canonical, input, null);
    const math = app("math", "var n=ParseInt(source);var m=(n / -1) + (n % -1) - 1;var r=FormatInt(m);return r;");
    await check(math, "-2147483648", "2147483647");
    const guarded = app("guarded", "var n=ParseInt(source);if(n){var x=-11/n;var s=FormatInt(x);return s;}" +
        "else{var y=5%n;var f=FormatInt(y);return f;}");
    await check(guarded, "2", "-5");
    await check(guarded, "0", null);
    const serialHelper = app("barrier", "var ignored=Ensure(source);return source;",
        "serial bytes Ensure(text value){var n=ParseInt(value);var bytes=Utf8(value);return bytes;}");
    await check(serialHelper, "33", "33");
    await check(serialHelper, "oops", null);
    const codec = app("codec", "var a=Trim(source);var b=Unhex(a);var c=ConcatBytes(b,b);var d=Base64(c);" +
        "var e=Unbase64(d);var f=DecodeUtf8(e);var g=Concat(f,a);return g;");
    await check(codec, " 41 ", "AA41");
    await check(codec, "GG", null);
    await check(codec, "ff", null);
    const ordered = app("ordered", "var a=SplitLines(source);var b=Sort(a);var c=Reverse(b);var d=JoinLines(c);return d;");
    await check(ordered, "𐀀\n\uE000", "\uE000\n𐀀");
    await check(ordered, "\n".repeat(65_536), null);
    const sizes = app("sizes", "var a=SplitLines(source);var b=AppendLines(a,a);var n=Count(b);var r=FormatInt(n);return r;");
    await check(sizes, "a".repeat(524288) + "\n".repeat(32767), "65536");
    await check(sizes, "a".repeat(524289) + "\n".repeat(32768), null);
    const chain = Array.from({ length: 256 }, (_, i) => "var v" + i + "=Trim(" + (i ? "v" + (i-1) : "source") + ");");
    await check(app("chain", chain.join("") + "return v255;"), " edge ", "edge");

    const choice = compile(work, "choice", fs.readFileSync(path.join(__dirname, "fixtures/choice.msf"), "utf8"));
    const input = { bytes: [...choice.bytes], graph: choice.graph };
    const expected = ["raw", null, "raw", null];
    assert.deepEqual(await choiceOrders(input), expected);
    if (page) assert.deepEqual(await page.evaluate(choiceOrders, input), expected);
    await hostChecks(quote, identity, shared);
    assert.equal(operations.size, 32, [...operations].sort().join(", "));
    console.log("PASS data CLI and Wasm in Node" + (page ? " and offline Chromium" : "") +
        ", " + cases + " full reports, " + operations.size + " operations, host cleanup and bounds.");
}

// Standalone so Playwright can run the same gate sequence in the page.
async function choiceOrders({ bytes, graph }) {
    const results = [];
    for (const first of ["rate", "test"]) for (const selected of [false, true]) {
        const firstId = graph.nodes.find(n => n.resource === first).id;
        let release;
        const gate = new Promise(resolve => { release = resolve; });
        const report = await globalThis.runData(new Uint8Array(bytes), graph, "raw", {
            demand: "prefetch",
            async read(key) {
                if (key !== first) await gate;
                return key === "rate" ? "bad" : selected ? "10" : "1";
            },
            observe(e) {
                if (e.id === firstId && e.kind === "ok") release();
            }
        });
        const parse = graph.nodes.find(n => n.op === "ParseInt").id;
        if (report.success === selected ||
            report.events.filter(e => e.kind === "ok" && graph.nodes[e.id - 1].op === "ReadText").length !== 2 ||
            !report.events.some(e => e.id === parse && e.kind === (selected ? "failed" : "skipped")))
            throw new Error("Wrong conversion outcome with " + first + " first.");
        results.push(report.result);
    }
    return results;
}

async function hostChecks({ bytes, graph }, identity, shared) {
    // The first provider feeds both arms. Hold it until the second is stopped
    // so the assertion is independent of host timer ordering.
    let completeFirst;
    const stopped = [];
    const pair = await runData(shared.bytes, shared.graph, "1", {
        demand: "prefetch",
        read: (resource, signal) => new Promise((resolve, reject) => {
            if (resource === "first") completeFirst = resolve;
            signal.addEventListener("abort", () => {
                stopped.push(resource);
                reject(signal.reason);
                if (resource === "second") completeFirst("kept");
            });
        })
    });
    assert.deepEqual(stopped, ["second"]);
    assert.equal(pair.result, "kept");
    assert.ok(pair.success);
    const run = options => runData(bytes, graph, "4", { demand: "prefetch", ...options });
    for (const demand of ["", null, "Deferred", "other", 0])
        await assert.rejects(run({ demand }), /demand/);
    const immediate = await run({ delay: 0, fail: true });
    assert.equal(immediate.result, "48");
    assert.equal(immediate.success, false);
    assert.equal(immediate.events.at(-2).error, "Read failed for rate.");
    assert.ok(!immediate.events.some(e => e.kind === "cancel-request"));
    let stops = 0, cleaned = false;
    const late = await run({
        read(resource, signal, onStop) {
            assert.equal(resource, "rate");
            onStop(async () => {
                stops++;
                await new Promise(resolve => setTimeout(resolve, 5));
                cleaned = true;
                throw new Error("cleanup failed");
            });
            return new Promise((_, reject) => signal.addEventListener("abort", () => reject(new Error("late failure"))));
        }
    });
    assert.equal(stops, 1);
    assert.ok(cleaned);
    assert.equal(late.success, false);
    assert.equal(late.result, "48");
    assert.equal(late.events.at(-2).error, "late failure | cleanup failed");
    assert.equal(late.events.at(-1).kind, "drain");

    const delayed = value => (_, signal) => new Promise(resolve =>
        signal.addEventListener("abort", () => resolve(value)));
    const completed = await run({ read: delayed("late success") });
    assert.equal(completed.success, true);
    assert.equal(completed.events.at(-2).preview, "late success");
    assert.equal(completed.events.at(-1).live, 0);
    assert.equal((await run({ read: delayed("\uD800") })).success, false);
    const foreign = await run({ read: (_, signal) => new Promise((_, reject) =>
        signal.addEventListener("abort", () => reject(new DOMException("foreign", "AbortError")))) });
    assert.equal(foreign.success, false);
    assert.match(foreign.events.at(-2).error, /independently/);

    let drained = false;
    await assert.rejects(run({
        observe(event) { if (event.kind === "start") throw new Error("observer failure"); },
        read: (_, signal) => new Promise((_, reject) => signal.addEventListener("abort", () => {
            drained = true;
            reject(signal.reason);
        }))
    }), /observer failure/);
    assert.ok(drained);
    const concurrent = await Promise.all(["-3", "2", "99"].map(rate => runData(bytes, graph, "10", { rate, delay: 5 })));
    assert.deepEqual(concurrent.map(r => r.result), ["-20", "30", "1000"]);
    await assert.rejects(runData(bytes, graph, "\uDC00"), /UTF-16/);
    await assert.rejects(runData(bytes, graph, "x".repeat(1_048_577)), /1048576/);
    await assert.rejects(run({ delay: -1 }), /60000/);
    await assert.rejects(runData(identity.bytes, { nodes: [], result: 1 }, ""), /text result/);
    await assert.rejects(runData(bytes, { ...graph, nodes: Array(257) }, ""), /data graph/);
    const invalid = structuredClone(graph);
    invalid.nodes[0].after = [1];
    await assert.rejects(runData(bytes, invalid, ""), /data node/);
}

async function main() {
    dotnet(["build", path.join(__dirname, "Data.csproj"), "-c", "Release"]);
    const scratch = path.resolve(__dirname, "../../tmp");
    fs.mkdirSync(scratch, { recursive: true });
    const work = fs.mkdtempSync(path.join(scratch, "data-browser-"));
    let browser, page;
    try {
        if (process.argv.includes("--browser")) {
            browser = await require("playwright").chromium.launch({ executablePath: process.env.CHROMIUM });
            page = await browser.newPage({ offline: true });
            for (const file of ["../Text/browser.js", "browser.js"])
                await page.addScriptTag({ path: path.join(__dirname, file) });
        }
        await test(work, page);
    } finally {
        await browser?.close();
        fs.rmSync(work, { recursive: true, force: true });
    }
}
// A pending promise alone does not keep Node alive if a provider never settles.
const timeout = setTimeout(() => { throw new Error("Data host did not drain."); }, 120_000);
main().catch(error => { console.error(error); process.exitCode = 1; }).finally(() => clearTimeout(timeout));
