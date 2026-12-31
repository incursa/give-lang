// Experimental give.host v1 for trusted, closed Give Wasm images.
// The image declares requirements. Only the embedding supplies providers.
const utf8 = new TextDecoder("utf-8", {fatal: true});
const recordBytes = 12, packetBytes = 18;
const faults = new Map([[-1, "Invalid transition"], [-2, "Overflow"], [-3, "Provider failure"],
    [-4, "Invalid HTTP response"], [-5, "Expected a signed decimal integer"]]);

export function requireFields(value, fields) {
    if (!value || typeof value !== "object" || Object.keys(value).length !== fields.length ||
        !fields.every(key => Object.hasOwn(value, key))) throw Error("Invalid give.host descriptor");
}

// A prepared program can be invoked more than once. Each invocation gets
// private Wasm memory, bindings, occurrence IDs and in-flight operations.
export function prepare(bytes, validate) {
    const module = new WebAssembly.Module(bytes);
    const sections = WebAssembly.Module.customSections(module, "give.host");
    if (sections.length !== 1) throw Error("Expected one give.host section");
    const manifest = JSON.parse(utf8.decode(sections[0]));
    requireFields(manifest, ["version", "entry", "operations"]);
    if (manifest.version !== 1) throw Error("Unsupported give.host version");
    if (typeof manifest.entry !== "string" || !manifest.entry.endsWith(".main") ||
        !Array.isArray(manifest.operations)) throw Error("Invalid give.host entry");
    const ids = new Set();
    for (const op of manifest.operations) {
        if (!Number.isInteger(op?.id) || op.id <= 0 || op.id > 0x7fffffff || ids.has(op.id))
            throw Error("Invalid or duplicate occurrence ID");
        ids.add(op.id);
        validate(op);
        Object.freeze(op);
    }
    Object.freeze(manifest.operations);
    Object.freeze(manifest);
    const exports = WebAssembly.Module.exports(module);
    if (WebAssembly.Module.imports(module).length || exports.length !== 3 ||
        !["memory", "start", "complete"].every(key => exports.some(e =>
            e.name === key && e.kind === (key === "memory" ? "memory" : "function"))))
        throw Error("Incompatible give.host module");
    const digest = crypto.subtle.digest("SHA-256", bytes).then(hash =>
        Array.from(new Uint8Array(hash), b => b.toString(16).padStart(2, "0")).join(""));
    return Object.freeze({
        manifest,
        async invoke(bind, log = () => {}) {
            // Link all requirements before executing any device operation.
            const links = new Map(manifest.operations.map(op => [op.id, bind(op)]));
            const app = new WebAssembly.Instance(module).exports;
            if (app.start.length !== 0 || app.complete.length !== 3 ||
                !(app.memory.buffer instanceof ArrayBuffer)) throw Error("Incompatible give.host instance");
            log("sha256 " + await digest);
            return drive(app, links, log);
        }
    });
}

function drive(app, links, log) {
    const reserved = Math.max(packetBytes, recordBytes * links.size);
    const done = Promise.withResolvers();
    const pending = new Set();
    let stopped = false;
    function abort(error) {
        stopped = true;
        done.reject(error);
    }
    function turn(reply) {
        if (!Array.isArray(reply) || reply.length !== 2 || !reply.every(Number.isInteger))
            throw Error("Invalid turn");
        const [state, value] = reply;
        if (state !== 0) {
            if (pending.size) throw Error("Unsettled operation");
            if (state !== 8) throw Error(faults.get(state) ?? "Unknown module state");
            stopped = true;
            log("result " + value);
            done.resolve(value);
            return;
        }
        if (value < 0 || value > links.size || reserved > app.memory.buffer.byteLength)
            throw Error("Invalid request count");
        // The packet window and request records overlap. Validate the
        // entire turn and snapshot outgoing text before any callbacks.
        const view = new DataView(app.memory.buffer);
        const batch = [];
        for (let i = 0; i < value; ++i) {
            const offset = recordBytes * i;
            const id = view.getInt32(offset, true);
            const link = links.get(id);
            if (!link || pending.has(link.resource)) throw Error("Unknown, repeated or conflicting request");
            links.delete(id);
            pending.add(link.resource);
            const dispatch = link.capture(view.getInt32(offset + 4, true), view.getInt32(offset + 8, true),
                view.buffer, reserved);
            batch.push({id, link, dispatch});
        }
        if (!pending.size) throw Error("Stalled invocation");
        for (const request of batch) perform(request).catch(abort);
    }
    async function perform({id, link, dispatch}) {
        log("start " + link.label);
        let reply;
        try {
            reply = await dispatch();
        } catch {
            reply = {status: 3, value: 0};
        }
        if (stopped) return;
        pending.delete(link.resource);
        log((reply.status === 3 ? "failed " : "finish ") + link.label);
        if (reply.packet) new Uint8Array(app.memory.buffer, 0, packetBytes).set(reply.packet);
        turn(app.complete(id, reply.status, reply.value));
    }
    turn(app.start());
    return done.promise;
}
