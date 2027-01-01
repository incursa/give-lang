// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Run after Release builds of Library and RecordRunner. Every target reopens
// the same entry package. No source or checked runner ships in the Wasm folder.
import assert from "node:assert/strict";
import {spawnSync} from "node:child_process";
import {createHash} from "node:crypto";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import {fileURLToPath, pathToFileURL} from "node:url";

const experiments = fileURLToPath(new URL("../", import.meta.url));
const compiler = path.join(experiments, "Library/bin/Release/net10.0/Monad.Library.dll");
const checked = path.join(experiments, "RecordRunner/bin/Release/net10.0/RecordRunner.dll");
const scratch = fs.mkdtempSync(path.join(os.tmpdir(), "give-console-"));
const model = path.join(scratch, "model.json");
const hash = bytes => createHash("sha256").update(bytes).digest("hex");

function processResult(command, args, input, status = 0) {
    const p = spawnSync(command, args, {input, cwd: scratch, timeout: 60000, maxBuffer: 4 << 20});
    if (p.error) throw p.error;
    assert.equal(p.status, status, [command, ...args].join(" ") + "\n" + p.stderr + String(p.stdout).slice(0, 200));
    return p;
}

function plan(...args) {
    const p = processResult("dotnet", [compiler, ...args]);
    assert.equal(String(p.stderr), "");
    fs.writeFileSync(model, p.stdout);
}

function source(body, parameter = "") {
    fs.writeFileSync(path.join(scratch, "Test.gv"), "namespace Test;\nimport Give.Console;\n" +
        "public serial int main(" + parameter + ") {\n" + body + "\n}");
    fs.writeFileSync(path.join(scratch, "Test.gv.json"), JSON.stringify({schema: "give.project.v3", source: "Test.gv"}));
    plan("project-plan", "Test.gv.json");
}

function build(name, target = "wasm", refusal) {
    const dir = path.join(scratch, name + "-" + target);
    const p = processResult("dotnet", [compiler, "compile-plan", "--target", target, model, dir], null, refusal ? 1 : 0);
    if (refusal) {
        assert.match(String(p.stderr), refusal);
        assert.equal(fs.existsSync(dir), false);
        assert.ok(!fs.readdirSync(scratch).some(f => f.startsWith(".give-compile-")));
        return;
    }
    assert.equal(String(p.stderr), "");
    const api = JSON.parse(fs.readFileSync(path.join(dir, "api.json")));
    assert.equal(api.target, target);
    assert.equal(api.program, "console");
    assert.equal(api.planSha256, hash(fs.readFileSync(model)));
    assert.equal(api.imageSha256, hash(fs.readFileSync(path.join(dir, api.file))));
    if (target === "wasm") {
        assert.deepEqual(fs.readdirSync(dir).sort(), ["GiveConsole.mjs", "GiveConsole.wasm", "api.json"]);
        assert.equal(api.cilSha256, null);
        assert.equal(api.file, "GiveConsole.wasm");
        assert.deepEqual(fs.readFileSync(path.join(dir, "GiveConsole.mjs")), fs.readFileSync(new URL("GiveConsole.mjs", import.meta.url)));
    }
    return dir;
}

