// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Standalone GIVETB01 reader. The enclosing application approves the directory
// pin and the complete ordered vector of typed references before deployment.
(() => {
    "use strict";

    const MiB = 1 << 20;
    const defaults = Object.freeze({blobs:1024, bindings:65536, blobBytes:16 * MiB,
        storedBytes:32 * MiB, referencedBytes:256 * MiB});
    const domain = new TextEncoder().encode("FrozenResources/reference/1\0");
    const rawBytesTypeId = "9a687c5efbb13a6bab8e6f14d30f5e5d7b5e34851e95757ad366835286aa7244";
    const digits = Array.from({length:256}, (_, n) => n.toString(16).padStart(2, "0"));
    const hex = bytes => Array.from(bytes, b => digits[b]).join("");
    const hash = async bytes => hex(new Uint8Array(await crypto.subtle.digest("SHA-256", bytes)));

    class LimitError extends RangeError {
        constructor(resource, required, limit) {
            super(`Frozen table needs ${required} ${resource}, limit ${limit}.`);
            this.name = "LimitError";
            Object.assign(this, {resource, required, limit});
        }
    }

    function check(ok, message) {
        if (!ok) throw new Error(message);
    }

    // Normalize cross-realm views and Node Buffers without calling a provider's
    // slice/set methods or trusting shadowed length, offset or buffer fields.
    const typed = Object.getPrototypeOf(Uint8Array.prototype);
    const getter = key => Object.getOwnPropertyDescriptor(typed, key).get;
    function octets(value) {
        if (getter(Symbol.toStringTag).call(value) !== "Uint8Array")
            throw new TypeError("Expected Uint8Array.");
        return new Uint8Array(getter("buffer").call(value), getter("byteOffset").call(value),
            getter("length").call(value));
    }

    function bounds(ok, code = 3n) {
        if (!ok) throw Object.assign(new RangeError("Frozen byte range out of bounds."), {code});
    }

    function view(data, start, count) {
        function read(i, code) {
            bounds(Number.isInteger(i) && i >= 0 && i < count, code);
            return data[start + i];
        }
        return Object.freeze({
            count,
            at(i) { return read(i, 3n); },
            byteAt(i) { return read(i, 5n); },
            slice(offset, length) {
                bounds(Number.isInteger(offset) && offset >= 0 && offset <= count &&
                    Number.isInteger(length) && length >= 0 && length <= count - offset);
                return view(data, start + offset, length);
            },
            copyTo(destination) {
                octets(destination).set(data.subarray(start, start + count));
            },
            toArray() {
                if (count > MiB) throw new RangeError("Frozen copy exceeds 1 MiB.");
                return data.slice(start, start + count);
            }
        });
    }

    function matches(ref, expected) {
        return ref.id === expected?.id && ref.typeId === expected?.typeId;
    }

    const loaded = new WeakSet();

    function table(pin, blobs, slots, storedBytes, referencedBytes) {
        function lookup(slot) {
            if (!Number.isInteger(slot) || slot < 0 || slot >= slots.length)
                throw new RangeError("Invalid frozen slot.");
            return slots[slot];
        }
        return Object.freeze({
            pin, blobCount:blobs.size, bindingCount:slots.length, storedBytes, referencedBytes,
            referenceAt(slot) { return lookup(slot).ref; },
            lengthAt(slot) { return lookup(slot).length; },
            resolve(slot, expected) {
                const {ref, blob, offset, length} = lookup(slot);
                check(matches(ref, expected), "Wrong frozen binding at " + slot + ".");
                return view(blob.data, offset, length);
            }
        });
    }

    function load(frame, pin, expected, limits = {}) {
        return admit(frame, pin, expected, limits);
    }

    // A standalone table requires the independent vector. For a deployed
    // reader the external reader pin commits to that vector and the code.
    async function admit(frame, pin, expected, limits = {}, reader) {
        check(globalThis.crypto?.subtle, "Frozen tables require Web Crypto.");
        check(typeof pin === "string" && /^[0-9a-f]{64}$/.test(pin), "Expected lowercase SHA-256.");
        if (!limits || typeof limits !== "object" || Array.isArray(limits)) throw new TypeError("Invalid limits.");
        const policy = {...defaults};
        for (const key of Reflect.ownKeys(limits)) {
            const n = limits[key];
            if (!Object.hasOwn(defaults, key) || !Number.isSafeInteger(n) || n < 0)
                throw new TypeError("Invalid frozen limit.");
            policy[key] = n;
        }
        function allow(key, n) {
            if (n > policy[key]) throw new LimitError(key, n, policy[key]);
        }

        const input = octets(frame);
        const header = input.slice(0, 16);
        check(header.length === 16 && String.fromCharCode(...header.subarray(0, 8)) === "GIVETB01",
            "Invalid frozen header.");
        const counts = new DataView(header.buffer);
        const count = counts.getInt32(8, true), uses = counts.getInt32(12, true);
        check(count >= 0 && count <= 4096 && uses >= count && uses <= 65536 &&
            (count === 0) === (uses === 0), "Invalid frozen counts.");
        allow("blobs", count);
        allow("bindings", uses);
        if (reader) check(uses > 0 && uses <= 256, "Invalid frozen input count.");
        else check(Array.isArray(expected) && expected.length === uses, "Wrong frozen binding count.");

        const rows = 16 + count * 40, size = rows + uses * 112;
        check(input.length >= size, "Truncated frozen directory.");
        const directory = new Uint8Array(size);
        directory.set(header);
        directory.set(input.subarray(16, size), 16);
        const fields = new DataView(directory.buffer);
        const idAt = pos => hex(directory.subarray(pos, pos + 32));
        function integer(pos, max, message) {
            const n = fields.getBigInt64(pos, true);
            check(n >= 0n && n <= BigInt(max), message);
            return Number(n);
        }

        let stored = 0, referenced = 0, previous = "";
        const blobs = new Map(), slots = [];
        for (let pos = 16; pos < rows; pos += 40) {
            const digest = idAt(pos);
            check(digest > previous, "Duplicate or unordered frozen blob.");
            previous = digest;
            const length = integer(pos + 32, 256 * MiB, "Invalid frozen blob length.");
            stored += length;
            check(stored <= 1024 * MiB, "Frozen storage limit.");
            allow("blobBytes", length);
            blobs.set(digest, {length, used:false});
        }
        // Check all expected bindings synchronously, including dormant uses.
        for (let i = 0, pos = rows; i < uses; i++, pos += 112) {
            const ref = Object.freeze({id:idAt(pos), typeId:idAt(pos + 32)});
            if (!reader) check(matches(ref, expected[i]), "Wrong frozen binding at " + i + ".");
            const blob = blobs.get(idAt(pos + 64));
            check(blob, "Unknown frozen blob.");
            const offset = integer(pos + 96, blob.length, "Invalid frozen offset.");
            const length = integer(pos + 104, blob.length - offset, "Invalid frozen window.");
            referenced += length;
            check(referenced <= 256 * 1024 * MiB, "Frozen reference limit.");
            blob.used = true;
            slots.push({ref, blob, offset, length});
        }
        for (const blob of blobs.values()) check(blob.used, "Unreferenced frozen blob.");
        allow("storedBytes", stored);
        allow("referencedBytes", referenced);
        check(input.length === size + stored, "Wrong frozen payload length.");
        const result = table(pin, blobs, slots, stored, referenced);
        const bytes = reader && await verifyReaderPin(reader.plan, result, reader.pin);
        check(await hash(directory) === pin, "Unapproved frozen table.");
        const descriptor = new Uint8Array(domain.length + 80);
        descriptor.set(domain);
        for (let i = 0, pos = rows; i < uses; i++, pos += 112) {
            descriptor.set(directory.subarray(pos + 32, pos + 112), domain.length);
            check(await hash(descriptor) === slots[i].ref.id, "Frozen reference identity mismatch.");
        }

        // Allocate resident bytes only after all metadata and policy checks.
        // Hash the exact private copy retained by each view.
        let pos = size;
        for (const [digest, blob] of blobs) {
            const data = input.slice(pos, pos + blob.length);
            check(data.length === blob.length && await hash(data) === digest, "Frozen payload digest mismatch.");
            blob.data = data;
            pos += blob.length;
        }
        loaded.add(result);
        return reader ? {bytes, table:result} : result;
    }

    async function openReader(plan, source, pin, limits) {
        if (loaded.has(source)) {
            check(limits === undefined, "Set limits when loading the frozen table.");
            return {bytes:await verifyReaderPin(plan, source, pin), table:source};
        }
        const frame = source?.frame;
        check(frame !== undefined, "Expected a verified table or frozen frame.");
        return admit(frame, source.tablePin, null, limits, {plan, pin});
    }

    // Return the same snapshot that was hashed. The host must supply the exact
    // ScalarPlan.Write() UTF-8 bytes, including its original escaping.
    async function verifyReaderPin(plan, table, pin) {
        check(typeof pin === "string" && /^[0-9a-f]{64}$/.test(pin), "Expected lowercase reader SHA-256.");
        const input = octets(plan);
        check(input.length <= 16 * MiB, "Scalar document exceeds 16 MiB.");
        const count = table.bindingCount;
        check(count > 0 && count <= 256, "Invalid frozen input count.");
        const tag = new TextEncoder().encode("give.frozen.reader.v1");
        // Three framed fields, one count and two framed digests per slot.
        const bytes = new Uint8Array(16 + tag.length + input.length + 32 + count * 72);
        const fields = new DataView(bytes.buffer);
        let pos = 0;
        function int(n) { fields.setUint32(pos, n, true); pos += 4; }
        function field(data) {
            int(data.length);
            bytes.set(data, pos);
            pos += data.length;
        }
        function digest(value) {
            int(32);
            for (let i = 0; i < 64; i += 2) bytes[pos++] = parseInt(value.slice(i, i + 2), 16);
        }
        field(tag);
        field(input);
        const snapshot = bytes.subarray(pos - input.length, pos);
        digest(table.pin);
        int(count);
        for (let i = 0; i < count; i++) {
            const ref = table.referenceAt(i);
            check(ref.typeId === rawBytesTypeId, "Expected a raw bytes binding.");
            digest(ref.id);
            digest(ref.typeId);
        }
        check(await hash(bytes) === pin, "Unapproved frozen reader.");
        return snapshot;
    }

    globalThis.GiveFrozen = Object.freeze({load, openReader, rawBytesTypeId, defaults, LimitError});
})();
