// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// These modules are staged together by prepare.mjs. Both the Node checks
// and the static page use the same editor and compiler adapters.
import {instantiateBrowserWasm} from './BrowserWasm.mjs';
import {createWasmCompiler} from './compiler.mjs';
import {createCompilerBackend} from './compilerBackend.mjs';
import {loadProgram} from './playground.mjs';

export function createBackend(image, offsets) {
    const translate = createWasmCompiler(instantiateBrowserWasm, image, offsets);
    return createCompilerBackend(translate, loadProgram);
}
