// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Serve only the explicit static bundle in an isolated, intercepted origin.
// Optionally exercise an unmodified copy of the site's engine.ts as well.
"use strict";
const assert = require("node:assert/strict");
const {createHash} = require("node:crypto");
const {once} = require("node:events");
const {readFileSync, readdirSync} = require("node:fs");
const {createServer} = require("node:http");
const {stripTypeScriptTypes} = require("node:module");
const {dirname, join, resolve} = require("node:path");
const {chromium, webkit} = require("playwright");

const args = process.argv.slice(2);
const browserType = args[0] === "--webkit" ? webkit : chromium;
if (browserType === webkit) args.shift();
const standalone = args[0] === "--standalone";
if (standalone) args.shift();
const outcomes = args[0] === "--outcomes";
if (outcomes) args.shift();
const [directory, engine, reference] = args;
const engineFile = engine === "--cases" ? undefined : engine;
if (!directory || args.length > 3 || (engine === "--cases" && !reference))
    throw new Error("Usage: node browser-test.cjs [--webkit] [--standalone] [--outcomes] <bundle> [engine.ts [compiler check directory] | --cases <compiler check directory>]");
const base = "/preview/nested/";
const files = new Map([["index.html", "<!doctype html><meta charset=utf-8><title>Give</title>"]]);
const assets = ["backend.mjs", "backend.d.mts", "worker.mjs", "contract.mjs", "image.mjs", "bind.mjs",
    "assets.mjs", ...standalone ? ["BrowserWasm.Standalone.mjs", "give-compiler.wasm"] :
        ["compiler.mjs", "BrowserWasm.mjs", "compiler.wasm", "offset.wasm"]];
const damaged = standalone ? "give-compiler.wasm" : "offset.wasm";
assert.deepEqual(readdirSync(directory).sort(), [...assets, "LICENSE", "NOTICE", "Unicode-LICENSE.txt"].sort());
for (const name of assets) files.set("bundle/" + name, readFileSync(join(directory, name)));
if (engineFile) {
    const engine = stripTypeScriptTypes(readFileSync(engineFile, "utf8"));
    files.set("engine.mjs", engine);
    // Keep the local asset allowlist explicit for the site's diagnostic types.
    if (engine.includes("./diagnostics.ts")) {
        const diagnostics = join(dirname(engineFile), "diagnostics.ts");
        files.set("diagnostics.ts", stripTypeScriptTypes(readFileSync(diagnostics, "utf8")));
    }
}

// Use the compiler driver's checked results directly. The page receives
// source and input, never the expected result or precompiled program.
async function checkCases(run, path) {
    const read = name => JSON.parse(readFileSync(join(path, name), "utf8"));
    const cases = read("cases.json");
    const failures = ["", "Overflow", "Division by zero", "Index or shift out of range", "Contract", "InvalidValue"];
    let calls = 0, refused = 0, arities = 0;
    const faults = new Map();
    for (const {file, source, offset} of read("sources.json")) {
        if (!file) {
            const response = await run(source, "1");
            assert.equal(response.output, "");
            assert.equal(response.diagnostics.length, 1);
            assert.ok(response.diagnostics[0].includes("(UTF-16 offset " + offset + ")"), source);
            refused++;
            continue;
        }
        const rows = cases.filter(row => row.File === file);
        assert.ok(rows.length, "Missing checked cases for " + file);
        if (rows[0].Arguments.length !== 1) {
            const response = await run(source, "1");
            assert.equal(response.output, "");
            assert.equal(response.diagnostics.length, 1);
            assert.match(response.diagnostics[0], /Use int main\(int\)/);
            assert.ok(response.diagnostics[0].includes("main takes " + rows[0].Arguments.length + " inputs"), file);
            arities++;
            continue;
        }
        for (const {Arguments, Status, Expected} of rows) {
            assert.equal(Arguments.length, 1, file);
            assert.ok(Object.hasOwn(failures, Status), file);
            const actual = await run(source, String(Arguments[0]));
            assert.deepEqual(actual, {
                output: Status ? "" : String(Expected),
                diagnostics: Status ? [failures[Status]] : []
            }, file + " with input " + Arguments[0]);
            if (Status) faults.set(Status, (faults.get(Status) ?? 0) + 1);
            calls++;
        }
    }
    assert.ok(calls && refused && arities);
    if (outcomes) assert.ok(faults.has(4), "Missing checked contract faults");
    console.log("PASS checked cases", {calls, refused, arities, faults});
}

