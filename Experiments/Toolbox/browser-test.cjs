// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Requires Playwright on the Node module path. No server or external requests.
const assert = require("node:assert/strict");
const { chromium } = require("playwright");
const fs = require("node:fs");
const { createHash } = require("node:crypto");
const { spawnSync } = require("node:child_process");
const { resolve } = require("node:path");
const { pathToFileURL } = require("node:url");

// A matching digest alone must not allow a different interface into the page.
function checkPacker() {
    const dir = fs.mkdtempSync(resolve(__dirname, "../../tmp/toolbox-check-"));
    try {
        const output = resolve(dir, "index.html");
        fs.writeFileSync(output, "previous page");
        const pkg = resolve(dir, "rgb-pack");
        fs.mkdirSync(pkg);
        const bytes = Buffer.from([0, 97, 115, 109, 1, 0, 0, 0]);
        fs.writeFileSync(resolve(pkg, "app.wasm"), bytes);
        const hash = createHash("sha256").update(bytes).digest("hex").toUpperCase();
        for (const [wasmHash, message] of [["0".repeat(64), /mismatched app package for rgb-pack/],
            [hash, /Cannot package rgb-pack.*single.*eval/]]) {
            fs.writeFileSync(resolve(pkg, "app.json"), JSON.stringify({version: 1, graph: {version: 1}, wasmHash}));
            const result = spawnSync(process.execPath, [resolve(__dirname, "pack.cjs"), dir, output], {encoding: "utf8"});
            assert.equal(result.status, 1);
            assert.match(result.stderr, message);
            assert.equal(fs.readFileSync(output, "utf8"), "previous page");
        }
    } finally {
        fs.rmSync(dir, {recursive: true, force: true});
    }
}

