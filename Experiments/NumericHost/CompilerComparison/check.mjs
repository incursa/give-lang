// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Execute the browser adapter unchanged in Node. Its Wasm kernels and
// JavaScript evaluator are separate from the programs it produces.
import assert from "node:assert/strict";
import {spawnSync} from "node:child_process";
import {createHash} from "node:crypto";
import {copyFileSync, existsSync, mkdtempSync, readFileSync, readdirSync, writeFileSync} from "node:fs";
import {join} from "node:path";
import {pathToFileURL} from "node:url";

import {parseArgs} from "node:util";
import {addLanguageCases} from "./language.mjs";

const {positionals, values} = parseArgs({
    allowPositionals: true,
    options: {"tail-calls": {type: "boolean"}, "nested-records": {type: "boolean"}}
});
assert.ok(positionals.length === 8 || positionals.length === 9, "Expected comparison paths and profiles");
const [fixture, backend, work, build, app, standalone, controlFlow, textLiterals, native] = positionals;
const read = name => readFileSync(join(work, name));
const model = read("browser.json");
const hash = data => createHash("sha256").update(data).digest("hex");
const modelHash = hash(model);
const adapter = join(fixture, "Experiments/SelfHosting/WasmCompiler/host.mjs");
const {createCompiler} = await import(pathToFileURL(adapter));
const {instantiateBrowserWasm} = await import(pathToFileURL(join(backend, "BrowserWasm.mjs")));
const loader = join(fixture, "Experiments/SelfHosting/WasmCompiler/compiler.mjs");
const page = existsSync(loader) ? await import(pathToFileURL(loader)) : null;
assert.ok(standalone === "True" || standalone === "False", "Specify the standalone test mode");

assert.ok(controlFlow === "True" || controlFlow === "False", "Specify the control flow test mode");

assert.ok(textLiterals === "True" || textLiterals === "False", "Specify the text literal test mode");

function entry(image, result) {
    const module = new WebAssembly.Module(image);
    const sections = WebAssembly.Module.customSections(module, "give.browser.values");
    assert.equal(sections.length, 1, "One browser signature");
    const {inputs, output} = JSON.parse(new TextDecoder("utf8", {fatal: true}).decode(sections[0]));
    assert.deepEqual(inputs, ["text"]);
    assert.equal(output, result, "Wrong compiler signature");
    return instantiateBrowserWasm(module);
}

function dotnet(cwd, args, input = "", code = 0) {
    return execute("dotnet", cwd, args, input, code);
}

function execute(executable, cwd, args, input, code) {
    const result = spawnSync(executable, args, {
        cwd, input, encoding: "utf8", timeout: 300000, maxBuffer: 16 * 1024 * 1024
    });
    if (result.error) throw result.error;
    assert.equal(result.status, code, [executable, args, result.stderr].join("\n"));
    if (code === 0) assert.equal(result.stderr, "");
    else assert.equal(result.stdout, "");
    return code === 0 ? result.stdout : result.stderr.trim();
}

function controls() {
    const controls = mkdtempSync(join(work, "controls-"));
    const broken = JSON.parse(model);
    broken.bodies[0].exports[0].plan.steps[0].activity.id = 0;
    writeFileSync(join(controls, "broken.json"), JSON.stringify(broken), {flag: "wx"});
    for (const [file, diagnostic] of [
        ["broken.json", /Malformed activity at slot 1/],
        ["digit.json", /Expected the two closed browser compiler entries/],
        ["signature.json", /Unexpected compiler signature for Browser\.main/],
        ["unsupported.json", /cannot emit Div \(int\)/]
    ]) {
        const destination = join(controls, file + ".dll");
        const input = join(file === "broken.json" ? controls : work, file);
        assert.match(dotnet(build, ["Emit.dll", input, destination], "", 1), diagnostic);
        assert.ok(!existsSync(destination), "Failed emission left an image");
    }
    // Replace the whole compiler in a fresh directory with a small model
    // that exposes any premature evaluation of arguments or record fields.
    const dormant = mkdtempSync(join(build, "dormant-"));
    for (const name of ["Compare.dll", "Compare.runtimeconfig.json", "CompilerSupport.dll"])
        copyFileSync(join(app, name), join(dormant, name));
    dotnet(build, ["Emit.dll", join(work, "dormant.json"), join(dormant, "CompilerImage.dll")]);
    const results = dotnet(dormant, ["Compare.dll", hash(read("dormant.json"))], '"abc"\n""\n');
    assert.deepEqual(results.trimEnd().split(/\r?\n/).map(line => JSON.parse(line)),
        ["3", "0"].map(value => ({bytes: Buffer.from(value).toString("base64"), offset: -1})));
    console.log("PASS deferred argument and record field with dormant overflow");

    assert.throws(() => entry(read("offset.wasm"), "bytes"), /compiler signature/);
    assert.throws(() => entry(read("compiler.wasm"), "int"), /compiler signature/);
    if (page) assert.throws(() => page.createWasmCompiler(instantiateBrowserWasm, read("offset.wasm"), read("compiler.wasm")),
        /compiler signature/);
    const occupied = join(controls, "occupied.dll");
    writeFileSync(occupied, "owned", {flag: "wx"});
    const failure = dotnet(build, ["Emit.dll", join(work, "browser.json"), occupied], "", 1);
    assert.ok(failure.includes("occupied.dll"), failure);
    assert.equal(readFileSync(occupied, "utf8"), "owned");
    console.log("PASS malformed plan, mismatched exports, unsupported operation, swapped Wasm and occupied output");
}

