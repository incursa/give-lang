// Optional browser rehearsal. Uses the local Playwright installation.
const assert = require("node:assert/strict")
const fs = require("node:fs/promises")
const path = require("node:path")
const {pathToFileURL} = require("node:url")
const {chromium} = require("playwright")

async function check(page, target, screenshots) {
  const errors = [], network = []
  page.on("pageerror", e => errors.push(e.message))
  page.on("request", request => {
    if (!request.url().startsWith("file:") && !request.url().startsWith("blob:")) network.push(request.url())
  })
  page.on("console", message => {
    if (message.type() === "error") errors.push(message.text())
  })
  const view = page.locator("#view"), filter = page.locator("#filter"), engine = page.locator("#engine")
  const grid = page.locator("#grid"), rows = grid.locator("tbody tr")
  async function snapshot(name) {
    assert(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), "Page overflows viewport")
    if (screenshots) await page.screenshot({path:path.join(screenshots,name+".png")})
  }
  await page.goto(target)
  assert.deepEqual(errors, [])
  assert.equal(await rows.count(),17)
  assert(await engine.locator('[value="ref"]').evaluate(option => option.disabled))
  assert(await page.locator("#families").isVisible())
  assert.equal(await page.locator("#coverage tbody tr").count(),5)
  assert.equal(await page.locator("#family-grid summary").count(),10)
  assert.equal(await page.locator("#omitted button").count(),17)
  assert.match(await page.locator("#distribution").innerText(),/30 cases/)
  await snapshot("overview")
  await page.locator("#coverage summary").first().click()
  assert.match(await page.locator("#coverage tbody tr").first().innerText(),/Period/)
  await page.locator("#denominators summary").click()
  assert.match(await page.locator("#denominators").innerText(),/Run A.*Run B/s)
  const roll = page.locator('[data-roll="jit"]')
  await roll.click()
  assert.equal(await roll.getAttribute("aria-pressed"),"true")
  await page.locator("#family-grid summary").first().click()
  await page.locator("#family-grid details button").first().click()
  assert.equal(await view.inputValue(),"Process")
  assert.equal(await engine.inputValue(),"jit")
  assert.match(await page.locator("#detail").innerText(),/Dense/)
  await page.locator("#reset").click()
  await page.evaluate(()=>window.scrollTo(0,0))
  await snapshot("steady")
  await page.locator("#summary button").first().click()
  assert.equal(await view.inputValue(),"Startup")
  assert.equal(await engine.inputValue(),"aot")
  assert.match(await page.locator("#detail").innerText(),/First result p95/)
  assert.equal(await rows.count(),2)
  await page.locator('[data-mode="history"]').click()
  assert.equal(await grid.locator("tr.missing").count(),2)
  await page.locator('[data-run="b"]').click()
  assert.match(await page.locator("#detail").innerText(),/Run B/)
  await view.selectOption("All")
  assert.equal(await rows.count(),405)
  await view.selectOption("Scaling")
  await page.locator("#search").fill("Speedup")
  assert.equal(await rows.count(),3)
  await filter.selectOption("worse")
  assert.equal(await rows.count(),0)
  assert.match(await grid.innerText(),/No matching/)
  await page.locator("#reset").click()
  await engine.selectOption("wasm")
  await page.locator("#search").fill("Period")
  assert.equal(await rows.count(),4)
  assert.equal(await grid.locator("tr.missing").count(),2)
  assert.match(await rows.first().innerText(),/C Wasm/)
  const [download] = await Promise.all([page.waitForEvent("download"),page.locator("#export").click()])
  const csv = await fs.readFile(await download.path(),"utf8")
  assert.equal(csv.trim().split("\r\n").length,5)
  assert.match(csv,/"Wasm"/)
  assert.match(csv,/"denominator_revision"/)
  assert.match(csv,/"C Wasm"/)
  await download.delete()
  await page.locator('[data-page="targets"]').click()
  assert.equal(await page.locator("#targets table").count(),3)
  await snapshot("targets")
  await page.locator("#targets table").last().locator("button").last().click()
  assert.equal(await engine.inputValue(),"wasm")
  if (await page.locator('[data-page="emission"]').isVisible()) {
    await page.locator('[data-page="emission"]').click()
    assert.match(await page.locator("#identity").innerText(), /de28bc6.*9a1694f/)
    assert.equal(await page.locator("#dense-results article").count(),2)
    const observations = JSON.parse(await page.locator("#data").textContent()).diagnostics.denseResources
    const expected = (name,count,engine) => observations["preview-"+name][count][engine].ns.value / 1e6
    for (const [index,run] of ["a","b"].entries()) {
      const chart=page.locator("#dense-results article").nth(index)
      for (const key of ["old-jit","new-jit","old-aot","new-aot","ref"]) {
        const ms=expected(run,"4194304",key)
        const text=ms.toLocaleString("en-US",{maximumFractionDigits:ms>1000?1:2})
        assert((await chart.innerText()).includes(text+" ms"))
      }
    }
    await snapshot("dense")
    await page.locator("#dense-size").selectOption("1")
    const delta = 100*(expected("b","1","new-aot")/expected("b","1","old-aot")-1)
    assert((await page.locator("#dense-results article").last().innerText()).includes(
      "AOT "+(delta>0?"+":"")+delta.toFixed(1)+"%"))
    const start = JSON.parse(await page.locator("#data").textContent()).diagnostics.denseStartup
    if(start){
      assert.equal(await page.locator("#dense-results .repeat").count(),2)
      for(const [index,arm] of ["preview-a","preview-b"].entries()){
        const text=await page.locator("#dense-results .repeat").nth(index).innerText()
        for(const engine of ["old-aot","new-aot"]){
          const ns=start[arm][engine].ns
          assert.equal(ns.n,100)
          for(const n of [ns.median,ns.p95]) assert(text.includes((n/1e6).toLocaleString("en-US",{maximumFractionDigits:2})))
        }
      }
      await snapshot("dense-startup")
    }
    await page.locator("#dense-metric").selectOption("peakBytes")
    assert.match(await page.locator("#dense-results").innerText(), /MiB/)
    await page.locator("#dense-results summary").first().click()
    assert.equal(await page.locator("#dense-results article").first().locator("code").count(),5)
    await page.locator("#dense-metric").selectOption("cpuMs")
    assert.match(await page.locator("#dense-results").innerText(), /Process CPU/)
    await page.locator("#dense-size").selectOption("4194304")
    await page.locator("#dense-metric").selectOption("ns")
    await page.locator("#dense-source button").click()
    assert.equal(await engine.inputValue(),"aot")
    assert.match(await page.locator("#detail").innerText(), /Dense/)
    assert.match(await page.locator("#identity").innerText(), /8c23050.*de28bc6/)
  }
  if(await page.locator('[data-page="survey"]').isVisible()){
    await page.locator('[data-page="survey"]').click()
    const s=JSON.parse(await page.locator("#data").textContent()).survey
    const tr=page.locator("#survey-grid tbody tr")
    assert.equal(await tr.count(),s.publicSubset ? 585 : 717)
    assert.equal(await page.locator("#survey-family option").count(),s.publicSubset ? 27 : 28)
    if(s.publicSubset){
      assert.match(await page.locator("#intro").innerText(),/Public subset/)
      assert.equal(await page.locator('#survey-family option[value="taskbench"]').count(),0)
    }
    await page.locator("#survey-filter").selectOption("repeated")
    assert.equal(await tr.count(),s.repeated.length)
    await page.locator("#survey-filter").selectOption("descriptive")
    assert.equal(await tr.count(),s.publicSubset ? 159 : 291)
    await page.locator("#survey-reset").click()
    await page.locator("#survey-family").selectOption("blackframe")
    await page.locator("#survey-search").fill("segments/1/warm-scan/ms")
    assert.equal(await tr.count(),1)
    await tr.first().locator("button").click()
    assert.match(await page.locator("#survey-detail").innerText(),/baseline-a · n = 6/)
    const [download]=await Promise.all([page.waitForEvent("download"),page.locator("#survey-export").click()])
    const content=await fs.readFile(await download.path(),"utf8")
    assert.equal(content.trim().split("\r\n").length,3)
    assert.match(content,/blackframe\/gray8\/segments\/1\/warm-scan\/ms/)
    await download.delete()
    if(s.retest){
      assert.equal(await page.locator("#survey-retest details").count(),4)
      await page.locator("#survey-retest summary").first().click()
      assert.equal(await page.locator("#survey-retest details").first().locator("code").count(),4)
      await page.locator("#survey-retest summary").first().click()
    }
    await snapshot("survey")
    await page.locator("#survey-reset").click()
  }
  const follow=page.locator('[data-page="followup"]')
  if(await follow.isVisible()) {
    await follow.click()
    const paired=JSON.parse(await page.locator("#data").textContent())
    if(paired.repeat) {
      assert.equal(await page.locator("#long-repeat tbody tr").count(),6)
      assert.match(await page.locator("#long-repeat").innerText(),/464 B.*504 B/)
    }
    if(paired.period) {
      const study=paired.period
      assert.equal(await page.locator("#period-case option").count(),study.rows.length)
      const detail=page.locator("#period-detail")
      for(const [i,r] of study.rows.entries()) {
        await page.locator("#period-case").selectOption(String(i))
        assert.equal(await detail.locator("tbody tr").count(),Object.keys(r.changes).length)
        assert((await detail.innerText()).includes(r.unit))
      }
      await page.locator("#period-case").selectOption("0")
      await detail.locator("summary").click()
      assert.equal(await detail.locator("code").count(),Object.keys(study.rows[0].changes).length*4)
      await detail.locator("summary").click()
      const [file]=await Promise.all([page.waitForEvent("download"),page.locator("#period-export").click()])
      const text=await fs.readFile(await file.path(),"utf8")
      assert.equal(text.trim().split("\r\n").length,1+study.rows.reduce((n,r)=>n+2*Object.keys(r.changes).length,0))
      assert(text.includes(study.revisions.baseline)&&text.includes(study.revisions.preview))
      await file.delete()
    }
    await page.evaluate(()=>window.scrollTo(0,0))
    await snapshot("followup")
  }
  await page.locator('[data-page="method"]').click()
  assert.equal(await page.locator("#method details").count(),4)
  await page.locator("#method summary").first().click()
  assert.match(await page.locator("#method").innerText(),/8c23050fee40cbcdc9744336b7badf5eb8dc5639/)
  await page.locator('[data-page="comparison"]').click()
  await page.locator("#reset").click()
  await view.selectOption("Process")
  await page.locator('[data-mode="history"]').click()
  assert.equal(await rows.count(),47)
  await snapshot("change")
  await page.locator('[data-run="b"]').click()
  await engine.selectOption("ref")
  assert.match(await page.locator("#detail").innerText(),/baseline-b\//)
  assert.match(await page.locator("#detail").innerText(),/preview-b\//)
  await page.locator('[data-mode="deploy"]').click()
  assert.equal(await engine.inputValue(),"jit")
  await page.locator('[data-mode="history"]').click()
  await page.setViewportSize({width:390,height:844})
  await snapshot("mobile")
  await rows.first().locator("button").click()
  assert.equal(await page.evaluate(()=>document.activeElement.id),"detail")
  await page.locator("#detail .link").last().click()
  await page.locator("#reset").click()
  assert(await grid.evaluate(e=>e.scrollWidth===e.clientWidth),"Mobile grid requires horizontal scrolling")
  await page.evaluate(()=>window.scrollTo(0,0))
  await snapshot("mobile-top")
  await grid.scrollIntoViewIfNeeded()
  await snapshot("mobile-steady")
  await page.locator('[data-page="families"]').click()
  await page.locator('[data-roll="aot"]').click()
  await page.evaluate(()=>window.scrollTo(0,0))
  await snapshot("mobile-overview")
  for(const box of ["#coverage","#family-grid"]) {
    assert(await page.locator(box).evaluate(e=>e.scrollWidth<=e.clientWidth),box+" mobile width")
  }
  await page.locator("#open-targets").click()
  assert(await page.locator("#targets").isVisible())
  if (await page.locator('[data-page="emission"]').isVisible()) {
    await page.locator('[data-page="emission"]').click()
    await page.evaluate(()=>window.scrollTo(0,0))
    await snapshot("mobile-dense")
    await page.locator("#dense-source summary").click()
    assert(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth))
  }
  if(await page.locator('[data-page="survey"]').isVisible()){
    await page.locator('[data-page="survey"]').click()
    await page.evaluate(()=>window.scrollTo(0,0))
    await snapshot("mobile-survey")
    assert(await page.locator("#survey-grid").evaluate(e=>e.scrollWidth===e.clientWidth))
    await page.locator("#survey-grid button").first().click()
    assert.equal(await page.evaluate(()=>document.activeElement.id),"survey-detail")
  }
  if(await follow.isVisible()){
    await follow.click()
    await page.evaluate(()=>window.scrollTo(0,0))
    await snapshot("mobile-followup")
    if(await page.locator("#period-case").isVisible()){
      await page.locator("#period-detail summary").click()
      assert(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth))
    }
  }
  assert.deepEqual(errors,[])
  assert.deepEqual(network,[])
}

async function main() {
  const [file,screenshots] = process.argv.slice(2)
  assert(file,"Specify the generated HTML scorecard")
  if (screenshots) await fs.mkdir(screenshots,{recursive:true})
  const browser=await chromium.launch(process.env.CHROME ? {executablePath:process.env.CHROME} : {})
  try {
    const page=await browser.newPage({offline:true,viewport:{width:1440,height:960}})
    await check(page,pathToFileURL(path.resolve(file)).toString(),screenshots)
    console.log("PASS offline desktop and mobile, family overview, two baselines, comparison modes, filters, CSV, targets and manifests")
  } finally {
    await browser.close()
  }
}
main().catch(error=>{console.error(error);process.exitCode=1})
