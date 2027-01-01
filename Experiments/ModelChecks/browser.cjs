// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Run the C# wire fixture in the JS host. No kernel exports are needed.
const assert = require("node:assert/strict");
const fs = require("node:fs");
require("../Text/browser.js");
require("../PlanBrowser/browser.js");

async function check() {
    const doc = JSON.parse(fs.readFileSync(0, "utf8"));
    const wasm = Uint8Array.of(0, 97, 115, 109, 1, 0, 0, 0);
    let calls = 0;
    const run = () => runPlan(doc, wasm, "Probe", [42], { Touch(n) { calls++; return n; } });
    const report = await run();
    assert.equal(report.success, true);
    assert.equal(report.result, 42);
    assert.equal(calls, 1);
    doc.exports[0].plan.steps[1].previous = 1;
    await assert.rejects(run, /Invalid previous/);
    assert.equal(calls, 1);
    const plan = doc.exports[0].plan;
    const touch = plan.steps[1];
    touch.previous = null;
    for (const bad of ["", " \u0085", "\uD800"]) {
        touch.activity.resource = bad;
        await assert.rejects(run, /Invalid resource/);
    }
    assert.equal(calls, 1);
    // Opaque "disk.read" and the group "read" on receiver "disk"
    // are distinct identities, even if their display names coincide.
    touch.activity.resource = "disk.read";
    const grouped = structuredClone(touch);
    Object.assign(grouped.activity, {id: 3, name: "host.Other", resource: "disk", groups: ["read"]});
    grouped.predecessors = [];
    doc.schema = "monad.computation.v2";
    plan.steps.push(grouped);
    plan.roots = [2, 3];
    const scope = new ResourceScope();
    const providers = { Touch: n => n, Other: scope.bind(["read"], n => n) };
    assert.equal((await runPlan(doc, wasm, "Probe", [42], providers)).result, 42);
    const unused = {activity:{id:4,name:"Text",type:"text",form:"constant",inputs:[],guards:[],
        after:[],effect:"pure",resource:null,literal:null,text:""},previous:null};
    plan.steps.push(unused);
    await assert.rejects(runPlan(doc,wasm,"Probe",[42],providers),/schema/);
    doc.schema = "monad.computation.v3";
    const mixed = await runPlan(doc,wasm,"Probe",[42],providers);
    assert.equal(mixed.result,42);
    assert.equal(mixed.events.find(e=>e.id === 4).reason,"unused");
    unused.activity.text="\ud800";
    await assert.rejects(runPlan(doc,wasm,"Probe",[42],providers),/text constant/);
    unused.activity.text="💡";
    grouped.activity.resource = "disk-1";
    await assert.rejects(runPlan(doc, wasm, "Probe", [42], providers), /Invalid resource/);
    console.log("PASS opaque resources, group isolation, invalid labels and predecessor preflight");
}
check().catch(error => { console.error(error); process.exitCode = 1; });
