// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Shared by the browser probe and the refusal tests. No host or compiler imports.
export const identity = 'int main(int n) { return n; }\n';
export const edited = 'int main(int n) { return n * 3 + 7; }\n';
export const invalid = 'int main(int n) { return missing; }\n';

function requireValue(valid, message) {
    if (!valid) throw new Error(message);
}

function compile(backend, program) {
    const pending = backend.compile(program);
    requireValue(typeof pending?.then === 'function', 'Expected compile to return a promise.');
    return pending;
}

function executable(value) {
    requireValue(typeof value === 'function', 'Expected an executable.');
    return value;
}

function result(value) {
    requireValue(typeof value?.output === 'string' && Array.isArray(value.diagnostics) &&
        Array.from(value.diagnostics).every(d => typeof d === 'string' && d.trim()),
        'Expected a text result and diagnostics.');
    return value;
}

async function answer(execute, input, expected) {
    const {output, diagnostics} = result(await execute(input));
    requireValue(!diagnostics.length && output === expected,
        'For ' + input + ' expected ' + expected + ', received ' + JSON.stringify({output, diagnostics}));
}

async function refusal(pending, input) {
    // A rejected operation reaches the engine's error handler. A resolved
    // failure must supply its own diagnostic and no apparent success value.
    function diagnostic(error) {
        requireValue(error instanceof Error && error.message.trim(), 'Expected an error with a message.');
    }
    let execute, value;
    try {
        execute = await pending;
    } catch (error) {
        return diagnostic(error);
    }
    executable(execute);
    try {
        value = await execute(input);
    } catch (error) {
        return diagnostic(error);
    }
    const {output, diagnostics} = result(value);
    requireValue(output === '' && diagnostics.length > 0, 'Expected a diagnostic and no output.');
}

export async function checkCompiler(backend, url) {
    requireValue(backend?.mode === 'self-hosted-compiler-wasm', 'Expected a source compiler.');
    // A URL-only cache would return the first program for every request.
    await checkPrograms(backend, url, url);
}

export async function checkPrebuilt(backend, url, editedUrl) {
    requireValue(backend?.mode === 'prebuilt-wasm', 'Expected a prebuilt backend.');
    await checkPrograms(backend, url, editedUrl);
}

async function checkPrograms(backend, url, editedUrl) {
    const mode = backend.mode;
    const original = executable(await compile(backend, {url, source:identity}));
    await answer(original, -2147483648n, '-2147483648');
    await answer(original, 2147483647n, '2147483647');

    const changed = executable(await compile(backend, {url:editedUrl, source:edited}));
    await answer(changed, 14n, '49');
    await answer(changed, -5n, '-8');
    await refusal(Promise.resolve(changed), 2147483647n);
    await answer(changed, 0n, '7');
    if (mode === 'self-hosted-compiler-wasm')
        await refusal(compile(backend, {url, source:invalid}), 14n);
    await answer(original, 14n, '14');
    const repaired = executable(await compile(backend, {url, source:identity}));
    await answer(repaired, 14n, '14');
    await answer(changed, 14n, '49');
    requireValue(backend.mode === mode, 'The backend changed mode.');
}
