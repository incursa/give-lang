// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Compile the fixture afresh. Only the emitted plan and Wasm cross into runPlan.
"use strict";
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const { execFileSync } = require("node:child_process");
require("../Text/browser.js");
require("../PlanBrowser/browser.js");

function build(work) {
    const dotnet = (...args) => execFileSync("dotnet", args, { cwd: __dirname, encoding: "utf8", timeout: 60000 });
    const tool = name => "../" + name + "/bin/Release/net10.0/Monad." + name + ".dll";
    for (const name of ["Library", "PlanWasm"]) dotnet("build", "../" + name, "-c", "Release", "-m:1");
    const raw = dotnet(tool("Library"), "plan", "Groups.msproj.json");
    const input = path.join(work, "plan.json"), output = path.join(work, "groups.wasm");
    fs.writeFileSync(input, raw);
    dotnet(tool("PlanWasm"), "build", input, output);
    return { doc: JSON.parse(raw), bytes: fs.readFileSync(output) };
}

function gate() {
    let enter, release;
    const started = new Promise(resolve => { enter = resolve; });
    const hold = new Promise(resolve => { release = resolve; });
    return { started, release, async call(value) { enter(); await hold; return value; } };
}
const pause = () => new Promise(resolve => setImmediate(resolve));
const identity = n => n;
function bind(scope, { Left = identity, Right = identity, Both = identity, Probe = identity } = {}) {
    return { Left: scope.bind(["left"], Left), Right: scope.bind(["right"], Right),
        Both: scope.bind(["left", "right"], Both), Probe }; // reverse the declared order
}

