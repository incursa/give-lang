// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const {createHash} = require('node:crypto');
const profiles = require('../client/profile');
const {register} = require('../client/entrySafety');

const method = 'monadsharp/explainEntrySafety';
const entry = 'Api.Main';

module.exports = async function entrySafety(session,updates) {
    const helper = '// 🎯\r\nnamespace Math; private int Inner(int n){return 7 / n;}';
    const docs = [
        'namespace Api; import Math; public int Main(int n){return Wrap(n);}' +
        'private int Positive(int x) requires(x>0){return x;}' +
        'private int Choose(bool active,int risky){return if(active){risky}else{7};}' +
        'private int Raw(int x,int y){return x/y;}' +
        'public int Lazy(bool use,int x,int y){return Choose(use,Raw(x,y));}' +
        'private int Bit(bool b){return if(b){1}else{0};}' +
        'public int Many(bool a,bool b,bool c,bool d,bool e){' +
        'return if(a){(-2147483647-1)/-1}else{(Bit(b)+Bit(c)+Bit(d)+Bit(e))/0};}' +
        'public int Forward(int x){return 1/Positive(x);}' +
        'public int Root(int x) requires(x!=0){return 1/x;}' +
        'public int Post(int x) ensures(result>0){return x;}' +
        'public int Explicit(int x){return Require(x!=0,1/x);}' +
        'public int Both(){return Wrap(0)+Positive(0);}' +
        'public int Demand(bool use,int n){return if(use){Wrap(n)}else{0};}' +
        'public int Reject(int n){return n*n;}' +
        'public int Never(int n){return if(n==0){0}else{7/n};}' +
        'public int Indirect(int x){var f=(int n)=>7/n;return f(x);}',
        'namespace Math; public int Wrap(int n){return Inner(n);}',
        helper
    ].map((text,i) => ({
        uri:'file:///offline/Safety'+i+'.gv',version:1,text,
        getText(){return this.text;},fileName:'Safety'+i+'.gv',
        positionAt(offset) {
            const rows=this.text.slice(0,offset).split('\n');
            return {line:rows.length-1,character:rows.at(-1).length};
        }
    }));
    const snapshot = ()=>docs.map(({uri,version,text})=>({uri,version,
        sha256:createHash('sha256').update(text).digest('hex')}));
    const bind = ()=>session.sendRequest('monadsharp/givePackage',{
        textDocuments:snapshot(),library:{modules:[],recordEntries:[]}});
    let id;
    const ask = (name=entry,extra={})=>session.sendRequest(method,{id,textDocuments:snapshot(),entry:name,...extra});
    const plan = ()=>session.sendRequest('monadsharp/givePackagePlan',{id,textDocuments:snapshot()});
    const edit = async (text,index=2)=>{
        const doc=docs[index];
        doc.text=text;
        await session.sendNotification('textDocument/didChange',{
            textDocument:{uri:doc.uri,version:++doc.version},contentChanges:[{text}]});
    };
    const stale = e=>e.code===-32801;
    const notices=[];
    const watch = p=>notices.push(p);
    updates.on('update',watch);
    try {
        for (const {uri,version,text} of docs) await session.sendNotification('textDocument/didOpen',{
            textDocument:{uri,version,text,languageId:'monadsharp'}});
        ({id}=await bind());
        const original=await plan(), count=notices.length;
        const list=await session.sendRequest(method,{id,textDocuments:snapshot()});
        assert.deepEqual(list,{id,entries:original.entries});
        await assert.rejects(ask('Math.Inner'),e=>e.code===-32602);
        const sources=snapshot();
        await assert.rejects(ask(entry,{textDocuments:sources.slice(1)}),stale);
        await assert.rejects(ask(entry,{textDocuments:[sources[1],...sources]}),stale);
        await assert.rejects(ask(entry,{textDocuments:[...sources.slice(0,2),{...sources[2],sha256:'0'.repeat(64)}]}),stale);
        const checked=await ask();
        assert.equal(checked.verdict,'Witness');
        assert.deepEqual(checked.inputs,['int']);
        assert.deepEqual(new Set(checked.methods),new Set(['Api.Main','Math.Wrap','Math.Inner']));
        const [example]=checked.examples;
        assert.deepEqual(example.inputs,[0]);
        assert.deepEqual(example.path.map(s=>docs[s.file].text.slice(s.start,s.start+s.length)),['Wrap(n)','Inner(n)','7 / n']);
        assert(example.path.every(s=>s.slot>0));
        const safe=await ask('Api.Never');
        assert.equal(safe.verdict,'Proved');
        assert.deepEqual(safe.examples,[]);
        assert.deepEqual(safe.predictions,{});
        const both=await ask('Api.Both');
        assert.deepEqual(both.predictions,{Contract:1});
        assert.deepEqual(both.examples.map(x=>x.failure),['DivisionByZero']);
        const demand=await ask('Api.Demand');
        assert.deepEqual(demand.inputs,['bool','int']);
        assert.deepEqual(demand.examples.map(x=>x.inputs),[[1,0]]);
        await advice(ask,docs);
        for (const name of ['Api.Reject','Api.Indirect']) {
            const unknown=await ask(name);
            assert.equal(unknown.verdict,'Unknown');
            assert(unknown.unknownReason && !unknown.examples && !unknown.predictions && !unknown.canShowSuccessful);
            assert.deepEqual(await ask(name,{showSuccessful:true}),unknown);
        }
        assert.deepEqual(await plan(),original);
        assert.equal(notices.length,count);
        await presentation(session,docs,id);
        await edit('/* 😀 */\r\n'+helper);
        await assert.rejects(ask(entry,{textDocuments:sources}),stale);
        await assert.rejects(ask(entry,{textDocuments:sources,showSuccessful:true}),stale);
        assert.deepEqual(await plan(),original);
        assert.equal((await ask()).examples[0].path.at(-1).start,docs[2].text.indexOf('7 / n'));
        await edit(helper.replace('7 / n','oops'));
        await assert.rejects(ask(),e=>e.code===-32602);
        await edit(helper.replace('7 / n','7 / 1'));
        assert.equal((await ask()).verdict,'Proved');
        await edit(helper.replace('7 / n','(-2147483647-1)/n'));
        assert.deepEqual(new Set((await ask()).examples.map(x=>x.failure)),new Set(['Overflow','DivisionByZero']));
        const old=id;
        ({id}=await bind());
        await assert.rejects(ask(entry,{id:old}),stale);
        await edit('namespace Api; read int Fetch(int n); public int Main(int n){return Fetch(n);}' +
            'public int Pure(int n){return n;}',0);
        await assert.rejects(plan(),e=>e.code===-32602);
        assert.match((await ask()).unknownReason,/host/);
        assert.equal((await ask('Api.Pure')).verdict,'Proved');
        await assert.rejects(plan(),e=>e.code===-32602);
        await session.sendRequest('monadsharp/givePackage',{textDocuments:[]});
        await assert.rejects(ask(),stale);
        console.log('PASS entry safety, checked paths, contract sites, lazy context, opt-in partitions, unknown and stale buffers');
    } finally {
        updates.off('update',watch);
        for (const {uri} of docs) await session.sendNotification('textDocument/didClose',{textDocument:{uri}});
        // Drain didClose diagnostics before the next fixture subscribes.
        await session.sendRequest('monadsharp/givePackage',{textDocuments:[]});
    }
};