function compare(name, cases, includeCil = true) {
    const dir = build(name);
    const cil = includeCil && build(name, "cil");
    const wasi = process.argv.includes("--wasi");
    const folder = path.join(scratch, name + "-wasi");
    const image = path.join(folder, "GiveConsole.wasm");
    if (wasi) {
        const tool = path.join(experiments, "OfflineKit/Tool/bin/Release/net10.0/give.dll");
        processResult("dotnet", [tool, "compile-plan", "--target", "wasm", "--wasi", model, folder]);
        assert.deepEqual(fs.readdirSync(folder), ["GiveConsole.wasm"]);
        const module = new WebAssembly.Module(fs.readFileSync(image));
        assert.ok(WebAssembly.Module.imports(module).every(i => i.module === "wasi_snapshot_preview1" &&
            ["fd_read", "fd_write", "args_sizes_get", "args_get", "proc_exit"].includes(i.name)));
        assert.deepEqual(WebAssembly.Module.exports(module).map(e => e.name).sort(), ["_start", "memory"]);
    }
    for (const {input, stdout, exit, failure, args = []} of cases) {
        const expected = failure ? 1 : exit;
        const checkArgs = failure ? ["--expect-console-failure", failure] : [];
        const reference = processResult("dotnet", [checked, ...checkArgs, model, "-"], input, failure ? 0 : exit);
        assert.equal(String(reference.stderr), "");
        assert.equal(String(reference.stdout), stdout);
        if (wasi) {
            const runner = path.join(experiments, "ConsolePortable/run-wasi.mjs");
            const p = processResult(process.execPath, ["--no-warnings", runner, image, ...args], input, expected);
            assert.deepEqual(p.stdout, reference.stdout);
            assert.equal(String(p.stderr), failure ? failure + "\n" : "");
        }
        for (const [command, file] of [[process.execPath, path.join(dir, "GiveConsole.mjs")],
            ...(cil ? [["dotnet", path.join(cil, "GiveConsole.dll")]] : [])]) {
            const p = processResult(command, [file, ...args], input, expected);
            assert.deepEqual(p.stdout, reference.stdout);
            assert.equal(String(p.stderr), failure ? failure + "\n" : "");
        }
    }
    return dir;
}

function portableCases(bind) {
    // Check styled output on all three paths.
    source([
        "Console.WriteLine(Console.SupportsStyle());", "Console.WriteLine(Console.SupportsColor());",
        "Console.WriteLine(Console.IsInteractive());", 'Console.WriteStyled("Ready ", "bold underline red on-white");',
        "Console.WriteLineStyled(Console.ReadLine(), Console.ReadLine());", "return 0;"
    ].join("\n"));
    const prompt = "false\nfalse\nfalse\nReady ";
    const invalidStyles = ["red blue", "bold bold", "bold  red", "on-blue on-red", "plain bold", "RED", "", "a".repeat(65)];
    const styled = compare("Styled", [
        {input: "✓\r\nplain\n", stdout: prompt + "✓\n", exit: 0},
        {input: "ok\ncyan on-yellow bold\n", stdout: prompt + "ok\n", exit: 0},
        {input: "\x1b[2J\nplain\n", stdout: prompt, failure: "InvalidValue"},
        {input: "a\u0085b\nbold\n", stdout: prompt, failure: "InvalidValue"},
        ...invalidStyles.map(style => ({input: "ok\n" + style + "\n", stdout: prompt, failure: "InvalidValue"}))
    ], true);
    const bytes = fs.readFileSync(path.join(styled, "GiveConsole.wasm"));
    assert.throws(() => bind(bytes, () => -1, null), /write/i);
    assert.deepEqual(bind(bytes, () => -1, async () => {})(), [7, 0]);

    source("var line = Trim(Console.ReadLine());\n" +
        "Console.WriteLine(CodePointCount(line)); Console.WriteLine(Length(line));\n" +
        "Console.WriteLine(line[1..^1]); Console.WriteLine(CodePoint(CodePointAt(line, 1))); return 0;");
    compare("Scalars", [
        {input: "\ufeff A🙂B \t\n", stdout: "3\n4\n🙂\n🙂\n", exit: 0},
        {input: "Ae\u0301B\n", stdout: "4\n4\ne\u0301\ne\n", exit: 0},
        {input: "A🙂\n", stdout: "2\n3\n\n🙂\n", exit: 0},
        {input: "🙂\n", stdout: "1\n2\n", failure: "Bounds"},
        {input: "\n", stdout: "0\n0\n", failure: "Bounds"}
    ], false);
    source("Console.WriteLine(CodePoint(n)); return 0;", "int n");
    compare("ScalarValue", [-1, 0, 0xd800, 0x10ffff, 0x110000].map(n => ({
        input: String(n), args: [String(n)], ...(n === 0 || n === 0x10ffff
            ? {stdout: String.fromCodePoint(n) + "\n", exit: 0} : {stdout: "", failure: "Bounds"})
    })), false);

    source(["Recover(-7 << n, 17)", "Recover(-7 >> n, 18)", "Recover(-7 >>> n, 19)",
        "Recover(RotateLeft(-7, n), 20)", "RotateRight(-7, n)", "~n"]
        .map(expr => "Console.WriteLine(" + expr + ");").join("\n") + "\nreturn 0;", "int n");
    compare("Shifts", [-2147483648, -1, 0, 1, 31, 32, 2147483647].map(n => {
        const input = String(n);
        if (n < 0 || n >= 32) return {input, args: [input], stdout: "17\n18\n19\n20\n", failure: "Bounds"};
        const x = -7;
        const values = [x << n, x >> n, (x >>> n) | 0, x << n | x >>> (32 - n), x >>> n | x << (32 - n), ~n];
        return {input, args: [input], stdout: values.join("\n") + "\n", exit: 0};
    }), false);
    console.log("PASS plain styled writes, Unicode scalar ranges and checked i32 shifts against checked execution");
}

