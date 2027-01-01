// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const assert = require('node:assert/strict');
const path = require('node:path');
const { register } = require('../client/giveReplay');

async function test() {
    let factory, session, adapter, id = 0;
    const messages = [];
    const listeners = new Set();
    const listen = callback => {
        listeners.add(callback);
        return {dispose:() => listeners.delete(callback)};
    };
    const api = {
        EventEmitter:class {
            event = handler => { this.fire = handler; };
            dispose() {}
        },
        DebugAdapterInlineImplementation:class { constructor(a) { adapter = a; } },
        workspace:{isTrusted:true, getWorkspaceFolder(){}, onDidChangeTextDocument:listen, onDidCloseTextDocument:listen},
        debug:{
            registerDebugAdapterDescriptorFactory(type, f) { assert.equal(type, 'give-replay'); factory = f; },
            startDebugging(folder, configuration) {
                session = {configuration};
                factory.createDebugAdapterDescriptor(session);
                return true;
            }
        }
    };
    const capture = register(api, {subscriptions:[]});
    const doc = {version:1, uri:{fsPath:path.resolve('Case.gv')}, lineCount:4, lineAt:() => ({text:'αβ'})};
    if (process.argv.length === 4 && !process.argv.includes('--folds')) {
        const fs = require('node:fs');
        const lines = fs.readFileSync(process.argv[2],'utf8').split('\n');
        const source = {...doc,lineCount:lines.length,lineAt:i=>({text:lines[i]})};
        assert(await capture(source,JSON.parse(fs.readFileSync(process.argv[3],'utf8'))));
        adapter.onDidSendMessage(() => {});
        adapter.dispose();
    }
    const base = {function:'main', operation:'Const', value:'3', slot:1, phase:'value', line:1, column:2, iteration:-1};
    const event = extra => ({...base,...extra});
    const events = [base, event({line:2,slot:2,phase:'skipped',value:''}),
        event({line:3,function:'Step',iteration:0}), event({line:3,function:'Step',iteration:1,proven:true}),
        event({line:4,slot:4,phase:'fault',value:'overflow'})];
    const trace = {events,truncated:true,failure:'Overflow'};
    for (const invalid of [null, {...trace, events:[]}, {...trace, events:Array(4097).fill(base)},
        ...[{line:0},{column:0},{line:5},{column:4},{phase:'bad'},{slot:257},{iteration:2147483647},{value:2}]
            .map(x => ({...trace,events:[event(x)]}))])
        await assert.rejects(capture(doc,invalid));
    for (const operation of ['RecoverRecord', 'RecordError']) {
        assert(await capture(doc, {events:[event({value:'2 fields',fields:['bool true','bool false']}),
            event({operation, caught:'Contract'})],truncated:false,failure:null}));
        adapter.onDidSendMessage(() => {});
        adapter.dispose();
    }
    assert(await capture(doc,trace));
    assert.throws(() => factory.createDebugAdapterDescriptor(session));
    assert.deepEqual(Object.keys(session.configuration).sort(), ['capture','name','request','type']);
    adapter.onDidSendMessage(message => messages.push(message));
    function request(command, args = {}) {
        messages.length = 0;
        adapter.handleMessage({seq:++id,type:'request',command,arguments:args});
        assert.equal(messages[0].request_seq,id);
        assert.equal(messages[0].success,true,messages[0].message);
        return messages[0].body;
    }
    function stop(command, reason) {
        request(command);
        assert.equal(messages.at(-1).event,'stopped');
        assert.equal(messages.at(-1).body.reason, reason);
    }
    const frame = () => request('stackTrace').stackFrames[0];
    const values = variablesReference => request('variables',{variablesReference}).variables;
    assert(request('initialize',{linesStartAt1:false,columnsStartAt1:false}).supportsStepBack);
    request('launch');
    assert.equal(messages.at(-1).event,'initialized');
    const bp = request('setBreakpoints',{source:{path:doc.uri.fsPath},
        breakpoints:[{line:2},{line:4},{line:1,condition:'x'},{line:1},{line:2,column:1},{line:2,column:2}]});
    assert.deepEqual(bp.breakpoints.map(b=>b.verified),[true,false,false,false,true,false]);
    stop('configurationDone','entry');
    assert.match(messages.at(-1).body.description,/truncated/);
    assert.equal(frame().line,0);
    assert.equal(frame().column,1);
    assert.equal(values(2).length,1);
    stop('continue','breakpoint');
    assert.match(frame().name,/Step\[0\]/);
    assert.equal(values(2)[1].value,'skipped ');
    stop('next','breakpoint');
    assert.match(frame().name,/Step\[1\]/);
    assert.equal(values(1).at(-1).value,'Proven safe');
    stop('continue','exception');
    assert.equal(values(1).at(-1).value,'Overflow');
    stop('reverseContinue','breakpoint');
    stop('stepBack','breakpoint');
    assert.equal(values(2).length,3);
    assert(!values(1).some(v=>v.name==='Run failed'));
    stop('reverseContinue','step');
    assert.equal(frame().line,0);
    request('setBreakpoints',{source:{path:doc.uri.fsPath},breakpoints:[]});
    stop('continue','exception');
    request('continue');
    assert.equal(messages.at(-1).event,'terminated');
    assert.equal(listeners.size,0);
    assert.deepEqual(request('setBreakpoints',{source:{path:doc.uri.fsPath},breakpoints:[]}),{breakpoints:[]});
    adapter.dispose();
    assert(await capture(doc,{events:Array(4096).fill(base),truncated:false,failure:null}));
    adapter.onDidSendMessage(message => messages.push(message));
    request('initialize');
    request('launch');
    stop('configurationDone','entry');
    stop('continue','step');
    assert.equal(values(2).length,64);
    for (const callback of listeners) callback({document:doc,contentChanges:[{}]});
    assert.equal(messages.at(-1).event,'terminated');
    assert.equal(listeners.size,0);
    assert.deepEqual(request('setBreakpoints',{source:{path:doc.uri.fsPath},breakpoints:[]}),{breakpoints:[]});
    adapter.dispose();
    const fields = ['int 1','short -2','byte 255','bit 0','ushort 3','ulong 18446744073709551615','uint 5','char U+1F3B8'];
    const record = event({slot:2, operation:'Pack', value:'10 fields', fields});
    const caught = event({slot:3, operation:'Div', phase:'fault', value:'DivisionByZero', handledBy:'Recover'});
    const handler = event({slot:4, operation:'Recover', value:'42', caught:'DivisionByZero'});
    const handled = {events:[record,caught,handler], truncated:false, failure:null};
    for (const invalid of [
        {...record, fields:fields.concat('int 9')}, {...record, fields:fields.slice(1)},
        {...record, fields:[{}, ...fields.slice(1)]}, {...record, fields:['exposed', ...fields.slice(1)]},
        {...record, fields:['bit 2', ...fields.slice(1)]}, {...record, fields:['char U+D800', ...fields.slice(1)]},
        {...record, fields:['char U+110000', ...fields.slice(1)]}, {...record, value:'257 fields'}, {...caught, phase:'value'}, {...caught, handledBy:'user code'},
        {...handler, operation:'Add'}, {...handler, caught:'Other'}, event({value:'x'.repeat(121)})
    ]) await assert.rejects(capture(doc, {...handled, events:[invalid]}));

    async function open(recording, source = doc) {
        assert(await capture(source, recording));
        adapter.onDidSendMessage(message => messages.push(message));
        request('initialize');
        request('launch');
        stop('configurationDone','entry');
    }
    if (process.argv.includes('--folds'))
        return await require('./foldReplay.cjs')({open,request,stop,frame,values,dispose:()=>adapter.dispose()});
    // Line constants have no expandable contents. Count-only recordings,
    // including the original singular spelling, still replay unchanged.
    const sequence = value => event({operation:'Lines',value});
    for (const value of ['1 lines','3 lines','0 lines · 0 encoded bytes','1 line · 4 encoded bytes',
        '65536 lines · 1048576 encoded bytes']) {
        await open({...handled,events:[sequence(value)]});
        assert.equal(values(2)[0].value,value);
        assert.equal(values(2)[0].variablesReference,0);
        assert.equal(values(1).find(v=>v.name==='Storage').value,'Plan constant');
        adapter.dispose();
    }
    for (const value of ['65537 lines','01 lines','0 lines · 1 encoded bytes','1 line · 3 encoded bytes',
        '2 lines · 7 encoded bytes','3 lines · 1048577 encoded bytes','3 lines · raw','3 lines\nraw'])
        await assert.rejects(capture(doc,{...handled,events:[sequence(value)]}));

    const legacyBytes = event({operation:'Bytes',value:'18 bytes'});
    const oldRecord = 'G'.repeat(191) + ' (1 fields)';
    const longName = 'A'.repeat(27) + '💡' + 'B'.repeat(158) + 'End';
    const oldText = event({operation:'Text',value:'a\u0000\u202e\n\uD800hidden'});
    for (const poison of [
        event({operation:'bad\nname'}), event({function:'bad\u2066name'}),
        event({operation:'PublishRecord',value:'X'.repeat(201) + ' (1 fields)'}),
        {...legacyBytes,value:'18 bytes · hex ' + 'FF'.repeat(18)},
        {...legacyBytes,value:'1 bytes · hex 00FF'},
        {...legacyBytes,value:'18 bytes · hex ' + 'FF'.repeat(16)},
        {...legacyBytes,value:'1 bytes · hex 00…'}, {...legacyBytes,phase:'fault',value:'hidden'}
    ]) await assert.rejects(capture(doc,{...handled,events:[poison]}));
    await open({...handled,events:[{...legacyBytes, phase:'skipped',value:'hidden'}]});
    assert.equal(values(2)[0].value,'skipped ');
    adapter.dispose();
    await open({...handled,events:[legacyBytes,oldText,event({operation:'PublishRecord',value:oldRecord}),
        event({function:longName,operation:longName,iteration:2147483646,slot:256})]});
    assert.equal(values(2)[0].value,'18 bytes');
    stop('next','step');
    assert.equal(values(2)[0].value,'11 UTF-16 units (unsafe text hidden)');
    stop('next','step');
    assert.equal(values(2)[0].value.length,120);
    assert(values(2)[0].value.endsWith(' (1 fields)'));
    stop('next','step');
    assert.match(frame().name,/End\[2147483646\] #256 A/);
    assert(values(2)[0].name.length <= 120);
    assert.doesNotMatch(values(2)[0].name,/[\uD800-\uDFFF]/u);
    adapter.dispose();

    await open({...handled,events:[{...record,iteration:65536,value:'256 fields'}]});
    adapter.dispose();
    await open(handled);
    const ref = values(1).find(v => v.name === 'Value').variablesReference;
    assert(ref > 2);
    assert.deepEqual(values(ref).map(v => v.value), [...fields, '2 more fields']);
    assert.equal(values(ref)[0].name,'[0]');
    assert.equal(values(2)[0].variablesReference,ref);
    assert.deepEqual(values(ref + 1),[]);
    stop('next','step');
    assert.equal(values(1).find(v => v.name === 'Handled by').value,'Recover');
    assert.match(values(2)[0].value,/handled by Recover/);
    stop('next','step');
    assert.equal(values(1).find(v => v.name === 'Caught').value,'DivisionByZero');
    assert(!values(1).some(v => v.name === 'Run failed'));
    stop('reverseContinue','step');
    assert.equal(frame().name,'main #2 Pack');
    stop('continue','step');
    assert.equal(frame().name,'main #4 Recover');
    adapter.dispose();

    const rethrow = {...handler, phase:'fault', value:'Overflow'};
    await open({...handled, events:[base,caught,rethrow], failure:'Overflow'});
    stop('continue','exception');
    assert.equal(values(1).find(v => v.name === 'Escaping failure').value,'Overflow');
    assert.equal(values(1).find(v => v.name === 'Caught').value,'DivisionByZero');
    adapter.dispose();
    await open({...handled, events:[base,{...caught, line:2, handledBy:'Attempt'},handler]});
    request('setBreakpoints',{source:{path:doc.uri.fsPath},breakpoints:[{line:2}]});
    stop('continue','breakpoint');
    assert.equal(values(1).find(v => v.name === 'Handled by').value,'Attempt');
    adapter.dispose();
    console.log('PASS Give offline replay, breakpoints, reverse steps, record fields, handled and escaping faults, truncation, limits and source edits');

    // node Experiments/Editor/tests/giveReplay.cjs --arrays
    // node Experiments/Editor/tests/giveReplay.cjs --lines
    // node Experiments/Editor/tests/giveReplay.cjs --constants
    // Opt in to the checkout compiler and recorder. The ordinary mock suite
    // still runs without an SDK, extension host or installed editor.
    const compilation = process.argv.includes('--compiler');
    const builder = process.argv.includes('--builders');
    const lineTests = process.argv.includes('--lines');
    const arrays = process.argv.includes('--arrays');
    if (!compilation && !builder && !lineTests && !arrays && !process.argv.includes('--constants')) return;
    const fs = require('node:fs');
    const {execFileSync,spawnSync} = require('node:child_process');
    const root = path.resolve(__dirname, '../../..');
    function recordSource(file, input, failure = null) {
        const lines = fs.readFileSync(file, 'utf8').split(/\r?\n/);
        const source = {...doc, uri:{fsPath:file}, lineCount:lines.length, lineAt:i=>({text:lines[i]})};
        const json = execFileSync(path.join(root,'give'), ['trace',file,'-'], {cwd:root, input, encoding:'utf8'});
        const recording = JSON.parse(json);
        assert.equal(recording.failure, failure);
        assert.equal(recording.truncated, false);
        assert(recording.events.every(e => e.value.length <= 120));
        return {source, lines, recording};
    }
    if (compilation || arrays) return (compilation ? require('./buildReplay.cjs') : require('./arrayReplay.cjs'))({
        root, recordSource, open, request, stop, frame, values, dispose:() => adapter.dispose(),
        edit(source) {
            source.version++;
            for (const callback of listeners) callback({document:source,contentChanges:[{}]});
            assert.equal(messages.at(-1).event,'terminated');
            assert.equal(listeners.size,0);
        }
    });
    if (lineTests) {
        const roster = recordSource(path.join(root,'examples/text/Roster.gv'),'  Ana\r\nJo \nSam\n');
        const {events} = roster.recording;
        const summary = '3 lines · 21 encoded bytes';
        const first = events[0];
        assert.deepEqual([first.operation,first.line,first.column,first.value],['Lines',8,31,summary]);
        // Clean(replies) runs once. No replay of Clean's folded invocation.
        assert.deepEqual(events.map(e=>e.operation),
            ['Lines','Parameter','SplitLines','TrimLines','NonEmpty','AppendLines','Distinct','JoinLines']);
        assert.equal(JSON.parse(events.at(-1).value.split(' · ')[1]),'Jo\nAna\nÉva\nSam');
        await open(roster.recording,roster.source);
        first.value = 'changed';
        assert.equal(values(2)[0].value,summary);
        assert.equal(values(2)[0].variablesReference,0);
        assert.deepEqual([frame().line,frame().column],[8,31]);
        adapter.dispose();

        const dir = fs.mkdtempSync(path.join(require('node:os').tmpdir(),'give-lines-replay-'));
        try {
            const file = path.join(dir,'Invite.gv');
            fs.writeFileSync(file+'.json',JSON.stringify({schema:'give.project.v3',source:'Invite.gv'}));
            fs.writeFileSync(file,`namespace Invite;
private lines Build() { return SplitLines("testMarker\\r\\n\\u0000\\u202E\\n🎸e\\u0301\\n"); }
private const lines Names = Build();
private const lines Alias = Names;
public int main(int n) {
    if(n==0) {return 0;}
    var chosen = if(n==1){ Alias }else{ Names };
    return Count(chosen) + Count(Alias);
}
`);
            for (const [input,expected] of [['0',[]],['1',[4,4]],['2',[3,4]]]) {
                const {source,recording} = recordSource(file,input);
                const seen = recording.events.filter(e=>e.operation==='Lines');
                assert.deepEqual(seen.map(e=>e.line),expected);
                assert(seen.every(e=>e.value==='4 lines · 37 encoded bytes' && e.fields==null));
                assert(!recording.events.some(e=>e.operation==='SplitLines'||e.line===2));
                assert.doesNotMatch(JSON.stringify(recording),/testMarker|🎸|\u202E/);
                assert.equal(recording.events.at(-1).value,input==='0'?'0':'8');
                await open(recording,source);
                const breaks = request('setBreakpoints',{source:{path:file},breakpoints:[{line:2},{line:3},{line:4}]});
                assert.deepEqual(breaks.breakpoints.map(b=>b.verified),[false,input==='2',input!=='0']);
                if (input==='1') {
                    stop('continue','breakpoint');
                    const alias = frame();
                    stop('continue','breakpoint');
                    assert.notEqual(frame().name,alias.name);
                    stop('reverseContinue','breakpoint');
                    assert.deepEqual(frame(),alias);
                }
                adapter.dispose();
            }
            fs.writeFileSync(file,`namespace Invite;
private const lines None = NonEmpty(SplitLines(""));
private const lines One = SplitLines("");
public int main() { return Count(None) + Count(One); }`);
            assert.deepEqual(recordSource(file,'').recording.events.filter(e=>e.operation==='Lines').map(e=>e.value),
                ['0 lines · 0 encoded bytes','1 line · 4 encoded bytes']);
            const boundary = `namespace Invite;
private lines Make(){var s=SplitLines("🎸é123456"); for(var i=0;i<16;i++){s=AppendLines(s,s);} return s;}
private const lines Saved=Make();
public int main(){return Count(Saved);}`;
            fs.writeFileSync(file,boundary);
            const limit = recordSource(file,'').recording;
            assert.deepEqual(limit.events.map(e=>e.value),['65536 lines · 1048576 encoded bytes','65536']);
            for (const [bad,code] of [[boundary.replace('123456','1234567'),'GV2024'],
                [boundary.replace('🎸é123456','').replace('<16','<17'),'GV2015']]) {
                fs.writeFileSync(file,bad);
                const result = spawnSync(path.join(root,'give'),['trace',file,'-'],{cwd:root,input:'',encoding:'utf8'});
                assert.equal(result.status,1,result.stderr);
                assert.equal(result.stdout,'');
                assert(result.stderr.includes('Invite.gv(3,27): error '+code),result.stderr);
            }
        } finally {
            fs.rmSync(dir,{recursive:true,force:true});
        }
        console.log('PASS Roster replay, line counts and encoded lengths, aliases, dormant arms and limits');
        return;
    }
    if (builder) {
        const dir = fs.mkdtempSync(path.join(require('node:os').tmpdir(),'give-build-replay-'));
        try {
            const probe = path.join(dir,'Alphabet.gv');
            const schema = file => fs.writeFileSync(file+'.json',
                JSON.stringify({schema:'give.project.v3',source:path.basename(file)}));
            schema(probe);
            fs.writeFileSync(probe,require('./builtAlphabet.cjs')());
            const {lines,recording,source} = recordSource(probe,'8');
            const line = lines.findIndex(s=>s.includes('const bytes Letters')) + 1;
            const column = lines[line-1].indexOf('BuildLetters()') + 1;
            const use = lines[line-1].indexOf('Letters[n]') + 1;
            const preview = '26 bytes · hex 0A0B0C0D0E0F10110112130114150016…';
            assert(recording.events.every(e=>e.line===line && e.iteration===-1 && e.function==='main'));
            assert.deepEqual(recording.events.map(e=>e.operation),['Bytes','Parameter','Const','Slice','Const','ByteAt']);
            assert.equal(recording.events[0].value,preview);
            assert.equal(recording.events.at(-1).column,use);
            assert.equal(recording.events.at(-1).value,'1'); // I aliases 1.
            await open(recording,source);
            const first = frame();
            assert.deepEqual([first.line,first.column],[line,column]);
            const hits = request('setBreakpoints',{source:{path:probe},breakpoints:[
                {line,column},{line,column:use},{line:lines.findIndex(s=>s.includes('private bytes BuildLetters'))+1}
            ]});
            assert.deepEqual(hits.breakpoints.map(b=>b.verified),[true,true,false]);
            stop('continue','breakpoint');
            assert.equal(frame().column,use);
            stop('reverseContinue','breakpoint');
            assert.deepEqual(frame(),first);
            assert.deepEqual(values(2).map(v=>v.value),[preview]);
            adapter.dispose();

            const guarded = path.join(dir,'Digits.gv');
            schema(guarded);
            fs.writeFileSync(guarded,lines.join('\n').replace('return Letters[n];',
                'return if (n < 0) { 42 } else { Letters[n] };'));
            const hidden = recordSource(guarded,'-1').recording.events;
            assert.equal(hidden.at(-1).value,'42');
            assert(hidden.every(e=>e.line===line && e.column!==column && e.operation!=='Bytes'));

            const file = path.join(dir,'Projection.gv');
            fs.writeFileSync(file+'.json',JSON.stringify({schema:'give.project.v3',source:'Projection.gv'}));
            const tier = `namespace Shop;
private record Tier { int minimum; int cents; requires ValidTier; }
private bool ValidTier(int minimum, int cents) { return minimum > 0 && cents >= 0; }
private int Discounted(int price, int steps) {
    var amount = price;
    for (var i = 0; i < steps; i++) { amount = amount - 5; }
    return if (price == 0) { 1 / price } else { amount };
}
private Tier BuildTier() { return Tier(10, Discounted(125, 3)); }
`;
            fs.writeFileSync(file,tier+`private const Tier Bulk = BuildTier();
public int main(int n) {
    if (n == 0) { return 1; }
    return Bulk.cents * n + Bulk.minimum;
}
`);
            const active = recordSource(file,'2');
            const init = {line:10,column:27};
            const events = active.recording.events;
            assert(events.every(e=>e.line>=init.line && e.function==='main' && e.iteration===-1));
            assert.deepEqual(events.filter(e=>e.line===init.line).map(e=>[e.operation,e.column,e.value]),
                [['Const',init.column,'110'],['Const',init.column,'10']]);
            assert.equal(events.at(-1).value,'230');
            await open(active.recording,active.source);
            const point = {source:{path:file},breakpoints:[init,{line:6},{line:9}]};
            assert.deepEqual(request('setBreakpoints',point).breakpoints.map(b=>b.verified),[true,false,false]);
            stop('continue','breakpoint');
            const cents = frame();
            assert.equal(values(2)[0].value,'110');
            stop('continue','breakpoint');
            assert.notEqual(frame().name,cents.name);
            assert.equal(values(2)[0].value,'10');
            stop('reverseContinue','breakpoint');
            assert.deepEqual(frame(),cents);
            assert.equal(values(2)[0].value,'110');
            adapter.dispose();
            const dormant = recordSource(file,'0');
            assert.equal(dormant.recording.events.at(-1).value,'1');
            assert(dormant.recording.events.every(e=>e.line>init.line && !['Mul','Add'].includes(e.operation)));
            await open(dormant.recording,dormant.source);
            assert(request('setBreakpoints',point).breakpoints.every(b=>!b.verified));
            adapter.dispose();

            // Both initializers are checked before main, even for input 0.
            // The second column includes an astral scalar and is in UTF-16.
            const pair = 'private const Tier Bulk = BuildTier(); /*💡*/ private const Tier Sale = ';
            function twoTiers(price) {
                return tier + pair + `Tier(20, Discounted(${price}, 3));
public int main(int n) {
    if (n == 0) { return 1; }
    return Bulk.cents + Sale.minimum + Bulk.minimum + Sale.cents + 1 / (n - 1);
}
`;
            }
            for (const [command,price,failure] of [
                ['run',4,'Contract'], ['trace',4,'Contract'], ['trace',0,'DivisionByZero']
            ]) {
                fs.writeFileSync(file,twoTiers(price));
                const result = spawnSync(path.join(root,'give'),[command,file,'-'],
                    {cwd:root,input:'0',encoding:'utf8'});
                assert.equal(result.status,1,result.stderr);
                assert.equal(result.stdout,'');
                assert(result.stderr.includes(`Projection.gv(10,${pair.length+1}): error GV2015`),result.stderr);
                assert(result.stderr.includes(`Invalid constant 'Sale' (${failure})`),result.stderr);
            }

            // Repair the builder and move the declarations down a line.
            // A genuine run-time division fault must now remain replayable.
            fs.writeFileSync(file,'// moved\n'+twoTiers(75));
            const inactive = recordSource(file,'0').recording.events;
            assert.equal(inactive.at(-1).value,'1');
            assert(inactive.every(e=>e.line>11 && e.phase==='value'));
            const fixed = recordSource(file,'1','DivisionByZero');
            const sale = {line:11,column:pair.length+1};
            const observed = fixed.recording.events;
            assert(observed.every(e=>e.line>=11 && e.iteration===-1 && e.function==='main'));
            assert.deepEqual(observed.filter(e=>e.line===11).map(e=>[e.column,e.value]),
                [[init.column,'110'],[sale.column,'20'],[init.column,'10'],[sale.column,'60']]);
            await open(fixed.recording,fixed.source);
            const breaks = request('setBreakpoints',{source:{path:file},breakpoints:[init,sale]});
            assert.deepEqual(breaks.breakpoints.map(b=>b.verified),[false,true]);
            for (const expected of ['20','60']) {
                stop('continue','breakpoint');
                assert.deepEqual([frame().line,frame().column,values(2)[0].value],[sale.line,sale.column,expected]);
            }
            stop('continue','exception');
            assert.match(frame().name,/ Div$/);
            assert.equal(frame().line,14);
            stop('reverseContinue','breakpoint');
            assert.equal(values(2)[0].value,'60');
            assert(!values(2).some(v=>v.value.includes('DivisionByZero')));
            adapter.dispose();

            const launch = api.debug.startDebugging;
            api.debug.startDebugging = (...args) => { fixed.source.version++; return launch(...args); };
            try {
                await assert.rejects(capture(fixed.source,fixed.recording),/new recording/);
                assert.throws(()=>factory.createDebugAdapterDescriptor(session),/new recording/);
            } finally {
                api.debug.startDebugging = launch;
            }
        } finally {
            fs.rmSync(dir,{recursive:true,force:true});
        }
        console.log('PASS folded Digits, record projections, build vs runtime faults, dormant arms and stale replay');
        return;
    }
    const hex = recordSource(path.join(root,'examples/text/HexDigit.gv'), '42');
    const digits = hex.recording.events.filter(e => e.operation === 'Bytes');
    assert.equal(digits.length, 2);
    const line = hex.lines.findIndex(s => s.includes('const bytes Digits')) + 1;
    const column = hex.lines[line - 1].indexOf('Utf8(') + 1;
    const expected = '16 bytes · hex 30313233343536373839616263646566';
    for (const e of digits) assert.deepEqual([e.line,e.column,e.value], [line,column,expected]);
    await open(hex.recording, hex.source);
    const source = {path:hex.source.uri.fsPath};
    const exact = {line,column};
    const bpResult = request('setBreakpoints',{source, breakpoints:[exact, {line,column:column+1}]});
    assert.deepEqual(bpResult.breakpoints[0], {verified:true,...exact});
    assert.equal(bpResult.breakpoints[1].verified,false);
    // Changing the caller's recording cannot rewrite a pending stop.
    digits[0].value = 'changed';
    digits[0].line = 1;
    hex.recording.events.length = 0;
    function checkStop(e) {
        const top = frame();
        assert.equal(top.source.path,source.path);
        assert.deepEqual([top.line,top.column,top.name], [line,column,'main #' + e.slot + ' Bytes']);
        const current = values(1);
        const value = current.find(v => v.name === 'Value');
        assert.equal(value.value,expected);
        assert.deepEqual(value.presentationHint.attributes,['readOnly']);
        assert.equal(current.find(v => v.name === 'Storage').value, 'Plan constant');
    }
    stop('continue','breakpoint');
    checkStop(digits[0]);
    stop('continue','breakpoint');
    checkStop(digits[1]);
    stop('stepBack','step');
    assert.equal(values(2).filter(v => v.value === expected).length,1);
    stop('reverseContinue','breakpoint');
    checkStop(digits[0]);
    stop('stepBack','step');
    assert(!values(2).some(v => v.value === expected));
    stop('continue','breakpoint');
    checkStop(digits[0]);
    adapter.dispose();

    const dir = fs.mkdtempSync(path.join(require('node:os').tmpdir(), 'give-replay-'));
    try {
        const file = path.join(dir,'Constants.gv');
        fs.writeFileSync(file + '.json', JSON.stringify({schema:'give.project.v3',source:'Constants.gv'}));
        fs.writeFileSync(file, `namespace Constants;
private const bytes Table = Unhex("${'00ff'.repeat(32768)}");
private const bytes Dormant = Utf8("never recorded");
private const string Edge = "12345678901234💡${'X'.repeat(1024)}";
private const string Escaped = "\\u0000\\n\\t\\u202e\\u0001";
private const string Pair = "1234567890123💡${'X'.repeat(1024)}";
public int main(int n) {
    if (n == 0) { return ByteCount(Dormant) + 1 / n; }
    return ByteCount(Table) + Length(Edge) + Length(Escaped) + Length(Pair) + ByteCount(Utf8("input"));
}
`);
        const {source,recording} = recordSource(file,'1');
        const {events} = recording;
        assert(!events.some(e => e.line === 3 || e.operation === 'Div'));
        assert.equal(events.find(e => e.operation === 'Bytes').value, '65536 bytes · hex ' + '00FF'.repeat(8) + '…');
        assert.equal(events.find(e => e.operation === 'Utf8').value,'5 bytes');
        assert.equal(events.find(e => e.line === 4).value,'1040 UTF-16 units · "12345678901234"…');
        const escaped = events.find(e => e.line === 5).value;
        assert.doesNotMatch(escaped,/[\x00-\x1f\u202e]/);
        assert.equal(JSON.parse(escaped.split(' · ')[1]),'\0\n\t\u202e\x01');
        const pair = events.find(e => e.line === 6).value;
        assert(pair.endsWith('…'));
        assert.equal(JSON.parse(pair.split(' · ')[1].slice(0,-1)),'1234567890123💡');
        assert.equal(events.at(-1).value, '67625');
        await open(recording,source);
        const breaks = request('setBreakpoints',{source:{path:file},breakpoints:[{line:2},{line:3},{line:5}]});
        assert.deepEqual(breaks.breakpoints.map(b=>b.verified),[true,false,true]);
        stop('continue','breakpoint');
        assert.equal(frame().line,2);
        stop('continue','breakpoint');
        assert.equal(values(2)[0].value,escaped);
        stop('reverseContinue','breakpoint');
        assert.equal(frame().line,2);
        adapter.dispose();

        // The decoder, cuts and helper inside a folded initializer have
        // no runtime events. Each expanded use maps to that initializer.
        fs.writeFileSync(file, `namespace Constants;
private const bytes Raw = Unhex("30313233343536373839616263646566DEADBEEF");
private const bytes Other = Utf8("SHOULD_STAY_DORMANT");
private const bytes Token = Build(Raw);
private const int Size = ByteCount(Build(Raw));
private const string Label = DecodeUtf8(Retain(Slice(Token,0,16)));
private bytes Build(bytes data) { return ConcatBytes(Retain(Slice(data,0,16)),Utf8("_SECRET_SUFFIX_")); }
private int Read(bytes data,int i) { return ByteCount(data)+ByteAt(data,i); }
private int Both(int i) { return Read(Token,i) + Read(Token, i + 1); }
public int main(int n) {
    if (n == 0) { return ByteCount(Other) + 1 / n; }
    return Both(n) + ByteCount(Raw) + Size + Length(Label);
}
`);
        const composed = recordSource(file,'1');
        const actual = composed.recording.events;
        assert.equal(actual.at(-1).value,'228');
        assert(!actual.some(e => [3,7].includes(e.line) || e.phase === 'fault'));
        assert.deepEqual(actual.filter(e=>e.line <= 6).map(e=>[e.line,e.column,e.operation]),[
            [4,29,'Bytes'],[4,29,'Bytes'],[2,27,'Bytes'],[5,26,'Const'],[6,30,'Text']
        ]);
        assert.doesNotMatch(JSON.stringify(actual),/DEADBEEF|SECRET|DORMANT|5F534543|53484F55/);
        await open(composed.recording,composed.source);
        const hits = request('setBreakpoints',{source:{path:file},breakpoints:[{line:4,column:29},{line:3},{line:7}]});
        assert.deepEqual(hits.breakpoints.map(b=>b.verified),[true,false,false]);
        stop('continue','breakpoint');
        const first = frame();
        stop('continue','breakpoint');
        assert.notEqual(frame().name, first.name);
        stop('reverseContinue','breakpoint');
        assert.deepEqual(frame(),first);
        adapter.dispose();
        const other = recordSource(file,'0','DivisionByZero').recording.events;
        assert.deepEqual(other.filter(e=>e.operation==='Bytes').map(e=>e.line),[3]);
        assert(!other.some(e=>[2,4,5,6,7,8,9].includes(e.line)));

        fs.writeFileSync(file, `namespace Constants;
private const string Unsafe = "abc\\u202e\\u0000\\n123456789SECRET_TAIL";
public string main(int n) { return if (n == 1) { Unsafe } else { CodePoint(-1) }; }
`);
        const aliases = recordSource(file,'1').recording.events;
        assert.equal(aliases.at(-1).operation,'Select');
        assert.equal(aliases.at(-1).value,aliases.find(e=>e.operation==='Text').value);
        for (const e of aliases) assert.doesNotMatch(e.value,/[\u202e\x00\n]|SECRET_TAIL/);

        const name = 'G'.repeat(186) + 'Final';
        fs.writeFileSync(file, `namespace Constants;
public record ${name} { int value; }
public ${name} main(int n) { return ${name}(n); }
`);
        const summary = recordSource(file,'42').recording.events.at(-1);
        assert.equal(summary.operation,'PublishRecord');
        assert.match(summary.value,/…G+Final \(1 fields\)$/);
    } finally {
        fs.rmSync(dir,{recursive:true,force:true});
    }
    console.log('PASS Give CLI recordings, folded bytes and text, dormant branch, initializer positions and rewind');
}

async function host(api, until) {
    const file = path.resolve(__dirname,'../../../examples/unified/Bill.gv');
    const doc = await api.workspace.openTextDocument(api.Uri.file(file));
    await api.window.showTextDocument(doc);
    const pos = doc.positionAt(doc.getText().indexOf('Cost('));
    await until(async () => (await api.commands.executeCommand('vscode.executeHoverProvider',doc.uri,pos))
        .some(h=>h.contents.some(c=>/Give.*long.*Cost/.test(c.value ?? c))));
    let session;
    const stops = [];
    const tracker = api.debug.registerDebugAdapterTrackerFactory('give-replay', {
        createDebugAdapterTracker(s) {
            session = s;
            return {onDidSendMessage(m) { if (m.event === 'stopped') stops.push(m.body); }};
        }
    });
    const bp = new api.SourceBreakpoint(new api.Location(doc.uri,new api.Position(6,0)));
    api.debug.addBreakpoints([bp]);
    try {
        assert(await api.commands.executeCommand('monadsharp.replayGive',{input:'12'}));
        await until(()=>stops.length===1);
        const thread = {threadId:1};
        const stack = async () => (await session.customRequest('stackTrace',thread)).stackFrames[0];
        assert.equal((await stack()).line,1);
        await session.customRequest('continue',thread);
        await until(()=>stops.length===2);
        assert.equal(stops[1].reason,'breakpoint');
        assert.equal((await stack()).line,7);
        await session.customRequest('stepBack',thread);
        await until(()=>stops.length===3);
        assert.equal((await stack()).line,2);
        for (const n of [4,5]) {
            await session.customRequest('next',thread);
            await until(()=>stops.length===n);
        }
        const {scopes} = await session.customRequest('scopes',{frameId:1});
        const {variables} = await session.customRequest('variables',{variablesReference:scopes[0].variablesReference});
        assert.equal(variables.find(v=>v.name==='Value').value,'3000');
        assert.equal(variables.find(v=>v.name==='Check').value,'Proven safe');
        console.log('PASS VS Code replay of Bill.gv · breakpoint, reverse and value 3000');
    } finally {
        if (session) await api.debug.stopDebugging(session);
        api.debug.removeBreakpoints([bp]);
        tracker.dispose();
    }
}

if (require.main === module) test().catch(e=>{ console.error(e); process.exitCode=1; });
module.exports = {host};