// Keep several compiled edits across source refusals. An observed error
// code is an ordinary value. Only an uncaught fault suppresses output.
async function checkOutcomes(page) {
    const main = (expression, declarations = "") =>
        "namespace Sample; " + declarations + "public int main(int n){return " + expression + ";}";
    const cases = [
        [main("Require(n,1/0)"), [[0, "Contract"], [1, "Division by zero"]]],
        [main("Attempt(Require(n,1/0)).error"), [[0, 4], [1, 2]]],
        [main("Recover(8/n,1/0)"), [[2, 4], [0, "Division by zero"]]],
        [main('Length(Optional(n>0,"ab").value)'), [[-2, 0], [0, 0], [2, 2]]],
        [main('if(Optional(n,"a").value==""){1}else{n}'), [[0, 1], [3, 3]]],
        [main("Length(Get(n).value)", 'TextOption Get(int n){return Optional(n,"🎸");} '), [[0, 0], [1, 2]]],
        [main("Recover(R(1/n,1),R(8,3)).y", "record R{int x;int y;} "), [[0, 3], [2, 1]]],
        [main('Attempt((int)"🎸"[n]).error'), [[0, 0], [1, 3]]]
    ];
    const prefix = "// 🎸\r\n\t";
    const edits = [
        [prefix + main("Attempt(1/n).missing"), "missing"],
        [prefix + main("Optional(n>0,n).error"), "error"]
    ];
    const requests = cases.map(([source, rows]) => [source, rows.map(([n]) => n)]);
    const {points, results} = await page.evaluate(async ([requests, edits]) => {
        const retained = [], points = [], results = [];
        for (const [source] of requests) retained.push(await backend.compile(program(source)));
        for (const source of edits) {
            try {
                await backend.compile(program(source));
                throw new Error("Expected the compiler to reject this field.");
            } catch (error) {
                if (!(error instanceof SyntaxError) || !error.matches(source)) throw error;
                points.push(error.locationFor(source));
            }
        }
        for (const [i, execute] of retained.entries())
            results.push(await Promise.all(requests[i][1].map(n => execute(BigInt(n)))));
        return {points, results};
    }, [requests, edits.map(([source]) => source)]);
    for (const [i, [source, word]] of edits.entries()) {
        const offset = source.indexOf(word);
        assert.deepEqual(points[i], {offset, line: 2, column: offset - source.indexOf("\n")}, source);
    }
    for (const [i, [source, rows]] of cases.entries())
        assert.deepEqual(results[i], rows.map(([, expected]) => typeof expected === "number" ?
            {output: String(expected), diagnostics: []} : {output: "", diagnostics: [expected]}), source);
    console.log("PASS retained outcomes, lazy recovery, absent text, fault codes and rejected fields");
}

