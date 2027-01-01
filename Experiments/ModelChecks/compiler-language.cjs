// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Run independently chosen programs through the saved compiler. Expected
// values come from the examples below, never from a second compiler.
const assert = require("node:assert/strict");
const {spawn} = require("node:child_process");
const {once} = require("node:events");

const header = "namespace Sample; ";
const main = expression => "public int main(int n){return " + expression + ";}";
const ok = (n, value) => [n, 0, value];
const overflow = n => [n, 1, 0];
const divide = n => [n, 2, 0];
const program = (name, body, ...calls) => ({name, source: header + body, calls});
const reject = (name, body, token) => {
    const source = header + body;
    const offset = token === undefined ? undefined : source.lastIndexOf(token);
    assert.notEqual(offset, -1);
    return {name, source, offset};
};

const advance = "int Advance(int left,int total){if(left<=0){return total;}return Advance(left-1,total+1);} ";
const pair = "record Pair{int a;int b;} record Frame{int tag;Pair values;int extra;} ";
const identity = "T Id<T>(T x){return x;} ";
const control = program("control", main("n+4"), ok(2, 6), overflow(2147483647), ok(-4, 0));
const groups = {
    recursion: [
        program("deep bounded transfer", advance + main("Advance(n,7)"),
            ok(-2, 7), ok(0, 7), ok(1, 8), ok(65537, 65544)),
        program("checked transfer", advance + main("Advance(2,n)"),
            ok(2147483645, 2147483647), overflow(2147483646), ok(-1, 1)),
        program("simultaneous transfer",
            "int Turn(int left,int x,int y){if(left<=0){return x;}return Turn(left-1,y,x);} " +
            main("Turn(n,23,41)"), ok(0, 23), ok(1, 41), ok(2, 23), ok(15, 41)),
        reject("non-tail recursion", "int F(int x){if(x<=0){return 0;}return 1+F(x-1);} " + main("F(n)")),
        reject("mutual recursion", "int F(int x){return G(x);} int G(int x){return F(x);} " + main("G(n)")),
        reject("no progress", "int F(int x){if(x<=0){return 2;}return F(x);} " + main("F(n)"))
    ],
    records: [
        program("nested projection", pair + "Pair Read(Frame f){return f.values;} " +
            main("Read(Frame(9,Pair(n+7,20/n),8)).a"), ok(0, 7), ok(-9, -2), overflow(2147483647)),
        program("nested fault", pair + main("Frame(2,Pair(5,40/n),3).values.b"),
            ok(4, 10), divide(0), ok(-3, -13)),
        reject("nominal mismatch", pair + "record Twin{int a;int b;} " + main("Frame(1,Twin(2,n),3).tag")),
        reject("unknown child member", pair + main("Frame(0,Pair(n,2),1).values.missing"), "missing")
    ],
    generics: [
        program("closed calls", identity + main("if(Id<bool>(n==0)){Id<int>(19)}else{Id<int>(n)}"),
            ok(0, 19), ok(-2, -2), ok(2147483647, 2147483647)),
        program("inferred record", identity + "record Item{int units;} " + main("Id(Item(n)).units"),
            ok(-5, -5), ok(0, 0), ok(107, 107)),
        reject("wrong type argument", identity + main("Id<int>(false)")),
        reject("invalid generic body", "T Plus<T>(T x){return x+1;} " + main("n"))
    ],
    optionals: [
        program("absent payload", main("Optional(n!=0,36/n).value"), ok(0, 0), ok(9, 4), ok(-5, -7)),
        program("present zero", main("Optional(n>=0,0).hasValue"), ok(-1, 0), ok(0, 1), ok(7, 1)),
        program("present fault", main("Optional(n!=0,42/(n-1)).value"),
            ok(0, 0), divide(1), overflow(-2147483648), ok(3, 21)),
        reject("unknown optional field", main("Optional(n!=0,n).missing"), "missing"),
        reject("missing payload", main("Optional(n!=0).value"))
    ]
};

async function compile(checks, model, examples) {
    const child = spawn("dotnet", [checks, "--verify-compiler", model, "--compile-probes"],
        {windowsHide: true, stdio: ["pipe", "pipe", "inherit"]});
    const closed = once(child, "close");
    let output = "";
    child.stdout.setEncoding("utf8").on("data", chunk => output += chunk);
    child.stdin.end(JSON.stringify(examples.map(e => e.source)));
    const [code] = await closed;
    assert.equal(code, 0, "Saved compiler verification failed");
    const results = JSON.parse(output);
    assert.ok(Array.isArray(results));
    assert.equal(results.length, examples.length);
    return results;
}

function check(example, result) {
    const {source, calls, offset} = example;
    const image = Buffer.from(result.image, "base64");
    if (!calls) {
        assert.equal(image.length, 0, "Invalid source produced a program");
        assert.ok(Number.isInteger(result.offset) && result.offset >= 0 && result.offset <= source.length);
        if (offset !== undefined) assert.equal(result.offset, offset, "Wrong UTF-16 error offset");
        return;
    }
    assert.equal(result.offset, -1, "Valid source refused at UTF-16 offset " + result.offset);
    const module = new WebAssembly.Module(image);
    assert.deepEqual(WebAssembly.Module.imports(module), []);
    const {run, main} = new WebAssembly.Instance(module).exports;
    assert.equal(run.length, 1);
    assert.equal(main.length, 1);
    for (const [n, status, value] of calls) {
        assert.deepEqual(run(n), [status, value], "Wrong status or result for " + n);
        if (status === 0) assert.equal(main(n), value);
        else assert.throws(() => main(n), WebAssembly.RuntimeError);
    }
}

async function run() {
    const [checks, model, ...only] = process.argv.slice(2);
    const names = only.length ? [...new Set(only)] : Object.keys(groups);
    if (!checks || !model || names.some(name => !Object.hasOwn(groups, name)))
        throw new Error("Expected ModelChecks.dll browser.json [recursion records generics optionals]");
    const examples = [control, reject("supplementary trivia", "/*🎸*/\r\n" + main("n+"), ";")];
    for (const name of names) examples.push(...groups[name]);
    if (names.length === Object.keys(groups).length) {
        examples.push(program("combined", advance + identity + pair +
            main("Optional(n>0,Advance(Id(Frame(0,Pair(n,3),4)).values.a,9)).value"),
            ok(-1, 0), ok(0, 0), ok(7, 16)));
    }
    examples.push(control);
    const results = await compile(checks, model, examples);
    let failures = 0;
    for (const [i, example] of examples.entries()) {
        try { check(example, results[i]); }
        catch (error) {
            console.error(example.name + ": " + error.message);
            failures++;
        }
    }
    assert.deepEqual(results.at(-1), results[0], "Compiler did not recover after refusals");
    if (failures) throw new Error(failures + " of " + examples.length + " compiler examples failed");
    const calls = examples.reduce((n, e) => n + (e.calls?.length ?? 0), 0);
    console.log("PASS " + names.join(", ") + " via saved model, " + examples.length +
        " examples and " + calls + " checked WebAssembly calls");
}

run().catch(error => { console.error(error.message); process.exitCode = 1; });
