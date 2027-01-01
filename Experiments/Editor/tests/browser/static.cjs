// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const assert = require('node:assert/strict');
const {spawnSync} = require('node:child_process');
const {createHash} = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');
const {test} = require('node:test');
const {chromium} = require('playwright');

const root = 'https://playground.invalid/nested/give/';
const library = path.resolve(__dirname, '../../../Library/bin/Release/net10.0/Monad.Library.dll');
const hash = bytes => createHash('sha256').update(bytes).digest('hex');

function contractFiles() {
    return new Map([['compilerContract.mjs', fs.readFileSync(path.join(__dirname, 'compilerContract.mjs'))]]);
}

function build(t, sources) {
    // Publish by directory rename on the checkout's filesystem. Mapped
    // temp drives can deny that operation.
    const scratch = path.resolve(__dirname, '../../../../tmp');
    fs.mkdirSync(scratch, {recursive:true});
    const cwd = fs.mkdtempSync(path.join(scratch, 'Give static site '));
    t.after(() => fs.rmSync(cwd, {recursive:true, force:true}));
    function compiler(args, status = 0) {
        const run = spawnSync('dotnet', [library, ...args], {cwd, timeout:60000, windowsHide:true});
        assert.ifError(run.error);
        assert.equal(run.status, status, String(run.stderr) + run.stdout);
        assert.equal((status ? run.stdout : run.stderr).length, 0);
        return status ? run.stderr.toString() : run.stdout;
    }
    const write = (name, data) => fs.writeFileSync(path.join(cwd, name), data);
    write('Probe.gv.json', JSON.stringify({schema:'give.project.v3', source:'Probe.gv'}));
    const files = contractFiles();
    for (const name of ['identity', 'edited']) {
        write('Probe.gv', sources[name]);
        const plan = compiler(['project-plan', 'Probe.gv']);
        write('plan.json', plan);
        compiler(['compile-plan', '--target', 'wasm', 'plan.json', name]);
        const read = file => fs.readFileSync(path.join(cwd, name, file));
        const api = JSON.parse(read('api.json'));
        assert.deepEqual([api.schema, api.target, api.program, api.input, api.output, api.file],
            ['give.compilation.v1', 'wasm', 'numeric', 'int', 'int', 'GiveNumeric.wasm']);
        const image = read(api.file);
        assert.equal(api.planSha256, hash(plan));
        assert.equal(api.imageSha256, hash(image));
        files.set(name + '.wasm', image);
    }
    write('Probe.gv', sources.invalid);
    assert.match(compiler(['project-plan', 'Probe.gv'], 1), /MS5105:.*missing/);
    return files;
}

function compilerFile(folder, name) {
    const file = fs.realpathSync.native(path.join(folder, decodeURIComponent(name)));
    const rel = path.relative(folder, file);
    assert(!path.isAbsolute(rel) && !rel.split(path.sep).includes('..'), 'Outside browser bundle.');
    return fs.readFileSync(file);
}

// Intercept every browser request. No application server, compiler endpoint,
// local file URLs or live network are available to the page.
async function site(t, files, folder) {
    const browser = await chromium.launch({executablePath:process.env.GIVE_CHROMIUM || undefined});
    t.after(() => browser.close());
    const context = await browser.newContext({serviceWorkers:'block'});
    const errors = [], requests = [];
    const types = {'.mjs':'text/javascript', '.js':'text/javascript', '.html':'text/html',
        '.wasm':'application/wasm', '.json':'application/json'};
    files.set('index.html', '<!doctype html><meta charset="utf-8"><title>Give</title>');
    await context.routeWebSocket('**/*', socket => {
        errors.push('Unexpected WebSocket request.');
        return socket.close();
    });
    await context.route('**/*', async route => {
        const request = route.request(), url = request.url();
        try {
            assert(request.method() === 'GET' && url.startsWith(root), 'Expected a static asset GET.');
            const name = url.slice(root.length).split('?')[0];
            const body = folder && name.startsWith('bundle/') ?
                compilerFile(folder, name.slice('bundle/'.length)) : files.get(name);
            assert(body !== undefined, 'Unknown asset.');
            requests.push(name);
            await route.fulfill({body, contentType:types[path.extname(name)] || 'application/octet-stream'});
        } catch (error) {
            errors.push(request.method() + ' ' + url + ' ' + error.message);
            await route.abort();
        }
    });
    const page = await context.newPage();
    page.on('pageerror', error => errors.push(error.message));
    await page.goto(root + 'index.html');
    t.diagnostic('Chromium ' + browser.version());
    t.after(() => assert.deepEqual(errors, []));
    return {page, requests};
}

