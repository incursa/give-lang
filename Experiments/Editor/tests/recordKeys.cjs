// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const assert = require('node:assert/strict');
const path = require('node:path');
const fs = require('node:fs');

module.exports = async function recordKeys({open,change,bind,ask,marks,withdrawn,issues,site,pin}) {
    const libs = path.resolve(__dirname,'../../../examples/collections');
    const typed = libs+'/inventory/bins/typed/';
    const ids = await open(typed+'Locations'), stock = await open(typed+'Stock');
    const rest = [stock,await open(libs+'/inventory/bins/Desk'),await open(libs+'/Dictionary'),
        await open(libs+'/inventory/Length')], all = [ids,...rest];
    const plain = ids.text, indexed = fs.readFileSync(typed+'frozen/Locations.gv','utf8');
    const at = (src,part,word) => site(src,part,word).range.start;
    const declaration = 'BinId { int number';
    const request = (name,f,position,args={})=>ask(name,f,{position,...args});
    async function references(f,position,targets) {
        for(const includeDeclaration of [true,false]) {
            const found=await request('references',f,position,{context:{includeDeclaration}});
            const expected=includeDeclaration?targets:targets.slice(1);
            assert.equal(found.length,expected.length,JSON.stringify(found));
            assert.deepEqual(new Set(found), new Set(expected));
        }
    }
    async function checked(clauses) {
        const own=await marks(ids);
        await own(declaration,'number','property',6);
        await own('ShelfId { int number','number','property',6);
        await own('bool Valid(int number','number','parameter',2);
        const targets=[site(ids,declaration,'number')];
        for(const kind of clauses) {
            const clause=kind+'(number)';
            const word=at(ids,clause,kind), field=at(ids,clause,'number');
            await own(clause,kind,'keyword',0);
            await own(clause,'number','property',4,ids,declaration);
            assert.match((await request('hover',ids,word)).contents.value,/BinId\.number/);
            assert.match((await request('hover',ids,field)).contents.value,new RegExp(kind+' field'));
            assert.equal(await request('definition',ids,word),null);
            assert.equal(await request('prepareRename',ids,field),null);
            targets.push(site(ids,clause,'number'));
        }
        targets.push(site(stock,'bin.number','number'));
        await references(ids,targets[1].range.start,targets);
        await references(stock,targets.at(-1).range.start,targets);
        await (await marks(stock))('bin.number','number','property',4,ids,declaration);
        // The parameter belongs to Lookup. A second local named bin in Position
        // must never be pulled into the requires clause's reference set.
        await (await marks(stock))('bin.number','bin','parameter',0,stock,'BinId bin)');
        await references(stock,at(stock,'bin.number','bin'),
            [site(stock,'BinId bin)','bin'),site(stock,'bin.number','bin'),site(stock,'cuts, bin,','bin')]);
    }
    assert((await bind(all)).valid);
    await checked(['equality']);
    await change(ids,plain.replace('equality(number)','equality(num)'));
    await withdrawn(all);
    const partial=site(ids,'equality(num)','num');
    assert(issues.get(ids.uri).some(d=>d.code==='GV2131'&&
        d.range.start.character===partial.range.start.character),JSON.stringify(issues.get(ids.uri)));
    assert.equal(await request('definition',ids,partial.range.start),null);
    const choices=await request('completion',ids,partial.range.end);
    assert.deepEqual(choices.map(c=>c.label),['number']);
    assert.deepEqual(choices[0].textEdit,{range:partial.range,newText:'number'});
    await withdrawn(all);
    await change(ids,indexed);
    await checked(['equality','ordinal']);
    await change(ids,indexed.replace('ordinal(number)','ordinal(n)'));
    await withdrawn(all);
    assert(issues.get(ids.uri).some(d=>d.code==='GV2132'));
    await change(ids,plain.replace('equality(number);',''));
    await withdrawn(all);
    assert(issues.get(stock.uri).some(d=>d.code==='GV2089'),JSON.stringify(issues.get(stock.uri)));
    const moved='// 📐\r\n'+indexed.replace(/\n/g,'\r\n');
    await change(ids,moved);
    await checked(['equality','ordinal']);
    const module=pin(moved,ids.manifest,'Locations');
    assert((await bind(rest,module)).valid);
    await (await marks(stock))('bin.number','number','property',4,module,declaration);
    await references(stock,at(stock,'bin.number','number'),
        [site(module,declaration,'number'),site(stock,'bin.number','number')]);

    const solo=await open(typed+'Counter');
    await change(solo,'record Token { int id; equality /* tag */ (id); ordinal(id); }'+
        'int equality(int n){return n;} int ordinal(int n){return n;} '+
        'int main(int n){return equality(ordinal(Token(n).id));}');
    const local=await marks(solo);
    for(const name of ['equality','ordinal']) {
        const call=name==='equality'?'equality(ordinal':'ordinal(Token';
        await local(call,name,'function',0,solo,'int '+name+'(');
    }
    await local('equality /* tag */','equality','keyword',0);
    await local('/* tag */ (id)','id','property',4,solo,'int id;');
    await local('ordinal(id)','ordinal','keyword',0);
    const highlights=await request('documentHighlight',solo,at(solo,'ordinal(id)','id'));
    assert.deepEqual(highlights.map(h=>h.kind),[3,2,2,2]);
    await change(solo,'record equality{int ordinal;} record Box{equality code;} '+
        'int main(int n){return Box(equality(n)).code.ordinal;}');
    const contextual=await marks(solo);
    await contextual('equality code','equality','type',0,solo,'record equality');
    await contextual('int ordinal','ordinal','property',6);
    await change(solo,'int first(int n) requires(n > 0) { return n; } '+
        'int main(int n) requires(n > 1) { return first(n); }');
    await (await marks(solo))('n > 0','n','parameter',0,solo,['first(','n)']);
    await (await marks(solo))('n > 1','n','parameter',0,solo,['main(','n)']);
    console.log('PASS equality and ordinal owner, references, completion, diagnostics, repair, pins and contextual names');
};
