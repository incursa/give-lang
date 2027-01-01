// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Run a real module worker in a local headless Chromium-family browser.
// A pending page resource keeps --dump-dom open until the worker replies.
import assert from "node:assert/strict";
import {spawn} from "node:child_process";
import {once} from "node:events";
import {mkdtempSync, readFileSync} from "node:fs";
import {createServer} from "node:http";
import {tmpdir} from "node:os";
import {join} from "node:path";

const [browser, artifact, evidence] = process.argv.slice(2);
if (!browser || !artifact)
    throw new Error("Pass a browser executable, standalone compiler image and optional differential directory");

const html = String.raw`<!doctype html><meta charset="utf-8"><title>Give compiler check</title>
<img src="/pending" alt="">
<script type="module">
const worker = new Worker("/test.mjs", {type: "module"});
function report(data) {
    worker.terminate();
    fetch("/result", {method: "POST", body: JSON.stringify(data)});
}
worker.onmessage = async ({data}) => {
    if (data.error) return report(data);
    try {
        // Exercise the page side of the worker boundary with the returned bytes.
        const {instance} = await WebAssembly.instantiate(data.program);
        report({example: instance.exports.main(3, 4), sources: data.sources, calls: data.calls, traps: data.traps});
    } catch (error) {
        report({error: String(error)});
    }
};
worker.onerror = e => report({error: e.message});
</script>`;
const worker = String.raw`
import {createStandaloneCompiler} from "/adapter.mjs";

try {
    const module = await WebAssembly.compileStreaming(fetch("/compiler.wasm"));
    const compile = createStandaloneCompiler(module);
    const example = "record Point{int x;int y;} int Squared(Point p){return p.x*p.x+p.y*p.y;}" +
        "int main(int a,int b){return Squared(Point(a,b));}";
    const {bytes} = compile(example);
    const bad = "/*\u{1f3b8}*/ int main(){return 1+;}";
    const refused = compile(bad);
    if (refused.offset !== bad.indexOf(";") || refused.bytes.length !== 0)
        throw new Error("Incorrect UTF-16 error offset");
    const program = await WebAssembly.compile(bytes);
    if (WebAssembly.Module.imports(program).length) throw new Error("Unexpected program import");
    const {run, main} = (await WebAssembly.instantiate(program)).exports;
    if (main(3, 4) !== 25 || run(50000, 0).join() !== "1,0") throw new Error("Unexpected execution result");
    const again = compile(example);
    if (bytes.length !== again.bytes.length || !bytes.every((v, i) => v === again.bytes[i]))
        throw new Error("Unstable program after a rejected edit");

    const {sources, cases} = await (await fetch("/evidence")).json();
    const seen = new Set();
    let calls = 0, traps = 0;
    for (const {source, offset, image, file} of sources) {
        const result = compile(source);
        const expected = atob(image);
        if (offset !== result.offset || expected.length !== result.bytes.length ||
            !result.bytes.every((b, i) => b === expected.charCodeAt(i)))
            throw new Error("Wrong image or offset for " + source);
        if (!file) continue;
        if (seen.has(file)) throw new Error("Duplicate program image name " + file);
        seen.add(file);
        const model = await WebAssembly.compile(result.bytes);
        if (WebAssembly.Module.imports(model).length) throw new Error("Unexpected program dependency");
        const {run, main} = (await WebAssembly.instantiate(model)).exports;
        for (const test of cases.filter(c => c.File === file)) {
            const [status, value] = run(...test.Arguments);
            if (status !== test.Status || value !== test.Expected) throw new Error("Wrong result for " + file);
            if (status === 0) {
                if (main(...test.Arguments) !== test.Expected) throw new Error("Wrong main result for " + file);
            } else {
                try {
                    main(...test.Arguments);
                    throw new Error("Expected main to trap for " + file);
                } catch (error) {
                    if (!(error instanceof WebAssembly.RuntimeError)) throw error;
                    traps++;
                }
            }
            calls++;
        }
    }
    postMessage({program: bytes, sources: sources.length, calls, traps}, [bytes.buffer]);
} catch (error) {
    postMessage({error: String(error)});
}
`;

const read = name => readFileSync(join(evidence, name));
const cases = evidence ? JSON.parse(read("cases.json")) : [];
const sources = evidence ? JSON.parse(read("sources.json")).map(item => ({
    ...item, image: item.file ? read(item.file).toString("base64") : ""
})) : [];
if (evidence) assert.ok(cases.length && sources.length);
const routes = new Map([
    ["/", ["text/html", html]],
    ["/test.mjs", ["text/javascript", worker]],
    ["/adapter.mjs", ["text/javascript", readFileSync(new URL("../Library/BrowserWasm.Standalone.mjs", import.meta.url))]],
    ["/compiler.wasm", ["application/wasm", readFileSync(artifact)]],
    ["/evidence", ["application/json", JSON.stringify({cases, sources})]]
]);
let pending, result, stage = "starting browser";
const server = createServer(async (request, response) => {
    if (request.url === "/pending" && !result) {
        pending = response;
        return;
    }
    if (request.url === "/result" && request.method === "POST") {
        let message = "";
        for await (const chunk of request) message += chunk;
        result = message;
        response.writeHead(204).end();
        pending?.writeHead(204).end();
        return;
    }
    const page = routes.get(request.url);
    if (!page) response.writeHead(404).end();
    else {
        stage = "served " + request.url;
        response.writeHead(200, {"Content-Type": page[0]}).end(page[1]);
    }
});
server.listen(0, "127.0.0.1");
await once(server, "listening");
try {
    const profile = mkdtempSync(join(tmpdir(), "give-wasm-worker-"));
    const child = spawn(browser, ["--headless=new", "--dump-dom", "--no-first-run", "--no-default-browser-check",
        "--disable-component-update", "--disable-background-networking", "--disable-sync", "--disable-gpu", "--in-process-gpu",
        "--disable-renderer-backgrounding", "--disable-background-timer-throttling",
        "--user-data-dir=" + profile, "http://127.0.0.1:" + server.address().port + "/"],
        {windowsHide: true, timeout: evidence ? 420_000 : 180_000, stdio: ["ignore", "ignore", "pipe"]});
    let errors = "";
    child.stderr.on("data", chunk => { errors = (errors + chunk).slice(-1200); });
    const [status, signal] = await once(child, "close");
    assert.equal(status, 0, (signal ?? "Browser exited") + " after " + (result || stage) + "\n" + errors);
    assert.ok(result, "No browser worker result. " + errors);
    assert.deepEqual(JSON.parse(result), {
        example: 25, sources: sources.length, calls: cases.length, traps: cases.filter(c => c.Status !== 0).length
    });
    console.log("PASS browser worker", result);
} finally {
    server.close();
    server.closeAllConnections();
}
