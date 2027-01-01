// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// The playground is a single-int host. These are browser resource budgets,
// independent of what the Give grammar or a different host can accept.
export const imageLimit = 1024 * 1024;

// Give and DOM text use UTF-16 offsets. A caret must never bisect one
// scalar or the CRLF pair that a textarea displays as a single line break.
function position(source, offset) {
    if (!Number.isSafeInteger(offset) || offset < 0 || offset > source.length ||
        (source[offset - 1] === "\r" && source[offset] === "\n") ||
        source.codePointAt(offset - 1) > 0xffff)
        throw new TypeError("The Give compiler returned an invalid UTF-16 error offset.");
    let line = 1, start = 0;
    for (let i = 0; i < offset; i++) {
        if (source[i] !== "\r" && source[i] !== "\n") continue;
        if (source[i] === "\r" && source[i + 1] === "\n") i++;
        line++;
        start = i + 1;
    }
    return Object.freeze({offset, line, column: offset - start + 1});
}

function describe({line, column, offset}) {
    return "line " + line + ", column " + column + " (UTF-16 offset " + offset + ")";
}

// Give reports a point, so describe only what starts there. Keep control
// characters and direction changes out of the rendered diagnostic.
function context(source, offset) {
    const code = source.codePointAt(offset);
    if (code === undefined) return "";
    if (code === 13 || code === 10) return " at the end of the line";
    if (code < 32 || code >= 127)
        return " near U+" + code.toString(16).toUpperCase().padStart(4, "0");
    const token = /^[A-Za-z_][A-Za-z_0-9]{0,30}(?![A-Za-z_0-9])/.exec(source.slice(offset, offset + 32));
    if (token) return ' near "' + token[0] + '"';
    return ";,.(){}[]+-*/%=!:?@".includes(source[offset]) ? ' near "' + source[offset] + '"' : "";
}

// Keep the original point shape for existing consumers. Only expose
// diagnostic details for the exact source that produced them.
export class CompilerRefusal extends SyntaxError {
    #source;
    #point;
    #diagnostic;

    constructor(source, offset, diagnostic) {
        const point = position(source, offset);
        let detail;
        if (diagnostic !== undefined) {
            const {code, message, end} = diagnostic ?? {};
            if (typeof code !== "string" || !/^GB\d{3}$/.test(code) ||
                typeof message !== "string" || !/^[ -~]{1,512}$/.test(message) || !message.trim() ||
                !Number.isSafeInteger(end) || end < offset || Object.keys(diagnostic).length !== 3 ||
                !["code", "message", "end"].every(key => Object.hasOwn(diagnostic, key)))
                throw new TypeError("Invalid Give compiler diagnostic.");
            position(source, end);
            detail = Object.freeze({code, message, end});
        }
        const near = context(source, offset);
        const hint = !source.length ? "Enter a Give program to compile." :
            offset === source.length ? "Check the end of the source for missing code or a closing delimiter." :
            "Check the syntax and the features supported by the browser compiler.";
        super(detail ? detail.code + " at " + describe(point) + near + ". " + detail.message :
            "Invalid or unsupported Give at " + describe(point) + near + ". " + hint);
        this.#diagnostic = detail;
        this.name = "CompilerRefusal";
        this.#source = source;
        this.#point = point;
    }

    diagnosticFor(source) { return this.matches(source) ? this.#diagnostic ?? null : null; }
    matches(source) { return source === this.#source; }
    locationFor(source) { return this.matches(source) ? this.#point : null; }
}

export function checkSource(source) {
    if (typeof source !== "string") throw new TypeError("Provide the Give source as text.");
    // A Unicode regexp matches a valid pair as one scalar, outside this range.
    const invalid = source.search(/[\ud800-\udfff]/u);
    if (invalid >= 0) throw new TypeError("Unpaired surrogate at " + describe(position(source, invalid)) + ".");
}

export function emitted(source, response) {
    const {bytes, offset} = response ?? {};
    if (!(bytes instanceof Uint8Array))
        throw new TypeError("The Give compiler did not return a byte array.");
    const detail = Object.hasOwn(response, "diagnostic") ? response.diagnostic : undefined;
    if (Array.isArray(response) || !Object.hasOwn(response, "bytes") || !Object.hasOwn(response, "offset") ||
        Object.keys(response).length !== (detail !== undefined && !bytes.length ? 3 : 2))
        throw new TypeError("Unexpected fields in the Give compiler response.");
    if (!(bytes.buffer instanceof ArrayBuffer) || bytes.buffer.resizable || bytes.buffer.detached)
        throw new TypeError("Expected Give compiler output in a private fixed buffer.");
    if (!bytes.length) throw new CompilerRefusal(source, offset, detail);
    if (offset !== -1)
        throw new TypeError("The Give compiler returned both a module and an error offset.");
    if (bytes.length > imageLimit)
        throw new RangeError("The emitted Wasm exceeds the 1 MiB playground limit.");
    return new Uint8Array(bytes);
}

// Workers exchange a complete program in one fixed, private buffer.
// Module validation and instantiation stay off the UI thread.
const header = [0, 97, 115, 109, 1, 0, 0, 0];
export function checkProgramTransfer(value) {
    if (!(value instanceof Uint8Array) || value.length <= header.length || value.length > imageLimit ||
        !(value.buffer instanceof ArrayBuffer) || value.buffer.resizable ||
        value.byteLength !== value.buffer.byteLength || header.some((byte, i) => value[i] !== byte))
        throw new TypeError("Expected bounded Wasm bytes in a private fixed buffer.");
}

export function argument(input) {
    if (typeof input !== "bigint" || input < -2147483648n || input > 2147483647n)
        throw new RangeError("Expected one signed 32-bit integer as a bigint.");
    return Number(input);
}

// Match the diagnostic strings consumed by the playground, including the
// spelling it uses for arithmetic and range faults.
const failures = ["", "Overflow", "Division by zero", "Index or shift out of range", "Contract", "InvalidValue"];
export function checkedPair(pair) {
    if (!Array.isArray(pair) || pair.length !== 2 || Object.keys(pair).length !== 2 ||
        !Object.hasOwn(pair, 0) || !Object.hasOwn(pair, 1))
        throw new TypeError("Expected a Give status and an integer result.");
    const [status, value] = pair;
    if (!Number.isInteger(status) || status < 0 || status >= failures.length) {
        const detail = Number.isInteger(status) ? " " + status : "";
        throw new TypeError("The Wasm program returned an unknown Give status" + detail + ".");
    }
    if (!Number.isInteger(value) || value < -2147483648 || value > 2147483647)
        throw new TypeError("Expected a signed i32 result.");
    if (status && value !== 0)
        throw new TypeError("Expected a zero payload for Give status " + status + ".");
    return pair;
}

export function result(pair) {
    const [status, value] = checkedPair(pair);
    return status === 0 ? {output: String(value), diagnostics: []} : {output: "", diagnostics: [failures[status]]};
}
