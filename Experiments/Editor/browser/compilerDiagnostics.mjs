// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// The Give entry reports one UTF-16 boundary, including EOF. Only the
// compiler can supply a token width or a more specific reason for refusal.
function locate(source, offset) {
    if (!Number.isSafeInteger(offset) || offset < 0 || offset > source.length ||
        (source[offset - 1] === '\r' && source[offset] === '\n') ||
        /[\uDC00-\uDFFF]/.test(source[offset] ?? '')) return null;

    let line = 1, start = 0;
    for (let i = 0; i < offset; i++) {
        if (source[i] === '\r' || source[i] === '\n') {
            if (source[i] === '\r' && source[i + 1] === '\n') i++;
            line++;
            start = i + 1;
        }
    }
    return Object.freeze({offset, line, column:offset - start + 1});
}

function context(source, offset) {
    if (offset === source.length) return 'at the end of the source';
    if (/[\r\n]/.test(source[offset])) return 'at the end of the line';
    // Bound the displayed text without cutting a supplementary character.
    let end = offset;
    while (end < source.length && source[end] !== '\r' && source[end] !== '\n' && end - offset < 32)
        end += source.codePointAt(end) > 0xffff ? 2 : 1;
    const more = end < source.length && source[end] !== '\r' && source[end] !== '\n';
    return 'near ' + JSON.stringify(source.slice(offset, end) + (more ? '…' : ''));
}

function describe(source, point) {
    if (!point) return 'Invalid or unsupported Give source. The compiler supplied no usable source location.';
    const location = 'line ' + point.line + ', column ' + point.column + ' (UTF-16 offset ' + point.offset + ')';
    if (!source.length) return 'The Give source is empty. Enter a program at ' + location + '.';
    return 'Invalid or unsupported Give on ' + location + ', ' + context(source, point.offset) + '.';
}

export class CompilerRefusal extends Error {
    #source;
    #point;

    constructor(source, offset) {
        const point = locate(source, offset);
        super(describe(source, point));
        this.name = 'CompilerRefusal';
        this.#source = source;
        this.#point = point;
    }

    matches(source) {
        return this.#source === source;
    }

    locationFor(source) {
        return this.matches(source) ? this.#point : null;
    }
}

export function requireSource(source) {
    if (typeof source !== 'string' || /[\uD800-\uDFFF]/u.test(source))
        throw new TypeError('Expected Give source with well-formed Unicode text.');
}

// The packaged worker reconstructs refusals in its own module. The editor
// and backend need not share a constructor. Never parse a point from text.
function diagnosticFor(error, source) {
    if (!(error instanceof Error)) return {message:'Unable to run Give.'};
    if (error.name !== 'CompilerRefusal') return {message:error.message || 'Unable to run Give.'};
    if (typeof error.matches !== 'function' || typeof error.locationFor !== 'function')
        return {message:describe(source, null)};
    if (error.matches(source) !== true) return null;
    const reported = error.locationFor(source);
    const point = locate(source, reported?.offset);
    if (!point || reported.line !== point.line || reported.column !== point.column)
        return {message:describe(source, null)};
    return {point, message:error.message || describe(source, point)};
}

function requireExecutable(execute) {
    if (typeof execute !== 'function') throw new TypeError('Expected an executable Give program.');
}

function checkResult(reply) {
    const {output, diagnostics} = reply ?? {};
    if (typeof output !== 'string' || !Array.isArray(diagnostics) ||
        (diagnostics.length ? output !== '' : !output.trim()) ||
        Array.from(diagnostics).some(text => typeof text !== 'string' || !text.trim()))
        throw new TypeError('Invalid Give execution result.');
    if (diagnostics.length) throw new Error(diagnostics.join('\n'));
}

// A loader can expose just the decoded value and error. When it supplies
// the underlying status too, the two descriptions must agree.
export function validEvaluation(result) {
    if (!result || typeof result !== 'object') return false;
    const {status, value, error} = result;
    if (!Number.isInteger(value) || (value | 0) !== value) return false;
    if ('status' in result && (!Number.isSafeInteger(status) || status < 0 ||
        (status === 0) !== (error === null))) return false;
    return error === null || (value === 0 && typeof error === 'string' && error.trim().length > 0);
}

