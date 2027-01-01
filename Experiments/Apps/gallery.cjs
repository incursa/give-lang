// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Run from the repository root after build.sh. See README for browser setup.
const { chromium } = require('playwright-core');
const { pathToFileURL } = require('node:url');
const assert = require('node:assert/strict');

async function test(browser) {
    const page = await browser.newPage({ viewport: { width: 1280, height: 850 } });
    const errors = [];
    page.on('pageerror', error => errors.push(error));
    page.setDefaultTimeout(12000);
    const open = (folder = '') => page.goto(pathToFileURL('tmp/apps/' + folder + 'index.html').href);
    const choose = index => page.selectOption('#picker', String(index));
    const input = (name, n) => page.fill('[name="' + name + '"]', String(n));
    async function finish(expected, status = 'Complete') {
        await page.waitForSelector('#run:enabled');
        assert.equal(await page.textContent('#result'), String(expected));
        assert.equal(await page.textContent('#status'), status);
    }
    async function run(...expected) {
        await page.click('#run');
        await finish(...expected);
    }

    await open();
    await page.click('#run');
    await page.waitForFunction(() => document.querySelectorAll('.lane.running').length === 3);
    assert.equal(await page.locator('.line.running').count(), 6);
    await finish(550);
    await page.click('#back');
    await page.click('#back');
    assert.equal(await page.locator('.current').count(), 1);
    await page.click('#next');
    await page.click('#next');
    await page.click('#play');
    await page.waitForSelector('.lane.running');
    await page.waitForFunction(() => document.querySelector("#status").textContent === "Complete");
    await finish(550);
    await page.click('#reset');
    await page.selectOption('#capacity', '2');
    await run(550);
    assert.match(await page.textContent('#active'), /peak 2/);
    await choose(1);
    await run(550);
    assert.match(await page.textContent('#active'), /peak 1/);

    await choose(2);
    await run(48);
    assert.equal(await page.locator('.lane.canceled').count(), 1);
    await input('number', 10);
    await page.click('summary');
    await page.fill('[data-delay=remote]', '1600');
    await run(90);
    await input('number', 4);
    await page.selectOption('#ignore', 'remote');
    await page.selectOption('#fault', 'remote');
    await run(48, 'Failed');
    await page.click('#reset');
    await page.selectOption('#capacity', '1');
    await run(48);
    assert.match(await page.textContent('#explain'), /before it started/);

    await choose(3);
    await input('review', 0);
    await run(48);
    await choose(4);
    await run(42);
    await page.selectOption('[name=op]', '4');
    await input('right', 0);
    await run('—', 'Failed');
    for (const [index, value] of [[5, 48], [6, 84], [7, 84]]) {
        await choose(index);
        await run(value);
    }
    await page.setViewportSize({ width: 360, height: 760 });
    for (let i = 0; i < 8; i++) {
        await choose(i);
        await page.click('summary');
        assert(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth),
            'Horizontal overflow in example ' + i);
    }
    await open('trip/');
    await run(550);
    assert.deepEqual(errors, []);
    console.log('PASS offline gallery, replay, source highlights, outcomes, narrow layout and standalone page');
}

(async () => {
    const browser = await chromium.launch({ executablePath: process.env.CHROMIUM_PATH });
    try { await test(browser); }
    finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
