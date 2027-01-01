// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// node Experiments/Editor/tests/giveReplay.cjs --arrays
// Real scalar recorder, inline adapter, simulated editor notifications.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const {spawnSync} = require('node:child_process');

const helpers = `namespace Example;
private record Series<T> { T[] values; }
private Series<T> Start<T>() { return Series<T>(T[]()); }
private Series<T> Push<T>(Series<T> xs, T value) {
    return Series<T>(Append(xs.values, value));
}
private T Read<T>(Series<T> xs, int n, T fallback) {
    return if (n < 0) { fallback } else { if (n < Count(xs.values)) { xs.values[n] } else { fallback } };
}
private Series<T> Change<T>(Series<T> xs, int n, T value) {
    return Series<T>(ReplaceAt(xs.values, n, value));
}
`;
const program = helpers + `private const Series<int> Saved = /*📦*/ Push<int>(Start<int>(), 7);
public int main(int i) {
    var xs = Push<int>(Saved, 8);
    var updated = Change<int>(xs, 0, 9);
    return Read<int>(updated, i, -1) * 10 + Read<int>(xs, i, -1);
}
`;

function position(text, token) {
    const lines = text.split('\n');
    const index = lines.findIndex(line => line.includes(token));
    assert(index >= 0, token);
    return {line:index + 1, column:lines[index].indexOf(token) + 1};
}

