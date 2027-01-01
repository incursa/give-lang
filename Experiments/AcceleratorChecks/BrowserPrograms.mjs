// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Each successful edit runs on one instance. A trap must leave the next
// invocation usable. Refusals identify a token in the original UTF-16 text.
const min = -2147483648;
const max = 2147483647;
const selection = `
    record Pair { int quotient; int original; }
    int main(int x, int n) {
        var p = Pair(x / n, x);
        return if (n) { p.quotient } else { p.original };
    }`;

const snapshot = `namespace Snapshots;
    record Sample { int value; int prior; }
    public int main(int a, int b, int keep) {
        var p = Choose(a, b);
        p = Sample(p.prior, p.value);
        return if (keep) { p.value } else { p.prior };
    }
    Sample Choose(int a, int b) {
        return if (a < 0) { Sample(a / b, a) } else { Sample(a + b, b) };
    }`;

const nested = `int main(int n, int stop, int factor) {
        var total = 0;
        for (var i = 0; i < n; i++) {
            if (i % 3 == 1) { continue; }
            for (var j = 0; j < n; j++) {
                if (j == i + 2) { break; }
                if (j == stop) { return total; }
                if (j == 1) { continue; }
                total += (i + j + 1) * factor;
            }
        }
        return total;
    }`;

// For each visited row, sum the arithmetic series of column weights up
// to the break or return, then subtract the skipped second column.
function nestedCalls() {
    const calls = [];
    for (const n of [-1, 0, 1, 3, 6, 8]) {
        for (const stop of [-1, 0, 1, 2, 3, 7]) {
            for (const factor of [1, -2, min, max]) {
                let weight = 0;
                for (let row = 0; row < n; row++) {
                    if (row % 3 === 1) continue;
                    const end = Math.min(n, row + 2);
                    const count = stop < 0 ? end : Math.min(stop, end);
                    weight += count * (row + 1) + count * (count - 1) / 2;
                    if (count >= 2) weight -= row + 2;
                    if (count < end) break;
                }
                // All included weights are positive. A checked operation
                // overflows exactly when the final scaled sum is out of range.
                const total = BigInt(weight) * BigInt(factor);
                const args = [n, stop, factor];
                calls.push(total < min || total > max ? [args, 1, 0] : [args, 0, Number(total)]);
            }
        }
    }
    return calls;
}

const labels = String.raw`record Label { string text; int count; }
    int main(int choose, int at) {
        var label = GetLabel(choose);
        var total = 0;
        foreach (var c in label.text) {
            if (c == 'e') { continue; }
            total += (int)c;
        }
        return total + CodePointAt(label.text, at) + Length(label.text) * 10 + label.count;
    }
    Label GetLabel(int n) {
        var s = if (n) { "A🌠e\u0301" } else { "\uD83C\uDF20e" };
        return Label(s, CodePointCount(s));
    }`;

function labelCalls() {
    const calls = [];
    for (const choose of [0, 1]) {
        const text = choose ? "A🌠e\u0301" : "🌠e";
        const points = Array.from(text, c => c.codePointAt(0));
        const base = points.reduce((sum, c) => c === 101 ? sum : sum + c, 0)
            + text.length * 10 + points.length;
        for (const at of [-1, points.length, 0, 1, 2, 3, max, points.length - 1]) {
            const args = [choose, at];
            calls.push(at < 0 || at >= points.length ? [args, 3, 0] : [args, 0, base + points[at]]);
        }
    }
    return calls;
}

function refuse(name, source, token) {
    const offset = source.lastIndexOf(token);
    if (offset < 0) throw new Error("Missing refusal token for " + name);
    return {name, source, offset};
}

export const edits = [
    {name: "conditional projection", source: selection, calls: [
        [[7, 0], 0, 7], [[-7, 2], 0, -3], [[min, -1], 1, 0]
    ]},
    refuse("incomplete sum", "int main(int x) { return x + ; }", ";"),
    {name: "division", source: "int main(int x, int y) { return x / y; }",
        calls: [[[7, 0], 2, 0], [[min, 1], 0, min]]},
    {name: "left shift", source: "int main(int n) { return 1 << n; }",
        calls: [[[4], 0, 16], [[32], 3, 0], [[-1], 3, 0]]},
    // Equal length, different operation. Reusing the previous result is wrong.
    {name: "right shift", source: "int main(int n) { return 1 >> n; }",
        calls: [[[4], 0, 0], [[0], 0, 1]]},
    refuse("unknown function", "int main() { return Missing(3); }", "Missing"),
    {name: "forward record helper and simultaneous swap", source: snapshot, calls: [
        [[-8, 3, 0], 0, -2], [[-9, 0, 0], 2, 0], [[-9, 0, 1], 0, -9],
        [[min, -1, 0], 1, 0], [[min, -1, 1], 0, min], [[max, 1, 1], 0, 1],
        [[max, 1, 0], 1, 0], [[1, 2, 0], 0, 3], [[1, 2, 1], 0, 2]
    ]},
    refuse("nominal record mismatch", `record Receipt { int amount; int count; }
    record Invoice { int amount; int count; }
    int Total(Receipt r) { return r.amount * r.count; }
    int main(int x) { return Total(Invoice(x, 2)); }`, "Total(Invoice"),
    {name: "nested exits and checked sums", source: nested, calls: nestedCalls()},
    refuse("immutable index", "int main(int n) { for(var i=0; i<n; i++){ i++; } return 0; }", "i++"),
    refuse("out of scope", "int main(int n) { if (n) {var v=2;} return v; }", "v;"),
    {name: "record text and scalar iteration", source: labels, calls: labelCalls()},
    refuse("UTF-16 location", 'int main(int n) { var s = "🌠e\u0301"; return Unknown(n); }', "Unknown"),
    refuse("after combined text", 'int main(int n) { var s = "🌠e\u0301"; return n + ; }', ";"),
    {name: "after refusals", source: selection, calls: [[[11, 0], 0, 11]]}
];
