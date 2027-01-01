// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const {execFileSync} = require('node:child_process');
const {createHash} = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');
const os = require('node:os');

const billing=`namespace Billing;
private interface Charge { int units; operation int Total(int fee) default Standard; }
private record Retail implements Charge {int units;}
private record Member implements Charge {int units; override Total = Discounted;}
private int Standard(Charge row,int fee){return row.units+fee;}
private int Discounted(Charge row,int fee){return row.units+fee/2;}
private Charge Choose(int n){if(n>0){return Retail(n);}else{return Member(n);}}
public int Due(int n){return Choose(n).Total(2);}`;
const bonus=`namespace Bonus;
public record Gift {int amount; public operation int Total(int fee){return self.amount-fee;} }`;
const sales=`namespace Sales;
import Billing; import Bonus;
public int main(int n){var bonus=Gift(n); return Due(n)+bonus.Total(3);}`;

// Compare editor bytes with source and sealed packages. Link the same
// modules into a scalar plan, where private declarations are renamed.
function verify(plan) {
    const cwd=fs.mkdtempSync(path.join(os.tmpdir(),'give-private-'));
    try {
        const run=(project,name,args,input)=>execFileSync('dotnet',
            [path.resolve(__dirname,'../..',project,'bin/Release/net10.0',name+'.dll'),...args],{cwd,input});
        const cli=(...args)=>run('Library','Monad.Library',args);
        for (const [name,text] of Object.entries({Billing:billing,Bonus:bonus,Sales:sales})) {
            const source=name+'.gv';
            fs.writeFileSync(path.join(cwd,source),text);
            fs.writeFileSync(path.join(cwd,source+'.json'),JSON.stringify({schema:'give.project.v3',source}));
        }
        const bytes=Buffer.from(plan.bytes,'base64');
        assert.deepEqual(bytes,cli('package','Billing.gv','Bonus.gv','Sales.gv'));
        fs.writeFileSync(path.join(cwd,'package.json'),bytes);
        const modules=['Billing','Bonus'].map(name=>{
            const raw=cli('pack',name,name+'.gv');
            if (name==='Billing') assert.equal(JSON.parse(raw).schema,'give.module.v21');
            fs.writeFileSync(path.join(cwd,name+'.json'),raw);
            return {sha256:createHash('sha256').update(raw).digest('hex'),bytes:raw.toString('base64')};
        });
        const pins=['Billing.json',modules[0].sha256,'Bonus.json',modules[1].sha256];
        // Only the consumer's entries are exported when the libraries are sealed.
        const sealedBytes=cli('package','--module',...pins.slice(0,2),'--module',...pins.slice(2),'Sales.gv');
        assert.deepEqual(sealedBytes,cli('package','--entry','Sales.main','Billing.gv','Bonus.gv','Sales.gv'));
        const scalar=cli('link','--module',...pins,'Sales.gv');
        assert.match(JSON.parse(scalar).schema,/^give\.scalar\./);
        fs.writeFileSync(path.join(cwd,'scalar.json'),scalar);
        for (const [n,expected] of [['8','15'],['-5','-12']]) {
            const input=JSON.stringify({id:'row',entry:'Sales.main',args:[n]})+'\n';
            const result=run('RequestHost','RequestHost',['--serve','package.json','--checked','--workers','1'],input);
            assert.equal(JSON.parse(result).value,expected);
            assert.equal(JSON.parse(run('RecordRunner','RecordRunner',['scalar.json','-'],n)),expected);
        }
        return {modules,sealedBytes};
    } finally {fs.rmSync(cwd,{recursive:true,force:true});}
}

