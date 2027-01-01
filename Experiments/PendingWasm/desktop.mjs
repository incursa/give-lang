// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import {readFileSync} from "node:fs";
import {createInterface} from "node:readline";
import {host} from "./runtime.mjs";

if (process.argv.includes("--test")) {
    Object.defineProperties(WebAssembly, {Suspending: {value: undefined}, promising: {value: undefined}});
}
const {get, run} = await import(host);
const [image, supplied] = process.argv.slice(2);
if (!image) throw Error("Expected Calculator.wasm and an optional loopback origin");
const local = supplied ? null : await (await import("./serve.mjs")).serve(image);
const origin = supplied ?? local.origin;
if (!/^http:\/\/127\.0\.0\.1:\d+$/.test(origin)) throw Error("Expected the local example server");
if (local) console.log("Open " + origin + " while the desktop waits. Enter the desktop quantity last.");
let input, lines;
try {
    const quiet = process.argv.includes("--quiet");
    const result = await run(readFileSync(image), {
        async readLine() {
            // Even a pipe with buffered input must remain untouched if
            // an earlier required prompt fails.
            if (!input) {
                input = createInterface({input: process.stdin, terminal: false});
                lines = input[Symbol.asyncIterator]();
            }
            return (await lines.next()).value;
        },
        http: new Map([["price", get(origin + "/price")]]),
        writeLine: line => new Promise((resolve, reject) => {
            process.stdout.write(line, error => error ? reject(error) : resolve());
        }),
        log: quiet ? undefined : text => console.log(text)
    });
    if (quiet) console.error("result " + result);
} finally {
    input?.close();
    local?.server.close();
}
