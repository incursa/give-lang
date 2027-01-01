// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// Run from the repository root after a Release build of Experiments/Library.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { pathToFileURL } = require('node:url');
const { execFileSync, spawnSync } = require('node:child_process');

fs.mkdirSync('tmp',{recursive:true});
const dir = fs.mkdtempSync('tmp/plan-viewer-');
const cli = 'Experiments/Library/bin/Release/net10.0/Monad.Library.dll';
const compiler = (...args) => execFileSync('dotnet',[cli,...args],{encoding:'utf8'});
const build = path.join(__dirname,'build.py');

function args(name, data, trace) {
    const input = path.join(dir,name+'.json');
    fs.writeFileSync(input,JSON.stringify(data));
    const command = [build,input,'-o',path.join(dir,name+'.html')];
    if (trace) {
        const file = path.join(dir,name+'-trace.json');
        fs.writeFileSync(file,JSON.stringify(trace));
        command.push('--trace',file);
    }
    return command;
}

function page(name, data, trace) {
    execFileSync('python3',args(name,data,trace));
    return pathToFileURL(path.join(dir,name+'.html')).href;
}
function rejects(data, mutate, trace) {
    const [copy,recording] = structuredClone([data,trace]);
    mutate(copy,recording);
    const output = path.join(dir,'bad.html');
    const proc = spawnSync('python3',args('bad',copy,recording),{encoding:'utf8'});
    assert.equal(proc.status,2,proc.stderr);
    assert(!fs.existsSync(output));
}

// Reconstruct an inspection from the original plan and v1/v2 API sidecar.
// This also exercises envelopes without source digests or owned stream methods.
function fixture(name, base, stream) {
    const project = base + '.msproj.json';
    const planText = compiler('plan',project).replace(/\r\n/g,'\n').trimEnd();
    const document = JSON.parse(planText);
    const output = path.join(dir,name);
    compiler('build',project,output,...(stream ? ['--stream',stream] : []));
    const api = JSON.parse(fs.readFileSync(path.join(output,'api.json'),'utf8'));
    const sources = JSON.parse(fs.readFileSync(project,'utf8')).sources.map(file => ({
        path:file,text:fs.readFileSync(path.join(path.dirname(project),file),'utf8')
    }));
    const exports = api.exports.map(({name,cpu,stream,graph}) => ({name,cpu,stream,
        slots:graph.nodes.map(({id,location,callSites}) => ({id,location,callSites}))}));
    const envelope = {schema:'monad.inspect.v1',document,sources,exports};
    const inspect = JSON.parse(compiler('inspect',project,...(stream ? ['--stream',stream] : [])));
    // Compare all original fields with the reconstructed envelope. CIL
    // annotations belong only to inspection and get independent checks below.
    const hashed = sources.map(s => ({...s,sha256:require('node:crypto')
        .createHash('sha256').update(s.text).digest('hex')}));
    const planSha256 = require('node:crypto').createHash('sha256').update(planText).digest('hex');
    const legacy = structuredClone(inspect);
    for (const e of legacy.exports) {
        assert(e.cil);
        delete e.cil;
    }
    assert.deepEqual(legacy,{...envelope,sources:hashed,planSha256});
    page(name+'-inspect',inspect);
    return envelope;
}