async function check() {
    const sample = path.join(experiments, "OfflineKit/Split");
    for (const file of ["Kiosk.gv", "Kiosk.gv.json.in", "Rates.gv"])
        fs.copyFileSync(path.join(sample, file), path.join(scratch, file.replace(/\.in$/, "")));
    plan("console-plan", "--source", "Rates.gv", "Kiosk.gv");
    const kiosk = compare("Kiosk", JSON.parse(fs.readFileSync(path.join(sample, "Kiosk.gv.tests.json"))).cases);
    const {bind} = await import(pathToFileURL(path.join(kiosk, "GiveConsole.mjs")));
    portableCases(bind);
    if (process.argv.includes("--wasi")) {
        source("int sum = 0; for (var i = 0; i < n; i++) { sum += i; } Console.WriteLine(sum); return 0;", "int n");
        compare("Loop", [{input: "5", args: ["5"], stdout: "10\n", exit: 0}]);
        console.log("PASS standalone WASI files, imports, stream and value comparisons");
    }
    const image = fs.readFileSync(path.join(kiosk, "GiveConsole.wasm"));
    const module = new WebAssembly.Module(image);
    assert.ok(WebAssembly.Module.imports(module).every(i => i.kind === "function" && i.module === "give"));
    assert.deepEqual(WebAssembly.Module.exports(module), [{name: "run", kind: "function"}, {name: "memory", kind: "memory"}]);
    for (const artifact of [image, module]) {
        const input = [...Buffer.from("13\r\nbad\n0\n")];
        let output = "";
        const run = bind(artifact, () => input.shift() ?? -1, s => { output += s; });
        for (const [status, line] of [[0, "Price 160 cents\n"], [5, ""], [0, "Price 0 cents\n"]]) {
            output = "";
            assert.deepEqual(run(), [status, 0]);
            assert.equal(output, "How many labels?\n" + line);
        }
        assert.deepEqual(bind(artifact, () => { throw Error("read"); }, () => {})(), [6, 0]);
        assert.deepEqual(bind(artifact, () => assert.fail("read after failed prompt"), () => { throw Error("write"); })(), [7, 0]);
    }
    source("Console.WriteLine(n + 1); return 3;", "int n");
    compare("Argument", [
        {input: "12", args: ["-"], stdout: "13\n", exit: 3},
        {input: "2147483647", args: ["2147483647"], stdout: "", failure: "Overflow"}
    ]);
    source('Console.Write("ABC"); return 0;');
    const document = JSON.parse(fs.readFileSync(model));
    const value = document.bodies[0].exports[0].plan.steps[0].activity;
    assert.equal(value.text, "ABC");
    for (const size of [0, 65535, 65536, 65537, 1 << 20]) {
        value.text = size ? "x".repeat(size - 4) + "🙂" : "";
        fs.writeFileSync(model, JSON.stringify(document));
        const dir = build("Page" + size);
        let output = "";
        const run = bind(fs.readFileSync(path.join(dir, "GiveConsole.wasm")), undefined, s => { output += s; });
        assert.deepEqual(run(), [0, 0]);
        assert.ok(output === value.text);
    }
    source('Console.WriteLine(Console.GraphemeCount("test")); return 0;');
    build("Unsupported", "wasm", /Test\.main.*Wasm.*GraphemeCount.*slot/i);
    plan("project-plan", path.join(experiments, "ConsoleChecks/Measure.gv.json"));
    build("Signature", "wasm", /Wasm.*int main\(\).*int main\(int\)/i);
    console.log("PASS checked, CIL and Wasm Console runs, repeated requests, literal pages and refused images");
}

try { await check(); }
finally { fs.rmSync(scratch, {recursive: true, force: true}); }
