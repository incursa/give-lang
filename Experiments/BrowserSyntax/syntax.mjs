// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Decode the pilot's length-prefixed observation. Give's Length and
// JavaScript string offsets both count UTF-16 code units.
function observation(report) {
    let at = 0;
    function number() {
        const end = report.indexOf(":", at);
        const field = report.slice(at, end);
        if (end < 0 || !/^-?\d+$/.test(field) || Number(field) !== (Number(field) | 0))
            throw new TypeError("Invalid observation number");
        at = end + 1;
        return Number(field);
    }
    function string() {
        const length = number();
        if (length < 0 || length > report.length - at) throw new TypeError("Invalid observation length");
        const value = report.slice(at, at + length);
        at += length;
        return value;
    }
    const text = string();
    const events = [];
    while (at < report.length) {
        const parent = number(), ordinal = number();
        const fullStart = number(), start = number(), end = number(), fullEnd = number();
        const missing = number();
        if (missing !== 0 && missing !== 1) throw new TypeError("Invalid missing token flag");
        const slot = string(), kind = string();
        const leading = string(), skipped = string();
        const token = Object.freeze({text: string(), leading, trailing: string(), skipped,
            missing: missing === 1, diagnostic: string()});
        events.push(Object.freeze({parent, ordinal, slot, kind, token, fullStart, start, end, fullEnd}));
    }
    if (events[0]?.kind !== "Unit" || events[0].fullEnd !== text.length)
        throw new TypeError("Missing document or invalid span");
    // Each event covers exactly its children's interval. Validate the
    // preorder as well as token widths before publishing a snapshot.
    const stack = [];
    let consumed = 0;
    function close() {
        const {index, next, last} = stack.pop();
        const owner = events[index];
        if (!next || owner.end !== last.end || owner.fullEnd !== last.fullEnd)
            throw new TypeError("Invalid syntax extent");
    }
    for (const [index, row] of events.entries()) {
        const {parent, ordinal, start, end, fullStart, fullEnd, token} = row;
        while (stack.length && stack.at(-1).index !== parent) close();
        if (!index) {
            if (parent !== -1 || fullStart !== 0) throw new TypeError("Invalid document root");
        } else {
            const frame = stack.at(-1);
            if (!frame || ordinal !== frame.next++ || fullStart !== consumed ||
                (!ordinal && events[parent].start !== start))
                throw new TypeError("Invalid syntax child");
            frame.last = row;
        }
        if (row.kind !== "Token") {
            stack.push({index, next: 0});
            continue;
        }
        if (start !== consumed + token.leading.length + token.skipped.length ||
            end !== start + token.text.length || fullEnd !== end + token.trailing.length ||
            text.slice(consumed, fullEnd) !== token.leading + token.skipped + token.text + token.trailing ||
            (row.slot === "eof") !== (index === events.length - 1) ||
            (token.missing || row.slot === "eof") !== (token.text === ""))
            throw new TypeError("Invalid token range");
        consumed = fullEnd;
    }
    while (stack.length) close();
    if (consumed !== text.length || events.at(-1).start !== consumed)
        throw new TypeError("Invalid end of source");
    return Object.freeze({text, events: Object.freeze(events)});
}

// A line break belongs to the preceding line, including both units of
// CRLF. Keep an empty final line when the document ends in a line break.
function lineStarts(text) {
    const starts = [0];
    for (let i = 0; i < text.length; i++) {
        if (text[i] === "\r" && text[i + 1] === "\n") i++;
        if (text[i] === "\r" || text[i] === "\n") starts.push(i + 1);
    }
    return starts;
}

function checkIndex(value, limit) {
    if (!Number.isInteger(value) || value < 0 || value >= limit)
        throw new RangeError("Position outside syntax snapshot");
}