async function checkImages(t) {
    const files = build(t, await import('./compilerContract.mjs'));
    files.set('broken.wasm', files.get('edited.wasm').subarray(0, 5));
    const {page, requests} = await site(t, files);
    const problem = await page.evaluate(async () => {
        const {checkPrebuilt} = await import('./compilerContract.mjs');
        // Only the two checked int -> int fixtures use this test adapter.
        let overflow = false;
        const backend = {
            mode:'prebuilt-wasm',
            async compile({url}) {
                const {module, instance} = await WebAssembly.instantiateStreaming(fetch(url));
                const exports = WebAssembly.Module.exports(module);
                if (WebAssembly.Module.imports(module).length || exports.length !== 1 ||
                    exports[0].name !== 'run' || exports[0].kind !== 'function')
                    throw new Error('Expected an import-free run export.');
                return input => {
                    const [status, value] = instance.exports.run(input);
                    if (status === 0) return {output:String(value), diagnostics:[]};
                    if (status !== 1 || value !== 0n) throw new Error('Unexpected Wasm result.');
                    overflow = true;
                    return {output:'', diagnostics:['Overflow']};
                };
            }
        };
        await checkPrebuilt(backend, './identity.wasm', './edited.wasm');
        if (!overflow) throw new Error('Expected checked overflow status and zero payload.');
        try {
            await backend.compile({url:'./broken.wasm', source:''});
        } catch (error) {
            return error.name;
        }
    });
    assert.equal(problem, 'CompileError');
    assert.deepEqual(requests, ['index.html', 'compilerContract.mjs', 'identity.wasm',
        'edited.wasm', 'identity.wasm', 'broken.wasm']);
}

async function checkBundle(t, entry) {
    const file = fs.realpathSync.native(entry);
    const {page, requests} = await site(t, contractFiles(), path.dirname(file));
    await page.evaluate(async url => {
        const {checkCompiler} = await import('./compilerContract.mjs');
        const {default: backend} = await import(url);
        await checkCompiler(backend, './no-prebuilt-answer.wasm');
    }, './bundle/' + encodeURIComponent(path.basename(file)));
    t.diagnostic('Requested ' + requests.length + ' static assets including ' +
        requests.filter(name => name.endsWith('.wasm')).length + ' Wasm files.');
}

