// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const {register} = require('../client/divisionSafety');

// Real stdio requests with a memory-only VS Code presentation surface.
module.exports = async function divisionSafety(session,updates) {
    const uri = 'file:///offline/Division.gv';
    const manifest = JSON.stringify({schema:'give.project.v3',source:'Division.gv'});
    const textDocument = {uri,version:1,selection:'auto'};
    const main = expression => 'int main(int n) { return ' + expression + '; }';
    const fields = 'namespace Demo;\r\npublic record Row { int x; int y; bool on; }\r\n' +
        'public int main(Row row) { return if(row.on) { row.x / row.y } else { 0 }; }';
    let source = fields;
    const sent = [];
    const watch = p=>{if (p.uri===uri) sent.push(p);};
    updates.on('update',watch);
    const send = (method,args={}) => session.sendRequest('monadsharp/'+method,{textDocument,...args});
    const explain = () => send('explainDivisionSafety',{expectedManifest:manifest});
    const runCheck = () => send('profile',{describeEntry:true,expectedManifest:manifest});
    async function edit(text) {
        source=text;
        textDocument.version++;
        await session.sendNotification('textDocument/didChange',{textDocument,contentChanges:[{text}]});
    }
    try {
        await session.sendNotification('textDocument/didOpen',{textDocument:{...textDocument,text:source,languageId:'monadsharp'}});
        assert.deepEqual((await send('explainDivisionSafety',{expectedManifest:null})).sites[0].zero.inputs,
            [-2147483648,0,1]);
        assert((await send('giveProject',{manifest})).valid);
        const before = await runCheck(), count = sent.length;
        const report = await explain();
        const [site] = report.sites;
        assert.deepEqual(report.domain.map(i=>[i.name,i.kind,i.low,i.high]), [
            ['row.x','int',-2147483648,2147483647],['row.y','int',-2147483648,2147483647],['row.on','bool',0,1]
        ]);
        assert(site.demanded && site.reached>0 && site.reached<report.partitions);
        const line = fields.split('\n')[2];
        assert.equal(site.range.start.line,2);
        assert.equal(line.slice(site.range.start.character,site.range.end.character),'row.x / row.y');
        assert.deepEqual(site.zero,{failure:'DivisionByZero',verdict:'Witness',inputs:[-2147483648,0,1]});
        assert.deepEqual(site.overflow,{failure:'Overflow',verdict:'Witness',inputs:[-2147483648,-1,1]});
        assert.deepEqual(await runCheck(),before);
        assert.equal(sent.length,count);
        await assert.rejects(send('explainDivisionSafety',{expectedManifest:null}),e=>e.code===-32801);
        const old = {...textDocument};
        await edit(main('7 / n'));
        await assert.rejects(send('explainDivisionSafety',{textDocument:old,expectedManifest:manifest}),e=>e.code===-32801);
        const [single] = (await explain()).sites;
        assert.equal(single.overflow.verdict,'Proved');
        assert.deepEqual(single.zero.inputs,[0]);
        await edit('int main(int n) requires (n != 0) { return 7 / n; }');
        const required = await explain();
        const [guarded] = required.sites;
        assert.equal(required.otherFailures[0].failure,'Contract');
        assert.deepEqual(required.otherFailures[0].inputs,[0]);
        assert(guarded.demanded);
        assert.equal(guarded.zero.verdict,'Proved');
        assert.equal(guarded.overflow.verdict,'Proved');
        await edit(main('if(n == n) { 0 } else { 7 / n }'));
        const undemanded=await explain();
        assert.equal(undemanded.sites[0].demanded,false);
        assert.equal(undemanded.sites[0].reached,0);
        assert.equal(undemanded.sites[0].zero,null);
        await edit(main('9 / n + n / 0'));
        const [first,second] = (await explain()).sites;
        assert.deepEqual(first.zero.inputs,[0]);
        assert.notEqual(second.zero.inputs[0],0);
        assert.notEqual(first.slot,second.slot);
        await edit(main('(n+1) / 0'));
        const operand = await explain();
        assert.equal(operand.otherFailures[0].failure,'Overflow');
        assert.deepEqual(operand.otherFailures[0].inputs,[2147483647]);
        assert.equal(operand.sites[0].overflow.verdict,'Proved');
        assert.notEqual(operand.sites[0].zero.inputs[0],2147483647);
        await edit('int main(){ return 5 / 0; }');
        const noArgs=await explain();
        assert.deepEqual(noArgs.domain,[]);
        assert.deepEqual(noArgs.sites[0].zero.inputs,[]);
        await edit(main('n'));
        assert.deepEqual((await explain()).sites,[]);
        await edit(main('1 / (n*n)'));
        const unknown=await explain();
        assert(unknown.unknownReason && !unknown.sites.length);
        assert.deepEqual(sent.at(-1).diagnostics,[]);
        assert.equal((await runCheck()).inputs,1);
        await edit('long main(long n){return n;}');
        assert.match((await explain()).unknownReason,/int and bool/);
        await edit(main('nonexistent'));
        assert((await explain()).unknownReason);
        await assert.rejects(runCheck(),e=>e.code===-32803);
        await edit('namespace Demo; private const FrozenBytes T=FreezePages(1,P); '+
            'private bytes P(int x){return Byte(x);} public int main(int n){return T[n];}');
        await assert.rejects(explain(),e=>e.code===-32803);
        await presentation(fields,report);
        console.log('PASS advisory division checks, full domains, checked witnesses, per-site demand, unknown and stale suppression');
    } finally {
        updates.off('update',watch);
        await session.sendNotification('textDocument/didClose',{textDocument});
        await assert.rejects(send('profile'),e=>e.code===-32602);
    }
};

async function presentation(source,report) {
    let output='',changed,hover,release;
    const noop=()=>{};
    const channel={clear(){output='';},appendLine(s){output+=s;},show:noop};
    const doc={uri:{scheme:'file',fsPath:'/offline/Division.gv',toString:()=>report.uri},
        version:report.version,languageId:'monadsharp',getText:r=>source.split('\n')[r.start.line].slice(r.start.character,r.end.character)};
    const api={
        workspace:{isTrusted:true,onDidChangeTextDocument:f=>changed=f,onDidCloseTextDocument:noop},
        window:{createOutputChannel:()=>channel}, env:{},
        languages:{registerHoverProvider:(_,p)=>hover=p.provideHover},
        MarkdownString:class {appendText(s){this.value=s;}},
        Hover:class {constructor(text){this.value=text.value;}},
        Range:class {
            constructor(line,start,_,end) {
                this.start={line,character:start};
                this.end={line,character:end,isEqual:p=>p.line===line && p.character===end};
            }
            contains(p){return p.line===this.start.line && this.start.character<=p.character && p.character<=this.end.character;}
        }
    };
    const client={onDidChangeState:noop,sendRequest:()=>new Promise(resolve=>release=resolve)};
    const safety=register(api,{subscriptions:[]},client);
    const at=report.sites[0].range.start;
    const valid=safety.explain(doc,true);
    release(report);
    await valid;
    assert.match(output,/row\.x=-2147483648, row\.y=-1, row\.on=true/);
    assert.match(output,/row\.y=0/);
    assert.match(hover(doc,at).value,/row\.x \/ row\.y/);
    assert.equal(hover(doc,report.sites[0].range.end),undefined);
    const delayed=safety.explain(doc,true);
    doc.version++;
    changed({document:doc,contentChanges:[{text:'changed'}]});
    release(report);
    assert.equal(await delayed,undefined);
    assert.equal(hover(doc,at),undefined);
    assert.equal(output,'');
}