// Talk to the real worker without the page-side guards. A malformed
// request must not start a download or prevent the next valid invocation.
async function checkWorkerPort(page, image) {
    const replies = await page.evaluate(async ([raw, ...invalid]) => {
        const worker = new Worker(new URL("./bundle/worker.mjs", location.href), {type: "module"});
        const exchange = message => new Promise((resolve, reject) => {
            const timer = setTimeout(() => reject(new Error("No worker response")), 20000);
            worker.onmessage = ({data}) => { clearTimeout(timer); resolve(data); };
            worker.onerror = event => { clearTimeout(timer); reject(new Error(event.message)); };
            worker.postMessage(message);
        });
        const bytes = Uint8Array.from(raw);
        const partial = new Uint8Array(bytes.length + 1).subarray(1);
        // WebKit can expose shared Wasm memory without the global constructor.
        const SharedBuffer = globalThis.SharedArrayBuffer ??
            new WebAssembly.Memory({initial: 1, maximum: 1, shared: true}).buffer.constructor;
        const shared = new Uint8Array(new SharedBuffer(bytes.length));
        const movable = new Uint8Array(new ArrayBuffer(bytes.length, {maxByteLength: bytes.length + 8}));
        for (const view of [partial, shared, movable]) view.set(bytes);
        const messages = [
            {id: 0, kind: "compile", source: "bad"},
            {id: 1, kind: "compile", source: "bad", url: "/never.wasm"},
            {id: 2, kind: "compile", source: "\udc00"},
            {id: 3, kind: "compile", source: " ".repeat((1 << 20) + 1) + "\ud800"},
            {id: 4, kind: "execute"},
            {id: 5, kind: "run", input: 0n},
            {id: 6, kind: "run", input: 0, bytes},
            {id: 7, kind: "run", input: 0n, bytes: partial},
            {id: 8, kind: "run", input: 0n, bytes: shared},
            {id: 9, kind: "run", input: 0n, bytes: movable},
            ...invalid.map((code, i) => ({id: 10 + i, kind: "run", input: 0n, bytes: Uint8Array.from(code)})),
            {id: 10 + invalid.length, kind: "run", input: 0n, bytes}
        ];
        const answers = [];
        try {
            for (const message of messages) answers.push(await exchange(message));
            return answers;
        } finally { worker.terminate(); }
    }, [{}, {status: 6, value: 0}, {status: 3}, {trap: true}, {wrongIndex: true}, {arity: 2}]
        .map(options => Array.from(image(options))));
    const errors = [/positive/, /only Give source/, /Unpaired surrogate/, /Unpaired surrogate/, /Unknown/,
        /program bytes/, /signed 32-bit/, /private fixed/, /private fixed/, /private fixed/,
        /unknown Give status 6/, /zero payload/, /trapped/, /Invalid Wasm entries/, /main takes 2 inputs/];
    for (const [i, pattern] of errors.entries()) {
        assert.equal(replies[i].id, i);
        assert.match(replies[i].error, pattern);
        assert.deepEqual(Object.keys(replies[i]).sort(), ["error", "id", "kind"]);
    }
    assert.deepEqual(replies.at(-1), {id: errors.length, kind: "run", value: [0, 42]});
    console.log("PASS malformed worker requests, private transfers and recovery");
}

// Dispose inside the same task as a genuine compiler reply. The canceled
// result must not be published or cached, even if it passed all ABI checks.
async function checkDelivery(page, source) {
    const result = await page.evaluate(async source => {
        let starts = 0;
        const test = new BrowserCompiler({start() {
            const worker = new Worker(new URL("./bundle/worker.mjs", location.href), {type: "module"});
            const first = ++starts === 1;
            const port = {
                postMessage: worker.postMessage.bind(worker),
                terminate: () => worker.terminate()
            };
            worker.onerror = event => port.onerror(event);
            worker.onmessageerror = event => port.onmessageerror(event);
            worker.onmessage = event => {
                port.onmessage(event);
                if (first) test.dispose();
                else if (event.data.kind === "compile") event.data.value.fill(0);
            };
            return port;
        }});
        try {
            const cancelled = await test.compile(program(source)).then(() => "unexpected success", error => error.message);
            const execute = await test.compile(program(source));
            return {cancelled, starts, results: await Promise.all([execute(5n), execute(9n)])};
        } finally { test.dispose(); }
    }, source);
    assert.match(result.cancelled, /closed/);
    assert.equal(result.starts, 2);
    assert.deepEqual(result.results, [{output: "5", diagnostics: []}, {output: "9", diagnostics: []}]);
    console.log("PASS disposal at delivery, fresh compilation and retained concurrent calls");
}