async function checkLive(t, entry, reference) {
    const {prepare, verify} = require('./editorCases.cjs');
    const read = name => JSON.parse(fs.readFileSync(path.join(reference, name), 'utf8'));
    const plan = reference ? prepare(read('sources.json'), read('cases.json')) : null;
    const file = fs.realpathSync.native(entry), folder = path.dirname(file);
    const files = new Map([
        ['liveEditing.mjs', fs.readFileSync(path.join(__dirname, 'liveEditing.mjs'))],
        ['compilerDiagnostics.mjs', fs.readFileSync(path.join(__dirname, '../../browser/compilerDiagnostics.mjs'))]
    ]);
    // Read the flat static package before the worker starts its request budget.
    for (const name of fs.readdirSync(folder)) {
        if (name.endsWith('.mjs') || ['give-compiler.wasm', 'compiler.wasm', 'offset.wasm'].includes(name))
            files.set('bundle/' + name, compilerFile(folder, name));
    }
    const {page, requests} = await site(t, files);
    const {locations, values, fault, cost, observed} = await page.evaluate(async ({url, edits}) => {
        const {exercise} = await import('./liveEditing.mjs');
        return exercise((await import(url)).default, edits);
    }, {url:'./bundle/' + encodeURIComponent(path.basename(file)), edits:plan?.edits ?? []});
    if (plan) {
        verify(plan.expected, observed);
        t.diagnostic('Checked editor snapshots ' + JSON.stringify(plan.counts));
    }
    // Original UTF-16 offset, one-based line and column, LF-only textarea offset.
    const expected = [
        [54,1,55,54], [107,3,45,105], [202,6,19,197], [200,6,17,195],
        [210,7,1,204], [95,1,96,95], [57,1,58,57],
        [183,5,24,179], [191,5,32,187]
    ];
    assert.equal(locations.length, expected.length);
    for (const [i, [offset, line, column, caret]] of expected.entries()) {
        const [message, start, end] = locations[i];
        assert(message.includes('line ' + line + ', column ' + column + ' (UTF-16 offset ' + offset + ')'), message);
        assert.deepEqual([start, end], [caret, caret], message);
    }
    assert.deepEqual(values, ['11', '13', '6', '8', '127928', '769', '101', '31', '-4', '5']);
    assert.match(fault[0], /Bounds|Index or shift out of range/);
    assert.deepEqual(fault.slice(1), [1,2]);
    assert.match(cost[0], /DivisionByZero|Division by zero/);
    assert.deepEqual(cost.slice(1), [1,2]);
    const images = [...new Set(requests.filter(name => name.endsWith('.wasm')))].sort();
    assert.deepEqual(images, images.length === 1 ? ['bundle/give-compiler.wasm'] :
        ['bundle/compiler.wasm', 'bundle/offset.wasm']);
    t.diagnostic('Compiled edits using ' + images.join(', '));
}

async function checkSelfHosted(t, directory, standalone) {
    const folder = fs.realpathSync.native(directory);
    const files = contractFiles();
    files.set('selfHosted.mjs', fs.readFileSync(path.join(__dirname, 'selfHosted.mjs')));
    for (const name of ['compilerBackend.mjs', 'compilerDiagnostics.mjs'])
        files.set(name, fs.readFileSync(path.join(__dirname, '../../browser', name)));
    const artifacts = standalone ? ['BrowserWasm.Standalone.mjs', 'give-compiler.wasm'] :
        ['BrowserWasm.mjs', 'compiler.mjs', 'compiler.wasm', 'offset.wasm'];
    for (const name of ['playground.mjs', ...artifacts])
        files.set('bundle/' + name, compilerFile(folder, name));
    const {page, requests} = await site(t, files);
    const result = await page.evaluate(async single => (await import('./selfHosted.mjs')).exercise(single), standalone);
    // Original UTF-16 offset, one-based line and column, then start and end
    // in the textarea's LF-normalized value. No token length is inferred.
    assert.deepEqual(result.locations, [
        [0,1,1,0,0], [4,2,1,3,3], [31,3,1,29,29],
        [35,2,17,34,34], [39,2,21,38,38], [27,2,9,26,26],
        [30,3,1,30,30], [24,1,25,24,24], [34,2,1,34,34], [25,1,26,25,25]
    ]);
    assert.deepEqual(result.afterUndo, [false, '', 1, 2]);
    assert.deepEqual(result.results, [
        {output:'', diagnostics:['DivisionByZero']},
        {output:'', diagnostics:['Overflow']},
        {output:'', diagnostics:['Bounds']},
        {output:'15', diagnostics:[]}
    ]);
    assert.deepEqual(requests.sort(), [...files.keys()].sort());
}

