// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";

// The same fixtures exercise the offline viewer and both browser host environments.
const fs = require("node:fs");
const path = require("node:path");
const assert = require("node:assert/strict");
const { pathToFileURL } = require("node:url");
const { spawnSync } = require("node:child_process");

async function cases(checkFile) {
    const wasm = new Uint8Array([0,97,115,109,1,0,0,0]); // no integer kernels
    const utf8 = new TextEncoder();
    const encode = items => btoa(items.map(item => {
        const bytes = utf8.encode(item);
        const size = new Uint8Array(4);
        new DataView(size.buffer).setUint32(0, bytes.length, true);
        return String.fromCharCode(...size, ...bytes);
    }).join(""));
    const lines = bytes => ({name:"Lines",type:"lines",bytes});
    const text = text => ({name:"Text",type:"text",text});
    const binary = bytes => ({name:"Bytes",type:"bytes",bytes});
    const entry = (name, ...nodes) => ({name, plan:{result:nodes.length, roots:[nodes.length],
        steps:nodes.map((a,i)=>({previous:null,activity:{id:i+1,form:"constant",inputs:[],guards:[],
            after:[],effect:"pure",resource:null,literal:null,...a}}))}});
    const plan = (version,...exports) => ({schema:"monad.computation.v"+version,exports});
    const run = (doc, providers, observe) => globalThis.runPlan(doc,wasm,"Run",[],providers,{observe});
    const equal = (a,b) => JSON.stringify(a) === JSON.stringify(b);
    let accepted = 0, rejected = 0;
    async function good(label, doc, expected) {
        const report = await run(doc);
        if (!report.success || !equal(report.result, expected)) throw Error("Unexpected result: " + label);
        checkFile?.(label,doc,true);
        accepted++;
        return report.result;
    }
    // Bad data in another export must stop the selected provider before even
    // an observer sees work. Also cover unused slots within the chosen body.
    const host = {form:"apply",name:"host.Read",effect:"read",type:"text",inputs:[1]};
    const live = entry("Run",text("ready"),host);
    async function bad(label, doc) {
        let attempts = 0;
        const attempt = () => { attempts++; return "started"; };
        try { await run(doc,{Read:attempt},attempt); }
        catch (e) {
            if (!(e instanceof TypeError) || attempts) throw e;
            checkFile?.(label,doc,false);
            rejected++;
            return;
        }
        throw Error("Accepted invalid plan: " + label);
    }
    const dormant = (node,version=5) => plan(version,live,entry("Unused",node));
    const values = ["", "\uFEFFa", "e\u0301", "💡\0\r\n", "\u202E</script>", ""];
    const sample = lines(encode(values));
    const single = plan(5,entry("Run",sample));
    const returned = await good("sample",single,values);
    returned[1] = "changed";
    if (!equal((await run(single)).result,values)) throw Error("Shared result array");
    const shared = plan(5,entry("Run",sample,
        {form:"apply",name:"host.Touch",type:"lines",inputs:[1]},
        {form:"apply",name:"Copy",type:"lines",inputs:[1],after:[2]}));
    const isolated = await run(shared,{Touch:items=>{ items[0]="changed"; return items; }});
    if (!equal(isolated.result,values)) throw Error("Shared provider argument");
    await good("empty",plan(5,entry("Run",lines(""))),[]);
    await good("one-empty",plan(5,entry("Run",lines("AAAAAA=="))),[""]);
    await good("text",plan(3,entry("Run",text("old"))),"old");
    await good("binary",plan(4,entry("Run",binary("/w=="))),new Uint8Array([255]));
    await good("limit",plan(5,entry("Run",lines(btoa("\0".repeat(65536*4))),
        {form:"apply",name:"Count",type:"int",inputs:[1]})),65536);

    for (const [label,raw] of [
        ["partial","\0\0\0"],["truncated","\x02\0\0\0x"],["unsigned","\xff\xff\xff\xff"],
        ["overlong","\x02\0\0\0\xc0\x80"],["surrogate","\x03\0\0\0\xed\xa0\x80"],
        ["split","\x01\0\0\0\xc2\x01\0\0\0\xa2"],["trailing","\0\0\0\0\0"],
        ["many","\0".repeat(65537*4)],["oversize","\xfd\xff\x0f\0"+"a".repeat(1048576-3)]
    ]) await bad(label,dormant(lines(btoa(raw))));
    await bad("unused-in-body",plan(5,entry("Run",text("ready"),lines(btoa("\x01\0\0\0\xff")),host)));
    await bad("noncanonical",dormant(lines("AAAAAB==")));
    await bad("null",dormant(lines(null)));
    await bad("bad-tail",dormant(lines(btoa(atob(sample.bytes)+"\x01\0\0\0\x80"))));
    await bad("missing",dormant({name:"Lines",type:"lines",literal:0}));
    await bad("mixed",dormant({...sample,text:""}));
    await bad("wrong-type",dormant({...sample,type:"bytes"}));
    for (const v of [1,2,3,4]) await bad("old-tag-"+v,dormant(lines(""),v));
    await bad("empty-upgrade",dormant(binary("")));

    // 1 MiB including four header bytes, two UTF-8 bytes and one raw byte.
    const body = name => entry(name,lines(btoa("\xf9\xff\x0f\0" + "a".repeat(1048576-7))),
        text("é"),binary("AQ=="));
    const full = plan(5,entry("Run",text("")),...Array.from({length:8},(_,i)=>body("Full"+i)));
    await good("full",full,"");
    await bad("document-limit",plan(5,live,...full.exports.slice(1)));
    const overflow = body("Unused");
    overflow.plan.steps[2].activity.bytes = "AQI=";
    await bad("body-limit",plan(5,live,overflow));
    return {accepted,rejected};
}

