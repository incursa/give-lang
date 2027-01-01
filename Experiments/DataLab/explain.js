// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Read only the observed prefix. An int predicate fits in the preview exactly.
// A missing predicate never implies a false branch.
function evidence(nodes, history, result) {
    const states = [];
    for (const event of history) {
        if (event.kind !== "publish" && event.kind !== "drain") states[event.id] = event;
    }
    const value = id => states[id]?.kind === "ok" ? Number(states[id].preview) : undefined;
    const excluded = guard => {
        const predicate = value(Math.abs(guard));
        return predicate !== undefined && (predicate !== 0) !== (guard > 0);
    };
    function inputs(node) {
        if (node.op !== "Select") return node.inputs;
        const [test, yes, no] = node.inputs;
        const predicate = value(test);
        return predicate === undefined ? [test] : [test, predicate !== 0 ? yes : no];
    }

    // For prefetch distinguish a definite path from one through an undecided
    // choice. A completed consumer no longer requires its own prerequisites.
    function required(id) {
        const needed = new Set([result]);
        for (let i = nodes.length - 1; i > id; i--) {
            if (!needed.has(i) || states[i]) continue;
            const node = nodes[i];
            const enabled = node.guards.every(guard => {
                needed.add(Math.abs(guard));
                return value(Math.abs(guard)) !== undefined && !excluded(guard);
            });
            if (enabled) for (const dep of [...node.after, ...inputs(node)]) needed.add(dep);
        }
        return needed.has(id);
    }
    return { states, inputs, excluded, required };
}

function explainEvent(event, nodes, history, demand, result) {
    const { id, kind, index } = event;
    const node = nodes[id];
    const { inputs, excluded, required } = evidence(nodes, history, result);
    const scope = kind === "publish" || kind === "drain";
    const dependencies = scope ? [] : [...new Set([...node.guards.map(Math.abs), ...node.after, ...inputs(node)])];
    function reason() {
        switch (kind) {
            case "input": return "The host supplied the source value.";
            case "start":
                if (demand === "prefetch" && !required(id))
                    return "Prefetch permits this operation while its branch is undecided.";
                if (node.op === "Select") return "The condition selected slot " + inputs(node)[1] + ".";
                if (node.after.length) return "Serial predecessors settled successfully or were skipped.";
                if (demand === "eager") return "Eager execution requires every enabled operation.";
                return "Demand is definite and all prerequisites are ready.";
            case "ok": return "The operation produced a value.";
            case "blocked": return "A required value, condition or serial predecessor failed to complete successfully.";
            case "failed": return event.error ?? "The operation failed.";
            // Predicate outcomes outlive released values, including at Live 0.
            case "skipped": return node.guards.some(excluded)
                ? "A branch condition excluded this operation."
                : "No remaining consumer requires this operation.";
            case "cancel-request": return "The last consumer released an active read.";
            case "canceled": return "The provider acknowledged the requested stop.";
            case "publish": return "The result is available. Other work may still be active.";
            case "drain": return "All operations and provider cleanup have settled.";
            default: throw new Error("Unknown execution event " + kind);
        }
    }
    return { index, id, reason: reason(), dependencies };
}

function waitReason(node, nodes, history, demand, result) {
    const { states, inputs, excluded, required } = evidence(nodes, history, result);
    const ready = id => ["input", "ok"].includes(states[id]?.kind);
    for (const guard of node.guards) {
        if (!ready(Math.abs(guard))) return "Needs a successful condition from #" + Math.abs(guard) + ".";
        if (excluded(guard)) return "The selected branch excludes this operation.";
    }
    const prior = node.after.find(id => !ready(id) && states[id]?.kind !== "skipped");
    if (prior !== undefined) return "Requires successful completion or a skip from #" + prior + ".";
    const missing = inputs(node).filter(id => !ready(id));
    if (missing.length) return "Needs values from " + missing.map(id => "#" + id).join(", ") + ".";
    if (demand === "deferred" && !required(node.id)) return "No definite path from the result requires it yet.";
    return "No start has been recorded at this event.";
}
