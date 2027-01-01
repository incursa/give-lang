// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');

// These sources live only in editor buffers. Use the same explicit request
// as the byte-table checker, with no project, provider or approved query.
module.exports = async function frozenCollections(session, updates) {
    const doc={uri:'file:///offline/frozen/Typed.gv',version:1,selection:'auto'};
    const manifest=JSON.stringify({schema:'give.project.v3',source:'Typed.gv'});
    const squares=`namespace Demo;
private const FrozenArray Squares = FreezeArray(10, Square);
private int Square(int i){return i*i;}
public int main(int n){return Squares[n];}`;
    const rates=`namespace Demo;
private const FrozenSet Zebra = FreezeSet(5, Key);
private const FrozenMap A = FreezeMap(5, Key, Value);
private int Key(int i){return 2*i+1;}
private int Value(int i){return 100+i;}
public int main(int n){return if(Contains(Zebra,n)){A[n]}else{Count(A)};}`;
    const prices=`namespace Shop;
private record Rate { int value; string currency; requires Valid; }
private bool Valid(int value, string currency){return value>0;}
private const FrozenArray Prices = FreezeArray(10, Item);
private Rate Item(int i){return Rate(10+i,"USD");}
public int main(int n){return Prices[n].value;}`;
    let source=squares, latest;
    const watch=p=>{if(p.uri===doc.uri) latest=p;};
    const send=(name,args={})=>session.sendRequest('monadsharp/'+name,{textDocument:doc,...args});
    const check=(expectedManifest=null)=>send('checkFrozen',{expectedManifest});
    function at(token) {
        const offset=source.indexOf(token);
        assert.notEqual(offset,-1,token);
        const lines=source.slice(0,offset).split('\n');
        return {line:lines.length-1,character:lines.at(-1).length};
    }
    const query=(method,token)=>session.sendRequest('textDocument/'+method,{textDocument:doc,position:at(token)});
    const hover=async token=>(await query('hover',token))?.contents.value;
    const definition=async (token,target)=>assert.deepEqual((await query('definition',token))?.range.start,at(target),token);
    const edit=async text=>{
        source=text;
        ++doc.version;
        await session.sendNotification('textDocument/didChange',{textDocument:doc,contentChanges:[{text}]});
    };
    async function pending() {
        assert.equal(await send('profile'),'give-frozen');
        assert.equal(latest.version,doc.version);
        assert.equal(latest.diagnostics[0]?.code,'GVFROZENCHECK',JSON.stringify(latest.diagnostics));
    }
    async function valid(tables=1,project=null) {
        assert.deepEqual(await check(project),{uri:doc.uri,version:doc.version,tables,valid:true},JSON.stringify(latest));
        assert.deepEqual(latest.diagnostics,[]);
    }
    async function refuse() {
        for (const method of ['run','profile'])
            await assert.rejects(send(method,{expectedManifest:null,describeEntry:true}),e=>e.code===-32803 && /give freeze/.test(e.message));
    }
    updates.on('update',watch);
    try {
        await session.sendNotification('textDocument/didOpen',{textDocument:{...doc,text:source,languageId:'monadsharp'}});
        await pending();
        assert.equal(await hover('Squares[n]'),'Give · const FrozenArray Squares');
        await refuse();
        await valid();
        assert.equal(await hover('Squares[n]'),'Give · 10 rows · element int · 84 encoded bytes · const FrozenArray Squares');
        assert.match(await hover('[n]'),/int · frozen array/);
        await definition('Squares[n]','Squares =');
        await definition('Square);','Square(int');
        const position=(await query('completion','n]')).map(c=>c.label);
        assert(position.includes('^') && !position.includes('..'));
        await refuse();

        await edit(squares.replace('return Squares[n];',
            'var total=0;for(var i=0;i<n;i++){total=total+Squares[i];}return total;'));
        await pending();
        await valid();
        await definition('Squares[i]','Squares =');
        await edit(squares.replace('Squares[n]','Squares[^1]'));
        await valid();
        assert.match(await hover('^1'),/last frozen array element/);

        await edit(rates);
        await pending();
        await valid(2);
        assert.match(await hover('Zebra,n'),/5 rows · key int · 64 encoded bytes/);
        assert.match(await hover('A[n]'),/5 rows · key int → int · 84 encoded bytes/);
        assert.match(await hover('[n]'),/int · frozen map lookup by int key/);
        assert.match(await hover('Count(A)'),/int Count\(FrozenMap table\)/);
        assert.match(await hover('Contains('),/bool Contains\(FrozenSet table, int key\)/);
        assert(!(await query('completion','n]')).some(c=>c.label==='^' || c.label==='..'));
        await definition('A[n]','A =');
        await definition('Zebra,n','Zebra =');
        await definition('Key, Value','Key(int');
        await definition('Value);','Value(int');
        assert.equal((await query('signatureHelp','Value);')).activeParameter,2);
        await edit(rates.replace('Key, Value','((Key)), (Value)').replace('Contains(Zebra,n)','Contains((A),n)'));
        await valid(2);
        await definition('Value))','Value(int');
        assert.match(await hover('Contains('),/FrozenMap table, int key/);

        await edit(rates.replace('int Key(int i){return 2*i+1;', 'string Key(int i){return FormatInt(i);')
            .replace('int main(int n)','int main(string n)').replace('Count(A)','Count(Zebra)'));
        await valid(2);
        assert.match(await hover('[n]'),/frozen map lookup by string key/);
        assert.match(await hover('Count(Zebra)'),/int Count\(FrozenSet table\)/);
        assert.match(await hover('Contains('),/FrozenSet table, string key/);

        await edit(squares.replace('10, Square', '0, Square').replace('private int Square',
            'private const FrozenArray Alias=FreezeArray(0, Square); private int Square')
            .replace('Squares[n]','Count(Alias)'));
        await valid(2);
        assert.match(await hover('Squares ='),/0 rows · element int · 44 encoded bytes/);
        assert.match(await hover('Alias)'),/0 rows · element int · 44 encoded bytes/);
        await definition('Alias)','Alias=');

        await edit(prices);
        await valid();
        assert.match(await hover('Prices[n]'),/10 rows · element Rate · \d+ encoded bytes/);
        assert.match(await hover('[n]'),/Rate · frozen array/);
        await definition('value;}','value; string');
        assert.match(await hover('value;}'),/int Rate.value/);
        const stale={...doc};
        await edit(prices.replace('value>0','value>10'));
        await pending();
        assert.equal(await hover('Prices[n]'),'Give · const FrozenArray Prices');
        await assert.rejects(send('checkFrozen',{textDocument:stale,expectedManifest:null}),e=>e.code===-32801);
        assert.equal((await check()).valid,false);
        assert.equal(latest.diagnostics[0]?.code,'GV2088',JSON.stringify(latest));
        assert.equal(await hover('[n]'),undefined);
        await edit('// repaired 🎯\r\n'+prices.replace('10, Item','1, Item'));
        await valid();
        assert.match(await hover('Prices[n]'),/1 row · element Rate/);
        await definition('Item);','Item(int');

        for (const text of [
            rates.replace('2*i+1','0'),
            rates.replace('A[n]','Zebra[n]'),
            rates.replace('A[n]','A[^1]'),
            squares.replace('namespace Demo;', 'namespace Demo; import Give.Console;'),
            squares.replace('i*i','Count(Squares)'),
            squares.replace('10, Square','1/0, Square'),
            squares.replace('10, Square','-1, Square'),
            squares.replace('10, Square','1048577, Square'),
            squares.replace('10, Square','10, Unknown'),
            squares.replace('private const FrozenArray', 'private const FrozenBytes B=FreezePages(1,P); '+
                'private bytes P(int n){return Byte(n);} private const FrozenArray')
        ]) {
            await edit(text);
            await pending();
            const result=await check();
            assert(!result.valid && result.tables===0 && latest.diagnostics.length,text);
            await refuse();
        }
        await edit(squares);
        await valid();
        await send('giveProject',{manifest:'{}'});
        assert(!(await check('{}')).valid);
        assert.equal(latest.diagnostics[0].code,'GVEDITOR');
        assert.equal(await hover('Squares[n]'),'Give · const FrozenArray Squares');
        await send('giveProject',{manifest});
        await pending();
        await assert.rejects(check(),e=>e.code===-32801);
        await valid(1,manifest);
        await assert.rejects(send('profile',{expectedManifest:manifest,describeEntry:true}),e=>e.code===-32803);
        await send('giveProject',{manifest:null});
        const pkg=await send('givePackage',{textDocuments:[doc],library:{modules:[],recordEntries:[]}});
        assert(!pkg.valid);
        await assert.rejects(check(),e=>e.code===-32803);
        await send('givePackage',{textDocuments:[]});
        await pending();
        assert.equal(await hover('Squares[n]'),'Give · const FrozenArray Squares');
        await edit('namespace Shadow; private record FrozenArray { int value; } '+
            'private const FrozenArray A=FrozenArray(7); public int main(){return A.value;}');
        assert((await send('giveProject',{manifest})).valid,JSON.stringify(latest));
        assert.equal(await send('profile'),'give');
        await assert.rejects(check(manifest),e=>e.code===-32803);
        console.log('PASS explicit typed frozen checks, ordered schemas, producers, record lookup, stale binding and repair');
    } finally {
        updates.off('update',watch);
        await session.sendNotification('textDocument/didClose',{textDocument:doc});
        await assert.rejects(send('profile'),e=>e.code===-32602);
    }
};