async function main() {
    require("../Text/browser.js");
    require("./browser.js");
    const dir = fs.mkdtempSync(path.join(require("node:os").tmpdir(),"give-lines-"));
    try {
        const results = await cases((label,doc,valid) => {
            const input = path.join(dir,label+".json"), output = path.join(dir,label+".html");
            fs.writeFileSync(input,JSON.stringify(doc));
            const py = spawnSync(process.env.PYTHON || "python3",
                [path.join(__dirname,"../PlanViewer/build.py"),input,"-o",output]);
            if (py.error) throw py.error;
            assert.equal(py.status,valid?0:2,label+" viewer "+py.stderr);
            assert.equal(fs.existsSync(output),valid);
            if (process.argv.includes("--model")) {
                const cli = path.join(__dirname,"../PlanWasm/bin/Release/net10.0/Monad.PlanWasm.dll");
                const net = spawnSync("dotnet",[cli,"build",input,path.join(dir,label+".wasm")]);
                assert.equal(net.status,valid?0:1,label+" model "+net.stderr);
            }
        });
        console.log("PASS Node and Python",results);
        if (!process.argv.includes("--browser")) return;
        const browser = await require("playwright").chromium.launch({executablePath:process.env.CHROMIUM});
        try {
            const page = await browser.newPage({offline:true});
            const errors = [];
            page.on("pageerror",error=>errors.push(error.message));
            for (const script of ["../Text/browser.js","./browser.js"])
                await page.addScriptTag({path:path.resolve(__dirname,script)});
            assert.deepEqual(await page.evaluate(cases),results);
            for (const [label,count,size] of [["empty",0,0],["one-empty",1,4],["sample",6,50],["limit",65536,262144]]) {
                await page.goto(pathToFileURL(path.join(dir,label+".html")).href);
                if (label === "limit") await page.locator('#in [data-slot="1"]').first().click();
                const summary = await page.locator("#explain").textContent();
                assert(summary.includes(count+" item") && summary.includes(size+" framed bytes"),summary);
                assert(summary.includes((size-count*4)+" UTF-8 payload bytes"),summary);
                assert(summary.length < 200 && !/[\u202E\x00]|script|💡/.test(summary));
            }
            assert.deepEqual(errors,[]);
            console.log("PASS offline Chromium and bounded viewer summaries",results);
        } finally { await browser.close(); }
    } finally { fs.rmSync(dir,{recursive:true,force:true}); }
}
main().catch(error=>{console.error(error);process.exitCode=1;});