async function advice(ask,docs) {
    const lazy=await ask('Api.Lazy');
    assert(lazy.canShowSuccessful && !lazy.successfulPartitions);
    assert.deepEqual(new Set(lazy.examples.map(e=>e.obligation)),
        new Set(['NonzeroDivisor','AvoidSignedDivisionOverflow']));
    for (const e of lazy.examples) {
        assert.deepEqual(e.path.map(s=>s.method),['Api.Lazy','Api.Raw']);
        assert(e.context.some(d=>d.method==='Api.Choose' && d.operation==='Select' && d.outcome && d.via.length===1));
        assert.equal(e.check.operation,'Div');
        const zero=e.failure==='DivisionByZero';
        assert.equal(e.condition,zero ? 'right != 0' : 'left != -2147483648 || right != -1');
        assert.equal(e.check.right.low,zero ? 0 : -1);
        if (!zero) assert.equal(e.check.left.high,-2147483648);
    }
    const optIn=await ask('Api.Lazy',{showSuccessful:true});
    assert.equal(optIn.verdict,'Witness');
    const boxes=optIn.successfulPartitions;
    assert.equal(boxes.length,lazy.partitions-lazy.witnessed);
    for (const used of [0,1]) for (const x of [-2147483648,7]) for (const y of [-1,0,1]) {
        const point=[used,x,y];
        assert.equal(boxes.some(box=>box.every(({low,high},i)=>low<=point[i] && point[i]<=high)),
            !used || (y!==0 && !(x===-2147483648 && y===-1)));
    }
    // Sixteen zero-divisor leaves precede an overflow. Preserve both hazards.
    const many=await ask('Api.Many');
    assert.equal(many.witnessed,17);
    assert.equal(many.examples.length,16);
    assert.deepEqual(new Set(many.examples.map(e=>e.failure)),new Set(['Overflow','DivisionByZero']));
    for (const [name,kind,expression] of [
        ['Forward','CalleeRequirement','x>0'],['Root','EntryRequirement','x!=0'],
        ['Post','Postcondition','result>0'],['Explicit','ExplicitRequire','Require(x!=0,1/x)']
    ]) {
        const report=await ask('Api.'+name);
        assert(report.examples.length);
        for (const e of report.examples) {
            const text=s=>docs[s.file].text.slice(s.start,s.start+s.length);
            assert.equal(e.obligation,kind);
            assert.equal(e.check.operation,'Require');
            assert.equal(text(e.path.at(-1)),expression);
            assert.deepEqual(e.path.filter(s=>s.rejectedCall).map(text),name==='Forward' ? ['Positive(x)'] : []);
        }
    }
    for (const name of ['Api.Never','Api.Both'])
        assert(!(await ask(name,{showSuccessful:true})).successfulPartitions);
}

