(() => {
    "use strict";
    const left = 123456789, right = 987654321;
    const long = 8_000_000, sizes = [0, 1, 1000, 100_000, 1_000_000, long];
    const modes = ["inline", "workers", "auto", "worker1"];
    const threshold = 100_000;

    function check(ok, reason) {
        if (!ok) throw new Error(reason);
    }
    function reference(seed, rounds) {
        let x = seed;
        for (let i = 0; i < rounds; ++i) {
            x ^= x << 13;
            x ^= x >>> 17;
            x ^= x << 5;
        }
        return x | 0;
    }

    // One outstanding message per worker, including with a width-one pool.
    // The sender chains the next job after completion so results cannot cross.
    function endpoint(worker) {
        let reply, fail, error, tail = Promise.resolve();
        const message = value => reply(value);
        function abort(reason) {
            error = reason;
            fail?.(reason);
        }
        if (worker.on) {
            worker.on("message", message);
            worker.on("error", abort);
            worker.on("exit", code => abort(new Error("Worker exited " + code)));
        } else {
            worker.onmessage = e => message(e.data);
            worker.onerror = e => abort(new Error(e.message));
        }
        return request => {
            tail = tail.then(() => new Promise((resolve, reject) => {
                if (error) return reject(error);
                reply = resolve;
                fail = reject;
                worker.postMessage(request);
            }));
            return tail;
        };
    }

    const median = values => [...values].sort((a, b) => a - b)[values.length >> 1];
    function width(mode, rounds) {
        if (mode === "inline" || (mode === "auto" && rounds < threshold)) return 0;
        return mode === "worker1" ? 1 : 2;
    }
    function expected(rounds) {
        const a = reference(left, rounds), b = reference(right, rounds);
        return { left: a >>> 0, right: b >>> 0, pair: (a + b) >>> 0 };
    }

    async function benchmark(input, spawn, { one, checkOnly = false } = {}) {
        const { doc, wasm } = input;
        const bytes = Uint8Array.from(wasm);
        const pair = doc.exports.find(e => e.name === "Pair").plan;
        const join = pair.steps[pair.result - 1].activity;
        check(join.name === "Add" && join.inputs.every(id => pair.steps[id - 1].activity.name === "host.Spin"),
            "Expected two independent Spin calls and a Wasm Add");
        if (one) check(["raw", "pair", "request"].includes(one.path) && modes.includes(one.mode), "Unknown case");
        const workerCount = one ? width(one.mode, long) : 2;
        const workers = [];
        try {
            const setup = performance.now();
            const module = new WebAssembly.Module(spinBytes);
            const { spin } = new WebAssembly.Instance(module).exports;
            const add = new WebAssembly.Instance(new WebAssembly.Module(bytes)).exports["Pair." + pair.result];
            check(typeof add === "function", "Missing PlanWasm join");
            for (let i = 0; i < workerCount; ++i) workers.push(spawn());
            const slots = workers.map(endpoint);
            await Promise.all(slots.map(async slot => check((await slot({ module })).ready, "Worker startup")));
            const setupMs = performance.now() - setup;

            // Only the raw comparator fans out explicitly. For both plan paths
            // runPlan supplies all demand, joining and branch decisions.
            function makeCase(path, mode, rounds, probe = null, counters = null) {
                let next = 0;
                function Spin(seed, n) {
                    check(n >= 0 && n === rounds, "Unexpected round count");
                    const count = width(mode, n);
                    if (counters) counters.kernelCalls++;
                    if (!count) return spin(seed, n);
                    if (counters) counters.dispatched++;
                    const id = next++ % count;
                    const pending = slots[id]({ seed, rounds: n, probe: !!probe });
                    if (!probe) return pending;
                    return pending.then(({ result, ...detail }) => {
                        probe.jobs.push({ id, seed, ...detail });
                        return result;
                    });
                }
                if (path === "raw") {
                    if (!width(mode, rounds)) return () => {
                        if (counters) counters.kernelCalls += 2;
                        return add(spin(left, rounds), spin(right, rounds));
                    };
                    return async () => {
                        const [a, b] = await Promise.all([Spin(left, rounds), Spin(right, rounds)]);
                        return add(a, b);
                    };
                }
                const request = path !== "pair";
                const providers = { Spin };
                const args = request ? [String(left), path === "single" ? "invalid" : String(right),
                    String(rounds), path === "single" ? 0 : 1] : [left, right, rounds];
                return async () => {
                    const report = await runPlan(doc, bytes, request ? "Request" : "Pair", args, providers);
                    if (!report.success) throw new Error(JSON.stringify(report.failures));
                    if (probe) probe.events = report.events;
                    if (request) check(String(Number(report.result)) === report.result, "Noncanonical text");
                    return request ? Number(report.result) : report.result;
                };
            }

            function batch(path, mode, rounds, reps, target, counters = null) {
                const run = makeCase(path, mode, rounds, null, counters);
                const direct = path === "raw" && !width(mode, rounds);
                return async () => {
                    let result;
                    const start = performance.now();
                    for (let i = 0; i < reps; ++i) {
                        result = direct ? run() : await run();
                        check(result === (target | 0), "Incorrect sum");
                    }
                    return { elapsed: performance.now() - start, result: result >>> 0 };
                };
            }

            // One cold-process payload for Benchmarks/Harness. Avoid running
            // another 16M oracle iterations inside the measured process.
            if (one) {
                const reps = 5, target = 2918781402;
                const counters = { kernelCalls: 0, dispatched: 0 };
                const { elapsed, result } = await batch(one.path, one.mode, long, reps, target, counters)();
                check(counters.kernelCalls === 2 * reps && counters.dispatched === (workerCount ? 2 * reps : 0),
                    "Wrong number of calls");
                return { ...one, rounds: long, pair: result, reps, metrics: { setupMs, elapsedMs: elapsed,
                    workers: workerCount, ...counters } };
            }

            const oracle = Object.fromEntries(sizes.map(n => [n, expected(n)]));
            check(JSON.stringify(oracle[long]) === '{"left":2190678960,"right":728102442,"pair":2918781402}', "8M oracle");
            for (const n of sizes) {
                for (const seed of [left, right, -1, 0, -2147483648]) {
                    const target = reference(seed, n);
                    check(spin(seed, n) === target, "Inline kernel mismatch");
                    for (const slot of slots)
                        check(await slot({ seed, rounds: n }) === target, "Worker kernel mismatch");
                }
            }
            const probes = [];
            for (const [path, mode, rounds] of [
                ["pair", "inline", 1], ["request", "auto", 1], ["single", "workers", 1000],
                ["request", "worker1", long], ["request", "auto", long],
                ["request", "auto", long], ["request", "auto", long]
            ]) {
                const probe = { path, mode, rounds, jobs: [] };
                const run = makeCase(path, mode, rounds, probe);
                const start = performance.now();
                const result = await run();
                probe.elapsedMs = performance.now() - start;
                const { jobs, events } = probe;
                probe.starts = events.filter(e => e.kind === "start").length;
                probe.skips = events.filter(e => e.kind === "skipped").length;
                probe.spinCalls = events.filter(e => e.kind === "start" && e.name === "host.Spin").length;
                const needed = path === "single" ? 1 : 2;
                check(result === ((needed === 1 ? oracle[rounds].left : oracle[rounds].pair) | 0), "Probe result");
                check(probe.spinCalls === needed && jobs.length === (width(mode, rounds) ? needed : 0), "Demand mismatch");
                const expectedSkips = path === "pair" ? 0 : path === "single" ? 6 : 2;
                check(events.at(-1).kind === "drain" && probe.skips === expectedSkips, "Drain or skip");
                if (jobs.length === 2) {
                    const [a, b] = jobs;
                    probe.overlapMs = Math.max(0, Math.min(a.end, b.end) - Math.max(a.start, b.start));
                    if (a.cpuMs !== null && b.cpuMs !== null)
                        probe.cpuPerWall = (a.cpuMs + b.cpuMs) / probe.elapsedMs;
                    check((a.id === b.id) === (mode === "worker1"), "Wrong worker count");
                    if (mode === "worker1") check(!probe.overlapMs, "Unexpected overlap");
                }
                probes.push(probe);
            }

            const rows = [];
            const warmups = checkOnly ? 0 : 2, repeat = checkOnly ? 1 : 7;
            for (const n of sizes) {
                const group = [];
                for (const path of ["raw", "pair", "request"]) {
                    for (const mode of modes) {
                        if (mode === "worker1" && n !== long) continue;
                        const count = width(mode, n);
                        const reps = checkOnly ? 1 : n >= 1_000_000 ? 1 : n >= 100_000 ? 4 :
                            path === "raw" && !count ? (n <= 1 ? 100000 : 1000) : 32;
                        const row = { track: path === "raw" ? "A" : "B", path, mode, rounds: n,
                            workers: count, reps, batchMs: [] };
                        group.push({ row, measure: batch(path, mode, n, reps, oracle[n].pair) });
                        rows.push(row);
                    }
                }
                // Rotate order within each size to spread warm-up and drift.
                for (let pass = 0; pass < warmups + repeat; ++pass) {
                    for (let i = 0; i < group.length; ++i) {
                        const { row, measure } = group[(pass + i) % group.length];
                        const { elapsed } = await measure();
                        if (pass >= warmups) row.batchMs.push(elapsed);
                    }
                }
            }
            for (const row of rows) row.medianMs = median(row.batchMs) / row.reps;
            return { synthetic: true, exploratory: true, seeds: [left, right], threshold, oracle,
                workerCount, setupMs, warmups, repeat, probes, rows };
        } finally {
            await Promise.all(workers.map(worker => worker.terminate()));
        }
    }
    globalThis.runWasmBenchmark = benchmark;
})();
