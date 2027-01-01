// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// Replay an actual split initializer through the inline debug adapter. The
// compiler reports a fallback position when a generated call has no source.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const os = require('node:os');
const {execFileSync} = require('node:child_process');
const {test} = require('node:test');
const {fixture, file} = require('./linkedFixture.cjs');
const {split} = require('./linkedBuildSamples.cjs');
const {hash} = require('../client/linkedLocations');
const {decode} = require('../client/giveOperations');

test('standalone recordings reject positions inside a character or a line break', async () => {
    const text = 'A📐\r\nB';
    const doc = {uri:file('Crates.gv'),version:1,lineCount:2,getText:()=>text,
        lineAt:i=>({text:text.split('\r\n')[i]}),positionAt:offset=>({line:0,character:offset})};
    const scalar = {function:'main',operation:'Const',slot:1,phase:'value',value:'5',iteration:-1,line:1,column:3};
    await assert.rejects(fixture().start(doc,{events:[scalar],truncated:false,failure:null}), /source position/);

    const method = 'Example.main', plan = hash('plan'), manifest = 'project';
    const run = {schema:'give.editor.run.v1',plan,success:true,truncated:false,
        events:[1,2].map(slot=>({method,slot,operation:'Const',phase:'settled'}))};
    const recording = span => {
        const map = {schema:'give.editor.sites.v1',source:hash(text),manifest:hash(manifest),plan,
            methods:[{method,slots:[span,[0,0]]}]};
        return decode(JSON.stringify(map)+'\n'+JSON.stringify(run)+'\n',doc,manifest);
    };
    const valid = recording([1,2]);
    assert.equal(valid.unmapped,1);
    assert.deepEqual(valid.events.map(e=>[e.line,e.column,e.endColumn]),[[1,2,4]]);
    for (const invalid of [[1,1],[2,1],[3,1],[4,1],[5,2]]) assert.equal(recording(invalid),null);
});

test('a generated continuation has an initializer, but no operation breakpoint', async t => {
    const cwd = fs.mkdtempSync(path.join(os.tmpdir(), 'Give generated '));
    t.after(() => fs.rmSync(cwd, {recursive:true,force:true}));
    const source = path.join(cwd, 'Crates.gv');
    const compiler = path.resolve(__dirname, '../../Library/bin/Release/net10.0/Monad.Library.dll');
    const read = dll => JSON.parse(execFileSync('dotnet', [dll,'project-build-trace',source], {cwd}));
    fs.writeFileSync(source + '.json', JSON.stringify({schema:'give.project.v3',source:'Crates.gv'}));
    const program = split().helper + 'private const int Base = CountCrates(5);\npublic int main() { return Base; }\n';
    const {start,begin,sessions,edits} = fixture();
    for (const input of [5,6]) {
        const text = program.replace('CountCrates(5)', 'CountCrates(' + input + ')').replaceAll('\n','\r\n');
        const lines = text.split('\r\n');
        const line = lines.findIndex(s => s.startsWith('private const')) + 1;
        const column = lines[line-1].indexOf('CountCrates') + 1;
        const doc = {uri:file(source), version:input, lineCount:lines.length,
            lineAt:i=>({text:lines[i]}), getText:()=>text};
        fs.writeFileSync(source,text);
        const trace = read(compiler);
        if (process.argv.includes('--published')) {
            const extension = process.env.GIVE_EDITOR_ROOT || path.join(__dirname,'../client');
            assert.deepEqual(read(path.resolve(extension,'server/tools/Monad.Library.dll')),trace);
        }
        assert(trace.success && !trace.truncated);
        const anchor = trace.events.findIndex(e => e.origin === 'initializer anchor');
        assert(anchor > 0);
        const event = trace.events[anchor];
        assert.deepEqual([event.line,event.column,event.value], [line,column,String(input + 128)]);
        await assert.rejects(start({...doc,getText:()=>text+' '}, trace), /different source/);
        const point = {source:{path:source},breakpoints:[{line,column}]};

        // A prefix ending at the generated call has no evaluated call site yet.
        await start(doc, {...trace,events:trace.events.slice(0,anchor+1),truncated:true});
        const prefix = sessions.at(-1);
        await begin(prefix);
        assert.equal((await prefix.send('setBreakpoints',point)).breakpoints[0].verified, false);
        await prefix.send('disconnect');

        await start(doc, trace);
        const replay = sessions.at(-1);
        await begin(replay);
        assert.equal((await replay.send('setBreakpoints',point)).breakpoints[0].verified, true);
        await replay.send('continue');
        const call = await replay.stack();
        assert.deepEqual([call.source.path,call.line,call.column], [source,line,column]);
        assert.match(call.name, /call\..*CountCrates$/);
        await replay.send('stepBack');
        const frame = await replay.stack(), values = await replay.vars();
        assert.deepEqual([frame.source,frame.line,frame.column], [undefined,0,0]);
        assert.equal(values.Source, 'Unmapped compiler operation');
        assert.equal(values['Initializer site'], 'Crates.gv:' + line + ':' + column);
        assert.equal(values.Value, String(input + 128));
        await replay.send('next');
        assert.deepEqual(await replay.stack(),call);
        edits.fire({document:doc,contentChanges:[{}]});
        assert.equal(replay.ended(),1);
    }
});
