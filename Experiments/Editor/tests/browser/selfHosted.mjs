// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Run the requested compiler in the page. The program loader is shared.
import {loadProgram} from './bundle/playground.mjs';
import {createCompilerBackend} from './compilerBackend.mjs';
import {CompilerRefusal, watchDiagnostics} from './compilerDiagnostics.mjs';
import {checkCompiler} from './compilerContract.mjs';

async function image(name) {
    const response = await fetch(new URL('./bundle/' + name, import.meta.url));
    if (!response.ok || response.headers.get('content-type') !== 'application/wasm')
        throw new Error('Unable to load ' + name);
    return response;
}

async function loadCompiler(standalone) {
    if (standalone) {
        const {createStandaloneCompiler} = await import('./bundle/BrowserWasm.Standalone.mjs');
        const module = await WebAssembly.compileStreaming(image('give-compiler.wasm'));
        if (WebAssembly.Module.imports(module).length) throw new Error('Expected an import-free compiler.');
        return createStandaloneCompiler(module);
    }
    const {instantiateBrowserWasm} = await import('./bundle/BrowserWasm.mjs');
    const {createWasmCompiler} = await import('./bundle/compiler.mjs');
    const bytes = async name => new Uint8Array(await (await image(name)).arrayBuffer());
    const [compiler, offsets] = await Promise.all([bytes('compiler.wasm'), bytes('offset.wasm')]);
    return createWasmCompiler(instantiateBrowserWasm, compiler, offsets);
}

export async function exercise(standalone) {
    const compile = await loadCompiler(standalone);
    const backend = createCompilerBackend(compile, loadProgram);
    const url = './no-prebuilt-answer.wasm';
    await checkCompiler(backend, url);

    const editor = document.createElement('textarea'), output = document.createElement('output');
    document.body.append(editor, output);
    const view = watchDiagnostics(editor, output);
    function edit(source) {
        editor.value = source;
        editor.dispatchEvent(new Event('input'));
    }
    async function reject(source) {
        try {
            await backend.compile({url, source});
        } catch (error) {
            if (error instanceof CompilerRefusal) return error;
            throw error;
        }
        throw new Error('Expected the Give compiler to refuse the edit.');
    }

    const locations = [];
    for (const source of [
        '', ' \t\r\n', 'int main(int n) {\r\n return n;\r\n',
        'int main(int n) {\r\n  /*🎸*/ return missing;\r\n}',
        'int main(int n) {\r\n  /*🎸*/ return n + ;\r\n}',
        'int main(int n) {\r\n return @;\r\n}',
        'int main(int n) {\r  return n;\n',
        'int main(int n){ return 💡; }',
        'int main(int n) { return n + 1; }\n/*unfinished',
        'int main(int n) { return missing; } // <b>never markup</b>'
    ]) {
        edit(source);
        const report = view.begin(source);
        const error = await reject(source);
        if (!report(error) || output.textContent !== error.message || output.childElementCount)
            throw new Error('Expected a plain-text diagnostic for the current edit.');
        const point = error.locationFor(source);
        locations.push([point.offset, point.line, point.column, editor.selectionStart, editor.selectionEnd]);
    }

    const bad = 'int main(int n) { return missing; }';
    edit(bad);
    const report = view.begin(bad);
    const pending = reject(bad);
    edit('int main(int n) { return n; }');
    edit(bad);
    editor.setSelectionRange(1, 2);
    const stale = report(await pending);
    const afterUndo = [stale, output.textContent, editor.selectionStart, editor.selectionEnd];

    const good = 'int main(int n) { return n; }';
    edit(good);
    const obsolete = view.compile(backend, {url, source:good});
    edit(bad);
    const refusal = await view.compile(backend, {url, source:bad});
    if (await obsolete !== null || refusal !== null || !output.textContent ||
        editor.selectionStart !== 25 || editor.selectionEnd !== 25)
        throw new Error('Expected only the current refusal after replacing a valid program.');
    edit(good);
    const repaired = await view.compile(backend, {url, source:good});
    if (!repaired || (await repaired(14n)).output !== '14' || output.textContent)
        throw new Error('Expected a successful repair to clear the refusal.');

    if (standalone) {
        // This is the module's text port limit. A host failure has no
        // Give source point. The following compilations must still work.
        const source = ' '.repeat(1048577);
        edit(source);
        editor.setSelectionRange(1, 2);
        const show = view.begin(source);
        try {
            await backend.compile({url, source});
            throw new Error('Expected the text port to reject oversized input.');
        } catch (error) {
            if (!(error instanceof RangeError) || !show(error)) throw error;
        }
        if (!output.textContent || editor.selectionStart !== 1 || editor.selectionEnd !== 2)
            throw new Error('Host failures must preserve the selection.');
    }
    view.dispose();

    const results = [];
    for (const [source, input] of [
        ['int main(int n) { return 12 / n; }', 0n],
        ['int main(int n) { return n * 3 + 7; }', 2147483647n],
        ['int main(int n) { return 1 << n; }', 32n],
        ['record Box { int value; } int Read(Box b) { return b.value; } ' +
            'int main(int n) { return Read(Box(n)) + 1; }', 14n]
    ]) {
        const execute = await backend.compile({url, source});
        results.push(await execute(input));
    }
    return {locations, afterUndo, results};
}