module.exports = async function privateContracts({open,change,query,send,at}) {
    const labels=async (file,key)=>(await query('completion',file,key)).map(i=>i.label).sort();
    const hover=async (file,key)=>(await query('hover',file,key))?.contents.value;
    async function target(file,key,owner,decl) {
        const def=await query('definition',file,key);
        assert.equal(def?.uri,owner.doc.uri,key);
        assert.deepEqual(def.range.start,at(owner,decl),key);
    }
    async function bind(files,modules=[]) {
        const snapshot=()=>files.map(f=>({...f.doc}));
        const {valid,id}=await send('givePackage',{textDocuments:snapshot(),library:{modules,recordEntries:[]}});
        assert(valid);
        return ()=>send('givePackagePlan',{id,textDocuments:snapshot()});
    }
    const lib=await open('Billing.gv',billing), gift=await open('Bonus.gv',bonus), app=await open('Sales.gv',sales);
    const plan=await bind([lib,gift,app]);
    const initial=await plan();
    assert.deepEqual(initial.entries,['Billing.Due','Sales.main']);
    const {modules,sealedBytes}=verify(initial);
    await target(lib,'Total(2)',lib,'Total(int');
    await target(lib,'Total =',lib,'Total(int');
    await target(lib,'Standard;',lib,'Standard(Charge');
    await target(lib,'Discounted;',lib,'Discounted(Charge');
    assert.deepEqual(await labels(lib,'Total(2)'),['Total','units']);
    assert.equal(await hover(lib,'Total(2)'),'Give · int Total(int fee)');
    assert.equal((await query('signatureHelp',lib,'2);')).signatures[0].label,'int Total(int fee)');
    await target(app,'Total(3)',gift,'Total(int');
    assert.deepEqual(await labels(app,'Total(3)'),['Total','amount']);
    assert(!(await labels(app,'Due(n)')).some(k=>['Standard','Charge','Discounted','Retail'].includes(k)));
    await change(lib,billing.replace('default Standard','default Missing'));
    await assert.rejects(plan());
    assert.equal(await query('definition',lib,'Total(2)'),null);
    assert.equal(await hover(lib,'Total(2)'),undefined);
    assert(!(await labels(lib,'Total(2)')).includes('Total'));
    await change(lib,'// moved 🎸\n'+billing);
    await target(lib,'Total(2)',lib,'Total(int');
    assert.equal((await plan()).bytes,initial.bytes);

    const sealed=await bind([app],modules);
    assert.equal((await sealed()).bytes,sealedBytes.toString('base64'));
    await target(app,'Total(3)',{doc:{uri:'give-module:/'+modules[1].sha256+'/0.gv.txt'},text:bonus},'Total(int');
    await send('givePackage',{textDocuments:[]});

    // Nominal and structural calls, a Self projection and a direct member
    // with the same spelling as the implemented contract.
    const doc=await open('Views.gv',`namespace Local;
private interface Base { int x; operation int Total(int fee) default BaseTotal; }
private interface Child extends Base { int y; }
private int BaseTotal(Base v,int fee){return v.x+fee;}
private record Cost implements Child {
    int x; int y; public operation int Total(int discount){return self.x-discount;}
}
private int Via(Child v){return v.Total(2)+v.x;}
public int main(int n){var c=Cost(n,5);return Via(c)+c.Total(3);}`,true);
    await target(doc,'Total(2)',doc,'Total(int fee');
    await target(doc,'x;}',doc,'x; operation');
    await target(doc,'Total(3)',doc,'Total(int discount');
    assert.equal(await hover(doc,'Total(3)'),'Give · int Total(int discount)');
    assert.deepEqual(await labels(doc,'Total(3)'),['Total','x','y']);
    await change(doc,`namespace Local;
private shape Reading { int x; operation Read; }
private int Read(Reading v){return v.x;}
private record Plain {int x;}
public int main(int n){var p=Plain(n);return p.Read()+p.x+0;}`);
    await target(doc,'Read()',doc,'Read(Reading');
    await target(doc,'Read;',doc,'Read(Reading');
    assert.deepEqual(await labels(doc,'Read()'),['Read','x']);
    assert.deepEqual(await labels(doc,'x+0'),['x']);
    await change(doc,doc.text.replace('Plain {int x;}', 'Plain extends Reading {int id;}').replace('Plain(n)','Plain(n,0)'));
    await target(doc,'x+0',doc,'x; operation');
    assert.deepEqual(await labels(doc,'x+0'),['Read','id','x']);
    assert.equal((await query('signatureHelp',doc,'0);')).signatures[0].label,'Plain(int x, int id)');
    await change(doc,`namespace Local;
private interface Amount { operation Self Plus(Self other); }
private record Rate implements Amount {int cents; override Plus = AddRate;}
private Rate AddRate(Rate x,Rate y){return Rate(x.cents+y.cents);}
public int main(int n){var r=Rate(n);return r.Plus(r).cents;}`);
    await target(doc,'Plus(r)',doc,'Plus(Self');
    await target(doc,'cents;}',doc,'cents; override');
    assert.equal(await hover(doc,'Plus(r)'),'Give · Rate Plus(Rate other)');
    console.log('PASS checked private views, operation ownership, inheritance, Self, source and sealed scalar/package links');
};