// Exercise the actual command and stdio server with in-memory picker and output surfaces.
async function presentation(session,docs,id) {
    const events={};
    let pickSuccess=false;
    let command, output='', shown, select=entry, duringPicker, beforeReport;
    const api={
        workspace:{isTrusted:true,onDidChangeTextDocument:f=>events.change=f,onDidCloseTextDocument:f=>events.close=f},
        env:{},commands:{registerCommand(name,f){assert.equal(name,'monadsharp.explainEntrySafety');command=f;}},
        CancellationTokenSource:class {cancel(){} dispose(){}},
        Range:class {constructor(start,end){Object.assign(this,{start,end});}},
        window:{activeTextEditor:{document:docs[0]},
            createOutputChannel:()=>({clear(){output='';},appendLine(t){output+=t;},show(){}}),
            showErrorMessage:assert.fail,showTextDocument(doc,opts){shown={doc,...opts};},
            showQuickPick(items){
                if (typeof items[0]==='string') return items.find(x=>x===select);
                duringPicker?.();
                return pickSuccess ? items.find(i=>i.success) : items.findLast(i=>i.doc);
            }}
    };
    const calls=[];
    const client={onDidChangeState:f=>events.state=f,sendRequest(name,args){
        calls.push(name);
        const pending=session.sendRequest(name,args);
        if (args.entry) beforeReport?.(args);
        return pending;
    }};
    try {
        profiles.binding={id,pins:[]};
        for (const doc of docs) profiles.members.add(doc);
        const safety=register(api,{subscriptions:[]},client);
        assert.deepEqual(calls,[]);
        await command();
        assert.match(output,/Api.Main\(0\) → DivisionByZero/);
        assert.match(output,/Math.Inner %\d+/);
        assert.equal(shown.doc,docs[2]);
        assert.deepEqual(shown.selection.start,docs[2].positionAt(docs[2].text.indexOf('7 / n')));
        const change=()=>events.change({document:docs[2],contentChanges:[{}]});
        change();
        assert.equal(output,'');
        assert.deepEqual(calls,[method,method]);
        shown=undefined;
        duringPicker=change;
        await command();
        assert.equal(shown,undefined);
        assert.equal(output,'');
        duringPicker=undefined;
        beforeReport=change;
        await command();
        assert.equal(shown,undefined);
        assert.equal(output,'');
        beforeReport=undefined;
        select='Api.Forward';
        await command();
        assert.match(output,/Rejected call · Api.Forward/);
        assert.match(output,/Callee requires · Api.Positive/);
        assert.doesNotMatch(output,/Introducing Div/);
        select='Api.Root';
        await command();
        assert.match(output,/Entry requires · Api.Root/);
        assert.doesNotMatch(output,/Rejected call/);
        select='Api.Lazy';
        await command();
        assert.match(output,/Introducing Div · Api.Raw/);
        assert.match(output,/right != 0/);
        assert.match(output,/left != -2147483648 \|\| right != -1/);
        assert.match(output,/Decision context only[^]*Api.Choose %\d+ via call slots/);
        assert.doesNotMatch(output,/Successful input partitions/);
        shown=undefined;
        pickSuccess=true;
        const count=calls.length;
        await command();
        assert.equal(calls.length,count+3);
        assert.match(output,/Successful input partitions · evidence only/);
        assert.match(output,/#1 false and #2/);
        assert.equal(shown,undefined);
        beforeReport=args=>{if (args.showSuccessful) change();};
        await command();
        assert.equal(output,'');
        beforeReport=undefined;
        pickSuccess=false;
        select='Api.Never';
        await command();
        assert.match(output,/full input domain/);
        assert.equal(shown,undefined);
        select='Api.Reject';
        await command();
        assert.match(output,/Unknown.*Mul/);
        events.state();
        assert.equal(output,'');
        select='Api.Both';
        await command();
        assert.match(output,/predicted checks · Contract × 1/);
        safety.clear();
        assert.equal(output,'');
    } finally { profiles.clearPackage(); }
}
