// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Run the three emitted artifacts against the same loopback price service.
// The gates below use observed events. The timeout only catches a stall.
import assert from "node:assert/strict";
import {spawn, execFileSync} from "node:child_process";
import {createHash} from "node:crypto";
import {once} from "node:events";
import {existsSync, readFileSync} from "node:fs";
import {createServer} from "node:http";
import {join, resolve} from "node:path";
import {pathToFileURL} from "node:url";
import {host} from "./runtime.mjs";

const folder = resolve(process.argv[2] ?? ".");
const read = name => readFileSync(join(folder, name));
const sha = bytes => createHash("sha256").update(bytes).digest("hex");
const exe = process.platform === "win32" ? "GiveApp.exe" : "GiveApp";
const targets = {
    cil: ["dotnet", join(folder, "cil", "GiveProgram.dll")],
    aot: [join(folder, "aot", exe)]
};
// Run the host shipped by the checkout compiler when checking its output.
// The original single-image harness uses the shared runtime sources.
const published = existsSync(join(folder, "wasm"));
const {get, load} = await import(published ? pathToFileURL(join(folder, "wasm/host.mjs")) : host);
const image = read(published ? "wasm/GiveProgram.wasm" : "Calculator.wasm");
const wasm = load(image);

function verify() {
    const model = sha(read("calculator.json"));
    const il = sha(read("cil/GiveProgram.dll"));
    if (published) {
        const api = JSON.parse(read("wasm/api.json"));
        assert.equal(api.target, "wasm");
        assert.equal(api.file, "GiveProgram.wasm");
        assert.equal(api.modelSha256, model);
        assert.equal(api.imageSha256, sha(image));
        assert.equal(api.cilSha256, null);
        assert.deepEqual(api.contract, wasm.manifest);
    }
    for (const [name, [command, ...args]] of Object.entries(targets)) {
        const api = JSON.parse(read(name + "/api.json"));
        assert.equal(api.target, name);
        assert.equal(api.modelSha256, model);
        assert.equal(api.cilSha256, il);
        assert.equal(api.imageSha256, sha(read(name + "/" + (name === "cil" ? "GiveProgram.dll" : exe))));
        assert.deepEqual(api.contract, wasm.manifest);
        const identity = execFileSync(command, [...args, "--identity"], {encoding:"utf8", windowsHide:true});
        assert.equal(identity.trim(), name === "aot" ? "native" : "managed");
    }
    console.log("PASS matching model receipts, CIL hash, live managed/native runtimes and three host contracts");
}

const ask = "Quantity?\n", preview = ask + "300\n";
const cases = [
    {label:"price before input", hold:true, output:preview+"1200\n", result:1200},
    {label:"input before HTTP reply", reverse:true, body:"176", output:ask+"151\n604\n", result:604},
    {label:"zero quantity", input:"0", output:preview+"0\n", result:0},
    {label:"negative quantity", input:"-2", output:preview+"-600\n", result:-600},
    {label:"bad quantity", input:"04", output:preview, error:"Expected a signed decimal integer"},
    {label:"checked total overflow", input:"2147483647", output:preview, error:"Overflow"},
    {label:"checked discount overflow", body:"-2147483648", output:ask, error:"Overflow"},
    {label:"unsuccessful HTTP status", status:404, output:ask, error:"Invalid HTTP response"},
    {label:"refused redirect", status:302, output:ask, error:"Provider failure"},
    {label:"invalid decimal response", body:"x", output:ask, error:"Invalid HTTP response"},
    {label:"malformed UTF-8", body:Buffer.from([255]), output:ask, error:"Invalid HTTP response"},
    {label:"oversized HTTP body", body:"1".repeat(17), output:ask, error:"Provider failure"},
    {label:"failed prompt leaves input untouched", writes:0, output:"", error:"Provider failure"},
    {label:"failed price suppresses total", writes:1, output:ask, error:"Provider failure"},
    {label:"failed total withholds result", writes:2, output:preview, error:"Provider failure"},
    {label:"wrong grant before I/O", denied:true, output:"", error:"grant"}
];

