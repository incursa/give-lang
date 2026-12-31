import {prepare, requireFields} from "./session.mjs";

// Translate the portable operations to the providers of this invocation.

const utf8 = new TextDecoder("utf-8", {fatal: true, ignoreBOM: true});
const read = "Give.Console.ReadLine", write = "Give.Console.WriteLine", send = "Give.Http.SendV3";
const resources = new Map([[read, "stdin"], [write, "stdout"], [send, "http"]]);

function validate(op) {
    if (!resources.has(op.operation) || resources.get(op.operation) !== op.resource)
        throw Error("Unsupported operation or resource");
    const fields = ["id", "operation", "resource"];
    if (op.operation === send) {
        fields.push("endpoint", "maxBytes");
        if (typeof op.endpoint !== "string" || !/^[A-Za-z][A-Za-z0-9_-]{0,63}$/.test(op.endpoint) ||
            op.maxBytes !== 16) throw Error("Unsupported HTTP contract");
    }
    requireFields(op, fields);
}

// Only a caller-supplied destination is fetched. The program's symbolic
// name is never interpreted as a URL. SendV3 carries a big-endian status
// followed by the response body for this no-headers profile.
export function get(url) {
    return async ({maxBytes}) => {
        const response = await fetch(url, {cache: "no-store", redirect: "error", credentials: "omit"});
        const packet = new Uint8Array(maxBytes + 2);
        new DataView(packet.buffer).setUint16(0, response.status);
        let length = 2;
        if (response.body) {
            for await (const chunk of response.body) {
                if (length + chunk.length > packet.length) throw Error("Response exceeds grant");
                packet.set(chunk, length);
                length += chunk.length;
            }
        }
        return packet.subarray(0, length);
    };
}

function bind(op, grants) {
    const {operation, resource} = op;
    const callback = operation === read ? grants.readLine : operation === write ? grants.writeLine
        : grants.http instanceof Map ? grants.http.get(op.endpoint) : undefined;
    if (typeof callback !== "function")
        throw Error("Missing grant for " + operation + (op.endpoint ? " " + op.endpoint : ""));
    return {
        resource,
        label: operation === send ? operation : operation.slice(5),
        capture(payload, length, buffer, reserved) {
            if (operation === write) {
                if (length < -1 || (length >= 0 && (payload < reserved || payload + length > buffer.byteLength)))
                    throw Error("Invalid write payload");
                const line = length === -1 ? String(payload) : utf8.decode(new Uint8Array(buffer, payload, length));
                return async () => {
                    await callback(line + "\n", length === -1);
                    return {status: 1, value: 0};
                };
            }
            if (payload || length) throw Error("Unexpected request payload");
            if (operation === read) return async () => {
                const line = await callback();
                if (typeof line !== "string") throw Error("Missing input");
                const n = Number(line);
                // Preserve successful consumption even if ParseInt must fail.
                return (n | 0) !== n || String(n) !== line ? {status: 5, value: 0} : {status: 1, value: n};
            };
            return async () => {
                const packet = await callback(op);
                if (!(packet instanceof Uint8Array) || packet.length > op.maxBytes + 2)
                    throw Error("Invalid HTTP packet");
                return {status: 1, value: packet.length, packet: new Uint8Array(packet)};
            };
        }
    };
}

export function load(bytes) {
    const program = prepare(bytes, validate);
    return Object.freeze({
        manifest: program.manifest,
        run: (grants = {}) => program.invoke(op => bind(op, grants), grants.log)
    });
}

export async function run(bytes, grants) {
    return load(bytes).run(grants);
}
