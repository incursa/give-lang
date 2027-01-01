// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Run after build.sh. Inspect UI state independently at every recorded prefix.
const assert = require("node:assert/strict");
const { spawnSync } = require("node:child_process");
const { readFileSync } = require("node:fs");
const { resolve } = require("node:path");
const { pathToFileURL } = require("node:url");
const { chromium } = require("playwright");

const data = resolve(__dirname, "../Data");
const url = pathToFileURL(resolve(__dirname, "../../tmp/data-lab/index.html")).href;
const file = name => resolve(name === "outside" ? __dirname : data, "examples", name + ".msf");

function cli(name, input, rate, delay, fail, demand) {
    const args = [resolve(data, "bin/Release/net10.0/Monad.Data.dll"), "inspect", file(name),
        "--rate", rate, "--delay", delay, "--demand", demand];
    if (fail) args.push("--fail");
    const result = spawnSync("dotnet", args, { input, encoding: "utf8" });
    assert.ok([0, 2].includes(result.status), result.stderr);
    return JSON.parse(result.stdout);
}

async function test(browser) {
    const page = await browser.newPage({ offline: true, viewport: { width: 1536, height: 1024 } });
    page.setDefaultTimeout(5000);
    const problems = [];
    page.on("request", request => { if (request.url() !== url) problems.push(request.url()); });
    page.on("pageerror", error => problems.push(error.message));
    page.on("console", message => {
        if (["warning", "error"].includes(message.type())) problems.push(message.text());
    });
    await page.addInitScript(() => {
        const Instance = WebAssembly.Instance;
        window.evaluations = [];
        Object.defineProperty(navigator, "clipboard", { value: {
            async writeText(value) {
                if (window.denyCopy) throw new Error("Denied");
                window.copied = value;
            }
        } });
        WebAssembly.Instance = class {
            constructor(module, imports) {
                const real = new Instance(module, imports).exports.eval;
                this.exports = { eval(id, a, b) {
                    window.evaluations.push(id);
                    return real(id, a, b);
                } };
            }
        };
    });
    const field = id => page.locator("#" + id);
    const click = id => field(id).click();
    const text = id => field(id).textContent();
    const row = id => page.locator("#nodes tr").nth(id);
    const inspect = id => row(id).locator("button").first().click();
    const calls = () => page.evaluate(() => window.evaluations);
    const screenshot = name => process.env.SCREENSHOTS && page.screenshot({
        path: resolve(process.env.SCREENSHOTS, "data-lab-" + name + ".png"), fullPage: true
    });
    const settled = () => page.locator("#run:enabled").waitFor();
    const policy = mode => field("demand").selectOption(mode);
    let traces = 0, prefixes = 0;
    async function verify(expected) {
        await settled();
        const name = await field("example").inputValue();
        const input = await field("input").inputValue();
        const demand = await field("demand").inputValue();
        const trace = cli(name, input, await field("rate").inputValue(),
            await field("delay").inputValue(), await field("fail").isChecked(), demand);
        const { graph, source, report } = trace;
        assert.equal(trace.demand, demand);
        await click("json");
        const json = await field("trace").inputValue();
        assert.deepEqual(JSON.parse(json), trace, name + " " + demand + " inspect JSON");
        if (!traces) {
            await click("copy");
            assert.equal(await page.evaluate(() => window.copied), json);
            await page.evaluate(() => { window.denyCopy = true; });
            await click("copy");
            assert.equal(await field("trace").evaluate(e => e.selectionEnd - e.selectionStart), json.length);
        }
        await page.keyboard.press("Escape");
        assert.equal(source, readFileSync(file(name), "utf8"));
        assert.equal(report.result, expected);
        assert.equal(await text("result"), expected ?? "—");
        assert.equal(await text("status"), report.success ? "Succeeded" : "Failed");
        assert.equal(await text("peak"), String(report.peakLive));
        const before = await calls();
        const snapshots = await page.evaluate(() => {
            const menu = document.getElementById("events");
            const get = id => document.getElementById(id).textContent;
            return [...menu.options].map((option, index) => {
                menu.selectedIndex = index;
                menu.dispatchEvent(new Event("change"));
                return {
                    label: option.text, live: Number(get("live")), peak: Number(get("peak")),
                    result: get("result"), error: get("error"), why: get("why"),
                    rows: [...document.querySelectorAll("#nodes tr")].map(row =>
                        [row.cells[3].textContent, row.cells[4].textContent])
                };
            });
        });
        assert.equal(snapshots.length, report.events.length);
        const states = Array(graph.nodes.length + 1).fill(["waiting", "—"]);
        const failures = [];
        let peak = 0, result = "—";
        for (const event of report.events) {
            const { kind, id, preview, error, live, index } = event;
            const op = graph.nodes[id - 1];
            if (kind === "publish") result = expected;
            else if (kind !== "drain") {
                const value = preview == null ? (error ?? "—") : !id || op.kind === "text" ? JSON.stringify(preview) : preview;
                states[id] = [({ input: "ok", start: "running", "cancel-request": "stopping" })[kind] ?? kind, value];
                if (kind === "failed") failures.push("#" + id + " " + op.op + " · " + error);
            }
            peak = Math.max(peak, live);
            const { reason, dependencies } = trace.explanations[index];
            const why = reason + (dependencies.length ? " Dependencies " + dependencies.map(id => "#" + id).join(" ") : "");
            assert.deepEqual(snapshots[index], { why,
                label: kind[0].toUpperCase() + kind.slice(1) + " · #" + id,
                live, peak, result, error: failures.join("\n"), rows: states
            }, name + " event " + index);
        }
        assert.deepEqual(await calls(), before, "Replaying history must not run Wasm again");
        traces++;
        prefixes += snapshots.length;
    }

    await page.goto(url);
    assert.equal(await field("demand").inputValue(), "deferred");
    await verify("48");
    assert.equal(await row(1).getAttribute("data-state"), "skipped");
    await inspect(1);
    assert.match(await text("why"), /No remaining consumer/);
    assert.doesNotMatch(await text("events"), /Cancel-request/);
    await policy("prefetch");
    await verify("48");
    assert.ok((await calls()).includes(6));
    assert.equal(await row(1).getAttribute("data-state"), "canceled");
    assert.equal(await row(8).getAttribute("data-state"), "skipped");
    await inspect(6);
    assert.equal((await page.locator("#source .leaf").allTextContents()).join(""), "units * 12");
    assert.equal((await page.locator("#source .caller").allTextContents()).join(""), "Quote(units, remote)");
    assert.match(await text("details"), /L13:22 called from L5:18.*Guard #4 true/);
    await page.mouse.move(1, 1);
    await screenshot("desktop");
    await page.locator("#details .caller").click();
    await page.locator("#source .mapped").filter({ hasText: "ParseInt(remote)" }).click();
    assert.match(await text("details"), /#8 ParseInt.*Guard #4 false/);
    assert.match(await text("explain"), /Never started/);
    assert.equal(await text("live"), "0");
    assert.match(await text("why"), /branch condition excluded/);
    await page.locator("#details button").filter({ hasText: /^#1$/ }).click();
    assert.match(await text("explain"), /acknowledged/);
    await page.locator("#explain button").filter({ hasText: "cancel-request" }).click();
    assert.equal(await text("status"), "Published");
    assert.equal(await row(1).getAttribute("data-state"), "stopping");
    await click("prev");
    assert.equal(await text("live"), "1");
    await click("next");
    assert.equal(await text("live"), "0");
    await click("first");
    assert.equal(await text("result"), "—");
    await field("timeline").press("ArrowRight");
    assert.equal(await row(1).getAttribute("data-state"), "running");
    const firstCalls = await calls();
    await click("last");
    await click("play");
    await page.waitForFunction(() => document.getElementById("timeline").valueAsNumber >= 1);
    await click("play");
    assert.deepEqual(await calls(), firstCalls);
    await click("last");

    // A delayed supplier lets us rewind before the serial run completes.
    await field("example").selectOption("serial");
    await page.locator('#nodes tr[data-state="running"]').waitFor();
    assert.equal(await row(2).getAttribute("data-state"), "waiting");
    await inspect(2);
    assert.match(await text("details"), /After success #1/);
    assert.match(await text("why"), /completion or a skip from #1/);
    assert.equal(await text("phase"), "Waiting for result");
    await click("first");
    await settled();
    assert.equal(await text("result"), "—");
    await click("last");
    await verify("48");
    assert.equal(await row(1).getAttribute("data-state"), "ok");
    await field("delay").fill("300");
    await field("fail").check();
    await click("run");
    await verify(null);
    assert.equal(await row(2).getAttribute("data-state"), "blocked");
    await field("example").selectOption("quote");
    await verify("48");
    // A completed, faulted zero-delay provider can still fail a published scope.
    await field("delay").fill("0");
    await click("run");
    await verify("48");
    assert.equal(await text("status"), "Failed");
    await field("delay").fill("80");
    await field("input").fill("10");
    await click("run");
    await verify(null);
    await field("fail").uncheck();
    await click("run");
    await verify("140");
    await field("rate").fill("20");
    await click("run");
    await verify("210");
    await field("input").fill("04");
    await click("run");
    await verify(null);
    assert.match(await text("error"), /canonical/);

    await field("delay").fill("900");
    await field("rate").fill("13");
    await field("example").selectOption("postage");
    await field("show-cancel").waitFor();
    assert.equal(await row(1).getAttribute("data-state"), "running");
    assert.equal(await row(2).getAttribute("data-state"), "canceled");
    assert.equal(await row(1).locator("small").textContent(), "baseFee");
    assert.equal(await row(2).locator("small").textContent(), "bulkRate");
    const cities = "Oslo\n Lima\nOslo\n";
    assert.equal(await field("input").inputValue(), cities);
    await click("show-cancel");
    await settled();
    assert.equal(await text("result"), "—");
    await click("last");
    await verify("43");
    await click("show-cancel");
    assert.equal(await row(1).getAttribute("data-state"), "running");
    assert.equal(await text("result"), "—");
    assert.match(await text("details"), /input.bulkRate/);
    assert.equal(await field("history").isVisible(), true);
    const header = await page.locator("thead th").first().boundingBox();
    assert.ok((await row(1).boundingBox()).y >= header.y + header.height - 1);
    await screenshot("postage");
    await field("input").fill(cities + "Tokyo");
    assert.equal(await field("show-cancel").isVisible(), false);
    await click("run");
    await settled();
    // Both reads are required now. Equal-delay providers can settle in either
    // order, so compare their outcomes without imposing a cross-host timeline.
    const three = cli("postage", cities + "Tokyo", "13", 900, false, "prefetch").report;
    assert.equal(three.result, "52");
    assert.equal(await text("result"), three.result);
    assert.equal(await text("status"), "Succeeded");
    for (const id of [1, 2]) {
        assert.ok(three.events.some(e => e.id === id && e.kind === "ok"));
        assert.equal(await row(id).getAttribute("data-state"), "ok");
    }
    assert.doesNotMatch(await text("events"), /cancel/i);
    await field("example").selectOption("outside");
    await field("rate").fill("bad");
    await policy("deferred");
    await verify("48");
    assert.equal(await row(1).getAttribute("data-state"), "skipped");
    assert.equal(await row(2).getAttribute("data-state"), "skipped");
    await policy("prefetch");
    await verify("48");
    assert.equal(await row(1).getAttribute("data-state"), "canceled");
    assert.equal(await row(2).getAttribute("data-state"), "skipped");
    await policy("eager");
    await page.locator("#status.published").waitFor();
    assert.equal(await text("phase"), "Observing remaining work");
    assert.equal(await text("result"), "48");
    assert.equal(await field("json").isDisabled(), true);
    await screenshot("published");
    await verify("48");
    assert.equal(await text("status"), "Failed");
    assert.equal(await text("phase"), "Drained");
    assert.equal(await row(2).getAttribute("data-state"), "failed");
    assert.match(await text("error"), /canonical/);

    // A superseded eager run fails later. Its history and final status must
    // stay out of the replacement report, even while inspecting a past event.
    await click("run");
    await page.locator("#status.published").waitFor();
    await policy("deferred");
    await settled();
    await click("first");
    const replacement = await text("events");
    await page.waitForTimeout(1050);
    assert.equal(await text("events"), replacement);
    assert.equal(await text("result"), "—");
    assert.equal(await text("error"), "");
    await click("last");
    await verify("48");
    await field("input").fill("10");
    assert.equal(await field("json").isDisabled(), true);
    assert.equal(await text("events"), "");
    await field("delay").fill("40");
    await click("run");
    await verify(null);
    await field("rate").fill("13");
    await click("run");
    await verify("140");
    await field("example").selectOption("inventory");
    await verify("3");
    assert.equal(await field("fail").isDisabled(), true);
    await field("input").fill("a\na\n A\n<strong>🍎</strong>");
    await click("run");
    await verify("3");
    assert.equal(await page.locator("strong strong, #nodes strong").count(), 0);
    await field("example").selectOption("hex");
    await field("input").fill("🚀é");
    await click("run");
    await verify("6\nf09f9a80c3a9");
    assert.equal(await row(1).locator("td").last().textContent(), "6 bytes");
    // Verify source locations beyond astral characters independently of sample spelling.
    assert.deepEqual(await page.evaluate(() => {
        const host = document.createElement("div");
        const span = { start: 7, length: 2 };
        const node = { id: 1, span, callSites: [] };
        const view = sourceView(host, "x\r\n🚀  10", [node], () => {});
        view.highlight(node);
        return [view.location(span).textContent, host.querySelector(".leaf").textContent];
    }), ["L2:5", "10"]);
    await field("example").selectOption("quote");
    await settled();
    for (const width of [1280, 901, 900, 680, 390, 320]) {
        await page.setViewportSize({ width, height: 840 });
        await inspect(6);
        assert.equal(await page.evaluate(() => document.body.scrollWidth <= innerWidth), true, String(width));
        assert.equal(await field("demand").isVisible(), true);
        assert.equal(await field("json").isEnabled(), true);
        assert.equal(await page.locator("#details .caller").textContent(), "L5:18");
        if (width === 390) await screenshot("mobile");
    }
    await page.addInitScript(() => { window.WebAssembly = undefined; });
    await page.reload();
    assert.match(await text("error"), /Enable WebAssembly/);
    assert.equal(await field("run").isDisabled(), true);
    assert.deepEqual(problems, []);
    console.log("PASS offline Chromium, " + traces + " CLI traces, " + prefixes +
        " history positions, actual Wasm, source spans, live stepping, cancellation, failure and mobile");
}

(async () => {
    const browser = await chromium.launch({ executablePath: process.env.CHROMIUM });
    try { await test(browser); }
    finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