// Use a valid package manifest even when the compiler itself fails.
// A compiler failure must discard its state without losing old programs
// or turning the failure into a source location.
async function checkCompilerRecovery(page, fixtures, selectFault, wasms) {
    const {image, standaloneImage} = fixtures;
    const source = "/*🎸*/ int main(int n){return n + 1;}";
    const malformed = JSON.stringify(Array.from(image({wrongIndex: true})));
    const replacements = [
        [standalone ? {module: standaloneImage({trap: true})} :
            {adapter: 'throw new WebAssembly.RuntimeError("unreachable");'}, /compiler trapped/],
        [standalone ? {module: standaloneImage({offset: 3})} :
            {adapter: "return {bytes: new Uint8Array(), offset: 3};"}, /invalid UTF-16/],
        [{adapter: "return {bytes: Uint8Array.from(" + malformed + "), offset: -1};"}, /Invalid Wasm entries/]
    ];
    await page.evaluate(async () => {
        window.keep = await backend.compile(program("int main(int n){return n * 2;}"));
        backend.dispose();
    });
    for (const [fault, expected] of replacements) {
        const before = wasms();
        selectFault(fault);
        const failure = await page.evaluate(async source => {
            try { await backend.compile(program(source)); }
            catch (error) {
                return {message: error.message, sourceError: error instanceof SyntaxError || "locationFor" in error};
            }
        }, source);
        assert.equal(failure?.sourceError, false);
        assert.match(failure.message, expected);
        assert.equal(wasms() - before, standalone ? 1 : 2, "Unexpected retry after compiler failure");
        selectFault(undefined);
        assert.deepEqual(await page.evaluate(() => keep(7n)), {output: "14", diagnostics: []});
        assert.equal(wasms() - before, standalone ? 1 : 2, "Retained execution reloaded the compiler");
        const retry = await page.evaluate(async source => {
            const execute = await backend.compile(program(source));
            const result = await execute(7n);
            backend.dispose();
            return result;
        }, source);
        assert.deepEqual(retry, {output: "8", diagnostics: []});
        assert.equal(wasms() - before, standalone ? 2 : 4);
    }
    console.log("PASS compiler traps, invalid offsets, malformed exports and retained programs after restart");
}

