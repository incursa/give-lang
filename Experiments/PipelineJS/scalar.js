// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Checked scalar interpreter for give.scalar.v1–v20.
(() => {
    "use strict";

    function check(condition, message) {
        if (!condition) throw new Error(message);
    }

    // Use the intrinsic typed array brand and length across realms. An own
    // Symbol.toStringTag must not turn a wider element into a truncated byte.
    const typedArray = Object.getPrototypeOf(Uint8Array.prototype);
    const brand = Object.getOwnPropertyDescriptor(typedArray, Symbol.toStringTag).get;
    const typedLength = Object.getOwnPropertyDescriptor(typedArray, "length").get;
    const byteArray = value => brand.call(value) === "Uint8Array";

    // Accept the wire bytes, not a parsed object. JSON.parse alone loses duplicate
    // keys, the source spelling of numbers and integer precision.
    function document(bytes) {
        check(byteArray(bytes) && typedLength.call(bytes) <= 16 * byteLimit, "Expected up to 16 MiB of scalar bytes.");
        let text;
        try { text = new TextDecoder("utf-8", { fatal: true, ignoreBOM: true }).decode(bytes); }
        catch { throw new Error("Invalid scalar UTF-8."); }
        let i = 0;
        function skip() {
            while (i < text.length && /[ \r\n\t]/.test(text[i])) i++;
        }
        function expect(c) {
            check(text[i] === c, "Invalid scalar JSON at offset " + i + ".");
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
            check(!/[\uD800-\uDFFF]/u.test(s), "Invalid UTF-16 in scalar.");
            return s;
        }
        const integer = /-?(?:0|[1-9][0-9]*)/y;
        function value(depth) {
            check(depth <= 64, "Scalar JSON nesting limit exceeded.");
            if (text[i] === '"') return string();
            if (text.startsWith("null", i)) { i += 4; return null; }
            if (text[i] === "{" || text[i] === "[") {
                const array = text[i++] === "[";
                const result = array ? [] : Object.create(null);
                const end = array ? "]" : "}";
                const maxEntries = array ? 256 : 11;
                skip();
                for (let count = 0; text[i] !== end; count++) {
                    check(count < maxEntries, "Too many scalar entries.");
                    if (count) { expect(","); skip(); }
                    if (array) result.push(value(depth + 1));
                    else {
                        const key = string();
                        check(!Object.hasOwn(result, key), "Duplicate scalar property.");
                        skip();
                        expect(":");
                        skip();
                        result[key] = value(depth + 1);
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
        check(i === text.length, "Trailing scalar data.");
        return root;
    }

    function exactKeys(obj, keys) {
        return obj !== null && typeof obj === "object" && !Array.isArray(obj) &&
            Reflect.ownKeys(obj).length === keys.length && keys.every(key => Object.hasOwn(obj, key));
    }

    function fields(obj, names, where) {
        check(exactKeys(obj, names.split(" ")), "Invalid fields in " + where + ".");
    }

    const widths = new Map([["sbyte", 8], ["byte", 8], ["short", 16], ["ushort", 16],
        ["int", 32], ["uint", 32], ["long", 64], ["ulong", 64]]);
    const number = type => widths.has(type);
    const signed = new Set(["sbyte", "short", "int", "long"]);
    const comparable = type => number(type) || type === "bit" || type === "char";
    const extended = type => comparable(type) && type !== "int" && type !== "long";
    const primitiveOps = new Set(["BitAt", "BitAtEnd", "WithBit", "WithBitEnd", "BitNot",
        "CastChecked", "ConstU64", "FormatPrimitive"]);
    const ordinal = value => typeof value === "string" ? BigInt(value.codePointAt(0)) : value;
    const word = (type, value) => signed.has(type) ? BigInt.asIntN(widths.get(type), value) :
        BigInt.asUintN(type === "bit" ? 1 : widths.get(type), value);
    const bytesOrView = type => type === "bytes" || type === "view";
    const scalar = type => type === "bool" || comparable(type) || type === "bytes" || type === "text" || type === "lines";
    const byteLimit = 1 << 20;
    const columnHeader = 44;
    const maxArrayLength = BigInt(byteLimit - columnHeader);
    const lineLimit = 65536;
    const state = type => typeof type === "string" && type.startsWith("state.");
    const v5 = new Set(["RecordError", "RecoverRecord", "PublishRecord", "PublishRecordResult"]);
    const v4 = new Set(["OptionalValue", "PublishOption", "PublishResult"]);
    const v3 = new Set(["FailureCode", "ValueOrDefault", "RotateLeft", "RotateRight", "ReplaceByte",
        "CodePointAt", "CodePoint", "CodePointCount"]);

    // Text/browser.js is shared with the existing Data and Text targets. Only
    // plans actually declaring these operations need the extra host capability.
    const textOps = new Map();
    function define(names, result, ...inputs) {
        for (const name of names.split(" ")) textOps.set(name, {result, inputs});
    }
    define("Utf8 Unhex Unbase64", "bytes", "text");
    define("DecodeUtf8 Hex Base64", "text", "bytes");
    define("SplitLines", "lines", "text");
    define("JoinLines", "text", "lines");
    define("TrimLines NonEmpty Distinct Sort Reverse", "lines", "lines");
    define("Trim", "text", "text");
    define("Concat", "text", "text", "text");
    define("AppendLines", "lines", "lines", "lines");

    function textHost(name) {
        if (typeof module !== "undefined" && module.exports && typeof require === "function")
            require("../Text/browser.js");
        check(typeof globalThis.applyText === "function", "Load ../Text/browser.js before reading text plans.");
        if (name === "Utf8") check(typeof TextEncoder === "function", "Missing TextEncoder.");
        if (name === "Unbase64") check(typeof atob === "function", "Missing atob.");
        if (name === "Base64" || name === "Unbase64") check(typeof btoa === "function", "Missing btoa.");
        return globalThis.applyText;
    }

    const block = type => typeof type === "string" && type.startsWith("locals.") &&
        type.length <= 454 && type.split(".").length <= 65 && type.split(".").slice(1).every(scalar);
    const blockOp = name => name === "BlockState" || name === "BlockResult" ||
        typeof name === "string" && name.startsWith("BlockField.");
    function validState(type) {
        if (!state(type) || type.length > 453) return false;
        const members = type.split(".").slice(1);
        return members.length >= 1 && members.length <= 64 && members.every(scalar);
    }

    // Inputs and publications use the same ordered descriptor. Labels are
    // data, including names such as "constructor" and "__proto__".
    function recordLayout(type, attempted = false) {
        const prefix = attempted ? "result.record." : "record.";
        if (typeof type !== "string" || !type.startsWith(prefix)) return null;
        let pos = prefix.length;
        const definitions = new Map();
        const identifier = /[A-Za-z_][A-Za-z0-9_]{0,199}/y;
        function label() {
            identifier.lastIndex = pos;
            const match = identifier.exec(type);
            if (!match) return null;
            pos = identifier.lastIndex;
            return match[0];
        }
        function product(depth) {
            if (depth > 32) return null;
            const start = pos, name = label();
            if (!name) return null;
            const keys = new Set(), types = [], children = [];
            while (type[pos] === ".") {
                pos++;
                const key = label();
                if (!key || keys.has(key) || type[pos++] !== ".") return null;
                keys.add(key);
                if (type[pos] === "(") {
                    pos++;
                    const child = product(depth + 1);
                    if (!child || type[pos++] !== ")") return null;
                    children.push(child);
                    for (const type of child.types) types.push(type);
                } else {
                    const field = label();
                    if (!field || !scalar(field)) return null;
                    children.push(field);
                    types.push(field);
                }
            }
            const layout = type.slice(start, pos);
            if (!keys.size || definitions.has(name) && definitions.get(name) !== layout) return null;
            definitions.set(name, layout);
            return {type:name, keys:[...keys], types, children,
                extended:depth > 16 || types.length > 64 || children.some(c => c.extended), nested:children.some(c => typeof c !== "string")};
        }
        const result = product(1);
        return pos === type.length ? result : null;
    }

    function publication(a, args) {
        const attempted = a.name === "PublishRecordResult";
        const start = attempted ? 1 : 0;
        const layout = recordLayout(a.type, attempted);
        if (!layout || attempted && args[0] !== "int" || args.length !== start + layout.types.length ||
            !layout.types.every((t, i) => args[start + i] === t)) return false;
        a.record = {...layout, attempted, start};
        return true;
    }

    function signature(a, slots, functions, loopStep, children) {
        const args = a.inputs.map(n => slots[n].type);
        const { name, type, literal } = a;
        const takes = (...types) => args.length === types.length && types.every((t, i) => t === args[i]);
        switch (a.form) {
            case "argument":
                return name === "Parameter" && (loopStep ? scalar(type) || a.id === 1 && block(type) : a.id <= (functions ? 1 : 2)) &&
                    (a.id === 1 || slots[a.id - 1].form === "argument") && type !== "view" &&
                    (!functions || !state(type)) &&
                    literal === a.id - 1 &&
                    takes() && !a.guards.length && !a.after.length;
            case "constant":
                if (name === "Bytes" || name === "Lines")
                    return type === (name === "Bytes" ? "bytes" : "lines") && literal === null &&
                        typeof a.bytes === "string" && takes();
                if (name === "Text") return type === "text" && literal === null && typeof a.text === "string" && takes();
                if (name !== "Const" || !Number.isInteger(literal) || !takes()) return false;
                if (type === "char") return literal >= 0 && literal <= 0x10ffff &&
                    (literal < 0xd800 || literal > 0xdfff);
                return type === "int" || extended(type) && word(type, BigInt(literal)) === BigInt(literal);
            case "select":
                return name === "Select" && literal === null && takes("int", type, type);
            case "apply":
                if (literal !== null || typeof name !== "string") return false;
                if (name.startsWith("Column")) {
                    const match = /^Column(Count|Get|Append|Set)\.([a-z]+)$/.exec(name);
                    if (!match || !columnIds.has(match[2])) return false;
                    const [, action, port] = match;
                    a.column = {action, port};
                    switch (action) {
                        case "Count": return type === "int" && takes("bytes");
                        case "Get": return type === port && takes("bytes", "int");
                        case "Append": return type === "bytes" && takes("bytes", port);
                        case "Set": return type === "bytes" && takes("bytes", "int", port);
                    }
                }
                const spec = textOps.get(name);
                if (spec) {
                    if (spec.result !== type || !takes(...spec.inputs)) return false;
                    a.textHandler = textHost(name);
                    return true;
                }
                if (name === "BlockState") return block(type) && takes(...type.split(".").slice(1));
                if (name.startsWith("BlockField.")) {
                    if (args.length !== 1 || !block(args[0]) || !/^BlockField\.(0|[1-9][0-9]?)$/.test(name)) return false;
                    a.local = Number(name.slice(11));
                    return args[0].split(".")[a.local + 1] === type;
                }
                if (name === "IterationResult" || name === "BlockResult")
                    return loopStep && slots[1]?.form === "argument" &&
                        (scalar(slots[1].type) || name === "BlockResult" && block(slots[1].type)) &&
                        type === "iteration." + slots[1].type && takes("bool", slots[1].type);
                if (/^Iterate(Bytes|Text|Range)?\./.test(name)) {
                    const text = name.startsWith("IterateText.");
                    a.range = name.startsWith("IterateRange.");
                    const key = name.slice(name.indexOf(".") + 1);
                    const step = children?.get(key);
                    if (!step?.loopStep || step.slots[1].type !== type || args[1] !== type ||
                        step.parameters[1].type !== (text ? "char" : "int") ||
                        (a.range ? args[0] !== "int" || args[2] !== "int" :
                            text ? args[0] !== "text" : name.startsWith("Iterate.") ? args[0] !== "int" : !["bytes", "view"].includes(args[0])) ||
                        step.parameters.length !== args.length ||
                        step.parameters.slice(2).some((p, i) => p.type !== args[i + 2])) return false;
                    a.loop = key;
                    a.step = step;
                    return true;
                }
                if (name.startsWith("Fold.") || name.startsWith("FoldBytes.")) {
                    const step = children?.get(name.slice(name.indexOf(".") + 1));
                    if (!step || step.loopStep || block(type) || type === "lines" || step.slots[1].type !== type || step.slots[step.result].type !== type ||
                        !takes(name.startsWith("Fold.") ? "int" : "bytes", type)) return false;
                    a.step = step;
                    return true;
                }
                if (name.startsWith("Field.")) {
                    if (!/^Field\.(0|[1-9][0-9]*)$/.test(name) || args.length !== 1) return false;
                    const field = Number(name.slice(6));
                    const member = state(args[0]) ? args[0].split(".")[field + 1] :
                        slots[a.inputs[0]].record?.types[field];
                    if (member !== type) return false;
                    a.field = field;
                    return true;
                }
                switch (name) {
                    case "PublishRecord": case "PublishRecordResult":
                        return functions !== null && publication(a, args);
                    case "Truth": return type === "bool" && takes("int");
                    case "Flag": return type === "int" && takes("bool");
                    case "Not": return type === "bool" && takes("bool");
                    case "Same": case "Different":
                        a.textComparison = takes("text", "text");
                        return type === "bool" && (a.textComparison ||
                            comparable(args[0]) && takes(args[0], args[0]) || takes("bool","bool"));
                    case "AtLeast": case "AtMost": case "Greater":
                        return type === "bool" && comparable(args[0]) && takes(args[0], args[0]);
                    case "RecordError": return type === "int" && args.length === 1 && state(args[0]);
                    case "RecoverRecord": return state(type) && takes(type, type);
                    case "Pack": return state(type) && takes(...type.split(".").slice(1));
                    case "OptionalValue": return scalar(type) && takes("int", type);
                    case "PublishOption": case "PublishResult":
                        return functions !== null && scalar(args[1]) && takes("int", args[1]) &&
                            type === (name === "PublishResult" ? "result." : "option.") + args[1];
                    case "FailureCode": return type === "int" && args.length === 1 && scalar(args[0]);
                    case "ValueOrDefault": return scalar(type) && takes(type);
                    case "FormatLong": return type === "text" && takes("long");
                    case "CodePoint": case "FormatInt": return type === "text" && takes("int");
                    case "CodePointRange": return type === "text" && takes("text", "int", "int");
                    case "CodePointAt": return type === "int" && takes("text", "int");
                    case "CodePointCount": case "ParseInt": case "Length": return type === "int" && takes("text");
                    case "Count": return type === "int" && takes("lines");
                    case "CountAppend": case "CountReplace": return type === "int" && takes("int", "int");
                    case "ReplaceByte": return type === "bytes" && takes("bytes", "int", "int");
                    case "Copy": return takes(type);
                    case "Require": return !state(type) && takes("int", type);
                    case "Recover": return !state(type) && takes(type, type);
                    case "Byte": return type === "bytes" && takes("int");
                    case "ByteCount": return type === "int" && bytesOrView(args[0]) && args.length === 1;
                    case "ByteAt": return type === "int" && bytesOrView(args[0]) && takes(args[0], "int");
                    case "Slice": return type === "view" && bytesOrView(args[0]) && takes(args[0], "int", "int");
                    case "Retain": return type === "bytes" && takes("view");
                    case "ConcatBytes": return type === "bytes" && takes("bytes", "bytes");
                    case "RotateLeft": case "RotateRight":
                    case "Shl": case "Shr": case "Ushr": return number(type) && takes(type, "int");
                    case "FormatPrimitive": return type === "text" && args.length === 1 && extended(args[0]);
                    case "CastChecked": return args.length === 1 && comparable(args[0]) && comparable(type) &&
                        (number(type) || number(args[0]));
                    case "BitAt": case "BitAtEnd": return type === "bit" && args.length === 2 && args.every(number);
                    case "WithBit": case "WithBitEnd": return number(type) && number(args[1]) && takes(type, args[1], "bit");
                    case "BitNot": return (number(type) || type === "bit") && takes(type);
                    case "BitAnd": case "BitOr": case "BitXor":
                        return (number(type) || type === "bit") && takes(type, type);
                    case "Add": case "Sub": case "Mul": case "Div": case "Mod":
                        return number(type) && takes(type, type);
                    case "Less": return type === "int" && comparable(args[0]) && takes(args[0], args[0]);
                    case "ConstU64": return type === "ulong" && takes("int", "int");
                    case "Const64": return type === "long" && takes("int", "int");
                    case "Widen": return type === "long" && takes("int");
                    case "Narrow": case "Nonzero": return type === "int" && takes("long");
                }
        }
        return false;
    }

    function read(bytes, options = {}) {
        return compile(bytes, options);
    }

    function compile(bytes, {proof = true, maxIterations, signal, observeIteration, chargeColumnBytes} = {}, table) {
        check(typeof proof === "boolean", "Expected a boolean proof option.");
        check(maxIterations === undefined || Number.isSafeInteger(maxIterations) && maxIterations >= 0,
            "Expected a nonnegative host iteration quota.");
        check(signal === undefined || typeof signal?.throwIfAborted === "function", "Expected an AbortSignal.");
        check(observeIteration === undefined || typeof observeIteration === "function", "Expected an iteration observer.");
        check(chargeColumnBytes === undefined || typeof chargeColumnBytes === "function", "Expected a column byte meter.");
        const doc = document(bytes);
        fields(doc, "schema body", "scalar document");
        const extendedExports = ["give.scalar.wide.v1", "give.scalar.v11", "give.scalar.v12", "give.scalar.v13",
            "give.scalar.v14", "give.scalar.v15", "give.scalar.v16", "give.scalar.v17", "give.scalar.v18",
            "give.scalar.v19", "give.scalar.v20"].includes(doc.schema);
        check(extendedExports || doc.schema === "give.scalar.v9" || doc.schema === "give.scalar.v10" ||
            typedLength.call(bytes) <= byteLimit, "Expected up to 1 MiB for legacy scalar documents.");
        fields(doc.body, "schema exports", "computation");
        const entries = doc.body.exports;
        check(Array.isArray(entries) && entries.length >= 1 && entries.length <= (extendedExports ? 64 : 17),
            "Invalid computation schema or export count.");
        for (const entry of entries) fields(entry, "name plan", "export");
        check(entries[0].name === "main", "Expected main first.");
        const functions = new Map(), sources = new Map(), active = new Set();
        for (const {name, plan} of entries.slice(1)) {
            check(typeof name === "string" && /^[A-Za-z0-9_]{1,200}$/.test(name) &&
                name !== "main" && !sources.has(name), "Invalid fold step name.");
            sources.set(name, plan);
        }
        // Resolve all step edges before admission, even under impossible
        // guards. At most 63 names can participate in this traversal.
        const steps = {get(name) {
            if (!sources.has(name)) return null;
            if (functions.has(name)) return functions.get(name);
            check(!active.has(name), "Cyclic iteration steps.");
            active.add(name);
            const body = graph(sources.get(name), null, steps);
            active.delete(name);
            functions.set(name, body);
            return body;
        }};
        const main = graph(entries[0].plan, steps, steps);
        check([...functions.values()].filter(f => !f.loopStep).length <= 16, "Too many fold step functions.");
        check(sources.size === functions.size, "Unused fold function.");
        const any = predicate => [main, ...functions.values()].some(body => body.slots.some(a => a && predicate(a)));
        const parameter = main.slots[1].form === "argument" ? main.slots[1] : null;
        const text = any(a => a.name === "Text");
        const binary = any(a => a.name === "Bytes");
        const edits = any(a => a.name === "ConcatBytes" || a.name === "ReplaceByte");
        const lines = any(a => a.name === "Lines");
        const columns = any(a => a.column);
        const ranges = any(a => a.name === "CodePointRange");
        const lengths = any(a => a.name === "CountAppend" || a.name === "CountReplace");
        const computation = lengths ? 8 : ranges ? 7 : columns ? 6 : lines ? 5 : binary ? 4 : text ? 3 : 1;
        check(doc.body.schema === "monad.computation.v" + computation, "Invalid computation schema.");
        const blocks = any(a => blockOp(a.name));
        const primitives = any(a => extended(a.type) || primitiveOps.has(a.name) || a.record?.types.some(extended));
        const characters = any(a => a.textComparison || a.name.startsWith("IterateText."));
        const counted = any(a => a.range);
        const version = counted ? 20 : lengths ? 19 : ranges ? 18 : columns ? 17 : lines ? 16 : binary ? 15 :
            characters ? 14 : primitives ? 13 : blocks ? 12 :
            any(a => a.loop) ? 11 : any(a => a.name === "FormatLong") ? 10 : text ? 9 : any(a => a.record?.nested) ? 8 :
            any(a => a.type === "bool" || a.record?.types.includes("bool")) ? 7 :
            parameter?.record ? 6 : any(a => v5.has(a.name)) ? 5 : any(a => v4.has(a.name)) ? 4 :
            any(a => state(a.type) || v3.has(a.name)) ? 3 : functions.size ? 2 : 1;
        check(doc.schema === (version < 12 && any(a => a.record?.extended) ? "give.scalar.wide.v1" : "give.scalar.v" + version), "Wrong scalar schema for operations.");
        check([main, ...functions.values()].reduce((n, body) => n + body.constantBytes, 0) <= 8 * byteLimit,
            lines || binary ? "Constants exceed 8388608 bytes across definitions." : "Text constants exceed 8388608 UTF-8 bytes across definitions.");
        const bound = table && bindInputs(main, parameter, functions, table);
        // A frozen ByteCount may exceed the ordinary owned byte limit.
        const maxBytes = bound ? 2147483647n : BigInt(byteLimit);
        const report = proof && !counted && !lengths && !ranges && !columns && !primitives && !characters
            ? prove(main, functions, blocks, maxBytes) : [];
        const needsCopy = value => value instanceof ByteBranch ||
            (lines && Array.isArray(value)) || (binary && byteArray(value));
        function run(input) {
            if (arguments.length > 1) throw new TypeError("Input does not match the declared parameter.");
            signal?.throwIfAborted();
            const data = bound ? bound.prepare(input) : argument(parameter, input);
            const session = {remaining:maxIterations, signal, observeIteration};
            if (columns && chargeColumnBytes) session.charge = n => {
                if (n <= 0) return;
                try { chargeColumnBytes(n); }
                catch (error) { session.observerFault = {error}; throw error; }
            };
            const output = blocks ? runBlocks(main, data, session) :
                evaluate(main, data, undefined, undefined, session);
            if (bound) signal?.throwIfAborted();
            // Internal literal buffers live as long as the verified function.
            // Records already detach every array when publishing their fields.
            if (!binary && !lines && !edits) return output;
            // A computed buffer may be segmented even without any literal
            // bytes in the program. Always publish a normal Uint8Array.
            if (needsCopy(output)) return output.slice();
            if (output && Object.hasOwn(output, "value") && needsCopy(output.value)) return {...output, value:output.value.slice()};
            return output;
        }
        if (bound) Object.defineProperty(run, "inputs", {value:bound.inputs});
        return Object.defineProperty(run, "checks", {value:Object.freeze(report)});
    }

    // Join all callers of each shared byte step, including dormant edges.
    // Its first two parameters are owned state and an octet. Captures keep
    // their input positions, with one-based parameter IDs.
    function checkFrozenBody({slots, result}, frozen, calls) {
        // Signatures already restrict which operands can be bytes or views.
        // A successful Retain always terminates the path with an owned copy.
        for (const a of slots.slice(1)) {
            if (a.name === "BlockState" || a.step && !a.loop)
                throw new Error("Frozen readers do not support lazy loop state or folds.");
            if (a.loop) {
                check(calls && a.name.startsWith("IterateBytes."), "Expected root frozen byte iteration.");
                check(!frozen.has(a.inputs[1]), "A frozen value cannot seed a loop.");
                a.frozenInput = frozen.has(a.inputs[0]);
                const captures = calls.get(a.loop);
                for (let i = 2; i < a.inputs.length; i++)
                    if (frozen.has(a.inputs[i])) captures.add(i + 1);
                continue;
            }
            if (calls && a.type === "bytes" && (a.form === "argument" || a.field !== undefined && a.inputs[0] === 1))
                frozen.add(a.id);
            else if (a.inputs.some(id => frozen.has(id))) {
                a.frozenInput = true;
                switch (a.name) {
                    case "Require": case "Select": case "Slice": case "Copy":
                    case "Recover": case "OptionalValue": case "ValueOrDefault":
                        frozen.add(a.id);
                        break;
                    case "ByteAt": case "ByteCount": case "Retain": case "FailureCode": break;
                    default: throw new Error("Unsupported frozen input to " + a.name + " at slot " + a.id + ".");
                }
            }
        }
        check(!frozen.has(result), "Frozen bytes cannot escape.");
    }

    // Record layouts already list their scalar leaves in depth-first field order.
    // Track every possible path, including unselected arms and unused slots.
    function bindInputs(main, parameter, functions, table) {
        const types = parameter?.record?.types ?? [parameter?.type];
        check(types.filter(t => t === "bytes").length === table.bindingCount, "Wrong frozen input count.");
        const inputs = Object.freeze(types.filter(t => t !== "bytes"));
        check(inputs.every(t => t === "bool" || comparable(t)), "Invalid frozen dynamic input type.");
        const calls = new Map();
        for (const name of functions.keys()) calls.set(name, new Set());
        checkFrozenBody(main, new Set(), calls);
        for (const [name, step] of functions) checkFrozenBody(step, calls.get(name));

        const positions = [];
        let slot = 0;
        const template = types.map((type, i) => {
            if (type !== "bytes") { positions.push(i); return; }
            const index = slot++;
            return table.resolve(index, table.referenceAt(index));
        });
        function prepare(values = []) {
            if (!Array.isArray(values) || values.length !== inputs.length)
                throw new TypeError("Expected " + inputs.length + " dynamic inputs.");
            const data = inputs.length ? template.slice() : template;
            for (let i = 0; i < inputs.length; i++)
                data[positions[i]] = argument({id:1, type:inputs[i]}, values[i]);
            return parameter.record ? data : data[0];
        }
        return {inputs, prepare};
    }

    function argument(slot, value) {
        if (!slot && value === undefined) return;
        if (slot?.record) {
            const {type, keys, children} = slot.record;
            if (!exactKeys(value, ["type", "fields"]) || value.type !== type)
                throw new TypeError("Expected record " + type + ".");
            const members = value.fields;
            if (!exactKeys(members, keys)) throw new TypeError("Invalid fields for record " + type + ".");
            // Snapshot every field before evaluation, even if never projected.
            const leaves = [];
            for (const [i, key] of keys.entries()) {
                const child = children[i];
                if (typeof child === "string") leaves.push(argument({id:slot.id, type:child}, members[key]));
                else for (const leaf of argument({id:slot.id, record:child}, members[key])) leaves.push(leaf);
            }
            return leaves;
        }
        const type = slot?.type;
        if (type === "bool" && typeof value === "boolean") return value;
        if ((number(type) || type === "bit") && typeof value === "bigint") return checked(slot, value);
        if (type === "char" && typeof value === "string" && value.length > 0 && value.length <= 2 &&
            !/[\uD800-\uDFFF]/u.test(value) && String.fromCodePoint(value.codePointAt(0)) === value) return value;
        if (type === "bytes" && byteArray(value)) {
            check(typedLength.call(value) <= byteLimit, "Input exceeds byte limit.");
            return new Uint8Array(value);
        }
        if (type === "text") {
            checkText(value);
            return value;
        }
        if (type === "lines" && Array.isArray(value)) {
            const size = value.length;
            check(size <= lineLimit, "Input exceeds line limit.");
            const snapshot = new Array(size);
            let units = 0;
            for (let i = 0; i < size; i++) {
                const line = value[i];
                checkText(line);
                units += line.length;
                check(units <= byteLimit, "Input exceeds UTF-16 unit limit.");
                snapshot[i] = line;
            }
            return snapshot;
        }
        throw new TypeError("Input does not match the declared parameter.");
    }

    function checkText(value) {
        if (typeof value !== "string") throw new TypeError("Expected text.");
        check(value.length <= byteLimit, "Input exceeds UTF-16 unit limit.");
        check(!/[\uD800-\uDFFF]/u.test(value), "Invalid UTF-16 text.");
    }

    // Each length counts UTF-8 bytes. Decode frames independently so a BOM
    // belongs to its string and a partial sequence cannot cross a boundary.
    function decodeLines(bytes, where) {
        const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
        const decoder = new TextDecoder("utf-8", {fatal:true, ignoreBOM:true});
        const lines = [];
        for (let offset = 0; offset < bytes.length;) {
            check(lines.length < lineLimit, "Too many lines at " + where + ".");
            check(bytes.length - offset >= 4, "Truncated line length at " + where + ".");
            const length = view.getUint32(offset, true);
            offset += 4;
            check(length <= bytes.length - offset, "Truncated line at " + where + ".");
            try { lines.push(decoder.decode(bytes.subarray(offset, offset + length))); }
            catch { throw new TypeError("Invalid UTF-8 line at " + where + "."); }
            offset += length;
        }
        return Object.freeze(lines);
    }

    // A private block step can enter verified children. Earlier step
    // contracts continue to reject nested iteration.
    function graph(plan, functions, stepsByName) {
        fields(plan, "steps roots result", "graph");
        const { steps, roots, result } = plan;
        check(Array.isArray(steps) && Number.isInteger(result) &&
            result >= 1 && result <= steps.length && Array.isArray(roots) &&
            roots.length === 1 && roots[0] === result, "Invalid scalar graph or root.");

        const blockStep = !functions && steps[result - 1]?.activity?.name === "BlockResult";
        const loopStep = blockStep || !functions && steps[result - 1]?.activity?.name === "IterationResult";
        const slots = [null];
        let constantBytes = 0;
        for (const step of steps) {
            const id = slots.length;
            const where = "slot " + id;
            fields(step, "activity previous", where);
            const a = step.activity;
            const text = a?.form === "constant" && a.name === "Text";
            const binary = a?.form === "constant" && (a.name === "Bytes" || a.name === "Lines");
            fields(a, "id form name type inputs guards after effect resource literal" +
                (text ? " text" : binary ? " bytes" : ""), where);
            const { type, inputs, guards, after } = a;
            const earlier = n => Number.isInteger(n) && n > 0 && n < id;
            const publishing = a.form === "apply" && (a.name === "PublishResult" || a.name === "PublishOption" ||
                a.name === "PublishRecord" || a.name === "PublishRecordResult");
            if (functions && id === 1 && a.form === "argument") a.record = recordLayout(type);
            const validType = a.name === "IterationResult" || a.name === "BlockResult"
                ? loopStep && id === steps.length && id === result && a.form === "apply"
                : publishing ? id === result : scalar(type) || type === "view" ||
                validState(type) || (a.record && id !== result) ||
                (block(type) && id !== result && (a.name === "BlockState" ||
                    a.form === "argument" && id === 1 && blockStep || /^Iterate(Bytes|Text|Range)?\./.test(a.name)));
            check(a.id === id && validType &&
                a.effect === "pure" && a.resource === null && step.previous === null &&
                Array.isArray(inputs) && inputs.every(i => earlier(i) && !slots[i].publishing) && Array.isArray(guards) &&
                Array.isArray(after) && after.every(earlier) && new Set(after).size === after.length,
                "Invalid " + where + ".");
            check(signature(a, slots, functions, loopStep, functions || blockStep ? stepsByName : null), "Invalid scalar operation at " + where + ".");
            if (text) {
                // The wire reader has already rejected unpaired surrogates.
                const bytes = new TextEncoder().encode(a.text).length;
                constantBytes += bytes;
                check(constantBytes <= byteLimit, "Text " + where + " adds " + bytes +
                    " UTF-8 bytes, bringing this body to " + constantBytes + " of " + byteLimit + " allowed bytes.");
            } else if (binary) {
                check(typeof atob === "function" && typeof btoa === "function" &&
                    a.bytes.length <= Math.ceil(byteLimit / 3) * 4, "Expected bounded Base64 at " + where + ".");
                let raw;
                try { raw = atob(a.bytes); }
                catch { throw new TypeError("Invalid byte constant at " + where + "."); }
                check(btoa(raw) === a.bytes, "Expected canonical Base64 at " + where + ".");
                constantBytes += raw.length;
                check(constantBytes <= byteLimit, (a.name === "Lines" ? "Lines" : "Byte") +
                    " constant exceeds body storage at " + where + ".");
                const bytes = Uint8Array.from(raw, c => c.charCodeAt(0));
                if (a.name === "Lines") {
                    a.lines = decodeLines(bytes, where);
                    delete a.bytes;
                } else a.bytes = bytes;
            }
            if (publishing) a.publishing = true;

            // A producer's guards must be a prefix of the scope at the point of use.
            const visible = (n, scope) => slots[n].guards.every((g, j) => scope[j] === g);
            for (const [j, g] of guards.entries()) {
                const n = Number.isInteger(g) ? Math.abs(g) : 0;
                check(earlier(n) && slots[n].type === "int" && visible(n, guards.slice(0, j)),
                    "Invalid guard at " + where + ".");
            }
            for (const [j, n] of inputs.entries()) {
                const scope = a.form === "select" && j ? [...guards, j === 1 ? inputs[0] : -inputs[0]] : guards;
                check(visible(n, scope), "Invalid input scope at " + where + ".");
            }
            slots.push(a);
        }
        // Only a direct Length consumer can use an extent in place of a
        // materialized string. Never substitute a return value or capture.
        for (let i = 1; i < slots.length; i++) {
            const a = slots[i];
            if (a.name === "CodePointRange" && i !== result) a.measureOnly = true;
            if (a.name !== "Length")
                for (const from of a.inputs)
                    if (slots[from].measureOnly) slots[from].measureOnly = false;
        }
        check(!slots[result].guards.length, "Guarded scalar result.");
        check(slots[result].type !== "view", "A view cannot escape.");
        if (functions) check(!state(slots[result].type), "A state cannot escape.");
        if (!functions) check(slots[1].form === "argument" && slots[2]?.form === "argument" &&
            (slots[2].type === "int" || loopStep && slots[2].type === "char"), "Expected state and matching step arguments.");
        return {slots, result, constantBytes, loopStep, parameters:slots.slice(1).filter(a => a.form === "argument")};
    }

    const min = (a, b) => a < b ? a : b;
    const max = (a, b) => a > b ? a : b;
    const point = n => [n, n];
    function full(type) {
        if (type === "bool") return [0n, 1n];
        if (state(type)) return type.split(".").slice(1).map(full);
        return type === "int" ? [-2147483648n, 2147483647n] : [-(1n << 63n), (1n << 63n) - 1n];
    }
    const join = (x, y) => [min(x[0], y[0]), max(x[1], y[1])];
    const nonzero = ([l, h]) => l > 0n || h < 0n;

    // Facts apply to successful evaluations. Narrow only this consumer's
    // argument, never the producer or a later sibling outside this scope.
    function refine(range, id, guards, slots, ranges) {
        let [lo, hi] = range;
        for (const g of guards) {
            if (g === -id) return point(0n);
            let condition = slots[Math.abs(g)], truth = g > 0;
            while (["Not", "Flag", "Truth"].includes(condition.name)) {
                if (condition.name === "Not") truth = !truth;
                condition = slots[condition.inputs[0]];
            }
            if (!["Less", "Greater", "AtMost", "AtLeast"].includes(condition.name)) continue;
            let [x, y] = condition.inputs;
            if (condition.name === "Greater" || condition.name === "AtMost") [x, y] = [y, x];
            if (condition.name === "AtMost" || condition.name === "AtLeast") truth = !truth;
            if (id === x) {
                if (truth) hi = min(hi, ranges[y][1] - 1n);
                else lo = max(lo, ranges[y][0]);
            }
            if (id === y) {
                if (truth) lo = max(lo, ranges[x][0] + 1n);
                else hi = min(hi, ranges[x][1]);
            }
        }
        return lo <= hi ? [lo, hi] : range;
    }

    function bounds(name, x, y) {
        if (name === "Narrow") return x;
        if (name === "Add") return [x[0] + y[0], x[1] + y[1]];
        if (name === "Sub") return [x[0] - y[1], x[1] - y[0]];
        const products = [x[0] * y[0], x[0] * y[1], x[1] * y[0], x[1] * y[1]];
        return [products.reduce(min), products.reduce(max)];
    }

    // A dynamic loop may execute any number of times up to the admitted
    // limit. For direct accumulation, bound every prefix by letting each
    // addend vary independently within its bounds. Otherwise assume nothing.
    function prefixes(step, seed, count, index, width) {
        const result = step.slots[step.result];
        if (result.name !== "Add" && result.name !== "Sub") return width;
        let [left, right] = result.inputs;
        if (result.name === "Add" && right === 1) [left, right] = [right, left];
        if (left !== 1) return width;
        let change = step.slots[right];
        if (change.name === "Widen") change = step.slots[change.inputs[0]];
        const delta = change.id === 2 ? index :
            change.name === "Const" ? point(BigInt(change.literal)) : null;
        if (!delta) return width;
        const [lo, hi] = result.name === "Add" ? delta : [-delta[1], -delta[0]];
        const from = seed[0] + min(lo, 0n) * count, to = seed[1] + max(hi, 0n) * count;
        return from >= width[0] && to <= width[1] ? [from, to] : width;
    }

    function prove(main, functions, blocks, maxBytes) {
        let budget = 65536;
        function analyze({slots, result}, seed, index) {
            const ranges = [null];
            for (let id = 1; id < slots.length; id++) {
                const a = slots[id];
                const width = full(a.type);
                const args = a.inputs.map(i => number(slots[i].type)
                    ? refine(ranges[i], i, a.guards, slots, ranges) : ranges[i]);
                const [x, y, z] = args;
                let r = width, safe;
                if (a.loop || blocks && a.step) {
                    // A shared fold may be entered from an unchecked step.
                    // No legacy fold cap or recurrence facts apply. The loop
                    // body keeps its checks and the result has full width.
                } else if (a.step) {
                    const bytes = a.name.startsWith("FoldBytes.");
                    const cost = a.step.slots.length - 1;
                    if (!bytes && x[0] === x[1] && x[0] >= 0n && x[0] <= 1024n && Number(x[0]) * cost <= budget) {
                        budget -= Number(x[0]) * cost;
                        r = y;
                        for (let i = 0n; i < x[0]; i++) r = analyze(a.step, r, point(i));
                    } else {
                        // Analyze even budget-exhausted callers. A step may
                        // have been proved for a different, narrower context.
                        const count = bytes ? 65536n : min(65536n, max(0n, x[1]));
                        if (!count) r = y;
                        else {
                            const position = [0n, bytes ? 255n : count - 1n];
                            let incoming = width;
                            if (number(a.type)) {
                                incoming = prefixes(a.step, y, count - 1n, position, width);
                                r = prefixes(a.step, y, count, position, width);
                            }
                            analyze(a.step, incoming, position);
                        }
                    }
                } else if (a.field !== undefined) r = x[a.field];
                else switch (a.name) {
                    case "Parameter":
                        r = a.record ? a.record.types.map(full) : (a.literal === 0 ? seed : index) ?? width;
                        break;
                    case "Pack": r = args; break;
                    case "Const": r = point(BigInt(a.literal)); break;
                    case "Const64":
                        if (x[0] === x[1] && y[0] === y[1])
                            r = point((x[0] << 32n) | BigInt.asUintN(32, y[0]));
                        break;
                    case "Copy": case "Widen": r = x; break;
                    case "Require": safe = nonzero(x); r = y; break;
                    case "Recover": r = join(x, y); break;
                    case "RecordError": case "FailureCode": r = [0n, 5n]; break;
                    case "ValueOrDefault": r = join(x, point(0n)); break;
                    case "OptionalValue": r = join(y, point(0n)); break;
                    case "Select":
                        if (nonzero(x)) r = y;
                        else if (x[0] === x[1]) r = z;
                        else r = state(a.type) ? y.map((field, i) => join(field, z[i])) : join(y, z);
                        break;
                    case "Not": r = nonzero(x) ? point(0n) : x[0] === x[1] ? point(1n) : [0n, 1n]; break;
                    case "Flag": case "Truth": case "Nonzero": r = nonzero(x) ? point(1n) : x[0] === x[1] ? point(0n) : [0n, 1n]; break;
                    case "Less": r = x[1] < y[0] ? point(1n) : x[0] >= y[1] ? point(0n) : [0n, 1n]; break;
                    case "ByteAt": r = [0n, 255n]; break;
                    case "ByteCount": r = [0n, maxBytes]; break;
                    case "Length": case "CodePointCount": r = [0n, BigInt(byteLimit)]; break;
                    case "CodePointAt": r = [0n, 0x10ffffn]; break;
                    case "Count": r = [0n, BigInt(lineLimit)]; break;
                    case "BitAnd":
                        if (x[0] === x[1] && y[0] === y[1]) r = point(x[0] & y[0]);
                        else if (x[0] >= 0n) r = [0n, x[1]];
                        else if (y[0] >= 0n) r = [0n, y[1]];
                        break;
                    case "Add": case "Sub": case "Mul": case "Narrow": {
                        const b = bounds(a.name, x, y);
                        safe = b[0] >= width[0] && b[1] <= width[1];
                        if (safe) r = b;
                        break;
                    }
                }
                ranges.push(r);
                // The parsed activities are private. Merge every visited
                // iteration and call site before any program can execute.
                if (safe !== undefined) a.proven = safe && a.proven !== false;
            }
            return ranges[result];
        }
        analyze(main);
        const report = [];
        for (const [name, {slots}] of [["main", main], ...functions]) {
            for (const a of slots.slice(1)) {
                if (a.proven !== undefined)
                    report.push(Object.freeze({function:name, slot:a.id, operation:a.name, proven:a.proven}));
            }
        }
        return report;
    }

    // Only language-level failures are recoverable. Invalid plans, bad caller
    // inputs and host failures (including allocation failures) must propagate.
    class ScalarFault extends RangeError {
        constructor(code, message) {
            super(message);
            this.code = code;
        }
    }

    // A host can rethrow an earlier language failure, including as an abort
    // reason. Recover and Attempt must still let that host stop propagate.
    function programFailure(error, session) {
        // IteratorClose can suppress a second exception from the close observer.
        if (session?.observerFault) throw session.observerFault.error;
        if (!(error instanceof ScalarFault) ||
            session?.signal?.aborted && error === session.signal.reason) throw error;
        return error;
    }

    // The plan reader is synchronous. Pin the fourteen GIVECOL1 Array IDs
    // here and derive them independently from the type domains in the tests.
    const columnIds = new Map([
        ["sbyte", "a5530c8e2206d591e931a59a6678c24b326b5e7aba274cea8c7520f7b5a4ab6a"],
        ["byte", "8633587246e8bcf7ca5aa60bf9267ef426ce514c84dac9b79f19e46e663d107c"],
        ["short", "6f5266732cf6f74d947e812a560b2446ee908fc1e6a57f8e6398ce22df3e5052"],
        ["ushort", "923aa492b15fda1dba2140080d8bcd6ddeec3d9c9342673b04151dc8c091727b"],
        ["int", "473f8a4be87595acac3717815602dd82b2a16c33ee46ff814a2700725ed15252"],
        ["uint", "01170e9749726a0feecc891b39aa7fe7eaa124addf0b4191d9510942fae4dd6a"],
        ["long", "a7b935092ad3ccfe0ccbec782e2c1b6851318f9380da4edd99e6fbc1bb51a437"],
        ["ulong", "1ddfbafbd29170df22c50675a28edbe5809fc854670ab6d61762187059bb3e1e"],
        ["bit", "aa11e06b28ac127cc4defecdb03081e4adfc032d40e16c56e1023b2687428eb8"],
        ["bool", "f7d5be636f5f8231bbd0284a804f2ad82525b26a880024372dfe9ee83911a17f"],
        ["char", "5033e14a19d78e829f41a00d507b8ecfa8df23a32270124e3858f96ac306465f"],
        ["bytes", "621968db12319a20b32adffb6d987af4e940e73e3767b5a89e7564d45eb7c000"],
        ["text", "dc1869009ed89e705d2411d6063eff0c561f03d8c0c9494f26ad5884db1179db"],
        ["lines", "2fa57647350e8b4584b7b00aaf54fd06b514b961e93de97da62d47df6abbd7f7"]
    ].map(([port, hex]) => [port, Uint8Array.from(hex.match(/../g), b => parseInt(b, 16))]));

    // Operands are demanded in graph order before inspecting the bytes.
    // Scan the entire window, retaining only the requested cell boundaries.
    function column(a, [bytes, second, third], charge) {
        const {action, port} = a.column;
        function invalid() { throw new ScalarFault(5n, "Invalid column at slot " + a.id + "."); }
        const header = columnHeader;
        if (bytes.length < header || bytes.length > byteLimit) invalid();
        charge?.(bytes.length);
        if (String.fromCharCode(...bytes.subarray(0, 8)) !== "GIVECOL1" ||
            !columnIds.get(port).every((b, i) => bytes[8 + i] === b)) invalid();
        const data = new DataView(bytes.buffer, bytes.byteOffset, bytes.length);
        const count = data.getUint32(40, true);
        const width = number(port) ? widths.get(port) / 8 : port === "char" ? 4 :
            port === "bit" || port === "bool" ? 1 : 0;
        if (count > byteLimit || count * (width || 4) > bytes.length - header) invalid();
        const indexed = action === "Get" || action === "Set";
        const index = indexed ? Number(second) : count;
        let start = bytes.length, end = start, result;
        if (width) {
            if (header + count * width !== bytes.length) invalid();
            if (port === "bit" || port === "bool") {
                for (let i = header; i < bytes.length; i++) if (bytes[i] > 1) invalid();
            } else if (port === "char") {
                for (let i = header; i < bytes.length; i += 4) {
                    const cp = data.getUint32(i, true);
                    if (cp > 0x10ffff || cp >= 0xd800 && cp <= 0xdfff) invalid();
                }
            }
            if (indexed) {
                start = header + width * index;
                end = start + width;
            }
        } else {
            const decoder = port === "bytes" ? null : new TextDecoder("utf-8", {fatal:true, ignoreBOM:true});
            function extent(at, limit) {
                if (limit - at < 4) invalid();
                const next = at + 4 + data.getUint32(at, true);
                if (next > limit) invalid();
                return next;
            }
            function decode(left, right) {
                try { return decoder.decode(bytes.subarray(left, right)); }
                catch (e) { if (e instanceof TypeError) invalid(); throw e; }
            }
            let pos = header;
            for (let i = 0; i < count; i++) {
                const next = extent(pos, bytes.length);
                const emit = i === index && action === "Get";
                if (i === index) { start = pos; end = next; }
                pos += 4;
                if (port === "text") {
                    const text = decode(pos, next);
                    if (emit) result = text;
                } else if (port === "lines") {
                    if (emit) result = [];
                    for (let n = 0; pos < next; n++) {
                        if (n >= lineLimit) invalid();
                        const stop = extent(pos, next);
                        const line = decode(pos + 4, stop);
                        if (emit) result.push(line);
                        pos = stop;
                    }
                }
                pos = next;
            }
            if (pos !== bytes.length) invalid();
        }
        if (action === "Count") return BigInt(count);
        if (indexed && (index < 0 || index >= count))
            throw new ScalarFault(3n, "Column index out of bounds at slot " + a.id + ".");
        if (action === "Get") {
            if (!width) {
                charge?.(end - start - 4);
                return port === "bytes" ? bytes.slice(start + 4, end) : result;
            }
            if (port === "bool") return !!bytes[start];
            if (port === "char") return String.fromCodePoint(data.getUint32(start, true));
            let n = 0n;
            for (let i = end - 1; i >= start; i--) n = (n << 8n) | BigInt(bytes[i]);
            return word(port, n);
        }
        const value = indexed ? third : second;
        const kept = bytes.length - (end - start);
        const cell = columnCell(port, width, value, byteLimit - kept, invalid, charge);
        charge?.(kept + cell.length);
        const output = new Uint8Array(kept + cell.length);
        output.set(bytes.subarray(0, start));
        output.set(cell, start);
        output.set(bytes.subarray(end), start + cell.length);
        if (!indexed) new DataView(output.buffer).setUint32(40, count + 1, true);
        return output;
    }

    function columnCell(port, width, value, available, invalid, charge) {
        if (available < (width || 4)) invalid();
        if (width) {
            const cell = new Uint8Array(8);
            new DataView(cell.buffer).setBigUint64(0, BigInt(ordinal(value)), true);
            return cell.subarray(0, width);
        }
        if (port === "bytes") {
            if (value.length + 4 > available) invalid();
            charge?.(value.length);
            const cell = new Uint8Array(value.length + 4);
            new DataView(cell.buffer).setUint32(0, value.length, true);
            cell.set(value, 4);
            return cell;
        }
        // One bounded scratch cell, even for 65536 empty strings. Reserve
        // at most three UTF-8 bytes per input UTF-16 code unit.
        const lines = port === "lines";
        if (lines && value.length > lineLimit) invalid();
        const parts = lines ? value : [value];
        let size = lines ? 4 + 4 * parts.length : 4;
        if (size > available) invalid();
        if (lines) charge?.(size - 4);
        for (const s of parts) size += 3 * s.length;
        const cell = new Uint8Array(Math.min(size, available));
        const view = new DataView(cell.buffer), encoder = new TextEncoder();
        let pos = 4;
        for (const s of parts) {
            if (lines) pos += 4;
            if (pos + s.length > available) invalid();
            charge?.(2 * s.length);
            if (/[\uD800-\uDFFF]/u.test(s)) invalid();
            const {read, written} = encoder.encodeInto(s, cell.subarray(pos));
            if (read !== s.length) invalid();
            if (lines) view.setUint32(pos - 4, written, true);
            pos += written;
        }
        view.setUint32(0, pos - 4, true);
        return cell.subarray(0, pos);
    }

    function neutral(type) {
        if (type === "char") return "\0";
        if (type === "bool") return false;
        if (type === "bytes") return new Uint8Array();
        if (type === "text") return "";
        if (type === "lines") return [];
        return 0n;
    }

    function checked(a, value) {
        if (word(a.type, value) !== value)
            throw new ScalarFault(1n, a.type + " overflow at slot " + a.id + ".");
        return value;
    }

    // Only runtime-owned Uint8Array leaves enter this tree. An append may
    // pack two small neighbors. Arbitrary joins and edits keep the height
    // bounded by AVL balance, even if an old value is used as both inputs.
    const bytePage = 32;
    const height = bytes => bytes instanceof ByteBranch ? bytes.height : 0;
    const contiguous = value => value instanceof ByteBranch ? value.slice() : value;
    const atByte = (bytes, pos) => bytes instanceof ByteBranch ? bytes.at(pos) : bytes[pos];
    class ByteBranch {
        constructor(left, right) {
            this.left = left;
            this.right = right;
            this.length = left.length + right.length;
            this.height = Math.max(height(left), height(right)) + 1;
        }
        static balance(a, b) {
            if (height(a) > height(b) + 1) {
                const {left, right} = a;
                if (height(left) >= height(right)) return new ByteBranch(left, new ByteBranch(right, b));
                return new ByteBranch(new ByteBranch(left, right.left), new ByteBranch(right.right, b));
            }
            if (height(b) > height(a) + 1) {
                const {left, right} = b;
                if (height(right) >= height(left)) return new ByteBranch(new ByteBranch(a, left), right);
                return new ByteBranch(new ByteBranch(a, left.left), new ByteBranch(left.right, right));
            }
            return new ByteBranch(a, b);
        }
        static join(a, b) {
            if (!a.length) return b;
            if (!b.length) return a;
            const ah = height(a), bh = height(b);
            if (ah > bh + 1) return ByteBranch.balance(a.left, ByteBranch.join(a.right, b));
            if (bh > ah + 1) return ByteBranch.balance(ByteBranch.join(a, b.left), b.right);
            if (!ah && !bh && a.length + b.length <= bytePage) {
                const packed = new Uint8Array(a.length + b.length);
                packed.set(a);
                packed.set(b, a.length);
                return packed;
            }
            if (!bh && ah === 1 && a.right.length + b.length <= bytePage)
                return new ByteBranch(a.left, ByteBranch.join(a.right, b));
            if (!ah && bh === 1 && a.length + b.left.length <= bytePage)
                return new ByteBranch(ByteBranch.join(a, b.left), b.right);
            return new ByteBranch(a, b);
        }
        static replace(value, pos, octet) {
            if (value instanceof ByteBranch) {
                const {left, right} = value;
                return pos < left.length
                    ? ByteBranch.join(ByteBranch.replace(left, pos, octet), right)
                    : ByteBranch.join(left, ByteBranch.replace(right, pos - left.length, octet));
            }
            const start = pos - pos % bytePage, end = Math.min(start + bytePage, value.length);
            const page = value.slice(start, end);
            page[pos - start] = octet;
            if (start === 0 && end === value.length) return page;
            return ByteBranch.join(ByteBranch.join(value.subarray(0, start), page), value.subarray(end));
        }
        at(pos) {
            let data = this;
            while (data instanceof ByteBranch) {
                if (pos < data.left.length) data = data.left;
                else { pos -= data.left.length; data = data.right; }
            }
            return data[pos];
        }
        subarray(from, to) {
            if (from === 0 && to === this.length) return this;
            if (from === to) return new Uint8Array();
            const split = this.left.length;
            if (to <= split) return this.left.subarray(from, to);
            if (from >= split) return this.right.subarray(from - split, to - split);
            return ByteBranch.join(this.left.subarray(from, split), this.right.subarray(0, to - split));
        }
        slice() {
            const result = new Uint8Array(this.length);
            function copy(node, offset) {
                if (!(node instanceof ByteBranch)) { result.set(node, offset); return; }
                copy(node.left, offset);
                copy(node.right, offset + node.left.length);
            }
            copy(this, 0);
            return result;
        }
    }

    // Both evaluators admit a visit before fetching its item. Text has no
    // precomputed scalar count. Closing early leaves the suffix untouched.
    function* iterationItems(call, source, session, end) {
        const text = typeof source === "string";
        const frozen = !ownedBytes(call, source);
        // Both endpoints are signed i32. Even their largest distance is
        // exactly representable as a JS number. Visits remain zero-based.
        const count = call.range ? Math.max(0, Number(end - source)) :
            text ? -1 : typeof source === "bigint" ? Math.max(0, Number(source)) :
            frozen ? source.count : source.length;
        let visits = 0, offset = 0;
        const observe = session.observeIteration;
        function notify(phase) {
            try { observe?.({step:call.loop, phase, visits, count}); }
            catch (error) { session.observerFault = {error}; throw error; }
        }
        session.signal?.throwIfAborted();
        notify("open");
        try {
            for (;;) {
                session.signal?.throwIfAborted();
                if (text ? offset === source.length : visits === count) return;
                if (session.remaining === 0) throw new RangeError("Host iteration quota exhausted.");
                if (session.remaining !== undefined) session.remaining--;
                let item;
                if (text) {
                    item = String.fromCodePoint(source.codePointAt(offset));
                    offset += item.length;
                } else if (frozen) item = BigInt(source.at(visits));
                else if (call.range) item = source + BigInt(visits);
                else item = BigInt(typeof source === "bigint" ? visits : atByte(source, visits));
                visits++;
                notify("visit");
                session.signal?.throwIfAborted();
                yield item;
            }
        } finally { notify("close"); }
    }

    // Scalar-to-UTF-16 boundaries are local to one run. Forward walks reuse
    // their position, while random access scans at most one 64-scalar page
    // of an already visited prefix. Don't touch the suffix on a short read.
    class TextIndex {
        constructor(text) {
            this.text = text;
            this.pages = [0];
            this.index = this.offset = this.count = this.extent = 0;
            this.last = -1;
        }
        advance() {
            const value = this.text.codePointAt(this.offset);
            this.offset += value > 0xffff ? 2 : 1;
            if (++this.index > this.count) {
                this.count = this.index;
                this.extent = this.offset;
                if (this.index % 64 === 0) this.pages.push(this.offset);
            }
            return value;
        }
        seek(index) {
            if (index < 0 || index > this.text.length) return -1;
            if (index >= this.count) {
                this.index = this.count;
                this.offset = this.extent;
            } else if (index < this.index || (index >> 6) !== (this.index >> 6)) {
                this.index = index & ~63;
                this.offset = this.pages[index >> 6];
            }
            while (this.index < index) {
                if (this.offset === this.text.length) return -1;
                this.advance();
            }
            return this.offset;
        }
        at(index) {
            if (index >= 0 && index === this.last) return this.value;
            const start = this.seek(index);
            if (start < 0 || start === this.text.length) return -1;
            this.last = index;
            return this.value = this.advance();
        }
        length() {
            this.index = this.count;
            this.offset = this.extent;
            while (this.offset < this.text.length) this.advance();
            return this.count;
        }
    }

    function positions(session, text) {
        const entries = session.texts ??= [];
        if (entries[0]?.text === text) return entries[0];
        const match = entries.findIndex(item => item.text === text);
        const item = match < 0 ? new TextIndex(text) : entries.splice(match, 1)[0];
        entries.unshift(item);
        if (entries.length > 4) entries.pop();
        return item;
    }

    // Select and recovery can mix a frozen input with an owned byte array.
    const ownedBytes = (a, bytes) => !a.frozenInput || byteArray(bytes) || bytes instanceof ByteBranch;

    function evaluate({slots, result}, input, index, capture, session, suspended = false) {
        // Cache failures too. Recover can demand a shared failing slot twice.
        const memo = new Array(slots.length);
        function get(id) {
            if (memo[id] instanceof ScalarFault) throw memo[id];
            if (memo[id] !== undefined) return memo[id];
            try { return memo[id] = demand(id); }
            catch (error) {
                memo[id] = programFailure(error, session);
                throw error;
            }
        }
        function demand(id) {
            const a = slots[id];
            for (const g of a.guards)
                if ((get(Math.abs(g)) !== 0n) !== (g > 0)) return null;
            for (const n of a.after) get(n);
            const [x, y, z] = a.inputs;
            let value;
            if (a.column) return column(a, a.inputs.map(get).map(contiguous), session.charge);
            if (a.textHandler) {
                // Operand failures keep their original category and location.
                const left = get(x), right = y === undefined ? undefined : get(y);
                // Every text operand is already well formed. Joining two such
                // values preserves scalar boundaries. Check the length here
                // so a growing prefix never needs another surrogate scan.
                if (a.name === "Concat") {
                    if (right.length > byteLimit - left.length)
                        throw new ScalarFault(5n, "Concat failed at slot " + id + ". Value exceeds " +
                            byteLimit + " UTF-16 code units.");
                    return left + right;
                }
                try { return a.textHandler(a.name, contiguous(left), contiguous(right)); }
                catch (error) {
                    if (!(error instanceof TypeError || error instanceof RangeError)) throw error;
                    throw new ScalarFault(5n, a.name + " failed at slot " + id + ". " + error.message);
                }
            }
            if (a.field !== undefined) return get(x)[a.field];
            if (a.step) {
                const source = get(x);
                if (a.loop) {
                    const end = a.range ? get(z) : undefined;
                    let state = get(y);
                    const outer = position => get(a.inputs[position]);
                    for (const item of iterationItems(a, source, session, end)) {
                        const next = evaluate(a.step, state, item, outer, session);
                        session.signal?.throwIfAborted();
                        state = next.state;
                        if (next.stop) break;
                    }
                    return state;
                }
                const count = typeof source === "bigint" ? Number(source) : source.length;
                if (count < 0 || count > 65536) throw new ScalarFault(3n, "Fold limit at slot " + id + ".");
                let state = get(y);
                for (let i = 0; i < count; i++)
                    state = evaluate(a.step, state, BigInt(typeof source === "bigint" ? i : atByte(source, i)), undefined, session);
                return state;
            }
            switch (a.name) {
                case "Parameter": value = a.literal === 0 ? input : a.literal === 1 ? index : capture(a.literal); break;
                case "IterationResult": case "BlockResult": return {stop:get(x), state:get(y)};
                case "Pack": return a.inputs.map(get);
                case "OptionalValue": return get(x) === 0n ? neutral(a.type) : get(y);
                case "PublishRecord": case "PublishRecordResult": {
                    const {attempted, start} = a.record;
                    const error = attempted ? Number(get(x)) : 0;
                    if (error < 0 || error > 5) throw new ScalarFault(5n, "Invalid result error code at slot " + id + ".");
                    if (error) return {ok:false, error, value:null};
                    let next = start;
                    function publish(layout) {
                        const fields = Object.fromEntries(layout.keys.map((name, i) => {
                            const child = layout.children[i];
                            if (typeof child !== "string") return [name, publish(child)];
                            const v = get(a.inputs[next++]);
                            return [name, Array.isArray(v) || ArrayBuffer.isView(v) || v instanceof ByteBranch
                                ? v.slice() : v];
                        }));
                        return {type:layout.type, fields};
                    }
                    const record = publish(a.record);
                    return attempted ? {ok:true, error:0, value:record} : record;
                }
                case "PublishResult": {
                    const error = Number(get(x));
                    if (error < 0 || error > 5) throw new ScalarFault(5n, "Invalid result error code at slot " + id + ".");
                    return {ok:error === 0, error, value:error === 0 ? get(y) : null};
                }
                case "PublishOption": {
                    const tag = get(x);
                    if (tag !== 0n && tag !== 1n) throw new ScalarFault(5n, "Invalid option tag at slot " + id + ".");
                    return {hasValue:tag === 1n, value:tag === 1n ? get(y) : null};
                }
                case "RecordError": case "FailureCode": case "ValueOrDefault":
                    try {
                        const actual = get(x);
                        return a.name === "ValueOrDefault" ? actual : 0n;
                    } catch (error) {
                        programFailure(error, session);
                        if (a.name !== "ValueOrDefault") return error.code;
                        return neutral(a.type);
                    }
                case "Require": {
                    const condition = get(x);
                    if (!a.proven && condition === 0n) throw new ScalarFault(4n, "Contract failed at slot " + id + ".");
                    return get(y);
                }
                case "RecoverRecord": case "Recover":
                    try { value = get(x); }
                    catch (error) {
                        programFailure(error, session);
                        value = get(y);
                    }
                    break;
                case "Truth": value = get(x) !== 0n; break;
                case "Flag": value = get(x) ? 1n : 0n; break;
                case "Not": value = !get(x); break;
                case "Same": value = get(x) === get(y); break;
                case "Different": value = get(x) !== get(y); break;
                case "AtLeast": value = ordinal(get(x)) >= ordinal(get(y)); break;
                case "AtMost": value = ordinal(get(x)) <= ordinal(get(y)); break;
                case "Greater": value = ordinal(get(x)) > ordinal(get(y)); break;
                case "CodePoint": {
                    const cp = Number(get(x));
                    if (cp < 0 || cp > 0x10ffff || (cp >= 0xd800 && cp <= 0xdfff))
                        throw new ScalarFault(3n, "Invalid code point at slot " + id + ".");
                    return String.fromCodePoint(cp);
                }
                case "CodePointAt": {
                    const value = positions(session, get(x)).at(Number(get(y)));
                    if (value >= 0) return BigInt(value);
                    throw new ScalarFault(3n, "Code point index out of range at slot " + id + ".");
                }
                case "CodePointRange": {
                    const text = get(x), start = Number(get(y)), end = Number(get(z));
                    if (start >= 0 && start <= end && end <= text.length) {
                        const offsets = positions(session, text);
                        const first = start === 0 ? 0 : offsets.seek(start);
                        const limit = start === end ? first : offsets.seek(end);
                        if (first >= 0 && limit >= 0)
                            return a.measureOnly ? {length:limit - first} : text.slice(first, limit);
                    }
                    throw new ScalarFault(3n, "Code point range out of bounds at slot " + id + ".");
                }
                case "CodePointCount": return BigInt(positions(session, get(x)).length());
                case "Length": case "Count": return BigInt(get(x).length);
                case "CountAppend": {
                    const length = get(x), limit = get(y);
                    if (length < 0n || length >= limit || limit > maxArrayLength)
                        throw new ScalarFault(5n, "Invalid array length or limit at slot " + id + ".");
                    return length + 1n;
                }
                case "CountReplace": {
                    const length = get(x), index = get(y);
                    if (length < 0n || length > maxArrayLength)
                        throw new ScalarFault(5n, "Invalid array length at slot " + id + ".");
                    if (index < 0n || index >= length)
                        throw new ScalarFault(3n, "Array index out of bounds at slot " + id + ".");
                    return length;
                }
                case "FormatPrimitive": case "FormatInt": case "FormatLong": return String(get(x));
                case "ParseInt": {
                    const text = get(x);
                    const parsed = Number(text) | 0;
                    if (String(parsed) !== text)
                        throw new ScalarFault(5n, "Expected canonical signed 32-bit integer at slot " + id + ".");
                    return BigInt(parsed);
                }
                case "Byte": {
                    const octet = get(x);
                    if (octet < 0n || octet > 255n) throw new ScalarFault(1n, "Byte overflow at slot " + id + ".");
                    return Uint8Array.of(Number(octet));
                }
                case "ReplaceByte": {
                    const bytes = get(x), offset = Number(get(y)), octet = get(z);
                    if (offset < 0 || offset >= bytes.length)
                        throw new ScalarFault(5n, "Byte index out of range at slot " + id + ".");
                    if (octet < 0n || octet > 255n) throw new ScalarFault(1n, "Byte overflow at slot " + id + ".");
                    return ByteBranch.replace(bytes, offset, Number(octet));
                }
                case "ByteCount": {
                    const bytes = get(x);
                    return BigInt(ownedBytes(a, bytes) ? bytes.length : bytes.count);
                }
                case "ByteAt": {
                    const bytes = get(x), offset = Number(get(y));
                    const owned = ownedBytes(a, bytes);
                    if (offset < 0 || offset >= (owned ? bytes.length : bytes.count))
                        throw new ScalarFault(5n, "Byte index out of range at slot " + id + ".");
                    return BigInt(owned ? atByte(bytes, offset) : bytes.byteAt(offset));
                }
                case "Slice": {
                    const bytes = get(x), offset = Number(get(y)), size = Number(get(z));
                    const owned = ownedBytes(a, bytes);
                    if (offset < 0 || size < 0 || offset + size > (owned ? bytes.length : bytes.count))
                        throw new ScalarFault(3n, "Slice out of range at slot " + id + ".");
                    return owned ? bytes.subarray(offset, offset + size) : bytes.slice(offset, size);
                }
                case "Retain": {
                    const bytes = get(x);
                    if (ownedBytes(a, bytes)) return bytes.slice();
                    if (bytes.count > byteLimit) throw new ScalarFault(5n, "Byte limit at slot " + id + ".");
                    return bytes.toArray();
                }
                case "ConcatBytes": {
                    const left = get(x), right = get(y), size = left.length + right.length;
                    if (size > byteLimit) throw new ScalarFault(5n, "Byte limit at slot " + id + ".");
                    return ByteBranch.join(left, right);
                }
                case "CastChecked": {
                    const n = ordinal(get(x));
                    if (a.type !== "char") return checked(a, n);
                    if (n < 0n || n > 0x10ffffn || n >= 0xd800n && n <= 0xdfffn)
                        throw new ScalarFault(5n, "Invalid Unicode scalar at slot " + id + ".");
                    return String.fromCodePoint(Number(n));
                }
                case "ConstU64": return BigInt.asUintN(32, get(x)) << 32n | BigInt.asUintN(32, get(y));
                case "BitNot": return word(a.type, ~get(x));
                case "BitAt": case "BitAtEnd": case "WithBit": case "WithBitEnd": {
                    const source = get(x), offset = get(y), bit = z === undefined ? undefined : get(z);
                    const width = BigInt(widths.get(slots[x].type));
                    const position = a.name.endsWith("End") ? width - offset : offset;
                    if (position < 0n || position >= width)
                        throw new ScalarFault(3n, "Bit outside the operand width at slot " + id + ".");
                    if (bit === undefined) return (source >> position) & 1n;
                    const mask = 1n << position;
                    return word(a.type, bit === 0n ? source & ~mask : source | mask);
                }
                case "BitAnd": value = get(x) & get(y); break;
                case "BitOr": value = get(x) | get(y); break;
                case "BitXor": value = get(x) ^ get(y); break;
                case "RotateLeft": case "RotateRight":
                case "Shl": case "Shr": case "Ushr": {
                    const left = get(x), shift = get(y), bits = widths.get(a.type);
                    if (shift < 0n || shift >= bits) throw new ScalarFault(3n, "Shift count out of range at slot " + id + ".");
                    if (a.name === "RotateLeft" || a.name === "RotateRight") {
                        const raw = BigInt.asUintN(bits, left);
                        const n = a.name === "RotateLeft" ? shift : BigInt(bits) - shift;
                        return word(a.type, (raw << n) | (raw >> (BigInt(bits) - n)));
                    }
                    if (a.name === "Shr") return left >> shift;
                    return word(a.type, a.name === "Shl" ? left << shift : BigInt.asUintN(bits, left) >> shift);
                }
                case "Const": value = a.type === "char" ? String.fromCodePoint(a.literal) : BigInt(a.literal); break;
                case "Text": value = a.text; break;
                case "Bytes": value = a.bytes; break;
                case "Lines": value = a.lines; break;
                case "Select": value = get(get(x) !== 0n ? y : z); break;
                case "Copy": case "Widen": case "Narrow": value = get(x); break;
                case "Const64": value = (get(x) << 32n) | BigInt.asUintN(32, get(y)); break;
                case "Nonzero": value = get(x) !== 0n ? 1n : 0n; break;
                case "Less": value = ordinal(get(x)) < ordinal(get(y)) ? 1n : 0n; break;
                case "Add": value = get(x) + get(y); break;
                case "Sub": value = get(x) - get(y); break;
                case "Mul": value = get(x) * get(y); break;
                case "Div": case "Mod": {
                    const left = get(x), right = get(y);
                    if (right === 0n) throw new ScalarFault(2n, "Division by zero at slot " + id + ".");
                    value = a.name === "Div" ? left / right : left % right;
                    break;
                }
                default: throw new Error("Unknown operation at slot " + id + ".");
            }
            return number(a.type) && !a.proven ? checked(a, value) : value;
        }
        return suspended ? {slots, result, get, memo} : get(result);
    }

    // The work stack owns suspended visits. A local is a reference to one
    // invocation cell. Reading the last value of a long recurrence can then
    // walk earlier cells without a recursive JavaScript call per visit.
    function runBlocks(main, input, session) {
        const root = evaluate(main, input, undefined, undefined, session, true);
        const stack = [];
        function push(frame, id) {
            if (frame.memo[id] === undefined)
                stack.push({frame, id, sequence:settle(frame, id)});
        }
        function* settle(frame, id) {
            const {slots, get, memo} = frame;
            const a = slots[id];
            for (const g of a.guards) {
                yield [frame, Math.abs(g)];
                if ((get(Math.abs(g)) !== 0n) !== (g > 0)) { memo[id] = null; return; }
            }
            for (const n of a.after) { yield [frame, n]; get(n); }
            const [x, y, z] = a.inputs;
            if (a.form === "argument" && id > 2) {
                const source = frame.call.inputs[id - 1];
                yield [frame.parent, source];
                memo[id] = frame.parent.get(source);
                return;
            }
            if (a.name === "BlockState") { memo[id] = {frame, fields:a.inputs}; return; }
            if (a.local !== undefined) {
                yield [frame, x];
                const state = get(x), source = state.fields[a.local];
                yield [state.frame, source];
                memo[id] = state.frame.get(source);
                return;
            }
            if (a.loop) {
                yield [frame, x];
                const source = get(x);
                if (a.range) yield [frame, z];
                const end = a.range ? get(z) : undefined;
                yield [frame, y];
                let state = get(y);
                for (const item of iterationItems(a, source, session, end)) {
                    const child = evaluate(a.step, state, item, undefined, session, true);
                    child.parent = frame;
                    child.call = a;
                    yield [child, child.result];
                    const next = child.get(child.result);
                    session.signal?.throwIfAborted();
                    state = next.state;
                    if (next.stop) break;
                }
                memo[id] = state;
                return;
            }
            // Precede the common primitive evaluator with its demanded
            // cells. Recovery inspects cached faults without forcing a default.
            switch (a.name) {
                case "Recover": case "RecoverRecord":
                    yield [frame, x];
                    if (memo[x] instanceof ScalarFault) yield [frame, y];
                    break;
                case "RecordError": case "ValueOrDefault": case "FailureCode":
                    yield [frame, x];
                    break;
                case "Select":
                    yield [frame, x];
                    yield [frame, get(x) !== 0n ? y : z];
                    break;
                case "Require": case "OptionalValue": case "PublishOption":
                    yield [frame, x];
                    if (a.name === "PublishOption" ? get(x) === 1n : get(x) !== 0n) yield [frame, y];
                    break;
                case "PublishRecordResult": case "PublishResult":
                    yield [frame, x];
                    if (get(x) === 0n)
                        for (const n of a.inputs.slice(1)) { yield [frame, n]; get(n); }
                    break;
                default:
                    for (const n of a.inputs) {
                        yield [frame, n];
                        const value = get(n);
                        if (n === x && a.step) {
                            const count = typeof value === "bigint" ? Number(value) : value.length;
                            if (count < 0 || count > 65536) break;
                        }
                    }
            }
            get(id);
        }

        push(root, root.result);
        try {
            while (stack.length) {
                session.signal?.throwIfAborted();
                const {frame, id, sequence} = stack[stack.length - 1];
                try {
                    const next = sequence.next();
                    if (!next.done) { push(...next.value); continue; }
                } catch (error) {
                    frame.memo[id] = programFailure(error, session);
                }
                stack.pop();
            }
            return root.get(root.result);
        } finally {
            while (stack.length) stack.pop().sequence.return();
        }
    }

    globalThis.GiveScalar = Object.freeze({ read });

    // Only the optional frozen entry point can supply a resident table.
    const frozen = globalThis.GiveFrozen;
    if (typeof frozen?.openReader === "function") {
        async function bind(plan, source, pin, options) {
            const {bytes, table} = await frozen.openReader(plan, source, pin, options?.limits);
            return compile(bytes, options, table);
        }
        globalThis.GiveFrozen = Object.freeze({...frozen, bind});
    }
})();
