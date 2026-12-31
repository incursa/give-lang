'use strict';

// All times stay in integer nanoseconds. Missing measurements remain null.
function analyze(data) {
    const check = (ok, what) => { if (!ok) throw new Error(what); };
    const natural = n => Number.isSafeInteger(n) && n >= 0;
    function number(v, key) {
        if (v == null) return null;
        check(natural(v), 'Expected a nonnegative integer for ' + key);
        return v;
    }
    function label(s, fallback) {
        if (s == null) return fallback;
        check(typeof s === 'string' && s.length <= 512, 'Invalid trace label');
        return s;
    }

    check(data && typeof data === 'object', 'Expected a JSON trace');
    const scheduler = data.schema === 'monad.scheduler.trace.v1';
    const pair = data.schema === 'monadsharp.cpu-a.v1';
    if (pair) check(Array.isArray(data.trace?.events), 'No CPU events. Record with --trace.');
    const envelope = data.trace?.events ? data.trace : data;
    const workers = number(envelope.workers ?? data.workers, 'workers');
    check(workers == null || (workers >= 1 && workers <= 256), 'Expected 1 to 256 workers');
    const elapsed = number(envelope.elapsedNs, 'elapsedNs');
    let nodes;
    if (scheduler) {
        check(Array.isArray(data.nodes) && data.nodes.length >= 1 && data.nodes.length <= 256,
            'Expected 1 to 256 scheduler nodes');
        nodes = data.nodes.map(n => {
            check(n && natural(n.id) && n.id > 0, 'Invalid slot ID');
            const state = n.state ?? 'unknown';
            check(['ok','failed','stopped','blocked','abandoned','skipped','unknown'].includes(state),
                'Invalid state for slot ' + n.id);
            const ready = number(n.readyNs, 'readyNs'), start = number(n.startNs, 'startNs');
            const end = number(n.endNs, 'endNs'), lane = number(n.worker, 'worker');
            check(lane == null || lane < (workers ?? 256), 'Invalid worker on slot ' + n.id);
            check(n.deps == null || (Array.isArray(n.deps) && n.deps.length <= 256 &&
                n.deps.every(natural) && new Set(n.deps).size === n.deps.length), 'Invalid dependencies for slot ' + n.id);
            return { id:n.id, name:label(n.name, 'Unnamed'), state, ready, start, end, lane, deps:n.deps ?? null };
        });
    } else {
        // An adaptive pair trace records boundaries, not dependency edges or demand.
        const events = Array.isArray(data) ? data : envelope.events;
        check(Array.isArray(events) && events.length <= 8192, 'Expected monad.scheduler.trace.v1 or CPU events');
        const active = new Map();
        nodes = [];
        for (const e of events) {
            const slot = e.slot ?? e.Slot, name = label(e.export ?? e.Export, 'Export');
            const phase = e.phase ?? e.Phase, lane = number(e.thread ?? e.Thread, 'thread');
            const stamp = number(e.nanoseconds ?? e.Nanoseconds, 'nanoseconds');
            check(natural(slot) && stamp != null, 'Invalid CPU event');
            const key = JSON.stringify([name, slot, lane]);
            if (phase === 'start') {
                check(!active.has(key), 'Ambiguous overlapping CPU events on one thread');
                const task = { id:nodes.length + 1, name:name + ' · slot ' + slot, lane, start:stamp, end:null,
                    state:'unknown', ready:null, deps:null, reason:label(e.reason ?? e.Reason, 'unknown') };
                nodes.push(task);
                active.set(key, task);
            } else {
                check(phase === 'end' && active.has(key), 'Unmatched CPU event');
                const task = active.get(key);
                task.end = stamp;
                task.state = 'ended';
                active.delete(key);
            }
        }
    }

    const byId = new Map(nodes.map(n => [n.id, n]));
    check(nodes.length === byId.size, 'Duplicate slot ID');
    const ran = [], lanes = new Map();
    let horizon = elapsed ?? 0;
    for (const n of nodes) {
        n.users = [];
        const times = [n.ready, n.start, n.end, elapsed].filter(t => t != null);
        check(times.every((t, i) => !i || t >= times[i-1]), 'Inconsistent timestamps on slot ' + n.id);
        horizon = Math.max(horizon, ...times);
        n.duration = n.start == null || n.end == null ? null : n.end - n.start;
        n.wait = n.ready == null || n.start == null ? null : n.start - n.ready;
        n.unstarted = ['blocked','skipped','abandoned'].includes(n.state);
        if (n.unstarted) {
            check(n.start == null && n.end == null && n.lane == null, 'Unstarted slot has execution data');
            continue;
        }
        ran.push(n);
        if (n.duration != null) {
            if (!lanes.has(n.lane)) lanes.set(n.lane, []);
            lanes.get(n.lane).push(n);
        }
    }
    let nested = false;
    for (const [lane, list] of lanes) {
        list.sort((a, b) => a.start - b.start || a.end - b.end);
        if (lane != null && list.some((n,i) => i && list[i-1].end > n.start)) {
            check(!scheduler, 'Overlapping intervals on worker ' + lane);
            nested = true;
        }
    }

    // Topological dynamic programming. A skipped slot contributes neither work
    // nor a zero-cost bridge. Keep one deterministic witness on tied paths.
    const graph = scheduler && nodes.every(n => n.deps != null);
    // Nested regions on the same thread have overlapping inclusive durations.
    // Avoid interpreting them as separate workers or adding their durations.
    const complete = !nested && (ran.length > 0 || scheduler) && ran.every(n => n.duration != null);
    const path = [];
    if (graph) {
        const order = [];
        for (const n of nodes) {
            n.pending = n.deps.length;
            if (!n.pending) order.push(n);
            for (const id of n.deps) {
                const parent = byId.get(id);
                check(parent, 'Missing dependency ' + id);
                parent.users.push(n.id);
                check(parent.end == null || (n.ready ?? n.start ?? Infinity) >= parent.end,
                    'Slot ' + n.id + ' precedes dependency ' + id);
                check(n.unstarted || (!parent.unstarted && !['failed','stopped'].includes(parent.state)),
                    'Slot ' + n.id + ' requires an unsuccessful dependency');
            }
        }
        let tail;
        for (const n of order) {
            n.rank = 0;
            for (const id of n.deps) {
                const p = byId.get(id);
                n.rank = Math.max(n.rank, p.rank + 1);
                if (!n.parent || p.cost > n.parent.cost) n.parent = p;
            }
            n.cost = (n.parent?.cost ?? 0) + (n.duration ?? 0);
            if (!n.unstarted && (!tail || n.cost > tail.cost)) tail = n;
            for (const id of n.users) if (!--byId.get(id).pending) order.push(byId.get(id));
        }
        check(order.length === nodes.length, 'Dependency cycle');
        if (complete) for (let n = tail; n; n = n.parent) {
            n.critical = true;
            path.unshift(n.id);
        }
    }

    // Coalesce transitions at the same timestamp before sampling [start, end).
    const knownReady = complete && ran.every(n => n.ready != null) && !nodes.some(n => n.state === 'abandoned');
    const changes = new Map();
    function at(t, a, r) {
        if (t == null) return;
        const delta = changes.get(t) ?? { t, available:0, running:0 };
        delta.available += a;
        delta.running += r;
        changes.set(t, delta);
    }
    at(0,0,0);
    at(horizon,0,0);
    for (const n of ran) {
        at(n.ready,1,0);
        at(n.start,0,1);
        at(n.end,-1,-1);
    }
    const points = [...changes.values()].sort((a,b) => a.t - b.t);
    let available = 0, running = 0;
    for (const point of points) {
        available += point.available;
        running += point.running;
        point.available = knownReady ? available : null;
        point.running = complete ? running : null;
    }
    const peak = complete ? Math.max(...points.map(p => p.running)) : null;
    const potential = knownReady ? Math.max(...points.map(p => p.available)) : null;
    const skipped = scheduler && nodes.every(n => n.state !== 'unknown') ?
        nodes.filter(n => n.state === 'skipped').length : null;
    // Count elapsed time with ready work and a spare lane only once per interval.
    // This includes dispatch and synchronization. It is not recoverable speedup.
    let spareReady = null;
    if (knownReady && workers != null) {
        spareReady = 0;
        for (let i = 1; i < points.length; ++i) {
            const p = points[i-1];
            if (p.available > p.running && p.running < workers) spareReady += points[i].t - p.t;
        }
    }
    const work = complete ? ran.reduce((s,n) => s + n.duration, 0) : null;
    const critical = path.length ? byId.get(path.at(-1)).cost : null;
    if (scheduler && nodes.every(n => n.state !== 'unknown')) {
        const counts = { started:ran.length, completed:nodes.filter(n => n.state === 'ok').length,
            blocked:nodes.filter(n => n.state === 'blocked').length, skipped };
        for (const [key,count] of Object.entries(counts))
            check(data[key] == null || data[key] === count, key + ' count disagrees with slot states');
    }
    return { pair, name:label(data.case ?? data.name ?? data.variant, scheduler ? 'Scheduler trace' : 'CPU events'),
        track:label(data.track, pair ? 'A' : null), scheduler, spareReady,
        nested, rounds:number(data.rounds, 'rounds'), repeat:number(data.repeat, 'repeat'), nodes, byId, workers, elapsed, horizon,
        graph, path, critical, work, ran, skipped, lanes, points, peak, potential,
        queued:number(data.queued,'queued'), reportedPeak:number(data.peak,'peak') };
}

if (typeof module !== 'undefined') module.exports = { analyze };