const kernel = file => new WebAssembly.Instance(new WebAssembly.Module(read(file))).exports;
const digit = kernel("digit.wasm");
const integers = kernel("integers.wasm");
const digits = JSON.parse(read("digits.json"));
for (const [input, cil] of digits) {
    const expected = (input & 127) | (input < -64 || input > 63 ? 128 : 0);
    assert.equal(cil, expected);
    assert.deepEqual(digit.run(input), [0, expected]);
}
console.log("PASS production CIL, ConsoleWasm and checked signed-digit cases:", digits.length);

const requests = [];
function example(source, ...rows) { requests.push({source, rows}); }
function unary(expression, ...rows) {
    example("int main(int x){return " + expression + ";}", ...rows);
    requests.at(-1).numeric = true;
}
function refusal(source, token) {
    const at = token === undefined ? undefined : source.indexOf(token);
    if (at !== undefined) assert.ok(at >= 0);
    requests.push({source, at});
}

const min = -2147483648, max = 2147483647;
example("int main(){return 42;}", [[], 0, 42]);
refusal("int main(){return 3 + ;}", ";");
example("int main(){return 43;}", [[], 0, 43]);
example(readFileSync(join(fixture, "Experiments/SelfHosting/WasmCompiler/Example.gv"), "utf8"),
    [[3, 4], 0, 25], [[-5, 12], 0, 169], [[46341, 0], 1, 0], [[46340, 46340], 1, 0]);
example("/*\u{1f3b8}*/\r\nnamespace Fare; public int main(int p){return Fee(p,3);} " +
    "int Fee(int n,int basePrice){return n*4 + basePrice;}", [[2], 0, 11], [[max], 1, 0]);
example("record Ticket { int price; bool paid; } int Due(Ticket t){return if(t.paid){0}else{t.price};} " +
    "int main(int n){return Due(Ticket(20/n,n==0));}", [[0], 0, 0], [[2], 0, 10]);
example("int First(int a,int b){return a;} int main(int n){return First(n,7/n);}",
    [[0], 0, 0], [[-1], 0, -1]);
unary("if (x != 0 && 60 / x > 3) { 9 } else { 5 }", [[0], 0, 5], [[3], 0, 9], [[-7], 0, 5]);
unary("(x + 1) - 1", [[max], 1, 0], [[min], 0, min]);
unary("x / -1", [[min], 1, 0], [[-11], 0, 11]);
unary("x % -1", [[min], 0, 0]);
unary("1 << x", [[-1], 3, 0], [[0], 0, 1], [[31], 0, min], [[32], 3, 0]);
unary("(x / 0) + (x + 1)", [[max], 2, 0]);
unary("(x + 1) + (x / 0)", [[max], 1, 0]);
for (const edge of [-8193, -8192, -65, -64, 63, 64, 8191, 8192, max])
    example("int main(){return " + edge + ";}", [[], 0, edge]);
