// Optional offline rehearsal of a complete, successful numeric campaign.
const assert = require("node:assert/strict")
const {pathToFileURL} = require("node:url")
const {chromium} = require("playwright")

async function check(file, prefix) {
  assert(file, "Pass the generated report path")
  const browser = await chromium.launch(process.env.CHROME ? {executablePath:process.env.CHROME} : {})
  try {
    const page = await browser.newPage({offline:true})
    const errors = []
    page.on("pageerror", e => errors.push(e.message))
    page.on("request", r => { if (!r.url().startsWith("file:")) errors.push(r.url()) })
    for(const width of [1440,390]) {
      await page.setViewportSize({width,height:900})
      await page.goto(pathToFileURL(file).href)
      const votes = page.locator("main > .scroll tbody td[data-label]")
      assert.equal(await votes.count(), 28)
      assert.equal(await page.locator("main > .scroll tbody a").count(), 5)
      assert.equal(await page.locator("section .samples").count(), 160)
      assert.equal(await page.locator("section .startup tbody tr").count(), 35)
      assert(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth))
      assert(await page.locator("main > .scroll").evaluate(e => e.scrollWidth <= e.clientWidth))
      if (prefix) await page.screenshot({path:prefix+width+".png"})
      await page.locator('a[href="#route"]').click()
      await page.locator("#route summary").first().click()
      assert.equal((await page.locator("#route .samples").first().innerText()).split(" · ").length,9)
      await page.locator("#route .startup summary").click()
      assert(await page.locator("#route .startup table").isVisible())
      await page.locator("#route .back").click()
    }
    assert.deepEqual(errors, [])
    console.log("PASS offline numeric matrix, samples, startup and navigation at both widths")
  } finally {
    await browser.close()
  }
}
check(...process.argv.slice(2)).catch(e=>{console.error(e);process.exitCode=1})