async function check({ doc, bytes }) {
    assert.equal(doc.schema, "monad.computation.v2");
    const plan = (name, document = doc) => document.exports.find(e => e.name === name).plan;
    const join = plan("Join");
    const grouped = join.steps.filter(s => s.activity.groups);
    assert.deepEqual(grouped.map(s => s.predecessors), [[], [], [2, 3], [4]]);
    assert.ok(grouped.every(s => s.previous === null));
    assert.deepEqual(join.roots, [join.result, 5]);
    for (const s of join.steps.filter(s => !s.activity.groups))
        assert.ok(!("groups" in s.activity) && !("predecessors" in s));
    const add = join.steps.find(s => s.activity.name === "Add").activity;
    const wasm = new WebAssembly.Instance(new WebAssembly.Module(bytes)).exports;
    assert.equal(wasm["Join." + add.id](2147483647, 1), -2147483648);

    const run = (name, n, providers) => runPlan(doc, bytes, name, [n], providers);
    const success = async (pending, result) => {
        const report = await pending;
        assert.deepEqual([report.success, report.result, report.failures], [true, result, []]);
        assert.equal(report.events.at(-1).kind, "drain");
        return report;
    };

    // Disjoint predecessors must start together. Either one alone is insufficient.
    for (const first of [0, 1]) {
        const gates = [gate(), gate()];
        let calls = 0;
        const pending = run("Join", 2147483647, bind(new ResourceScope(), {
            Left: gates[0].call, Right: gates[1].call, Both(n) { calls++; return n; }
        }));
        await Promise.all(gates.map(g => g.started));
        gates[first].release();
        await pause();
        assert.equal(calls, 0);
        gates[1 - first].release();
        const report = await success(pending, -2147483648);
        assert.equal(calls, 2);
        const starts = report.events.filter(e => e.kind === "start" && e.name === "host.Both");
        assert.deepEqual(starts.map(e => e.groups), [["right", "left"], ["right", "left"]]);
    }

    // Across invocations, hold a callback open and record which providers enter.
    for (const owner of ["UseLeft", "UseBoth"]) {
        const shared = new ResourceScope(), hold = gate(), entries = [];
        const active = run(owner, 1, bind(shared, { Left: hold.call, Both: hold.call }));
        await hold.started;
        const record = n => { entries.push(n); return n; };
        const left = run("UseLeft", 2, bind(shared, { Left: record }));
        const right = run("UseRight", 3, bind(shared, { Right: record }));
        await success(run("UseBoth", 4, bind(new ResourceScope())), 4);
        await pause();
        assert.deepEqual(entries, owner === "UseLeft" ? [3] : []);
        hold.release();
        await Promise.all([success(active, 1), success(left, 2), success(right, 3)]);
        assert.deepEqual(entries.sort(), [2, 3]);
    }

    // A pending compound request also has priority on its still-free group.
    // Otherwise a stream of independent right calls could starve it.
    const queue = new ResourceScope(), held = gate(), both = gate(), order = [];
    const first = run("UseLeft", 1, bind(queue, { Left: held.call }));
    await held.started;
    const joint = run("UseBoth", 2, bind(queue, { Both(n) { order.push(n); return both.call(n); } }));
    await pause();
    const tail = run("UseRight", 3, bind(queue, { Right(n) { order.push(n); return n; } }));
    await pause();
    assert.deepEqual(order, []);
    held.release();
    await both.started;
    assert.deepEqual(order, [2]);
    both.release();
    await Promise.all([success(first, 1), success(joint, 2), success(tail, 3)]);
    assert.deepEqual(order, [2, 3]);

    for (const flag of [0, 1]) {
        const calls = [], record = key => n => { calls.push(key); return n; };
        const providers = bind(new ResourceScope(), {
            Left: record("left"), Right: record("right"), Both: record("both"), Probe: record("guard")
        });
        const report = await success(run("Guarded", flag, providers), flag);
        assert.deepEqual(calls, ["left", "guard", ...(flag ? ["both"] : []), "right"]);
        if (!flag) assert.ok(report.events.some(e => e.name === "host.Both" && e.reason === "guard"));
    }
    const scope = new ResourceScope(), calls = [];
    const failed = await run("Guarded", 0, bind(scope, {
        Left() { throw new Error("earlier failure"); },
        Probe(n) { calls.push("guard"); return n; }, Right(n) { calls.push("right"); return n; }
    }));
    assert.deepEqual([failed.success, failed.result, failed.failures.length, calls], [false, null, 1, []]);
    assert.deepEqual(failed.events.filter(e => e.kind === "blocked" && e.reason === "previous").map(e => e.name),
        ["host.Both", "host.Right"]);
    await success(run("UseBoth", 5, bind(scope)), 5);

    let attempts = 0;
    const spy = n => { attempts++; return n; };
    const valid = bind(scope, { Left: spy, Right: spy, Both: spy });
    for (const Both of [spy, scope.bind(["left"], spy), new ResourceScope().bind(["left", "right"], spy)])
        await assert.rejects(run("Join", 1, { ...valid, Both }));
    await assert.rejects(run("Separate", 1, { ...valid, Other: scope.bind(["left"], spy) }));
    await assert.rejects(runPlan(doc, Uint8Array.of(0, 97, 115, 109, 1, 0, 0, 0), "Join", [1], valid));
    const invalid = structuredClone(doc);
    plan("Join", invalid).steps[3].predecessors = [2];
    await assert.rejects(runPlan(invalid, bytes, "Join", [1], valid));
    assert.equal(attempts, 0);
    await success(run("Separate", 6, { ...valid, Other: new ResourceScope().bind(["left"], spy) }), 12);
    assert.equal(attempts, 2);
    console.log("PASS grouped v2 Wasm, joins, receiver isolation, guards, failure and preflight");
}

const scratch = path.resolve(__dirname, "../../tmp");
fs.mkdirSync(scratch, { recursive: true });
const work = fs.mkdtempSync(path.join(scratch, "plan-groups-"));
async function main() {
    const artifacts = build(work);
    const watchdog = setTimeout(() => { throw new Error("Grouped plan did not settle"); }, 15000);
    try { await check(artifacts); } finally { clearTimeout(watchdog); }
}
main().catch(error => {
    console.error(error);
    process.exitCode = 1;
}).finally(() => fs.rmSync(work, { recursive: true, force: true }));
