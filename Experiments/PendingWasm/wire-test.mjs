// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Read the fixture ABI independently of the host driver. These callers use
// one ordered receiver per resource, so each can issue once in a turn.
import assert from "node:assert/strict";

const utf8 = new TextDecoder("utf-8", {fatal: true, ignoreBOM: true});
const contracts = {
    stdin: {operation: "Give.Console.ReadLine"},
    stdout: {operation: "Give.Console.WriteLine"},
    http: {operation: "Give.Http.SendV3", endpoint: "price", maxBytes: 16}
};

export function fixture(mod) {
    const sections = WebAssembly.Module.customSections(mod, "give.host");
    assert.equal(sections.length, 1);
    const manifest = JSON.parse(utf8.decode(sections[0]));
    const {operations} = manifest;
    assert.deepEqual(manifest, {version: 1, entry: "Calculator.main", operations});
    const ids = new Map();
    for (const [index, record] of operations.entries()) {
        const {id, resource} = record;
        assert(id > 0 && (id | 0) === id && !ids.has(id));
        assert(Object.hasOwn(contracts, resource));
        assert.deepEqual(record, {id, resource, ...contracts[resource]});
        ids.set(id, index);
    }

    function instantiate() {
        const app = new WebAssembly.Instance(mod).exports;
        assert(!(app.memory.buffer instanceof SharedArrayBuffer));
        const issued = new Set();
        function turn(pair) {
            const [state, count] = pair;
            assert.equal(pair.length, 2);
            if (state !== 0) return pair;
            assert(Number.isInteger(count) && count >= 0 && count <= operations.length);
            const view = new DataView(app.memory.buffer, 0, count * 12);
            const requests = {};
            let previous = -1;
            for (let i = 0; i < view.byteLength; i += 12) {
                const id = view.getInt32(i, true);
                const payload = view.getInt32(i + 4, true);
                const length = view.getInt32(i + 8, true);
                assert(ids.has(id) && !issued.has(id), "unknown or repeated request ID " + id);
                issued.add(id);
                const index = ids.get(id);
                assert(index > previous, "requests out of model order");
                previous = index;
                const {resource} = operations[index];
                assert(!Object.hasOwn(requests, resource));
                requests[resource] = id;
                if (resource === "stdout") {
                    if (length === -1) requests.line = payload;
                    else {
                        assert(length >= 0 && payload >= Math.max(view.byteLength, 18));
                        requests.line = utf8.decode(new Uint8Array(app.memory.buffer, payload, length));
                    }
                } else assert.deepEqual([payload, length], [0, 0]);
            }
            return requests;
        }
        return {
            memory: app.memory,
            start: () => turn(app.start()),
            complete: (id, status = 1, value = 0) => turn(app.complete(id, status, value))
        };
    }
    return {instantiate, resources: operations.map(op => op.resource)};
}
