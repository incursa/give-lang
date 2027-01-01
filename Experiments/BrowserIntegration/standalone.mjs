// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Start from the same verified package as the two-entry browser fixture.
import {execFileSync} from 'node:child_process';
import {copyFileSync, mkdirSync} from 'node:fs';
import {dirname, join, resolve} from 'node:path';
import {fileURLToPath} from 'node:url';
import {writeCompilerNotices} from '../BrowserWasm/notices.mjs';

if (process.argv.length !== 3) throw new Error('Supply the prepared integration directory.');
const here = dirname(fileURLToPath(import.meta.url));
const output = resolve(process.argv[2]);
const target = join(output, 'standalone');
mkdirSync(target);
writeCompilerNotices(target);
execFileSync(process.execPath, [
    join(here, '../NumericWasmChecks/compile-browser.mjs'),
    '--package', join(output, 'compiler.json'), join(target, 'give-compiler.wasm')
], {stdio: 'inherit', windowsHide: true});
for (const name of ['playground.mjs', 'compilerBackend.mjs', 'compilerDiagnostics.mjs'])
    copyFileSync(join(output, 'bundle', name), join(target, name));
copyFileSync(join(here, '../Library/BrowserWasm.Standalone.mjs'), join(target, 'BrowserWasm.Standalone.mjs'));
copyFileSync(join(here, 'standalone.mjs.in'), join(target, 'entry.mjs'));
