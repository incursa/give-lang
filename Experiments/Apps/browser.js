function isAppInt(value) {
    return Number.isInteger(value) && value >= -2147483648 && value <= 2147483647;
}

// The standalone app contains one function type and no imports or mutable state.
// Check a private snapshot before instantiation so a start function cannot run.
function bindAppWasm(source) {
    if (!(source instanceof ArrayBuffer) && !ArrayBuffer.isView(source))
        throw new TypeError("Expected Wasm app bytes in an ArrayBuffer or view.");
    const bytes = source instanceof ArrayBuffer ? new Uint8Array(source).slice() :
        new Uint8Array(source.buffer, source.byteOffset, source.byteLength).slice();
    if (!globalThis.WebAssembly?.Module) throw new Error("Enable WebAssembly to run this app.");
    let module;
    try { module = new WebAssembly.Module(bytes); }
    catch (error) {
        if (error instanceof WebAssembly.CompileError)
            throw new WebAssembly.CompileError("Cannot compile the embedded app.wasm. Check the file and browser support.");
        throw error;
    }
    if (WebAssembly.Module.imports(module).length)
        throw new TypeError("A Wasm app cannot import host functions or memory.");
    const exports = WebAssembly.Module.exports(module);
    if (exports.length !== 1 || exports[0].kind !== "function" || exports[0].name !== "eval")
        throw new TypeError("Expected a single Wasm app export named eval.");

    // The engine checked section lengths and indices. Read the type section
    // because Module.exports omits parameter and result types.
    let pos = 8, types, functions;
    function unsigned() {
        let value = 0, shift = 0, byte;
        do {
            byte = bytes[pos++];
            value |= (byte & 127) << shift;
            shift += 7;
        } while (byte & 128);
        return value >>> 0;
    }
    while (pos < bytes.length) {
        const id = bytes[pos++], size = unsigned();
        if (id === 1) types = pos;
        else if (id === 3) functions = pos;
        else if (![0, 7, 10].includes(id))
            throw new TypeError("Unexpected Wasm app section " + id + ". No memory, state or start function is allowed.");
        pos += size;
    }
    pos = types;
    if (unsigned() !== 1 || bytes[pos++] !== 0x60 || unsigned() !== 3 ||
        bytes[pos++] !== 0x7f || bytes[pos++] !== 0x7f || bytes[pos++] !== 0x7f ||
        unsigned() !== 1 || bytes[pos++] !== 0x7f)
        throw new TypeError("Expected Wasm app signature eval(i32, i32, i32) -> i32.");
    pos = functions;
    if (unsigned() !== 1 || unsigned() !== 0)
        throw new TypeError("Expected one defined function in app.wasm.");
    const evaluate = new WebAssembly.Instance(module).exports.eval;
    return function evalNode(index, left, right) {
        if (arguments.length !== 3 || !isAppInt(index) || !isAppInt(left) || !isAppInt(right))
            throw new TypeError("Expected three signed i32 arguments to Wasm app eval.");
        try { return evaluate(index, left, right); }
        catch (error) {
            if (error instanceof WebAssembly.RuntimeError)
                throw new WebAssembly.RuntimeError("Wasm app trapped at node index " + index + ".");
            throw error;
        }
    };
}
globalThis.bindAppWasm = bindAppWasm;

// The package already records the digest of the compiled app. Check it
// before constructing any instance, including in the offline Toolbox.
async function loadAppWasm(app) {
    const {wasm, wasmHash} = app;
    if (typeof wasm !== "string" || !wasm || typeof wasmHash !== "string" || !/^[0-9A-F]{64}$/.test(wasmHash))
        throw new TypeError("Missing Wasm app image or SHA-256 digest. Rebuild the app.");
    let raw;
    try { raw = atob(wasm); }
    catch { throw new TypeError("Invalid base64 in the embedded Wasm app."); }
    if (btoa(raw) !== wasm) throw new TypeError("Expected canonical base64 for the Wasm app.");
    if (!globalThis.crypto?.subtle)
        throw new Error("The browser cannot verify the embedded Wasm app digest.");
    const bytes = Uint8Array.from(raw, c => c.charCodeAt(0));
    const hash = new Uint8Array(await crypto.subtle.digest("SHA-256", bytes));
    if (Array.from(hash, n => n.toString(16).padStart(2, "0")).join("").toUpperCase() !== wasmHash)
        throw new TypeError("Wasm app digest mismatch. Rebuild the page with its matching module.");
    return bindAppWasm(bytes);
}
globalThis.loadAppWasm = loadAppWasm;

