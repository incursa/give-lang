// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const path = require('node:path');

module.exports = async function alternativeOwners({open,change,bind,ask,marks,withdrawn,issues,site,pin}) {
    const folder = path.resolve(__dirname,'../../ArrayChecks/alternatives');
    const lex=await open(folder+'/Lexemes'), reader=await open(folder+'/Reader'), client=await open(folder+'/Analyze');
    const all=[lex,reader,client], clients=[reader,client];
    const original=lex.text;
    const location=(file,fragment,word)=>site(file,fragment,word).range.start;
    const integer=location(reader,'Integer(n)','Integer');
    const definition='Integer(int value)';
    async function verify(owner,editable) {
        const own=await marks(reader);
        await own('Integer(n)','Integer','function',0,owner,definition);
        await own('Name(text)','Name','function',0,owner,'Name(string');
        await own('Kind.Name','Kind','type',0,owner,'union Kind');
        await own('Kind.Name','Name','function',0,owner,'Name(string');
        await own('kind switch','switch','keyword',0);
        await own('=> n,','n','variable',0,reader,['Integer(n)','(n)']);
        await navigation(owner,editable);
    }
    const signature=()=>ask('signatureHelp',reader,{position:location(reader,'Kind.Name("updated")','"updated"')});
    async function navigation(owner,editable) {
        const position=location(reader,'Integer(n)','Integer');
        assert.deepEqual(await ask('definition',reader,{position}),site(owner,definition,'Integer'));
        assert.deepEqual(await ask('definition',reader,{position:location(reader,'Kind.Name','Name')}),
            site(owner,'Name(string','Name'));
        assert.match((await signature()).signatures[0].label,/Kind\.Name\(string text\)/);
        const hint=await ask('hover',reader,{position});
        assert.match(hint.contents.value,/Kind\.Integer\(int value\)/);
        const name=location(reader,'Name(text)','Name');
        const references=await ask('references',reader,{position:name,context:{includeDeclaration:true}});
        const targets=[site(owner,'Name(string','Name'),site(reader,'Name(text)','Name'),site(reader,'Kind.Name','Name')];
        if(editable) targets.push(site(owner,'Kind.Name','Name'));
        assert.deepEqual(new Set(references),new Set(targets));
        assert.equal(await ask('prepareRename',reader,{position:name}),null);
    }

    assert.equal((await bind(all)).valid,true);
    await verify(lex,true);
    const changed=original.replace('End();','End(); Unknown();');
    await change(lex,changed);
    await withdrawn(all);
    assert(issues.get(reader.uri).some(d=>d.code==='GV2136' && d.message.includes('Unknown')));
    assert.equal(await ask('definition',reader,{position:integer}),null);
    await change(lex,original);
    await verify(lex,true);
    const sealed=pin(original,lex.manifest,'Lexemes');
    assert.equal((await bind(clients,sealed)).valid,true);
    await verify(sealed,false);
    const fresh=pin('// moved 📦\r\n'+original,lex.manifest,'Lexemes');
    assert.equal((await bind(clients,fresh)).valid,true);
    await verify(fresh,false);
    const incompatible=pin(changed,lex.manifest,'Lexemes');
    assert.equal((await bind(clients,incompatible)).valid,false);
    await withdrawn(clients);
    assert.equal(await ask('definition',reader,{position:integer}),null);

    // Recheck the same caller after the owner moves or loses its binding.
    // Its checked navigation stays available beyond the coloring limit.
    await change(reader,reader.text.replace('public int Total',require('./wideUnionSource.cjs')+'public int Total'));
    const position=location(reader,'Integer(n)','Integer');
    async function unavailable() {
        await withdrawn(clients);
        assert.equal(await ask('definition',reader,{position}),null);
        assert.equal(await ask('hover',reader,{position}),null);
        assert.equal(await signature(),null);
        assert.deepEqual(await ask('references',reader,{position,context:{includeDeclaration:true}}),[]);
    }
    assert.equal((await bind(all)).valid,true);
    await navigation(lex,true);
    await change(lex,changed);
    await unavailable();
    await change(lex,'// moved owner\r\n'+original);
    await navigation(lex,true);
    assert.equal((await bind(clients,sealed)).valid,true);
    await navigation(sealed,false);
    assert.equal((await bind(clients,incompatible)).valid,false);
    await unavailable();
    assert.equal((await bind(clients,fresh)).valid,true);
    await navigation(fresh,false);

    const source = path.resolve(__dirname,'../../ArrayChecks/parcels');
    const loads=await open(source+'/Loads'), price=await open(source+'/Price'), travel=await open(source+'/Travel');
    const dispatch=[price,travel];
    async function checkGoods(owner) {
        const own=await marks(price);
        await own('PickUp(goods)','PickUp','function',0,owner,'PickUp(Parcel[]');
        await own('Charge(goods)','goods','variable',0,price,'PickUp(goods)');
        await own('stop.freight','stop','variable',0,price,'Drop(stop)');
        const readonly=4;
        await own('stop.freight','freight','property',readonly,owner,'Parcel[] freight');
        await own('stop.fee','fee','property',readonly,owner,'int fee');
        await own('fees[0]','fees','variable',0,price,'Adjust(fees)');
        const hover=async (expr,name)=>(await ask('hover',price,{position:location(price,expr,name)})).contents.value;
        assert.match(await hover('PickUp(goods)','PickUp'),/Consignment\.PickUp\(Parcel\[\] goods\)/);
        assert.match(await hover('Charge(goods)','goods'),/Parcel\[\] goods/);
        assert.match(await hover('fees[0]','fees'),/int\[\] fees/);
    }
    assert.equal((await bind([loads,...dispatch])).valid,true);
    await checkGoods(loads);
    const packed=pin('// shifted\n'+loads.text,loads.manifest,'Loads');
    assert.equal((await bind(dispatch,packed)).valid,true);
    await checkGoods(packed);
    const before=price.text;
    await change(price,before.replace('Charge(goods)','Charge(fees)'));
    await withdrawn(dispatch);
    await change(price,before);
    await checkGoods(packed);
    console.log('PASS closed union ownership, source edits, pins, shifted definitions, diagnostics and withdrawal');
};
