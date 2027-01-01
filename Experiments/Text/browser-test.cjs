// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// node Experiments/Text/browser-test.cjs [--browser]
// --browser also runs the compiled modules in offline Chromium with Playwright.
"use strict";
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const { spawnSync } = require("node:child_process");
require("./browser.js");

const root = path.resolve(__dirname, "../..");
const driver = path.join(__dirname, "bin/Release/net10.0/Monad.Text.dll");
const max = 1_048_576;
const maxLines = 65_536;

function dotnet(args, input, status = 0) {
    const result = spawnSync("dotnet", args, { cwd: root, input, maxBuffer: 4 * max, timeout: 60_000 });
    if (result.error) throw result.error;
    assert.equal(result.status, status, args.join(" ") + "\n" + result.stderr + result.stdout.slice(0, 1024));
    if (status) {
        assert.ok(result.stderr.length > 0);
        assert.equal(result.stdout.length, 0, "error produced partial output");
    }
    return result.stdout;
}

function compile(work, name, body, helpers = "") {
    const source = `text main(text source){${body}}\n${helpers}`;
    const file = path.join(work, name + ".msf");
    const dir = path.join(work, name);
    fs.writeFileSync(file, source);
    dotnet([driver, "build", file, dir]);
    const bytes = fs.readFileSync(path.join(dir, "app.wasm"));
    const plan = JSON.parse(fs.readFileSync(path.join(dir, "app.json"), "utf8"));
    assert.equal(plan.source, source);
    const module = new WebAssembly.Module(bytes);
    const names = [...new Set(plan.steps.map(step => step.op))];
    const imports = WebAssembly.Module.imports(module);
    assert.ok(imports.every(item => item.module === "bcl" && item.kind === "function"));
    assert.deepEqual(imports.map(item => item.name).sort(), names.sort());
    assert.deepEqual(WebAssembly.Module.exports(module), [{ name: "run", kind: "function" }]);
    return { file, bytes, names };
}

// The compiler rejects invalid plans before emission. Tiny unary Wasm probes
// let us test the host boundary independently of that earlier check.
function checkHandles() {
    function probe(name, argument = [0x20, 0]) { // local.get 0
        const section = (id, bytes) => [id, bytes.length, ...bytes]; // all lengths below 128
        const body = [0, ...argument, 0x10, 0, 0x0b]; // no locals, call import 0, end
        return Uint8Array.from([
            0, 97, 115, 109, 1, 0, 0, 0,
            ...section(1, [1, 0x60, 1, 0x7f, 1, 0x7f]), // (i32) -> i32
            ...section(2, [1, 3, ...Buffer.from("bcl"), name.length, ...Buffer.from(name), 0, 0]),
            ...section(3, [1, 0]),
            ...section(7, [1, 3, ...Buffer.from("run"), 0, 1]),
            ...section(10, [1, body.length, ...body])
        ]);
    }
    assert.equal(runText(probe("Trim"), " first "), "first");
    // The first result occupied slot 1. The next instance has only its input.
    assert.throws(() => runText(probe("Trim", [0x41, 1]), "second"), /Invalid text runtime handle/);
    assert.throws(() => runText(probe("Hex"), "a"), /bytes handle/);
    assert.throws(() => runText(probe("Utf8"), "a"), /text handle/);
    assert.throws(() => runText(probe("Concat"), "a"), /arity/);
}

