// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import assert from "node:assert/strict";
import {loadProgram} from "./playground.mjs";

const savings = `namespace Savings;

public int main(int weeks) {
    var dollars = 0;
    for (var week = 0; week < weeks; week++) {
        dollars = dollars + (dollars*0.1);
    }
    return dollars;
}`;

export async function checkDiagnostics(module, compile) {
    const {memory, run, errorOffset, diagnostic} = new WebAssembly.Instance(module).exports;
    const view = new Uint8Array(memory.buffer);
    const decoder = new TextDecoder("utf-8", {fatal: true});
    assert.equal(diagnostic.length, 1);
    view.set([0x80]);
    assert.deepEqual(diagnostic(1), [5, 0]);
    assert.deepEqual(diagnostic(-1), [5, 0]);
    assert.deepEqual(diagnostic(view.length + 1), [5, 0]);

    function refusal(source, token, code, message) {
        const offset = source.indexOf(token);
        assert.ok(offset >= 0);
        const input = Buffer.from(source);
        view.set(input);
        assert.deepEqual(run(input.length), [0, 0]);
        assert.deepEqual(errorOffset(input.length), [0, offset]);
        assert.deepEqual(view.subarray(0, input.length), new Uint8Array(input));
        const [status, size] = diagnostic(input.length);
        assert.equal(status, 0);
        const result = compile(source);
        assert.equal(result.bytes.length, 0);
        assert.equal(result.offset, offset);
        assert.equal(result.diagnostic.end, offset + token.length);
        assert.equal(result.diagnostic.code, code);
        assert.match(result.diagnostic.message, message);
        assert.equal(decoder.decode(view.subarray(0, size)),
            `${offset} ${token.length} ${code} ${result.diagnostic.message}`);
        return offset;
    }

    for (const [source, line] of [[savings, 6], ["\n" + savings, 7], ["// \u{1f4a1}\r\n" + savings.replaceAll("\n", "\r\n"), 7]]) {
        const at = refusal(source, "0.1", "GB401", /fractional literals.*integer arithmetic/i);
        const lines = source.slice(0, at).split("\n");
        assert.deepEqual([lines.length, lines.at(-1).length + 1], [line, 38]);
    }
    refusal(savings.replace("0.1", "missing"), "missing", "GB201", /not defined/);
    refusal(savings.replace("0.1", "true"), "true", "GB301", /operand type/);
    refusal(savings.replace("0.1", "]"), "]", "GB101", /expression/);
    const main = body => "namespace Test; public int main(int n){" + body + "}";
    refusal(main("return n"), "}", "GB101", /Expected ';'/);
    refusal(main("return false;"), "false", "GB306", /return value/);
    refusal(main("int x=true;return x;"), "true", "GB308", /initializer/);
    refusal(main("while(n>0){n=n-1;}return n;"), "while", "GB402", /counted for loop/);
    refusal(main("return Unknown(n);"), "Unknown", "GB204", /function/);
    const stream = body => "// \u{1f4a1}\r\nnamespace Test; import Give.Console; public int main(){" + body + "}";
    refusal(stream("Console.Write(); return missing;"), "Write", "GB204", /Console/);
    refusal(stream("Console.WriteLine(missing); return 0;"), "missing", "GB201", /not defined/);
    refusal(stream("return false;"), "false", "GB306", /return value/);

    refusal(main("return Recover(n,missing);"), "missing", "GB227", /fallback/);
    refusal(main('if ("bad") {return 0;}return 1;'), '"bad"', "GB311", /condition/);

    const inherited = "namespace Sample; public int main(int n){return Append(Row[](),Row(n,2))[0].x;}" +
        "private shape P{int x;} internal record Row extends P{int y;}";
    refusal(inherited, "Row", "GB231", /visibility/);
    const repaired = compile(inherited.replace("internal", "private"));
    assert.equal(repaired.offset, -1);
    const rows = await loadProgram(repaired.bytes);
    assert.equal(rows.evaluate(7).value, 7);

    const valid = savings.replace("dollars*0.1", "week*2");
    const input = Buffer.from(valid);
    view.set(input);
    assert.deepEqual(diagnostic(input.length), [0, 0]);
    const result = compile(valid);
    assert.equal(result.offset, -1);
    assert.equal(result.diagnostic, undefined);
    const program = await loadProgram(result.bytes);
    for (const [weeks, expected] of [[0, 0], [1, 0], [5, 20]]) {
        const {status, value} = program.evaluate(weeks);
        assert.deepEqual([status, value], [0, expected]);
    }
    console.log("PASS standalone diagnostic bytes, UTF-16 spans and counted loop execution");
}
