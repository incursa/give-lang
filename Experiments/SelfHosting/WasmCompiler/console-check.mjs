// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import assert from "node:assert/strict";
import {spawnSync} from "node:child_process";
import {mkdtempSync, readFileSync, rmSync, writeFileSync} from "node:fs";
import {createRequire} from "node:module";
import {tmpdir} from "node:os";
import {join, resolve} from "node:path";
import {bind} from "../../ConsolePortable/GiveConsole.mjs";
import {createStandaloneCompiler} from "../../Library/BrowserWasm.Standalone.mjs";

const [directory, option] = process.argv.slice(2);
if (!directory || option && option !== "--browser") throw Error("Supply standalone artifacts and optionally --browser");
const image = readFileSync(join(directory, "give-compiler.wasm"));
const module = new WebAssembly.Module(image);
assert.deepEqual(WebAssembly.Module.imports(module), []);
const compile = createStandaloneCompiler(module);
const experiments = resolve(import.meta.dirname, "../..");
const fixture = name => readFileSync(join(experiments, "ConsoleChecks", name + ".gv"), "utf8");
const app = (body, parameter = "") =>
    "namespace Test; import Give.Console; public int main(" + parameter + "){" + body + "}";
const output = statement => app(statement + " return 0;");
const prompt = output('Console.Write(">"); Console.WriteLine(Console.ReadLine());');
const argument = app("Console.WriteLine(n); return n + 1;", "int n");
const read = app("return Console.Read();");
const blank = output("Console.WriteLine();");
const welcome = fixture("Welcome"), details = fixture("Details");
const positive = [prompt, argument, read, blank, welcome, details];
const negative = [
    output("Console.Write();"), output("Console.WriteLine(1,2);"),
    output('Console.WriteStyled("x");'), output("Console.WriteLineStyled(1,2);"),
    output("Console.Read();"), output("var x = Console.Write(1);"),
    output("Console.WriteLine(Console.ReadLine(1));"), output("Console.WriteLine(Console.HasLine(1));"),
    output("Console.WriteLine(Console.SupportsStyle(1));"), output("Console.WriteLine(Console.GraphemeCount(true));"),
    output('Console.WriteLine(Console.GraphemeAt("x",false));'), app("return Console.DisplayWidth(1);"),
    app("return Console.Read();", "int n"), app("return Console.IsInteractive();"),
    output('if(false){Console.WriteStyled("x",1);}'), output("Console.writeLine(1);"),
    prompt.replace("import Give.Console;", ""), prompt.replace("Give.Console", "Give.console")
];

// The CLI validates source independently. Its Wasm target rejects measurement
// calls, so compare source acceptance before selecting an emission target.
const work = mkdtempSync(join(tmpdir(), "give-console-source-"));
try {
    writeFileSync(join(work, "Test.gv.json"), JSON.stringify({schema: "give.project.v3", source: "Test.gv"}));
    for (const source of [...positive, ...negative]) {
        writeFileSync(join(work, "Test.gv"), source);
        const oracle = spawnSync("dotnet", [join(experiments, "Library/bin/Release/net10.0/Monad.Library.dll"),
            "project-plan", "Test.gv.json"], {cwd: work, encoding: "utf8"});
        if (oracle.error) throw oracle.error;
        const accepted = positive.includes(source);
        assert.equal(oracle.status, accepted ? 0 : 1, source + "\n" + oracle.stderr);
        if (!accepted) assert.match(oracle.stderr, /error (GV|MS)\d+/, source);
        const {bytes, offset, diagnostic} = compile(source);
        assert.equal(bytes.length > 0, accepted, source);
        assert.ok(accepted ? offset === -1 : offset >= 0 && offset <= source.length, source);
        if (accepted) assert.equal(diagnostic, undefined, source);
        else {
            assert.match(diagnostic.code, /^GB\d{3}$/, source);
            assert.ok(diagnostic.message && diagnostic.end > offset && diagnostic.end <= source.length, source);
        }
    }
} finally { rmSync(work, {recursive: true}); }

function program(source, expected) {
    const {bytes, offset} = compile(source);
    assert.equal(offset, -1, source);
    const compiled = new WebAssembly.Module(bytes);
    const imports = WebAssembly.Module.imports(compiled);
    for (const entry of imports) {
        assert.equal(entry.module, "give");
        assert.equal(entry.kind, "function");
    }
    if (expected) assert.deepEqual(imports.map(i => i.name).sort(), expected.sort());
    const memory = imports.some(i => i.name === "literal");
    assert.deepEqual(WebAssembly.Module.exports(compiled).map(e => e.name), memory ? ["run", "memory"] : ["run"]);
    return bytes;
}
function execute(bytes, input, stdout, result, ...args) {
    const queue = Buffer.from(input);
    let i = 0, actual = "";
    const run = bind(bytes, () => queue[i++] ?? -1, text => { actual += text; });
    assert.equal(run.length, args.length);
    assert.deepEqual(run(...args), result);
    assert.equal(actual, stdout);
}
const ask = program(prompt, ["literal", "Write", "ReadLine", "WriteLine"]);
execute(ask, "🙂\r\n", ">🙂\n", [0, 0]);
execute(ask, "", ">", [5, 0]);
assert.deepEqual(bind(ask, () => { throw Error("read"); }, () => {})(), [6, 0]);
let reads = 0;
assert.deepEqual(bind(ask, () => ++reads, () => { throw Error("write"); })(), [7, 0]);
assert.equal(reads, 0);
execute(program(blank, ["literal", "WriteLine"]), "", "\n", [0, 0]);
execute(program(read, ["Read"]), "🙂", "", [0, 128578]);
const numbers = program(argument, ["FormatInt", "WriteLine"]);
execute(numbers, "", "-4\n", [0, -3], -4);
execute(numbers, "", "2147483647\n", [1, 0], 2147483647);
const repeated = bind(numbers, null, () => assert.throws(() => repeated(2), WebAssembly.RuntimeError));
assert.deepEqual(repeated(1), [0, 2]);
assert.deepEqual(repeated(4), [0, 5]);
const unicode = ["CodePointCount", "CodePointAt", "CodePointRange"];
const greet = program(welcome, [...unicode, "literal", "WriteStyled", "HasLine", "ReadLine",
    "WriteLineStyled", "Write", "WriteLine", "FormatInt"]);
