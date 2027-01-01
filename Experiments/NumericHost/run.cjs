// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
const fs = require("node:fs");
const path = require("node:path");
const {leaves, output} = require("./api.json");
const {once} = require("node:events");
const bytes = fs.readFileSync(path.join(__dirname, "GiveNumeric.wasm"));
const {run} = new WebAssembly.Instance(new WebAssembly.Module(bytes)).exports;

function row(line, length) {
    if (length > 0 && line[length-1] === 13) length--;
    if (length > 2048) return "5,0\n";
    const columns = length ? line.toString("latin1", 0, length).split(",") : [];
    if (columns.length !== run.length) return "5,0\n";
    const values = [];
    for (const column of columns) {
        if (!/^[+-]?[0-9]+$/.test(column)) return "5,0\n";
        const n = BigInt(column);
        const unsigned = leaves[values.length] === "ulong";
        if ((unsigned ? BigInt.asUintN(64,n) : BigInt.asIntN(64,n)) !== n) return "5,0\n";
        values.push(BigInt.asIntN(64,n));
    }
    const [status, result] = run(...values);
    return status + "," + (output === "ulong" ? BigInt.asUintN(64,result) : result) + "\n";
}

async function main() {
    const line = Buffer.alloc(2049);
    let length = 0;
    for await (const chunk of process.stdin) {
        for (const b of chunk) {
            if (b === 10) {
                if (!process.stdout.write(row(line, length))) await once(process.stdout, "drain");
                length = 0;
            } else if (length < line.length) line[length++] = b;
            else length = line.length + 1;
        }
    }
    if (length) process.stdout.write(row(line, length));
}
main().catch(error => { console.error(error.message); process.exitCode = 1; });
