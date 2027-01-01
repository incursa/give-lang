// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');

module.exports = async function recordRecovery({open, change, query, send, at}) {
    const pair = 'record Pair { int left; int right; public operation int Sum(){return self.left+self.right;} }';
    const source = `namespace Costs;
private ${pair}
private PairResult Try(int n){return Attempt(Pair(n, 12/n));}
private int Read(PairResult item){return item.value.left;}
public int main(int n){
    PairResult test = Try(n);
    var row = Pair(n, 1);
    return test.ok + test.error + Read(test) + Attempt(row).value.Sum()
        + Recover(Require(n>0, row), row).right + Require(n, row).left;
}`;
    let file = await open('Outcomes.gv',source,true);
    const hover = async key=>(await query('hover',file,key))?.contents.value;
    const fields = async key=>(await query('completion',file,key)).map(i=>i.label).sort();
    const signature = async key=>(await query('signatureHelp',file,key)).signatures[0].label;
    async function target(key,declaration,owner=file) {
        const location=await query('definition',file,key);
        assert.equal(location?.uri,owner.doc.uri,key);
        assert.deepEqual(location.range.start,at(owner,declaration),key);
    }

    for (const key of ['PairResult Try','PairResult item','PairResult test']) {
        assert.match(await hover(key),/int ok, int error, Pair value.*Contract/);
        assert.equal(await query('definition',file,key),null);
    }
    assert.equal(await hover('Attempt(Pair'),'Give · PairResult Attempt(Pair value)');
    const attempt = (await query('completion',file,'Attempt(Pair')).filter(i=>i.label==='Attempt');
    assert.deepEqual(attempt.map(i=>i.detail),['PairResult Attempt(Pair value)']);
    assert.equal(await signature('Pair(n, 12'),'PairResult Attempt(Pair value)');
    assert.equal(await signature('Require(n>'),'Pair Recover(Pair attempt, Pair fallback)');
    assert.equal(await hover('ok +'),'Give · int PairResult.ok');
    assert.equal(await hover('error +'),'Give · int PairResult.error');
    assert.match(await hover('value.left'),/Pair PairResult\.value.*failure raises Contract/);
    assert.equal(await query('definition',file,'value.left'),null);
    for (const key of ['ok +','value.left','value.Sum']) assert.deepEqual(await fields(key),['error','ok','value']);
    for (const key of ['left;}','Sum()\n','right +','left;\n}']) assert.deepEqual(await fields(key),['Sum','left','right']);
    await target('left;}','left; int');
    await target('Sum()\n','Sum(){');
    await target('right +','right; public');
    await target('left;\n}','left; int');

    await change(file,source.replace('12/n','missing'));
    assert.equal(await hover('value.left'),undefined);
    assert.deepEqual(await fields('ok +'),[]);
    assert.equal(await query('definition',file,'right +'),null);
    await change(file,'// moved 🎸\r\n'+source);
    await target('right +','right; public');

    // A choice joins the same outcome declaration on both arms. A record
    // can occupy the result name of an extended scalar, but never a core one.
    await change(file,`namespace Costs; private record Char { int left; } private record Box<T> { T item; }
public int main(int n){return (if(n>0){Attempt(Char(n))}else{Attempt(Char(0))}).value.left;}`);
    assert.match(await hover('value.left'),/Char CharResult\.value.*Contract/);
    await target('left;}','left; }');
    await change(file,source.replaceAll('Pair','Char').replace('12/n','missing'));
    assert.equal(await hover('value.left'),undefined);
    assert.deepEqual(await fields('value.left'),[]);
    await change(file,'char main(){return Attempt((char)65).value;}');
    assert.equal(await hover('value;}'),'Give · char CharResult.value');
    await change(file,'namespace Costs; private record Int {int left;} public int main(int n){return Attempt(n).value;}');
    assert.equal(await hover('value;}'),'Give · int IntResult.value');

    // A real declaration wins, even for a field called value.
    await change(file,`namespace Costs; private ${pair} private record PairResult { int value; }
public int main(int n){PairResult item=PairResult(n);return item.value+1;}`);
    assert.deepEqual(await fields('value+1'),['value']);
    assert.equal(await hover('value+1'),'Give · int PairResult.value');
    await target('value+1','value; }');
    await change(file,file.text.replace('PairResult(n)','Attempt(Pair(n,1))'));
    assert.equal(await hover('value+1'),undefined);
    assert.deepEqual(await fields('value+1'),[]);

    // A private namesake in another namespace cannot escape its owner.
    const library = 'namespace Model; public record Pair { int left; int right; } private record PairResult { int hidden; }';
    const model = await open('Model.gv',library);
    file = await open('Capture.gv',`namespace Costs; import Model;
public int Read(int n){var row=Pair(n,1);var capture=Attempt(row);
return capture.value.left + Recover(Require(n,row),row).right;}`);
    const bind = (...files)=>send('givePackage',{textDocuments:files.map(f=>f.doc)});
    assert((await bind(model,file)).valid);
    assert.equal(await hover('capture.value'),'PairResult capture');
    assert.deepEqual(await fields('value.left'),['error','ok','value']);
    await target('left +','left;',model);
    await target('right;}','right;',model);
    await change(model,library.replace('int left','int changed'));
    assert.equal(await hover('value.left'),undefined);
    assert.deepEqual(await fields('value.left'),[]);
    assert.equal(await query('definition',file,'left +'),null);
    await change(model,'// revised\n'+library);
    await target('left +','left;',model);
    await bind();
    console.log('PASS checked record recovery, payload navigation, private name collisions and repair');
};
