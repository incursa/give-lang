// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import assert from 'node:assert/strict';
import {execFile} from 'node:child_process';
import {mkdtempSync, rmSync} from 'node:fs';
import {createServer} from 'node:http';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {parseArgs, promisify} from 'node:util';
import {readVerifiedPackage} from './check-compiler.mjs';
import {replay, summary} from './replay-compiler.mjs';

// This function runs inside a real browser. Only static files cross the
// HTTP boundary. The worker receives the edits and returns the binary.
async function exercise(replay) {
    function expect(value, label) {
        if (!value) throw new Error(label);
    }
    const response = await fetch('./compiler.json');
    expect(response.ok, 'missing package');
    const info = await response.json();
    const {compileAndRun} = await import(new URL(info.module, response.url));
    const runtime = info.standaloneWasm ?? info.browserWasm;
    if (runtime) {
        const base = new URL(runtime.url, response.url);
        const load = name => import(new URL(name, base));
        const {loadProgram} = await load('playground.mjs');
        let compile;
        if (info.standaloneWasm) {
            const {createStandaloneCompiler} = await load('BrowserWasm.Standalone.mjs');
            const module = await WebAssembly.compileStreaming(fetch(new URL('give-compiler.wasm', base)));
            expect(!WebAssembly.Module.imports(module).length, 'compiler imports');
            compile = createStandaloneCompiler(module);
        } else {
            const image = async name => {
                const reply = await fetch(new URL(name, base));
                expect(reply.ok && reply.headers.get('Content-Type') === 'application/wasm', name);
                return new Uint8Array(await reply.arrayBuffer());
            };
            const {instantiateBrowserWasm} = await load('BrowserWasm.mjs');
            const {createWasmCompiler} = await load('compiler.mjs');
            compile = createWasmCompiler(instantiateBrowserWasm, await image('compiler.wasm'), await image('offset.wasm'));
        }
        const bad = '/* 📐 */ int main(){return 1 + ;}';
        const rejected = compile(bad);
        expect(rejected.offset === bad.indexOf(';') && !rejected.bytes.length, 'direct compiler offset');
        const saved = compile('int main(int x){return x + 2;}');
        const edit = compile('int main(int x){return x - 2;}');
        expect(saved.offset === -1 && (await loadProgram(saved.bytes)).evaluate(40).value === 42, 'saved program');
        expect(edit.offset === -1 && (await loadProgram(edit.bytes)).evaluate(40).value === 38, 'edit before arguments');
        if (replay) {
            const reference = await fetch('./corpus.json');
            expect(reference.ok, 'missing reference cases');
            await replay(compile, loadProgram, await reference.json(), compileAndRun);
        }
    }
    const source = 'record Point { int x; int y; } int Squared(Point p){return p.x*p.x+p.y*p.y;}' +
        ' int main(int x, int y){return Squared(Point(x,y));}';
    const first = await compileAndRun(source, [3, 4]);
    expect(first.result.value === 25 && first.result.status === 0, 'record');
    const {module, instance} = await WebAssembly.instantiate(first.bytes);
    expect(WebAssembly.Module.imports(module).length === 0 && instance.exports.main(5, 12) === 169, 'download');
    const edited = await compileAndRun(source.replace('+p.y', '-p.y'), [3, 4]);
    expect(edited.result.value === -7 && instance.exports.main(3, 4) === 25, 'edit');
    const array = await compileAndRun('int main(int x){return Append(int[](),x)[0];}', [42]);
    expect(array.result.value === 42 && array.result.status === 0, 'integer array');
    const length = await compileAndRun('int main(int x){return Length(FormatInt(x));}', [-123]);
    expect(length.result.value === 4 && length.result.status === 0, 'signed decimal length');
    const invalid = '/* 📐 */ int main(){return 1 + ;}';
    const refusal = await compileAndRun(invalid);
    expect(refusal.offset === invalid.indexOf(';') && !refusal.bytes, 'offset');
    for (const text of ['', '/* 🎸 */\r\n']) {
        const point = await compileAndRun(text);
        expect(point.offset === text.length && !point.bytes, 'empty edit or end of file');
    }
    if (info.standaloneWasm) {
        await compileAndRun('\ud800').then(() => { throw new Error('invalid Unicode accepted'); },
            error => expect(error.message.includes('Unicode'), 'transfer error'));
    }
    const wrong = await compileAndRun('int main(int n){return n;}');
    expect(wrong.arity === 1 && !wrong.bytes, 'arity');
    for (const [expression, n, error] of [
        ['n + 1', 2147483647, 'Overflow'], ['12 / n', 0, 'DivisionByZero'], ['1 << n', 32, 'Bounds']
    ]) {
        const fault = await compileAndRun('int main(int n){return ' + expression + ';}', [n]);
        expect(fault.result.error === error && fault.result.value === 0, error);
    }
    const cancel = new AbortController();
    const pending = compileAndRun(source, [3, 4], {signal:cancel.signal});
    cancel.abort();
    await pending.then(() => { throw new Error('cancellation'); },
        error => expect(error.name === 'AbortError', 'abort reason'));
    for (const failure of ['missing', 'mime', 'malformed', 'silent']) {
        const client = await import('./test/' + failure + '/compiler.mjs');
        const options = failure === 'silent' ? {timeoutMs:1000} : {};
        await client.compileAndRun(source, [3, 4], options).then(() => {
            throw new Error('Accepted ' + failure + ' worker');
        }, error => {
            expect(error.name === (failure === 'silent' ? 'TimeoutError' : 'Error'), failure + ' error kind');
            expect(error.message, failure + ' error detail');
            if (failure === 'malformed')
                expect(error.message === 'Invalid Give compiler response.', 'malformed worker reply');
        });
    }
    // Wait for a test worker to receive the edit before cancelling it.
    // This is separate from aborting immediately after worker creation.
    const active = await import('./test/active/compiler.mjs');
    const started = new BroadcastChannel('give-running');
    const stop = new AbortController();
    const reason = new Error('Superseded edit');
    started.onmessage = () => stop.abort(reason);
    try {
        await active.compileAndRun(source, [3, 4], {signal:stop.signal}).then(
            () => { throw new Error('active cancellation'); },
            error => expect(error === reason, 'active cancellation reason'));
    } finally {
        started.close();
    }
    const retry = await compileAndRun('int main(){return 42;}');
    expect(retry.result.value === 42, 'recovery');
}

