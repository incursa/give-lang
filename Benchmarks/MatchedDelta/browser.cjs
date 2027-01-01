/* The HTML must work from disk on a machine with no server. */
const { chromium } = require("playwright");
const assert = require("node:assert/strict");
const { pathToFileURL } = require("node:url");

async function run() {
    const [file, screenshot] = process.argv.slice(2);
    const browser = await chromium.launch({ executablePath: process.env.CHROME });
    try {
        const page = await browser.newPage({ offline: true });
        const errors = [];
        page.on("pageerror", err => errors.push(err));
        page.on("request", request => {
            if (!request.url().startsWith("file:")) errors.push(request.url());
        });
        await page.goto(pathToFileURL(file).href);
        for (const width of [1440, 390]) {
            await page.setViewportSize({ width, height: 920 });
            assert.equal(await page.evaluate(() => document.documentElement.scrollWidth), width);
            assert.equal(await page.locator(".layout table").count(), 2);
            assert.equal(await page.locator(".layout a").count(), 5);
            assert.equal(await page.locator(".layout b").count(), 15);
            assert.equal(await page.locator("section[id] tbody tr").count(), 40);
            assert.equal(await page.locator("body").getByText(/NaN|undefined|Infinity/).count(), 0);
            if (screenshot) await page.screenshot({ path: screenshot + width + ".png" });
            for (const link of await page.locator(".layout a").all()) {
                const target = await link.getAttribute("href");
                await link.click();
                assert.equal(await page.evaluate(() => location.hash), target);
                assert.equal(await page.locator(target + " h2").innerText(), await link.innerText());
                await page.locator(target + " .top").click();
            }
        }
        assert.deepEqual(errors, []);
        console.log("PASS offline · five domains, four targets, desktop and mobile");
    } finally {
        await browser.close();
    }
}
run().catch(err => { console.error(err); process.exitCode = 1; });