// compileAndRun returns a point, an argument count or an executed module.
function checkWorkerReply(source, reply) {
    const invalid = () => { throw new TypeError('Invalid worker response.'); };
    if (!reply || typeof reply !== 'object') invalid();
    if ('offset' in reply || 'arity' in reply) {
        if ('bytes' in reply || 'result' in reply || ('offset' in reply && 'arity' in reply)) invalid();
        if ('offset' in reply) throw new CompilerRefusal(source, reply.offset);
        if (!Number.isSafeInteger(reply.arity) || reply.arity < 0) invalid();
        const noun = reply.arity === 1 ? 'input' : 'inputs';
        throw new Error('This program expects ' + reply.arity + ' integer ' + noun + '.');
    }
    if (!(reply.bytes instanceof Uint8Array) || !reply.bytes.length ||
        !validEvaluation(reply.result) || !Object.hasOwn(reply.result, 'status')) invalid();
    if (reply.result.error) throw new Error(reply.result.error);
}

// An intervening edit invalidates even the same text restored by undo.
// Also reject late replies from a worker that finished before cancellation.
export function watchDiagnostics(editor, output) {
    let current, disposed = false;
    function replace(next) {
        const previous = current;
        // Abort listeners run synchronously and can start another edit.
        // Install the replacement first so the newest request always wins.
        current = next;
        output.textContent = '';
        previous?.abort();
    }
    function clear() { replace(undefined); }

    function start(source) {
        if (disposed) throw new Error('The diagnostic view has been disposed.');
        // HTML textareas collapse CRLF and lone CR to LF. Map the
        // original point only after matching the whole displayed text.
        const displayed = source.replace(/\r\n?/g, '\n');
        if (editor.value !== displayed) throw new Error('The editor has changed.');
        const request = new AbortController();
        replace(request);
        const active = () => current === request && editor.value === displayed;
        function report(error) {
            if (!active()) return false;
            const diagnostic = diagnosticFor(error, source);
            if (!diagnostic || !active()) return false;
            current = undefined;
            const {message, point} = diagnostic;
            output.textContent = message;
            if (point) {
                const caret = source.slice(0, point.offset).replace(/\r\n/g, '\n').length;
                editor.setSelectionRange(caret, caret);
            }
            return true;
        }
        return {report, active, signal:request.signal};
    }

    async function submit(source, run, validate) {
        const request = start(source);
        const {report, active, signal} = request;
        if (!active()) return null;
        // A backend can ignore cancellation or never finish. Settle the
        // editor request promptly and still observe any later rejection.
        let cancel;
        const cancelled = new Promise(resolve => { cancel = () => resolve(null); });
        signal.addEventListener('abort', cancel, {once:true});
        try {
            requireSource(source);
            const reply = await Promise.race([cancelled, run(request)]);
            if (!active()) return null;
            validate(reply);
            if (!active()) return null;
            current = undefined;
            return reply;
        } catch (error) {
            report(error);
            return null;
        } finally {
            signal.removeEventListener('abort', cancel);
        }
    }

    editor.addEventListener('input', clear);
    return {
        cancel() { if (current) clear(); },
        begin(source) { return start(source).report; },
        compile(backend, {url, source}) {
            return submit(source, () => backend.compile({url, source}), requireExecutable);
        },
        run(backend, {url, source}, input) {
            return submit(source, async ({active}) => {
                const execute = await backend.compile({url, source});
                // An edit can land between the two asynchronous stages.
                if (!active()) return null;
                requireExecutable(execute);
                return execute(input);
            }, checkResult);
        },
        runWorker(compileAndRun, args = []) {
            const source = editor.value;
            return submit(source, ({signal}) => compileAndRun(source, args, {signal}),
                reply => checkWorkerReply(source, reply));
        },
        dispose() {
            if (disposed) return;
            disposed = true;
            editor.removeEventListener('input', clear);
            clear();
        }
    };
}
