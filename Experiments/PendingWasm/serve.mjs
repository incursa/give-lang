// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import {createServer} from "node:http";
import {readFileSync} from "node:fs";
import {pathToFileURL} from "node:url";
import {host} from "./runtime.mjs";

export async function serve(image, cents = 325) {
    const files = new Map([
        ["/", ["text/html; charset=utf-8", readFileSync(new URL("index.html", import.meta.url))]],
        ["/host.mjs", ["text/javascript", readFileSync(host)]],
        ["/session.mjs", ["text/javascript", readFileSync(new URL("session.mjs", host))]],
        ["/Calculator.wasm", ["application/wasm", readFileSync(image)]],
        ["/price", ["text/plain; charset=utf-8", String(cents)]]
    ]);
    let requests = 0;
    // Chromium dumps the page at load. Hold a test-only subresource until
    // the application reports settlement, independent of network latency.
    const settled = Promise.withResolvers();
    const server = createServer((req, res) => {
        const path = req.url.split("?")[0];
        if (req.method !== "GET" || req.headers.host !== "127.0.0.1:" + server.address().port) {
            res.writeHead(404).end();
            return;
        }
        if (path === "/test-wait") {
            settled.promise.then(() => res.writeHead(204).end());
            return;
        }
        if (path === "/test-done") {
            settled.resolve();
            res.writeHead(204).end();
            return;
        }
        const file = files.get(path);
        if (!file) return res.writeHead(404).end();
        if (path === "/price") requests++;
        res.writeHead(200, {"Content-Type": file[0], "Cache-Control": "no-store"});
        res.end(file[1]);
    });
    await new Promise((resolve, reject) => server.once("error", reject).listen(0, "127.0.0.1", resolve));
    return {server, origin: "http://127.0.0.1:" + server.address().port, requests: () => requests};
}

if (pathToFileURL(process.argv[1]).href === import.meta.url) {
    const {origin} = await serve(process.argv[2]);
    console.log("Open " + origin + " in a browser. Leave this process running for the desktop test.");
}
