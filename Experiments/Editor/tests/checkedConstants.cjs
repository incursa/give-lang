// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const {execFileSync} = require('node:child_process');
const root = path.resolve(__dirname, '../../..');

// Consume the editor plan, including unsaved buffers. A constant record is
// build data, so the only published route here must be the public function.
function verifyQuote(plan) {
    assert.deepEqual(plan.entries, ['Shop.Quote']);
    const tmp = path.join(root,'tmp');
    fs.mkdirSync(tmp,{recursive:true});
    const dir = fs.mkdtempSync(path.join(tmp,'editor-const.'));
    try {
        const file = path.join(dir,'package.json');
        fs.writeFileSync(file,Buffer.from(plan.bytes,'base64'));
        const input = JSON.stringify({id:'bulk',entry:'Shop.Quote',args:['10']}) + '\n';
        const result = execFileSync(path.join(root,'give'),['serve',file,'--checked'],{cwd:root,input});
        assert.deepEqual(JSON.parse(result),{id:'bulk',value:'1010 USD',failure:null,calls:[],publication:null});
    } finally { fs.rmSync(dir,{recursive:true,force:true}); }
}

module.exports = async function checkedConstants({updates, open, change, query, send, check, at}) {
    const latest = new Map();
    const save = update => latest.set(update.uri,update);
    function issues(file) {
        const update = latest.get(file.doc.uri);
        assert.equal(update.version,file.doc.version);
        return update.diagnostics;
    }
    function failure(file, call, kind) {
        const [issue] = issues(file);
        assert.equal(issue?.code,'GV2015');
        assert(issue.message.includes('(' + kind + ')'),issue.message);
        assert.deepEqual(issue.range.start,at(file,call));
    }
    async function bind(...files) {
        const textDocuments = files.map(file=>file.doc);
        const {valid,id} = await send('givePackage',{textDocuments,library:{modules:[],recordEntries:[]}});
        assert(valid);
        return (snapshot = textDocuments) => send('givePackagePlan',{textDocuments:snapshot,id});
    }
    updates.on('update',save);
    try {
        await require('./failedConstants.cjs')({open, change, query, send, check, at, issues, bind});
        const digits = require('./builtAlphabet.cjs')();
        const table = await open('Digits.gv',digits,true);
        await check(table,'Letters','bytes','26 bytes',table,'Letters[n]');
        assert.deepEqual((await query('definition',table,'BuildLetters();')).range.start,at(table,'BuildLetters() {'));
        await change(table,digits.replace('i == 32','i == 31'));
        assert.equal((await query('hover',table,'Letters[n]')).contents.value,'Give · const bytes Letters');
        failure(table,'BuildLetters();','Contract');
        await change(table,digits.replace("table[(int)'A'","table[(int)'B'"));
        await check(table,'Letters','bytes','25 bytes',table,'Letters[n]');
        assert.deepEqual(issues(table),[]);

        const build = `namespace Shop;
private int Discounted(int price, int steps) {
    var amount = price;
    for (var i = 0; i < steps; i++) { amount = amount - 5; }
    return amount;
}
private PricingRules BuildRules() {
    var price = 125;
    return PricingRules("USD", Tier(1, price), Tier(10, Discounted(price, 3)));
}
public const PricingRules Rules=BuildRules();`;
        const pricing = `namespace Shop;
public record Tier { int minimum; int cents; requires ValidTier; }
private bool ValidTier(int minimum, int cents) { return minimum > 0 && cents >= 0; }
public record PricingRules {
    string currency; Tier standard; Tier bulk; requires Ordered;
    operation int Total(int quantity) {
        var tier = if (quantity >= self.bulk.minimum) { self.bulk } else { self.standard };
        return quantity * tier.cents;
    }
}
private bool Ordered(string currency, Tier standard, Tier bulk) {
    return currency != "" && standard.minimum == 1 && bulk.minimum > standard.minimum;
}
public string Quote(int quantity) requires (quantity > 0) {
    var rules = Rules;
    return $"{rules.Total(quantity)} {rules.currency}";
}`;
        const owner = await open('Build.gv',build);
        const shop = await open('Pricing.gv',pricing);
        const quote = await bind(owner,shop);
        const rules = () => check(shop,'Rules','PricingRules','3 checked fields',owner,'Rules;');
        await rules();
        const first = await quote();
        await change(owner,'// moved\n' + build.replace('amount - 5','amount - 8'));
        await rules();
        const edited = await quote();
        verifyQuote(edited);
        for (const bad of ['minimum > 0','standard.minimum == 1']) {
            await change(shop,pricing.replace(bad,'false'));
            await assert.rejects(quote(),e=>e.code===-32602);
            failure(owner,'BuildRules();','Contract');
            for (const method of ['hover','definition']) assert.equal(await query(method,shop,'Rules;'),null);
            await change(shop,pricing);
            await rules();
            assert.deepEqual(issues(owner),[]);
            assert.deepEqual(await quote(),edited);
        }
        await change(owner,build);
        assert.deepEqual(await quote(),first);

        const fees = `namespace Fees;
private int Cost(int n) { return n*2; }
public int Lookup(int n) {
    var x = 0;
    for (var i = 0; i < n; i++) { x = x + Cost(i); }
    return x;
}`;
        const library = await open('Fees.gv',fees);
        const client = await open('Quote.gv',`namespace Quote;
import Fees;
private const int Answer=Lookup(4);
public int Price(int q) { return q + Answer; }`);
        const price = await bind(library,client);
        await assert.rejects(quote(),e=>e.code===-32801);
        const answer = value => check(client,'Answer','int',value,client,'Answer;');
        await answer('12');
        await change(library,fees.replace('n*2','n*3'));
        await change(library,fees,true); // Delayed notification for the previous version.
        await answer('18');
        await change(library,fees.replace('n*2','n/0'));
        await assert.rejects(price(),e=>e.code===-32602);
        failure(client,'Lookup(4)','DivisionByZero');
        assert.equal((await query('hover',client,'Answer;')).contents.value,'Give · const int Answer');
        assert.equal(await query('definition',client,'Lookup(4)'),null);
        await change(library,fees);
        await answer('12');
        assert.equal((await query('definition',client,'Lookup(4)')).uri,library.doc.uri);
        assert.deepEqual(issues(client),[]);
        console.log('PASS checked byte, record and imported integer constants, sole quote output, invalidation and repair');
    } finally {
        updates.off('update',save);
        await send('givePackage',{textDocuments:[]});
    }
};
