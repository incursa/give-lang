// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');

module.exports = async function inferredConstants({session,updates,open,change,query,send,at}) {
    const source = `namespace Local;
private T Id<T>(T x){return x;}
private const int Limit=17;
private const int Saved=Id(Require(true,Limit));
public int main(int n){return Id(Require(n,Saved));}`;
    const local = await open('LocalEvidence.gv',source,true);
    const issues = new Map();
    const note = e => issues.set(e.uri,e.diagnostics);
    const hover = async (file,key) => (await query('hover',file,key))?.contents.value;
    const site = (f,key,length) => ({uri:f.doc.uri,range:{start:at(f,key),end:at(f,key,length)}});
    const refs = (file,key,includeDeclaration=true) => session.sendRequest('textDocument/references',{
        textDocument:file.doc,position:at(file,key),context:{includeDeclaration}});
    async function linked(owner,name,file,key) {
        const declaration = site(owner,name+'=',name.length);
        const usage = site(file,key,name.length);
        assert.deepEqual(await refs(owner,name+'='),[declaration,usage]);
        assert.deepEqual(await refs(file,key),[declaration,usage]);
        assert.deepEqual(await refs(file,key,false),[usage]);
    }
    async function checked(file,key,arg,owner,type) {
        const label = type+' Id<'+type+'>('+type+' x)';
        const info = await query('hover',file,key);
        assert.equal(info?.contents.value,'Give · '+label+' · inferred',key);
        assert.deepEqual(info.range,site(file,key,2).range);
        assert.deepEqual(await query('definition',file,key),site(owner,'Id<T>',2));
        const help = await query('signatureHelp',file,arg);
        assert.equal(help?.activeParameter,0);
        assert.equal(help.signatures[0].label,label);
    }
    async function value(file,key,owner,name,type,summary) {
        assert.equal(await hover(file,key),'Give · '+summary+' · const '+type+' '+name);
        assert.deepEqual(await query('definition',file,key),site(owner,name+'=',name.length));
    }
    async function withdrawn(file) {
        assert.equal(await query('definition',file,'Id(Require(n'),null);
        assert.equal(await query('signatureHelp',file,'Require(n'),null);
        assert.doesNotMatch(await hover(file,'Id(Require(n') ?? '',/inferred|Id</);
    }
    updates.on('update',note);
    try {
        await checked(local,'Id(Require(t','Require(true',local,'int');
        await checked(local,'Id(Require(n','Require(n',local,'int');
        await value(local,'Saved))',local,'Saved','int','17');
        await change(local,source.replace('true','false'));
        await withdrawn(local);
        assert.equal(await hover(local,'Saved))'),'Give · const int Saved');
        assert(issues.get(local.doc.uri).some(d=>d.code==='GV2015' && /Contract/.test(d.message)));

        // The declared type is enough to infer T, but cannot authorize a
        // failed constant. Exhaust the byte budget with a small loop body.
        const budget = `namespace Local;
private T Id<T>(T x){return x;}
private int Make(){
    var b=Byte(1);
    for(var i=0;i<19;i++){b=ConcatBytes(b,b);}
    for(var j=0;j<90;j++){b=ReplaceByte(b,1,j);}
    return b[1];
}
private const int Limit=Make();
public int main(int n){return Id(Require(n,Limit));}`;
        await change(local,budget);
        await withdrawn(local);
        assert(issues.get(local.doc.uri).some(d=>d.code==='GV2080' && /--const-bytes/.test(d.message)));
        assert.equal(await hover(local,'Limit))'),'Give · const int Limit');
        await change(local,budget.replace('<90','<2'));
        await checked(local,'Id(Require(n','Require(n',local,'int');
        await value(local,'Limit))',local,'Limit','int','1');

        const limits = 'namespace Limits; public const int Limit=17;';
        const sibling = 'namespace Buyer; private const int Other=11;';
        const caller = 'namespace Buyer; import Utils; import Limits; private record Row{int Limit;} '+
            'private int Read(Row row){return row.Limit;} public int main(int n){'+
            'var a=Id(Other);var b=Id(Require(n,Limit));return n;}';
        const lib = await open('ImportedLimit.gv',limits);
        const peer = await open('PeerLimit.gv',sibling);
        const helper = await open('GenericId.gv','namespace Utils; public T Id<T>(T x){return x;}');
        const use = await open('EvidenceCaller.gv',caller);
        // Both files declare Limit at the same coordinates. Only its owner
        // may distinguish it from the other Limit and the field in Row.
        const unrelated = await open('Unrelated.gv','namespace Others; public const int Limit=99;');
        const reader = await open('Reader.gv','namespace Vendor; import Others; public int Get(){return Limit;}');
        assert.deepEqual(at(lib,'Limit='),at(unrelated,'Limit='));
        const docs = () => [lib,peer,helper,use,unrelated,reader].map(f=>f.doc);
        const pkg = await send('givePackage',{textDocuments:docs(),library:{modules:[],recordEntries:[]}});
        assert(pkg.valid);
        const plan = () => send('givePackagePlan',{id:pkg.id,textDocuments:docs()});
        await checked(use,'Id(Other','Other);',helper,'int');
        await checked(use,'Id(Require','Require(n',helper,'int');
        await value(use,'Other);',peer,'Other','int','11');
        await value(use,'Limit))',lib,'Limit','int','17');
        await linked(lib,'Limit',use,'Limit))');
        await linked(peer,'Other',use,'Other);');
        await linked(unrelated,'Limit',reader,'Limit;');
        const references = await refs(helper,'Id<T>');
        assert.deepEqual(references,[site(helper,'Id<T>',2),site(use,'Id(Other',2),site(use,'Id(Require',2)]);

        // Same caller version and offsets, independently changed input types.
        await change(peer,sibling.replace('int Other=11','string Other="tea"'));
        await change(lib,limits.replace('int Limit=17','bool Limit=true'));
        await checked(use,'Id(Other','Other);',helper,'text');
        await checked(use,'Id(Require','Require(n',helper,'bool');
        await value(use,'Other);',peer,'Other','string','3 UTF-8 bytes');
        await value(use,'Limit))',lib,'Limit','bool','true');

        // A public constant in an unimported namespace must not fill the gap.
        await change(lib,limits.replace('public','private'));
        await withdrawn(use);
        assert.equal(await query('definition',use,'Limit))'),null);
        assert.deepEqual(await refs(use,'Limit))'),[]);
        assert.deepEqual(await refs(lib,'Limit=',false),[]);
        const missing = issues.get(use.doc.uri).find(d=>d.code==='MS5105');
        assert.deepEqual(missing?.range,site(use,'Limit))',5).range);
        await assert.rejects(plan(),e=>e.code===-32602);
        await change(lib,'// moved 🎸\r\n'+limits);
        await change(lib,'',true);
        await checked(use,'Id(Require','Require(n',helper,'int');
        await value(use,'Limit))',lib,'Limit','int','17');
        await linked(lib,'Limit',use,'Limit))');
        assert((await plan()).bytes.length>0);

        // Private generic uses preserve the imported record owner. Check
        // the full type and a field projection in the same open binding.
        await change(lib,'namespace Limits; public record Policy{int count;} public const Policy Limit=Policy(9);');
        await checked(use,'Id(Require','Require(n',helper,'Policy');
        await value(use,'Limit))',lib,'Limit','Policy','1 checked field');
        await linked(lib,'Limit',use,'Limit))');
        assert.deepEqual(issues.get(use.doc.uri),[]);
        assert((await plan()).bytes.length>0);
        await change(use,caller.replace('n,Limit','n,Limit.count'));
        await checked(use,'Id(Require','Require(n',helper,'int');
        await value(use,'Limit.count',lib,'Limit','Policy','1 checked field');
        assert.deepEqual(await query('definition',use,'count))'),site(lib,'count;',5));
        await linked(lib,'Limit',use,'Limit.count');
        assert.deepEqual(issues.get(use.doc.uri),[]);
        console.log('PASS inferred constants and Require, local and imported evidence, edits, privacy, budget and repair');
    } finally {
        updates.off('update',note);
        await send('givePackage',{textDocuments:[]});
    }
};
