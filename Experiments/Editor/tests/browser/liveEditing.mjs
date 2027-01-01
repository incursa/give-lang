// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import {watchDiagnostics} from './compilerDiagnostics.mjs';

// Use one URL for every edit. The worker must compile the supplied source.
const url = './no-prebuilt-answer.wasm';
const prefix = 'namespace Lesson;\r\nrecord Badge { string label; int weight; }\r\n' +
    'int Read(Badge x) { return CodePointCount(x.label) + x.weight; }\r\n' +
    'public int main(int n) {\r\n\tvar x = Badge("a🎸e\u0301", n);\r\n';
const badge = prefix + '  /*🎸*/ return Read(x);\r\n}';
const field = 'record Box {int value;} int main(int n){return Box(n).missing;}';
const loop = 'int main(int n){ var y=1; for(var i=0;i<n;i++){if(i==1){continue;}' +
    'if(i==4){break;}y+=i;}return y;}';
const walk = 'int Walk(int n,int a,int b) { if(n<=0){return a;} return Walk(n-1,b,a+b); }\n' +
    'int main(int n) { return Walk(n,0,1); }';
const scalar = 'int main(int n){var s="a🎸e\u0301";return CodePointAt(s,n);}';
const parcel = 'record Parcel { Place address; int cost; }\r\nrecord Place { string city; int code; }\r\n' +
    'Parcel Make(int n){ return Parcel(Place("🎸",n),1/0); }\r\n' +
    'int main(int n){\r\n\t/*🎸*/ return Make(n).address.code;\r\n}';

export async function exercise(backend, edits) {
    if (backend.mode !== 'self-hosted-compiler-wasm') throw new Error('Expected a source compiler.');
    const editor = document.createElement('textarea'), output = document.createElement('output');
    document.body.append(editor, output);
    const view = watchDiagnostics(editor, output);
    function edit(source) {
        editor.value = source;
        editor.dispatchEvent(new Event('input'));
        return {source, url};
    }
    async function value(source, input) {
        const result = await view.run(backend, edit(source), input);
        if (!result || output.textContent) throw new Error(output.textContent || 'No result for ' + source);
        return result.output;
    }
    async function failure(source, input) {
        const program = edit(source);
        editor.setSelectionRange(1, 2);
        if (await view.run(backend, program, input) !== null || !output.textContent || output.childElementCount)
            throw new Error('Expected a plain-text diagnostic for ' + source);
        return [output.textContent, editor.selectionStart, editor.selectionEnd];
    }
    try {
        const original = await view.compile(backend, edit(badge));
        if (!original) throw new Error(output.textContent || 'No initial program.');
        const locations = [];
        for (const source of [
            field, badge.replace('x.label', 'x.missing'),
            prefix + '  /*🎸*/ return x.missing;\r\n}',
            badge.replace('Read(x)', 'missing'), badge.slice(0, -1),
            loop.replace('return y;', 'return i;'), walk.replace('n-1', 'n+1'),
            parcel.replace('address.code', 'missing.code'), parcel.replace('.code;', '.missing;')
        ]) locations.push(await failure(source, 0n));

        // Abandon a refusal, then run a valid program before the old worker
        // can answer. A later input change must not reuse the preceding value.
        const pending = view.run(backend, edit(field), 0n);
        const repaired = await value(badge, 7n);
        if (await pending !== null || output.textContent) throw new Error('A discarded edit replaced the repair.');
        const earlier = view.run(backend, {url, source:badge}, 8n);
        const current = await view.run(backend, {url, source:badge}, 9n);
        if (await earlier !== null || !current || output.textContent) throw new Error('Unexpected input revision.');

        const values = [repaired, current.output, await value(loop, 6n), await value(walk, 6n),
            await value(scalar, 1n), await value(scalar, 3n)];
        const fault = await failure(scalar, 4n);
        values.push(await value(scalar, 2n));
        // The sibling fault becomes observable only when the edit selects cost.
        values.push(await value(parcel, 31n));
        const cost = await failure(parcel.replace('address.code', 'cost'), 31n);
        values.push(await value(parcel, -4n));
        const observed = [];
        for (const {source, inputs} of edits) {
            const program = edit(source);
            if (output.textContent) throw new Error('An input event left a stale diagnostic.');
            for (const input of inputs) {
                editor.setSelectionRange(0, editor.value.length);
                const result = await view.run(backend, program, BigInt(input));
                if (output.childElementCount) throw new Error('Expected a plain-text diagnostic.');
                observed.push([result?.output ?? null, output.textContent, editor.selectionStart, editor.selectionEnd]);
            }
        }
        values.push((await original(1n)).output);
        return {locations, values, fault, cost, observed};
    } finally {
        view.dispose();
        backend.dispose?.();
    }
}
