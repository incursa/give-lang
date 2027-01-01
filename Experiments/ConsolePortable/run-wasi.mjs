// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Generic Preview 1 command runner for Node. No Give imports or setup.
import {WASI} from "node:wasi";
import {readFileSync} from "node:fs";

const args = process.argv.slice(2);
const wasi = new WASI({version: "preview1", args, returnOnExit: true});
const module = new WebAssembly.Module(readFileSync(args[0]));
const instance = new WebAssembly.Instance(module, wasi.getImportObject());
process.exitCode = wasi.start(instance);