const annotated = "/*\u{1f3b8}*/\r\nint main(){return (1+2;}";
refusal(annotated, ";");
// The same edit transported as ASCII-only JSON must have the same UTF-16 offset.
requests.push({source: annotated, at: annotated.indexOf(";"), escaped: true});
refusal("int main(int x){return missing+x;}", "missing");
refusal("int main(){return @;}", "@");
refusal("int main(){return true;}");
refusal("int main(){return F(2,);} int F(int n){return n;}");
refusal("record A{int x;} record B{int x;} int F(A a){return a.x;} int main(){return F(B(3));}");
if (controlFlow === "True") {
    example("public int main(int n){var v=1;for(var i=n-2;i<n;i++){v+=i;}return v;}",
        [[min], 1, 0], [[-1], 0, -4], [[0], 0, -2], [[5], 0, 8], [[max], 1, 0]);
    example("public int main(int n){if(n>0){var x=n+1;return x;}else{var x=42;return x;}}",
        [[min], 0, 42], [[0], 0, 42], [[1], 0, 2], [[max], 1, 0]);
    example("public int main(int n){var x=2147483646;for(var i=0;i<n;i++){x++;}return x;}",
        [[-2], 0, max - 1], [[0], 0, max - 1], [[1], 0, max], [[3], 1, 0]);
    refusal("public int main(int n){var y=0;for(var i=0;i<n;j++){y+=i;}return y;}");
    refusal("public int main(int n){var y=0;for(var i=0;i<n;i++){y+=1;}return i;}");
}
if (textLiterals === "True") {
    example('public int main(int x){return Length("hello") + x;}',
        [[0], 0, 5], [[-1], 0, 4], [[max], 1, 0]);
    example('public int main(int n){var s=if(n){"\u{1f3b8}"}else{"a"};' +
        'return if(s=="\\uD83C\\uDFB8"){4}else{0};}', [[0], 0, 0], [[1], 0, 4], [[-1], 0, 4]);
    example('public int main(int n){var total=0;foreach(var c in "a\u{1f3b8}b"){total+=(int)c;}return total;}',
        [[0], 0, 97 + 0x1f3b8 + 98]);
    refusal('public int main(){string s="abc";s=1;return Length(s);}');
    refusal('public int main(){return Length("\\uD800");}');
}
addLanguageCases(requests, {tailCalls: values["tail-calls"], nestedRecords: values["nested-records"]});
example("int main(){return 42;}", [[], 0, 42]);

function programControl(cil) {
    const cases = requests.map((request, i) => ({...request, offset: cil[i].offset})).filter(r => r.program);
    if (cases.length === 0) return;
    const input = cases.map(({source, program, rows, offset}) => JSON.stringify({
        source, offset, diagnostic: program.diagnostic ?? null, console: program.console,
        inputs: rows?.map(([args]) => args)
    }) + "\n").join("");
    const lines = dotnet(build, ["Seed.dll", "programs"], input).trimEnd().split(/\r?\n/);
    assert.equal(lines.length, cases.length);
    let calls = 0, compiled = 0, diagnostics = 0;
    for (const [i, {program, rows}] of cases.entries()) {
        const result = JSON.parse(lines[i]);
        if (program.diagnostic) {
            assert.deepEqual(result, {diagnostic: program.diagnostic}, program.name);
            diagnostics++;
            continue;
        }
        assert.deepEqual(result.results, rows.map(([, status, value]) => [status, value]), program.name);
        calls += rows.length;
        if (!program.console) continue;
        const module = new WebAssembly.Module(Buffer.from(result.wasm, "base64"));
        assert.deepEqual(WebAssembly.Module.imports(module), [], program.name);
        const {run} = new WebAssembly.Instance(module).exports;
        for (const [args, status, value] of rows) {
            assert.equal(run.length, args.length, program.name);
            assert.deepEqual(run(...args), [status, value], program.name);
            compiled++;
        }
    }
    console.log("PASS reference programs:", calls, "executions,", diagnostics, "diagnostics with exact locations,",
        compiled, "also on Console CIL and ConsoleWasm");
}

function numericControl() {
    const numeric = requests.filter(request => request.numeric);
    const data = numeric.map(({source, rows}) =>
        JSON.stringify({source, inputs: rows.map(([args]) => args[0])}) + "\n").join("");
    const results = dotnet(build, ["Seed.dll", "numeric"], data).trimEnd().split(/\r?\n/);
    assert.equal(results.length, numeric.length);
    let count = 0;
    for (const [i, {source, rows}] of numeric.entries()) {
        assert.deepEqual(JSON.parse(results[i]), rows.map(([, status, value]) => [status, value]), source);
        count += rows.length;
    }
    console.log("PASS production numeric CIL:", numeric.length, "sources,", count, "program executions");
}

function exerciseClient(executable, cwd, prefix) {
    const invoke = (args, input, code) => execute(executable, cwd, [...prefix, ...args], input, code);
    const stale = hash(read("digit.json"));
    for (const args of [[], [stale], [modelHash, "extra"]]) {
        assert.equal(invoke(args, '"int main(){return 1;}"\n', 1),
            "CIL image does not match the compiler package.");
    }
    for (const bad of ['null', '123', '{}', '"x" "y"', '"\\ud800"', Buffer.from([0x22, 0xc0, 0x80, 0x22, 10])]) {
        assert.equal(invoke([modelHash], bad, 1), "Expected a UTF-8 JSON string containing Give source.");
    }
    assert.equal(invoke([modelHash], "", 0), "");
    return decode(invoke([modelHash], sourceLines(), 0));
}

function sourceLines() {
    return requests.map(({source, escaped}) => {
        const line = JSON.stringify(source);
        return (escaped ? line.replace("\u{1f3b8}", "\\ud83c\\udfb8") : line) + "\n";
    }).join("");
}