// Supply trusted images from one build and the corresponding browser value
// host. A failed entry never returns partial source or an old location.
export function createBrowserSyntax(instantiate, images) {
    function entry(name, inputs, output) {
        const module = new WebAssembly.Module(images[name]);
        const sections = WebAssembly.Module.customSections(module, "give.browser.values");
        if (sections.length !== 1) throw new TypeError("Expected a browser value entry");
        const signature = JSON.parse(new TextDecoder("utf-8", {fatal: true}).decode(sections[0]));
        if (signature.output !== output || !Array.isArray(signature.inputs) ||
            signature.inputs.length !== inputs.length || inputs.some((type, i) => type !== signature.inputs[i]))
            throw new TypeError("Unexpected signature for " + name);
        const run = instantiate(module);
        return (...args) => {
            const {status, value} = run(...args);
            if (status !== 0) throw Object.assign(new Error(name + " failed with Give status " + status), {status});
            return value;
        };
    }
    const source = entry("source", ["text"], "text");
    const preview = entry("preview", ["text"], "text");
    const locate = entry("occurrence", ["text", "text", "text", "int"], "int");
    const edit = entry("edit", ["text", "text", "text", "int", "text", "bool"], "text");

    // Keep replay data private and tied to the exact immutable snapshot.
    // A caller holding an older document may still branch from it.
    const revisions = new WeakMap();
    function remember(steps, history, report) {
        const doc = observation(report);
        revisions.set(doc, {steps, history, starts: lineStarts(doc.text)});
        return doc;
    }
    function lines(snapshot) {
        const revision = revisions.get(snapshot);
        if (!revision) throw new TypeError("Expected a syntax snapshot from this adapter");
        return revision.starts;
    }
    function positionAt(snapshot, offset) {
        const starts = lines(snapshot);
        checkIndex(offset, snapshot.text.length + 1);
        let line = 0, high = starts.length;
        while (line + 1 < high) {
            const middle = Math.floor((line + high) / 2);
            if (starts[middle] <= offset) line = middle;
            else high = middle;
        }
        return {line, column: offset - starts[line]};
    }
    function offsetAt(snapshot, line, column) {
        const starts = lines(snapshot);
        checkIndex(line, starts.length);
        const end = starts[line + 1] ?? snapshot.text.length + 1;
        checkIndex(column, end - starts[line]);
        return starts[line] + column;
    }
    function range(snapshot, index, includeTrivia = false) {
        lines(snapshot);
        checkIndex(index, snapshot.events.length);
        if (typeof includeTrivia !== "boolean") throw new TypeError("Expected a trivia flag");
        const event = snapshot.events[index];
        return {
            start: positionAt(snapshot, includeTrivia ? event.fullStart : event.start),
            end: positionAt(snapshot, includeTrivia ? event.fullEnd : event.end)
        };
    }
    function version(steps, snapshot) {
        if (typeof snapshot === "string") return ["", snapshot];
        const previous = revisions.get(snapshot);
        if (!previous || previous.steps !== steps) throw new TypeError("Expected a matching syntax snapshot");
        return [previous.history, snapshot.text];
    }
    return Object.freeze({
        source, positionAt, offsetAt, range,
        preview: steps => remember(steps, "", preview(steps)),
        locate(steps, snapshot, offset) {
            return locate(steps, ...version(steps, snapshot), offset);
        },
        edit(steps, snapshot, offset, replacement, complete = true) {
            const [history, text] = version(steps, snapshot);
            const report = edit(steps, history, text, offset, replacement, complete);
            return remember(steps, history + offset + ":" + replacement + "\n", report);
        }
    });
}

// Resolve each file beside the imported adapter, including when it lives
// below the page's base URL. A local host can supply its own byte transport.
export async function loadBrowserSyntax(instantiate, {base = import.meta.url, request = globalThis.fetch} = {}) {
    async function image(role) {
        const file = "Pilot.Browser" + role + ".wasm";
        const response = await request(new URL(file, base));
        if (!response.ok) throw new Error("Cannot load " + file + " (HTTP " + response.status + ")");
        return [role.toLowerCase(), await response.arrayBuffer()];
    }
    const entries = await Promise.all(["Source", "Preview", "Occurrence", "Edit"].map(image));
    const syntax = createBrowserSyntax(instantiate, Object.fromEntries(entries));
    // Both entries take and return text. Verify the roles before exposing
    // either result as Give source, even if two valid images were swapped.
    if (syntax.preview("x").text !== syntax.source("x")) throw new TypeError("Inconsistent syntax images");
    return syntax;
}
