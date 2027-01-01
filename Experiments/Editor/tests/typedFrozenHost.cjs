// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');

const catalog = `namespace Shop;
private record Price { int cents; string currency; requires Valid; }
private bool Valid(int cents, string currency){return cents>0;}
private int Key(int i){return i+10;}
private Price Quote(int i){return Price(10+i,"USD");}
private const FrozenMap Prices = FreezeMap(4, Key, Quote);
private const FrozenSet Listed = FreezeSet(4, Key);
public int main(int sku){
    return if(Contains(Listed,sku)){Prices[sku].cents}else{-1};
}`;

// Only the explicit command may publish checked schemas. URI, editor version
// and document text are unchanged by success, failure or provider requests.
module.exports = async function typedFrozenHost(api, until) {
    const root = path.resolve(__dirname,'../../..');
    const inventory = await fs.readFile(path.join(root,'examples/tables/Inventory.gv'),'utf8');
    const manifest = JSON.stringify({schema:'give.project.v3',source:'Inventory.gv'});
    const dir = await fs.mkdtemp(path.join(root,'tmp/typed-frozen-host.'));
    const originals = new Map();
    const cmd = (name,...args)=>api.commands.executeCommand(name,...args);
    const show = doc=>api.window.showTextDocument(doc,{preview:false});
    const issue = (doc,code)=>until(()=>api.languages.getDiagnostics(doc.uri).find(d=>d.code===code));
    async function open(name,text) {
        const file = path.join(dir,name);
        await fs.writeFile(file,text,{flag:'wx'});
        const doc = await api.workspace.openTextDocument(api.Uri.file(file));
        originals.set(doc,text);
        await show(doc);
        return doc;
    }
    async function replace(doc,text) {
        const editor = await show(doc);
        const range = new api.Range(doc.positionAt(0),doc.positionAt(doc.getText().length));
        assert(await editor.edit(edit=>edit.replace(range,text)));
    }
    function at(doc,token) {
        const i = doc.getText().indexOf(token);
        assert.notEqual(i,-1,token);
        return doc.positionAt(i);
    }
    async function hover(doc,token) {
        const result = await cmd('vscode.executeHoverProvider',doc.uri,at(doc,token));
        return result.flatMap(h=>h.contents.map(c=>c.value ?? c)).join('\n').replaceAll('&nbsp;',' ').replaceAll('\\','');
    }
    async function definition(doc,use,decl) {
        const targets = await cmd('vscode.executeDefinitionProvider',doc.uri,at(doc,use));
        if (!decl) return assert.deepEqual(targets,[],use);
        assert(targets.some(t=>(t.uri ?? t.targetUri).toString()===doc.uri.toString() &&
            (t.range ?? t.targetSelectionRange).start.isEqual(at(doc,decl))),use);
    }
    async function check(doc,tables) {
        await show(doc);
        const {version,isDirty} = doc, text = doc.getText();
        const result = await cmd('monadsharp.checkFrozen');
        assert.deepEqual(result,{uri:doc.uri.toString(),version,valid:tables>0,tables});
        if (tables) await until(()=>!api.languages.getDiagnostics(doc.uri).length);
        assert.equal(doc.version,version);
        assert.equal(doc.isDirty,isDirty);
        assert.equal(doc.getText(),text);
    }
    async function withdrawn(doc) {
        for (const token of ['Prices[sku]','Listed,sku','[sku]','cents}'])
            assert.doesNotMatch(await hover(doc,token),/encoded bytes|frozen map lookup|Price\.cents/);
        await definition(doc,'cents}');
        await definition(doc,'Quote);');
    }
    try {
        await api.extensions.getExtension('incursa.monadsharp-research').activate();
        const header = await open('Inventory.gv.json',manifest);
        const stock = await open('Inventory.gv',inventory);
        await issue(stock,'GVFROZENCHECK');
        assert.doesNotMatch(await hover(stock,'Pages[warehouse]'),/encoded bytes/);
        await check(stock,1);
        // 44 bytes of collection metadata and 1024 length-prefixed 4096-byte pages.
        assert.match(await hover(stock,'Pages[warehouse]'),/1024 rows · element bytes · 4198444 encoded bytes/);
        assert.match(await hover(stock,'[warehouse]'),/bytes · frozen array element/);
        await definition(stock,'Pages[warehouse]','Pages =');
        await definition(stock,'StockPage);','StockPage(int');

        // host.sh checks that both commands hit the explicit-build preflight
        // on this saved v3 project. No replay or result editor may open.
        assert(!stock.isDirty && !header.isDirty);
        const starts = [];
        const watch = api.debug.onDidStartDebugSession(s=>starts.push(s.type));
        try {
            for (const action of ['runGive','replayGive']) {
                assert.equal(await cmd('monadsharp.'+action,{input:'0'}),undefined);
                assert.equal(api.window.activeTextEditor.document,stock);
            }
        } finally { watch.dispose(); }
        assert(!starts.includes('give-replay'));

        const version = stock.version;
        await replace(header,manifest.replace('Inventory.gv','Other.gv'));
        await issue(stock,'GVEDITOR');
        await check(stock,0);
        assert.doesNotMatch(await hover(stock,'Pages[warehouse]'),/encoded bytes/);
        await definition(stock,'StockPage);');
        await show(header);
        await cmd('workbench.action.revertAndCloseActiveEditor');
        await issue(stock,'GVFROZENCHECK');
        assert.equal(stock.version,version);
        assert.doesNotMatch(await hover(stock,'Pages[warehouse]'),/encoded bytes/);
        await check(stock,1);

        const shop = await open('Shop.gv',catalog);
        await issue(shop,'GVFROZENCHECK');
        await withdrawn(shop);
        await check(shop,2);
        assert.match(await hover(shop,'Prices[sku]'),/4 rows · key int → Price · 104 encoded bytes/);
        assert.match(await hover(shop,'Listed,sku'),/4 rows · key int · 60 encoded bytes/);
        assert.match(await hover(shop,'[sku]'),/Price · frozen map lookup by int key/);
        assert.match(await hover(shop,'cents}'),/int Price\.cents/);
        await definition(shop,'cents}','cents; string');
        await definition(shop,'Quote);','Quote(int');
        await definition(shop,'Listed,sku','Listed =');

        // This override lives only on the open buffer. Returning to Auto at
        // the exact same version must not recover the previous check.
        const sameVersion = shop.version;
        assert.equal((await cmd('monadsharp.selectProfile','integer')).selection,'integer');
        assert.equal(await cmd('monadsharp.checkFrozen'),undefined);
        assert.equal((await cmd('monadsharp.selectProfile','auto')).profile,'give-frozen');
        await issue(shop,'GVFROZENCHECK');
        assert.equal(shop.version,sameVersion);
        await withdrawn(shop);
        await check(shop,2);

        await replace(shop,catalog.replace('cents>0','cents>10'));
        await issue(shop,'GVFROZENCHECK');
        await withdrawn(shop);
        await check(shop,0);
        assert.match((await issue(shop,'GV2088')).message,/Prices.*Contract/);
        await withdrawn(shop);
        await replace(shop,'// moved 🎸\n'+catalog.replace('4, Key, Quote','1, Key, Quote'));
        await issue(shop,'GVFROZENCHECK');
        await withdrawn(shop);
        await check(shop,2);
        assert.match(await hover(shop,'Prices[sku]'),/1 row · key int → Price · 59 encoded bytes/);
        await definition(shop,'cents}','cents; string');
        await definition(shop,'Quote);','Quote(int');
        assert(shop.isDirty);
        for (const [doc,original] of originals) assert.equal(await fs.readFile(doc.fileName,'utf8'),original);
        assert.deepEqual((await fs.readdir(dir)).sort(),['Inventory.gv','Inventory.gv.json','Shop.gv']);
        console.log('PASS desktop typed frozen inventory, record and set, selection and manifest invalidation, repair and Run/Replay refusal');
    } finally {
        try {
            for (const doc of [...originals.keys()].reverse()) if (!doc.isClosed) {
                await show(doc);
                await cmd('workbench.action.revertAndCloseActiveEditor');
            }
        } finally { await fs.rm(dir,{recursive:true,force:true}); }
    }
};
