// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
const assert = require("node:assert/strict");
const { readFileSync } = require("node:fs");
const { resolve } = require("node:path");
const { pathToFileURL } = require("node:url");
const { chromium } = require("playwright");

async function test(browser) {
    const page = await browser.newPage({offline: true, viewport: {width: 1586, height: 992}});
    page.setDefaultTimeout(6500);
    const errors = [];
    page.on("pageerror", error => errors.push(error.message));
    page.on("request", request => {
        if (/^https?:/.test(request.url())) errors.push(request.url());
    });
    await page.goto(pathToFileURL(resolve(__dirname, "../../tmp/Conversation.html")).href);
    const answer = page.getByRole("textbox");
    const hold = page.locator("#hold");
    const restart = page.locator("#restart");
    const state = () => page.locator("#ordered li").evaluateAll(rows => rows.map(row => row.dataset.state));
    async function reply(text) {
        await answer.fill(text);
        await answer.press("Enter");
    }
    await page.locator('#ordered li:nth-child(2)[data-state=start]').waitFor();
    assert.deepEqual(await state(), ["ok", "start", "", "", ""]);
    await reply("Ada");
    await page.locator('#independent li[data-state=ok]').waitFor();
    assert.deepEqual(await state(), ["ok", "ok", "ok", "start", ""]);
    await page.locator("h1").click();
    if (process.argv[2]) await page.screenshot({path: process.argv[2]});
    await answer.fill("Bath");
    await page.getByRole("button", {name:"Send"}).click();
    await page.getByText("Hello, Ada from Bath", {exact:true}).waitFor();
    assert.deepEqual(await state(), Array(5).fill("ok"));
    assert.equal(await answer.isDisabled(), true);

    await page.setViewportSize({width:390, height:844});
    await hold.check();
    await restart.click();
    await reply("discard this");
    await restart.click();
    await reply("🌱 <b>Jo</b>");
    await reply("Montréal");
    // Outlast the simulated lookup to prove the hold, even on fast machines.
    await new Promise(resolve => setTimeout(resolve, 2250));
    assert.deepEqual(await state(), ["ok", "ok", "ok", "ok", ""]);
    assert.equal(await page.locator("#independent li").getAttribute("data-state"), "start");
    await hold.uncheck();
    await page.getByText("Hello, 🌱 <b>Jo</b> from Montréal", {exact:true}).waitFor();
    assert.doesNotMatch(await page.locator("#log").textContent(), /discard this/);
    await page.getByText("View source", {exact:true}).click();
    assert.match(await page.locator("details:not(#notices) pre").innerText(), /ReadLine\(stream\)/);
    await page.getByText("License and notices", {exact:true}).click();
    assert.deepEqual(await page.locator("#notices pre").allTextContents(),
        ["LICENSE", "NOTICE"].map(name => readFileSync(resolve(__dirname, "../..", name), "utf8").replaceAll("\r\n", "\n")));
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true);
    assert.deepEqual(errors, []);
    console.log("PASS offline conversation, terminal order, lookup hold, restart, literal Unicode and mobile source");
}
(async () => {
    const browser = await chromium.launch({executablePath:process.env.CHROMIUM});
    try { await test(browser); } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