// Synthetic events for repeatable edge cases, including ties and a second page.
function traceCases() {
    const inspect = JSON.parse(fs.readFileSync(path.join(dir,'stream-inspect.json'),'utf8'));
    const {name,stream} = inspect.exports[0];
    const events = [];
    for (let ordinal=0;ordinal<9;ordinal++) {
        function event(stage,phase) {
            const input = stage === 'input';
            events.push({sequence:events.length+1,ordinal,stage,phase,slot:input?1:stream[stage],
                thread:1,nanoseconds:100*Math.floor(events.length/2),bytes:input?16:0,reservedBytes:input?80:0});
        }
        event('input','admit');
        for (const stage of ['project','decide','transform','commit']) {
            if (stage==='transform' && !ordinal) event(stage,'skip');
            else {
                event(stage,'start');
                event(stage,ordinal===8 && stage==='commit' ? 'failed' : 'ok');
            }
        }
        event('input','release');
    }
    const trace = {schema:'monad.stream.trace.v1',export:name,planSha256:inspect.planSha256,
        limit:128,truncated:false,events};
    const prefix = {...trace,truncated:true,limit:2,events:events.slice(0,2)};
    const mutations = [
        d=>delete d.planSha256, d=>d.document.exports[0].plan.steps[0].activity.name='Changed',
        (_,t)=>t.planSha256='f'.repeat(64), (_,t)=>t.export='Other', (_,t)=>t.schema='unknown',
        (_,t)=>t.events[1].slot=stream.commit, (_,t)=>t.events[2].sequence=1,
        (_,t)=>t.events[3].nanoseconds=0, (_,t)=>t.events[1].ordinal=1,
        (_,t)=>t.events[0].ordinal=true, (_,t)=>t.events[0].thread=0,
        (_,t)=>t.events[0].bytes=2**53, (_,t)=>t.events[1].phase='skip',
        (_,t)=>t.events[5].phase='start', (_,t)=>t.events[8].reservedBytes++,
        (_,t)=>t.events.pop(), (_,t)=>t.truncated=true, (_,t)=>t.limit=65537
    ];
    for (const mutate of mutations) rejects(inspect,mutate,trace);
    rejects(inspect.document,()=>{},trace);
    rejects(inspect,d=>d.exports[0].stream=null,trace);
    rejects(inspect,(_,t)=>t.truncated=false,prefix);
    return [page('overlay',inspect,trace),page('prefix',inspect,prefix),page('empty',inspect,{...trace,events:[]})];
}

// Optional output of Benchmarks/StreamTrace. Do not assume a schedule or thread.
async function recordings(p, directory) {
    const load = name => JSON.parse(fs.readFileSync(path.join(directory,name+'.json'),'utf8'));
    const inspect = load('inspect');
    for (const name of ['trace','truncated','failed','canceled']) {
        const trace = load(name);
        const events = trace.events;
        await p.goto(page('measured-'+name,inspect,trace));
        const count = phase => events.filter(e=>e.phase===phase).length;
        const stats = (await p.locator('#stats b').allTextContents()).map(Number);
        assert.deepEqual(stats,[events.length,count('admit'),
            events.filter(e=>e.stage==='commit' && e.phase==='ok').length,
            count('skip'),count('release'),count('failed'),count('canceled')]);
        assert.equal(await p.isVisible('#coverage.partial'),name==='truncated');
        if (name==='trace') assert.deepEqual(stats,[58,6,6,2,6,0,0]);
        if (name==='truncated') assert.equal(events.length,7);
        for (let i=0;i<count('admit');i++) {
            await p.getByRole('button',{name:'Inspect ordinal '+i,exact:true}).click();
            const item = events.filter(e=>e.ordinal===i);
            assert.deepEqual(await p.locator('#events b').allTextContents(),item.map(e=>e.stage+' · '+e.phase));
            for (const e of item.filter(e=>['skip','failed','canceled'].includes(e.phase))) {
                await p.locator('#events button').filter({hasText:e.stage+' · '+e.phase}).click();
                assert.match(await p.locator('#observedSlot').textContent(),new RegExp(e.phase));
                const slot = inspect.exports.find(x=>x.name===trace.export).slots.find(x=>x.id===e.slot);
                const {file,start,length} = slot.location;
                const source = inspect.sources.find(x=>x.path===file).text;
                assert.equal(await p.locator('mark').textContent(),source.slice(start,start+length));
            }
        }
        if (['failed','canceled'].includes(name)) assert(events.some(e=>e.stage==='commit' && e.phase===name));
        console.log('PASS measured',name,events.length,'events');
    }
}