const folder = '/lessons/give/compiler/';

function routes({info, files:contents, corpus}) {
    const files = new Map();
    for (const [name, data] of contents) {
        const url = new URL(name, 'http://localhost' + folder);
        files.set(url.pathname, data);
    }
    // The harness runs as a separate script so the document needs no
    // permission for inline JavaScript. Only test URLs use substitute workers.
    files.set(folder + 'exercise.js', '(' + exercise.toString() + ')(' + (corpus ? replay.toString() : '') +
        ').then(()=>document.title="Compiler passed",error=>document.title=String(error))' +
        '.finally(()=>fetch("./complete"));');
    const client = contents.get(info.module);
    for (const [name, body] of Object.entries({
        missing:null,
        mime:'self.onmessage = () => self.postMessage({offset:0});',
        malformed:'self.onmessage = () => self.postMessage({});',
        silent:'self.onmessage = () => {};',
        active:'self.onmessage = () => { const port = new BroadcastChannel("give-running");' +
            ' port.postMessage(true); port.close(); };',
    })) {
        const base = folder + 'test/' + name + '/';
        files.set(base + 'compiler.mjs', client);
        files.set(base + 'compiler.worker.js', body);
    }
    if (corpus) files.set(folder + 'corpus.json', JSON.stringify(corpus));
    return files;
}

