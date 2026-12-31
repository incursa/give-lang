'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { pathToFileURL } = require('node:url');
const { execFileSync } = require('node:child_process');
const { analyze } = require('./model.js');

function fixture() {
    function node(id, worker, readyNs, startNs, endNs, deps = []) {
        return { id, name:'task ' + id, worker, readyNs, startNs, endNs, deps, state:'ok' };
    }
    return { schema:'monad.scheduler.trace.v1', case:'Test only', elapsedNs:10, workers:2,
        nodes:[node(1,0,0,1,4), node(2,1,0,2,5), node(3,0,5,6,8,[1,2]), node(4,0,8,8,9,[3]),
            {id:5, state:'skipped', name:'unused', deps:[1]}] };
}

function check() {
    const t = analyze(fixture());
    assert.deepEqual(t.path,[1,3,4]);
    assert.deepEqual([t.work,t.critical,t.peak,t.potential,t.spareReady,t.skipped],[9,6,2,2,3,1]);
    assert.deepEqual(t.points.map(p=>p.running),[0,1,2,1,0,1,1,0,0]);
    assert.deepEqual(t.points.map(p=>p.available),[2,2,2,1,1,1,1,0,0]);
    const omitted = fixture();
    omitted.nodes[1].readyNs = null;
    assert.equal(analyze(omitted).potential, null);
    omitted.nodes[1].endNs = null;
    assert.equal(analyze(omitted).critical, null);
    assert.equal(analyze(omitted).peak, null);
    const fault = fixture();
    fault.nodes[2].state = 'failed';
    fault.nodes[3] = {id:4,state:'blocked',deps:[3]};
    assert.equal(analyze(fault).skipped,1);
    assert.equal(analyze(fault).critical,5);
    const zero = fixture();
    zero.nodes[0].endNs = 1;
    assert.equal(analyze(zero).peak,1);
    const invalid = (change, re) => {
        const data = fixture();
        change(data);
        assert.throws(() => analyze(data),re);
    };
    invalid(d=>d.nodes[1].worker=0,/Overlapping/);
    invalid(d=>d.nodes[1].worker=2,/Invalid worker/);
    invalid(d=>d.nodes[0].id=3,/Duplicate/);
    invalid(d=>d.nodes[2].deps=[7],/Missing dependency/);
    invalid(d=>d.nodes[4].deps=[5],/cycle/);
    invalid(d=>d.nodes[1].startNs=7,/timestamps/);
    invalid(d=>d.nodes[2].readyNs=4,/precedes/);
    invalid(d=>d.skipped=0,/count/);
    invalid(d=>d.nodes[2].readyNs=Number.MAX_SAFE_INTEGER+1,/integer/);
    const event = {Export:'Pair',Slot:4,Thread:8,Reason:'parallel',Phase:'start',Nanoseconds:3};
    const events = [event,{...event,Phase:'end',Nanoseconds:9}];
    for (const input of [events,{events},{schema:'monadsharp.cpu-a.v1', trace:{events}}]) {
        const model = analyze(input);
        assert.deepEqual([model.peak,model.work,model.critical,model.potential,model.elapsed,model.skipped],
            [1,6,null,null,null,null]);
    }
    const nested = analyze([event, {...event,Slot:5,Nanoseconds:4},
        {...events[1],Slot:5,Nanoseconds:6},events[1]]);
    assert(nested.nested);
    assert.equal(nested.peak,null);
    assert.equal(analyze([event]).peak,null);
    assert.throws(()=>analyze([events[1]]),/Unmatched/);
    console.log('PASS sweep, path, partial observations, impossible traces and CPU events');
}

// Run the page from a file URL in an offline context, with no server.
async function browser(input) {
    const { chromium } = require('playwright');
    const dir = path.resolve('tmp');
    fs.mkdirSync(dir,{recursive:true});
    const filename = path.join(dir,'viewer-test.html');
    const literal = '</script><b>literal text</b>';
    const example = fixture();
    example.case = literal;
    const synthetic = path.join(dir,'viewer-fixture.json');
    fs.writeFileSync(synthetic,JSON.stringify(example));
    execFileSync('python3',[path.join(__dirname,'build.py'),input,synthetic,'-o',filename]);
    const model = analyze(JSON.parse(fs.readFileSync(input,'utf8')));
    const instance = await chromium.launch();
    try {
        const page = await instance.newPage({offline:true,viewport:{width:1380,height:960}});
        page.setDefaultTimeout(5000);
        const errors = [];
        page.on('pageerror',e => errors.push(e.message));
        page.on('request',r => { if (!r.url().startsWith('file:')) errors.push(r.url()); });
        await page.goto(pathToFileURL(filename).href);
        assert.equal(await page.locator('.node').count(),model.nodes.length);
        assert.equal(await page.locator('.node.skipped').count(),model.skipped);
        assert.equal(await page.locator('.taskBar').count(),model.ran.length);
        assert.deepEqual(await page.locator('.node.path').evaluateAll(nodes=>nodes.map(n=>+n.dataset.id)),model.path);
        await page.screenshot({path:path.join(dir,'viewer-test.png'),fullPage:true});
        await page.selectOption('#files','1');
        assert.equal(await page.textContent('#name'),literal);
        await page.click('.node[data-id="5"]');
        assert.match(await page.textContent('#detail'),/skipped/);
        await page.click('#detail .links button');
        assert.equal(await page.inputValue('#tasks'),'1');
        await page.click('#next');
        assert.equal(await page.inputValue('#time'),'2');
        assert.match(await page.textContent('#cursorStats'),/Running 2/);
        await page.click('.taskBar[data-id="3"]');
        assert.equal(await page.inputValue('#tasks'),'3');
        await page.click('#table');
        assert.equal(await page.locator('#graph td button').count(),5);
        await page.click('#diagram');
        await page.setViewportSize({width:390,height:844});
        assert(await page.evaluate(()=>document.body.scrollWidth <= innerWidth));
        const upload = data => page.setInputFiles('#upload',{
            name:'loaded.json',mimeType:'application/json',buffer:Buffer.from(JSON.stringify(data))});
        await upload({bad:true});
        await page.waitForSelector('#alert');
        assert.equal(await page.textContent('#name'),literal);
        const event = {slot:4,phase:'start',reason:'one-worker',thread:1,nanoseconds:0};
        await upload({name:'Flat',events:[event,{...event,phase:'end',nanoseconds:12}]});
        await page.waitForFunction(()=>document.querySelector('#name').textContent==='Flat');
        assert(await page.isDisabled('#diagram'));
        assert.match(await page.textContent('#metrics'),/Critical pathUnknown/);
        assert.match(await page.textContent('#detail'),/one-worker/);
        assert.deepEqual(errors,[]);
        console.log('PASS Chromium offline, embedded evidence, task selection, sweep controls, local upload and mobile width');
    } finally {
        await instance.close();
    }
}

check();
if (process.argv[2]) browser(process.argv[2]).catch(error=>{console.error(error);process.exitCode=1;});
