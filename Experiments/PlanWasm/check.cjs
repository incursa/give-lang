// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Node and .NET 10 build the test artifacts. Only WebAssembly evaluates the slots.
"use strict";
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const { spawnSync } = require("node:child_process");
const root = path.resolve(__dirname, "../..");

function dotnet(args, status = 0) {
    const p = spawnSync("dotnet", args, { cwd: root, encoding: "utf8", timeout: 60000 });
    if (p.error) throw p.error;
    assert.equal(p.status, status, args.join(" ") + "\n" + p.stderr + p.stdout);
    if (status) assert.ok(p.stderr.trim() && !p.stdout);
    return status ? p.stderr : p.stdout;
}

function check(work) {
    if (!process.argv.includes("--no-build"))
        for (const project of ["Library", "PlanWasm"])
            dotnet(["build", "Experiments/" + project, "-c", "Release", "-m:1"]);
    const compiler = "Experiments/Library/bin/Release/net10.0/Monad.Library.dll";
    const emitter = "Experiments/PlanWasm/bin/Release/net10.0/Monad.PlanWasm.dll";
    const source = path.join(work, "plan.json"), output = path.join(work, "app.wasm");
    const build = [emitter, "build", source, output];

    function emit(doc) {
        fs.writeFileSync(source, JSON.stringify(doc));
        dotnet(build);
        const bytes = fs.readFileSync(output);
        dotnet(build);
        assert.deepEqual(fs.readFileSync(output), bytes);
        const module = new WebAssembly.Module(bytes);
        assert.deepEqual(WebAssembly.Module.imports(module), []);
        return new WebAssembly.Instance(module).exports;
    }

    const project = name => JSON.parse(dotnet([compiler, "plan", "Experiments/" + name + ".msproj.json"]));
    const stock = project("Preview/Stock/Rules/Stock");
    const dialogue = project("Dialogue/Rules/Dialogue");
    const shelf = emit(stock);
    assert.deepEqual(Object.keys(shelf), ["Available.7", "Available.8", "Ordered.7", "Ordered.8", "Ordered.10"]);
    assert.equal(shelf["Available.7"](3, 5), 1);
    assert.equal(shelf["Available.8"](3, 9), 12);
    assert.equal(shelf["Ordered.10"](12, 0), 12);
    const talk = emit(dialogue);
    assert.deepEqual(Object.keys(talk), ["Pause.7"]);
    assert.equal(talk["Pause.7"](0, 0), 1);
    assert.deepEqual(Object.keys(emit({ ...dialogue, exports: [dialogue.exports[0]] })), []);

    // Construct a full-size source-independent plan including multi-byte
    // function indices, lengths and both signed LEB128 boundaries.
    const steps = [];
    function step(form, name, inputs, literal = null) {
        const id = steps.length + 1;
        steps.push({ previous: null, activity: { id, form, name, inputs, literal, type: "int",
            effect: "pure", resource: null, guards: [], after: [] } });
    }
    step("argument", "Parameter", [], 0);
    step("argument", "Parameter", [], 1);
    for (const op of ["Add", "Sub", "Mul", "Div", "Mod", "Less"]) step("apply", op, [1, 2]);
    step("apply", "Copy", [1]);
    const values = [-2147483648, -8193, -8192, -65, -64, -1, 0, 1, 63, 64, 8191, 8192, 2147483647];
    while (steps.length < 256) step("constant", "Const", [], values[steps.length % values.length]);
    const doc = { schema: stock.schema, exports: [{ name: "Math", plan: { steps, result: 256, roots: [256] } }] };
    const math = emit(doc);
    assert.equal(Object.keys(math).length, 254);
    for (const { activity: a } of steps.slice(9)) assert.equal(math["Math." + a.id](0, 0), a.literal);
    for (const a of values) for (const b of values) {
        assert.equal(math["Math.3"](a, b), (a + b) | 0);
        assert.equal(math["Math.4"](a, b), (a - b) | 0);
        assert.equal(math["Math.5"](a, b), Math.imul(a, b));
        assert.equal(math["Math.8"](a, b), Number(a < b));
        assert.equal(math["Math.9"](a, b), a);
        if (b === 0) {
            assert.throws(() => math["Math.6"](a, b), WebAssembly.RuntimeError);
            assert.throws(() => math["Math.7"](a, b), WebAssembly.RuntimeError);
        } else {
            assert.equal(math["Math.6"](a, b), (a / b) | 0);
            assert.equal(math["Math.7"](a, b), (a % b) | 0);
        }
    }

    const host = structuredClone(stock);
    const sum = host.exports[0].plan.steps[7].activity;
    assert.equal(sum.name, "Add");
    sum.name = "host.Sum";
    assert.equal(emit(host)["Available.8"], undefined, "pure host call became arithmetic");

    const prior = fs.readFileSync(output);
    function reject(change, reason = /Wasm plan/i, original = dialogue) {
        const invalid = structuredClone(original);
        change(invalid, invalid.exports[0].plan, invalid.exports[1]?.plan);
        fs.writeFileSync(source, JSON.stringify(invalid));
        assert.match(dotnet(build, 1), reason);
        assert.deepEqual(fs.readFileSync(output), prior);
        assert.ok(!fs.readdirSync(work).some(name => name.startsWith(".give-wasm-")));
    }
    reject(d => d.schema = "unknown");
    reject(d => d.exports.push(d.exports[0]));
    reject((_, plan) => plan.steps.find(s => s.previous !== null).previous = null);
    reject((_, plan) => plan.roots = [plan.result]);
    reject((_, plan) => plan.steps[0] = null);
    reject((_, plan) => plan.steps.at(-1).activity.guards = [1]); // text predicate
    reject((_, plan) => plan.steps.find(s => s.activity.name === "Concat").activity.name = "Add");
    reject((_, plan, pause) => pause.steps.at(-1).activity.type = "text");
    reject((_, plan, pause) => pause.steps.at(-1).activity.effect = "read");
    reject((_, plan) => plan.steps[2].activity.name = "FloatAdd", /Wasm.*FloatAdd.*Math\.3.*int, int.*int/, doc);
    reject((_, plan) => plan.steps[2].activity.name = "host.a-b", /Wasm.*host\.a-b.*Math\.3/, doc);
    reject((_, plan) => plan.steps[2].activity.name = "host..Console.Read", /Wasm.*Console\.Read.*Math\.3/, doc);
    for (const change of [
        a => { a.inputs = [1]; },
        a => { a.effect = "read"; },
        a => { a.type = "text"; }
    ]) reject((_, plan) => {
        const a = plan.steps[2].activity, b = plan.steps[3].activity;
        a.name = b.name = "host.Sum";
        change(b);
    }, /Wasm.*host\.Sum.*Math\.4.*slot 3/, doc);
    const claims = {
        schema: "monad.computation.v2", exports: [{name: "Device", plan: {
            roots: [3, 2], result: 3, steps: [steps[0], ...[2, 3].map(id => ({
                previous: null, predecessors: [], activity: {...steps[8].activity, id,
                    name: "host.Put", effect: "ordered", resource: "Device", groups: [id === 2 ? "x" : "y"]}
            }))]
        }}]
    };
    reject(() => {}, /Wasm.*host\.Put.*Device\.3.*slot 2/, claims);
    fs.writeFileSync(source, JSON.stringify(doc));
    const input = fs.readFileSync(source);
    assert.match(dotnet([emitter, "build", source, source], 1), /separate from the plan/);
    assert.deepEqual(fs.readFileSync(source), input);
    dotnet([emitter, "build", source, work], 1);
    assert.ok(!fs.readdirSync(work).some(name => name.startsWith(".give-wasm-")));
    console.log("PASS Stock, Dialogue, 256 slots, 169 signed operand pairs, provider contracts and publication failures");
}

const scratch = path.join(root, "tmp");
fs.mkdirSync(scratch, { recursive: true });
const work = fs.mkdtempSync(path.join(scratch, "plan-wasm-"));
try { check(work); } finally { fs.rmSync(work, { recursive: true, force: true }); }