async function test(browser) {
    const url = pathToFileURL(resolve(__dirname, "../../tmp/toolbox/index.html")).href;
    const page = await browser.newPage({ offline: true, viewport: { width: 1280, height: 885 } });
    page.setDefaultTimeout(5000);
    const problems = [];
    page.on("pageerror", error => problems.push(error.message));
    page.on("request", request => { if (request.url() !== url) problems.push(request.url()); });
    page.on("console", message => {
        if (["error", "warning"].includes(message.type())) problems.push(message.text());
    });
    await page.addInitScript(() => {
        // Count actual exported calls, and intercept clipboard writes without
        // changing the user's system clipboard during automated checks.
        window.calls = [];
        WebAssembly.Instance = new Proxy(WebAssembly.Instance, {
            construct(Target, args) {
                const instance = new Target(...args);
                const slot = window.calls.push(0) - 1;
                return { exports: { eval(...params) {
                    window.calls[slot]++;
                    return instance.exports.eval(...params);
                } } };
            }
        });
        Object.defineProperty(navigator, "clipboard", { value: {
            async writeText(text) { window.copied = text; }
        } });
    });
    await page.goto(url);
    assert.equal(page.url(), url);
    assert.equal(await page.title(), "Toolbox · MonadSharp");
    await page.locator("#runtime.ready").waitFor();
    assert.equal(await page.getByRole("heading", { level: 2 }).count(), 2);
    assert.equal(await page.getByRole("checkbox").count(), 9);
    const field = id => page.locator("#" + id);
    const button = name => page.getByRole("button", { name, exact: true });
    const check = async (id, expected) => assert.equal(await field(id).inputValue(), expected, id);
    const edit = (id, value) => field(id).fill(value);
    await check("hex-input", "#0ea5e9");
    await check("rgb-input", "14, 165, 233");
    await check("perm-octal", "644");
    await check("perm-symbolic", "rw-r--r--");
    await edit("hex-input", " #aBc ");
    await check("rgb-input", "170, 187, 204");
    await field("hex-input").press("Enter");
    await check("hex-input", "#aabbcc");
    await edit("rgb-input", "0, 3,255");
    await check("hex-input", "#0003ff");
    await check("picker", "#0003ff");
    assert.equal(await field("preview").evaluate(el => el.style.backgroundColor), "rgb(0, 3, 255)");
    await field("picker").fill("#012345");
    await check("rgb-input", "1, 35, 69");
    await button("Use #8b5cf6").click();
    await check("hex-input", "#8b5cf6");
    for (const text of ["#12", "#123xyz", "ff#ff00", "##abc"]) {
        await edit("hex-input", text);
        await check("rgb-input", "");
        assert.equal(await button("Copy RGB").isDisabled(), true);
    }
    for (const text of ["256,0,2", "-1,0,2", "1.5,2,3", ",2,3", "1,2,3,4"]) {
        await edit("rgb-input", text);
        await check("hex-input", "");
        assert.equal(await field("rgb-input").getAttribute("aria-invalid"), "true");
    }
    await button("Reset color").click();
    await check("hex-input", "#0ea5e9");

    await edit("perm-octal", "0755");
    await check("perm-symbolic", "rwxr-xr-x");
    const others = page.getByRole("checkbox", { name: "Others execute" });
    await others.focus();
    await others.press("Space");
    await check("perm-octal", "754");
    await check("perm-symbolic", "rwxr-xr--");
    await edit("perm-symbolic", "drwx r-x ---");
    await check("perm-octal", "750");
    await button("600").click();
    await check("perm-symbolic", "rw-------");
    for (const value of ["89", "188", "888", "4755", "a644"]) {
        await edit("perm-octal", value);
        await check("perm-symbolic", "");
        assert.equal(await button("Copy octal").isDisabled(), true);
    }
    await edit("perm-symbolic", "rwsr-xr-x");
    await check("perm-octal", "");
    await edit("perm-symbolic", "");
    assert.equal(await field("perm-error").textContent(), "");
    await button("Reset permissions").click();
    for (const [name, value] of [["hex","#0ea5e9"],["RGB","14, 165, 233"],["octal","644"],["symbolic","rw-r--r--"]]) {
        await button("Copy " + name).click();
        assert.equal(await page.evaluate(() => window.copied), value);
    }

    await page.evaluate(() => {
        navigator.clipboard.writeText = async () => { throw new Error("Clipboard permission denied"); };
        document.execCommand = () => false;
    });
    await button("Copy octal").click();
    assert.match(await field("feedback").textContent(), /Value selected/);
    assert.equal(await field("perm-octal").evaluate(el => el.value.slice(el.selectionStart, el.selectionEnd)), "644");

    // Trigger input events on the real controls. Await each conversion using
    // its live-region update, independent of a particular microtask count.
    await page.evaluate(async () => {
        async function change(id, value, prefix) {
            const el = document.getElementById(id);
            await new Promise((resolveChange, rejectChange) => {
                const timeout = setTimeout(() => rejectChange(new Error("No update for " + value)), 2000);
                const observer = new MutationObserver(() => {
                    clearTimeout(timeout);
                    observer.disconnect();
                    resolveChange();
                });
                observer.observe(document.getElementById(prefix + "-status"), { childList: true });
                el.value = value;
                el.dispatchEvent(new Event("input"));
            });
        }
        const expect = (id, value) => {
            const actual = document.getElementById(id).value;
            if (actual !== value) throw new Error(id + " expected " + value + ", got " + actual);
        };
        const boxes = [...document.querySelectorAll("input[type=checkbox]")];
        for (let n = 0; n < 512; ++n) {
            const octal = n.toString(8).padStart(3, "0");
            const symbolic = [..."rwxrwxrwx"].map((letter, bit) => n & (256 >> bit) ? letter : "-").join("");
            await change("perm-octal", octal, "perm");
            expect("perm-symbolic", symbolic);
            if (boxes.some((box, i) => box.checked !== (symbolic[i] !== "-"))) throw new Error("grid " + octal);
            // Change the displayed value first to rule out a stale round trip.
            document.getElementById("perm-octal").value = "";
            await change("perm-symbolic", symbolic, "perm");
            expect("perm-octal", octal);
        }
        for (const r of [0,1,15,16,128,255]) for (const g of [0,1,254,255]) for (const b of [0,1,254,255]) {
            const hex = "#" + [r,g,b].map(v => v.toString(16).padStart(2,"0")).join("");
            const rgb = [r,g,b].join(", ");
            await change("hex-input", hex, "color");
            expect("rgb-input", rgb);
            document.getElementById("hex-input").value = "";
            await change("rgb-input", rgb, "color");
            expect("hex-input", hex);
        }
    });
    // Simulate two edits inside a single turn. The last edit must win.
    await page.evaluate(() => {
        const field = document.getElementById("hex-input");
        for (const text of ["#00ff00", "#ff0000"]) {
            field.value = text;
            field.dispatchEvent(new Event("input"));
        }
    });
    await check("rgb-input", "255, 0, 0");
    const calls = await page.evaluate(() => window.calls);
    assert.equal(calls.length, 4);
    assert.ok(calls.every(n => n > 0));
    for (const width of [1280, 831, 768, 390, 320]) {
        await page.setViewportSize({ width, height: 850 });
        assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true);
        await button("755").click();
        await check("perm-symbolic", "rwxr-xr-x");
        await button("Reset permissions").click();
        await button("Reset color").click();
        if (process.env.SCREENSHOTS) {
            await page.mouse.move(0, 0);
            await field("feedback").waitFor({ state: "hidden" });
            await page.screenshot({ path: resolve(process.env.SCREENSHOTS, width + ".png"), fullPage: true });
        }
    }
    assert.deepEqual(problems, []);
    // Damage the inline package before the page's startup script reads it.
    // Even a failure in the last app must leave all four tools inactive.
    for (const [fault, message] of [
        ["missing", /four color and permission programs/],
        ["digest", /permissions-unpack.*digest mismatch/],
        ["encoding", /rgb-pack.*base64/],
        ["unsupported", /Enable WebAssembly/]
    ]) {
        const broken = await browser.newPage({offline: true});
        await broken.addInitScript(fault => {
            window.evaluations = 0;
            if (fault === "unsupported") globalThis.WebAssembly = undefined;
            else {
                const get = document.getElementById.bind(document);
                document.getElementById = id => {
                    const el = get(id);
                    if (id === "packages") {
                        const packages = JSON.parse(el.textContent);
                        if (fault === "missing") delete packages["rgb-pack"];
                        if (fault === "digest") packages["permissions-unpack"].wasmHash = "0".repeat(64);
                        if (fault === "encoding") packages["rgb-pack"].wasm = "*";
                        el.textContent = JSON.stringify(packages);
                    }
                    return el;
                };
                WebAssembly.Instance = new Proxy(WebAssembly.Instance, {
                    construct(Target, args) {
                        const instance = new Target(...args);
                        return {exports: {eval(...params) {
                            window.evaluations++;
                            return instance.exports.eval(...params);
                        }}};
                    }
                });
            }
        }, fault);
        await broken.goto(url);
        await broken.waitForFunction(() => document.getElementById("runtime").textContent === "Unavailable",
            null, {timeout: 5000});
        assert.match(await broken.locator("#fatal").textContent(), message);
        assert.ok(await broken.locator("#tools").evaluate(el => el.inert));
        assert.equal(await broken.evaluate(() => window.evaluations), 0);
        await broken.close();
    }
    console.log("PASS packer and browser refusals before conversion");
    console.log("PASS offline Chromium", browser.version(), "4 Wasm modules, 512 modes, 96 colors, 5 widths");
}

(async () => {
    checkPacker();
    const browser = await chromium.launch({ executablePath: process.env.CHROMIUM });
    try { await test(browser); } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