// A verified app still needs matching providers when the page loads it.
// Copy scheduling fields before the first event can change the caller's graph.
function snapshotAppGraph(graph, inputs, writes) {
    if (graph?.version !== 1 || !Array.isArray(graph.nodes) || !graph.nodes.length || graph.nodes.length > 256 ||
        !graph.outputs || Object.keys(graph.outputs).length !== 1 || !Object.hasOwn(graph.outputs, "result"))
        throw new TypeError("Expected a Flow v1 app with 1 to 256 nodes and one result.");
    const result = graph.outputs.result;
    const arity = {read: 0, const: 0, fail: 0, copy: 1, check: 1, write: 1, select: 3,
        add: 2, sub: 2, mul: 2, div: 2, mod: 2, less: 2};
    const prior = new Map(), unread = new Set(inputs.keys()), cancelable = new Set();
    const unwritten = new Set(Object.keys(writes));
    const nodes = [];
    for (const node of graph.nodes) {
        const {id, op, resource, guards} = node ?? {};
        if (typeof id !== "string" || !id || prior.has(id))
            throw new TypeError("Missing or duplicate Wasm app node at index " + nodes.length + ".");
        if (typeof op !== "string" || !Object.hasOwn(arity, op) || node.inputs?.length !== arity[op])
            throw new TypeError("Unsupported operation or wrong arity for " + op + " at " + id + ".");
        for (const field of ["inputs", "success", "order"]) {
            if (!Array.isArray(node[field]) || ![...node[field]].every(key => prior.has(key)))
                throw new TypeError("Expected earlier nodes in " + field + " at " + id + ".");
        }
        if (!Array.isArray(guards) || ![...guards].every(g => prior.has(g?.id) && typeof g.nonzero === "boolean"))
            throw new TypeError("Invalid app guard at " + id + ".");
        if (node.order.some(key => cancelable.has(key)))
            throw new TypeError("An order edge depends on a cancelable read at " + id + ".");
        if (op === "read") {
            if (!unread.delete(resource)) throw new TypeError("Missing or repeated input binding at " + id + ".");
            if (inputs.get(resource).cancelable) {
                if (node.order.length) throw new TypeError("Unexpected order edge for cancelable read at " + id + ".");
                cancelable.add(id);
            }
        } else if (op === "write") {
            if (typeof resource !== "string" || !Object.hasOwn(writes, resource))
                throw new TypeError("Undeclared app output at " + id + ".");
            unwritten.delete(resource);
        } else if (resource != null) throw new TypeError("Unexpected resource at " + id + ".");
        const copy = {id, op, resource, inputs: [...node.inputs], success: [...node.success], order: [...node.order],
            guards: guards.map(({id, nonzero}) => ({id, nonzero}))};
        nodes.push(copy);
        prior.set(id, copy);
    }
    if (prior.get(result)?.guards.length !== 0) throw new TypeError("Expected an unguarded app result.");
    if (unread.size || unwritten.size) throw new TypeError("App manifest declares an unused input or output.");
    return {nodes, outputs: {result}};
}

