// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');

const source = `namespace UpdateDemo;
private record Counter {
    int x;
    mut operation void Bump(int n) { self = Counter(self.x + n); }
    operation void CopyTo(mut Counter dst) { dst = self; }
}
private void Add(mut Counter c, int n) { c = Counter(c.x + n); }
private void AddTo(int n, mut Counter c) { Add(mut c, n); }
private void Merge(mut Counter item, Counter prior) { item = Counter(item.x + prior.x); }
private const Counter Seed = Counter(2);
public int main(int input) {
    var current = Seed;
    var old = current;
    Merge(mut current, current);
    AddTo(input, mut current);
    mut current.Bump(3);
    var result = Counter(0);
    current.CopyTo(mut result);
    return result.x + old.x;
}`;

module.exports = async function updatesTest({session,updates,open,change,query,send,at}) {
    const file = await open('Updates.gv',source);
    const manifest = JSON.stringify({schema:'give.project.v3',source:'Updates.gv'});
    let latest;
    const listen = event=>{ if (event.uri===file.doc.uri) latest=event; };
    const hover = async token=>(await query('hover',file,token))?.contents.value;
    const choices = async token=>Object.fromEntries((await query('completion',file,token)).map(i=>[i.label,i.detail]));
    const refs = async token=>(await session.sendRequest('textDocument/references',{
        textDocument:file.doc,position:at(file,token),context:{includeDeclaration:true}
    })).map(r=>r.range.start);
    async function target(use,declaration) {
        const result = await query('definition',file,use);
        assert.equal(result?.uri,file.doc.uri,use);
        assert.deepEqual(result.range.start,at(file,declaration),use);
    }
    async function signature(token,index,label) {
        const help = await query('signatureHelp',file,token);
        assert.equal(help?.activeParameter,index,token);
        assert.equal(help.signatures[0].label,label,token);
    }
    async function highlights(doc=file) {
        const {data} = await session.sendRequest('textDocument/semanticTokens/full',{textDocument:doc.doc});
        const tokens = [];
        let line=0, character=0;
        for (let i=0;i<data.length;i+=5) {
            line+=data[i];
            character=(data[i] ? 0 : character)+data[i+1];
            const text=doc.text.split(/\r?\n/)[line].slice(character,character+data[i+2]);
            tokens.push({line,character,text,kind:data[i+3],modifiers:data[i+4]});
        }
        return tokens;
    }
    function valid() {
        assert.equal(latest.version,file.doc.version);
        assert.deepEqual(latest.diagnostics,[]);
    }
    updates.on('update',listen);
    try {
        const reply = await send('giveProject',{textDocument:file.doc,manifest});
        assert(reply.valid,JSON.stringify(latest));
        const add = 'void Add(mut Counter c, int n)';
        const bump = 'mut operation void Bump(int n)';
        const copy = 'void CopyTo(mut Counter dst)';
        assert.equal(await hover('Add(mut Counter'),'Give · '+add);
        assert.equal(await hover('Add(mut c,'),'Give · '+add);
        assert.equal(await hover('Bump(int'),'Give · '+bump);
        assert.equal(await hover('Bump(3'),'Give · '+bump);
        assert.equal(await hover('CopyTo(mut result'),'Give · '+copy);
        assert.equal(await hover('c = Counter'),'mut Counter c');
        assert.equal(await hover('self = Counter'),'mut Counter self');
        assert.deepEqual(await refs('c = Counter'),['c, int n','c = Counter','c.x + n'].map(t=>at(file,t)));
        await target('c = Counter','c, int n');
        await target('self = Counter','operation void Bump');
        await target('self.x','operation void Bump');
        await target('dst = self','dst) {');
        await target('Bump(3','Bump(int');
        await target('CopyTo(mut result','CopyTo(mut Counter');
        await target('c, n);','c) { Add');
        await target('mut current,','current = Seed');
        await target('current.Bump','current = Seed');
        await target('current);\n    AddTo','current = Seed');
        await signature('mut c, n',0,add);
        await signature('mut current);',1,'void AddTo(int n, mut Counter c)');
        await signature('3);',0,bump);
        await signature('mut result',0,copy);
        assert.deepEqual(await refs('Bump(3'),['Bump(int','Bump(3'].map(t=>at(file,t)));
        assert.match(await hover('mut current,'),/Other arguments read the previous value/);
        const body = await choices('c = Counter');
        assert(body.c && !body.n && !body.return);
        const forward = await choices('c, n);');
        assert(forward.c && !forward.n);
        const statements = await choices('Merge(mut current');
        assert.equal(statements.Add,add);
        assert.equal((await choices('Bump(3')).Bump,bump);
        assert.equal((await choices('CopyTo(mut result')).CopyTo,copy);
        const places = await choices('current, current');
        assert(places.current && places.old && !places.Seed && !places.input);
        assert(!(await choices('result.x +')).Add);
        assert.deepEqual(await refs('current.Bump'),[
            'current = Seed','current;','current, current','current);\n    AddTo',
            'current);\n    mut','current.Bump','current.CopyTo'
        ].map(t=>at(file,t)));
        const tokens = await highlights();
        const tokenAt = token=>tokens.find(t=>t.line===at(file,token).line && t.character===at(file,token).character);
        assert.equal(tokenAt('mut operation').kind,0);
        assert.equal(tokenAt('mut current,').kind,0);
        assert.equal(tokenAt('void Add(').kind,0);
        assert.equal(tokenAt('self = Counter').modifiers,1);
        assert.equal(tokenAt('current, current').modifiers,1);
        assert.equal(tokenAt('current);\n    AddTo').modifiers,0);
        assert.equal(tokenAt('current.CopyTo').modifiers,0);
        assert.equal(tokenAt('result);').modifiers,1);
        valid();

        const scalars = `namespace Buffers;
private void Inc(mut int n) { n = n + 1; }
private void Push(int v, mut int[] items) { items = Append(items,v); }
public int main(int input) {
    var next = input;
    var data = int[]();
    for (var i = 0; i < 2; i++) { Inc(mut next); }
    Push(next, mut data);
    return data[0];
}`;
        await change(file,scalars);
        await target('next);','next = input');
        await target('data);','data = int');
        assert.equal(await hover('Push(next'),'Give · void Push(int v, mut int[] items)');
        assert.equal(await hover('n = n'),'mut int n');
        const assigned = await choices('next);');
        assert(assigned.next && !assigned.i && !assigned.input && !assigned.data);
        valid();
        // The first mut in the call is contextual. The second is a local
        // named mut, and a borrowed byte view is never a writable suggestion.
        const tiny = 'void Inc(mut int item){item=item+1;} int main(bytes b){ var part=b[0..1]; var mut=2; Inc(mut mut); return mut; }';
        await change(file,tiny);
        await target('mut);','mut=2');
        assert.deepEqual(await choices('mut);'),{mut:'int'});
        assert.deepEqual((await highlights()).filter(t=>t.text==='mut').map(t=>[t.character,t.kind]),
            ['mut int','mut=2','mut mut','mut);','mut; }'].map((needle,i)=>[at(file,needle).character,Number(i!==0 && i!==2)]));
        valid();

        for (const bad of [
            tiny.replace('mut mut','mut part'),
            source.replace('dst = self;', 'self = dst;'),
            source.replace('mut current, current','mut Seed, current'),
            scalars.replace('mut next','mut input'),
            scalars.replace('mut next','mut i'),
            source.replace('mut current.Bump(3)','current.Bump(3)'),
            source.replace('mut current, current','mut current.x, current')
        ]) {
            await change(file,bad);
            assert.deepEqual(await highlights(),[]);
            if (bad.includes('mut result')) assert.equal(await hover('mut result'),undefined);
            assert.equal(latest.version,file.doc.version);
            assert(latest.diagnostics.length,bad);
        }
        await change(file,'// repaired 🎸\n'+source);
        await change(file,'',true);
        await target('Bump(3','Bump(int');
        assert.equal(await hover('CopyTo(mut result'),'Give · '+copy);
        assert((await highlights()).length);
        valid();

        const ordinary = await open('Ordinary.gv','int main(int mut){return mut;}');
        assert((await highlights(ordinary)).filter(t=>t.text==='mut').every(t=>t.kind===2));
        await change(file,'int main(int mut){return mut;}');
        assert.deepEqual((await highlights()).filter(t=>t.text==='mut').map(t=>t.kind),[2,2]);
        await target('mut;}','mut)');
        valid();
        const library = 'namespace Helpers; public void Increase(mut int a){a=a+1;}';
        const lib = await open('Increment.gv',library);
        const app = await open('Try.gv','namespace Trial; import Helpers; public int Start(int a){var copy=a; Increase(mut copy); return copy;}');
        assert((await send('givePackage',{textDocuments:[lib.doc,app.doc]})).valid);
        const imported = method=>query(method,app,'Increase(mut copy');
        const offered = async ()=>(await imported('completion')).find(i=>i.label==='Increase')?.detail;
        assert.equal(await offered(),'void Increase(mut int a)');
        assert.equal((await imported('definition')).uri,lib.doc.uri);
        await change(lib,library.replace('public','private'));
        assert.equal(await imported('definition'),null);
        assert.equal(await offered(),undefined);
        assert.deepEqual(await highlights(app),[]);
        await change(lib,'// moved\n'+library);
        assert.deepEqual((await imported('definition')).range.start,at(lib,'Increase('));
        assert.equal((await imported('hover')).contents.value,'Give · void Increase(mut int a)');
        // A valid binding restores each owner and keeps the two update
        // marks distinct from ordinary declarations and uses.
        const role = (text, anchor, kind, modifiers = 0) =>
            ({...at(app,anchor),text,kind,modifiers});
        assert.deepEqual(await highlights(app),[
            role('Start','Start(',3,2),role('a','a){',2,2),
            role('copy','copy=',1,2),role('a','a; Increase',2),
            role('Increase','Increase(',3),role('mut','mut copy',0),
            role('copy','copy);',1,1),role('copy','copy;}',1)
        ]);
    } finally {
        updates.off('update',listen);
        await send('givePackage',{textDocuments:[]});
    }
    console.log('PASS marked helper, receiver and writable parameter signatures, navigation, token roles and repair');
};