execute(greet, "界e\u0301\n", "Name? 界e\u0301\nCharacters: 2\nCells: 3\n", [0, 0]);
execute(greet, "", "Name? No input\n", [0, 1]);
const all = program(details, [...unicode, "literal", "SupportsColor", "SupportsStyle", "IsInteractive",
    "FormatInt", "WriteLineStyled", "WriteLine", "Read", "ReadLine"]);
execute(all, "Arest\n", "false\nfalse\nfalse\n42\n👩🏽‍💻\n65\nrest\n", [0, 0]);
execute(program(output('Console.WriteStyled("x","invalid");')), "", "", [5, 0]);
execute(program(output('var s = Console.ReadLine(); Console.Write(s); Console.WriteLine(s);')),
    "once\ntwice\n", "onceonce\n", [0, 0]);
const vectors = JSON.parse(readFileSync(join(experiments, "ConsolePortable/vectors.json")));
for (const [value, parts, width] of vectors) {
    const literal = JSON.stringify(value);
    const source = app("var s = " + literal + "; Console.WriteLine(Console.GraphemeCount(s));" +
        "Console.Write(Console.GraphemeAt(s,n)); return Console.DisplayWidth(s);", "int n");
    const bytes = program(source);
    parts.forEach((part, i) => execute(bytes, "", parts.length + "\n" + part,
        width === null ? [5, 0] : [0, width], i));
    for (const i of [-1, parts.length]) execute(bytes, "", parts.length + "\n", [3, 0], i);
    execute(program(app("return Console.DisplayWidth(" + literal + ");")), "", "",
        width === null ? [5, 0] : [0, width]);
}
assert.deepEqual(WebAssembly.Module.imports(new WebAssembly.Module(compile(
    "namespace Test; public int main(int n){return n+1;}").bytes)), []);
console.log("Console passed", positive.length, "reference accepts,", negative.length, "refusals and",
    vectors.length, "Unicode vectors through GiveConsole.mjs.");

if (option === "--browser") {
    const require = createRequire(join(experiments, "BrowserCompilerVerification/package.json"));
    const {chromium, webkit} = require("playwright-core");
    for (const [engine, executablePath] of [[chromium, process.env.CHROMIUM_EXECUTABLE_PATH],
                                           [webkit, process.env.WEBKIT_EXECUTABLE_PATH]]) {
        const browser = await engine.launch({executablePath});
        try {
            const page = await browser.newPage({offline: true});
            // GiveConsole.mjs uses Node streams. Transfer the actual worker
            // images back for binding and exercise a typed import in situ.
            const result = await page.evaluate(async ({adapter, encoded, sources}) => {
                const script = adapter + "\nonmessage = ({data}) => {" +
                    "const compile = createStandaloneCompiler(new WebAssembly.Module(data.image));" +
                    "const rows = data.sources.map(s => Array.from(compile(s).bytes));" +
                    "const run = new WebAssembly.Instance(new WebAssembly.Module(Uint8Array.from(rows[0]))," +
                    "{give:{Read:()=>[0,97]}}).exports.run; postMessage([run(),rows]); };";
                const url = URL.createObjectURL(new Blob([script], {type: "text/javascript"}));
                const worker = new Worker(url);
                return await new Promise((resolve, reject) => {
                    worker.onerror = e => reject(Error(e.message));
                    worker.onmessage = e => resolve(e.data);
                    worker.postMessage({image: Uint8Array.from(atob(encoded), c => c.charCodeAt(0)), sources});
                }).finally(() => { worker.terminate(); URL.revokeObjectURL(url); });
            }, {adapter: String(createStandaloneCompiler), encoded: image.toString("base64"),
                sources: [read, welcome, details, ...negative]});
            assert.deepEqual(result[0], [0, 97]);
            assert.deepEqual(Uint8Array.from(result[1][1]), greet);
            execute(Uint8Array.from(result[1][2]), "Arest\n", "false\nfalse\nfalse\n42\n👩🏽‍💻\n65\nrest\n", [0, 0]);
            assert.ok(result[1].slice(3).every(row => !row.length));
            console.log(engine.name(), browser.version(), "Console worker passed.");
        } finally { await browser.close(); }
    }
}
