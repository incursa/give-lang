// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
const fs = require("node:fs");
require("./pipeline.js");

function main(args) {
    const wasm = args[0] === "--wasm";
    if (wasm) args.shift();
    if (args.length !== 2) {
        console.error("Usage: node Experiments/PipelineJS/run.cjs [--wasm] PLAN INPUT");
        return 2;
    }
    let stage = "plan";
    try {
        if (fs.statSync(args[0]).size > 3 << 20) throw new Error("Pipeline exceeds 3 MiB.");
        const run = GivePipeline.read(fs.readFileSync(args[0]), { wasm });
        stage = "input";
        const output = run(fs.readFileSync(args[1]));
        console.log(JSON.stringify(output, (_, value) => typeof value === "bigint" ? String(value) : value));
        return 0;
    } catch (error) {
        console.error(error.code ? "Cannot read " + stage + " (" + error.code + ")." : error.message);
        return 1;
    }
}
process.exitCode = main(process.argv.slice(2));