function decode(output) {
    const lines = output.trimEnd().split(/\r?\n/);
    assert.equal(lines.length, requests.length, "One response per edit");
    return lines.map(line => JSON.parse(line));
}

function verifyProgram(bytes, rows, source) {
    const module = new WebAssembly.Module(bytes);
    assert.deepEqual(WebAssembly.Module.imports(module), []);
    assert.deepEqual(WebAssembly.Module.exports(module).map(e => e.name).sort(), ["main", "run"]);
    const program = new WebAssembly.Instance(module).exports;
    for (const [args, status, value] of rows) {
        assert.equal(program.run.length, args.length, source);
        assert.equal(program.main.length, args.length, source);
        assert.deepEqual(program.run(...args), [status, value], source);
        if (status === 0) assert.equal(program.main(...args), value, source);
        else assert.throws(() => program.main(...args), WebAssembly.RuntimeError, source);
    }
}

controls();
numericControl();
assert.deepEqual(readdirSync(app).sort(), ["Compare.dll", "Compare.runtimeconfig.json",
    "CompilerImage.dll", "CompilerSupport.dll"]);
const cil = exerciseClient("dotnet", app, ["Compare.dll"]);
console.log("PASS CIL package identity, arguments, strict UTF-8 and JSON request controls");
if (native) {
    assert.deepEqual(readdirSync(native), ["Compare.exe"], "Native AOT must run alone");
    const actual = exerciseClient(join(native, "Compare.exe"), native, []);
    assert.deepEqual(actual, cil, "Native AOT vs JIT compiler bytes and diagnostic offsets");
    console.log("PASS isolated Native AOT compiler and request controls:", actual.length, "edits");
}
programControl(cil);
const emit = entry(read("compiler.wasm"), "bytes");
const diagnose = entry(read("offset.wasm"), "int");
const compilers = [];
if (page) compilers.push(["page Wasm adapter",
    page.createWasmCompiler(instantiateBrowserWasm, read("compiler.wasm"), read("offset.wasm"))]);
if (standalone === "True") {
    const {createStandaloneCompiler} = await import(pathToFileURL(join(backend, "BrowserWasm.Standalone.mjs")));
    const module = new WebAssembly.Module(read("standalone.wasm"));
    assert.deepEqual(WebAssembly.Module.imports(module), []);
    assert.throws(() => createStandaloneCompiler(new WebAssembly.Module(read("compiler.wasm"))),
        /import-free Give compiler/);
    const compile = createStandaloneCompiler(module);
    assert.throws(() => compile("\ud800"), /Invalid Unicode/);
    compilers.push(["import-free compiler Wasm", compile]);
}
const interpret = createCompiler(JSON.parse(model), digit, integers);
const interpreted = requests.map(({source}) => interpret(source));
const reference = decode(dotnet(build, ["Seed.dll", "reference", join(work, "browser.json")], sourceLines()));
let accepted = 0, refused = 0, outcomes = 0;
for (const [i, {source, rows, at}] of requests.entries()) {
    const image = Buffer.from(cil[i].bytes, "base64");
    assert.deepEqual(cil[i], reference[i], "CIL vs checked: " + source);
    assert.equal(cil[i].offset, interpreted[i].offset, source);
    assert.deepEqual(image, Buffer.from(interpreted[i].bytes), "CIL vs JS adapter: " + source);
    const result = emit(source);
    const diagnostic = diagnose(source);
    assert.equal(result.status, 0, source);
    assert.equal(diagnostic.status, 0, source);
    assert.equal(cil[i].offset, diagnostic.value, source);
    assert.deepEqual(image, Buffer.from(result.value), "CIL vs compiler Wasm: " + source);
    for (const [label, compile] of compilers) {
        const actual = compile(source);
        assert.equal(cil[i].offset, actual.offset, label + ": " + source);
        assert.deepEqual(image, Buffer.from(actual.bytes), label + ": " + source);
    }
    if (rows) {
        assert.equal(cil[i].offset, -1, source);
        verifyProgram(image, rows, source);
        outcomes += rows.length;
        accepted++;
    } else {
        assert.equal(image.length, 0, source);
        assert.ok(cil[i].offset >= 0 && cil[i].offset <= source.length, source);
        if (at !== undefined) assert.equal(cil[i].offset, at, source);
        refused++;
    }
}
assert.deepEqual(cil[0], cil.at(-1), "First request changed after a failed edit");
console.log("PASS compiler CIL, compiler Wasm, checked Give and JS adapter:",
    accepted, "accepted,", refused, "rejected,", outcomes, "program executions");
for (const [label] of compilers) console.log("PASS", label, requests.length, "edits");
console.log("Package SHA-256", modelHash);
