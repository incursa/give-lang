// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const {createHash} = require('node:crypto');
const {EOL} = require('node:os');
const {consoleSites} = require('../client/giveOperations');
const hash = data => createHash('sha256').update(data).digest('hex');

// Use the actual checked plan. No replay or host process runs in this test.
module.exports = async function operationSites({open,change,send}) {
    const source = [
        'namespace Learn; import Steps; import Give.Console;',
        'private const int Seed=Advance(1);',
        'public int main(){',
        '    Console.WriteLine(true);',
        '    Console.WriteLine(Check(1));',
        '    Console.WriteLine(Advance(2));',
        '    Console.WriteLine(FormatInt(Advance(3)));',
        '    return Seed;',
        '}'
    ].join('\r\n');
    const library = 'namespace Steps; public int Advance(int n){return n+4;} public bool Check(int n){return n>0;}';
    const caller = await open('ConsoleSites.gv','namespace Learn; public int main(){return 0;}',true);
    await change(caller,source);
    const helper = await open('StepSites.gv',library);
    const docs = () => [helper.doc,caller.doc];
    const bind = () => send('givePackage',{textDocuments:docs(),library:{modules:[],recordEntries:[]}});
    const plan = (id,textDocuments=docs(),record=true) =>
        send('giveConsolePlan',{id,uri:caller.doc.uri,textDocuments,record});
    const span = (text,key,length=key.length) => {
        const index = text.indexOf(key);
        assert(index>=0,key);
        return [index,length];
    };
    async function check(id) {
        const {sites,bytes} = await plan(id);
        assert.equal((await plan(id,docs(),false)).bytes,bytes);
        const payload = Buffer.from(bytes,'base64');
        assert.equal(payload.subarray(-EOL.length).toString(),EOL);
        assert.equal(sites.id,id);
        assert.equal(sites.plan,hash(payload.subarray(0,-EOL.length)));
        assert.deepEqual(sites.documents,[hash(caller.text),hash(helper.text)]);
        const sources = [caller.text,helper.text];
        const validate = (bytes,map=sites,texts=sources) => consoleSites(map,bytes,id,null,texts);
        const withEnding = end => Buffer.concat([payload.subarray(0,-EOL.length),Buffer.from(end)]);
        const current = validate(payload);
        assert.equal(current.root,'Learn.main');
        for (const end of ['\n','\r\n']) assert.deepEqual(validate(withEnding(end)),current);
        for (const end of ['','\r','\n\n','\r\r\n',' \n']) assert.throws(()=>validate(withEnding(end)),/No matching/);
        assert.throws(()=>validate(payload,{...sites,id:id+'-old'}),/No matching/);
        assert.throws(()=>validate(payload,{...sites,plan:'0'.repeat(64)}),/No matching/);
        assert.throws(()=>validate(payload,sites,[caller.text,helper.text+' ']),/No matching/);
        const bodies = JSON.parse(payload.toString()).bodies.flatMap(b=>b.exports);
        function operations(name,document,operation) {
            const method = sites.methods.find(m=>m.method===name);
            const steps = bodies.find(b=>b.name===name).plan.steps;
            assert.equal(method.document,document);
            assert.equal(method.slots.length,steps.length);
            return method.slots.filter((_,i)=>steps[i].activity.name===operation);
        }
        const main = op => operations('Learn.main',0,op);
        assert.deepEqual(main('call.Steps.Check'),[span(caller.text,'Check(1)')]);
        assert.deepEqual(main('call.Steps.Advance'),[span(caller.text,'Advance(2)'),span(caller.text,'Advance(3)')]);
        assert.deepEqual(main('FormatInt'),[[0,0],span(caller.text,'FormatInt(Advance(3))')]);
        assert.deepEqual(main('call.Learn.Seed'),[span(caller.text,'Seed;',4)]);
        assert.deepEqual(operations('Learn.Seed',0,'Const'),[[0,0]]);
        assert.deepEqual(operations('Steps.Advance',1,'Parameter'),[[0,0]]);
        assert.deepEqual(operations('Steps.Advance',1,'Add'),[span(helper.text,'n+4')]);
        // Formatting true generates several operations at one ambiguous span.
        for (const op of ['Flag','Select','Text']) {
            const slots = main(op);
            assert(slots.length>0,op);
            for (const slot of slots) assert.deepEqual(slot,[0,0],op);
        }
        return bytes;
    }
    try {
        const {id,valid} = await bind();
        assert(valid);
        const original = await check(id);
        const old = docs().map(d=>({...d}));
        await change(helper,'// 📐\r\n'+library);
        await assert.rejects(plan(id,old),e=>e.code===-32801);
        assert.equal(await check(id),original);
        await change(caller,'// shifted 🎸\r\n'+source);
        assert.equal(await check(id),original);
        await change(helper,library.replace('n+4','missing'));
        await assert.rejects(plan(id),e=>e.code===-32602);
        await change(helper,library);
        const rebound = await bind();
        await assert.rejects(plan(id),e=>e.code===-32801);
        assert.equal(await check(rebound.id),original);
        const wide = source.replace('return Seed;', 'Console.WriteLine(1);'.repeat(130) + 'return Seed;');
        await change(caller,wide);
        const next = await bind();
        assert(next.valid);
        const {sites,bytes} = await plan(next.id);
        const main = sites.methods.find(m=>m.method==='Learn.main');
        assert(main.slots.length>256);
        const validate = () => consoleSites(sites,Buffer.from(bytes,'base64'),next.id,null,[wide,helper.text]);
        assert.equal(validate().root,'Learn.main');
        main.slots.pop();
        assert.throws(validate,/No matching/);
        console.log('PASS exact call sites, explicit and generated formatting, frozen loads, stale edits and identical plans');
    } finally {
        await send('givePackage',{textDocuments:[]});
    }
};
