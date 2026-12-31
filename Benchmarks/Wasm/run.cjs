"use strict";
const fs = require("node:fs");
const os = require("node:os");
const path = require("node:path");
const { Worker } = require("node:worker_threads");
const { createHash } = require("node:crypto");

const out = path.resolve(__dirname, "../../tmp/wasm");
const scripts = ["../../Experiments/Text/browser.js", "../../Experiments/PlanBrowser/browser.js", "./kernel.js", "./bench.js"];
for (const script of scripts) require(script);
const read = name => fs.readFileSync(path.resolve(out, name));
const input = { doc: JSON.parse(read("pair.json")), wasm: Array.from(read("pair.wasm")) };
const worker = path.join(__dirname, "worker.js");

async function browserRun(options) {
    const { chromium } = require("playwright");
    const browser = await chromium.launch({ executablePath: process.env.CHROMIUM });
    try {
        const page = await browser.newPage({ offline: true });
        for (const file of scripts) await page.addScriptTag({ path: path.resolve(__dirname, file) });
        const data = await page.evaluate(async ({ input, source, options }) => {
            const url = URL.createObjectURL(new Blob([source], { type: "text/javascript" }));
            try { return await runWasmBenchmark(input, () => new Worker(url), options); }
            finally { URL.revokeObjectURL(url); }
        }, { input, options, source: fs.readFileSync(worker, "utf8") });
        return { engine: "Chromium", version: browser.version(), ...data };
    } finally {
        await browser.close();
    }
}

function record(file, report) {
    const hash = data => createHash("sha256").update(data).digest("hex");
    const evidence = { ...report, platform: process.platform, arch: process.arch,
        cpu: os.cpus()[0]?.model, availableParallelism: os.availableParallelism(),
        sha256: { plan: hash(read("pair.json")), planWasm: hash(read("pair.wasm")), spin: hash(spinBytes) } };
    fs.writeFileSync(path.join(out, file + ".json"), JSON.stringify(evidence, null, 2) + "\n");
    console.log(report.engine, report.version, report.rows.length, "verified cases, tmp/wasm/" + file + ".json");
    for (const row of report.rows.filter(x => x.rounds === 8000000 && x.path !== "pair"))
        console.log(row.track, row.path, row.mode, row.medianMs.toFixed(3), "ms");
}

async function main(args) {
    if (args[0] === "--one" && args.length === 3) {
        const one = { path: args[1], mode: args[2] };
        console.log(JSON.stringify(await runWasmBenchmark(input, () => new Worker(worker), { one })));
        return;
    }
    if (args.some(arg => !["--check", "--browser"].includes(arg)))
        throw new Error("Use [--check] [--browser] or --one raw|pair|request inline|worker1|workers|auto");
    const options = { checkOnly: args.includes("--check") };
    const suffix = options.checkOnly ? "-check" : "";
    record("node" + suffix, { engine: "Node", version: process.version, v8: process.versions.v8,
        ...await runWasmBenchmark(input, () => new Worker(worker), options) });
    if (args.includes("--browser")) record("chromium" + suffix, await browserRun(options));
}

main(process.argv.slice(2)).catch(error => { console.error(error); process.exitCode = 1; });
