// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {mkdtemp, writeFile} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {test} from 'node:test';
import {fileURLToPath} from 'node:url';
import {readCorpus, replay} from './replay-compiler.mjs';

test('a missing second browser cannot silently reduce coverage', () => {
    const script = fileURLToPath(new URL('./browser-compiler.mjs', import.meta.url));
    for (const extra of [['--also'], ['--also', ' ']]) {
        const run = spawnSync(process.execPath, [script, 'browser', 'package', 'page', ...extra],
            {encoding:'utf8', windowsHide:true});
        assert.ifError(run.error);
        assert.equal(run.status, 1);
        assert.match(run.stderr, /--also/);
        assert.doesNotMatch(run.stderr, /ENOENT/);
    }
});

const sources = [
    {source:'int main(int n){return n;}', file:'one.wasm', offset:-1},
    {source:'', file:null, offset:0},
];
const calls = [0, 1, 2, 3].map(status => ({
    File:'one.wasm', Arguments:[status], Status:status, Expected:status ? 0 : 42
}));

const contract = {...calls[3], Arguments:[4], Status:4};
const invalidValue = {...calls[3], Arguments:[5], Status:5};

test('refuse incomplete or inconsistent reference cases before replay', async () => {
    const directory = await mkdtemp(join(tmpdir(), 'Give corpus '));
    const read = () => readCorpus(directory);
    const write = (name, rows) => writeFile(join(directory, name), JSON.stringify(rows));
    await write('cases.json', calls);
    await write('sources.json', []);
    await assert.rejects(read, /source and execution cases/);
    await write('sources.json', [{...sources[0], file:'../other.wasm'}, sources[1]]);
    await assert.rejects(read, /other\.wasm/);
    await write('sources.json', [...sources, sources[0]]);
    await assert.rejects(read, /Duplicate output/);
    await write('sources.json', [...sources, {...sources[0], file:'One.wasm'}]);
    await assert.rejects(read, /Duplicate output One\.wasm/);
    await write('sources.json', [sources[0], {...sources[1], offset:1}]);
    await assert.rejects(read, /Invalid refusal offset/);
    await write('sources.json', sources);
    await assert.rejects(read, {code:'ENOENT'});
    await writeFile(join(directory, 'one.wasm'), Uint8Array.of(42));
    assert.equal((await read()).images['one.wasm'], 'Kg==');
    await write('cases.json', [...calls, contract]);
    assert.deepEqual((await read()).calls.at(-1), contract);
    await write('cases.json', [...calls, contract, invalidValue]);
    assert.deepEqual((await read()).calls.at(-1), invalidValue);
    await write('cases.json', [...calls, {...contract, Status:6}]);
    await assert.rejects(read, /Invalid reference result/);
    await write('cases.json', [...calls, {...contract, Expected:42}]);
    await assert.rejects(read, /Invalid reference result/);
    await write('cases.json', [...calls.slice(0, -1), contract]);
    await assert.rejects(read, /all three checked faults/);
    await write('cases.json', calls.slice(0, -1));
    await assert.rejects(read, /all three checked faults/);
    await write('cases.json', [...calls, {...calls[0], File:'other.wasm'}]);
    await assert.rejects(read, /Unknown program/);
    await write('cases.json', [...calls, {...calls[1], Expected:1}]);
    await assert.rejects(read, /Invalid reference result/);
    await write('cases.json', [...calls, {...calls[0], Arguments:[2147483648]}]);
    await assert.rejects(read, /Invalid arguments/);
});

test('replay checks the emitted bytes, refusals, checked results and trapping entry separately', async () => {
    const cases = {sources, calls, images:{'one.wasm':'Kg=='}};
    const compile = source => source ? {bytes:Uint8Array.of(42), offset:-1} : {bytes:new Uint8Array(), offset:0};
    const evaluate = status => ({status, value:status ? 0 : 42, error:[null, 'Overflow', 'DivisionByZero', 'Bounds', 'Contract', 'InvalidValue'][status]});
    const main = status => {
        if (status) throw new WebAssembly.RuntimeError('trap');
        return 42;
    };
    const load = bytes => {
        assert.deepEqual(bytes, Uint8Array.of(42));
        return {evaluate, main};
    };
    await replay(compile, load, cases);
    const edits = [];
    const runEdit = async (source, args) => {
        edits.push([source, args]);
        return source ? {bytes:Uint8Array.of(42), result:evaluate(...args)} : {offset:0};
    };
    await replay(compile, load, cases, runEdit);
    const requests = rows => [...rows.map(row => [sources[0].source, row.Arguments]), ['', []]];
    assert.deepEqual(edits, requests(calls));
    edits.length = 0;
    // A failed requirement and a divide by zero can come from the same
    // program. Exercise both, even when the last call repeats a status.
    const required = {...cases, calls:[...calls, contract, invalidValue, calls[2]]};
    await replay(compile, load, required, runEdit);
    assert.deepEqual(edits, requests([...calls, contract, invalidValue]));
    await assert.rejects(replay(compile, load, required, (source, args) =>
        args[0] === 4 ? {bytes:Uint8Array.of(42), result:{status:4, value:0, error:'Bounds'}} : runEdit(source, args)),
        /Wrong checked result for worker/);
    await assert.rejects(replay(compile, load, cases, () => ({bytes:Uint8Array.of(43)})), /Wrong worker bytes/);
    await assert.rejects(replay(compile, load, cases, () => ({bytes:Uint8Array.of(42), result:evaluate(0)})),
        /Wrong checked result for worker/);
    await assert.rejects(replay(compile, load, cases, (source, args) => source ? runEdit(source, args) : {offset:1}),
        /Wrong worker refusal/);
    await assert.rejects(replay(compile, load, {...cases, images:{'one.wasm':'Kw=='}}), /Wrong program bytes/);
    await assert.rejects(replay(() => compile('valid'), load, cases), /expected offset/);
    await assert.rejects(replay(compile, () => ({evaluate:() => evaluate(0), main}), cases), /Wrong checked result/);
    await assert.rejects(replay(compile, () => ({evaluate, main:() => 0}), cases), /Wrong main result/);
    await assert.rejects(replay(compile, () => ({evaluate, main:() => 42}), cases), /Expected a trap/);
    await assert.rejects(replay(compile, () => ({evaluate, main:() => { throw new TypeError(); }}), cases), TypeError);
});