module.exports = async function arrays({root,recordSource,open,request,stop,frame,values,dispose,edit}) {
    const dir = fs.mkdtempSync(path.join(require('node:os').tmpdir(),'give-arrays-'));
    const file = path.join(dir,'Example.gv');
    const points = ['T[]()', 'Push<int>(Start', 'Append(', 'ReplaceAt(', 'xs.values[n]']
        .map(token => position(program,token));
    const hit = () => request('setBreakpoints',{source:{path:file},breakpoints:points}).breakpoints.map(b=>b.verified);
    const at = (event, point) => assert.deepEqual([event.line,event.column],[point.line,point.column]);
    const current = () => values(2)[0].value;
    try {
        fs.writeFileSync(file+'.json',JSON.stringify({schema:'give.project.v3',source:'Example.gv'}));
        fs.writeFileSync(file,program);
        const {source,recording} = recordSource(file,'0');
        const {events} = recording;
        // Only the 16-byte header prefix may appear, never the stored cells.
        const literal = events.filter(e=>e.operation==='Bytes');
        assert.equal(literal.length,1);
        assert.match(literal[0].value,/^48 bytes · hex 47495645434F4C31[0-9A-F]{16}…$/);
        at(literal[0],points[1]);
        assert.deepEqual(events.filter(e=>e.operation.startsWith('Column')).map(e=>[e.operation,e.value]),[
            ['ColumnAppend.int','52 bytes'],['ColumnSet.int','52 bytes'],
            ['ColumnCount.int','2'],['ColumnGet.int','9'],['ColumnCount.int','2'],['ColumnGet.int','7']
        ]);
        assert.equal(events.at(-1).value,'97');
        await open(recording,source);
        assert.deepEqual(hit(),[false,true,true,true,true]);
        stop('continue','breakpoint');
        at(frame(),points[1]);
        const preview = current();
        assert.equal(preview,literal[0].value);
        assert.equal(values(2)[0].variablesReference,0);
        assert.equal(values(1).find(v=>v.name==='Storage').value,'Plan constant');
        literal[0].value = 'mutated';
        stop('continue','breakpoint');
        at(frame(),points[2]);
        stop('continue','breakpoint');
        at(frame(),points[3]);
        assert.equal(current(),'52 bytes');
        // Copy and ColumnGet may share a position. Distinguish observations
        // by slot, even when both reads expand the same helper expression.
        const reads = [];
        for (const expected of ['9','7']) {
            stop('continue','breakpoint');
            if (frame().name.endsWith(' Copy')) stop('continue','breakpoint');
            at(frame(),points[4]);
            assert.match(frame().name,/ ColumnGet\.int$/);
            assert.equal(current(),expected);
            reads.push(frame());
        }
        assert.notEqual(reads[0].name,reads[1].name);
        stop('reverseContinue','breakpoint');
        if (frame().name.endsWith(' Copy')) stop('reverseContinue','breakpoint');
        assert.deepEqual(frame(),reads[0]);
        assert.equal(current(),'9');
        assert(!values(2).some(v=>v.name.endsWith(reads[1].name)));
        request('setBreakpoints',{source:{path:file},breakpoints:[points[1]]});
        stop('reverseContinue','breakpoint');
        assert.equal(current(),preview);
        edit(source);
        dispose();

        // Negative n skips even a bad update. At Count, only the get is dormant.
        const changeAtInput = program.replace('Change<int>(xs, 0, 9)','Change<int>(xs, i, 9)');
        for (const [index,active] of [['-1',false],['2',true]]) {
            fs.writeFileSync(file,active ? program : changeAtInput);
            const miss = recordSource(file,index);
            assert.equal(miss.recording.events.at(-1).value,'-11');
            await open(miss.recording,miss.source);
            assert.deepEqual(hit(),[false,active,active,active,false]);
            dispose();
        }

        fs.writeFileSync(file,changeAtInput);
        const write = recordSource(file,'2','Bounds');
        assert(!write.recording.events.some(e=>e.operation==='ColumnGet.int'));
        await open(write.recording,write.source);
        stop('continue','exception');
        at(frame(),points[3]);
        assert.match(frame().name,/ ColumnSet\.int$/);
        assert.equal(current(),'fault Bounds');
        dispose();

        // Bounds in a checked initializer prevents recording even for -1.
        fs.writeFileSync(file,program.replace('Push<int>(Start<int>(), 7)','Change<int>(Start<int>(), 0, 7)'));
        const bad = spawnSync(path.join(root,'give'),['trace',file,'-'],{cwd:root,input:'-1',encoding:'utf8'});
        assert.equal(bad.status,1,bad.stderr);
        assert.equal(bad.stdout,'');
        assert(bad.stderr.includes(`Example.gv(${points[1].line},${points[1].column}): error GV2015`),bad.stderr);
        assert.match(bad.stderr,/Invalid constant 'Saved' \(Bounds\)/);

        // After a repair and line shift, only the runtime fault is replayable.
        const tail = '\n' + program.replace(/return Read<int>.*;/,'return updated.values[^i];');
        fs.writeFileSync(file,tail);
        assert.equal(recordSource(file,'1').recording.events.at(-1).value,'8');
        const fault = recordSource(file,'0','Bounds');
        await open(fault.recording,fault.source);
        at(frame(),position(tail,'Push<int>(Start'));
        assert(!hit().some(Boolean));
        stop('continue','exception');
        at(frame(),position(tail,'updated.values[^i]'));
        assert.match(frame().name,/ ColumnGet\.int$/);
        assert.equal(current(),'fault Bounds');
        stop('stepBack','step');
        assert(!values(1).some(v=>v.name==='Run failed'));
        stop('next','exception');
        dispose();

        fs.writeFileSync(file,helpers + `private const Series<string> Labels = Push<string>(Start<string>(), "HIDDEN_CELL\\u0000🎸");
public int main() { return Count(Labels.values); }
`);
        const text = recordSource(file,'');
        assert.deepEqual(text.recording.events.map(e=>e.operation),['Bytes','ColumnCount.text']);
        assert.doesNotMatch(JSON.stringify(text.recording),/HIDDEN|48494444454E|🎸/i);
        await open(text.recording,text.source);
        assert.match(current(),/^64 bytes · hex 47495645434F4C31[0-9A-F]{16}…$/);
        assert.equal(values(2)[0].variablesReference,0);
        stop('next','step');
        assert.equal(current(),'1');
        dispose();
        console.log('PASS Give array recording, immutable updates, guards, bounds, stale source and reverse navigation');
    } finally {
        fs.rmSync(dir,{recursive:true,force:true});
    }
};
