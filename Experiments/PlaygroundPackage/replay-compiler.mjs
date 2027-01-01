// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import assert from 'node:assert/strict';
import {lstat, readFile} from 'node:fs/promises';
import {join} from 'node:path';

// Read only the reference compiler's cases. None of these files ship.
export async function readCorpus(directory) {
    async function read(name) {
        const path = join(directory, name);
        assert((await lstat(path)).isFile(), 'Expected a regular reference file ' + name);
        return readFile(path);
    }
    const sources = JSON.parse(await read('sources.json'));
    const calls = JSON.parse(await read('cases.json'));
    assert(Array.isArray(sources) && sources.length && Array.isArray(calls) && calls.length,
        'Expected source and execution cases.');
    const files = new Set();
    const names = new Set();
    for (const {source, file, offset} of sources) {
        assert.equal(typeof source, 'string');
        if (file === null) {
            assert(Number.isInteger(offset) && offset >= 0 && offset <= source.length, 'Invalid refusal offset.');
        } else {
            assert.match(file, /^[a-zA-Z0-9_-][a-zA-Z0-9._-]*\.wasm$/);
            assert.equal(offset, -1, 'Unexpected offset for ' + file);
            // Preserve exact references but reject images that would share
            // one filename when copied onto a case-insensitive drive.
            const key = file.toLowerCase();
            assert(!names.has(key), 'Duplicate output ' + file);
            names.add(key);
            files.add(file);
        }
    }
    assert(files.size && files.size < sources.length, 'Expected programs and refusals.');
    const covered = new Set();
    const statuses = new Set();
    const int = n => Number.isInteger(n) && n === (n | 0);
    for (const {File, Arguments, Status, Expected} of calls) {
        assert(files.has(File), 'Unknown program ' + File);
        assert(Array.isArray(Arguments) && Arguments.every(int), 'Invalid arguments for ' + File);
        assert(int(Status) && Status >= 0 && Status <= 5 && int(Expected) && (!Status || Expected === 0),
            'Invalid reference result for ' + File);
        statuses.add(Status);
        covered.add(File);
    }
    assert.deepEqual(covered, files, 'Missing calls for a reference program.');
    // Older compilers predate Require. A contract failure (4) never
    // substitutes for any of the faults shared by all reference sets.
    assert([0, 1, 2, 3].every(status => statuses.has(status)),
        'Expected successes and all three checked faults.');
    const images = await Promise.all([...files].map(async name => {
        const data = await read(name);
        assert(data.length, 'Missing reference bytes for ' + name);
        return [name, data.toString('base64')];
    }));
    return {sources, calls, images:Object.fromEntries(images)};
}

// Also runs inside the browser. Read the program bytes from the delivered
// compiler, never from the file used as the comparison.
export async function replay(compile, loadProgram, {sources, calls, images}, compileAndRun) {
    function check(result, {Status, Expected}, label) {
        const error = [null, 'Overflow', 'DivisionByZero', 'Bounds', 'Contract', 'InvalidValue'][Status];
        if (result?.status !== Status || result.value !== Expected || result.error !== error)
            throw new Error('Wrong checked result for ' + label);
    }

    // A live instance can reserve an entire Wasm address space even when
    // the program only needs one page. Keep the emitted bytes across edits
    // and instantiate one program at a time for its complete call sequence.
    const programs = new Map();
    const byFile = new Map();
    for (const row of calls) {
        if (!byFile.has(row.File)) byFile.set(row.File, []);
        byFile.get(row.File).push(row);
    }
    // The same program can succeed, fail a requirement or fault in its
    // payload. Send each distinct outcome through the public edit path.
    const samples = new Map();
    if (compileAndRun) {
        for (const row of calls) {
            if (!samples.has(row.File)) samples.set(row.File, new Map());
            samples.get(row.File).set(row.Status, row);
        }
    }
    for (const [index, {source, file, offset}] of sources.entries()) {
        const {bytes, offset:actual} = compile(source);
        const label = file ?? 'source ' + (index + 1);
        if (actual !== offset) throw new Error(label + ' expected offset ' + offset + ', got ' + actual);
        if (!file) {
            if (bytes.length) throw new Error(label + ' returned bytes for a refusal');
            if (compileAndRun) {
                const reply = await compileAndRun(source, []);
                if (reply?.offset !== offset || reply.bytes) throw new Error('Wrong worker refusal for ' + label);
            }
            continue;
        }
        const expected = atob(images[file]);
        const matches = data => data?.length === expected.length && data.every((n, i) => n === expected.charCodeAt(i));
        if (!matches(bytes)) throw new Error('Wrong program bytes for ' + file);
        if (compileAndRun) {
            for (const sample of samples.get(file).values()) {
                const reply = await compileAndRun(source, sample.Arguments);
                const call = file + '(' + sample.Arguments.join(', ') + ')';
                if (!matches(reply?.bytes)) throw new Error('Wrong worker bytes for ' + call);
                check(reply.result, sample, 'worker ' + call);
            }
        }
        programs.set(file, bytes);
    }
    for (const [file, rows] of byFile) {
        const program = await loadProgram(programs.get(file));
        for (const {File, Arguments, Status, Expected} of rows) {
            const label = File + '(' + Arguments.join(', ') + ')';
            check(program.evaluate(...Arguments), {Status, Expected}, label);
            if (!Status) {
                if (program.main(...Arguments) !== Expected) throw new Error('Wrong main result for ' + label);
            } else {
                try {
                    program.main(...Arguments);
                } catch (failure) {
                    if (failure instanceof WebAssembly.RuntimeError) continue;
                    throw failure;
                }
                throw new Error('Expected a trap for ' + label);
            }
        }
    }
}

export function summary({sources, calls, images}) {
    const programs = Object.keys(images).length;
    const faults = calls.filter(row => row.Status !== 0).length;
    return programs + ' exact programs, ' + (sources.length - programs) + ' refusal offsets, ' +
        calls.length + ' calls including ' + faults + ' checked faults and traps';
}
