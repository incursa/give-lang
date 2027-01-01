// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');

module.exports = async function semanticQueries({session, updates, open, change, query, send, at}) {
    const latest = new Map();
    const note = event => latest.set(event.uri, event);
    const bind = (...files) => send('givePackage',{textDocuments:files.map(f=>f.doc)});
    const link = (file,key,name) => ({uri:file.doc.uri,range:{start:at(file,key),end:at(file,key,name.length)}});
    const refs = (file,key,includeDeclaration=true) => session.sendRequest('textDocument/references',{
        textDocument:file.doc,position:at(file,key),context:{includeDeclaration}});
    const hover = async (file,key) => (await query('hover',file,key))?.contents.value;
    const signature = async (file,key) => (await query('signatureHelp',file,key))?.signatures[0].label;
    const proposals = async (file,key,name) => (await query('completion',file,key)).filter(i=>i.label===name);
    const codes = file => latest.get(file.doc.uri).diagnostics.map(d=>d.code);
    async function classification(file,key) {
        const position = at(file,key);
        const {data} = await query('semanticTokens/full',file,key);
        let line = 0, character = 0;
        for (let i=0; i<data.length; i+=5) {
            line += data[i];
            character = (data[i] ? 0 : character)+data[i+1];
            if (position.line===line && position.character===character) return data.slice(i+2,i+5);
        }
    }
    async function withdrawn(file,key,argument) {
        assert.equal(await query('definition',file,key),null);
        assert.deepEqual(await refs(file,key),[]);
        assert.equal(await query('hover',file,key),null);
        assert.equal(await query('signatureHelp',file,argument),null);
    }
    updates.on('update',note);
    try {
        const library = [
            'namespace Measures;',
            'public record Meter { int amount; public operation int Read(int offset){return self.amount+offset;} }',
            'public record Clock { int ticks; public operation int Read(int delay){return self.ticks-delay;} }',
            'public Meter Measure(int n){return Meter(n);}'
        ].join('\r\n');
        const consumer = [
            'namespace Client; import Measures;',
            'private int Read(int n){return n+2;}',
            'public int main(int input){',
            '    return Measure(input).Read(input)+Read(input)+Measure(0).Read(1);',
            '}'
        ].join('\r\n');
        const lib = await open('Measures.gv',library);
        const use = await open('Consumer.gv',consumer);
        const key = 'Read(input)+';
        const first = link(use,key,'Read'), last = link(use,'Read(1)','Read');
        const free = [link(use,'Read(int n)','Read'),link(use,'Read(input)+Measure','Read')];
        async function checked(parameter) {
            const declaration = 'Read(int '+parameter+')';
            const target = link(lib,declaration,'Read');
            assert.deepEqual(await query('definition',use,key),target);
            assert.deepEqual(await refs(use,key),[target,first,last]);
            assert.deepEqual(await refs(lib,declaration,false),[first,last]);
            assert.deepEqual(await refs(use,'Read(input)+Measure'),free);
            assert.equal(await hover(use,key),'Give · int '+declaration);
            assert.equal(await hover(lib,declaration),'Give · int '+declaration);
            assert.equal(await signature(use,'input)+Read'),'int '+declaration);
            assert.deepEqual((await proposals(use,key,'Read')).map(i=>i.detail),['int '+declaration]);
            assert.deepEqual(await classification(use,key),[4,6,0]); // method
            assert.deepEqual(await classification(lib,declaration),[4,6,2]); // method declaration
            assert.deepEqual(await classification(use,'Read(input)+Measure'),[4,3,0]); // function
            assert.deepEqual(codes(use),[]);
            assert.deepEqual(codes(lib),[]);
        }
        assert((await bind(lib,use)).valid);
        await checked('offset');
        // The unchanged caller must follow both a moved declaration and a different receiver.
        const moved = '// 🎸\r\n'+library.replaceAll('offset','step');
        await change(lib,moved);
        await checked('step');
        await change(lib,moved.replace('Meter Measure','Clock Measure').replace('return Meter(n)','return Clock(n)'));
        await checked('delay');
        assert.deepEqual(await refs(lib,'Read(int step)',false),[]);
        await change(lib,library.replace('public operation','private operation'));
        await withdrawn(use,key,'input)+Read');
        assert.deepEqual(codes(use),['GV2011']);
        assert.deepEqual(latest.get(use.doc.uri).diagnostics[0].range,first.range);
        assert.deepEqual(await proposals(use,key,'Read'),[]);
        assert.deepEqual((await query('semanticTokens/full',use,key)).data,[]);
        await change(lib,library);
        await change(lib,moved,true);
        await checked('offset');
        assert((await send('givePackage',{textDocuments:[lib.doc,use.doc],library:{modules:[],recordEntries:[]}})).valid);
        await checked('offset');
        await bind();

        const cost = 'namespace Ledger; public int Cost(int amount){return amount;}';
        const ledger = await open('Ledger.gv',cost);
        const client = await open('Account.gv','namespace Account; import Ledger; private T Id<T>(T a){return a;} '+
            'public long main(int n){return Id(Cost(n));}');
        async function inferred(type,name) {
            const label = type+' Id<'+type+'>('+type+' a)';
            assert.equal(await hover(client,'Id(Cost'),'Give · '+label+' · inferred');
            assert.equal(await signature(client,'Cost(n)'),label);
            assert.equal(await signature(client,'n));'),type+' Cost(int '+name+')');
            assert.deepEqual(await refs(client,'Cost(n)'),[link(ledger,'Cost(int','Cost'),link(client,'Cost(n)','Cost')]);
            assert.deepEqual(codes(client),[]);
        }
        assert((await bind(ledger,client)).valid);
        await inferred('int','amount');
        await change(ledger,'// moved\r\nnamespace Ledger; public long Cost(int cents){return cents;}');
        await inferred('long','cents');
        await change(ledger,'namespace Ledger; public bool Cost(int cents){return false;}');
        await withdrawn(client,'Cost(n)','n));');
        assert.deepEqual(codes(client),['MS5109']);
        assert.deepEqual(latest.get(client.doc.uri).diagnostics[0].range,link(client,'Id(Cost','Id(Cost(n))').range);
        assert.equal(await hover(client,'Id(Cost'),'Give · unverified generic call');
        assert.equal(await query('signatureHelp',client,'Cost(n)'),null);
        await change(ledger,cost);
        await inferred('int','amount');
        await bind();

        const left = await open('ChoiceLeft.gv','namespace Left; public int Get(int n){return n+1;}');
        const right = await open('ChoiceRight.gv','namespace Right; public int Get(int m){return m-1;}');
        const clash = 'namespace Both; import Left; import Right; public int main(int n){return Get(n);}';
        const both = await open('ChoiceBoth.gv',clash);
        assert.equal((await bind(left,right,both)).valid,false);
        await withdrawn(both,'Get(n)','n);');
        assert.deepEqual(await proposals(both,'Get(n)','Get'),[]);
        assert.deepEqual([left,right,both].flatMap(codes),['GVPACKAGE']);
        await change(both,clash.replace('import Left; ',''));
        assert.deepEqual(await query('definition',both,'Get(n)'),link(right,'Get(int','Get'));
        assert.deepEqual(await refs(left,'Get(int',false),[]);
        await change(both,clash);
        await withdrawn(both,'Get(n)','n);');
        await change(both,clash.replace('import Right; ',''));
        assert.deepEqual(await query('definition',both,'Get(n)'),link(left,'Get(int','Get'));
        await bind();

        const duplicate = 'int Tax(int x){return x;} long Tax(long y){return y;} int main(int n){return Tax(n);}';
        const local = await open('Ambiguous.gv',duplicate);
        await withdrawn(local,'Tax(n)','n);');
        assert.deepEqual(codes(local),['MS5103']);
        assert.deepEqual(await proposals(local,'Tax(n)','Tax'),[]);
        await change(local,'T Id<T>(T x){return x;} T Id<T>(T y){return y;} int main(int n){return Id(n);}');
        await withdrawn(local,'Id(n)','n);');
        assert.deepEqual(codes(local),['GV2085']);
        await change(local,'T Id<T>(T x){return x;} int main(int n){return Id<int>(false);}');
        assert.equal(await query('definition',local,'Id<int>'),null);
        assert.deepEqual(await refs(local,'Id<int>'),[]);
        assert.deepEqual(await refs(local,'Id<T>',false),[]);
        assert.match(await hover(local,'Id<int>'),/unverified/);
        assert.equal(await signature(local,'false'),'T Id<T>(T x)');
        assert.deepEqual(codes(local),['MS5108']);
        const member = 'record X{int v;operation int Read(int x){return self.v+x;}} ' +
            'int Read(int n){return n;} int main(int n){return X(n).Read(1)+Read(n);}';
        await change(local,member.replace('}}','} operation long Read(long y){return y;}}'));
        await withdrawn(local,'Read(1)','1)+Read');
        assert.deepEqual(codes(local),['MS5103']);
        assert.deepEqual(await proposals(local,'Read(1)','Read'),[]);
        for (const [argument,code] of [['false','MS5108'],['1,2','MS5107']]) {
            await change(local,member.replace('Read(1)','Read('+argument+')'));
            const site = 'Read('+argument+')';
            assert.equal(await query('definition',local,site),null);
            assert.deepEqual(await refs(local,site),[]);
            assert.deepEqual(codes(local),[code]);
            assert.deepEqual(await query('definition',local,'Read(n);'),link(local,'Read(int n)','Read'));
        }
        await change(local,member);
        assert.equal(await hover(local,'Read(int x)'),'Give · int Read(int x)');
        assert.deepEqual(await refs(local,'Read(1)'),[link(local,'Read(int x)','Read'),link(local,'Read(1)','Read')]);
        assert.deepEqual(await query('definition',local,'Read(n);'),link(local,'Read(int n)','Read'));

        // Ordinary highlighting and rename stop at 8,192 tokens. Checked
        // references must still distinguish two owners and a free function.
        const padding = Array.from({length:128},(_,i)=>
            `int Offset${i}(int x){return x${' + 1'.repeat(28)};}`).join('\n');
        const wide = member.replace('int Read(int n)',
            'record Y{int v;operation int Read(int y){return self.v-y;}} int Read(int n)')
            .replace('+Read(n);','+Y(n).Read(2)+Read(n);')+'\n'+padding;
        async function checkWide() {
            for (const [decl,use] of [['Read(int x)','Read(1)'],['Read(int y)','Read(2)'],['Read(int n)','Read(n);']]) {
                const target = link(local,decl,'Read'), call = link(local,use,'Read');
                assert.deepEqual(await query('definition',local,use),target);
                assert.deepEqual(await refs(local,use),[target,call]);
                assert.deepEqual(await refs(local,decl,false),[call]);
            }
            assert.deepEqual(codes(local),[]);
            assert.equal(await classification(local,'Read(1)'),undefined);
        }
        await change(local,wide);
        await checkWide();
        await change(local,wide.replace('Read(1)','Read(false)'));
        assert.equal(await query('definition',local,'Read(false)'),null);
        assert.deepEqual(await refs(local,'Read(false)'),[]);
        assert.deepEqual(codes(local),['MS5108']);
        await change(local,wide.replace('}}','} operation long Read(long y){return y;}}'));
        await withdrawn(local,'Read(1)','1)+Y');
        assert.deepEqual(codes(local),['MS5103']);
        await change(local,'// moved declarations\r\n'+wide);
        await checkWide();

        // The same selector can refer to an inherited field or to a distinct
        // field on another record. Padding must not change either identity.
        const grouped = '('.repeat(129)+'Measure(n)'+')'.repeat(129);
        const fields = [
            'namespace Survey;',
            'private shape Reading {int amount;}',
            'private record Meter extends Reading {int extra;}',
            'private record Other {int amount; int spare;}',
            'private Meter Measure(int n){return Meter(n,2);}',
            'private Other Make(int n){return Other(n,3);}',
            'public int main(int n){',
            '    var item=Measure(n);',
            '    return Measure(n).extra+Measure(n).amount+item.amount+'+grouped+'.amount+Make(n).amount + 0;',
            '}'
        ].join('\n');
        async function checkFields() {
            for (const [name,decl,uses] of [
                ['extra','extra;}',['extra+']],
                ['amount','amount;}',['amount+item','amount+(','amount+Make']],
                ['amount','amount; int spare',['amount + 0']]
            ]) {
                const target = link(local,decl,name);
                const sites = uses.map(use=>link(local,use,name));
                for (const use of uses) {
                    assert.deepEqual(await query('definition',local,use),target,use);
                    assert.deepEqual(await refs(local,use),[target,...sites],use);
                }
                assert.deepEqual(await refs(local,decl,false),sites,decl);
            }
            assert.deepEqual(codes(local),[]);
        }
        await change(local,fields);
        await checkFields();
        assert.deepEqual((await query('documentHighlight',local,'amount+item')).map(t=>t.kind),[3,2,2,2]);
        assert.equal((await query('prepareRename',local,'item=Measure')).placeholder,'item');
        const paddedFields = fields+'\n'+padding;
        await change(local,paddedFields);
        await checkFields();
        assert.equal(await classification(local,'extra+'),undefined);
        assert.deepEqual(await query('documentHighlight',local,'amount+item'),[]);
        assert.equal(await query('prepareRename',local,'item=Measure'),null);
        await change(local,paddedFields.replace('Make(n).amount','Make(n).extra'));
        assert.equal(await query('definition',local,'extra + 0'),null);
        assert.deepEqual(await refs(local,'extra + 0'),[]);
        assert.deepEqual(codes(local),['MS5100']);
        await change(local,'// moved fields\r\n'+paddedFields);
        await checkFields();

        // These trees have the same depth. A checked choice must preserve
        // the receiver when the total number of arm visits passes 128.
        function choice(leaves) {
            if (leaves===1) return 'item';
            const left = Math.floor(leaves/2);
            return 'if(n>0){'+choice(left)+'}else{'+choice(leaves-left)+'}';
        }
        const balanced = leaves => [
            'namespace Survey;',
            'private record Meter {int amount;}',
            'private record Other {int amount; int extra;}',
            'public int main(int n){var item=Meter(n);var other=Other(n,0);',
            '    return ('+choice(leaves)+').amount+other.amount + 0;}'
        ].join('\n');
        async function checkChoice(source) {
            await change(local,source);
            for (const [decl,use] of [['amount;}','amount+other'],['amount; int extra','amount + 0']]) {
                const target = link(local,decl,'amount'), field = link(local,use,'amount');
                assert.deepEqual(await query('definition',local,use),target,use);
                assert.deepEqual(await refs(local,use),[target,field],use);
                assert.deepEqual(await refs(local,decl,false),[field],decl);
            }
            assert.deepEqual(codes(local),[]);
        }
        await checkChoice(balanced(43));
        await checkChoice(balanced(44));
        await checkChoice(balanced(129).replace('else{item}', 'else{(Meter(n))}'));
        const wideChoice = balanced(44)+'\n'+padding;
        await checkChoice(wideChoice);
        for (const source of [balanced(2),wideChoice]) {
            await change(local,source.replace('else{item}', 'else{other}'));
            assert.equal(await query('definition',local,'amount+other'),null);
            assert.deepEqual(await refs(local,'amount+other'),[]);
            assert(codes(local).includes('MS5108'));
        }
        await checkChoice('// moved choices\r\n'+wideChoice);

        const selected = 'namespace Survey; public union Route { Pick(int value); None(); } '+
            'public record Meter{int value; public operation int Read(int offset){return self.value+offset;}} '+
            'public int main(int n){var route=Route.Pick(n); return (route switch { Pick(k)=>Meter(k), None()=>Meter(0) }).Read(1);}';
        await change(local,selected);
        const method = link(local,'Read(int offset)','Read');
        assert.deepEqual(await query('definition',local,'Read(1)'),method);
        assert.deepEqual(codes(local),[]);
        assert.deepEqual(await refs(local,'Read(1)'),[method,link(local,'Read(1)','Read')]);
        assert.equal(await hover(local,'Read(1)'),'Give · int Read(int offset)');
        assert.equal(await signature(local,'1);'),'int Read(int offset)');
        assert.deepEqual((await proposals(local,'Read(1)','Read')).map(i=>i.detail),['int Read(int offset)']);
        assert.deepEqual(await classification(local,'Read(1)'),[4,6,0]);
        await change(local,selected.replace('None()=>Meter(0)','None()=>0'));
        await withdrawn(local,'Read(1)','1);');
        assert(codes(local).length);
        await change(local,selected);
        assert.deepEqual(await query('definition',local,'Read(1)'),method);

        // Closing the same body at one, two or zero types cannot change B.
        const tray = require('./collectionHelpers.cjs').source;
        const forwarded = await open('Forwarded.gv',tray,true);
        const other = 'Head<Rate>(Tray<Rate>(Rate(3),Rate(4)),Rate(5)).cents';
        for (const use of ['Head<int>(Prices, Saved)','Head<int>(Prices, Saved)+'+other,other,'Saved']) {
            await change(forwarded,tray.replace('Head<int>(Prices, Saved)',use));
            assert.equal(await hover(forwarded,'low; }'),'Give · B Tray<B>.low');
            assert.deepEqual(await query('definition',forwarded,'low; }'),link(forwarded,'low; E','low'));
            assert.deepEqual(codes(forwarded),[]);
        }
        console.log('PASS checked call identities, switch receivers, dependency edits, ambiguity and repair');
    } finally {
        await bind();
        updates.off('update',note);
    }
};
