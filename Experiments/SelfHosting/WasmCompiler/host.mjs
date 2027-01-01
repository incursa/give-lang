// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// This adapter is specific to the trusted, closed compiler package produced
// by Check.cs. It never accepts a plan or a host binding from the editor.
export function createCompiler(packageData, digit, integers) {
    const plans = new Map();
    const encoder = new TextEncoder();
    function check(ok, message) {
        if (!ok) throw new Error(message);
    }
    function indexed(items, index) {
        check(index >= 0 && index < items.length, "Index outside value: " + index + "/" + items.length);
        return items[index];
    }
    check(packageData.schema === "give.entries.v20" &&
        packageData.exports.includes("Browser.main") && packageData.exports.includes("Playground.ErrorOffset"),
        "Expected the packaged Give frontend and emitter");
    // PlanWasm has a wrapping i32 ABI. Check the mathematical result before
    // each call to keep a host overflow from becoming a valid Give value.
    function integer(op, x, y) {
        if (op === "Mod") check(y !== 0, "Division by zero");
        if (op === "Add" || op === "Sub" || op === "Mul") {
            const n = op === "Add" ? x + y : op === "Sub" ? x - y : x * y;
            check(n >= -2147483648 && n <= 2147483647, "Compiler integer overflow");
        }
        return integers[op + ".3"](x, y);
    }
    for (const body of packageData.bodies) {
        for (const {name, plan} of body.exports) {
            const slots = [null];
            for (const {activity: a} of plan.steps) {
                check(a.id === slots.length && a.effect === "pure", "Expected a pure compiler operation");
                const dot = a.name.indexOf(".");
                const op = dot < 0 ? a.name : a.name.slice(0, dot);
                const target = dot < 0 ? "" : a.name.slice(dot + 1);
                if (op === "Bytes" && a.bytes !== "") {
                    const raw = atob(a.bytes);
                    check(raw.length === 44 && raw.startsWith("GIVECOL1") && raw.endsWith("\x00".repeat(4)),
                        "Expected an empty column initializer");
                }
                slots.push({op, target, args: a.inputs, guards: a.guards, after: a.after,
                    literal: a.literal, text: a.text, emptyBytes: a.bytes === ""});
            }
            plans.set(name, {slots, result: plan.result, roots: plan.roots});
        }
    }

    function execute(source, name) {
        const scalars = new Map();
        function points(text) {
            if (!scalars.has(text)) scalars.set(text, Array.from(text));
            return scalars.get(text);
        }

        function call(name, args) {
            if (name === "Playground.Leb.SignedDigit") {
                const [status, result] = digit.run(args[0]);
                check(status === 0, "Digit fault");
                return result;
            }
            const {slots, result, roots} = plans.get(name);
            const values = new Array(slots.length);
            function get(id) {
                if (values[id] !== undefined) return values[id];
                const step = slots[id];
                for (const guard of step.guards)
                    if (Boolean(get(Math.abs(guard))) !== (guard > 0)) return null;
                for (const before of step.after) get(before);
                const {op, target, args: inputs} = step;
                if (op === "Select") return values[id] = get(inputs[get(inputs[0]) ? 1 : 2]);
                if (op === "Parameter") return values[id] = args[step.literal];
                if (op === "Const") return values[id] = step.literal;
                if (op === "Text") return values[id] = step.text;
                // Empty compiler columns stay private. Array updates preserve previous snapshots.
                if (op === "Bytes") return values[id] = step.emptyBytes ? new Uint8Array() : [];
                if (op === "call") return values[id] = call(target, inputs.map(get));
                // Field ordinals count scalar leaves, including nested products.
                if (op === "Record") {
                    const fields = inputs.map(get);
                    return values[id] = {fields, width: fields.reduce((size, f) => size + (f?.width ?? 1), 0)};
                }
                if (op === "BlockState" || op === "IterationResult" || op === "BlockResult")
                    return values[id] = inputs.map(get);
                const x = get(inputs[0]);
                const y = inputs.length > 1 ? get(inputs[1]) : null;
                const z = inputs.length > 2 ? get(inputs[2]) : null;
                let out;
                switch (op) {
                    case "Iterate":
                    case "IterateRange":
                    case "IterateText": {
                        const text = op === "IterateText" ? points(x) : null;
                        const first = op === "IterateRange" ? x : 0;
                        const limit = text ? text.length : op === "IterateRange" ? z : x;
                        const captures = inputs.slice(2).map(get);
                        out = y;
                        for (let i = first; i < limit; i++) {
                            const item = text ? text[i].codePointAt(0) : i;
                            const [stop, next] = call(target, [out, item, ...captures]);
                            out = next;
                            if (stop) break;
                        }
                        break;
                    }
                    case "BlockField": out = indexed(x, Number(target)); break;
                    case "Field": {
                        let offset = Number(target);
                        for (const field of x.fields) {
                            if (offset === 0) { out = field; break; }
                            offset -= field?.width ?? 1;
                        }
                        check(out !== undefined, "Invalid field offset in " + name);
                        break;
                    }
                    case "RecordReady": out = 1; break;
                    case "Copy":
                    case "CastChecked": out = x; break;
                    case "ColumnAppend": out = [...x, y]; break;
                    case "ColumnCount": out = x.length; break;
                    case "ColumnGet": out = indexed(x, y); break;
                    case "ColumnSet": indexed(x, y); out = x.slice(); out[y] = z; break;
                    case "CountAppend": check(x < y, "Array capacity"); out = x + 1; break;
                    case "CountReplace": check(y >= 0 && y < x, "Replace outside array"); out = x; break;
                    case "Flag": out = Number(x); break;
                    case "Truth": out = Boolean(x); break;
                    case "Not": out = !x; break;
                    case "Require": check(x, "Failed requirement in " + name); out = y; break;
                    case "Same": out = x === y; break;
                    case "Different": out = x !== y; break;
                    case "AtLeast": out = x >= y; break;
                    case "AtMost": out = x <= y; break;
                    case "Greater": out = x > y; break;
                    case "Less":
                    case "Add":
                    case "Sub":
                    case "Mul":
                    case "Mod": out = integer(op, x, y); break;
                    case "Div":
                        check(y !== 0 && !(x === -2147483648 && y === -1), "Invalid signed division");
                        out = Math.trunc(x / y) | 0;
                        break;
                    case "BitAnd": out = x & y; break;
                    case "BitOr": out = x | y; break;
                    case "BitNot": out = ~x; break;
                    case "BitXor": out = x ^ y; break;
                    case "Shl":
                    case "Shr":
                    case "Ushr":
                        check(y >= 0 && y < 32, "Invalid shift");
                        out = op === "Shl" ? x << y : op === "Shr" ? x >> y : (x >>> y) | 0;
                        break;
                    case "CodePoint": out = String.fromCodePoint(x); break;
                    case "CodePointAt": out = indexed(points(x), y).codePointAt(0); break;
                    case "CodePointCount": out = points(x).length; break;
                    case "CodePointRange":
                        check(y >= 0 && y <= z && z <= points(x).length, "Invalid scalar range");
                        out = points(x).slice(y, z).join("");
                        break;
                    case "Length":
                    case "ByteCount": out = x.length; break;
                    case "FormatInt": out = String(x); break;
                    case "FormatPrimitive": out = String.fromCodePoint(x); break;
                    case "Concat": out = x + y; break;
                    case "ByteAt": out = indexed(x, y); break;
                    case "ReplaceByte":
                        indexed(x, y);
                        check(z >= 0 && z <= 255, "Invalid replacement byte");
                        out = x.slice();
                        out[y] = z;
                        break;
                    case "Byte": check(x >= 0 && x <= 255, "Invalid byte"); out = Uint8Array.of(x); break;
                    case "Utf8": out = encoder.encode(x); break;
                    case "Unhex": out = Uint8Array.from(x.match(/../g) ?? [], s => parseInt(s, 16)); break;
                    case "ConcatBytes":
                        out = new Uint8Array(x.length + y.length);
                        out.set(x);
                        out.set(y, x.length);
                        break;
                    default: throw new Error("Unexpected compiler operation: " + op);
                }
                values[id] = out;
                return out;
            }
            for (const root of roots) get(root);
            return get(result);
        }
        return call(name, [source]);
    }

    return function compile(source) {
        const bytes = execute(source, "Browser.main");
        check(bytes instanceof Uint8Array, "Expected compiler output bytes");
        const offset = bytes.length ? -1 : execute(source, "Playground.ErrorOffset");
        return {bytes, offset};
    };
}
