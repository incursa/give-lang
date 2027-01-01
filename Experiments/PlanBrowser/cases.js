// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Same tests in Node and an offline browser page. Gates create happens-before
// assertions without using elapsed time to infer whether providers overlap.
(() => {
    "use strict";
    function assert(ok, label) {
        if (!ok) throw new Error(label);
    }
    function same(actual, expected, label) {
        assert(JSON.stringify(actual) === JSON.stringify(expected), label + ": " + JSON.stringify(actual));
    }
    async function rejects(promise, pattern) {
        try { await promise; }
        catch (error) {
            assert(pattern.test(error.message), "Unexpected error: " + error.message);
            return;
        }
        throw new Error("Expected rejection " + pattern);
    }
    function signal() {
        let resolve, reject;
        const promise = new Promise((ok, fail) => { resolve = ok; reject = fail; });
        return { promise, resolve, reject };
    }
    function gate() {
        const started = signal(), done = signal();
        return {
            started: started.promise, release: done.resolve, fail: done.reject,
            call(value) { started.resolve(value); return done.promise; }
        };
    }
    function completed(report, value) {
        same([report.success, report.result, report.failures], [true, value, []], "success");
    }
    const kinds = (report, name) => report.events.filter(e => e.name === name && e.kind !== "drain")
        .map(e => e.reason ? e.kind + "/" + e.reason : e.kind);

    // These hand plans only call providers. An empty import-free Wasm module
    // is sufficient, just as for a compiler export without any integer kernels.
    function grouped(steps, roots, result = 1) {
        const argument = { id: 1, form: "argument", name: "Parameter", type: "int", inputs: [], guards: [],
            after: [], effect: "pure", resource: null, literal: 0 };
        const plan = { steps: [{ activity: argument, previous: null }, ...steps], result, roots };
        return { document: { schema: "monad.computation.v2", exports: [{ name: "Use", plan }] },
            bytes: [0, 97, 115, 109, 1, 0, 0, 0] };
    }
    function claim(id, name, groups, predecessors = [], guards = [], resource = "pair") {
        const activity = { id, form: "apply", name: "host." + name, type: "int", inputs: [1], guards,
            after: [], effect: "ordered", resource, literal: null, groups };
        return { activity, previous: null, predecessors };
    }

    async function groupCases(run) {
        const scope = new ResourceScope(), second = new ResourceScope();
        const call = (groups, fn, receiver = scope, options) =>
            run(grouped([claim(2, "Next", groups)], [2], 2), "Use", [4],
                { Next: receiver.bind(groups, fn) }, options);

        // Earlier overlapping waiters have priority. Independent groups and
        // separate receivers can proceed while an all-of request is waiting.
        const first = gate(), together = gate(), started = [];
        const observe = e => { if (e.kind === "start" && e.groups) started.push(e.groups.join("+")); };
        const held = call(["a"], first.call, scope, { observe });
        await first.started;
        const compound = call(["b", "a"], together.call, scope, { observe });
        const later = call(["b"], n => n, scope, { observe });
        completed(await call(["c"], n => n, scope, { observe }), 4);
        completed(await call(["a"], n => n, second), 4);
        same(started, ["a", "c"], "conflicting FIFO with disjoint bypass");
        first.fail(new Error("release a"));
        await together.started;
        same(started, ["a", "c", "b+a"], "atomic acquisition after failure");
        together.release(6);
        completed(await compound, 6);
        completed(await later, 4);
        same(started, ["a", "c", "b+a", "b"], "all groups held to settlement");
        same((await held).failures, [{ id: 2, error: "release a" }], "failed receiver releases");
        assert(!(await call(["a"], () => { throw new Error("sync fault"); })).success, "sync failure");
        assert(!(await call(["a"], () => "wrong")).success, "bad response");
        completed(await call(["a"], n => n), 4);

        const probe = { activity: { id: 4, name: "host.Guard", form: "apply", type: "int", inputs: [1],
            effect: "read", resource: null, literal: null, guards: [], after: [] }, previous: null };
        const join = grouped([
            claim(2, "Left", ["l"]), claim(3, "Right", ["r"]), probe,
            claim(5, "Both", ["r", "l"], [2, 3], [4]), claim(6, "Last", ["l", "r"], [5])
        ], [1, 6]);
        for (const mode of ["take", "skip", "fail"]) {
            const left = gate(), right = gate(), settled = signal(), log = [];
            const names = ["l", "r"];
            const both = scope.bind(names, n => { log.push("both"); return n; });
            names.pop();
            const report = run(join, "Use", [1], {
                Left: scope.bind(["l"], left.call), Right: scope.bind(["r"], right.call), Both: both,
                Guard() { log.push("guard"); return mode === "take" ? 1 : 0; },
                Last: scope.bind(["l", "r"], n => { log.push("last"); return n; })
            }, { observe(e) {
                if (e.id === 2 && ["failed", "ok"].includes(e.kind)) settled.resolve();
                if (e.id === 5 && e.kind === "blocked") log.push("blocked");
            } });
            await Promise.all([left.started, right.started]);
            if (mode === "fail") left.fail(new Error("left failed"));
            else left.release(1);
            await settled.promise;
            same(log, [], "wait for both predecessors before guard");
            right.release(2);
            const outcome = await report;
            const end = outcome.events.find(e => e.id === 5);
            assert(end.index > outcome.events.find(e => e.id === 3 && e.kind === "ok").index, "join even on failure");
            same(end.groups, ["r", "l"], "declared group order in trace");
            assert(Object.isFrozen(end.groups), "frozen group names");
            if (mode === "fail") {
                assert(!outcome.success && end.dependency === 2, "failed predecessor identity");
                same(log, ["blocked"], "guard suppressed after failed predecessor");
                same(kinds(outcome, "host.Last"), ["blocked/previous"], "failed chain forwarded");
            } else {
                completed(outcome, 1);
                same(log, mode === "take" ? ["guard", "both", "last"] : ["guard", "last"], "guard decision");
                if (mode === "skip") same(kinds(outcome, "host.Both"), ["skipped/guard"], "skipped all-of");
            }
        }

        let attempts = 0;
        const fn = () => ++attempts;
        const owners = grouped([claim(2, "Left", ["x"]), claim(3, "Right", ["x"], [], [], "another")], [1, 2, 3]);
        const x = scope.bind(["x"], fn);
        await rejects(run(owners, "Use", [1], { Left: x, Right: x }), /scope alias/);
        const bindings = { Left: scope.bind(["l"], fn), Right: scope.bind(["r"], fn),
            Guard: fn, Both: scope.bind(["l", "r"], fn), Last: scope.bind(["l", "r"], fn) };
        for (const [last, error] of [[fn, /scope binding/], [second.bind(["l", "r"], fn), /scope/],
            [scope.bind(["l"], fn), /groups/], [scope.bind(["l", "r", "s"], fn), /groups/], [{}, /provider/]])
            await rejects(run(join, "Use", [1], { ...bindings, Last: last }), error);

        for (const [mutate, error] of [
            [(d, p) => { d.schema = "monad.computation.v1"; }, /schema/],
            [(d, p) => { p.roots.push(6); }, /roots/],
            [(d, p) => { p.steps[4].predecessors.reverse(); }, /predecessors/],
            [(d, p) => { p.steps[4].predecessors.pop(); }, /predecessors/],
            [(d, p) => { p.steps[5].predecessors.push(5); }, /predecessors/],
            [(d, p) => { p.steps[4].previous = 2; }, /predecessors/],
            [(d, p) => { delete p.steps[1].predecessors; }, /group fields/],
            [(d, p) => { p.steps[3].activity.groups = ["l"]; p.steps[3].predecessors = []; }, /group fields/],
            [(d, p) => { delete p.steps[2].predecessors; delete p.steps[2].activity.groups; }, /Mixed/],
            [(d, p) => { p.steps[4].activity.groups = ["l", "l"]; }, /group/]
        ]) {
            const invalid = structuredClone(join);
            mutate(invalid.document, invalid.document.exports[0].plan);
            await rejects(run(invalid, "Use", [1], bindings), error);
        }
        for (const invalid of [null, [], ["a", "a"], ["1"], ["λ"], ["x".repeat(201)],
            Array.from({ length: 17 }, (_, i) => "g" + i)])
            await rejects(Promise.resolve().then(() => scope.bind(invalid, fn)), /group/);
        await rejects(Promise.resolve().then(() => scope.bind.call({}, ["x"], fn)), /ResourceScope/);
        same(attempts, 0, "invalid grouped bindings cannot run any provider");
        completed(await run(owners, "Use", [1], { Left: x, Right: second.bind(["x"], fn) }), 1);
        same(attempts, 2, "distinct resources and distinct scopes");
    }

    async function textCases(words, run) {
        const writes = [];
        const terminal = { WriteLine: s => writes.push(s) };
        const text = await run(words, "Words", [], terminal);
        completed(text, "");
        same(writes, ["💡e\u0301\0"], "text operand");
        same(text.events.filter(e=>e.id===2).map(e=>e.reason), ["unused"], "undemanded text");
        const failure = await run(words, "Words", [], { WriteLine: () => { throw Error("closed"); } });
        same(failure.failures, [{id:3,error:"closed"}], "terminal failure");
        same(failure.events.find(e=>e.id===4).reason, "after", "text after failure");
        for (const [edit, why] of [
            [(a,d) => { d.schema="monad.computation.v1"; }, /schema/],
            [a => { a.text="\ud800"; }, /text constant/],
            [a => { a.text=null; }, /text constant/],
            [a => { delete a.text; }, /text constant/],
            [a => { a.literal=1; }, /text constant/],
            [a => { a.inputs=[1]; }, /text constant/],
            [a => { a.text="💡".repeat(262144); }, /UTF-8 byte limit/]
        ]) {
            const bad = structuredClone(words);
            edit(bad.document.exports[0].plan.steps[1].activity,bad.document);
            await rejects(run(bad,"Words",[],terminal),why);
        }
        same(writes.length,1,"bad text rejected before effects");
    }

    async function suite({ stock, dialogue, checks, words }) {
        let runs = 0;
        async function run(pkg, name, args, providers, options) {
            const report = await runPlan(pkg.document, Uint8Array.from(pkg.bytes), name, args, providers, options);
            const n = pkg.document.exports.find(e => e.name === name).plan.steps.length;
            assert(report.events.at(-1).kind === "drain" && report.events.at(-1).success === report.success, name + " drain");
            assert(report.events.every((e, i) => e.index === i), name + " event index");
            for (let id = 1; id <= n; id++) {
                const states = report.events.filter(e => e.id === id && e.kind !== "drain").map(e => e.kind).join(",");
                assert(["start,ok", "start,failed", "blocked", "skipped"].includes(states), name + " #" + id + " " + states);
            }
            runs++;
            return report;
        }

        await textCases(words, run);
        const stockArgs = ["shelf", "basket", "overflow"];
        const counts = { shelf: gate(), basket: gate(), overflow: gate() };
        const reads = [];
        const pending = run(stock, "Available", stockArgs, { ReadCount(key) {
            reads.push(key);
            return counts[key].call();
        } });
        await Promise.all([counts.shelf.started, counts.basket.started]);
        same([...reads].sort(), ["basket", "shelf"], "parallel inputs");
        counts.basket.release(9);
        counts.shelf.release(8);
        await counts.overflow.started;
        counts.overflow.release(5);
        completed(await pending, 13);
        const enough = await run(stock, "Available", stockArgs, { ReadCount(key) {
            if (key === "overflow") throw new Error("unselected");
            return 8;
        } });
        completed(enough, 8);
        assert(kinds(enough, "host.ReadCount").includes("skipped/unused"), "overflow unused");

        const serial = [];
        const serialRun = await run(stock, "Ordered", stockArgs, { async ReadCount(key) {
            serial.push("start " + key);
            await Promise.resolve();
            serial.push("end " + key);
            return 8;
        } });
        completed(serialRun, 8);
        same(serial, stockArgs.flatMap(x => ["start " + x, "end " + x]), "serial read order");
        const failedSerial = await run(stock, "Ordered", stockArgs, { ReadCount() { throw new Error("empty"); } });
        same(kinds(failedSerial, "host.ReadCount"), ["start", "failed", "blocked/after", "blocked/after"], "serial failure");

        const welcome = gate(), terminal = [gate(), gate(), gate(), gate(), gate()];
        const transcript = [], events = [];
        function terminalCall(op, arg) {
            const wait = terminal[transcript.length];
            transcript.push([op, arg]);
            return wait.call(arg);
        }
        const conversation = run(dialogue, "Meet", ["Name?", "City?", "stdin", "en", " from "], {
            Greeting: welcome.call, ReadLine: s => terminalCall("read", s), WriteLine: s => terminalCall("write", s)
        }, { observe: e => events.push(e) });
        same(await Promise.all([welcome.started, terminal[0].started]), ["en", "Name?"], "independent greeting");
        for (const [i, answer] of [1, "Zoë", 1, "東京"].entries()) {
            await terminal[i].started;
            same(transcript.length, i + 1, "terminal gate");
            terminal[i].release(answer);
        }
        welcome.release("Hello 🌏 ");
        const message = "Hello 🌏 Zoë from 東京";
        await terminal[4].started;
        same(transcript, [["write", "Name?"], ["read", "stdin"], ["write", "City?"], ["read", "stdin"],
            ["write", message]], "dialogue");
        assert(!events.some(e => e.kind === "drain"), "final display still outstanding");
        terminal[4].release(1);
        const meet = await conversation;
        completed(meet, message);
        same(events, meet.events, "live trace");
        same(events.filter(e => e.resource === "terminal").map(e => e.kind), Array(5).fill(["start", "ok"]).flat(),
            "terminal chain");

        const writes = [];
        const pause = await run(dialogue, "Pause", ["Enter", "stdin", "Ready"], {
            WriteLine: text => writes.push(text), ReadLine: async () => { throw new Error("EOF"); }
        });
        same(writes, ["Enter"], "EOF blocks confirmation");
        same([pause.success, pause.result, pause.failures.map(f => f.error)], [false, null, ["EOF"]], "unused ordered read");
        same(kinds(pause, "host.WriteLine"), ["start", "ok", "blocked/previous"], "EOF propagation");

        for (const flag of [0, 1]) {
            const calls = [], first = gate();
            const branch = run(checks, "Branch", [flag], {
                Put(n) { calls.push("put" + n); return n === 1 ? first.call(n) : n; },
                Probe(n) { calls.push("probe" + n); return n; }
            });
            await first.started;
            same(calls, ["put1"], "previous gates even the guard");
            first.release(1);
            const report = await branch;
            completed(report, flag);
            same(calls, flag ? ["put1", "probe1", "probe2", "put2", "put3"] : ["put1", "probe0", "put3"], "branch");
            if (!flag) same(kinds(report, "host.Put"), ["start", "ok", "skipped/guard", "start", "ok"], "skip forwards");
        }
        const stopped = await run(checks, "Branch", [0], {
            Put() { throw new Error("write failed"); }, Probe() { throw new Error("guard ran"); }
        });
        same(kinds(stopped, "host.Put"), ["start", "failed", "blocked/previous", "blocked/previous"], "fault crosses guard");
        same(kinds(stopped, "host.Probe"), ["skipped/unused", "skipped/unused"], "guard not demanded");
        same(stopped.failures.map(f => f.error), ["write failed"], "single cause");

        const put = gate(), audit = gate(), probe = gate(), failure = signal(), live = [];
        const split = run(checks, "Split", [6], { Put: put.call, Audit: audit.call, Probe: probe.call }, {
            observe(e) { live.push(e); if (e.kind === "failed") failure.resolve(); }
        });
        same(await Promise.all([put.started, audit.started, probe.started]), [6, 6, 6], "independent roots");
        audit.fail(new Error("audit"));
        await failure.promise;
        assert(!live.some(e => e.kind === "drain"), "wait for admitted peers");
        put.fail(new Error("ledger"));
        probe.release(7);
        const fault = await split;
        same(fault.failures.map(f => f.error), ["ledger", "audit"], "failures by id");
        same(fault.events.filter(e => e.kind === "failed").map(e => e.error), ["audit", "ledger"], "physical failures");
        same([fault.success, fault.result], [false, null], "failed root suppresses return");

        let calls = 0;
        const shared = { Probe(n) { calls++; return n; } };
        const both = await Promise.all([1, 2147483647].map(n => run(checks, "Shared", [n], shared)));
        completed(both[0], 2);
        completed(both[1], -2);
        same(calls, 2, "memoize per invocation");
        completed(await run(checks, "Divide", [-2147483648, -1]), -2147483648);
        completed(await run(checks, "Remainder", [-2147483648, -1]), 0);
        const trap = await run(checks, "Divide", [1, 0]);
        assert(!trap.success && trap.failures.length === 1, "Wasm divide trap");
        completed(await run(checks, "Pick", [0, "01"]), 7);
        completed(await run(checks, "Pick", [1, "-8"]), -8);
        assert(!(await run(checks, "Pick", [1, "01"])).success, "strict parse");

        const original = Uint8Array.of(3);
        let returned;
        const mutable = run(checks, "Buffers", [original, 7], {
            Edit(bytes, n) { bytes[0] = n; returned = bytes; return bytes; }
        }, { observe(e) { if (e.name === "host.Edit" && e.kind === "ok") returned[0] = 42; } });
        original[0] = 9;
        completed(await mutable, Uint8Array.of(3, 7));
        same(original[0], 9, "argument isolation");

        const badType = await run(checks, "Shared", [3], { Probe: () => "3" });
        same(kinds(badType, "Add"), ["blocked/input"], "mistyped callback");
        same(badType.failures.map(f => f.error), ["Invalid int at host.Probe"], "callback validation");

        const afterObserver = [];
        await rejects(run(dialogue, "Pause", ["Enter", "stdin", "Ready"], {
            WriteLine: s => afterObserver.push(s), ReadLine: () => ""
        }, { observe() { throw new Error("observer stopped"); } }), /observer stopped/);
        same(afterObserver, ["Enter", "Ready"], "observer error deferred until drain");

        const held = structuredClone(checks);
        const recorded = [];
        const functions = { Put: n => recorded.push(n), Probe: n => n };
        const snapshot = run(held, "Branch", [1], functions);
        functions.Put = () => { throw new Error("rebound"); };
        held.document.exports.find(e => e.name === "Branch").plan.roots.pop();
        completed(await snapshot, 1);
        same(recorded, [1, 2, 3], "invocation snapshots plan and providers");

        let attempts = 0;
        const providers = { Probe: x => x, Put() { attempts++; return 1; } };
        for (const [mutate, pattern] of [
            [p => { p.roots.pop(); }, /roots/],
            [p => { p.steps.at(-1).previous = null; }, /previous/],
            [p => { p.steps.at(-1).activity.inputs = [p.steps.find(s => s.activity.guards.length).activity.id]; }, /operand/]
        ]) {
            const invalid = structuredClone(checks);
            mutate(invalid.document.exports.find(e => e.name === "Branch").plan);
            await rejects(run(invalid, "Branch", [1], providers), pattern);
        }
        await rejects(run(checks, "Branch", [0], { Put: providers.Put }), /provider Probe/);
        await rejects(run({ ...checks, bytes: [0,97,115,109,1,0,0,0] }, "Branch", [1], providers), /Wasm export/);
        await rejects(run(checks, "Branch", [2147483648], providers), /Invalid int/);
        await rejects(run(checks, "Pick", [0, "\ud800"]), /Invalid text/);
        same(attempts, 0, "reject before effects");
        await groupCases(run);
        const mixed = structuredClone(dialogue);
        mixed.document.schema = "monad.computation.v2";
        await rejects(run(mixed, "Pause", ["Enter", "stdin", "Ready"], {}), /schema/);
        mixed.document.exports.push(grouped([claim(2, "Left", ["left"])], [2], 2).document.exports[0]);
        completed(await run(mixed, "Pause", ["Enter", "stdin", "Ready"],
            { ReadLine: () => "", WriteLine: () => 1 }), 1);
        return runs + " executions plus observer and binding rejection checks passed";
    }

    globalThis.checkPlans = async function checkPlans(data) {
        let timer;
        const timeout = new Promise((_, reject) => {
            timer = setTimeout(() => reject(new Error("Timed out waiting for provider gates")), 10000);
        });
        try { return await Promise.race([suite(data), timeout]); }
        finally { clearTimeout(timer); }
    };
})();