async function testBrowser(browser, files, {info, corpus}) {
    console.log('Testing browser', browser);
    const visited = new Set();
    const unexpected = [];
    let documentResponse;
    // Keep the document loading until the real worker completes. Advancing
    // virtual time would trigger the client's deadline while the worker runs.
    const server = createServer((request, response) => {
        const url = request.url;
        if (request.method !== 'GET') {
            unexpected.push(request.method + ' ' + url);
            return response.writeHead(405).end();
        }
        if (url === folder && !documentResponse) {
            documentResponse = response;
            response.writeHead(200, {
                'Content-Type':'text/html; charset=utf-8',
                'Content-Security-Policy':"default-src 'none'; script-src 'self' 'wasm-unsafe-eval'; " +
                    "worker-src 'self'; connect-src 'self'"
            });
            return response.write('<!doctype html><title>Waiting</title><body><script src="./exercise.js"></script>');
        }
        if (url === folder + 'complete' && documentResponse) {
            documentResponse.end('</body>');
            return response.writeHead(204).end();
        }
        if (url === '/favicon.ico') return response.writeHead(204).end();
        if (!files.has(url)) {
            unexpected.push('GET ' + url);
            return response.writeHead(404).end();
        }
        visited.add(url);
        if (files.get(url) === null) return response.writeHead(404).end();
        const type = url === folder + 'test/mime/compiler.worker.js' ? 'text/plain' :
            url.endsWith('.json') ? 'application/json' :
            url.endsWith('.wasm') ? 'application/wasm' : 'text/javascript';
        // All compiler images are embedded in the worker. It must run
        // without a compiler service, external scripts or any network access.
        if (url.endsWith('/compiler.worker.js'))
            response.setHeader('Content-Security-Policy', "default-src 'none'; script-src 'wasm-unsafe-eval'");
        response.writeHead(200, {'Content-Type':type, 'X-Content-Type-Options':'nosniff'}).end(files.get(url));
    });
    const profile = mkdtempSync(join(process.env.GIVE_BROWSER_PROFILE_ROOT || tmpdir(), 'Give compiler browser '));
    try {
        await new Promise((ok, fail) => server.once('error', fail).listen(0, '127.0.0.1', ok));
        const url = 'http://127.0.0.1:' + server.address().port + folder;
        const result = await promisify(execFile)(browser, [
            '--headless', '--disable-background-networking', '--no-first-run', '--no-default-browser-check',
            '--disable-sync', '--disable-gpu', '--user-data-dir=' + profile, '--dump-dom', url
        ], {timeout:180000, windowsHide:true});
        if (result.stderr) process.stderr.write(result.stderr);
        assert.match(result.stdout, /<title>Compiler passed<\/title>/);
        assert.deepEqual(unexpected, [], 'Unexpected requests');
        assert.deepEqual(visited, new Set(files.keys()));
        if (corpus) console.log('PASS browser', summary(corpus), 'and', corpus.sources.length, 'ES module edits');
        if (info.standaloneWasm) console.log('PASS import-free compiler, streaming load, offset and deferred execution');
        if (info.browserWasm) console.log('PASS compiler pair, offset and deferred execution');
        console.log('PASS nested compiler package, record edit, download, offset, arity, faults, cancellation and retry');
        console.log('PASS missing worker, wrong MIME, malformed reply and timeout');
        console.log('PASS restricted worker network access and cancellation after receipt');
    } catch (error) {
        console.error('Browser requested', [...visited], 'document started', Boolean(documentResponse),
            'document ended', documentResponse?.writableEnded);
        throw error;
    } finally {
        server.close();
        server.closeAllConnections();
        rmSync(profile, {recursive:true, force:true, maxRetries:5, retryDelay:200});
    }
}

const {positionals, values} = parseArgs({
    allowPositionals:true, options:{also:{type:'string', multiple:true, default:[]}}
});
if (positionals.length < 3 || positionals.length > 4 || values.also.some(path => !path.trim()))
    throw new Error('Usage: node browser-compiler.mjs BROWSER DIRECTORY TRUSTED_PAGE.html [REFERENCE_DIRECTORY] [--also BROWSER]');
const [first, directory, page, reference] = positionals;
const verified = await readVerifiedPackage(directory, page, reference);
const files = routes(verified);
for (const browser of [first, ...values.also]) await testBrowser(browser, files, verified);
