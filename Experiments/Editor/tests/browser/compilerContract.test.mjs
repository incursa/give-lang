// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import assert from 'node:assert/strict';
import {test} from 'node:test';
import {checkCompiler, edited, identity, invalid} from './compilerContract.mjs';

const url = './same.wasm';
const backend = compile => ({mode:'self-hosted-compiler-wasm', compile});
const ok = value => ({output:String(value), diagnostics:[]});
const error = message => ({output:'', diagnostics:[message]});

// Scripted calls test the probe itself. No source parser or Wasm host is used.
function fixture(onInvalid = () => { throw new Error('Unknown variable'); }) {
    return backend(async program => {
        assert.equal(program.url, url);
        if (program.source === identity) return input => {
            assert.equal(typeof input, 'bigint');
            return ok(input);
        };
        if (program.source === edited) return async input => {
            if (input === 2147483647n) return error('Overflow');
            return ok(input * 3n + 7n);
        };
        assert.equal(program.source, invalid);
        return onInvalid();
    });
}

test('accepts immediate and deferred results and both diagnostic paths', async () => {
    await checkCompiler(fixture(), url);
    await checkCompiler(fixture(() => () => error('Unknown variable')), url);
    await checkCompiler(fixture(() => async () => { throw new Error('Unknown variable'); }), url);
});

test('refuses the wrong mode, synchronous compilation and non-callable results', async () => {
    await assert.rejects(checkCompiler({mode:'prebuilt-wasm'}, url), /source compiler/);
    await assert.rejects(checkCompiler(backend(() => ok), url), /promise/);
    await assert.rejects(checkCompiler(backend(async () => ({})), url), /executable/);
    await assert.rejects(checkCompiler(fixture(() => null), url), /executable/);
});

test('detects reuse by URL and changes to previously returned executables', async () => {
    await assert.rejects(checkCompiler(backend(async () => ok), url), /expected 49/);
    const good = fixture();
    let last;
    const unstable = backend(async program => {
        last = await good.compile(program);
        return input => last(input);
    });
    await assert.rejects(checkCompiler(unstable, url), /expected 14/);
});

test('refuses a value on failure, an empty diagnostic and malformed results', async () => {
    for (const bad of [ok(0), {...error('Fault'), output:'0'}, ok(''), error(' '), error(3),
        {output:0n, diagnostics:[]}, {output:'', diagnostics:'fault'}, {output:'', diagnostics:Array(1)}, null]) {
        await assert.rejects(checkCompiler(fixture(() => () => bad), url), /diagnostic/);
    }
    await assert.rejects(checkCompiler(fixture(() => { throw new Error(''); }), url), /message/);
});

test('refuses wrapping arithmetic reported as success', async () => {
    const good = fixture();
    const wrapping = backend(async program => program.source === edited ?
        input => ok(BigInt.asIntN(32, input * 3n + 7n)) : good.compile(program));
    await assert.rejects(checkCompiler(wrapping, url), /diagnostic and no output/);
});

test('a compiler cannot switch to a prebuilt answer during an edit', async () => {
    const good = fixture();
    const switching = backend(async program => {
        if (program.source === edited) switching.mode = 'prebuilt-wasm';
        return good.compile(program);
    });
    await assert.rejects(checkCompiler(switching, url), /changed mode/);
});