// Host for a verified, topologically ordered app graph and its matching Wasm export.
// Each invocation owns its providers and trace, including after early publication.
async function runApp(graph, manifest, evalNode, values, options = {}, onEvent = () => {}) {
    if (typeof evalNode !== "function") throw new TypeError("Missing Wasm app eval function.");
    if (typeof onEvent !== "function") throw new TypeError("onEvent must be a function.");
    if (!Array.isArray(manifest?.inputs) || !manifest.outputs || typeof manifest.outputs !== "object" ||
        Array.isArray(manifest.outputs)) throw new TypeError("Expected an app input and output manifest.");
    const { fail, ignoreCancel, onDemand } = options;
    const maxReads = options.maxReads ?? 256; // At most 256 nodes per verified app.
    if (!Number.isInteger(maxReads) || maxReads < 1 || maxReads > 256)
        throw new RangeError("maxReads must be an integer from 1 to 256");
    if (onDemand != null && typeof onDemand !== "function")
        throw new TypeError("onDemand must be a function");
    const inputs = new Map();
    for (const input of manifest.inputs) {
        const { name, delayMs = 0, cancelable = false } = input ?? {};
        if (typeof name !== "string" || !name || inputs.has(name))
            throw new TypeError("Missing or duplicate Wasm app input.");
        const value = values != null && Object.hasOwn(values, name) ? values[name] : undefined;
        if (!isAppInt(value))
            throw new RangeError(`Expected a signed 32-bit input for ${name}`);
        if (!Number.isInteger(delayMs) || delayMs < 0 || delayMs > 10_000 ||
            typeof cancelable !== "boolean" || (cancelable && !delayMs))
            throw new RangeError(`Invalid read policy for ${name}`);
        inputs.set(name, { value, delayMs, cancelable });
    }

    const { nodes, outputs } = snapshotAppGraph(graph, inputs, manifest.outputs);
    const settled = new Map();
    const running = new Map();
    const queued = new Set(); // Ready delayed reads in admission order, by node index.
    const events = [];
    const now = () => globalThis.performance?.now() ?? Date.now();
    const start = now();
    let result = null;
    let failed = false;

    function emit(kind, node, value = null, error = null) {
        const event = { kind, id: node?.id ?? null, resource: node?.resource ?? null,
            value, error, ms: now() - start };
        events.push(event);
        onEvent(event);
    }

    function settle(node, kind, value = null, error = null) {
        settled.set(node.id, { kind, value });
        if (kind === "failed") failed = true;
        emit(kind, node, value, error);
        if (node.id === outputs.result && kind === "ok") {
            result = value;
            emit("publish", node, value);
        }
    }

    // Until the predicate settles, readiness needs just the predicate but demand
    // must still account for both possible consumers of a shared provider.
    function operands(node, demand = false) {
        if (node.op !== "select") return node.inputs;
        const [condition, yes, no] = node.inputs;
        const test = settled.get(condition);
        if (test?.kind === "ok") return [test.value !== 0 ? yes : no];
        return demand && !test ? node.inputs : [condition];
    }

    function blocked(node, required) {
        return node.success.some(id => {
            const prior = settled.get(id);
            return prior && prior.kind !== "ok" && prior.kind !== "skipped";
        }) || required.some(id => settled.has(id) && settled.get(id).kind !== "ok");
    }

    const pending = id => !settled.has(id);

    function decision(node) {
        for (const guard of node.guards) {
            const test = settled.get(guard.id);
            if (!test) return "wait";
            if (test.kind !== "ok") return "blocked";
            if ((test.value !== 0) !== guard.nonzero) return "skipped";
        }
        const required = operands(node);
        if (blocked(node, required)) return "blocked";
        return node.success.some(pending) || required.some(pending) || node.order.some(pending)
            ? "wait" : "start";
    }

    // Pending outer guards still decide skip versus block. A known mismatch
    // farther inside already proves the operation will never consume its inputs.
    function inactive(node, needed) {
        for (const guard of node.guards) {
            const test = settled.get(guard.id);
            if (!test) needed.add(guard.id);
            else if (test.kind !== "ok" || (test.value !== 0) !== guard.nonzero) return true;
        }
        return false;
    }

    // Reverse graph order visits all live consumers before a producer.
    function demand() {
        const needed = new Set(Object.values(outputs));
        for (let i = nodes.length - 1; i >= 0; --i) {
            const n = nodes[i];
            if (settled.has(n.id)) {
                needed.delete(n.id);
                continue;
            }
            const observable = n.op === "read" ? !inputs.get(n.resource).cancelable :
                ["write", "opaque", "check", "fail", "div", "mod"].includes(n.op);
            if (!observable && !needed.has(n.id)) continue;
            if (inactive(n, needed)) {
                needed.delete(n.id);
                continue;
            }
            needed.add(n.id);
            if (blocked(n, operands(n))) continue;
            for (const id of n.success) needed.add(id);
            for (const id of n.order) needed.add(id);
            for (const id of operands(n, true)) needed.add(id);
        }
        return needed;
    }

    function finish(index) {
        const n = nodes[index];
        const [left, right] = operands(n);
        const a = n.op === "read" ? inputs.get(n.resource).value : settled.get(left)?.value ?? 0;
        const b = settled.get(right)?.value ?? 0;
        if (n.resource != null && n.resource === fail) settle(n, "failed", null, "injected");
        else if (n.op === "fail") settle(n, "failed", null, "explicit");
        else if (n.op === "check" && a === 0) settle(n, "failed", null, "validation");
        else if ((n.op === "div" || n.op === "mod") && b === 0)
            settle(n, "failed", null, "division by zero");
        else {
            const result = evalNode(index, a, b);
            if (!isAppInt(result))
                throw new TypeError("Expected an i32 Wasm app result at " + n.id + ".");
            settle(n, "ok", result);
        }
    }

    // Process completion callbacks on the scheduler loop. One wake-up can
    // acknowledge many cancellations without attaching a listener per race.
    const completed = [];
    let wake;
    function complete(index, canceled) {
        completed.push({ index, canceled });
        wake();
    }

    function startRead(index, delay) {
        const node = nodes[index];
        emit("start", node);
        const timer = setTimeout(() => complete(index, false), delay);
        running.set(node.id, { index, timer, requested: false });
    }

    function attempt(index) {
        if (queued.has(index)) return;
        const node = nodes[index];
        const next = decision(node);
        if (next === "wait") return;
        if (next !== "start") return settle(node, next);

        const delay = node.op === "read" && inputs.get(node.resource).delayMs;
        if (!delay) {
            emit("start", node);
            finish(index);
        } else if (running.size >= maxReads || queued.size) {
            queued.add(index);
        } else {
            startRead(index, delay);
        }
    }

    try {
        while (settled.size < nodes.length) {
            // Start eligible reads first, then advance all synchronous work. The
            // forward pass also admits reads newly enabled within this batch.
            for (let i = 0; i < nodes.length; ++i) {
                const n = nodes[i];
                if (n.op === "read" && !running.has(n.id) && !settled.has(n.id)) attempt(i);
            }
            for (let i = 0; i < nodes.length; ++i) {
                const id = nodes[i].id;
                if (!running.has(id) && !settled.has(id)) attempt(i);
            }
            if (settled.size === nodes.length) break;

            // A completion can decide a choice through several synchronous
            // steps. Recheck the whole queue before filling any released slot.
            const needed = demand();
            let dropped = false;
            for (const index of queued) {
                const node = nodes[index];
                if (inputs.get(node.resource).cancelable && !needed.has(node.id)) {
                    queued.delete(index);
                    settle(node, "canceled", null, "unused before start");
                    dropped = true;
                }
            }
            // Settle any newly blocked descendants before reporting demand.
            if (dropped) continue;
            for (const index of queued) {
                if (running.size >= maxReads) break;
                queued.delete(index);
                startRead(index, inputs.get(nodes[index].resource).delayMs);
            }
            if (!running.size) throw new Error("App graph stalled with no pending provider");

            onDemand?.([...needed]);
            const ready = new Promise(resolve => { wake = resolve; });
            for (const provider of running.values()) {
                const { index, requested } = provider;
                const node = nodes[index];
                if (requested || !inputs.get(node.resource).cancelable || needed.has(node.id)) continue;
                provider.requested = true;
                emit("cancel-request", node);
                // A request is not a settlement. An ignoring provider keeps
                // its timer and can still fail after the result is published.
                if (node.resource !== ignoreCancel) {
                    clearTimeout(provider.timer);
                    Promise.resolve().then(() => complete(index, true));
                }
            }

            await ready;
            for (const { index, canceled } of completed) {
                const node = nodes[index];
                running.delete(node.id);
                if (canceled) settle(node, "canceled");
                else finish(index);
            }
            completed.length = 0;
        }
        onDemand?.([]);
        emit("drain", { id: outputs.result }, result);
        return { result, success: result !== null && !failed, events };
    } finally {
        // A host callback or a mismatched Wasm module can throw mid-run.
        for (const provider of running.values()) clearTimeout(provider.timer);
    }
}

globalThis.runApp = runApp;
