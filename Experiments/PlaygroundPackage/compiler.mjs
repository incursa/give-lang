// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

function isInt(n) {
    return Number.isInteger(n) && n === (n | 0);
}

// The worker reports either a diagnostic or a program. An unreadable
// reply has no source location and must never replace a saved download.
function readReply(data, length) {
    if (data && typeof data === 'object') {
        const fields = Object.keys(data);
        if (fields.length === 1) {
            if (typeof data.problem === 'string' && data.problem) throw new Error(data.problem);
            if (Number.isInteger(data.offset) && data.offset >= 0 && data.offset <= length) return data;
            if (Number.isInteger(data.arity) && data.arity >= 0) return data;
        }
        if (fields.length === 2 && data.bytes instanceof Uint8Array && data.bytes.length && data.result) {
            const {status, value, error} = data.result;
            if (status === 0 && isInt(value) && error === null) return data;
            const faults = [null, 'Overflow', 'DivisionByZero', 'Bounds', 'Contract', 'InvalidValue'];
            if (isInt(status) && status > 0 && status < faults.length && value === 0 && error === faults[status])
                return data;
        }
    }
    throw new Error('Invalid Give compiler response.');
}

// One worker per edit. Cancellation and time limits also stop compilation.
export async function compileAndRun(source, args = [], {signal, timeoutMs} = {}) {
    if (typeof source !== 'string') throw new TypeError('Expected Give source text.');
    if (!Array.isArray(args)) throw new TypeError('Expected an array of arguments.');
    for (const n of args) {
        if (!isInt(n)) throw new RangeError('Expected signed 32-bit integers.');
    }
    if (timeoutMs !== undefined && (!Number.isInteger(timeoutMs) || timeoutMs < 1 || timeoutMs > 2147483647))
        throw new RangeError('Expected a positive timeout in milliseconds up to 2147483647.');
    signal?.throwIfAborted();
    const worker = new Worker(new URL('./compiler.worker.js', import.meta.url));
    let timer, abort;
    try {
        return await new Promise((resolve, reject) => {
            abort = () => reject(signal.reason);
            signal?.addEventListener('abort', abort, {once:true});
            if (timeoutMs !== undefined)
                timer = setTimeout(() => reject(new DOMException('Give compiler timed out.', 'TimeoutError')), timeoutMs);
            worker.onerror = event => reject(new Error(event.message || 'Cannot start Give compiler worker.'));
            worker.onmessageerror = () => reject(new Error('Cannot read Give compiler response.'));
            worker.onmessage = ({data}) => {
                try { resolve(readReply(data, source.length)); }
                catch (error) { reject(error); }
            };
            worker.postMessage({source, args});
        });
    } finally {
        worker.terminate();
        clearTimeout(timer);
        signal?.removeEventListener('abort', abort);
    }
}
