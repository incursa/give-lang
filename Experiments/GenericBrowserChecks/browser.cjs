// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";

const {readFileSync, statSync} = require("node:fs");
const {join} = require("node:path");
const {loadBundle, loadStandalone} = require("./bundle.cjs");

function select(cases, prefix) {
    const ids = new Map();
    for (const probe of cases) {
        if (!probe.id || ids.has(probe.id) || typeof probe.source !== "string" || !probe.source.length ||
            !Array.isArray(probe.samples) || Boolean(probe.samples.length) === Boolean(probe.reject))
            throw new Error("Malformed or duplicate case " + probe.id);
        const int = x => Number.isInteger(x) && (x | 0) === x;
        for (const s of probe.samples) {
            if (!int(s.input) || !int(s.expected) || !int(s.status) || s.status < 0 || s.status > 3 ||
                (s.status !== 0 && s.expected !== 0)) throw new Error("Invalid sample " + probe.id);
        }
        if (probe.reject) {
            const {positive, start, length} = probe.reject;
            if (!ids.has(positive) || ids.get(positive).reject || !int(start) || !int(length) ||
                start < 0 || length < 0 || start + length > probe.source.length)
                throw new Error("Invalid refusal " + probe.id);
        }
        ids.set(probe.id, probe);
    }
    const chosen = new Set();
    for (const p of cases.filter(c => c.id.startsWith(prefix))) {
        if (p.reject) chosen.add(p.reject.positive);
        chosen.add(p.id);
    }
    if (!chosen.size) throw new Error("No cases matched " + prefix);
    return cases.filter(p => chosen.has(p.id));
}

async function loadWorker(page, html) {
    await page.addScriptTag({path: join(__dirname, "observe.js")});
    // Load only the offline page's worker, without running its UI or providing
    // any reference compiler outputs. A shared worker sees successive edits.
    await page.evaluate(source => {
        const doc = new DOMParser().parseFromString(source, "text/html");
        const script = doc.querySelector("script#worker");
        if (!script || !script.textContent.trim()) throw new Error("Missing compiler worker");
        const url = URL.createObjectURL(new Blob([script.textContent], {type: "text/javascript"}));
        let worker;
        window.compileProbe = (probe, positivePassed) => new Promise((resolve, reject) => {
            worker ??= new Worker(url);
            function stop(message) {
                clearTimeout(timer);
                worker.terminate();
                worker = undefined;
                reject(new Error(message));
            }
            const timer = setTimeout(() => stop("Compiler worker timed out"), 20000);
            worker.onerror = e => stop(e.message || "Worker error");
            worker.onmessageerror = () => stop("Invalid worker message");
            worker.onmessage = event => {
                clearTimeout(timer);
                try { resolve(observe(probe, event.data, positivePassed)); }
                catch (error) { reject(error); }
            };
            worker.postMessage({source: probe.source, args: [probe.samples[0]?.input ?? 0]});
        });
    }, html);
}

async function check(page, probes) {
    const accepted = new Set();
    const totals = {executed: 0, refused: 0, unsupported: 0, unverified: 0, failed: 0, samples: 0};
    for (const probe of probes) {
        try {
            const verified = probe.reject && accepted.has(probe.reject.positive);
            const outcome = await page.evaluate(([p, ok]) => window.compileProbe(p, ok), [probe, verified]);
            if (outcome.state === "executed") accepted.add(probe.id);
            totals[outcome.state]++;
            totals.samples += outcome.samples ?? 0;
            const position = outcome.at === undefined ? "" : " at " + outcome.at;
            console.log(outcome.state + " " + probe.id + position);
        } catch (error) {
            totals.failed++;
            console.error("FAIL", probe.id, error.message);
        }
    }
    console.log("Browser", JSON.stringify(totals));
    return totals.executed + totals.refused === probes.length ? 0 : 1;
}

async function main(args) {
    if (args.length !== 2 && !(args.length === 4 && args[2] === "--filter" && args[3]))
        throw new Error("Usage: node browser.cjs <offline.html|bundle|give-compiler.wasm> <cases.json> [--filter <prefix>]");
    const directory = statSync(args[0]).isDirectory();
    const probes = select(JSON.parse(readFileSync(args[1], "utf8")), args[3] ?? "");
    const {chromium} = require("playwright");
    const browser = await chromium.launch({
        executablePath: process.env.GIVE_CHROMIUM,
        headless: true
    });
    try {
        const page = await browser.newPage({offline: true, serviceWorkers: "block"});
        console.log("Chromium", browser.version(), probes.length, "cases");
        let unexpected = [];
        if (directory) unexpected = await loadBundle(page, args[0]);
        else if (args[0].endsWith(".wasm")) unexpected = await loadStandalone(page, args[0]);
        else await loadWorker(page, readFileSync(args[0], "utf8"));
        const status = await check(page, probes);
        if (unexpected.length) throw new Error("Unexpected requests: " + unexpected.join(", "));
        return status;
    } finally {
        await browser.close();
    }
}

if (require.main === module)
    main(process.argv.slice(2)).then(code => { process.exitCode = code; })
        .catch(error => { console.error(error); process.exitCode = 2; });

module.exports = {select};
