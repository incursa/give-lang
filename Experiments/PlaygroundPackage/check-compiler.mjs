// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {once} from 'node:events';
import {lstatSync, readFileSync, readdirSync} from 'node:fs';
import {join, relative} from 'node:path';
import {fileURLToPath, pathToFileURL} from 'node:url';
import {gunzipSync} from 'node:zlib';
import {isMainThread, parentPort, Worker, workerData} from 'node:worker_threads';
import {checkCompilerNotices, compilerNotices} from '../BrowserWasm/notices.mjs';

const hash = data => createHash('sha256').update(data).digest('hex');

// Only run the dedicated worker from a trusted build. The browser client
// itself is exercised over HTTP in the browser check.
async function probe(file) {
    const worker = new Worker(new URL(import.meta.url), {workerData:pathToFileURL(file).href});
    const limit = new AbortController();
    const timer = setTimeout(() => limit.abort(), 60000);
    try {
        async function request(source, args) {
            const reply = once(worker, 'message', {signal:limit.signal});
            worker.postMessage({source, args});
            const [data] = await reply;
            assert.equal(data.problem, undefined);
            return data;
        }
        const source = 'int main(int n) { return n * 7; }';
        const first = await request(source, [6]);
        assert.deepEqual(first.result, {status:0, value:42, error:null});
        const module = await WebAssembly.compile(first.bytes);
        assert.deepEqual(WebAssembly.Module.imports(module), []);
        const {run, main} = (await WebAssembly.instantiate(module)).exports;
        assert.deepEqual(run(3), [0, 21]);
        assert.equal(main(3), 21);
        const array = await request('int main(int x){var items=int[]();items=Append(items,x);return items[0];}', [-7]);
        assert.deepEqual(array.result, {status:0, value:-7, error:null});
        const downloaded = await WebAssembly.instantiate(array.bytes);
        assert.deepEqual(downloaded.instance.exports.run(42), [0, 42]);
        const formatted = await request('int main(int x){return Length(FormatInt(x));}', [-2147483648]);
        assert.deepEqual(formatted.result, {status:0, value:11, error:null});
        const annotation = 'record Box<T>{T value;} int main(){/*🎸*/ Box<Missing> a=Box<int>(1);return 0;}';
        assert.deepEqual(await request(annotation, []), {offset:annotation.indexOf('Box<Missing>')});
        const invalid = '/* 📐 */ int main(){return 1 + ;}';
        assert.deepEqual(await request(invalid, []), {offset:invalid.indexOf(';')});
        assert.deepEqual(await request(source, []), {arity:1});
        const edit = await request(source.replace('* 7', '+ 7'), [6]);
        assert.deepEqual(edit.result, {status:0, value:13, error:null});
        assert.notEqual(hash(first.bytes), hash(edit.bytes));
        const changed = await WebAssembly.instantiate(edit.bytes);
        assert.deepEqual(changed.instance.exports.run(3), [0, 10]);
        assert.deepEqual(run(3), [0, 21]);
    } finally {
        clearTimeout(timer);
        await worker.terminate();
    }
}

const pair = ['BrowserWasm.mjs', 'compiler.mjs', 'compiler.wasm', 'offset.wasm', 'playground.mjs'];
const single = ['BrowserWasm.Standalone.mjs', 'give-compiler.wasm', 'playground.mjs'];

