// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');

module.exports = async function failedConstants({open, change, query, send, check, at, issues, bind}) {
    const values = `namespace Inputs;
public record Item { int price; int hidden; }
public record Order { Item item; }
private int Cost(){return 4;}
public const Order Saved=Order(Item(Cost(),3));`;
    const main = 'public int main(){return Saved.item.price;}';
    const local = await open('Local.gv', values + '\n' + main, true);
    const describe = () => send('profile',{textDocument:local.doc, describeEntry:true,
        expectedManifest:JSON.stringify({schema:'give.project.v3', source:'Local.gv'})});

    function diagnostic(file, code, message, token) {
        const [d] = issues(file);
        assert.equal(d?.code, code, d?.message);
        assert.match(d.message, message);
        assert.deepEqual(d.range.start, at(file,token));
        assert(d.range.end.character > d.range.start.character);
    }
    async function projected(use, declaration) {
        await check(use,'Saved','Order','1 checked field',declaration,'Saved.item');
        for (const [token,field,description] of [['item.price','item;', 'Item Order.item'],
            ['price;}','price;', 'int Item.price']]) {
            const location = await query('definition',use,token);
            assert.equal(location?.uri,declaration.doc.uri);
            assert.deepEqual(location.range.start,at(declaration,field));
            assert.equal((await query('hover',use,token)).contents.value,'Give · ' + description);
        }
    }
    await projected(local,local);
    // Keep the source small. Fold to the exact line or UTF-8 limit, exceed
    // it without changing the declaration, then repair the producer.
    const lines = `namespace Local;
private lines Make(){var s=SplitLines(""); for(var i=0;i<16;i++){s=AppendLines(s,s);} return s;}
private const lines Saved=Make();
public int main(){return Count(Saved);}`;
    const text = `namespace Local;
private string Make(){var s="x"; for(var i=0;i<20;i++){s=s+s;} return s;}
private const string Saved=Make();
public int main(){return Length(Saved);}`;
    const quota = `namespace Local;
private int Make(){
    var b=Byte(1);
    for(var i=0;i<19;i++){b=ConcatBytes(b,b);}
    for(var j=0;j<90;j++){b=ReplaceByte(b,1,j);}
    return b[1];
}
private const int Saved=Make();
public int main(){return Saved;}`;
    for (const [valid,invalid,type,use,value,code,message] of [
        [lines,lines.replace('<16','<17'),'lines','Saved);','65536 lines · 262144 encoded bytes','GV2015',/65536 lines/],
        [text,text.replace('"x"','"é"'),'string','Saved);','1048576 UTF-8 bytes','GV2024',/1048576 bytes/],
        [quota.replace('<90','<2'),quota,'int','Saved;','1','GV2080',/--const-bytes/]
    ]) {
        await change(local,valid);
        await check(local,'Saved',type,value,local,use);
        await change(local,invalid);
        await assert.rejects(describe(),e=>e.code===-32803);
        diagnostic(local,code,message,'Make();');
        assert.equal((await query('hover',local,use)).contents.value,'Give · const ' + type + ' Saved');
        assert.equal((await query('completion',local,use)).find(c=>c.label==='Saved')?.documentation,undefined);
        await change(local,valid);
        await check(local,'Saved',type,value,local,use);
        assert.deepEqual(issues(local),[]);
        assert.equal((await describe()).output,'int');
    }

    for (const [expr,summary] of [
        ['NonEmpty(SplitLines(""))','0 lines · 0 encoded bytes'],
        ['SplitLines("")','1 line · 4 encoded bytes'],
        ['SplitLines("é\\r\\n🎸\\n")','3 lines · 18 encoded bytes']
    ]) {
        await change(local,`namespace Local; private const lines Saved=${expr}; public int main(){return Count(Saved);}`);
        await check(local,'Saved','lines',summary,local,'Saved);');
    }

    const owner = await open('Values.gv',values);
    const use = await open('Client.gv','namespace Use; import Inputs; ' + main);
    const plan = await bind(owner,use);
    const original = await plan();
    assert.deepEqual(original.entries,['Use.main']);
    await projected(use,owner);
    const moved = '// moved\n' + values.replace('return 4','return 8');
    await change(owner,moved);
    const current = await plan();
    assert.notEqual(current.bytes,original.bytes);
    await projected(use,owner);
    // A checked record can freeze a lines field, including a deferred
    // alternative that would fail if selected.
    const nested = values.replace('int hidden;', 'lines hidden; requires Valid;')
        .replace('public record Order', 'private bool Valid(int price, lines hidden){return Count(hidden)==1;}\npublic record Order')
        .replace('Cost(),3', 'Cost(),if(false){SplitLines(FormatInt(1/0))}else{SplitLines("")}');
    await change(owner,nested);
    await projected(use,owner);
    const frozen = await plan();
    assert.deepEqual(frozen.entries,['Use.main']);

    // Publishing the whole constant checks even the unobserved nested
    // field. An unselected read still makes the build closure impure.
    for (const [bad,reason] of [
        [values.replace('Cost(),3','Cost(),1/0'), /DivisionByZero/],
        [nested.replace('==1','==2'), /Contract/],
        [nested.replace('if(false)','if(true)'), /DivisionByZero/],
        [values.replace('Inputs;', 'Inputs; read int Fetch();')
            .replace('return 4','return if(false){Fetch()}else{4}'), /host bindings/]
    ]) {
        const stale = [{...owner.doc},use.doc];
        await change(owner,bad);
        await change(owner,nested,true);
        await assert.rejects(plan(stale),e=>e.code===-32801);
        await assert.rejects(plan(),e=>e.code===-32602);
        diagnostic(owner,'GV2015',reason,'Order(Item');
        assert(!(await query('completion',use,'Saved.item')).some(c=>c.label==='Saved'));
        for (const token of ['Saved.item','item.price','price;}']) {
            assert.equal(await query('hover',use,token),null);
            assert.equal(await query('definition',use,token),null);
        }
        await change(owner,nested);
        await change(owner,bad,true);
        await projected(use,owner);
        assert.deepEqual(issues(owner),[]);
        assert.deepEqual(await plan(),frozen);
    }
    // A source-only edit changes a folded alias in another namespace.
    // The consumer version stays fixed through failure and recovery.
    const inputs = `namespace Inputs;
private lines Make(){return SplitLines("a");}
public const lines Rows=Make();`;
    const rows = await open('Rows.gv',inputs);
    const client = await open('Size.gv',`namespace Size;
import Inputs;
private const lines Cached=Rows;
public int SizeOf(){return Count(Cached);}`);
    const size = await bind(rows,client);
    const alias = async summary => {
        await check(client,'Rows','lines',summary,rows,'Rows;');
        await check(client,'Cached','lines',summary,client,'Cached);');
    };
    await alias('1 line · 5 encoded bytes');
    const single = await size();
    const multi = inputs.replace('"a"','"ab\\nc"');
    await change(rows,multi);
    await alias('2 lines · 11 encoded bytes');
    const two = await size();
    assert.notEqual(two.bytes,single.bytes);
    await change(rows,inputs.replace('"a"','FormatInt(1/0)'));
    await change(rows,multi,true);
    await assert.rejects(size(),e=>e.code===-32602);
    diagnostic(rows,'GV2015',/DivisionByZero/,'Make();');
    assert.equal(await query('hover',client,'Rows;'),null);
    assert.equal((await query('hover',client,'Cached);')).contents.value,'Give · const lines Cached');
    assert.equal((await query('completion',client,'Cached);')).find(c=>c.label==='Cached')?.documentation,undefined);
    await change(rows,multi);
    await alias('2 lines · 11 encoded bytes');
    assert.deepEqual(issues(rows),[]);
    assert.deepEqual(await size(),two);
    console.log('PASS nested constant navigation, frozen lines, aliases, quotas, host refusal and stale package repair');
};
