// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import assert from "node:assert/strict";
import {once} from "node:events";
import {readFileSync} from "node:fs";
import {createServer, request} from "node:http";
import {text} from "node:stream/consumers";
import {host} from "./runtime.mjs";

// Hold A's body at the client until B has returned a complete response.
// Each invocation gets its own input cursor and output sink.
Object.defineProperties(WebAssembly, {Suspending: {value: undefined}, promising: {value: undefined}});
const {get, load} = await import(host);
if (!process.argv[2]) throw Error("Expected Calculator.wasm");
const program = load(readFileSync(process.argv[2]));
const printed = Promise.withResolvers();
const failed = Promise.withResolvers();
const trace = [];
let gets = 0;
const server = createServer((req, res) => {
    if (req.headers.host !== server.address().address + ":" + server.address().port)
        return res.writeHead(404).end();
    if (req.method === "GET" && req.url === "/price") {
        gets++;
        return res.end("325");
    }
    if (req.method !== "POST" || !["/A", "/B"].includes(req.url) || req.headers["content-length"] !== "1")
        return res.writeHead(400).end();
    const id = req.url.slice(1);
    trace.push(id + " admitted");
    program.run({
        readLine: () => {
            trace.push(id + " started read");
            return text(req);
        },
        http: new Map([["price", get(origin + "/price")]]),
        writeLine: line => trace.push(id + " printed " + line.trim()),
        log(event) {
            if (event === "finish Console.ReadLine") trace.push(id + " read");
            if (id === "A" && event === "finish Console.WriteLine" && trace.includes("A printed 300"))
                printed.resolve();
        }
    }).then(total => res.end(String(total)), failed.reject);
});
server.listen(0, "127.0.0.1");
await once(server, "listening");
const origin = "http://127.0.0.1:" + server.address().port;
const timer = setTimeout(() => failed.reject(Error("Stalled request")), 10000);
const a = request(origin + "/A", {method: "POST", headers: {"Content-Length": 1}});
a.on("error", failed.reject);

async function check() {
    const response = new Promise(resolve => a.once("response", resolve));
    a.flushHeaders();
    await printed.promise;
    const prompt = trace.includes("A printed Quantity?");
    assert.deepEqual(trace, ["A admitted", ...(prompt ? ["A printed Quantity?"] : []),
        "A started read", "A printed 300"]);
    const b = await fetch(origin + "/B", {method: "POST", body: "4"});
    assert.equal(b.status, 200);
    assert.equal(await b.text(), "1200");
    trace.push("B returned 1200");
    assert(!trace.includes("A read"));
    assert(trace.includes("B printed 300") && trace.includes("B read"));
    a.end("2");
    const reply = await response;
    assert.equal(reply.statusCode, 200);
    assert.equal(await text(reply), "600");
    assert.deepEqual(trace.slice(trace.indexOf("B returned 1200") + 1),
        prompt ? ["A read", "A printed 600"] : ["A read"]);
    if (prompt) assert(trace.includes("B printed 1200"));
    assert.equal(gets, 2);
    console.log("PASS", trace.join(" -> "), "-> A returned 600");
}

try {
    await Promise.race([check(), failed.promise]);
} finally {
    clearTimeout(timer);
    a.destroy();
    server.close();
    server.closeAllConnections();
}