// Match the producer's scripts and decompressed images before importing
// independently supplied code. The worker and direct API must agree.
async function checkRuntime(directory, read, runtime, assets, worker, reference) {
    const base = runtime.url;
    assert(lstatSync(join(directory, base)).isDirectory(), 'Expected an embedded Wasm directory.');
    assert.deepEqual(readdirSync(join(directory, base)).sort(), assets);
    const files = new Map();
    for (const name of assets) {
        const data = read(base + name);
        assert.equal(hash(data), runtime.sha256[name], 'Wrong digest for ' + name);
        files.set(name, data);
    }
    const script = worker.toString('utf8');
    const code = assets.filter(name => name.endsWith('.mjs'))
        .map(name => files.get(name).toString('utf8')).join('\n').replace(/^export /gm, '');
    const embeddedCode = /^\r?\n([\s\S]+?)\r?\nfunction binary\(encoded\) \{/.exec(script);
    assert(embeddedCode?.[1] === code, 'Host or loader differs from the worker.');
    const names = assets.filter(name => name.endsWith('.wasm'));
    const images = [...script.matchAll(/await expand\("([a-zA-Z0-9+/=]+)"\)/g)];
    assert.equal(images.length, names.length, 'Unexpected embedded compiler count.');
    for (const [i, name] of names.entries()) {
        const data = files.get(name);
        const embedded = gunzipSync(Buffer.from(images[i][1], 'base64'), {maxOutputLength:data.length});
        assert(data.equals(embedded), name + ' differs from the worker.');
    }
    const load = name => import(pathToFileURL(join(directory, base, name)));
    const {loadProgram} = await load('playground.mjs');
    let compile;
    if (assets === single) {
        const {createStandaloneCompiler} = await load('BrowserWasm.Standalone.mjs');
        const module = await WebAssembly.compile(files.get('give-compiler.wasm'));
        assert.deepEqual(WebAssembly.Module.imports(module), []);
        compile = createStandaloneCompiler(module);
        assert.throws(() => compile('\ud800'), /Unicode/);
    } else {
        const {instantiateBrowserWasm} = await load('BrowserWasm.mjs');
        const {createWasmCompiler} = await load('compiler.mjs');
        compile = createWasmCompiler(instantiateBrowserWasm, files.get('compiler.wasm'), files.get('offset.wasm'));
    }
    const bad = '/* 📐 */ int main(){return 1 + ;}';
    const refusal = compile(bad);
    assert.equal(refusal.offset, bad.indexOf(';'));
    assert.equal(refusal.bytes.length, 0);
    const result = compile('int main(int n){return n + 2;}');
    assert.equal(result.offset, -1);
    assert.equal((await loadProgram(result.bytes)).main(40), 42);
    if (reference) {
        const {readCorpus, replay, summary} = await import('./replay-compiler.mjs');
        const corpus = await readCorpus(reference);
        await replay(compile, loadProgram, corpus);
        console.log('PASS Node', summary(corpus));
        return corpus;
    }
}

// Return the exact buffers checked below so every browser receives
// the same package and reference cases, even on a mapped drive.
export async function readVerifiedPackage(directory, page, reference) {
    const files = new Map();
    const file = name => {
        const path = join(directory, name);
        assert(lstatSync(path).isFile(), 'Expected a regular package file.');
        const data = readFileSync(path);
        files.set(name, data);
        return data;
    };
    const info = JSON.parse(file('compiler.json'));
    const keys = ['module', 'moduleSha256', 'pageSha256', 'schema', 'worker', 'workerSha256'];
    const runtimes = ['browserWasm', 'standaloneWasm'].filter(key => Object.hasOwn(info, key));
    assert(runtimes.length <= 1, 'Multiple compiler runtimes.');
    const runtime = info[runtimes[0]];
    const assets = runtimes[0] === 'standaloneWasm' ? single : pair;
    assert.deepEqual(Object.keys(info).sort(), keys.concat(runtimes).sort());
    assert.equal(info.schema, 'give.playground.compiler.v1');
    for (const key of ['workerSha256', 'moduleSha256', 'pageSha256'])
        assert.match(info[key], /^[0-9a-f]{64}$/);
    let identity = info.moduleSha256 + info.workerSha256;
    if (runtimes.length) {
        assert(runtime && typeof runtime === 'object', 'Expected a compiler runtime.');
        assert.deepEqual(Object.keys(runtime).sort(), ['sha256', 'url']);
        assert.deepEqual(Object.keys(runtime.sha256).sort(), assets);
        for (const key of assets) {
            assert.match(runtime.sha256[key], /^[0-9a-f]{64}$/);
            identity += runtime.sha256[key];
        }
    }
    const version = hash(identity);
    if (runtime) assert.equal(runtime.url, './' + version + '/wasm/', 'Unexpected Wasm URL.');
    assert.equal(info.worker, './' + version + '/compiler.worker.js', 'Unexpected worker URL.');
    assert.equal(info.module, './' + version + '/compiler.mjs', 'Unexpected module URL.');
    checkCompilerNotices(directory);
    assert.deepEqual(readdirSync(directory).sort(), [version, 'compiler.json', ...compilerNotices.keys()].sort());
    assert(lstatSync(join(directory, version)).isDirectory(), 'Expected an embedded directory.');
    const names = ['compiler.mjs', 'compiler.worker.js'];
    if (runtime) names.push('wasm');
    assert.deepEqual(readdirSync(join(directory, version)).sort(), names);
    const html = readFileSync(page);
    assert.equal(info.pageSha256, hash(html), 'Wrong page digest.');
    const worker = file(info.worker);
    assert.equal(hash(worker), info.workerSha256, 'Wrong worker digest.');
    assert.equal(hash(file(info.module)), info.moduleSha256, 'Wrong module digest.');
    const client = readFileSync(new URL('./compiler.mjs', import.meta.url), 'utf8').replace(/\r\n/g, '\n');
    assert.equal(hash(client), info.moduleSha256, 'Unexpected compiler client.');
    const parts = html.toString('utf8').split('<script id="worker" type="text/plain">');
    assert.equal(parts.length, 2, 'Expected a single compiler worker.');
    const end = parts[1].indexOf('</script>');
    assert(end > 0 && worker.equals(Buffer.from(parts[1].slice(0, end))), 'Worker differs from the supplied page.');
    if (reference) assert(runtime, 'The corpus check requires a package built with -BrowserArtifacts.');
    const corpus = runtime && await checkRuntime(directory, file, runtime, assets, worker, reference);
    await probe(join(directory, info.worker));
    return {version, info, files, corpus};
}

export async function checkCompiler(directory, page, reference) {
    return (await readVerifiedPackage(directory, page, reference)).version;
}

if (!isMainThread) {
    // Bridge the two message APIs without rewriting the published script.
    globalThis.self = {postMessage:(msg, transfer) => parentPort.postMessage(msg, transfer)};
    await import(workerData);
    parentPort.on('message', data => self.onmessage({data}));
} else if (process.argv[1] && relative(process.argv[1], fileURLToPath(import.meta.url)) === '') {
    if (process.argv.length < 4 || process.argv.length > 5)
        throw new Error('Usage: node check-compiler.mjs DIRECTORY TRUSTED_PAGE.html [REFERENCE_DIRECTORY]');
    const version = await checkCompiler(...process.argv.slice(2));
    console.log('PASS Give browser compiler package', version);
}