async function test(work, page) {
    let cases = 0;
    const operations = new Set();
    const program = (name, body, helpers) => {
        const app = compile(work, name, body, helpers);
        for (const op of app.names) operations.add(op);
        return app;
    };

    async function check(app, input, expected) {
        const invalid = expected instanceof RegExp;
        const label = path.basename(app.file) + " input units " + input.length;
        const stdout = dotnet([driver, "run", app.file], Buffer.from(input), invalid ? 1 : 0);
        if (invalid) assert.throws(() => runText(app.bytes, input), expected, label);
        else {
            assert.ok(stdout.equals(Buffer.from(expected)), "CIL output: " + label);
            assert.ok(runText(app.bytes, input) === expected, "Node output: " + label);
        }
        if (page) {
            const result = await page.evaluate(({ bytes, input }) => {
                try { return { text: globalThis.runText(new Uint8Array(bytes).buffer, input) }; }
                catch (error) { return { error: error.message }; }
            }, { bytes: [...app.bytes], input });
            if (invalid) assert.match(result.error, expected, label);
            else assert.ok(result.text === expected, "browser output: " + label);
        }
        cases++;
    }

    const identity = program("identity", "return source;");
    const text = "\uFEFF\0é e\u0301 🐢\r\n";
    await check(identity, text, text);
    await check(identity, "", "");
    for (const input of ["\ud800", "\udc00", "a\udfff\ud800"]) {
        assert.throws(() => runText(identity.bytes, input), /surrogate/);
    }
    assert.throws(() => runText(identity.bytes, null), /text input/);
    if (page) {
        assert.equal(await page.evaluate(bytes => {
            try { runText(new Uint8Array(bytes), String.fromCharCode(0xd800)); }
            catch (error) { return /surrogate/.test(error.message); }
            return false;
        }, [...identity.bytes]), true);
    }

    const toHex = program("hex", "var a=Utf8(source);var b=Hex(a);return b;");
    const fromHex = program("unhex", "var a=Unhex(source);var b=DecodeUtf8(a);return b;");
    const encode = program("base64", "var a=Utf8(source);var b=Base64(a);return b;");
    const decode = program("unbase64", "var a=Unbase64(source);var b=DecodeUtf8(a);return b;");
    for (const sample of ["", "a", "ab", "abc", text, "\uFEFF\uFEFFx"]) {
        const bytes = Buffer.from(sample);
        await check(toHex, sample, bytes.toString("hex"));
        await check(fromHex, bytes.toString("hex").toUpperCase(), sample);
        await check(encode, sample, bytes.toString("base64"));
        await check(decode, bytes.toString("base64"), sample);
    }
    for (const invalid of ["0", "xy", "0a ", "0x10", "F\n", "１２"]) await check(fromHex, invalid, /hexadecimal/);
    for (const invalid of ["Zg", "Zg=", "AB==", "AAB=", "AA==\n", "AA-_", "A=AA", "===="])
        await check(decode, invalid, /Base64/);
    for (const invalid of ["80", "c080", "eda080", "e282", "f4908080"]) {
        await check(fromHex, invalid, /UTF-8/);
        dotnet([driver, "run", identity.file], Buffer.from(invalid, "hex"), 1);
    }
    await check(fromHex, "efbbbf41", "\uFEFFA");
    // Bytes are opaque until explicitly decoded. Include every possible byte.
    const allBytes = Buffer.from(Array.from({ length: 256 }, (_, i) => i));
    const hex64 = program("hex64", "var a=Unhex(source);var b=Base64(a);return b;");
    const base16 = program("base16", "var a=Unbase64(source);var b=Hex(a);return b;");
    await check(hex64, allBytes.toString("hex"), allBytes.toString("base64"));
    await check(base16, allBytes.toString("base64"), allBytes.toString("hex"));

    const rows = program("rows", "var a=SplitLines(source);var b=JoinLines(a);return b;");
    await check(rows, "\ra\r\nb\n\r", "\na\nb\n\n");
    const clean = program("clean", "var a=Clean(source);var b=Distinct(a);var c=JoinLines(b);return c;",
        "lines Clean(text s){var x=SplitLines(s);var y=TrimLines(x);var z=NonEmpty(y);return z;}");
    await check(clean, "\uFEFF b \r\na\n\u0085\n\t\n b\n\u2028é\r\ne\u0301\r\n", "b\na\n\u0085\né\ne\u0301");
    const nonempty = program("nonempty", "var a=SplitLines(source);var b=NonEmpty(a);var c=JoinLines(b);return c;");
    await check(nonempty, " \n\n\t", " \n\t");
    // Refer to the original array after sorting and reversing it via two independent branches.
    const reorder = program("reorder", "var a=SplitLines(source);var b=Sort(a);var c=Reverse(a);" +
        "var d=AppendLines(b,c);var e=AppendLines(d,a);var f=JoinLines(e);return f;");
    await check(reorder, "\uE000\nB\n𐀀", "B\n𐀀\n\uE000\n𐀀\nB\n\uE000\n\uE000\nB\n𐀀");
    const concat = program("concat", "var a=Trim(source);var b=Concat(source,a);return b;");
    await check(concat, "\uFEFF\u00a0a\u0085\u2029", "\uFEFF\u00a0a\u0085\u2029a\u0085");
    const binary = program("bytes", "var x=Trim(source);var a=Utf8(source);var b=Utf8(x);" +
        "var c=ConcatBytes(b,a);var d=DecodeUtf8(c);return d;");
    await check(binary, " é ", "é é ");

    // Enforce limits on intermediate values even if later operations would shrink them.
    const size = /1048576/;
    await check(identity, "😀".repeat(max / 2), "😀".repeat(max / 2));
    await check(identity, "a".repeat(max + 1), size);
    await check(toHex, "a".repeat(max / 2), "61".repeat(max / 2));
    await check(toHex, "a".repeat(max / 2 + 1), size);
    await check(encode, "a".repeat(3 * max / 4), "YWFh".repeat(max / 4));
    await check(encode, "a".repeat(3 * max / 4 + 1), size);
    await check(concat, "b".repeat(max / 2), "b".repeat(max));
    await check(concat, "b".repeat(max / 2 + 1), size);
    await check(binary, "é".repeat(max / 4), "é".repeat(max / 2));
    await check(binary, "é".repeat(max / 4 + 1), size);
    await check(binary, "😀".repeat(max / 4 + 1), size);
    await check(rows, "\n".repeat(maxLines - 1), "\n".repeat(maxLines - 1));
    await check(rows, "\n".repeat(maxLines), /65536/);
    const append = program("append", "var a=SplitLines(source);var b=AppendLines(a,a);var c=Distinct(b);" +
        "var d=JoinLines(c);return d;");
    await check(append, "\n".repeat(maxLines / 2 - 1), "");
    await check(append, "\n".repeat(maxLines / 2), /65536/);
    await check(append, "c".repeat(max / 2), "c".repeat(max / 2));
    await check(append, "c".repeat(max / 2 + 1), size);
    const join = program("join", "var a=SplitLines(source);var b=AppendLines(a,a);var c=JoinLines(b);return c;");
    await check(join, "d".repeat(max / 2), size);

    const reuse = program("reuse", "var first=Trim(source);var second=Concat(first,source);return first;");
    await check(reuse, " earlier ", "earlier");
    await check(reuse, "later", "later");
    const steps = Array.from({ length: 256 }, (_, i) => `var x${i}=Trim(${i ? "x" + (i - 1) : "source"});`);
    const long = program("steps", steps.join("") + "return x255;");
    await check(long, " z ", "z");
    await check(long, " q ", "q");
    assert.equal(operations.size, 17);
    console.log(`PASS text CIL vs Wasm in Node${page ? " and Chromium" : ""}: ${cases} cases, ${operations.size} operations`);
}

async function main() {
    dotnet(["build", path.join(__dirname, "Text.csproj"), "-c", "Release"]);
    checkHandles();
    const scratch = path.join(root, "tmp");
    fs.mkdirSync(scratch, { recursive: true });
    const work = fs.mkdtempSync(path.join(scratch, "text-browser-"));
    let browser;
    try {
        if (process.argv.includes("--browser")) {
            browser = await require("playwright").chromium.launch({ executablePath: process.env.CHROMIUM });
            const page = await browser.newPage({ offline: true });
            await page.addScriptTag({ path: path.join(__dirname, "browser.js") });
            await test(work, page);
        } else await test(work);
    } finally {
        await browser?.close();
        fs.rmSync(work, { recursive: true, force: true });
    }
}

main().catch(error => { console.error(error); process.exitCode = 1; });
