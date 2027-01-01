// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Offline host for a compiler-generated app.wasm and its matching app.json graph.
// Load ../Text/browser.js first. The host owns reads, branch choice and lifetimes.
(() => {
    "use strict";

    // Mirror DataRuntime.MayStartEarly. New operations wait for definite demand
    // until they have been checked for data-dependent faults and size limits.
    const early = new Set(["ReadText", "Const", "Copy", "Select", "Less", "Add", "Sub", "Mul",
        "Length", "ByteCount", "Count", "FormatInt", "Trim", "TrimLines", "Distinct", "NonEmpty", "Reverse", "Sort"]);

    function validateText(value) {
        if (typeof value !== "string") throw new TypeError("Expected text.");
        if (value.length > 1_048_576) throw new RangeError("Value exceeds 1048576 units.");
        if (/[\uD800-\uDFFF]/u.test(value)) throw new TypeError("Invalid UTF-16 text.");
        return value;
    }

    function clip(text) {
        if (text.length <= 100) return text;
        // Materialize a short preview so a substring need not keep its backing value alive.
        const end = /[\uD800-\uDBFF]/.test(text[98]) ? 98 : 99;
        return Array.from(text.slice(0, end)).join("") + "…";
    }

    function preview(value) {
        if (value instanceof Uint8Array) return value.length + " bytes";
        if (Array.isArray(value)) return value.length + " lines";
        return clip(String(value));
    }

    // Result kind followed by operand kinds. Copy and Select are polymorphic.
    const signatures = new Map();
    function define(names, ...kinds) {
        for (const op of names.split(" ")) signatures.set(op, kinds);
    }
    define("ReadText", "text");
    define("Const", "int");
    define("Add Sub Mul Div Mod Less", "int", "int", "int");
    define("Count", "int", "lines");
    define("ByteCount", "int", "bytes");
    define("Length ParseInt", "int", "text");
    define("FormatInt", "text", "int");
    define("Utf8 Unhex Unbase64", "bytes", "text");
    define("DecodeUtf8 Hex Base64", "text", "bytes");
    define("SplitLines", "lines", "text");
    define("TrimLines NonEmpty Distinct Sort Reverse", "lines", "lines");
    define("JoinLines", "text", "lines");
    define("Trim", "text", "text");
    define("Concat", "text", "text", "text");
    define("ConcatBytes", "bytes", "bytes", "bytes");
    define("AppendLines", "lines", "lines", "lines");

    // Snapshot scheduling fields before user callbacks can change the manifest.
    function snapshot(graph) {
        const nodes = [{ kind: "text", guards: [] }];
        if (!Array.isArray(graph.nodes) || graph.nodes.length > 256) throw new TypeError("Invalid data graph.");
        for (const node of graph.nodes) {
            const { id, op, kind, inputs, after, guards, literal, resource, callSites = [] } = node;
            const earlier = i => Number.isInteger(i) && i >= 0 && i < id;
            const visible = (i, depth) => nodes[i].guards.length <= depth &&
                nodes[i].guards.every((g, j) => guards[j] === g);
            const sig = op === "Copy" ? [kind, kind] : op === "Select" ? [kind, "int", kind, kind] : signatures.get(op);
            if (id !== nodes.length || !sig || sig[0] !== kind ||
                !Array.isArray(inputs) || inputs.length !== sig.length - 1 ||
                !Array.isArray(callSites) || callSites.length > 128)
                throw new TypeError("Invalid data node " + id);
            if (!Array.isArray(after) || after.length >= id || new Set(after).size !== after.length ||
                !after.every(i => earlier(i) && i > 0))
                throw new TypeError("Invalid data node prerequisites at " + id);
            if (!Array.isArray(guards) || guards.length > 129 ||
                !guards.every((g, j) => Number.isInteger(g) && earlier(Math.abs(g)) &&
                    nodes[Math.abs(g)].kind === "int" && visible(Math.abs(g), j)))
                throw new TypeError("Invalid guards at " + id);
            if (op === "Const" ? literal !== (literal | 0) : literal != null)
                throw new TypeError("Invalid literal at " + id);
            const validName = typeof resource === "string" && /^[A-Za-z_]\w*$/.test(resource) &&
                !/^(fn|let|call|serial|par|if|else|return)$/.test(resource);
            if (op === "ReadText" ? !validName : resource != null)
                throw new TypeError("Invalid resource at " + id);
            for (const [j, i] of inputs.entries()) {
                if (!earlier(i) || nodes[i].kind !== sig[j + 1]) throw new TypeError("Invalid operand at " + id);
                const scope = nodes[i].guards;
                if (visible(i, guards.length)) continue;
                if (op !== "Select" || j === 0 || scope.length !== guards.length + 1 ||
                    !guards.every((g, k) => g === scope[k]) || scope.at(-1) !== (j === 1 ? inputs[0] : -inputs[0]))
                    throw new TypeError("Operand outside its guard at " + id);
            }
            nodes.push({ id, op, kind, inputs: [...inputs], guards: [...guards], after: [...after], resource });
        }
        const result = graph.result;
        if (!Number.isInteger(result) || nodes[result]?.kind !== "text" || nodes[result].guards.length)
            throw new TypeError("Expected an unguarded text result.");
        return { nodes, result };
    }

    function managed(op, left, right) {
        switch (op) {
            case "Count": case "Length": case "ByteCount": return left.length;
            case "ParseInt": {
                const value = Number(left) | 0;
                if (String(value) !== left) throw new TypeError("Expected canonical signed 32-bit integer.");
                return value;
            }
            case "FormatInt": return String(left);
        }
        try { return globalThis.applyText(op, left, right); }
        catch (error) {
            // Keep the older text profile's public diagnostics unchanged.
            if (error instanceof RangeError) {
                if (op === "SplitLines") throw error;
                if (op === "AppendLines") {
                    // The CLI checks combined units before combined line count.
                    const units = lines => lines.reduce((n, line) => n + line.length, 0);
                    if (units(left) + units(right) <= 1_048_576) throw error;
                }
                throw new RangeError("Value exceeds 1048576 units.");
            }
            if (op === "Unhex") throw new TypeError("Expected pairs of hexadecimal digits.");
            if (op === "DecodeUtf8") throw new TypeError("Invalid UTF-8 bytes.");
            throw error;
        }
    }

    // Integers cross the ABI directly. Other operands use slot IDs as handles.
    // An import's output is temporary until eval returns the destination ID.
    function evaluator(bytes, nodes, slots) {
        const bindings = new Map();
        let current, output;
        for (const {op} of nodes.slice(1)) {
            const sig = signatures.get(op);
            if (!sig || bindings.has(op)) continue; // Copy and Select have no import.
            if (sig.length === 1 || (sig[0] === "int" && sig[1] === "int")) continue;
            bindings.set(op, {arity: sig.length - 1, invoke(...args) {
                if (current?.op !== op || output !== undefined || args.length !== current.inputs.length ||
                    !args.every((a, i) => a === argument(current.inputs[i])))
                    throw new TypeError("Invalid data import call.");
                const [left, right] = current.inputs;
                output = managed(op, slots[left], slots[right]);
                return current.kind === "int" ? output : current.id;
            }});
        }
        const evaluate = globalThis.bindWasmKernels(bytes, new Map([["eval", 3]]), bindings).eval;

        function argument(id) {
            if (id === undefined) return 0;
            return nodes[id].kind === "int" ? slots[id] : id;
        }
        return node => {
            const [left, right] = node.inputs;
            if ((node.op === "Div" || node.op === "Mod") && slots[right] === 0)
                throw new RangeError("division by zero");
            current = node;
            try {
                const result = evaluate(node.id, argument(left), argument(right));
                if (bindings.has(node.op) && (output === undefined || node.kind === "int" && result !== output))
                    throw new TypeError("Missing or mismatched data import result for " + node.op + ".");
                if (node.kind === "int") return result;
                if (node.op === "Copy" && result === left) return slots[left];
                if (result !== node.id || output === undefined) throw new TypeError("Invalid data handle.");
                return output;
            } finally {
                current = output = undefined;
            }
        };
    }

    function supplier(rate, delay, fail) {
        if (!Number.isInteger(delay) || delay < 0 || delay > 60_000)
            throw new RangeError("Expected 0 to 60000 milliseconds.");
        return async (resource, signal) => {
            if (delay) await new Promise((resolve, reject) => {
                const timer = setTimeout(resolve, delay);
                signal.addEventListener("abort", () => {
                    clearTimeout(timer);
                    reject(signal.reason);
                }, { once: true });
            });
            if (fail) throw new Error("Read failed for " + resource + ".");
            return rate;
        };
    }

    // A provider can register an async stop callback. Both it and the read must
    // settle. Only rejection with this request's exact reason acknowledges it.
    function startRead(read, resource, notify) {
        const controller = new AbortController();
        const { signal } = controller;
        let cleanup;
        const pending = {
            done: false, cleaning: false,
            stop() {
                if (signal.aborted || pending.done) return;
                controller.abort();
                if (cleanup) {
                    pending.cleaning = true;
                    Promise.resolve().then(cleanup).catch(error => {
                        pending.cleanupError = message(error);
                    }).finally(() => {
                        pending.cleaning = false;
                        notify();
                    });
                }
            },
            signal
        };
        try {
            const work = read(resource, signal, callback => { cleanup = callback; });
            Promise.resolve(work).then(value => {
                pending.value = value;
                pending.done = true;
                notify();
            }, error => {
                if (signal.aborted && error === signal.reason) pending.canceled = true;
                else pending.error = error?.name === "AbortError"
                    ? "Provider canceled independently of the requested stop." : message(error);
                pending.done = true;
                notify();
            });
        } catch (error) {
            pending.error = message(error);
            pending.done = true;
        }
        return pending;
    }

    function message(error) {
        return String(error?.message ?? error);
    }

    // A custom read(resource, signal, onStop) may register one cleanup callback
    // synchronously. The default provider only uses a local timer.
    globalThis.runData = async function runData(wasmBytes, graph, source, options = {}) {
        const { demand: mode = "deferred", rate = "13", delay = 900, fail = false,
            observe, read = supplier(rate, delay, fail) } = options;
        if (mode !== "deferred" && mode !== "prefetch" && mode !== "eager")
            throw new TypeError("Expected demand to be deferred, prefetch or eager.");
        if (typeof globalThis.applyText !== "function" || typeof globalThis.bindWasmKernels !== "function")
            throw new Error("Load the matching Text/browser.js before Data/browser.js.");
        const { nodes, result } = snapshot(graph);
        const slots = Array(nodes.length).fill(null);
        const states = Array(nodes.length).fill("waiting");
        const needed = Array(nodes.length), retain = Array(nodes.length), definite = Array(nodes.length);
        const active = new Map();
        const evaluate = evaluator(wasmBytes, nodes, slots);
        const events = [];
        let live = 0, peakLive = 0, published = null, observerError, wake;
        function send(kind, id, preview = null, error = null) {
            const item = Object.freeze({ index: events.length, kind, id, preview, error, live });
            events.push(item);
            if (observerError) return;
            try { observe?.(item); }
            catch (failure) { observerError = { failure }; }
        }
        function store(id, value) {
            states[id] = "ok";
            slots[id] = value;
            peakLive = Math.max(peakLive, ++live);
            send(id ? "ok" : "input", id, preview(value));
        }
        function finish(id, state, error = null) {
            states[id] = state;
            send(state, id, null, error === null ? null : clip(error));
        }

        const pending = id => states[id] === "waiting" || states[id] === "active";
        const chosen = inputs => inputs[slots[inputs[0]] !== 0 ? 1 : 2];
        const needValue = (id, required) => {
            needed[id] = retain[id] = true;
            if (required) definite[id] = true;
        };
        const matches = g => (slots[Math.abs(g)] !== 0) === (g > 0);

        // Possible branches keep their inputs available, even when their starts
        // are deferred. Eager also requires every node to settle through drain,
        // like an After edge, without retaining the node's value for that reason.
        function demand() {
            needed.fill(mode === "eager");
            definite.fill(mode === "eager");
            retain.fill(false);
            if (published === null) needValue(result, true);
            for (let i = nodes.length - 1; i > 0; --i) {
                if (!needed[i] || states[i] !== "waiting") continue;
                const { guards, after, op, inputs } = nodes[i];
                let required = definite[i];
                const enabled = guards.every(g => {
                    const id = Math.abs(g);
                    needValue(id, required);
                    if (pending(id)) { required = false; return true; }
                    return states[id] === "ok" && matches(g);
                });
                if (!enabled) continue;
                for (const id of after) {
                    needed[id] = true;
                    if (required) definite[id] = true;
                }
                if (op === "Select") {
                    needValue(inputs[0], required);
                    if (states[inputs[0]] === "ok") needValue(chosen(inputs), required);
                    else if (pending(inputs[0])) {
                        needValue(inputs[1], false);
                        needValue(inputs[2], false);
                    }
                } else for (const id of inputs) needValue(id, required);
            }
            for (let i = 0; i < slots.length; ++i) {
                if (slots[i] !== null && !retain[i]) {
                    slots[i] = null;
                    --live;
                }
            }
        }

        function admission({ id, guards, after, op, inputs }) {
            for (const g of guards) {
                const id = Math.abs(g);
                if (pending(id)) return "wait";
                if (states[id] !== "ok") return "blocked";
                if (!matches(g)) return "skipped";
            }
            let wait = false;
            for (const id of after) {
                if (pending(id)) wait = true;
                else if (states[id] !== "ok" && states[id] !== "skipped") return "blocked";
            }
            if (op === "Select") {
                if (pending(inputs[0])) return "wait";
                if (states[inputs[0]] !== "ok") return "blocked";
                inputs = [chosen(inputs)];
            }
            for (const id of inputs) {
                if (pending(id)) wait = true;
                else if (states[id] !== "ok") return "blocked";
            }
            // Check start permission last. A false guard or failed prerequisite
            // still settles a node that lacks permission to begin evaluating.
            const allowed = definite[id] || (mode === "prefetch" && early.has(op));
            return allowed && !wait ? "ready" : "wait";
        }

        function advance() {
            demand();
            if (published === null && states[result] === "ok") {
                published = slots[result];
                send("publish", result, preview(published));
                return true;
            }
            let next;
            for (let id = 1; id < nodes.length; ++id) {
                if (!needed[id] || states[id] !== "waiting") continue;
                const node = nodes[id];
                const action = admission(node);
                if (action === "wait") continue;
                if (action !== "ready") {
                    finish(id, action);
                    return true;
                }
                if (node.op === "ReadText") {
                    send("start", id);
                    states[id] = "active";
                    active.set(id, startRead(read, node.resource, () => wake?.()));
                    return true;
                }
                next ??= node;
            }
            if (!next) return false;
            send("start", next.id);
            try {
                store(next.id, next.op === "Select" ? slots[chosen(next.inputs)] : evaluate(next));
            } catch (error) {
                finish(next.id, "failed", message(error));
            }
            return true;
        }

        function settle(id, request) {
            active.delete(id);
            const errors = [request.error, request.cleanupError].filter(e => e !== undefined);
            if (errors.length) finish(id, "failed", errors.join(" | "));
            else if (request.canceled) finish(id, "canceled");
            else {
                try { store(id, validateText(request.value)); }
                catch (error) { finish(id, "failed", message(error)); }
            }
        }

        store(0, validateText(source));
        source = null;
        for (;;) {
            while (advance()) { /* exhaust synchronous decisions before cancellation */ }
            // Observe immediately completed reads (including zero delay).
            if (active.size) await Promise.resolve();
            for (let id = 1; id < nodes.length; ++id) {
                const request = active.get(id);
                if (!request || needed[id] || request.done || request.signal.aborted) continue;
                send("cancel-request", id);
                request.stop();
            }
            for (let id = 1; id < nodes.length; ++id)
                if (!needed[id] && states[id] === "waiting") finish(id, "skipped");
            if (!active.size) break;
            const complete = nodes.find(node => {
                const request = active.get(node.id);
                return request?.done && !request.cleaning;
            });
            if (complete) settle(complete.id, active.get(complete.id));
            else {
                await new Promise(resolve => { wake = resolve; });
                wake = undefined;
            }
        }
        if (states.includes("waiting")) throw new Error("Unresolved graph dependency.");
        send("drain", result);
        if (observerError) throw observerError.failure;
        return { result: published, success: published !== null && !states.includes("failed"), events, peakLive };
    };
})();
