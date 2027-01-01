// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Standalone Give interpreter and optional Wasm stage compiler for ordered records, fixed segments and packets.
(() => {
    "use strict";

    function check(condition, message) {
        if (!condition) throw new Error(message);
    }

    // Accept the wire bytes, not a parsed object. JSON.parse alone loses duplicate
    // keys, the source spelling of numbers and the original sizes of nested plans.
    function document(bytes) {
        check(bytes instanceof Uint8Array && bytes.length <= 3 << 20, "Expected up to 3 MiB of pipeline bytes.");
        let text;
        try { text = new TextDecoder("utf-8", { fatal: true, ignoreBOM: true }).decode(bytes); }
        catch { throw new Error("Invalid pipeline UTF-8."); }
        let i = 0;
        function skip() {
            while (i < text.length && /[ \r\n\t]/.test(text[i])) i++;
        }
        function expect(c) {
            check(text[i] === c, "Invalid pipeline JSON at offset " + i + ".");
            i++;
        }
        function string() {
            const start = i;
            expect('"');
            while (i < text.length && text[i] !== '"') i += text[i] === "\\" ? 2 : 1;
            expect('"');
            let s;
            try { s = JSON.parse(text.slice(start, i)); }
            catch { throw new Error("Invalid JSON string at offset " + start + "."); }
            check(!/[\uD800-\uDFFF]/u.test(s), "Invalid UTF-16 in pipeline.");
            return s;
        }
        const integer = /-?(?:0|[1-9][0-9]*)/y;
        function value(depth) {
            check(depth <= 64, "Pipeline JSON nesting limit exceeded.");
            if (text[i] === '"') return string();
            if (text.startsWith("null", i)) { i += 4; return null; }
            if (text[i] === "{" || text[i] === "[") {
                const array = text[i++] === "[";
                const result = array ? [] : Object.create(null);
                const end = array ? "]" : "}";
                // v2 segment documents have twelve keys, activities have ten.
                const maxEntries = array ? 256 : (depth === 0 ? 12 : 10);
                skip();
                for (let count = 0; text[i] !== end; count++) {
                    check(count < maxEntries, "Too many pipeline entries.");
                    if (count) { expect(","); skip(); }
                    if (array) result.push(value(depth + 1));
                    else {
                        const key = string();
                        check(!Object.hasOwn(result, key), "Duplicate pipeline property.");
                        skip();
                        expect(":");
                        skip();
                        const start = i;
                        result[key] = value(depth + 1);
                        if ((depth === 0 && ["range", "map", "filter", "predicate"].includes(key)) ||
                            (depth === 2 && key === "body")) {
                            const limit = key === "range" ? 8192 : 1 << 20;
                            check(new TextEncoder().encode(text.slice(start, i)).length <= limit, key + " exceeds byte limit.");
                        }
                    }
                    skip();
                }
                expect(end);
                return result;
            }
            integer.lastIndex = i;
            const match = integer.exec(text);
            check(match, "Expected integer at offset " + i + ".");
            i = integer.lastIndex;
            const n = Number(match[0]);
            check(n >= -2147483648 && n <= 2147483647, "Integer outside int32.");
            return n | 0;
        }
        skip();
        const root = value(0);
        skip();
        check(i === text.length, "Trailing pipeline data.");
        return root;
    }

    function fields(obj, names, where) {
        const keys = names.split(" ");
        check(obj !== null && typeof obj === "object" && !Array.isArray(obj) &&
            Object.keys(obj).length === keys.length && keys.every(key => Object.hasOwn(obj, key)),
            "Invalid fields in " + where + ".");
    }

    // All slots are checked, including those that a particular record won't demand.
    function validateMap(map, role) {
        fields(map, "schema order input output item", role);
        fields(map.item, "schema exports", role + " item");
        const entries = map.item.exports;
        check(map.schema === "monad.map.v1" && map.order === "input" && map.input === "int" &&
            map.output === "int" && map.item.schema === "monad.computation.v1" &&
            Array.isArray(entries) && entries.length === 1, "Expected closed integer " + role + ".");
        fields(entries[0], "name plan", role + " export");
        const plan = entries[0].plan;
        fields(plan, "steps roots result", role + " plan");
        const { steps, roots, result } = plan;
        check(entries[0].name === "Item" && Array.isArray(steps) && steps.length >= 1 &&
            Number.isInteger(result) && result >= 1 && result <= steps.length &&
            Array.isArray(roots) && roots.length === 1 && roots[0] === result, "Invalid " + role + " root.");
        const slots = [null];
        for (const step of steps) {
            const id = slots.length;
            const where = role + " slot " + id;
            fields(step, "activity previous", where);
            const a = step.activity;
            fields(a, "id form name type inputs guards after effect resource literal", where);
            const { form, name, inputs, guards, after, literal } = a;
            const earlier = n => Number.isInteger(n) && n > 0 && n < id;
            check(a.id === id && a.type === "int" && a.effect === "pure" && a.resource === null &&
                step.previous === null && Array.isArray(inputs) && Array.isArray(guards) && Array.isArray(after) &&
                after.every(earlier) && new Set(after).size === after.length, "Invalid " + where + ".");
            const valid = id === 1 ? form === "argument" && name === "Parameter" && literal === 0 &&
                    !inputs.length && !guards.length && !after.length :
                form === "constant" ? name === "Const" && Number.isInteger(literal) && !inputs.length :
                form === "select" ? name === "Select" && literal === null && inputs.length === 3 :
                form === "apply" && literal === null && (name === "Copy" ? inputs.length === 1 :
                    ["Add", "Sub", "Mul", "Div", "Mod", "Less",
                     "BitAnd", "BitOr", "BitXor", "Shl", "Shr", "Ushr",
                     "RotateLeft", "RotateRight"].includes(name) && inputs.length === 2);
            check(valid, "Unsupported operation at " + where + ".");
            const visible = (n, scope) => slots[n].guards.every((g, j) => scope[j] === g);
            for (const [j, g] of guards.entries()) {
                const n = Number.isInteger(g) ? Math.abs(g) : 0;
                check(earlier(n) && visible(n, guards.slice(0, j)), "Invalid guard at " + where + ".");
            }
            for (const [j, n] of inputs.entries()) {
                const scope = form === "select" && j ? [...guards, j === 1 ? inputs[0] : -inputs[0]] : guards;
                check(earlier(n) && visible(n, scope), "Invalid input at " + where + ".");
            }
            slots.push(a);
        }
        check(!slots[result].guards.length, "Guarded " + role + " result.");
        return { slots, result };
    }

    function evaluate({ slots, result, checked }, argument) {
        // undefined = not demanded yet, null = skipped, number = computed.
        const memo = new Array(slots.length);
        function get(id) {
            if (memo[id] !== undefined) return memo[id];
            const a = slots[id];
            for (const g of a.guards)
                if ((required(Math.abs(g)) !== 0) !== (g > 0)) return memo[id] = null;
            for (const n of a.after) get(n);
            const [x, y, z] = a.inputs;
            let v;
            switch (a.name) {
                case "Parameter": v = argument; break;
                case "Const": v = a.literal; break;
                case "Copy": v = required(x); break;
                case "Select": v = required(required(x) !== 0 ? y : z); break;
                case "Less": v = required(x) < required(y) ? 1 : 0; break;
                case "BitAnd": v = required(x) & required(y); break;
                case "BitOr": v = required(x) | required(y); break;
                case "BitXor": v = required(x) ^ required(y); break;
                case "Shl": case "Shr": case "Ushr": case "RotateLeft": case "RotateRight": {
                    const value = required(x), count = required(y);
                    check(count >= 0 && count < 32, "invalid shift count");
                    v = a.name === "RotateLeft" ? (value << count) | (value >>> (32 - count)) :
                        a.name === "RotateRight" ? (value >>> count) | (value << (32 - count)) :
                        a.name === "Shl" ? value << count :
                        a.name === "Shr" ? value >> count : (value >>> count) | 0;
                    break;
                }
                case "Add": v = required(x) + required(y); break;
                case "Sub": v = required(x) - required(y); break;
                case "Mul":
                    // All in-range products are exact. Any wider product outside
                    // JS's safe integer range is necessarily an i32 overflow.
                    v = checked ? required(x) * required(y) : Math.imul(required(x), required(y));
                    break;
                case "Div":
                case "Mod": {
                    const left = required(x), right = required(y);
                    check(right !== 0, "division by zero");
                    v = a.name === "Div" ? left / right : left % right;
                    break;
                }
            }
            if (checked) check(v >= -2147483648 && v <= 2147483647, "integer overflow");
            return memo[id] = v | 0;
        }
        function required(id) {
            const value = get(id);
            check(value !== null, "Skipped map operand " + id + ".");
            return value;
        }
        return required(result);
    }

    // Compile a verified stage, including lazy demand, into a private module.
    // Function zero clears memo flags. Each slot has its own (i32) -> i32
    // function with index = slot id. All calls go to earlier slots.
    function wasmStage({ slots, result, checked }) {
        // Unsigned LEB128 for indices and lengths, signed for i32 literals.
        function leb(n, signed = false) {
            const out = [];
            while (true) {
                const byte = n & 127;
                n >>= 7;
                if (n === (signed && (byte & 64) ? -1 : 0)) return [...out, byte];
                out.push(byte | 128);
            }
        }
        const call = id => [0x20, 0, 0x10, ...leb(id)]; // local.get argument, call
        const binary = { Add: 0x6a, Sub: 0x6b, Mul: 0x6c, Mod: 0x6f, Less: 0x48,
            BitAnd: 0x71, BitOr: 0x72, BitXor: 0x73, Shl: 0x74, Shr: 0x75, Ushr: 0x76,
            RotateLeft: 0x77, RotateRight: 0x78 };
        const wide = { Add: 0x7c, Sub: 0x7d, Mul: 0x7e, Div: 0x7f };
        const globals = [], reset = [0], bodies = [];
        // A private fault flag distinguishes an explicit overflow trap from
        // division by zero without depending on engine-specific diagnostics.
        const fault = 2 * (slots.length - 1);
        for (let id = 1; id < slots.length; ++id) {
            const a = slots[id];
            const flag = leb(2 * id - 2), value = leb(2 * id - 1);
            // Two private mutable i32 globals, initially zero. Always clear
            // flags on entry, including after a previous invocation trapped.
            for (let i = 0; i < 2; ++i) globals.push(0x7f, 1, 0x41, 0, 0x0b);
            reset.push(0x41, 0, 0x24, ...flag);
            const widen = checked && Object.hasOwn(wide, a.name);
            const body = widen ? [1, 1, 0x7e] : [0]; // optional local 1: i64
            body.push(0x23, ...flag, 0x45, 0x04, 0x40, 0x02, 0x7f); // if not memoized, block returning i32
            for (const g of a.guards) {
                // Branch out with a neutral zero on mismatch. Validation
                // ensures no value consumer can observe a skipped slot.
                body.push(0x41, 0, ...call(Math.abs(g)));
                if (g > 0) body.push(0x45); // eqz
                body.push(0x0d, 0, 0x1a); // br_if block, else drop zero
            }
            for (const n of a.after) body.push(...call(n), 0x1a);
            const [x, y, z] = a.inputs;
            if (widen) {
                // Widen both operands. Signed i32 arithmetic fits in i64.
                // If sign-extending the narrowed answer changes it, trap.
                body.push(...call(x), 0xac, ...call(y), 0xac, wide[a.name],
                    0x22, 1, 0x20, 1, 0xa7, 0xac, 0x52, // tee 1, get 1, wrap, extend, ne
                    0x04, 0x40, 0x41, 1, 0x24, ...leb(fault), 0x00, 0x0b,
                    0x20, 1, 0xa7);
            } else switch (a.name) {
                case "Parameter": body.push(0x20, 0); break;
                case "Const": body.push(0x41, ...leb(a.literal, true)); break;
                case "Copy": body.push(...call(x)); break;
                case "Select":
                    body.push(...call(x), 0x04, 0x7f, ...call(y), 0x05, ...call(z), 0x0b);
                    break;
                case "Shl": case "Shr": case "Ushr": case "RotateLeft": case "RotateRight":
                    // Wasm masks shift and rotation counts. Reject negatives and counts >= 32
                    // using one unsigned comparison, then reuse the memoized RHS.
                    body.push(...call(x), ...call(y), 0x41, 32, 0x4f, 0x04, 0x40,
                        0x41, 2, 0x24, ...leb(fault), 0x00, 0x0b, ...call(y), binary[a.name]);
                    break;
                case "Div":
                    // Sign-extend to i64 so MIN / -1 wraps instead of trapping.
                    body.push(...call(x), 0xac, ...call(y), 0xac, 0x7f, 0xa7);
                    break;
                default: body.push(...call(x), ...call(y), binary[a.name]);
            }
            // End block, store result, mark settled, end if, return saved result.
            body.push(0x0b, 0x24, ...value, 0x41, 1, 0x24, ...flag, 0x0b, 0x23, ...value, 0x0b);
            bodies.push(...leb(body.length), ...body);
        }
        {
            globals.push(0x7f, 1, 0x41, 0, 0x0b);
            reset.push(0x41, 0, 0x24, ...leb(fault));
        }
        reset.push(...call(result), 0x0b);
        const module = [0, 97, 115, 109, 1, 0, 0, 0];
        function section(id, data) {
            module.push(id, ...leb(data.length));
            for (const byte of data) module.push(byte);
        }
        section(1, [1, 0x60, 1, 0x7f, 1, 0x7f]);
        section(3, [...leb(slots.length), ...slots.map(() => 0)]);
        section(6, [...leb(fault + 1), ...globals]);
        const exports = [2, 3, 114, 117, 110, 0, 0]; // run
        exports.push(5, 102, 97, 117, 108, 116, 3, ...leb(fault)); // fault
        section(7, exports);
        section(10, [...leb(slots.length), ...leb(reset.length), ...reset, ...bodies]);
        const { run, fault: overflow } = new WebAssembly.Instance(new WebAssembly.Module(Uint8Array.from(module))).exports;
        return argument => {
            try { return run(argument); }
            catch (error) {
                if (error instanceof WebAssembly.RuntimeError)
                    throw new Error(overflow.value === 2 ? "invalid shift count" : overflow.value ? "integer overflow" : "division by zero");
                throw error;
            }
        };
    }

    function prefix(bytes, from) {
        const lf = bytes.indexOf(10, from);
        return lf === -1 ? bytes.length : lf + 1;
    }

    function contentLength(record) {
        let n = record.length;
        if (record[n - 1] === 10) n--;
        if (record[n - 1] === 13) n--;
        return n;
    }

    function status(record) {
        const n = contentLength(record);
        check(n >= 3 && record[0] >= 49 && record[0] <= 53 &&
            record[1] >= 48 && record[1] <= 57 && record[2] >= 48 && record[2] <= 57 &&
            (n === 3 || record[3] === 32), "Expected 100..599.");
        return 100 * (record[0] - 48) + 10 * (record[1] - 48) + record[2] - 48;
    }

    function int32(record) {
        const n = contentLength(record);
        const invalid = "Expected a canonical signed 32-bit decimal integer.";
        check(n > 0 && n <= 11, invalid);
        // Compare the entire byte sequence to the canonical decimal spelling.
        const raw = String.fromCharCode(...record.subarray(0, n));
        const value = Number(raw) | 0;
        check(String(value) === raw, invalid);
        return value;
    }

    const operations = Object.freeze({
        "Lines.NextBlock": bytes => prefix(bytes, 32768),
        "Lines.NextLine": bytes => prefix(bytes, 0),
        "Http.Status": status,
        "Numbers.Int32": int32
    });

    function contract(op, name, failure) {
        fields(op, "name input output effect ownership failure cancellation", name);
        check(op.name === name && op.input === "bytes" && op.output === "int" && op.effect === "pure" &&
            op.ownership === "borrowed-call" && op.failure === failure && op.cancellation === "between-calls",
            "Invalid contract for " + name + ".");
    }

    function kernel(graph, wasm) {
        return wasm ? wasmStage(graph) : value => evaluate(graph, value);
    }

    function isSegmentSchema(schema) {
        return schema === "give.segments.v1" || schema === "give.segments.v2";
    }

    function stagesFor(doc, wasm) {
        const isSegment = isSegmentSchema(doc.schema);
        const explicit = isSegment || doc.schema === "monad.pipeline.v3";
        const stages = doc.schema === "monad.pipeline.v1" ? [
            ...(doc.filter === null ? [] : [{ kind: "filter", body: doc.filter }]),
            { kind: "map", body: doc.map }
        ] : doc.stages;
        check(Array.isArray(stages) && stages.length <= 32, "Expected at most 32 stages.");
        const graphs = stages.map((stage, i) => {
            fields(stage, explicit ? "kind body arithmetic" : "kind body", "stage " + i);
            check(stage.kind === "map" || stage.kind === "filter", "Invalid stage kind.");
            const arithmetic = explicit ? stage.arithmetic : "wrap-i32";
            check(arithmetic === "wrap-i32" || arithmetic === "checked-i32", "Invalid stage arithmetic.");
            const graph = validateMap(stage.body, stage.kind + " stage " + i);
            return { ...graph, checked: arithmetic === "checked-i32" };
        });
        check(isSegment || stages.some(s => s.kind === "map"), "At least one map stage is required.");
        const kernels = graphs.map(graph => kernel(graph, wasm));
        return value => {
            for (let i = 0; i < stages.length; i++) {
                const item = kernels[i](value);
                if (stages[i].kind === "map") value = item;
                else if (item === 0) return null;
            }
            return value;
        };
    }

    function segments(doc, wasm) {
        const v2 = doc.schema === "give.segments.v2";
        const keys = "schema contract ownership tail width reduction predicate stages take output";
        fields(doc, v2 ? keys + " slice predicateArithmetic" : keys, "segments");
        const { width, reduction, take } = doc;
        const packets = v2 && doc.contract === "Give.Segments.Packets.v1";
        check((packets || doc.contract === "Give.Segments.Fixed.v1") && doc.ownership === "borrowed-call" &&
            doc.tail === "reject-demanded" && doc.output === "indexed", "Invalid segment contract.");
        check(Number.isInteger(width) && width >= 1 && width <= 1048576, "Invalid segment width.");
        const slice = v2 ? doc.slice : null;
        if (slice !== null) {
            fields(slice, "offset length", "slice");
            const { offset, length } = slice;
            check(Number.isInteger(offset) && offset >= 0 && Number.isInteger(length) && length >= 0 &&
                offset + length <= width, "Invalid segment slice.");
        }

        const hasPredicate = doc.predicate !== null;
        check(hasPredicate ? reduction === "countWhere" : reduction === "sumBytes" || (v2 && reduction === "lengths"),
            "Invalid segment reduction or predicate.");
        const graph = hasPredicate ? validateMap(doc.predicate, "predicate") : null;
        if (v2) {
            const mode = doc.predicateArithmetic;
            check(hasPredicate ? mode === "wrap-i32" || mode === "checked-i32" : mode === null,
                "Invalid predicate arithmetic.");
            if (graph) graph.checked = mode === "checked-i32";
        }
        const apply = stagesFor(doc, wasm);
        const predicate = graph && kernel(graph, wasm);

        return input => {
            check(input instanceof Uint8Array, "Expected Uint8Array input.");
            const output = [];
            const view = packets ? new DataView(input.buffer, input.byteOffset, input.byteLength) : null;
            let cursor = 0;
            for (let index = 0; output.length !== take && cursor < input.length; index++) {
                let length = width;
                if (packets) {
                    check(input.length - cursor >= 4, "Incomplete packet header at byte " + cursor + ".");
                    length = view.getUint32(cursor, true);
                    check(length <= width, "Packet exceeds width at byte " + cursor + ".");
                    cursor += 4;
                }
                // Demand the complete frame before exposing any selected bytes.
                const payload = cursor;
                cursor += length;
                check(cursor <= input.length, "Incomplete segment at byte " + payload + ".");
                const start = payload + (slice?.offset ?? 0);
                const end = slice ? start + slice.length : cursor;
                check(end <= cursor, "Slice exceeds segment at byte " + payload + ".");

                // At most 1048576 unsigned bytes, so each reduction fits i32.
                let total = 0;
                if (reduction === "lengths") total = end - start;
                else {
                    for (let i = start; i < end; i++)
                        total += predicate ? Number(predicate(input[i]) !== 0) : input[i];
                }
                const value = apply(total);
                if (value === null) continue;
                check(output.length < 1048576, "Segment output exceeds 1048576 pairs.");
                output.push([BigInt(index), BigInt(value)]);
            }
            return output;
        };
    }

    function read(bytes, { wasm = false } = {}) {
        const doc = document(bytes);
        check(typeof wasm === "boolean", "Expected a boolean wasm option.");
        if (wasm) check(typeof WebAssembly !== "undefined", "WebAssembly unavailable.");
        const legacy = doc?.schema === "monad.pipeline.v1";
        const take = legacy ? null : doc?.take;
        check(take === null || (Number.isInteger(take) && take >= 0), "Invalid take.");
        if (isSegmentSchema(doc.schema)) return segments(doc, wasm);
        check(legacy || doc.schema === "monad.pipeline.v2" || doc.schema === "monad.pipeline.v3",
            "Expected monad.pipeline.v1/v2/v3 or give.segments.v1/v2.");
        fields(doc, "schema range reset cut decode reduction bins " + (legacy ? "filter map" : "stages take"), "pipeline");
        const { range, reduction, bins } = doc;
        fields(range, "schema order reset cut minimum", "range");
        check(range.schema === "monad.ranges.v1" &&
            range.order === "input" && range.minimum === 1 && range.reset === "Lines.NextBlock" &&
            range.cut === "Lines.NextLine", "Expected an ordered line binding.");
        contract(doc.reset, range.reset, "total");
        contract(doc.cut, range.cut, "total");
        const name = doc.decode?.name;
        check(name === "Http.Status" || name === "Numbers.Int32", "Unsupported decoder.");
        contract(doc.decode, name, "abort");
        check(Number.isInteger(bins) && (reduction === "sum" ? bins === 1 :
            reduction === "histogram" && bins > 0 && bins <= 65536), "Invalid reduction or bins.");
        const apply = stagesFor(doc, wasm);
        const decode = operations[name];

        return function run(input) {
            check(input instanceof Uint8Array, "Expected Uint8Array input.");
            const output = new Array(bins).fill(0n);
            if (take === 0) return output;
            let offset = 0, accepted = 0;
            while (offset < input.length) {
                const end = offset + operations["Lines.NextBlock"](input.subarray(offset));
                while (offset < end) {
                    const next = offset + operations["Lines.NextLine"](input.subarray(offset, end));
                    let value;
                    try { value = decode(input.subarray(offset, next)); }
                    catch (error) { throw new Error("At byte " + offset + ": " + error.message); }
                    offset = next;
                    value = apply(value);
                    if (value === null) continue;
                    const bin = reduction === "sum" ? 0 : value;
                    check(bin >= 0 && bin < bins, "Histogram index out of range.");
                    const total = output[bin] + (reduction === "sum" ? BigInt(value) : 1n);
                    check(BigInt.asIntN(64, total) === total, "Int64 overflow.");
                    output[bin] = total;
                    accepted++;
                    if (accepted === take) return output;
                }
            }
            return output;
        };
    }

    globalThis.GivePipeline = Object.freeze({ read, operations });
})();