async function checkWorker(t, directory) {
    const folder = fs.realpathSync.native(directory);
    const descriptor = compilerFile(folder, 'compiler.json');
    const info = JSON.parse(descriptor);
    assert.equal(info.schema, 'give.playground.compiler.v1');
    const files = new Map([
        ['bundle/compiler.json', descriptor],
        ['compilerDiagnostics.mjs', fs.readFileSync(path.join(__dirname, '../../browser/compilerDiagnostics.mjs'))]
    ]);
    for (const key of ['module', 'worker']) {
        const name = info[key];
        assert.match(name, /^\.\/[0-9a-f]{64}\/compiler(?:\.worker\.js|\.mjs)$/);
        const bytes = compilerFile(folder, name);
        assert.equal(hash(bytes), info[key + 'Sha256']);
        files.set('bundle/' + name.slice(2), bytes);
    }
    const {page, requests} = await site(t, files);
    const observed = await page.evaluate(async () => {
        const {watchDiagnostics} = await import('./compilerDiagnostics.mjs');
        const response = await fetch('./bundle/compiler.json');
        const {module} = await response.json();
        const {compileAndRun} = await import(new URL(module, response.url));
        const editor = document.createElement('textarea'), output = document.createElement('output');
        document.body.append(editor, output);
        const view = watchDiagnostics(editor, output);
        function edit(source) {
            editor.value = source;
            editor.dispatchEvent(new Event('input'));
        }
        edit('int main(int n) {\r\n  /*🎸*/ return missing;\r\n}');
        const refusal = await view.runWorker(compileAndRun, [14]);
        const point = [output.textContent, editor.selectionStart, editor.selectionEnd];

        const late = view.runWorker(compileAndRun, [14]);
        edit('int main(int n) { return 12 / n; }');
        const afterEdit = [await late, output.textContent];
        const arity = [await view.runWorker(compileAndRun), output.textContent];
        const fault = [await view.runWorker(compileAndRun, [0]), output.textContent];

        edit('int main(int n) { return n * 3 + 7; }');
        const reply = await view.runWorker(compileAndRun, [14]);
        if (!reply) throw new Error(output.textContent || 'Missing worker result.');
        const repaired = [reply.result.value, WebAssembly.validate(reply.bytes), output.textContent];
        view.dispose();
        return {refusal, point, afterEdit, arity, fault, repaired};
    });
    assert.equal(observed.refusal, null);
    assert.match(observed.point[0], /line 2, column 17 \(UTF-16 offset 34\)/);
    assert.deepEqual(observed.point.slice(1), [34,34]);
    assert.deepEqual(observed.afterEdit, [null,'']);
    assert.deepEqual(observed.arity, [null,'This program expects 1 integer input.']);
    assert.deepEqual(observed.fault, [null,'DivisionByZero']);
    assert.deepEqual(observed.repaired, [49,true,'']);
    assert.deepEqual([...new Set(requests)].sort(), [...files.keys()].sort());
}

const args = process.argv.slice(2);
if (!args.length) test('static page runs compiler output and rejects damaged Wasm', checkImages);
else if (args.length === 2 && args[0] === '--backend')
    test('static page compiles edits with the supplied browser compiler', t => checkBundle(t, args[1]));
else if ((args.length === 2 || args.length === 3) && args[0] === '--live')
    test('live edits preserve Give source points, input revisions and earlier programs', t => checkLive(t, args[1], args[2]));
else if (args.length === 2 && args[0] === '--compiler')
    test('compiled Give frontend reports source points in a static textarea', t => checkSelfHosted(t, args[1], false));
else if (args.length === 2 && args[0] === '--standalone')
    test('import-free Give compiler reports source points in a static textarea', t => checkSelfHosted(t, args[1], true));
else if (args.length === 2 && args[0] === '--worker')
    test('the packaged worker reports only the current textarea revision', t => checkWorker(t, args[1]));
else throw new Error('Usage: node static.cjs [--backend ENTRY | --live ENTRY [CASES] | --compiler DIRECTORY | --standalone DIRECTORY | --worker DIRECTORY]');