async function check(browser, root) {
    const context = await browser.newContext({serviceWorkers: "block"});
    const unexpected = [], requests = [];
    let fault;
    await context.routeWebSocket("**/*", socket => {
        unexpected.push("Unexpected WebSocket");
        return socket.close();
    });
    await context.route("**/*", async route => {
        const request = route.request(), url = request.url();
        const name = url.startsWith(root) ? url.slice(root.length) : "";
        if (request.method() !== "GET" || !files.has(name)) {
            unexpected.push(request.method() + " " + url);
            return route.abort();
        }
        requests.push(name);
        let body = files.get(name), status = 200;
        if (name === "bundle/assets.mjs") {
            const script = body.toString("utf8");
            if (fault?.module) {
                const length = fault.module.length;
                const sha256 = createHash("sha256").update(fault.module).digest("hex");
                const assets = JSON.stringify({[damaged]: {length, sha256}});
                body = script.replace(/export const assets = [^;]+;/, "export const assets = " + assets + ";");
            }
            if (fault === "manifest") status = 404;
            if (fault === "profile") body = script.replace(/profile = "[^"]+"/, 'profile = "unknown"');
            if (fault === "list") body = script.replace(damaged, "other.wasm");
            if (fault === "adapter") body = script.replace(/export \{(\w+)\}/, "export {$1 as missing}");
            if (fault === "metadata") body = script.replaceAll(/"length": \d+/g, '"length": 0');
        }
        if (fault?.adapter && name === "bundle/" + (standalone ? "BrowserWasm.Standalone.mjs" : "compiler.mjs")) {
            const factory = standalone ? "createStandaloneCompiler" : "createWasmCompiler";
            body = "export function " + factory + "() { return () => { " + fault.adapter + " }; }";
        }
        if (name === "bundle/" + damaged) {
            if (fault?.module) body = Buffer.from(fault.module);
            if (fault === "redirect") return route.continue();
            if (fault === "missing") status = 404;
            if (fault === "offline") return route.abort("connectionreset");
            if (fault === "partial") status = 206;
            if (fault === "range") return route.fulfill({
                status, body, contentType: "application/wasm",
                headers: {"Content-Range": "bytes 0-" + (body.length - 1) + "/" + body.length}
            });
            if (fault === "html") return route.fulfill({
                status, contentType: "text/html; charset=utf-8", body: files.get("index.html")
            });
            if (fault === "short") body = body.subarray(0, -1);
            if (fault === "long") body = Buffer.concat([body, Buffer.of(0)]);
            if (fault === "digest") {
                body = Buffer.from(body);
                body[body.length - 1] ^= 1;
            }
        }
        const contentType = name.endsWith(".wasm") ? "application/wasm" :
            name.endsWith(".mjs") || name === "diagnostics.ts" ? "text/javascript" : "text/html";
        await route.fulfill({status, contentType, body, headers: {
            "Cross-Origin-Opener-Policy": "same-origin", "Cross-Origin-Embedder-Policy": "require-corp"
        }});
    });
    const page = await context.newPage();
    page.on("pageerror", error => unexpected.push(error.message));
    await page.goto(root + "index.html");
    await page.evaluate(async supplied => {
        const {default: backend, BrowserCompiler} = await import("./bundle/backend.mjs");
        window.backend = backend;
        window.BrowserCompiler = BrowserCompiler;
        window.program = source => ({url: "/must-never-be-requested.wasm", source});
        if (supplied) {
            const {PlaygroundEngine} = await import("./engine.mjs");
            window.engine = new PlaygroundEngine(backend);
        }
    }, !!engineFile);

    const identity = "int main(int n) { return n; }";
    const edit = "int main(int n) { return n * 3 + 7; }";
    const success = output => ({output: String(output), diagnostics: []});
    const failure = message => ({output: "", diagnostics: [message]});
    const run = (source, raw) => page.evaluate(async ([source, raw]) => {
        if (window.engine) return engine.run(program(source), raw);
        try { return await (await backend.compile(program(source)))(BigInt(raw)); }
        catch (error) { return {output: "", diagnostics: [error.message]}; }
    }, [source, raw]);

    assert.equal(await page.evaluate(() => backend.mode), "self-hosted-compiler-wasm");
    if (engineFile) {
        const before = requests.length;
        for (const raw of ["", "0x10", "1.0", "1e3", "2147483648", "-2147483649"]) {
            const invalid = await run(identity, raw);
            assert.equal(invalid.output, "");
            assert.match(invalid.diagnostics[0], /whole number/);
        }
        assert.equal(requests.length, before, "Invalid input initialized the compiler");
    }

    const wasms = () => requests.filter(name => name.endsWith(".wasm")).length;
    const fixtures = await import("./fixtures.mjs");
    const {paddedSource, image, locations} = fixtures;
    await checkWorkerPort(page, image);
    assert.equal(wasms(), 0, "Malformed worker messages fetched compiler assets");
    const before = requests.length;
    for (const [source, message] of [["x".repeat((1 << 20) + 1) + "\udc00", /Unpaired surrogate/], ["x\ud800", /Unpaired surrogate/]]) {
        const answer = await run(source, "1");
        assert.equal(answer.output, "");
        assert.match(answer.diagnostics[0], message);
    }
    assert.equal(requests.length, before, "Invalid source initialized the compiler");
    for (const [name, reason] of [["manifest", /Cannot load assets.mjs/], ["profile", /Unknown Give compiler profile/],
        ["list", /file list/], ["adapter", /Missing compiler adapter/], ["metadata", /Invalid compiler package metadata/]]) {
        fault = name;
        const answer = await run(identity, "7");
        assert.equal(answer.output, "");
        assert.match(answer.diagnostics[0], reason);
        assert.equal(wasms(), 0, "Invalid package metadata started a Wasm download");
    }
    console.log("PASS invalid source, missing adapters and broken manifests before Wasm downloads");
    for (const [name, reason] of [["redirect", /local compiler directory/],
        ["offline", /local compiler directory/], ["partial", /Partial response.*206/],
        ["range", /Partial response/], ["html", /HTML.*static compiler path/],
        ["missing", /HTTP 404/], ["short", /Incomplete/],
        ["long", /exceeds its packaged length/], ["digest", /digest mismatch/]]) {
        fault = name;
        const answer = await run(identity, "7");
        assert.equal(answer.output, "");
        assert.ok(answer.diagnostics[0].includes(damaged), answer.diagnostics[0]);
        assert.match(answer.diagnostics[0], reason);
    }
    fault = undefined;
    assert.deepEqual(await run(identity, " +7 "), success(7));
    console.log("PASS damaged compiler assets, rejected downloads and recovery");

    const loaded = wasms();
    if (standalone) {
        const large = "/*" + "字".repeat((1 << 20) + 1) + "*/" + identity;
        assert.deepEqual(await run(large, "7"), success(7));
    }
    for (const n of [-2147483648, 0, 2147483647]) assert.deepEqual(await run(identity, String(n)), success(n));
    assert.deepEqual(await run(edit, "14"), success(49));
    assert.deepEqual(await run(edit, "2147483647"), failure("Overflow"));
    assert.deepEqual(await run("int main(int n){return 12/n;}", "0"), failure("Division by zero"));
    assert.deepEqual(await run("int main(int n){return 1<<n;}", "32"), failure("Index or shift out of range"));
    const cast = "int main(int n){return (int)(char)n;}";
    for (const invalid of ["-1", "55296", "1114112"])
        assert.deepEqual(await run(cast, invalid), failure("InvalidValue"));
    assert.deepEqual(await run(cast, "128690"), success(128690));
    // Force a long chain of delayed lexer fields on the worker stack.
    // A later bad name must still give a source refusal, never a host error.
    const many = "namespace Work.Items; public int main(int n){var a=n;" +
        "a=a+1;\r\n".repeat(128) + "return a;}";
    assert.deepEqual(await run(many, "-1"), success(127));
    const typo = many.replace("return a;", "return missing;");
    const refused = await run(typo, "0");
    assert.equal(refused.output, "");
    assert.ok(refused.diagnostics[0].includes("(UTF-16 offset " + typo.indexOf("missing") + ")"),
        refused.diagnostics[0]);
    assert.deepEqual(await run(many, "2"), success(130));
    const broken = "// 💡\r\nint main(int n) { return missing; }";
    const diagnostic = await run(broken, "1");
    assert.equal(diagnostic.output, "");
    assert.ok(diagnostic.diagnostics[0].includes("line 2, column 26 (UTF-16 offset " + broken.indexOf("missing") + ")"));
    if (standalone && WebAssembly.Module.exports(new WebAssembly.Module(files.get("bundle/give-compiler.wasm")))
        .some(entry => entry.name === "diagnostic")) {
        const detail = await page.evaluate(async source => {
            try { await backend.compile(program(source)); }
            catch (error) {
                const issue = error.diagnosticFor(source);
                if (!Object.isFrozen(issue) || error.diagnosticFor(source + " ") !== null)
                    throw new Error("Diagnostic belongs to a different edit");
                return issue;
            }
        }, broken);
        assert.equal(detail.code, "GB201");
        assert.equal(detail.end, broken.indexOf("missing") + "missing".length);
        assert.match(detail.message, /not defined/);
        assert.ok(diagnostic.diagnostics[0].includes(detail.message));
    }
    for (const [source, arity] of [["int main(){return 1;}", 0], ["int main(int n, int m){return n + m;}", 2]]) {
        const unsupported = await run(source, "7");
        assert.equal(unsupported.output, "");
        assert.match(unsupported.diagnostics[0], /int main\(int\)/);
        assert.ok(unsupported.diagnostics[0].includes("main takes " + arity + " inputs"));
    }
    assert.deepEqual([...new Set(requests.filter(n => n.endsWith(".wasm")))].sort(),
        standalone ? ["bundle/give-compiler.wasm"] : ["bundle/compiler.wasm", "bundle/offset.wasm"]);
    assert.equal(wasms(), loaded, "An edit loaded prebuilt code or reloaded the compiler");
    console.log("PASS edited source, checked faults, diagnostic locations and unsupported arity");

    const points = await page.evaluate(async sources => {
        const textarea = document.createElement("textarea");
        const observations = [];
        for (const source of sources) {
            textarea.value = source;
            try {
                await backend.compile(program(source));
                throw new Error("Expected an explicit source refusal.");
            } catch (error) {
                if (!(error instanceof SyntaxError) || !error.matches(source)) throw error;
                const point = error.locationFor(source);
                if (!Object.isFrozen(point) || error.locationFor(source + " ") !== null)
                    throw new Error("A worker position escaped its original edit.");
                const caret = source.slice(0, point.offset).replace(/\r\n/g, "\n").length;
                textarea.setSelectionRange(caret, caret);
                observations.push([point.offset, point.line, point.column, textarea.selectionStart,
                    textarea.selectionEnd, error.matches(textarea.value)]);
            }
        }
        return observations;
    }, locations.map(([source]) => source));
    assert.deepEqual(points, locations.map(([source, offset, line, column, caret]) =>
        [offset, line, column, caret, caret, !source.includes("\r")]));
    const full = paddedSource(identity);
    assert.equal(full.length, 16384);
    assert.deepEqual(await run(full + " ", "4"), success(4));
    assert.deepEqual(await run(full, "4"), success(4));
    assert.equal(wasms(), loaded, "A source boundary check reloaded the compiler");
    console.log("PASS original UTF-16 positions, normalized textarea carets and large source recovery", points.length);

    const examples = resolve(__dirname, "../../examples");
    const read = name => readFileSync(join(examples, name), "utf8").replaceAll("\r\n", "\n");
    for (const row of JSON.parse(read("learn/First.gv.tests.json")).cases) {
        const response = await run(read("learn/First.gv"), row.input);
        assert.deepEqual(response, row.failure ? failure(row.failure) : success(row.value));
    }
    assert.deepEqual(await run(read("learn/Fares.gv"), "7"), success(3150));
    assert.deepEqual(await run(read("print/Booklet.gv"), "7"), success(24));

    if (reference) {
        await checkCases(run, reference);
        assert.equal(wasms(), loaded, "A reference case fetched additional Wasm");
    }

    if (outcomes) {
        await checkOutcomes(page);
        assert.equal(wasms(), loaded, "An outcome edit reloaded the compiler");
    }

    const edits = await page.evaluate(async ([identity, edit]) => {
        const keep = await backend.compile(program(identity));
        const previous = backend.compile(program(edit)).then(() => "unexpected success", error => error.message);
        const repair = await backend.compile(program(identity));
        return [await previous, await keep(-1n), await repair(2n)];
    }, [identity, edit]);
    assert.match(edits[0], /superseded/);
    assert.deepEqual(edits.slice(1), [success(-1), success(2)]);
    console.log("PASS First, explicit constraint refusals, supersession and retained executables");

    await checkDelivery(page, identity);
    await checkCompilerRecovery(page, fixtures, selected => { fault = selected; }, wasms);

    // Replace the worker input for one invocation only. A real Wasm loop
    // must time out off the UI thread. The retained program must still run.
    const recovery = await page.evaluate(async ([source, loop]) => {
        let starts = 0;
        const test = new BrowserCompiler({timeoutMs: 20000, start() {
            const worker = new Worker(new URL("./bundle/worker.mjs", location.href), {type: "module"});
            if (++starts === 1) {
                const post = worker.postMessage.bind(worker);
                worker.postMessage = data => post(data.kind === "run" ? {...data, bytes: new Uint8Array(loop)} : data);
            }
            return worker;
        }});
        const execute = await test.compile(program(source));
        const issue = await execute(6n).then(() => "unexpected success", error => error.message);
        const answer = await execute(6n);
        test.dispose();
        backend.dispose();
        return {issue, starts, answer};
    }, [edit, Array.from(image({loop: true}))]);
    assert.match(recovery.issue, /run exceeded/);
    assert.equal(recovery.starts, 2);
    assert.deepEqual(recovery.answer, success(25));
    assert.deepEqual(unexpected, []);
    console.log("PASS Wasm loop timeout and restart in", browserType.name(), browser.version(),
        engineFile ? "with the supplied PlaygroundEngine" : "with direct backend calls");
}

(async () => {
    // WebKit cannot synthesize a 302 with route.fulfill. Allow only the
    // redirect probe through to loopback. No files are served by this socket.
    const reached = [];
    const redirect = createServer((request, response) => {
        reached.push(request.url);
        response.writeHead(302, {location: base + "unexpected.wasm"}).end();
    });
    redirect.listen(0, "127.0.0.1");
    await once(redirect, "listening");
    try {
        const browser = await browserType.launch(browserType === chromium ? {executablePath: process.env.CHROMIUM} : {});
        try { await check(browser, "http://127.0.0.1:" + redirect.address().port + base); }
        finally { await browser.close(); }
        assert.deepEqual(reached, [base + "bundle/" + damaged]);
    } finally { redirect.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
