// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Load ../Text/browser.js first. Use matching compiler-generated JSON and Wasm.
(() => {
    "use strict";

    const signatures = new Map();
    function define(names, ...types) {
        for (const name of names.split(" ")) signatures.set(name, types);
    }
    define("Const", "int");
    define("Flag", "int", "bool");
    define("Text", "text");
    define("Bytes", "bytes");
    define("Lines", "lines");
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

    const wasmOps = new Set(["Const", "Add", "Sub", "Mul", "Div", "Mod", "Less", "Copy"]);
    const equal = (a, b) => Array.isArray(a) && a.length === b.length && b.every((x, i) => a[i] === x);
    const identifier = value => typeof value === "string" && /^[A-Za-z_]\w*$/.test(value);
    const isInt = value => Number.isInteger(value) && value >= -2147483648 && value <= 2147483647;
    const isText = value => typeof value === "string" && value.length <= 1048576 && !/[\uD800-\uDFFF]/u.test(value);

    function copy(value) {
        if (value instanceof Uint8Array) return new Uint8Array(value);
        if (Array.isArray(value)) return Array.from(value);
        return value;
    }

    // Validate all public arguments, including unused ones, and isolate mutable buffers.
    function checked(type, value, label) {
        if (type === "bool" && typeof value === "boolean") return value;
        if (type === "int" && isInt(value)) return value | 0;
        if (type === "text" && isText(value)) return value;
        if (type === "bytes" && value instanceof Uint8Array && value.length <= 1048576) return copy(value);
        if (type === "lines" && Array.isArray(value) && value.length <= 65536) {
            const lines = copy(value);
            if (lines.every(isText) && lines.reduce((n, s) => n + s.length, 0) <= 1048576) return lines;
        }
        throw new TypeError("Invalid " + type + " at " + label);
    }

    function groupList(groups) {
        if (!Array.isArray(groups) || !groups.length || groups.length > 16)
            throw new TypeError("Expected 1..16 groups.");
        const names = Array.from(groups);
        if (names.some(g => !identifier(g) || g.length > 200) || new Set(names).size !== names.length)
            throw new TypeError("Expected distinct group identifiers.");
        return Object.freeze(names);
    }

    // A scope belongs to a receiver, not a plan. Bindings carry its identity
    // privately, so copying a public property cannot fabricate a matching claim.
    const bindings = new WeakMap();
    globalThis.ResourceScope = class ResourceScope {
        #busy = new Set();
        #waiting = [];

        bind(groups, fn) {
            if (!(#busy in this)) throw new TypeError("Expected a ResourceScope receiver.");
            if (typeof fn !== "function") throw new TypeError("Expected a provider function.");
            const names = groupList(groups);
            const binding = Object.freeze(Object.create(null));
            bindings.set(binding, { scope: this, groups: names, fn, acquire: () => this.#acquire(names) });
            return binding;
        }

        #acquire(groups) {
            return new Promise(resolve => {
                this.#waiting.push({ groups, resolve });
                this.#admit();
            });
        }

        #admit() {
            // Only disjoint calls may pass an earlier waiter. A queued claim
            // has priority across all its groups but holds none of them.
            const unavailable = new Set(this.#busy);
            this.#waiting = this.#waiting.filter(({ groups, resolve }) => {
                const blocked = groups.some(g => unavailable.has(g));
                for (const g of groups) unavailable.add(g);
                if (blocked) return true;
                for (const g of groups) this.#busy.add(g);
                resolve(() => {
                    for (const g of groups) this.#busy.delete(g);
                    this.#admit();
                });
                return false;
            });
        }
    };

    // Decode each frame independently. An initial U+FEFF belongs to the
    // string, and an incomplete scalar cannot continue in the next frame.
    function decodeLines(bytes, where) {
        const lengths = new DataView(bytes.buffer, bytes.byteOffset, bytes.length);
        const utf8 = new TextDecoder("utf-8", { fatal: true, ignoreBOM: true });
        const lines = [];
        let offset = 0;
        while (offset < bytes.length) {
            if (lines.length >= 65536) throw new TypeError("Too many lines" + where);
            if (bytes.length - offset < 4) throw new TypeError("Incomplete line length" + where);
            const size = lengths.getUint32(offset, true);
            offset += 4;
            if (size > bytes.length - offset) throw new TypeError("Truncated line" + where);
            try { lines.push(utf8.decode(bytes.subarray(offset, offset + size))); }
            catch { throw new TypeError("Invalid UTF-8 in line " + (lines.length + 1) + where); }
            offset += size;
        }
        return lines;
    }

    // The version describes the whole document, even when running an ungrouped
    // export. Reconstruct the ordered lanes, including the redundant wire edges.
    function verifyOrder(document) {
        if (!Array.isArray(document.exports) || !document.exports.length || document.exports.length > 64 ||
            new Set(document.exports.map(e => e.name)).size !== document.exports.length)
            throw new TypeError("Invalid plan document.");
        let version = 1, totalBytes = 0;
        const decoded = new Map();
        const utf8 = new TextEncoder();
        for (const { name, plan: { steps, roots, result } } of document.exports) {
            if (!Array.isArray(steps) || !steps.length ||
                !isInt(result) || result < 1 || result > steps.length)
                throw new TypeError("Invalid steps or result.");
            const last = new Map(), modes = new Map();
            let constantBytes = 0;
            for (const [i, step] of steps.entries()) {
                const { activity: a, previous } = step;
                const { id, effect, resource } = a;
                const where = " at " + name + "." + (i + 1);
                // Check decoded bytes before selecting an export or admitting
                // a provider. An empty string still selects the new schema.
                if (Object.hasOwn(a, "bytes")) {
                    const lines = a.name === "Lines" && a.type === "lines";
                    const binary = a.name === "Bytes" && a.type === "bytes";
                    if (a.form !== "constant" || !(lines || binary) ||
                        typeof a.bytes !== "string" || a.bytes.length > 1398104 ||
                        Object.hasOwn(a, "text") || a.literal !== null || effect !== "pure" || !equal(a.inputs, []))
                        throw new TypeError("Invalid byte constant" + where);
                    let raw;
                    try { raw = atob(a.bytes); }
                    catch { throw new TypeError("Invalid Base64" + where); }
                    if (btoa(raw) !== a.bytes) throw new TypeError("Noncanonical Base64" + where);
                    constantBytes += raw.length;
                    totalBytes += raw.length;
                    if (constantBytes > 1048576 || totalBytes > 8388608)
                        throw new TypeError("Combined constant storage exceeded" + where);
                    // bind() owns a private snapshot. Decode once before any provider runs.
                    const bytes = new Uint8Array(raw.length);
                    for (let j = 0; j < raw.length; j++) bytes[j] = raw.charCodeAt(j);
                    decoded.set(a, lines ? decodeLines(bytes, where) : bytes);
                    version = Math.max(version, lines ? 5 : 4);
                } else if ((a.name === "Bytes" || a.name === "Lines") && a.form === "constant") {
                    throw new TypeError("Missing byte constant" + where);
                } else if (Object.hasOwn(a, "text")) {
                    if (a.name !== "Text" || a.form !== "constant" || a.type !== "text" ||
                        a.literal !== null || effect !== "pure" || !equal(a.inputs, []) || !isText(a.text))
                        throw new TypeError("Invalid text constant" + where);
                    const size = utf8.encode(a.text).length;
                    constantBytes += size;
                    totalBytes += size;
                    if (constantBytes > 1048576 || totalBytes > 8388608)
                        throw new TypeError("Text exceeds UTF-8 byte limit" + where);
                    version = Math.max(version, 3);
                } else if (a.name === "Text" && a.form === "constant") {
                    throw new TypeError("Missing text constant" + where);
                }
                const claimed = Object.hasOwn(a, "groups");
                // Legacy lanes are opaque Unicode keys. Only grouped receiver
                // names and method groups use the portable identifier grammar.
                const validResource = effect !== "ordered" ? resource === null :
                    claimed ? identifier(resource) && resource.length <= 200 :
                    typeof resource === "string" && /\P{White_Space}/u.test(resource) && !/[\uD800-\uDFFF]/u.test(resource);
                if (id !== i + 1 || !validResource)
                    throw new TypeError("Invalid resource or slot" + where);
                if (Object.hasOwn(step, "groups") || Object.hasOwn(a, "predecessors") ||
                    claimed !== Object.hasOwn(step, "predecessors") || (claimed && effect !== "ordered"))
                    throw new TypeError("Invalid group fields" + where);
                if (modes.has(resource) && modes.get(resource) !== claimed)
                    throw new TypeError("Mixed grouped and ungrouped resource" + where);
                modes.set(resource, claimed);
                if (claimed) {
                    version = Math.max(version, 2);
                    const keys = groupList(a.groups).map(g => "group:" + resource + "." + g);
                    const prior = new Set(keys.filter(k => last.has(k)).map(k => last.get(k)));
                    if (previous !== null || !equal(step.predecessors, [...prior].sort((a, b) => a - b)))
                        throw new TypeError("Invalid predecessors" + where);
                    for (const k of keys) last.set(k, id);
                } else {
                    const key = "lane:" + resource;
                    if (previous !== (last.get(key) ?? null)) throw new TypeError("Invalid previous" + where);
                    if (resource !== null) last.set(key, id);
                }
            }
            const tails = new Set(last.values());
            tails.delete(result);
            if (!equal(roots, [result, ...[...tails].sort((a, b) => a - b)])) throw new TypeError("Invalid roots.");
        }
        if (document.schema !== "monad.computation.v" + version)
            throw new TypeError("Invalid plan schema for receiver groups or literal constants.");
        return decoded;
    }

    function bind(document, bytes, name, args, providers) {
        document = structuredClone(document);
        const decoded = verifyOrder(document);
        const entry = document.exports.find(e => e.name === name);
        if (!entry || !(identifier(name) || typeof name === "string" &&
            name.length <= 200 && name.split(".").every(identifier)))
            throw new TypeError("Unknown export " + name);
        const { steps, result, roots } = entry.plan;
        if (!Array.isArray(args)) throw new TypeError("Invalid arguments.");
        if (typeof globalThis.bindWasmKernels !== "function") throw new TypeError("Load Text/browser.js first.");
        const expectedKernels = new Map();
        for (const item of document.exports) for (const {activity} of item.plan.steps)
            if (activity.type === "int" && wasmOps.has(activity.name))
                expectedKernels.set(item.name + "." + activity.id, 2);
        const wasm = globalThis.bindWasmKernels(bytes, expectedKernels);
        const nodes = [null], parameters = [], hosts = new Map();
        const receivers = new Map(), identities = new Map();
        for (const { activity: a, previous, predecessors } of steps) {
            const { id, name: op, type, inputs, after, guards, effect, resource, literal, form } = a;
            const earlier = n => isInt(n) && n > 0 && n < id;
            const visible = (n, scope) => nodes[n].guards.every((g, j) => scope[j] === g);
            function check(ok, field) {
                if (!ok) throw new TypeError("Invalid " + field + " at " + name + "." + nodes.length);
            }
            check(id === nodes.length && ["int", "bool", "text", "bytes", "lines"].includes(type) &&
                typeof op === "string" && ["pure", "read", "ordered"].includes(effect), "activity");
            check([inputs, after, guards].every(list => Array.isArray(list)) &&
                after.every(earlier) && new Set(after).size === after.length, "dependencies");
            for (const [j, g] of guards.entries()) {
                const n = Math.abs(g);
                check(isInt(g) && earlier(n) && nodes[n].type === "int" && visible(n, guards.slice(0, j)), "guard");
            }
            for (const [j, n] of inputs.entries()) {
                const scope = op === "Select" && j > 0 ? [...guards, j === 1 ? inputs[0] : -inputs[0]] : guards;
                check(earlier(n) && visible(n, scope), "operand");
            }

            const expected = op === "Parameter" ? "argument" :
                op === "Const" || op === "Text" || op === "Bytes" || op === "Lines" ? "constant" :
                op === "Select" ? "select" : "apply";
            check(form === expected && (op === "Parameter" || op === "Const" ? isInt(literal) : literal === null),
                "form or literal");
            const types = [type, ...inputs.map(n => nodes[n].type)];
            const node = { id, name: op, type, inputs, after, guards, effect, resource, literal, form, previous };
            if (op === "Text") node.text = a.text;
            if (decoded.has(a)) node.constant = decoded.get(a);
            if (op.startsWith("host.")) {
                const key = op.slice(5);
                const consoleKey = key.includes(".Console.") && key.split(".").every(identifier);
                check(consoleKey && inputs.length <= 2 ||
                    identifier(key) && [1, 2].includes(inputs.length), "provider signature");
                const signature = [...types, effect, resource];
                if (!hosts.has(key)) {
                    const supplied = Object.hasOwn(providers, key) && providers[key];
                    const binding = bindings.get(supplied);
                    const fn = binding ? binding.fn : supplied;
                    check(typeof fn === "function", "provider " + key);
                    hosts.set(key, { fn, binding, signature });
                }
                const host = hosts.get(key);
                check(equal(signature, host.signature), "inconsistent provider " + key);
                check(Boolean(host.binding) === Boolean(a.groups), "scope binding for " + key);
                if (host.binding) {
                    const { scope, groups, acquire } = host.binding;
                    check(groups.length === a.groups.length && groups.every(g => a.groups.includes(g)), "groups for " + key);
                    check(!receivers.has(resource) || receivers.get(resource) === scope, "scope for " + resource);
                    check(!identities.has(scope) || identities.get(scope) === resource, "scope alias for " + resource);
                    receivers.set(resource, scope);
                    identities.set(scope, resource);
                    node.groups = Object.freeze(a.groups);
                    node.predecessors = predecessors;
                    node.acquire = acquire;
                }
                node.provider = host.fn;
            } else {
                check(effect === "pure", "effect");
                if (form === "argument") {
                    check(literal === parameters.length && id === literal + 1 && !inputs.length &&
                        !after.length && !guards.length, "parameter");
                    parameters.push(checked(type, args[literal], "argument " + literal));
                } else {
                    const sig = op === "Copy" ? [type, type] : op === "Select" ? [type, "int", type, type] :
                        signatures.get(op);
                    check(sig && equal(types, sig), "signature");
                    if (type === "int" && wasmOps.has(op)) node.kernel = wasm[name + "." + id];
                }
            }
            nodes.push(node);
        }
        if (nodes[result].guards.length) throw new TypeError("Invalid guarded result.");
        if (parameters.length !== args.length) throw new TypeError("Wrong argument count.");
        return { nodes, parameters, roots, result };
    }

    function compute(a, values, parameters, applyText) {
        const [left, right] = values;
        if (a.kernel) return a.kernel(left ?? 0, right ?? 0);
        switch (a.name) {
            case "Text": return a.text;
            case "Bytes": case "Lines": return a.constant;
            case "Parameter": return parameters[a.literal];
            case "Copy": case "Select": return left;
            case "Count": case "ByteCount": case "Length": return left.length;
            case "Flag": return left ? 1 : 0;
            case "FormatInt": return String(left);
            case "ParseInt": {
                const n = Number(left);
                if (!isInt(n) || String(n) !== left) throw new TypeError("Expected canonical signed int32.");
                return n;
            }
            default: return applyText(a.name, left, right);
        }
    }

    globalThis.runPlan = async function runPlan(document, bytes, name, args, providers = {}, { observe } = {}) {
        const { nodes, parameters, roots, result } = bind(document, bytes, name, args, providers);
        const { applyText } = globalThis;
        if (typeof applyText !== "function") throw new TypeError("Load Text/browser.js first.");
        if (observe !== undefined && typeof observe !== "function") throw new TypeError("Invalid observer.");
        const memo = [], events = [], failures = [];
        let observerError;
        function emit(a, kind, details = {}) {
            const event = Object.freeze({ index: events.length, id: a.id, name: a.name, effect: a.effect,
                resource: a.resource, ...(a.groups && { groups: a.groups }), kind, ...details });
            events.push(event);
            if (observe) {
                try { observe(event); }
                catch (error) { observerError = { error }; observe = undefined; }
            }
            return { kind, id: a.id };
        }

        // Each slot resolves to an outcome, including on failure. This lets every
        // admitted sibling finish even when a different root has already failed.
        const demand = id => memo[id] ??= execute(nodes[id]);
        const unsuccessful = value => value.kind === "failed" || value.kind === "blocked";
        async function execute(a) {
            const block = (reason, dependency) => emit(a, "blocked", { reason, dependency });
            if (a.previous !== null && unsuccessful(await demand(a.previous))) return block("previous", a.previous);
            if (a.predecessors?.length) {
                const failed = (await Promise.all(a.predecessors.map(demand))).find(unsuccessful);
                if (failed) return block("previous", failed.id);
            }
            for (const guard of a.guards) {
                const test = await demand(Math.abs(guard));
                if (test.kind !== "ok") return block("guard", test.id);
                if ((test.value !== 0) !== (guard > 0))
                    return emit(a, "skipped", { reason: "guard", dependency: test.id });
            }
            if (a.after.length) {
                const failed = (await Promise.all(a.after.map(demand))).find(unsuccessful);
                if (failed) return block("after", failed.id);
            }
            let inputs = a.inputs;
            if (a.form === "select") {
                const test = await demand(inputs[0]);
                if (test.kind !== "ok") return block("condition", test.id);
                inputs = [inputs[test.value !== 0 ? 1 : 2]];
            }
            const operands = await Promise.all(inputs.map(demand));
            const unavailable = operands.find(x => x.kind !== "ok");
            if (unavailable) return block("input", unavailable.id);
            const values = operands.map(x => x.value);
            const release = a.acquire ? await a.acquire() : null;
            emit(a, "start");
            try {
                let value;
                if (a.provider) {
                    const fn = a.provider;
                    const returned = fn(...values.map(copy));
                    if (a.effect === "pure" && typeof returned?.then === "function") {
                        // Join an accidental async callback even though the pure ABI is synchronous.
                        await returned;
                        throw new TypeError("Pure provider must return synchronously: " + a.name);
                    }
                    value = checked(a.type, a.effect === "pure" ? returned : await returned, a.name);
                } else {
                    value = compute(a, values, parameters, applyText);
                }
                return { ...emit(a, "ok"), value };
            } catch (error) {
                let message;
                try { message = String(error instanceof Error ? error.message : error); }
                catch { message = "Operation failed."; }
                failures.push({ id: a.id, error: message });
                return emit(a, "failed", { error: message });
            } finally {
                release?.();
            }
        }

        const outcomes = await Promise.all(roots.map(demand));
        for (const a of nodes.slice(1)) if (!memo[a.id]) emit(a, "skipped", { reason: "unused" });
        const success = !outcomes.some(unsuccessful);
        emit(nodes[result], "drain", { success });
        if (observerError) throw observerError.error;
        return { success, result: success ? copy(outcomes[0].value) : null, events,
            failures: failures.sort((a, b) => a.id - b.id) };
    };
})();
