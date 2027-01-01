// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const { spawnSync } = require("node:child_process");
require("../Text/browser.js");
require("../PlanBrowser/browser.js");
require("./text.js");
require("./console.js");
const out = process.argv[2];
const load = name => fs.readFileSync(path.join(out, name));
const data = require("./unicode17.json");
const text = giveConsoleText(data);
for (const [s, parts, cells] of require("./vectors.json")) {
    assert.equal(text.GraphemeCount(s), parts.length);
    parts.forEach((part,i) => assert.equal(text.GraphemeAt(s,i), part));
    assert.throws(() => text.GraphemeAt(s,parts.length), RangeError);
    if (cells === null) assert.throws(() => text.DisplayWidth(s));
    else assert.equal(text.DisplayWidth(s), cells);
}
if (process.versions.unicode === "17.0") {
    const segmenter = new Intl.Segmenter("en", {granularity:"grapheme"});
    let seed = 71;
    const pick = n => (seed = Math.imul(seed, 1664525) + 1013904223 >>> 0) % n;
    const group = Array.from("🇦🇧a‍⚕️👍🏽👩क््षि각\r\n\u0600́");
    for (let i = 0; i < 5000; ++i) {
        const s = Array.from({length:12}, () => pick(5) ? group[pick(group.length)] :
            String.fromCodePoint(data[2 * pick(data.length / 2)])).join("");
        const expected = Array.from(segmenter.segment(s), x => x.segment);
        assert.equal(text.GraphemeCount(s), expected.length, s);
        expected.forEach((part,j) => assert.equal(text.GraphemeAt(s,j), part, s));
    }
    console.log("PASS 5,000 seeded Unicode 17 segmentation comparisons");
}
const entry = name => JSON.parse(load(name + ".json"));
const run = (name, host, args, app = entry(name)) =>
    GiveConsole.run(app, load(name + ".wasm"), data, host, args);
const chunks = data => {
    const queue = [...data].map(b => Uint8Array.of(b));
    return () => queue.shift() ?? null;
};
function wasi(name, input, status, expected) {
    const proc = spawnSync(process.execPath, ["--no-warnings", path.join(__dirname, "wasi.cjs"),
        path.join(out,name+".json"),path.join(out,name+".wasm")], {input, timeout: 10000});
    assert.equal(proc.status, status, String(proc.stderr));
    assert.equal(String(proc.stderr), "");
    assert.equal(String(proc.stdout), expected);
}
async function check() {
    const spans = [];
    const element = { ownerDocument: {createElement(tag) {
        assert.equal(tag,"span");
        return {style:{}};
    }}, appendChild(span) { spans.push(span); }};
    const host = GiveConsole.browser(element, chunks(Buffer.from("🙂<b>\n")), {interactive:true});
    assert.equal((await run("Details",host)).result, 0);
    assert.equal(spans.map(s => s.textContent).join(""), "true\ntrue\ntrue\n42\n👩🏽‍💻\n128578\n<b>\n");
    assert.equal(spans[3].style.fontWeight, "bold");
    assert.ok(spans[3].style.backgroundColor);
    assert.equal(spans[3].style.textDecoration, "underline");
    assert.deepEqual(spans[4].style, {});
    assert.equal(spans.at(-1).innerHTML, undefined);
    let log = "";
    const write = async s => { await Promise.resolve(); log += s; };
    const read = chunks(Buffer.from("👩‍💻é\r\n"));
    const result = await run("Welcome", {write, read() {assert.equal(log, "Name? "); return read();}});
    assert.equal(result.result, 0);
    assert.equal(log, "Name? 👩‍💻é\nCharacters: 2\nCells: 3\n");
    wasi("Welcome", "👩‍💻é\r\n", 0, log);
    wasi("Welcome", "", 1, "Name? No input\n");
    wasi("Details", "🙂x\n", 0, "false\nfalse\nfalse\n42\n👩🏽‍💻\n128578\nx\n");
    wasi("Welcome", "a".repeat(70000), 0, "Name? " + "a".repeat(70000) + "\nCharacters: 70000\nCells: 70000\n");
    log = "";
    assert.equal((await run("Legacy", {write}, ["old"])).result, 3);
    assert.equal(log, "old\n");
    for (const data of [[255],[240,159],[27,91,50,74],[192,128]]) {
        log = "";
        const failed = await run("Welcome",{write,read:chunks(data)});
        assert.equal(failed.success,false);
        assert.equal(log,"Name? ");
    }
    log = "";
    assert.equal((await run("Measure", {}, ["A界"])).result, 3);
    await assert.rejects(run("Welcome",{}));
    await assert.rejects(run("Welcome",{write}));
    for (const mutation of [{groups:["a"]},{resource:"stdin"},{effect:"read"},{type:"bool"},
        {name:"host.Forged.Console.WriteLineStyled"},{inputs:[]}]) {
        const app = entry("Welcome");
        const steps = app.bodies[0].exports[0].plan.steps;
        Object.assign(steps.findLast(s => s.activity.name.endsWith(".WriteLineStyled")).activity, mutation);
        await assert.rejects(run("Welcome",{write,read:chunks([])},[],app));
    }
    assert.equal(log, "");
    const badStyle = entry("Welcome");
    badStyle.bodies[0].exports[0].plan.steps[1].activity.text = "foreground";
    const bad = await run("Welcome",{write,read:()=>{throw Error("Read past invalid style");}},[],badStyle);
    assert.equal(bad.success, false);
    assert.equal(bad.failures.length, 1);
    assert.match(bad.failures[0].error,/style/);
    assert.equal(log, "");
    console.log("PASS shared vectors, Wasm, DOM spans, actual WASI stdin/stdout, denied and forged contracts");
}
check().catch(error => { console.error(error); process.exitCode=1; });
