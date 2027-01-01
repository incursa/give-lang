// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import {argument, checkProgramTransfer, checkSource, CompilerRefusal, result} from "./contract.mjs";

function startWorker() {
    return new Worker(new URL("./worker.mjs", import.meta.url), {type: "module"});
}

function readReply(data, request) {
    const invalid = () => { throw new TypeError("Unexpected Give compiler worker response."); };
    if (!request || request.received || Array.isArray(data) || !Object.hasOwn(data, "id") ||
        !Object.hasOwn(data, "kind") || data.kind !== request.kind) invalid();
    const fields = Object.keys(data).length;
    if (Object.hasOwn(data, "error")) {
        if (typeof data.error !== "string" || !data.error.trim())
            throw new TypeError("The Give worker returned an invalid diagnostic.");
        const restart = Object.hasOwn(data, "restart");
        if (restart && (data.restart !== true || request.kind !== "compile")) invalid();
        if (fields !== (restart ? 4 : 3)) invalid();
        return {error: new Error(data.error), restart};
    }
    if (Object.hasOwn(data, "offset") && request.kind === "compile") {
        const detailed = Object.hasOwn(data, "diagnostic") && data.diagnostic !== undefined;
        if (fields !== (detailed ? 4 : 3)) invalid();
        return {error: new CompilerRefusal(request.source, data.offset, detailed ? data.diagnostic : undefined)};
    }
    if (fields !== 3) invalid();
    if (!Object.hasOwn(data, "value")) invalid();
    if (request.kind === "run") return {value: result(data.value)};
    // Snapshot even a custom transport's reply before yielding to the caller.
    checkProgramTransfer(data.value);
    return {value: new Uint8Array(data.value)};
}

// One playground owns one worker. The callable retains its own verified
// bytes so an edit or worker restart cannot change an earlier program.
export class BrowserCompiler {
    get mode() { return "self-hosted-compiler-wasm"; }

    #start;
    #timeout;
    #worker;
    #pending = new Map();
    #next = 0;
    #last;

    constructor({start = startWorker, timeoutMs} = {}) {
        if (typeof start !== "function") throw new TypeError("Expected a compiler worker factory.");
        // Browser timers convert the delay to a signed 32-bit integer.
        if (timeoutMs !== undefined && (!Number.isInteger(timeoutMs) || timeoutMs < 1 || timeoutMs > 2147483647))
            throw new RangeError("The compiler worker budget must be 1 to 2147483647 milliseconds.");
        this.#start = start;
        this.#timeout = timeoutMs;
    }

    #stop(message) {
        const worker = this.#worker;
        this.#worker = undefined;
        for (const request of this.#pending.values()) {
            clearTimeout(request.timer);
            request.cancelled = message;
            request.reject(new Error(message));
        }
        this.#pending.clear();
        // Drop ownership first. A broken transport may report another
        // error or throw while closing. It cannot keep requests alive.
        try { worker?.terminate(); }
        catch { /* The callers have already received the failure. */ }
    }

    dispose() {
        this.#stop("The Give playground was closed.");
        this.#last = undefined;
    }

    #open() {
        let worker;
        try { worker = this.#start(); }
        catch { throw new Error("Cannot start the Give compiler. Check module worker support and the worker URL."); }
        if (!worker || typeof worker.postMessage !== "function" || typeof worker.terminate !== "function")
            throw new TypeError("Expected a dedicated Give compiler worker.");
        worker.onerror = event => {
            event.preventDefault();
            if (this.#worker === worker) this.#stop("The Give compiler worker failed. Check the local compiler files.");
        };
        worker.onmessageerror = () => {
            if (this.#worker === worker) this.#stop("Cannot decode the Give compiler worker response.");
        };
        worker.onmessage = ({data}) => {
            if (this.#worker !== worker) return;
            const request = this.#pending.get(data?.id);
            let reply;
            try { reply = readReply(data, request); }
            catch (error) { return this.#stop(error.message); }
            if (reply.restart) return this.#stop(reply.error.message);
            request.received = true;
            request.resolve(reply);
        };
        return worker;
    }

    async #request(kind, payload) {
        const worker = this.#worker ??= this.#open();
        const id = ++this.#next;
        const request = {kind, source: payload.source};
        try {
            const reply = await new Promise((resolve, reject) => {
                request.resolve = resolve;
                request.reject = reject;
                if (this.#timeout !== undefined) request.timer = setTimeout(() => {
                    if (this.#pending.has(id)) this.#stop(
                        "Give " + kind + " exceeded the " + this.#timeout + " ms worker budget. Try a smaller program.");
                }, this.#timeout);
                this.#pending.set(id, request);
                try {
                    if (kind === "compile") worker.postMessage({id, kind, source: payload.source});
                    else {
                        const bytes = payload.bytes.slice();
                        worker.postMessage({id, kind, bytes, input: payload.input}, [bytes.buffer]);
                    }
                } catch { this.#stop("Cannot send the " + kind + " request to the Give worker."); }
            });
            // A newer edit or dispose can win after onmessage but before
            // this continuation. Keep the request cancellable until here.
            if (request.cancelled) throw new Error(request.cancelled);
            if (reply.error) throw reply.error;
            return kind === "compile" ? this.#remember(payload.source, reply.value) : reply.value;
        } finally {
            clearTimeout(request.timer);
            this.#pending.delete(id);
        }
    }

    async compile(program) {
        if (this.#pending.size) this.#stop("A newer Give program superseded this request.");
        const source = program?.source;
        checkSource(source);
        if (typeof program.url !== "string") throw new TypeError("Expected a playground program URL.");
        // The URL identifies a prebuilt example. Edits at that URL need the
        // exact text supplied on this call, including trivia and line endings.
        if (this.#last?.source === source) return this.#last.execute;
        return this.#request("compile", {source});
    }

    #remember(source, bytes) {
        const execute = async (...args) => {
            if (args.length !== 1) throw new RangeError("The playground takes exactly one int input.");
            const [input] = args;
            argument(input);
            return this.#request("run", {bytes, input});
        };
        this.#last = {source, execute};
        return execute;
    }
}

export default new BrowserCompiler();
