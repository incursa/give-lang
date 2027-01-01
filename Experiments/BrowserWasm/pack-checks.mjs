// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Use real builds as negative controls. No compiler source or mock adapter
// is required. Leave the supplied artifacts untouched.
import assert from "node:assert/strict";
import {spawnSync} from "node:child_process";
import {copyFileSync, existsSync, mkdirSync, mkdtempSync, readFileSync, readdirSync, writeFileSync} from "node:fs";
import {join, resolve} from "node:path";
import {fileURLToPath} from "node:url";
import {checkCompilerNotices} from "./notices.mjs";

if (process.argv.length < 3 || process.argv.length > 4)
    throw new Error("Usage: node pack-checks.mjs <compiler check directory> [standalone directory]");
const values = resolve(process.argv[2]), single = resolve(process.argv[3] ?? values);
const pack = fileURLToPath(new URL("./pack.mjs", import.meta.url));
const scratch = fileURLToPath(new URL("../../tmp/", import.meta.url));
mkdirSync(scratch, {recursive: true});
const work = mkdtempSync(join(scratch, "browser-pack-"));
const output = join(work, "bundle");

function refuse(args, message) {
    const run = spawnSync(process.execPath, [pack, ...args, output], {encoding: "utf8", windowsHide: true, timeout: 60000});
    assert.ifError(run.error);
    assert.equal(run.status, 1, run.stderr || run.stdout);
    assert.match(run.stderr, message);
    assert.equal(run.stdout, "");
    assert.ok(!existsSync(join(output, "backend.mjs")));
}
refuse(["--unknown", values], /Usage/);
// A complete check directory can contain both profiles. Test missing
// files and crossed profiles without altering either original.
const copy = (name, dest = name, from = values) => copyFileSync(join(from, name), join(work, dest));
const standalone = "give-compiler.wasm", adapter = "BrowserWasm.Standalone.mjs";
copy(standalone, standalone, single);
refuse([work], /Missing compiler.wasm/);
refuse(["--standalone", work], /Missing BrowserWasm.Standalone.mjs/);
copy(adapter, adapter, single);
copy("compiler.wasm");
refuse([work], /Missing offset.wasm/);
for (const name of ["compiler.mjs", "BrowserWasm.mjs", "offset.wasm"]) copy(name);
copy("compiler.wasm", standalone);
refuse(["--standalone", work], /import-free/);
copy(standalone, "compiler.wasm", single);
refuse([work], /unsupported Wasm section 5/);
copy("compiler.wasm");
copy("compiler.wasm", "offset.wasm");
refuse([work], /compiler signature/);
assert.ok(!existsSync(output));

mkdirSync(output);
writeFileSync(join(output, "existing.txt"), "existing");
refuse([values], /already exists/);
assert.deepEqual(readdirSync(output), ["existing.txt"]);
assert.equal(readFileSync(join(output, "existing.txt"), "utf8"), "existing");
for (const [profile, args] of [["values", [values]], ["standalone", ["--standalone", single]]]) {
    const bundle = join(work, profile);
    const run = spawnSync(process.execPath, [pack, ...args, bundle], {encoding: "utf8", windowsHide: true, timeout: 60000});
    assert.ifError(run.error);
    assert.equal(run.status, 0, run.stderr || run.stdout);
    checkCompilerNotices(bundle);
    writeFileSync(join(bundle, "Unicode-LICENSE.txt"), "truncated");
    assert.throws(() => checkCompilerNotices(bundle), /changed compiler notice: Unicode-LICENSE/);
}
console.log("PASS compiler selection, missing artifacts, mixed entries and destination preservation");
