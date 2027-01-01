// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');

module.exports = async function loopUpdates({edit,query,request,tokens,apply,at,rename}) {
    const hover = async (key,delta=0)=>(await query('hover',key,delta))?.contents.value;
    const fixes = (range,extra={})=>request('codeAction',{range,context:{diagnostics:[],only:['quickfix']},...extra});
    const refs = async (key,includeDeclaration=true)=>
        (await request('references',{position:at(key),context:{includeDeclaration}})).map(r=>r.range);
    const operators = async ()=>(await tokens()).filter(t=>t[1]==='operator').map(t=>t[0]);

    // Tail transfers are implemented as a loop. Editor identities must
    // continue to refer only to the source declaration and its arguments.
    const tail = 'int Visit(int left,int subtotal){if(left<=0){return subtotal;}return Visit(left-1,subtotal+left);}\n' +
        'int main(int n){return Visit(n,3);}';
    await edit(tail);
    assert.deepEqual((await query('definition','Visit(left-1')).range.start,at('Visit(int'));
    assert.deepEqual((await refs('Visit(left-1')).map(r=>r.start),[at('Visit(int'),at('Visit(left-1'),at('Visit(n')]);
    assert.equal((await refs('left<=0')).length,4);
    assert.match(await hover('subtotal+'), /int subtotal/);
    // This is still a parameter, even though the evaluator uses a
    // synthetic loop local. F2 follows the ordinary local-only rule.
    assert.equal(await query('prepareRename','left-1'),null);
    await assert.rejects(rename('left-1','remaining'),/Choose a local/);
    await edit(tail.replaceAll('left','remaining'));
    assert.equal((await refs('remaining-1')).length,4);
    const cycle = (await edit(tail.replace('left-1','left+1'),false)).find(d=>d.code==='MS5110');
    assert.deepEqual(cycle.range.start,at('Visit(left+1'));
    await edit(tail);
    assert.deepEqual((await query('definition','Visit(n')).range.start,at('Visit(int'));

    const cursor = 'int main(int n){var p=0;while (p<n && p<40) {if(p==2){p+=2;continue;}p++;}return p;}';
    await edit(cursor);
    assert.match(await hover('while'), /Advance the int cursor/);
    assert.match(await hover('p<n'), /int p/);
    assert((await tokens()).some(([name,kind])=>name==='while' && kind==='keyword'));
    assert.deepEqual((await query('definition','p+=2')).range.start,at('p=0'));
    assert.equal((await refs('p<n')).length,7);
    const choices=(await query('completion','p+=2;',5)).map(c=>c.label);
    for(const choice of ['break','continue','while','for']) assert(choices.includes(choice),choice);
    const stalled=cursor.replace('p+=2;','');
    const issue=(await edit(stalled,false)).find(d=>d.code==='GV2139');
    assert.deepEqual(issue.range.start,at('continue'));
    await edit(cursor);
    assert.deepEqual((await query('definition','p++')).range.start,at('p=0'));
    const stride='int main(int n){var p=0;while(p<8){var width=n-p;if(width<=0){break;}p+=width;}return p;}';
    await edit(stride);
    assert.deepEqual((await query('definition','width;')).range.start,at('width=n'));
    assert.equal((await refs('width<=')).length,3);
    const missing=await edit(stride.replace('width<=0','width<0'),false);
    assert.deepEqual(missing.find(d=>d.code==='GV2139').range.start,at('p+='));
    await edit(stride);
    assert.deepEqual((await query('definition','width;')).range.start,at('width=n'));
    await edit('int main(int n){var k=1;for(var i=n;i<8;i++){k++;}return k;}');
    assert.match(await hover('for'), /starting index/);
    await edit('int while(int k){return k+2;} int main(int n){return while(n);}');
    assert.deepEqual((await query('definition','while(n)')).range.start,at('while(int'));
    assert(!(await tokens()).some(([word,kind])=>word==='while' && kind==='keyword'));

    // Each update reads the old value and replaces it at one source occurrence.
    const ops = ['++','--','+=','-=','*=','/=','%=','|=','&=','^=','<<=','>>=','>>>='];
    const basic = 'int main(int n){int x=n;x++;x--;x+=x+2;x-=3;x*=4;x/=2;x%=7;x|=1;x&=7;x^=1;x<<=1;x>>=1;x>>>=1;return x;}';
    await edit(basic);
    assert.deepEqual(await operators(),ops);
    const sites = await refs('x++');
    assert.deepEqual(sites.map(r=>r.start.character),Array.from(basic.matchAll(/x/g),m=>m.index));
    assert.deepEqual(await refs('x>>>=',false),sites.slice(1));
    const highlights = await query('documentHighlight','x+=');
    assert.deepEqual(highlights.map(h=>h.range),sites);
    assert.deepEqual(highlights.filter(h=>h.kind===2).map(h=>h.range.start),[at('x+2'),at('x;')]);
    assert.equal((await tokens()).filter(([name,,mod])=>name==='x' && mod===1).length,ops.length);
    for (const op of ops) {
        const key = 'x'+op;
        assert.deepEqual((await query('definition',key)).range.start,at('x=n'));
        const info = await query('hover',key,1);
        assert.deepEqual(info.range,{start:at(key,1),end:at(key,op.length+1)});
        assert(!info.contents.value.includes('literal'));
        assert.deepEqual(await query('hover',key,op.length),info);
    }
    const [change] = (await rename('x--','balance')).documentChanges;
    assert.deepEqual(change.edits.map(e=>e.range),sites);
    assert.equal(apply(change.edits),basic.replaceAll('x','balance'));
    await edit(apply(change.edits));
    await assert.rejects(rename('balance%=','n'),e=>e.code===-32803);
    await edit('text main(int n){var s="";s+=n;return s;}');
    assert.deepEqual(await operators(),['+=']);
    assert.match(await hover('+=',1),/FormatInt/);
    const cents = 'record Cents{int units;public static Cents operator +(Cents a,Cents b){return Cents(a.units+b.units);}} ' +
        'int main(int n){var p=Cents(n);p+=Cents(1);return p.units;}';
    await edit(cents);
    assert.match(await hover('+=',1),/Cents\.operator/);
    const overload=await query('definition','+=');
    assert.deepEqual(overload.range.start,at('+(Cents'));
    assert.deepEqual(await query('definition','+=',1),overload);
    await edit('int main(int n){int x=n;x=x + +n;return x;}');
    assert.deepEqual(await operators(),[]);
    assert((await edit('text main(){var s="a";s++;return s;}',false)).some(d=>d.code==='GV2121'));
    assert.deepEqual(await tokens(),[]);
    assert.equal(await hover('++',1),undefined);

    await edit('int main(text s){var x=0;foreach(',false);
    assert.deepEqual((await query('completion','foreach(',8)).map(i=>i.label).sort(),['char','int','var']);
    const nested = 'int main(text s,bytes b){var x=0;foreach(char c in s){foreach(int item in b){x+=item;}x+=(int)c;}return x;}';
    await edit(nested);
    assert.match(await hover('char c'),/declared char c.*Unicode scalar/);
    assert.match(await hover('int item'),/declared int item.*byte/);
    assert.deepEqual((await query('definition','c;')).range.start,at('c in'));
    assert.deepEqual((await query('definition','item;')).range.start,at('item in'));
    assert.deepEqual((await refs('x+=')).map(r=>r.start),[at('x=0'),at('x+=item'),at('x+=(int)'),at('x;')]);
    assert.deepEqual((await query('completion','foreach(',8)).map(i=>i.label).sort(),['char','int','var']);
    await assert.rejects(rename('c in','item'),e=>e.code===-32803);
    assert.deepEqual((await tokens()).filter(t=>t[1]==='type').map(t=>t[0]),['char','int']);
    const [row] = (await rename('item;','octet')).documentChanges;
    assert.equal(apply(row.edits),nested.replaceAll('item','octet'));
    await edit(apply(row.edits));
    const [letter] = (await rename('c in','letter')).documentChanges;
    assert.equal(apply(letter.edits),nested.replaceAll('item','octet').replace('c in','letter in').replace('c;','letter;'));
    await edit(apply(letter.edits));
    const sibling='int main(text s,bytes b){int y=0;foreach(var k in s){y+=(int)k;}foreach(var k in b){y+=k;}return y;}';
    await edit(sibling);
    assert.equal(await hover('k in s'),'char k');
    assert.equal(await hover('k in b'),'int k');
    const [second]=(await rename('k in b','octet')).documentChanges;
    assert.equal(apply(second.edits),sibling.replace('k in b','octet in b').replace('y+=k','y+=octet'));
    await edit(apply(second.edits));
    await edit('int main(int n){int x=0;for(int i=0;i<n;i++){x++;}return x;}');
    assert.deepEqual((await query('completion','for(',4)).map(i=>i.label).sort(),['int','var']);
    assert.deepEqual(await operators(),['++']);
    assert.equal((await refs('i++')).length,3);

    // Check the projected one-state loop and a nested block loop. Only the
    // annotation gets replaced, preserving comments and the current version.
    const simple = 'int main(text s){var x=0;foreach(int /* 💡 */ c in s){x++;}return x;}';
    for (const [source,wrong,right,name] of [[simple,'int /*','char','c'],[nested.replace('int item','char item'),'char item','int','item']]) {
        const [issue]=await edit(source,false);
        assert.equal(issue.code,'GV2034');
        assert.deepEqual(issue.range,{start:at(wrong),end:at(wrong,wrong.indexOf(' '))});
        assert.match(await hover(name+' in'),/unverified/);
        assert.match(await hover(wrong),/unverified/);
        assert.deepEqual(await tokens(),[]);
        assert.equal(await query('prepareRename',name+' in'),null);
        const [fix]=await fixes(issue.range);
        assert.equal(fix.title,'Infer the foreach item type with var');
        const [update]=fix.edit.documentChanges;
        assert.deepEqual(update.edits,[{range:issue.range,newText:'var'}]);
        const repaired=apply(update.edits);
        await edit('// shifted\r\n'+repaired);
        assert.match(await hover('var '+wrong.slice(wrong.indexOf(' ')+1)),new RegExp('inferred '+right+' '+name));
        assert((await operators()).length>0);
        await assert.rejects(fixes(issue.range,{textDocument:update.textDocument}),e=>e.code===-32801);
    }
    for (const bad of [
        simple.replace('in s','in 9'),
        simple.replace('return x','return false'),
        'int main(){var n=3;n+=" coins";return n;}',
        'int main(){var x=0;for(var i=0;i<true;i++){x++;}return x;}',
        'int main(text s){var x=0;foreach(var c in s){c++;}return x;}'
    ]) {
        const issues=await edit(bad,false);
        for (const issue of issues) assert.deepEqual(await fixes(issue.range),[],bad);
    }
    console.log('PASS compound operator ranges, single-site references and rename, nested foreach bindings, guarded type fixes and stale withdrawal');
};