async function run() {
    const stream = fixture('stream','Experiments/StreamPlanChecks/Rules/Encode','Encode');
    const pair = fixture('cpu','Benchmarks/Cpu/Rules/Cpu');
    fixture('shipping','Experiments/Interop/Shipping/Shipping');
    const cpu = JSON.parse(fs.readFileSync(path.join(dir,'cpu-inspect.json'),'utf8'));
    assert.deepEqual(cpu.exports[0].cil,{strategy:'getter-frame',reason:'pure-callback',
        blockingSlot:4,inlineHint:false,slots:6,expandedOccurrences:'7',unreachable:[]});
    assert.deepEqual(cpu.exports[2].cil,{strategy:'integer-stack',reason:'compact-expression',
        blockingSlot:null,inlineHint:true,slots:3,expandedOccurrences:'3',unreachable:[]});
    const source = path.join(dir,'Unused.msf');
    fs.writeFileSync(source,`int Unused(int x) { var ignored = x / x; return x; }
int Mirror(int x, int k) {
    var a=x+x; var b=a+a; var c=b+b; var d=c+c; var e=d+d;
    if (k) { return e + x; } else { return e - x; }
}`);
    const project = path.join(dir,'Unused.msproj.json');
    fs.writeFileSync(project,JSON.stringify({assembly:'U',type:'Test.U',sources:['Unused.msf'],exports:['Unused','Mirror'],clrImports:[]}));
    const unused = JSON.parse(compiler('inspect',project));
    assert.deepEqual(unused.exports[0].cil.unreachable,[2]);
    assert.equal(unused.exports[0].cil.strategy,'integer-stack');
    assert.equal(unused.exports[1].cil.strategy,'integer-regions');
    assert.deepEqual(unused.exports[1].cil.sharedSlots,[7]);
    const unusedUrl = page('unused',unused);
    for (const ids of [[],[1],[false],[7,7],[20],[8]])
        rejects(unused,d=>d.exports[1].cil.sharedSlots=ids);
    for (const patch of [{strategy:'unknown'},{reason:''},{blockingSlot:8},{inlineHint:1},
                         {slots:1},{expandedOccurrences:'2'},{unreachable:[]},{unreachable:[true]}])
        rejects(unused,d=>Object.assign(d.exports[0].cil,patch));
    rejects(cpu,d=>d.exports[0].cil.inlineHint=true);
    console.log('PASS scalar CIL and 15 rejected annotations');
    const quote = JSON.parse(compiler('inspect','Benchmarks/MatchedNext/Service/Quote.msproj.json'));
    const quoteUrl = page('quote',quote);
    const selected = quote.exports[0].cil;
    assert.equal(selected.strategy,'async-sequence');
    assert.equal(selected.sequenceLayout,'guard-runs');
    assert.deepEqual(selected.async.savedSlots,[1]);
    const oldQuote = structuredClone(quote);
    delete oldQuote.exports[0].cil.sequenceLayout;
    oldQuote.exports[0].cil.async.savedSlots = [1,2];
    page('legacy-quote',oldQuote);
    rejects(oldQuote,d=>d.exports[0].cil.async.savedSlots=[1]);
    rejects(quote,d=>d.exports[0].cil.sequenceLayout='unknown');
    rejects(quote,d=>d.exports[0].cil.async.savedSlots=[1,2]);
    for (const key of Object.keys(selected.async).filter(k=>typeof selected.async[k]==='number'))
        rejects(quote,d=>d.exports[0].cil.async[key]=-1);
    for (const patch of [{savedSlots:[true,2]},{savedSlots:[2,1]},{savedSlots:[1,3]},
                         {savedSlots:[]},{independentSlot:1},{slotArrayLength:10},{guardEdges:5}])
        rejects(quote,d=>Object.assign(d.exports[0].cil.async,patch));
    rejects(quote,d=>delete d.exports[0].cil.async);
    rejects(quote,d=>d.exports[0].cil.strategy='async-frame');
    rejects(cpu,d=>d.exports[0].cil.async=selected.async);
    const flows = JSON.parse(compiler('inspect','Benchmarks/MatchedMore/Flows.msproj.json'));
    const balance = flows.exports[1].cil;
    assert.equal(balance.strategy,'async-independent');
    assert.equal(balance.reason,'independent-int-pair');
    assert.equal(balance.async.slotArrayLength,0);
    assert.equal(balance.async.callbackSites,2);
    const flowUrl = page('flows',flows);
    for (const patch of [{strategy:'async-sequence'},{reason:'independent-admissions'},
                         {sequenceLayout:'guard-runs'},{blockingSlot:1}])
        rejects(flows,d=>Object.assign(d.exports[1].cil,patch));
    for (const patch of [{providerFields:2},{resumeSites:2},{lazyCellLimit:4},{savedSlots:[1]}])
        rejects(flows,d=>Object.assign(d.exports[1].cil.async,patch));
    rejects(flows,d=>{
        delete d.planSha256;
        d.document.exports[1].plan.steps[3].activity.name = 'SomethingElse';
    });
    const old = JSON.parse(fs.readFileSync(path.join(dir,'stream-inspect.json'),'utf8'));
    delete old.exports[0].cil.async;
    old.exports[0].cil.reason = 'async-callback';
    page('legacy-async',old);
    console.log('PASS async calling convention, static counts, saved values and older inspections');
    const groups = fixture('cursors','Experiments/ResourcePilot/Rules/Cursors').document;
    for (const bad of ['Missing','Pair']) {
        const proc = spawnSync('dotnet',[cli,'inspect','Benchmarks/Cpu/Rules/Cpu.msproj.json','--stream',bad]);
        assert.equal(proc.status,1);
        assert.equal(proc.stdout.length,0);
    }
    const dialogue = JSON.parse(compiler('plan','Experiments/Dialogue/Rules/Dialogue.msproj.json'));
    assert.equal(groups.schema,'monad.computation.v2');
    rejects(groups,d=>d.exports[0].plan.steps.at(-1).predecessors.pop());
    rejects(groups,d=>d.schema='monad.computation.v1');
    rejects(groups,d=>d.exports[0].plan.steps[4].activity.groups.push('left'));
    rejects(dialogue,d=>d.exports[0].plan.steps[6].previous=null);
    rejects(dialogue,d=>d.exports[0].plan.roots=[]);
    function scalarBody(name, body) {
        const source = path.join(dir, name+'.gv');
        fs.writeFileSync(source, 'namespace Example; public '+body);
        fs.writeFileSync(source+'.json', JSON.stringify({schema:'give.project.v3',source:name+'.gv'}));
        return JSON.parse(compiler('project-plan',source)).body;
    }
    const columns = scalarBody('Columns','int main(int i){return Append(int[](),i)[0];}');
    const ranges = scalarBody('Ranges','string main(string s){return s[1..];}');
    const lengths = JSON.parse(compiler('project-plan','examples/learn/Readings.gv')).body;
    for (const [doc,v] of [[columns,6],[ranges,7],[lengths,8]]) {
        assert.equal(doc.schema,'monad.computation.v'+v);
        page('model-'+v,doc);
        rejects(doc,d=>d.schema='monad.computation.v'+(v-1));
        rejects(doc,d=>d.schema='monad.computation.v'+(v+1));
    }
    const record = {schema:'monad.computation.v8',exports:[{name:'Ready',plan:{result:2,roots:[2],
        steps:[{previous:null,activity:{id:1,form:'argument',name:'Parameter',type:'record.Example.Row',
            inputs:[],guards:[],after:[],literal:0}},
        {previous:null,activity:{id:2,form:'apply',name:'RecordReady',type:'int',
            inputs:[1],guards:[],after:[],literal:null}}]}}]};
    page('record-ready',record);
    rejects(record,d=>d.exports[0].plan.steps[0].activity.type='int');
    record.exports[0].plan.steps[1].activity.name = 'call.Example.RecordReady';
    record.schema = 'monad.computation.v1';
    page('user-call',record);
    console.log('PASS column, range, length and record construction profiles');
    const boxes = JSON.parse(compiler('project-plan','examples/learn/Boxes.gv')).bodies[0];
    const word = d => d.exports[0].plan.steps.find(s => s.activity.name === 'Text').activity;
    assert.equal(boxes.schema,'monad.computation.v3');
    assert.equal(word(boxes).text,'Enter a nonnegative box count.');
    for (const edit of [
        d=>d.schema='monad.computation.v1',d=>word(d).literal=0,d=>delete word(d).text,
        d=>word(d).text=null,d=>word(d).type='int',d=>word(d).text='\uD800',
        d=>word(d).text='💡'.repeat(262145),d=>d.exports[0].plan.steps[0].activity.text='bad'
    ]) rejects(boxes,edit);
    const richText = '💡e\u0301\0</script>';
    word(boxes).text=richText;
    const wordsUrl = page('words',boxes);
    console.log('PASS raw v3 strings, invalid values, UTF-8 limit and version mismatch');
    rejects(pair,d=>d.exports[0].cpu.left=99);
    rejects(pair,d=>d.exports[0].slots[0].location.line++);
    rejects(pair,d=>d.sources[0].sha256='0'.repeat(64));
    rejects(stream,d=>d.exports[0].stream.owned='WrongMethod');
    rejects(stream,d=>d.exports[0].stream.release='early');
    rejects(stream,d=>d.document.exports[0].plan.steps[1].activity.effect='read');
    rejects(stream,d=>d.document.exports[0].plan.steps[6].activity.after=[2]);
    rejects(stream,d=>d.exports[0].stream.invert=!d.exports[0].stream.invert);
    rejects(stream,d=>d.document.exports[0].plan.steps[4].activity.guards=[0]);
    rejects(stream,d=>d.exports[0].slots[6].callSites[0].file='../missing');
    rejects(stream,d=>d.document.exports[0].plan.steps[0].activity.id=true);
    // Supplementary characters count twice. The prefix is one CRLF line.
    const prefix = '// 🧭 </script><b>literal</b>\r\n';
    stream.sources[0].text = prefix + stream.sources[0].text;
    for (const slot of stream.exports[0].slots) for (const site of [slot.location,...slot.callSites]) {
        site.start += prefix.length;
        site.line++;
    }
    const urls = [stream,pair,groups,dialogue].map((d,i)=>page('case'+i,d));
    const [overlay,partial,empty] = traceCases();
    console.log('PASS full, prefix and empty traces and 21 rejected joins or malformed event streams');
    console.log('PASS raw v1/v2, compiler and reconstructed envelopes and 16 malformed inputs');
    if (process.argv.includes('--model-only')) return;
    const browser = await require('playwright').chromium.launch({executablePath:process.env.CHROME});
    try {
        const p = await browser.newPage({offline:true,viewport:{width:1280,height:900}});
        const errors = [];
        p.on('pageerror',e=>errors.push(e.message));
        p.on('request',r=>{if(!r.url().startsWith('file:')) errors.push(r.url());});
        p.setDefaultTimeout(3000);
        const text = selector => p.locator(selector).textContent();
        const go = (area,id) => p.locator(area+' [data-slot="'+id+'"]').first().click();
        await p.goto(wordsUrl);
        await go('#slots',word(boxes).id);
        assert((await text('#explain')).includes(JSON.stringify(richText)));
        assert.match(await text('#explain'),/17 UTF-8 bytes · 13 Unicode scalars · 14 UTF-16 units/);
        await p.goto(quoteUrl);
        assert.match(await text('#target'),/async-sequence.*sequential-int32.*3 callbacks.*3 resume sites.*1 saved value/);
        await go('#target',1);
        assert.match(await text('#focus'),/#1/);
        await p.goto(flowUrl);
        await p.selectOption('#exports','1');
        assert.match(await text('#target'),/async-independent.*2 callbacks.*Two independent reads.*no slot array/);
        await go('#target',2);
        assert.match(await text('#focus'),/#2/);
        await p.goto(unusedUrl);
        assert.match(await text('#target'),/integer-stack.*Inlining requested/);
        await go('#target',2);
        assert.match(await text('#explain'),/never demanded/);
        assert.equal(await text('mark'),'x / x');
        await p.fill('#search','unreachable');
        assert.equal(await p.locator('#slots button:visible').count(),1);
        await p.selectOption('#exports','1');
        assert.match(await text('#target'),/integer-regions.*cross-branch-sharing/);
        await go('#target',7);
        assert.match(await text('#explain'),/shared across branches/);
        assert.equal(await text('mark'),'d+d');
        await p.fill('#search','shared');
        assert.equal(await p.locator('#slots button:visible').count(),1);
        await p.goto(pathToFileURL(path.join(dir,'cpu-inspect.html')).href);
        assert.match(await text('#target'),/getter-frame.*pure-callback.*CPU scheduling.*adaptive-pair/);
        await go('#target',4);
        assert.equal(await text('mark'),'Mix(left, rounds)');
        await p.goto(urls[0]);
        assert(await p.isHidden('#recording'));
        await go('#target',7);
        assert.equal(await text('mark'),'Deflate(chunk)');
        assert.match(await text('#in'),/Guard \+6/);
        await p.click('.site:nth-child(2)');
        assert.equal(await text('mark'),'Payload(chunk, digest, tag)');
        await go('#slots',5);
        assert.match(await text('#in'),/Guard -3/);
        await go('#in',3);
        assert.equal(await text('mark'),'Remember(digest)');
        await go('#slots',1);
        assert((await text('pre')).includes('</script><b>literal</b>'));
        assert.equal(await p.locator('pre b').count(),0);
        await p.goto(urls[1]);
        assert.match(await text('#target'),/adaptive-pair/);
        await go('#target',4);
        assert.equal(await text('mark'),'Mix(left, rounds)');
        await p.selectOption('#exports','1');
        assert.match(await text('#in'),/After/);
        await p.goto(urls[2]);
        assert.equal(await p.locator('.order').count(),2);
        assert.match(await text('#in'),/Group predecessor/);
        assert(await p.isVisible('#raw'));
        await p.fill('#search','right');
        assert.equal(await p.locator('#slots button:visible').count(),2);
        await p.goto(urls[3]);
        await go('#slots',7);
        assert.match(await text('#in'),/Previous · terminal/);
        await go('#out',8);
        assert.match(await text('#focus'),/#8/);
        await p.goto(overlay);
        assert.match(await text('#target'),/async-frame.*async-non-integer.*possible joins.*demand caches/);
        assert.deepEqual(await p.locator('#stats b').allTextContents(),['89','9','8','1','9','1','0']);
        assert.equal(await p.locator('.lane').count(),8);
        await go('#events',7);
        assert.equal(await text('mark'),'Deflate(chunk)');
        assert.match(await text('#observedSlot'),/ordinal 0 · skip/);
        await p.click('#later');
        assert.match(await text('#observedSlot'),/ordinal 1 · start → ok/);
        await p.fill('#ordinal','8');
        await p.locator('#ordinal').blur();
        assert.equal(await p.locator('.lane').count(),1);
        assert.equal(await p.locator('.barPart.fault').count(),1);
        assert(await p.isDisabled('#later'));
        await p.goto(empty);
        assert(await p.isHidden('#observations'));
        assert.match(await text('#traceNote'),/No events/);
        await p.goto(partial);
        assert(await p.isVisible('#coverage.partial'));
        assert.equal(await p.locator('.barPart.open').count(),2);
        await p.setViewportSize({width:375,height:812});
        assert(await p.evaluate(()=>document.documentElement.scrollWidth<=innerWidth));
        await p.goto(urls[3]);
        assert(await p.evaluate(()=>document.documentElement.scrollWidth<=innerWidth));
        const recorded = process.argv.indexOf('--recordings');
        if (recorded!==-1) await recordings(p,process.argv[recorded+1]);
        assert.deepEqual(errors,[]);
        console.log('PASS offline Chromium, dependency and caller links, UTF-16, search, CPU, stream, trace navigation and narrow layout');
    } finally { await browser.close(); }
}
run().catch(err=>{console.error(err);process.exitCode=1;});
