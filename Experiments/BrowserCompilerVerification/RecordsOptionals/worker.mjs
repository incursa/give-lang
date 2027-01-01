// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import {createStandaloneCompiler} from "./adapter.mjs";
import {loadProgram} from "./player.mjs";
import {observe} from "./observe.mjs";

self.onmessage = async ({data}) => {
    try {
        const image = await (await fetch("./compiler.wasm")).arrayBuffer();
        self.postMessage({results: await observe(createStandaloneCompiler, loadProgram, image, data)});
    } catch (error) {
        self.postMessage({error: error.message});
    }
};