async function check(target, test) {
    const received = Promise.withResolvers(), line = Promise.withResolvers();
    let gets = 0, output = "", log = "", sent = false, child;
    const server = createServer(async (req, res) => {
        gets++;
        if (req.method !== "GET" || req.url !== "/price") return res.writeHead(404).end();
        if (test.reverse) await received.promise;
        if (test.status === 302) res.setHeader("Location", "/ungranted");
        res.writeHead(test.status ?? 200).end(test.body ?? "325");
    });
    server.listen(0, "127.0.0.1");
    await once(server, "listening");
    const url = "http://127.0.0.1:" + server.address().port + "/price";
    const name = test.denied ? "other" : "price";
    const guard = Promise.withResolvers();
    const timer = setTimeout(() => guard.reject(Error("Stalled " + target + " " + test.label + " " + log)), 15000);
    function progress() {
        if (log.includes("finish Console.ReadLine\n")) received.resolve();
        if (sent || test.denied || test.writes === 0 || !log.includes("start Console.ReadLine\n")) return;
        if (test.hold && (output !== preview || log.split("finish Console.WriteLine\n").length < 3)) return;
        sent = true;
        if (child) child.stdin.end((test.input ?? "4") + "\n");
        else line.resolve(test.input ?? "4");
    }
    async function execute() {
        if (target === "wasm") {
            let writes = 0;
            try {
                const value = await wasm.run({
                    readLine: () => line.promise,
                    writeLine: text => {
                        if (writes++ === test.writes) throw Error("Write limit reached");
                        output += text;
                        progress();
                    },
                    http: new Map([[name, get(url)]]),
                    log: event => { log += event + "\n"; progress(); }
                });
                return "result " + value;
            } catch (e) { return "error " + e.message; }
        }
        const [command, ...args] = targets[target];
        args.push("--get", name, url);
        if (test.writes != null) args.push("--max-writes", String(test.writes));
        child = spawn(command, [...args, "--trace"], {windowsHide:true});
        child.stdout.setEncoding("utf8").on("data", chunk => { output += chunk; progress(); });
        child.stderr.setEncoding("utf8").on("data", chunk => { log += chunk.replaceAll("\r", ""); progress(); });
        child.stdin.on("error", guard.reject);
        const [code] = await once(child, "close");
        assert.equal(code, test.denied ? 2 : test.error ? 1 : 0, log);
        return log.trim().split("\n").at(-1);
    }
    try {
        const outcome = await Promise.race([execute(), guard.promise]);
        assert.equal(output, test.output, target + " " + test.label + "\n" + log);
        assert.equal(gets, test.denied ? 0 : 1);
        if (test.denied) assert.match(outcome, /grant/);
        else assert.equal(outcome, test.error ? "error " + test.error : "result " + test.result);
        const events = log.split("\n");
        const index = name => events.indexOf(name);
        if (test.denied || test.writes === 0) assert.equal(index("start Console.ReadLine"), -1);
        else {
            assert(sent && index("finish Console.WriteLine") >= 0);
            assert(index("finish Console.WriteLine") < index("start Console.ReadLine"));
        }
        if (test.reverse) assert(index("finish Console.ReadLine") < index("finish Give.Http.SendV3"));
        if (test.hold) assert(index("finish Give.Http.SendV3") < index("finish Console.ReadLine"));
        if (!test.error) {
            assert.equal(events.filter(x => x === "finish Console.WriteLine").length, 3);
            assert(events.lastIndexOf("finish Console.WriteLine") < index(outcome));
        }
    } finally {
        clearTimeout(timer);
        received.resolve();
        if (child && child.exitCode === null) child.kill();
        server.close();
        server.closeAllConnections();
    }
}

verify();
for (const test of cases) {
    for (const target of ["wasm", "cil", "aot"]) await check(target, test);
    console.log("PASS Wasm, CIL, Native AOT | " + test.label);
}
