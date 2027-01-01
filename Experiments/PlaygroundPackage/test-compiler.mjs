// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {createHash} from 'node:crypto';
import {cpSync, existsSync, mkdtempSync, readFileSync, readdirSync, unlinkSync, writeFileSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {basename, dirname, join, resolve} from 'node:path';
import {test} from 'node:test';
import {fileURLToPath} from 'node:url';
import {checkCompiler} from './check-compiler.mjs';
import {compileAndRun} from './compiler.mjs';

const here = dirname(fileURLToPath(import.meta.url));
const page = process.env.GIVE_COMPILER_PAGE;
const scratch = process.env.GIVE_COMPILER_TEST_ROOT || tmpdir();
const shell = process.env.GIVE_COMPILER_TEST_SHELL || (process.platform === 'win32' ? 'powershell.exe' : 'pwsh');
const artifacts = process.env.GIVE_BROWSER_ARTIFACTS;
if (!page) throw new Error('Set GIVE_COMPILER_PAGE to the trusted offline page from check.ps1 -Page.');
const read = path => readFileSync(path, 'utf8');
const hash = bytes => createHash('sha256').update(bytes).digest('hex');

function checkNotices(folder) {
    for (const source of ['../../LICENSE', '../../NOTICE', '../ConsolePortable/Unicode-LICENSE.txt'])
        assert.deepEqual(readFileSync(join(folder, basename(source))), readFileSync(join(here, source)));
}

const standalone = read(page).includes('return createStandaloneCompiler(');
const runtime = standalone ? 'standaloneWasm' : 'browserWasm';
const names = standalone ? ['BrowserWasm.Standalone.mjs', 'give-compiler.wasm', 'playground.mjs'] :
    ['BrowserWasm.mjs', 'compiler.mjs', 'compiler.wasm', 'offset.wasm', 'playground.mjs'];

function pack(input, out, refusal, option = '-Destination', source) {
    const result = spawnSync(shell, ['-NoProfile', '-NonInteractive', '-File', join(here, 'PackCompiler.ps1'),
        '-Page', resolve(input), option, out, ...(source ? ['-BrowserArtifacts', resolve(source)] : [])], {cwd:dirname(out), encoding:'utf8', windowsHide:true});
    assert.ifError(result.error);
    const log = result.stdout + result.stderr;
    assert.equal(result.status, refusal ? 1 : 0, log);
    if (refusal) assert.match(log, refusal);
    else assert.equal(result.stderr, '', log);
}

test('the delivered worker matches the script embedded in the offline page', async t => {
    const root = mkdtempSync(join(scratch, 'Give compiler '));
    const out = join(root, 'compiler files');
    pack(page, out);
    checkNotices(out);
    const manifest = JSON.parse(read(join(out, 'compiler.json')));
    const worker = read(join(out, manifest.worker));
    assert.equal(manifest.schema, 'give.playground.compiler.v1');
    assert.equal(manifest.standaloneWasm, undefined);
    assert.equal(manifest.browserWasm, undefined);
    assert.equal(manifest.pageSha256, hash(readFileSync(page)));
    assert.equal(manifest.workerSha256, hash(worker));
    assert.equal(worker, read(page).split('<script id="worker" type="text/plain">')[1].split('</script>')[0]);
    const entry = new URL(manifest.module, 'https://example.invalid/demo/v1/inputs/compiler.json');
    assert.equal(new URL('./compiler.worker.js', entry).href,
        new URL(manifest.worker, 'https://example.invalid/demo/v1/inputs/compiler.json').href);
    await checkCompiler(out, page);

    await t.test('refuse a stale page, damaged contents, extra files and URLs outside the package', async () => {
        const copy = join(root, 'damaged');
        cpSync(out, copy, {recursive:true});
        const descriptor = join(copy, 'compiler.json');
        const file = join(copy, manifest.worker);
        const verify = () => checkCompiler(copy, page);
        const change = fields => writeFileSync(descriptor, JSON.stringify({...manifest, ...fields}));
        change({extra:'unexpected'});
        await assert.rejects(verify, /extra/);
        change({worker:'../compiler.worker.js'});
        await assert.rejects(verify, /worker URL/);
        change({module:'https://example.invalid/compiler.mjs'});
        await assert.rejects(verify, /module URL/);
        change({pageSha256:'0'.repeat(64)});
        await assert.rejects(verify, /page digest/);
        change({});
        writeFileSync(file, worker.slice(0, -1));
        await assert.rejects(verify, /worker digest/);
        writeFileSync(file, worker);
        const client = join(copy, manifest.module);
        const original = read(client);
        writeFileSync(client, original + ' ');
        await assert.rejects(verify, /module digest/);
        writeFileSync(client, original);
        const notice = join(copy, 'NOTICE');
        unlinkSync(notice);
        await assert.rejects(verify, /missing or changed compiler notice: NOTICE/i);
        cpSync(join(out, 'NOTICE'), notice);
        const unicode = join(copy, 'Unicode-LICENSE.txt');
        writeFileSync(unicode, 'truncated');
        await assert.rejects(verify, /changed compiler notice: Unicode-LICENSE/i);
        cpSync(join(out, 'Unicode-LICENSE.txt'), unicode);
        writeFileSync(join(dirname(file), 'debug.txt'), '');
        await assert.rejects(verify, /debug\.txt/);
    });

    pack(page, out, /already exists/i);
    assert.equal(read(join(out, manifest.worker)), worker);
    assert.deepEqual(readdirSync(root).sort(), ['compiler files', 'damaged']);
});

test('a missing page, an unbuilt template and a broken compiler never publish', () => {
    const root = mkdtempSync(join(scratch, 'Give refusals '));
    const file = join(root, 'offline page.html'), out = join(root, 'result');
    function refuse(html, reason) {
        if (html !== undefined) writeFileSync(file, html);
        pack(file, out, reason);
        assert(!existsSync(out));
    }
    refuse(undefined, /missing.*page/i);
    refuse('<h1>Give</h1>', /worker script/i);
    const html = read(page);
    const open = '<script id="worker" type="text/plain">';
    refuse(html + open, /worker script/i);
    refuse(open + 'function unfinished() {', /incomplete/i);
    refuse(html.replace(open, open + '/* GIVE_RUNTIME */'), /unbuilt/i);
    refuse(html.replace('const ready = start();', 'const ready = Promise.resolve(() => ({bytes:new Uint8Array(),offset:0}));'),
        /compiler check failed/i);
    assert.deepEqual(readdirSync(root), [basename(file)]);
});

test('the ZIP reopens as the same static package and rejects replacement', async () => {
    const root = mkdtempSync(join(scratch, 'Give archive '));
    const file = join(root, 'compiler kit.zip');
    const archive = (name, refusal) => pack(page, name, refusal, '-Archive', artifacts);
    archive(join(root, 'wrong.txt'), /zip archive name/i);
    archive(file);
    const first = hash(readFileSync(file));
    const repeat = join(root, 'repeat.zip');
    archive(repeat);
    assert.equal(hash(readFileSync(repeat)), first, 'ZIP changed with its filename');
    archive(file, /already exists/i);
    assert.equal(hash(readFileSync(file)), first);
    const extract = spawnSync(shell, ['-NoProfile', '-NonInteractive', '-Command',
        "$ErrorActionPreference = 'Stop'; Add-Type -AssemblyName System.IO.Compression.FileSystem; " +
        "[IO.Compression.ZipFile]::ExtractToDirectory($env:GIVE_TEST_ZIP, $env:GIVE_TEST_EXTRACT)"],
        {cwd:root, encoding:'utf8', windowsHide:true,
         env:{...process.env, GIVE_TEST_ZIP:file, GIVE_TEST_EXTRACT:join(root, 'unpacked')}});
    assert.ifError(extract.error);
    assert.equal(extract.status, 0, extract.stdout + extract.stderr);
    assert.deepEqual(readdirSync(root).sort(), ['compiler kit.zip', 'repeat.zip', 'unpacked']);
    await checkCompiler(join(root, 'unpacked'), page);
    checkNotices(join(root, 'unpacked'));
    const info = JSON.parse(read(join(root, 'unpacked', 'compiler.json')));
    assert.equal(Boolean(info.browserWasm), Boolean(artifacts && !standalone));
    assert.equal(Boolean(info.standaloneWasm), Boolean(artifacts && standalone));
    if (artifacts) {
        const directory = join(root, 'unpacked', info[runtime].url);
        assert.deepEqual(readdirSync(directory).sort(), names);
        for (const name of names)
            assert.equal(hash(readFileSync(join(directory, name))), hash(readFileSync(join(artifacts, name))));

        // Reproduce the ZIP using only the delivered runtime and trusted
        // page, without the producer's drivers, source cases or other target.
        const rebuilt = join(root, 'rebuilt.zip');
        pack(page, rebuilt, undefined, '-Archive', directory);
        assert.equal(hash(readFileSync(rebuilt)), first, 'Repacked runtime changed the archive');

        const verify = () => checkCompiler(join(root, 'unpacked'), page);
        const change = fields => writeFileSync(join(root, 'unpacked', 'compiler.json'), JSON.stringify({...info, ...fields}));
        change({browserWasm:info[runtime], standaloneWasm:info[runtime]});
        await assert.rejects(verify, /multiple compiler runtimes/i);
        change({[runtime]:{...info[runtime], url:'../wasm/'}});
        await assert.rejects(verify, /unexpected Wasm URL/i);
        change({});
        writeFileSync(join(directory, 'playground.mjs'), 'export const loadProgram = null;');
        await assert.rejects(verify, /wrong digest for playground.mjs/i);
    }
});

test('the client refuses invalid values and cancelled edits before starting a worker', async () => {
    await assert.rejects(compileAndRun(null), TypeError);
    await assert.rejects(compileAndRun('source', '1'), TypeError);
    for (const n of [NaN, Infinity, -2147483649, 2147483648, 1.5, '3', 3n, null])
        await assert.rejects(compileAndRun('source', [n]), /signed 32-bit/);
    for (const timeoutMs of [0, -1, 1.5, 2147483648])
        await assert.rejects(compileAndRun('source', [], {timeoutMs}), /timeout/);
    const controller = new AbortController();
    controller.abort();
    await assert.rejects(compileAndRun('source', [], {signal:controller.signal}), {name:'AbortError'});
});

if (artifacts && !standalone) test('a missing or mixed browser build cannot be packaged', () => {
    const root = mkdtempSync(join(scratch, 'Give mixed '));
    const out = join(root, 'result');
    const refuse = pattern => {
        pack(page, out, pattern, '-Destination', root);
        assert(!existsSync(out));
    };
    for (const name of ['BrowserWasm.mjs', 'compiler.mjs', 'compiler.wasm', 'playground.mjs'])
        cpSync(join(artifacts, name), join(root, name));
    refuse(/missing browser artifact.*offset\.wasm/i);
    const image = readFileSync(join(artifacts, 'offset.wasm'));
    image[image.length - 1] ^= 1;
    writeFileSync(join(root, 'offset.wasm'), image);
    refuse(/offset\.wasm differs from the worker/);
    cpSync(join(artifacts, 'offset.wasm'), join(root, 'offset.wasm'));
    writeFileSync(join(root, 'BrowserWasm.mjs'), '// wrong host');
    refuse(/host or loader differs from the worker/i);
});

if (artifacts && standalone) test('a standalone page requires the exact compiler and transfer adapter', () => {
    const root = mkdtempSync(join(scratch, 'Give standalone '));
    const out = join(root, 'result.zip');
    const refuse = pattern => {
        pack(page, out, pattern, '-Archive', root);
        assert(!existsSync(out));
    };
    // Full builds also contain a pair. When testing an extracted runtime,
    // provide stale files with the same names to exercise the same refusal.
    for (const name of ['BrowserWasm.mjs', 'compiler.mjs', 'compiler.wasm', 'offset.wasm']) {
        const file = join(artifacts, name);
        if (existsSync(file)) cpSync(file, join(root, name));
        else writeFileSync(join(root, name), 'unrelated runtime');
    }
    cpSync(join(artifacts, 'playground.mjs'), join(root, 'playground.mjs'));
    refuse(/missing browser artifact.*BrowserWasm\.Standalone\.mjs/i);
    const adapter = 'BrowserWasm.Standalone.mjs';
    cpSync(join(artifacts, adapter), join(root, adapter));
    refuse(/missing browser artifact.*give-compiler\.wasm/i);
    const module = 'give-compiler.wasm';
    const image = readFileSync(join(artifacts, module));
    image[image.length - 1] ^= 1;
    writeFileSync(join(root, module), image);
    refuse(/give-compiler\.wasm differs from the worker/);
    cpSync(join(artifacts, module), join(root, module));
    writeFileSync(join(root, adapter), '// other build');
    refuse(/host or loader differs from the worker/i);
    cpSync(join(artifacts, adapter), join(root, adapter));
    writeFileSync(join(root, 'playground.mjs'), '// wrong loader');
    refuse(/host or loader differs from the worker/i);
    assert.deepEqual(readdirSync(root).filter(name => name.startsWith('.give-')), []);
});
