// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Run after build.sh. The .NET CLI and Chromium consume the same source files.
const assert = require("node:assert/strict");
const { spawnSync } = require("node:child_process");
const { readFileSync } = require("node:fs");
const { resolve } = require("node:path");
const { pathToFileURL } = require("node:url");
const { chromium } = require("playwright");

const text = resolve(__dirname, "../Text");
const example = name => resolve(text, "examples", name + ".msf");
const url = pathToFileURL(resolve(__dirname, "../../tmp/text-lab/index.html")).href;

function cli(name, input) {
    const dll = resolve(text, "bin/Release/net10.0/Monad.Text.dll");
    const result = spawnSync("dotnet", [dll, "run", example(name)], { input, encoding: "utf8" });
    assert.equal(result.status, 0, result.stderr);
    return result.stdout;
}

async function test(browser) {
    const page = await browser.newPage({ offline: true, viewport: { width: 1280, height: 880 } });
    page.setDefaultTimeout(5000);
    const problems = [];
    page.on("request", request => { if (request.url() !== url) problems.push(request.url()); });
    page.on("pageerror", error => problems.push(error.message));
    page.on("console", message => {
        if (["warning", "error"].includes(message.type())) problems.push(message.text());
    });
    await page.addInitScript(() => {
        // Call the real export and isolate clipboard checks from the system clipboard.
        const Instance = WebAssembly.Instance;
        window.calls = 0;
        WebAssembly.Instance = class {
            constructor(module, imports) {
                const { run } = new Instance(module, imports).exports;
                this.exports = { run(input) { window.calls++; return run(input); } };
            }
        };
        Object.defineProperty(navigator, "clipboard", { value: {
            async writeText(value) {
                if (window.denied) throw new Error("Denied");
                window.copied = value;
            }
        } });
    });
    await page.goto(url);
    const field = id => page.locator("#" + id);
    const select = name => field("program").selectOption(name);
    const edit = value => field("input").fill(value);
    const output = () => field("output").inputValue();
    const click = id => field(id).click();
    const screenshot = name => process.env.SCREENSHOTS && page.screenshot({
        path: resolve(process.env.SCREENSHOTS, "text-lab-" + name + ".png"), fullPage: true
    });
    assert.equal(await field("runtime").textContent(), "WebAssembly · Offline", problems.join("\n"));
    assert.equal(await output(), "Café\nKyoto\nOsaka\nTokyo\n東京");
    assert.equal(await field("input-count").textContent(), "7 lines · 43 bytes");
    assert.equal(await field("output-count").textContent(), "5 lines · 30 bytes");
    await screenshot("desktop");

    const expected = {
        sort: "Café\nKyoto\nOsaka\nTokyo\n東京",
        clean: "Tokyo\nKyoto\nOsaka\nKyoto\n東京\nCafé",
        unique: "Tokyo\nKyoto\nOsaka\n東京\nCafé",
        "sort-all": "Café\nKyoto\nKyoto\nOsaka\nTokyo\n東京",
        reverse: "Third\nSecond\n\nFirst",
        hex: "48656c6c6f20f09f8c8d",
        unhex: "Hello 🌍",
        base64: "SGVsbG8g8J+MjQ==",
        unbase64: "Hello 🌍",
        "hex-to-base64": "AP+A",
        "base64-to-hex": "00ff80"
    };
    assert.equal(await page.locator("option").count(), Object.keys(expected).length);
    for (const [name, result] of Object.entries(expected)) {
        await select(name);
        const before = await page.evaluate(() => window.calls);
        await click("load");
        assert.equal(await page.evaluate(() => window.calls), before + 1);
        assert.equal(await output(), result, name);
        assert.equal(cli(name, await field("input").inputValue()), result, name);
        await click("copy-output");
        assert.equal(await page.evaluate(() => window.copied), result);
        await click("view");
        assert.equal(await field("filename").textContent(), name + ".msf");
        const source = readFileSync(example(name), "utf8");
        assert.equal(await field("source").inputValue(), source);
        if (name === "sort") {
            assert.equal(await field("steps").textContent(), "SplitLines → TrimLines → NonEmpty → Distinct → Sort → JoinLines");
            await screenshot("source");
        }
        await click("copy-source");
        assert.equal(await page.evaluate(() => window.copied), source);
        await page.keyboard.press("Escape");
        assert.equal(await page.locator("dialog").isVisible(), false);
        await click("clear");
        assert.equal(await output(), "");
        assert.equal(await field("error").textContent(), "");
        assert.equal(await field("copy-output").isDisabled(), true);
    }

    await select("sort");
    await edit("\uE000\n𐀀\nB\nb\nB\n\uFEFFe\u0301\né");
    assert.equal(await output(), "B\nb\ne\u0301\né\n𐀀\n\uE000");
    await select("reverse");
    await edit("a\nb\n");
    assert.equal(await output(), "\nb\na");
    await select("unhex");
    await edit("EFBBBF610d0a620d");
    assert.equal(await output(), "\uFEFFa\nb\n");
    await click("copy-output");
    assert.equal(await page.evaluate(() => window.copied), "\uFEFFa\r\nb\r");
    await click("reuse");
    assert.equal(await field("program").inputValue(), "hex");
    assert.equal(await output(), "efbbbf610d0a620d");
    await edit("🚀");
    assert.equal(await output(), "f09f9a80");
    assert.equal(await field("input-count").textContent(), "1 line · 4 bytes");
    await select("base64");
    await click("reuse");
    assert.equal(await output(), "🚀");

    for (const [name, bad, pattern] of [
        ["unhex", "0", /hexadecimal/i], ["unhex", "0g", /hexadecimal/i],
        ["unhex", "ff", /UTF-8/], ["unbase64", "/w==", /UTF-8/],
        ["unbase64", "Zg", /Base64/], ["unbase64", "Zh==", /Base64/],
        ["base64-to-hex", "Zg==\n", /Base64/], ["hex-to-base64", "00 0", /hexadecimal/i]
    ]) {
        await select(name);
        await click("load");
        await edit(bad);
        assert.match(await field("error").textContent(), pattern, bad);
        assert.equal(await output(), "");
        assert.equal(await field("copy-output").isDisabled(), true);
        assert.equal(await field("reuse").isDisabled(), true);
        assert.equal(await field("input").getAttribute("aria-invalid"), "true");
    }
    await select("clean");
    await field("input").evaluate(el => {
        el.value = "\n".repeat(65536);
        el.dispatchEvent(new Event("input"));
    });
    assert.match(await field("error").textContent(), /65536 lines/);
    await edit("recovered");
    assert.equal(await output(), "recovered");
    await select("hex");
    // Exercise limits without rendering a megabyte of text into a text box.
    const errors = await page.evaluate(() => {
        const pkg = JSON.parse(document.getElementById("packages").textContent).hex;
        const wasm = Uint8Array.from(atob(pkg.wasm), c => c.charCodeAt(0));
        return ["x".repeat(1048577), "a".repeat(524289), "\ud800"].map(value => {
            try { runText(wasm, value); return "accepted"; }
            catch (error) { return error.message; }
        });
    });
    assert.match(errors[0], /1048576/);
    assert.match(errors[1], /1048576/);
    assert.match(errors[2], /surrogate/i);
    await select("clean");
    await edit("</textarea><strong>example</strong>");
    assert.equal(await output(), "</textarea><strong>example</strong>");
    assert.equal(await page.locator("strong").count(), 0);
    await page.evaluate(() => { window.denied = true; });
    await click("copy-output");
    assert.match(await field("feedback").textContent(), /Clipboard unavailable/);
    assert.equal(await field("output").evaluate(el => el.selectionEnd - el.selectionStart), (await output()).length);
    await click("view");
    await click("copy-source");
    assert.match(await field("source-feedback").textContent(), /Clipboard unavailable/);
    assert.equal(await field("source").evaluate(el => el.value.slice(el.selectionStart, el.selectionEnd)), readFileSync(example("clean"), "utf8"));
    await click("close");

    await select("sort");
    await click("load");
    for (const width of [961, 761, 760, 390, 320]) {
        await page.setViewportSize({ width, height: 850 });
        if (width === 390) await screenshot("mobile");
        const input = await field("input").boundingBox();
        const result = await field("output").boundingBox();
        assert.equal(width <= 760 ? result.y > input.y : result.x > input.x, true);
        assert.deepEqual(await page.evaluate(() => [...document.querySelectorAll("body, .lab, .bar, .summary, .toolbar")]
            .filter(e => e.scrollWidth > e.clientWidth + 1).map(e => e.className)), [], String(width));
    }
    await click("view");
    assert.equal(await page.locator("dialog").isVisible(), true);
    await click("close");
    await page.addInitScript(() => { window.WebAssembly = undefined; });
    await page.reload();
    assert.match(await field("fatal").textContent(), /Enable WebAssembly/);
    assert.equal(await field("lab").evaluate(el => el.inert), true);
    assert.equal(await output(), "");
    assert.deepEqual(problems, []);
    console.log("PASS offline Chromium, 11 Wasm samples vs CLI, source, Unicode, errors, clipboard and responsive layout");
}

(async () => {
    const browser = await chromium.launch({ executablePath: process.env.CHROMIUM });
    try { await test(browser); }
    finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
