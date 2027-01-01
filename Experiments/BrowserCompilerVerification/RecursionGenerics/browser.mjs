// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import {execFileSync} from 'node:child_process';
import {writeFileSync} from 'node:fs';
import {resolve} from 'node:path';
import {pathToFileURL} from 'node:url';
import {observe} from './observe.mjs';
import {createStandaloneCompiler} from '../../Library/BrowserWasm.Standalone.mjs';

// Only the adapter, the compiler image and the inputs enter the worker.
// Base64 keeps arbitrary Give string literals out of the HTML parser.
export function page(output, image, trials) {
    const worker = `
        const createStandaloneCompiler = ${createStandaloneCompiler};
        const observe = ${observe};
        onmessage = ({data}) => {
            try {
                const compile = createStandaloneCompiler(new WebAssembly.Module(data.image));
                postMessage({rows: observe(compile, data.trials)});
            } catch (error) { postMessage({error: String(error)}); }
        };`;
    const file = resolve(output, 'worker.html');
    writeFileSync(file, `<!doctype html>
<meta charset="utf-8">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; script-src 'unsafe-inline' 'wasm-unsafe-eval'; worker-src blob:">
<script>
    const decode = encoded => Uint8Array.from(atob(encoded), c => c.charCodeAt(0));
    const finish = result => window.report = JSON.stringify({...result, agent: navigator.userAgent});
    window.onerror = message => finish({error: message});
    const url = URL.createObjectURL(new Blob([${JSON.stringify(worker)}], {type: 'text/javascript'}));
    const worker = new Worker(url);
    worker.onerror = e => finish({error: e.message || 'Worker failed to start'});
    worker.onmessage = e => { finish(e.data); worker.terminate(); URL.revokeObjectURL(url); };
    const image = decode('${image.toString('base64')}');
    const trials = JSON.parse(new TextDecoder().decode(decode('${Buffer.from(JSON.stringify(trials)).toString('base64')}')));
    worker.postMessage({image, trials}, [image.buffer]);
</script>`);
    return file;
}

export function webkit(file) {
    if (process.platform !== 'darwin')
        return offlineWorker(file, 'webkit', process.env.WEBKIT_EXECUTABLE_PATH);
    const swift = resolve(import.meta.dirname, 'WebKitCheck.swift');
    return JSON.parse(execFileSync('swift', [swift, file], {
        encoding: 'utf8', timeout: 210000, maxBuffer: 64 << 20
    }));
}

export function chromium(file) {
    return offlineWorker(file, 'chromium', process.env.GIVE_CHROMIUM || process.env.CHROMIUM_EXECUTABLE_PATH);
}

async function offlineWorker(file, name, executablePath) {
    const engines = await import('playwright-core');
    const browser = await engines[name].launch({executablePath});
    try {
        const tab = await browser.newPage({offline: true});
        await tab.goto(pathToFileURL(file).href);
        await tab.waitForFunction(() => !!window.report, null, {timeout: 180000});
        return JSON.parse(await tab.evaluate(() => window.report));
    } finally {
        await browser.close();
    }
}
