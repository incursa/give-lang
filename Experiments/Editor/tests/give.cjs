// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const assert = require('node:assert/strict');
const {spawn} = require('node:child_process');
const {once, EventEmitter} = require('node:events');
const fs = require('node:fs');
const path = require('node:path');
const rpc = require('../client/node_modules/vscode-jsonrpc/node');

// Validate delimiter captures separately from compiler navigation. The
// TextMate close pattern refers back to the opening quote run as group 1.
function checkRawGrammar() {
    const grammar = require('../client/grammar.json');
    const raw = grammar.patterns.filter(p=>p.name==='string.quoted.triple.give');
    for (const dollars of [0,1,2,3,4,7]) for (const quotes of [3,4,7]) {
        const marker = '$'.repeat(dollars)+'"'.repeat(quotes);
        const rule = raw.find(p=>new RegExp('^'+p.begin,'u').test(marker));
        const opened = new RegExp('^'+rule.begin,'u').exec(marker);
        assert.equal(opened[0], marker);
        assert.equal(opened[1], '"'.repeat(quotes));
        assert.equal(rule.end, '\\1');
        if (!dollars || dollars>3) assert.equal(rule.patterns, undefined);
        else {
            const region = rule.patterns[0];
            const hole = region.include ? grammar.repository.hole : region;
            for (const width of [1,2,3]) {
                const accepts = new RegExp('^'+hole.begin+'$','u').test('{'.repeat(width));
                assert.equal(accepts, width===dollars);
            }
        }
    }
}
checkRawGrammar();
{
    const {patterns} = require('../client/grammar.json');
    const token = new RegExp('^' + patterns.find(p=>p.name==='constant.numeric.monadsharp').match + '$','u');
    for (const n of ['0xF0_FF','0x_FFu','0b_01','1_000_000','18446744073709551615UL','0b10_01','0xFFu','42lU']) assert(token.test(n),n);
    const character = patterns.find(p=>p.name==='string.quoted.single.give');
    const escape = new RegExp('^'+character.patterns[0].match+'$','u');
    for (const text of ["\\'",'\\u1234','\\U0001F3B8','\\\\','\\n']) assert(escape.test(text),text);
}

async function test() {
    const child = spawn('dotnet',[path.resolve(__dirname,'../client/server/Monad.LanguageServer.dll')],
        {stdio:['pipe','pipe','inherit']});
    const exit = once(child,'exit');
    const session = rpc.createMessageConnection(new rpc.StreamMessageReader(child.stdout),new rpc.StreamMessageWriter(child.stdin));
    const updates = new EventEmitter();
    session.onNotification('textDocument/publishDiagnostics',p=>updates.emit('update',p));
    session.listen();
    let textDocument;
    const example = file => fs.readFileSync(path.resolve(__dirname,'../../../examples/unified',file),'utf8');
    const request = (method,extra={}) => session.sendRequest('monadsharp/'+method,{textDocument,...extra});
    const query = (method,character) => session.sendRequest('textDocument/'+method,{textDocument,position:{line:0,character}});
    async function diagnostics(action) {
        const next = once(updates,'update');
        await action();
        const [update] = await next;
        assert.equal(update.uri,textDocument.uri);
        assert.equal(update.version,textDocument.version);
        return update.diagnostics;
    }
    const attach = manifest => diagnostics(()=>request('giveProject',{manifest}));
    function edit(text) {
        ++textDocument.version;
        return diagnostics(()=>session.sendNotification('textDocument/didChange',{textDocument,contentChanges:[{text}]}));
    }
    async function completions(text) {
        await edit(text);
        return (await query('completion', text.length)).map(x=>x.label);
    }
    try {
        await session.sendRequest('initialize',{capabilities:{}});
        if (['--snapshots','--semantic-queries','--operation-sites','--contracts','--folds','--record-recovery',
            '--fulfillment','--generic-receivers','--nested-receivers','--multiline-lists','--generic-aliases','--collection-helpers',
            '--projected-foreach','--peer-helpers','--peer-foreach','--nested-fields','--fixed-fields','--private-unary',
            '--guarded-members','--inferred-calls','--inferred-peers','--inferred-constants','--component-library',
            '--inferred-pairs','--template-pairs','--indexed-dictionary'].some(flag=>process.argv.includes(flag)))
            return await require('./constants.cjs')(session, updates, beginGroup);
        if (process.argv.includes('--console-library')) return await require('./consoleLibrary.cjs').protocol(session,updates);
        if (process.argv.includes('--entry-safety')) return await require('./entrySafety.cjs')(session, updates);
        if (process.argv.includes('--division')) return await require('./divisionSafety.cjs')(session, updates);
        await require('./drafts.cjs')(session, updates);
        if (process.argv.includes('--drafts')) return;
        if (process.argv.includes('--application')) return await require('./application.cjs')(session,updates);
        await require('./frozen.cjs')(session, updates);
        if (process.argv.includes('--frozen')) return;
        await require('./divisionSafety.cjs')(session, updates);
        await require('./entrySafety.cjs')(session, updates);
        for (const file of ['Bill','Bytes','Frames','Label','Projection','Readings']) {
            const source = file+'.gv';
            textDocument = {uri:'file:///offline/'+source,version:1};
            await diagnostics(()=>session.sendNotification('textDocument/didOpen',{
                textDocument:{...textDocument,languageId:'monadsharp',text:example(source)}
            }));
            assert.deepEqual(await attach(example(source+'.json')),[],file);
            assert.equal(await request('profile'),'give');
        }
        const manifest = example('Readings.gv.json');
        await assert.rejects(request('giveProject',{manifest:null,textDocument:{...textDocument,version:0}}),e=>e.code===-32801);
        assert.equal(await request('profile',{expectedManifest:manifest}),'give');
        await assert.rejects(request('profile',{expectedManifest:'{}'}),e=>e.code===-32801);
        await assert.rejects(request('run'),e=>e.code===-32803 && /Give/.test(e.message));
        assert.deepEqual(await edit('long main(int a,int b){return Widen(a)+b;}'),[]); // planning limit only
        assert.ok((await edit('view main(bytes input){return Slice(input,0,1);}')).some(d=>d.code==='GV2005'));
        await assert.rejects(request('profile',{expectedManifest:manifest}),e=>e.code===-32803);
        const typed = 'shape Has { int x; } record Box { int x; } int main(int n){var a=Box(n);var b=((a.x));var ok=(a is Has);if(ok){return b;}else{return 0;}}';
        assert.deepEqual(await edit(typed),[]);
        assert.match((await query('hover',typed.indexOf('ok)'))).contents.value,/bool ok/);
        assert.match((await query('hover',typed.indexOf('b;'))).contents.value,/int b/);
        const target = typed.lastIndexOf('Has');
        assert.equal((await query('definition',target)).range.start.character,typed.indexOf('Has'));
        const mistyped = await edit(typed.replace('is Has','is Box'));
        assert(mistyped.some(d=>d.code==='GV2011' && d.range.start.character===target));
        assert.deepEqual(await edit(typed),[]);
        assert.equal((await query('definition',target)).range.start.character,typed.indexOf('Has'));
        const malformed = await edit('long main(int n){return n;} long Bad(text x){return ByteAt(x,0);}');
        assert(malformed.some(d=>d.code==='MS5108'),JSON.stringify(malformed));
        const entry = () => request('profile',{expectedManifest:manifest,describeEntry:true});
        assert.deepEqual(await edit('text main(){return "Hello, Give!";}'),[]);
        assert.deepEqual(await entry(),{inputs:0,output:'text',consoleApp:false});
        const primitive = "ulong main(ulong word){var mask=0xff_ffUL;var symbol='🎸';var digit=word[^1];var x=word;x[0]=digit;return x.WithBit(1, 1) & mask;}";
        assert.deepEqual(await edit(primitive),[]);
        assert.deepEqual(await entry(),{inputs:1,output:'ulong',consoleApp:false});
        const hoverAt = async key => (await query('hover',primitive.indexOf(key)))?.contents.value;
        assert.match(await hoverAt('0xff'),/ulong literal.*64 bits/);
        assert.match(await hoverAt('mask='),/ulong mask/);
        assert.match(await hoverAt('🎸'),/char.*U\+1F3B8.*4 UTF-8 bytes/);
        assert.match(await hoverAt('symbol='),/char symbol/);
        assert.match(await hoverAt('digit='),/bit digit/);
        assert.match(await hoverAt('[^1'),/bit.*least significant/);
        assert.match(await hoverAt('^1'),/most significant bit/);
        assert.match(await hoverAt('WithBit'),/ulong WithBit\(integer index, bit value\)/);
        const bitHelp = await query('signatureHelp',primitive.lastIndexOf(', 1')+2);
        assert.equal(bitHelp.activeParameter,1);
        assert.equal(bitHelp.signatures[0].label,'ulong WithBit(integer index, bit value)');
        assert.equal((await query('definition',primitive.indexOf('x[0]'))).range.start.character,primitive.indexOf('x='));
        assert.deepEqual(await query('completion',primitive.indexOf('🎸')),[]);
        const wrongDigit = primitive.replace('=digit;', '=true;');
        const assignment = (await edit(wrongDigit)).find(d=>d.code==='GV2074');
        assert.equal(assignment.range.start.character,wrongDigit.indexOf('true'));
        assert.match(assignment.message,/bit/);
        assert.deepEqual(await edit(primitive),[]);
        for (const [expr,type,kind,fields] of [
            ['Attempt(Unhex(s))','BytesResult','bytes',['ok','error','value']],
            ['Optional(true,2U)','UIntOption','uint',['hasValue','value']],
            ['Attempt((char)65)','CharResult','char',['ok','error','value']]
        ]) {
            for (const direct of [false,true]) {
                const receiver = direct ? expr : 'part';
                const code = `${kind} main(string s){${direct?'':'var part='+expr+';'}return ${receiver}.value;}`;
                assert.deepEqual(await edit(code),[]);
                const at = code.indexOf('.value')+1;
                const suggestions = await query('completion',at);
                assert.deepEqual(suggestions.map(x=>x.label).sort(),fields.slice().sort());
                const info = (await query('hover',at)).contents.value;
                assert(info.includes(kind+' '+type+'.value') && !info.includes('#'+kind));
                assert.equal(await query('definition',at),null);
            }
        }
        const surrogate = primitive.replace('🎸','\\uD800');
        const badCharacter = (await edit(surrogate)).find(d=>d.code==='GV2070');
        assert.equal(badCharacter.range.start.character,surrogate.indexOf("'"));
        assert.deepEqual(await completions("char main(){return 'q"),[]);
        const primitiveTypes = await completions('public ');
        for (const name of ['byte','sbyte','short','ushort','int','uint','long','ulong','bit','char'])
            assert(primitiveTypes.includes(name),name);
        for (const receiver of ['ulong main(ulong n){return n.', 'ulong main(){var x=1UL;return x.',
                'uint main(int n){return ((uint)n).','uint main(uint n){return n.WithBit(0,1).',
                'uint main(Part p){return p.n.']) {
            const prefix = receiver.includes('Part') ? 'record Part {uint n;} ' : '';
            assert((await completions(prefix + receiver)).includes('WithBit'), receiver);
        }
        for (const type of ['bytes','string','char','bool','bit'])
            assert(!(await completions('int main('+type+' n){return n.')).includes('WithBit'),type);
        const userType = await completions('record byte {int value;} int main(byte n){return n.');
        assert(userType.includes('value') && !userType.includes('WithBit'),JSON.stringify(userType));
        const bitIndexes = await completions('bit main(uint x){return x[');
        assert(bitIndexes.includes('^') && !bitIndexes.includes('..'),JSON.stringify(bitIndexes));
        assert.deepEqual(await edit(primitive),[]);
        console.log('PASS Give words, contextual names, bit edits, character hover, invalid scalar and repair');
        const table = "string main(int i){return '🎸'+\"=\"+(char)Digits[i];} const bytes Digits=Unhex(\"4142\");";
        const tableUse = table.indexOf('Digits');
        assert.deepEqual(await edit(table),[]);
        const digits = (await query('completion',tableUse)).find(i=>i.label==='Digits');
        assert.equal(digits.kind,21);
        assert.equal(digits.detail,'const bytes Digits');
        assert.match((await query('hover',tableUse)).contents.value,/const bytes Digits/);
        assert.match((await query('hover',table.indexOf('[i]'))).contents.value,/int .*one byte/);
        assert.equal((await query('definition',tableUse)).range.start.character,table.lastIndexOf('Digits'));
        const broken = table.replace('4142','4Z');
        const issue = (await edit(broken)).find(d=>d.code==='GV2015');
        assert.equal(issue.range.start.character,broken.indexOf('Unhex'));
        assert.match(issue.message,/Digits/);
        assert.deepEqual(await edit(table),[]);
        console.log('PASS typed byte constant, character concatenation, navigation and bad initializer repair');
        const words = 'string main(){return Title;} const string Title = "💡e\\u0301\\u0000";';
        assert.deepEqual(await edit(words),[]);
        const use = words.indexOf('Title');
        const title = (await query('completion',use)).find(i=>i.label==='Title');
        assert.equal(title.kind,21);
        assert.equal(title.textEdit.newText,'Title');
        assert.equal(title.detail,'const string Title');
        assert.match((await query('hover',use+1)).contents.value,/const string Title$/);
        assert.equal((await query('definition',use+1)).range.start.character,words.lastIndexOf('Title'));
        assert.equal((await query('documentSymbol',use)).find(i=>i.name==='Title').kind,14);
        assert((await query('completion',0)).some(i=>i.label==='const'));
        const literal = words.indexOf('💡');
        const hint = await query('hover',literal);
        assert.match(hint.contents.value,/8 UTF-8 bytes · 4 Unicode scalars · 5 UTF-16 units/);
        assert.equal(hint.range.end.character,words.lastIndexOf('"')+1);
        assert.deepEqual(await query('completion',literal+2),[]);
        const wrong = words.replace('Title;', 'Title();');
        assert((await edit(wrong)).some(d=>d.code==='GV2015'));
        assert.equal(await query('signatureHelp',wrong.indexOf('Title(')+6),null);
        const badText = words.replace('💡','\\uD800');
        const invalid = (await edit(badText)).find(d=>d.code==='GV2020');
        assert.equal(invalid.range.start.character,literal);
        assert.equal(invalid.range.end.character,literal+6);
        assert.equal(await query('hover',literal),null);
        await assert.rejects(entry(),e=>e.code===-32803);
        assert.deepEqual(await edit(words.replace('💡','a'.repeat(500))),[]);
        assert.deepEqual(await entry(),{inputs:0,output:'text',consoleApp:false});
        assert.deepEqual(await edit('namespace App; public text main(text name){return Concat("Hello, ", name);}'),[]);
        assert.deepEqual(await entry(),{inputs:1,output:'text',consoleApp:false});
        assert.deepEqual(await completions('text main(){return "Hello'),[]);
        assert.deepEqual(await completions('text main(){return Concat("incomplete'),[]);
        const template = 'string main(int count){var n=count+1;return Concat($"💡 {Next(n, count)} {n}", "!");} int Next(int x,int y){return x+y;}';
        assert.deepEqual(await edit(template),[]);
        const hole = template.indexOf('Next(');
        assert.deepEqual(await query('completion',template.indexOf('💡')+2),[]);
        assert.match((await query('hover',template.indexOf('💡'))).contents.value,
            /string fragment · 5 UTF-8 bytes · 2 Unicode scalars · 3 UTF-16 units/);
        assert((await query('completion',hole)).some(x=>x.label==='Next'));
        assert.equal((await query('definition',hole+1)).range.start.character,template.lastIndexOf('Next('));
        assert.equal((await query('definition',hole+5)).range.start.character,template.indexOf('n=count'));
        assert.match((await query('hover',hole+8)).contents.value,/int count/);
        const inside = await query('signatureHelp',hole+8);
        assert.equal(inside.signatures[0].label,'int Next(int x, int y)');
        assert.equal(inside.activeParameter,1);
        assert.equal(await query('signatureHelp',template.indexOf('{n}')+1),null);
        assert.equal((await query('signatureHelp',template.indexOf('"!"'))).activeParameter,1);
        const holeError = (await edit(template.replace('Next(n, count)', 'Next(n, true)'))).find(x=>x.code==='MS5108');
        assert.equal(holeError.range.start.character,hole+8);
        assert.equal(holeError.range.end.character,hole+12);
        assert.deepEqual(await edit(template),[]);
        assert.deepEqual(await completions('string main(){return """raw \\ literal'),[]);
        const packing = fs.readFileSync(path.resolve(__dirname,'../../../examples/learn/Packing.gv'),'utf8')
            .replace(/\r?\n/g,'\r\n');
        assert.deepEqual(await edit(packing),[]);
        const pencils = packing.split('\n').findIndex(x=>x.includes('{{pencils}}'));
        const column = packing.split('\n')[pencils].indexOf('{{pencils}}')+2;
        const atHole = method=>session.sendRequest('textDocument/'+method,
            {textDocument,position:{line:pencils,character:column}});
        assert((await atHole('completion')).some(x=>x.label==='pencils'));
        assert.equal((await atHole('definition')).range.start.line,3);
        const nonText = (await edit(packing.replace('{{pencils}}','{{Byte(pencils)}}'))).find(d=>d.code==='GV2029');
        assert.deepEqual(nonText.range,{start:{line:pencils,character:column},end:{line:pencils,character:column+13}});
        assert((await edit(packing.replace('{{pencils}}','{{}}'))).some(d=>d.code==='GV2026'));
        assert((await atHole('completion')).some(x=>x.label==='pencils'));
        assert.deepEqual(await edit(packing),[]);
        assert.equal((await atHole('definition')).range.start.line,3);
        assert.deepEqual(await entry(),{inputs:1,output:'text',consoleApp:false});
        const indexed = 'int main(bytes data) { var end=1; var part=data[Start(1, 2)..^end]; var item=part[^1]; return item; } int Start(int a, int b){return a+b;}';
        assert.deepEqual(await edit(indexed),[]);
        const sign = indexed.indexOf('^end');
        assert.equal((await query('definition',sign+1)).range.start.character,indexed.indexOf('end='));
        assert.match((await query('hover',sign)).contents.value,/current end/);
        assert.match((await query('hover',sign-1)).contents.value,/end excluded.*Retain/);
        assert.match((await query('hover',indexed.indexOf('part[')+4)).contents.value,/one byte.*Bounds/);
        assert.match((await query('hover',indexed.indexOf('part['))).contents.value,/view part/);
        assert.match((await query('hover',indexed.lastIndexOf('item'))).contents.value,/int item/);
        assert.equal((await query('signatureHelp',indexed.indexOf(', 2')+2)).activeParameter,1);
        for (const [type, input, unit, last] of [
            ['char','"🎸A"',/char.*Unicode scalar.*Bounds/,/last Unicode scalar/],
            ['int','Byte(7)',/int.*one byte.*Bounds/,/last byte/],
            ['bit','42UL',/bit.*least significant bit.*Bounds/,/most significant bit/]
        ]) {
            const text = type+' main(int i){var item=('+input+')[i]; return if(i==0){item}else{('+input+')[^1]};}';
            assert.deepEqual(await edit(text),[]);
            for (const pos of [text.indexOf('['), text.lastIndexOf(']')])
                assert.match((await query('hover',pos)).contents.value,unit);
            assert.match((await query('hover',text.indexOf('^'))).contents.value,last);
            assert.match((await query('hover',text.lastIndexOf('item'))).contents.value,new RegExp(type+' item'));
        }
        const wrongIndex = 'char main(string s){return ("🎸"+s)[^false];}';
        const indexError = (await edit(wrongIndex)).find(d=>d.code==='GV2032');
        assert.equal(indexError.range.start.character,wrongIndex.indexOf('false'));
        assert.equal(indexError.range.end.character,wrongIndex.indexOf('false')+5);
        assert.deepEqual(await edit(wrongIndex.replace('false','1')),[]);
        assert.match((await query('hover',wrongIndex.indexOf('['))).contents.value,/char.*Unicode scalar/);
        const nestedIndex = 'int main(bytes b){var n=1; return ByteAt(b[n..^n], 0);}';
        assert.deepEqual(await edit(nestedIndex),[]);
        assert.equal(await query('signatureHelp',nestedIndex.indexOf('^n')+1),null);
        assert.equal((await query('signatureHelp',nestedIndex.indexOf('], 0')+3)).activeParameter,1);
        const badDistance = (await edit(indexed.replace('^end','^Widen(end)'))).find(d=>d.code==='GV2032');
        assert.deepEqual(badDistance.range,{start:{line:0,character:sign+1},end:{line:0,character:sign+11}});
        assert.match(badDistance.message,/Narrow/);
        const borrow = (await edit('bytes main(bytes b){return b[1..];}')).find(d=>d.code==='MS5109');
        assert.match(borrow.message,/Retain/);
        const unfinishedIndex = await completions('int main(bytes b){var n=1;return b[');
        for (const key of ['n','^','..']) assert(unfinishedIndex.includes(key),key);
        assert((await completions('int main(bytes b){var n=1;return b[n..')).includes('^'));
        assert.deepEqual(await edit(indexed),[]);
        const counted = 'int main(int weeks){var dollars=0;for(var week=0;week<weeks;week++){dollars=dollars+week;}return dollars;}';
        assert.deepEqual(await edit(counted),[]);
        assert.match((await query('hover',counted.indexOf('for'))).contents.value,/exclusive int bound once/);
        for (const part of ['week<','week++','week;']) {
            const at = counted.indexOf(part);
            assert.equal((await query('definition',at)).range.start.character,counted.indexOf('week='));
            assert.match((await query('hover',at)).contents.value,/int week/);
        }
        assert.equal((await query('definition',counted.indexOf('dollars=dollars'))).range.start.character,counted.indexOf('dollars=0'));
        const wrongLimit = counted.replace('week<weeks','week<true');
        const limitIssue = (await edit(wrongLimit)).find(d => d.code==='GV2034');
        assert.equal(limitIssue.range.start.character,wrongLimit.indexOf('true'));
        assert.deepEqual(await edit(counted),[]);
        const scanning = 'int main(bytes data){var sum=0;foreach(var item in data){if(item==0){continue;}if(item==255){break;}var delta=item*2;sum=sum+delta;}return sum;}';
        assert.deepEqual(await edit(scanning),[]);
        assert.match((await query('hover',scanning.indexOf('foreach'))).contents.value,/byte sequence once/);
        assert.match((await query('hover',scanning.indexOf('break'))).contents.value,/stop before/);
        assert.equal((await query('definition',scanning.indexOf('item*'))).range.start.character,scanning.indexOf('item in'));
        assert.equal((await query('definition',scanning.indexOf('delta;'))).range.start.character,scanning.indexOf('delta='));
        const labelsAt = async offset => (await query('completion',offset)).map(i=>i.label);
        const inLoop = await labelsAt(scanning.indexOf('sum+delta'));
        const afterLoop = await labelsAt(scanning.indexOf('return sum')+7);
        assert(inLoop.includes('delta') && inLoop.includes('item') && afterLoop.includes('sum'));
        assert(!afterLoop.includes('delta') && !afterLoop.includes('item'));
        const exits = await labelsAt(scanning.indexOf('break'));
        assert(exits.includes('continue') && exits.includes('break') && exits.includes('return'));
        for (const source of ['data','(data)','"🎸A"','prefix + data']) {
            for (const extra of ['', "if(item=='!'){return total;}"]) {
                const walk = `int main(string data){var prefix="é";var total=0;foreach(var item in ${source}){${extra}total=total+(int)item;}return total;}`;
                assert.deepEqual(await edit(walk),[]);
                const use = walk.indexOf('item;}');
                assert.match((await query('hover',walk.indexOf('foreach'))).contents.value,/Unicode scalar is a char/);
                assert.match((await query('hover',use)).contents.value,/char item/);
                assert.equal((await query('definition',use)).range.start.character,walk.indexOf('item in'));
                assert((await query('completion',use)).some(x=>x.label==='item' && x.detail==='char'));
                assert(!(await labelsAt(walk.lastIndexOf('return total')+7)).includes('item'));
            }
        }
        const starts = await completions('int main(int n){var x=0;');
        assert(starts.includes('for') && starts.includes('foreach'));
        const scopes = 'int main(int n){var sum=0;{var unit=n;sum=sum+unit;}'
            + '{var unit=1;sum=sum+unit;}return sum;}';
        assert.deepEqual(await edit(scopes),[]);
        for (const point of [scopes.indexOf('unit;'),scopes.lastIndexOf('unit;')]) {
            assert.equal((await query('definition',point)).range.start.character,scopes.lastIndexOf('unit=',point));
            assert.equal((await query('definition',point-8)).range.start.character,scopes.indexOf('sum=0'));
        }
        assert(!(await labelsAt(scopes.indexOf('return sum')+7)).includes('unit'));
        const sibling = 'int main(int n){if(n>0){var x=1;return x;}else{var x=2;return x;}}';
        assert.deepEqual(await edit(sibling),[]);
        assert.equal((await query('definition',sibling.indexOf('x;'))).range.start.character,sibling.indexOf('x='));
        assert.equal((await query('definition',sibling.lastIndexOf('x;'))).range.start.character,sibling.lastIndexOf('x='));
        const reuse = 'int main(int n){var total=0;{var rate=2;total=rate*n;}var rate=3;return total+rate;}';
        assert.deepEqual(await edit(reuse),[]);
        for (const [use,decl] of [['rate*n','rate=2'],['rate;','rate=3']])
            assert.equal((await query('definition',reuse.indexOf(use))).range.start.character,reuse.indexOf(decl));
        const armLoop = 'int main(int n){var sum=0;if(n>0){for(var i=0;i<n;i++){sum=sum+i;}return sum;}else{return n;}}';
        assert.deepEqual(await edit(armLoop),[]);
        assert.equal((await query('definition',armLoop.indexOf('sum=sum'))).range.start.character,armLoop.indexOf('sum='));
        const seats = 'int main(int n){var sum=0;for(var row=0;row<n;row++){var total=0;'
            + 'for(var col=0;col<row+1;col++){{var unit=5;total=total+unit;}if(col==2){break;}}'
            + 'if(total==5){continue;}sum=sum+total;}return sum;}';
        assert.deepEqual(await edit(seats),[]);
        for (const [use, declaration] of [['row+1','row='],['col==','col='],['total=total','total=0'],
                                          ['unit;','unit='],['sum=sum','sum=0'],['row++','row='],['col++','col=']]) {
            const definition = await query('definition',seats.indexOf(use));
            assert.equal(definition?.range?.start.character,seats.indexOf(declaration),use);
        }
        const innermost = await labelsAt(seats.indexOf('total+unit'));
        for (const name of ['sum','n','row','total','col','unit']) assert(innermost.includes(name),name);
        const nextVisit = await labelsAt(seats.indexOf('sum+total'));
        assert(nextVisit.includes('row') && nextVisit.includes('total') && !nextVisit.includes('col') && !nextVisit.includes('unit'));
        assert.match((await query('hover',seats.indexOf('row+'))).contents.value,/int row/);
        assert.match((await query('hover',seats.indexOf('continue'))).contents.value,/innermost/);
        const transfer = await labelsAt(seats.indexOf('break'));
        for (const name of ['continue','break','return','if','for','foreach','sum','total'])
            assert(transfer.includes(name),name);
        assert(!transfer.includes('row') && !transfer.includes('col') && !transfer.includes('unit'));
        const ended = await labelsAt(seats.indexOf('return sum'));
        assert(ended.includes('return') && !ended.includes('break') && !ended.includes('continue'));
        const leaked = seats.replace('return sum;','return total;');
        assert((await edit(leaked)).some(d=>d.code==='MS5105' && d.range.start.character===leaked.lastIndexOf('total;')));
        assert.equal(await query('definition',leaked.lastIndexOf('total;')),null);
        assert.deepEqual(await edit(seats),[]);
        const ticket = 'int main(int n){var price=12;var buy=(int count,int fee)=>{if(count<=0){return 0;}return count*price+fee;};'
            + 'price=15;var sum=buy(n,1);return sum;}';
        assert.deepEqual(await edit(ticket),[]);
        for (const [use,decl] of [['buy(n','buy='],['count*','count,'],['price+','price=12'],['fee;','fee)']])
            assert.equal((await query('definition',ticket.indexOf(use)))?.range.start.character,ticket.indexOf(decl),use);
        assert.match((await query('hover',ticket.indexOf('buy(n'))).contents.value,/int buy\(int count, int fee\).*local function/);
        assert.match((await query('hover',ticket.indexOf('count*'))).contents.value,/int count/);
        const costs = await query('signatureHelp',ticket.indexOf('n,1')+2);
        assert.equal(costs.signatures[0].label,'int buy(int count, int fee)');
        assert.equal(costs.activeParameter,1);
        const priceBody = await labelsAt(ticket.indexOf('count*'));
        assert(priceBody.includes('count') && priceBody.includes('price') && !priceBody.includes('buy'));
        const priceAfter = await labelsAt(ticket.indexOf('buy(n'));
        assert(priceAfter.includes('buy') && !priceAfter.includes('count') && !priceAfter.includes('fee'));
        const wrongCall = ticket.replace('buy(n,1)','buy(n,true)');
        assert((await edit(wrongCall)).some(d=>d.code==='MS5108' && d.range.start.character===wrongCall.indexOf('true')));
        assert.deepEqual(await edit(ticket),[]);
        const nestedFn = 'int main(int n){var sum=0;for(var i=0;i<n;i++){var f=(int x)=>{var y=x;return y+i+sum;};'
            + 'sum=f(1);}return sum;}';
        assert.deepEqual(await edit(nestedFn),[]);
        const insideFn = await labelsAt(nestedFn.indexOf('return y'));
        assert(insideFn.includes('y') && !insideFn.includes('sum') && !insideFn.includes('break') && !insideFn.includes('continue'));
        assert.equal((await query('definition',nestedFn.indexOf('i+sum')))?.range.start.character,nestedFn.indexOf('i=0'));
        assert.equal((await query('definition',nestedFn.indexOf('f(1')))?.range.start.character,nestedFn.indexOf('f='));
        assert(!(await labelsAt(nestedFn.lastIndexOf('sum;'))).includes('f'));
        const cash = 'record Cents{int units;public static Cents operator +(Cents a,Cents b){return Cents(a.units+b.units);}} ' +
            'int main(int n){var p=Cents(n);return (p+Cents(1)).units;}';
        assert.deepEqual(await edit(cash),[]);
        const plus = cash.lastIndexOf('+');
        assert.match((await query('hover',plus)).contents.value,
            /Cents Cents\.operator \+\(Cents, Cents\).*checked.*no conversions/);
        assert.equal((await query('definition',plus)).range.start.character,cash.indexOf('+'));
        assert.equal(await query('definition',cash.indexOf('+b.units')),null);
        assert.equal((await query('definition',cash.lastIndexOf('units'))).range.start.character,cash.indexOf('units'));
        const members = await labelsAt(cash.lastIndexOf('units'));
        assert(members.includes('units') && !members.includes('op_Addition'));
        const mistaken = cash.replace('p+Cents(1)','p+1');
        assert((await edit(mistaken)).some(d=>d.code==='MS5108' && d.range.start.character===plus &&
            d.message.includes('(Cents, int)')));
        assert.equal(await query('definition',plus),null);
        assert.deepEqual(await edit(cash),[]);
        assert.equal((await query('definition',plus)).range.start.character,cash.indexOf('+'));
        const callText = 'text main(){return Concat("a,b", "c");}';
        await edit(callText);
        assert.deepEqual(await query('completion',callText.indexOf('a,b')+1),[]);
        assert.equal((await query('signatureHelp',callText.indexOf(', "c"')+2)).activeParameter,1);
        assert((await completions('text main(){return ')).includes('Concat'));
        assert((await edit('text main(){return "\\q";}')).some(d => d.code === 'GV2020'));
        await assert.rejects(entry(),e=>e.code===-32803);
        const head = 'namespace Demo; import Give.Console; public int main(){';
        assert.deepEqual(await edit(head+'Console.WriteLine("Hello!");return 0;}'),[]);
        const declarations = ' record Label{operation string Read(){return self.value;} string value;}' +
            ' Label Make(string x){return Label(x);}';
        for (const receiver of ['label', 'Label("Give")', 'Make("Give")', '(label)', 'alias', '(if (true) { label } else { alias })']) {
            const start = head+'var label = Label("Give"); var alias = label; Console.WriteLine("Hello, " + '+receiver+'.';
            const program = start+'Read());return 0;}'+declarations;
            assert.deepEqual(await edit(program),[],receiver);
            const items = await query('completion',start.length);
            assert.deepEqual(items.map(i=>i.label).sort(),['Read','value'],receiver);
            const def = await query('definition',start.length+1);
            assert.equal(def.range.start.character,program.lastIndexOf('Read()'),receiver);
            assert.match((await query('hover',start.length+1)).contents.value,/string Read\(\)/);
            assert.equal((await query('signatureHelp',start.length+5)).signatures[0].label,'string Read()');
            await edit(start+');return 0;}'+declarations);
            assert.deepEqual((await query('completion',start.length)).map(x=>x.label).sort(),['Read','value'],receiver);
        }
        const fares = fs.readFileSync(path.resolve(__dirname,'../../../examples/learn/Fares.gv'),'utf8')
            .trim().replace(/\s+/g,' ');
        for (const code of [fares, fares.replace('(if (','if (').replace('}).Total','}.Total'),
            fares.replace('party.size);','((party).size));')]) {
            assert.deepEqual(await edit(code),[]);
            const member = code.indexOf('.Total') + 1;
            assert.deepEqual((await query('completion',member)).map(x=>x.label).sort(),['Total','cents']);
            assert.equal((await query('definition',member+1)).range.start.character,code.lastIndexOf('Total('));
            assert.match((await query('hover',member+1)).contents.value,/int Total\(int count\)/);
            const help = await query('signatureHelp',member+6);
            assert.equal(help.signatures[0].label,'int Total(int count)');
            assert.equal(help.activeParameter,0);
        }
        const wrongFare = fares.replace('Total(party.size)', 'Total(party.IsGroup())');
        const mismatch = (await edit(wrongFare)).find(x=>x.code==='MS5108');
        assert.match(mismatch.message,/Argument 1 of 'Price.Total' expects int, got bool/);
        assert.equal(mismatch.range.start.character,wrongFare.lastIndexOf('party.IsGroup()'));
        assert.equal(mismatch.range.end.character,mismatch.range.start.character+'party.IsGroup()'.length);
        const arity = (await edit(fares.replace('Total(party.size)','Total()'))).find(x=>x.code==='MS5107');
        assert.match(arity.message,/expects 1 argument\(s\), got 0/);
        assert.deepEqual(await edit(fares),[]);
        const field = 'string main(){return Make("!").value;}'+declarations;
        assert.deepEqual(await edit(field),[]);
        assert.equal((await query('definition',field.indexOf('.value')+1)).range.start.character,field.lastIndexOf('value;'));
        assert.deepEqual(await entry(),{inputs:0,output:'text',consoleApp:false});
        assert.deepEqual(await completions('int main(){return Missing().'),[]);
        // Type names are collected before resolving the alias, even below main.
        const legacy = 'string main(){return string(7);} record string { int number; }';
        assert.deepEqual(await edit(legacy),[]);
        assert.deepEqual(await entry(),{inputs:0,output:'string',consoleApp:false});
        assert.equal((await query('completion',0)).find(i=>i.label==='string').detail,'Record');
        const access = 'int main(){return string(7).number;} record string { int number; }';
        assert.deepEqual(await edit(access),[]);
        const number = access.indexOf('.number')+1;
        assert.deepEqual((await query('completion',number)).map(i=>i.label),['number']);
        assert.equal((await query('definition',number+1)).range.start.character,access.lastIndexOf('number;'));
        assert.deepEqual(await edit('string main(string string){return string + "!";}'),[]);
        assert.deepEqual(await entry(),{inputs:1,output:'text',consoleApp:false});
        assert.match((await query('completion',0)).find(i=>i.label==='string').detail,/Unicode/);
        // The actual invoice lesson in an in-memory buffer, including an
        // incomplete selector, a wrong operand and an edit back to validity.
        const invoice = fs.readFileSync(path.resolve(__dirname,'../../../examples/invoice/Invoice.gv'),'utf8');
        const location = (text,offset) => {
            const lines = text.slice(0,offset).split('\n');
            return {line:lines.length-1,character:lines.at(-1).length};
        };
        const inspect = (method,text,offset) => session.sendRequest('textDocument/'+method,
            {textDocument,position:location(text,offset)});
        assert.deepEqual(await edit(invoice),[]);
        const atTotal = invoice.indexOf('item.Total()')+'item.'.length;
        assert.deepEqual((await inspect('definition',invoice,atTotal+1)).range.start,
            location(invoice,invoice.indexOf('Total() {')));
        assert.match((await inspect('hover',invoice,atTotal+1)).contents.value,/int Total\(\)/);
        const incomplete = invoice.replace('item.Total()', 'item.');
        await edit(incomplete);
        assert.deepEqual((await inspect('completion',incomplete,atTotal)).map(x=>x.label).sort(),
            ['IsFree','Quantity','Total','UnitPrice']);
        const badInvoice = invoice.replace('FormatInt(item.Total())','item.Total()');
        const badTotal = (await edit(badInvoice)).find(d=>d.code==='MS5108');
        assert.match(badTotal.message,/FormatInt/);
        assert.deepEqual(badTotal.range.start,location(badInvoice,badInvoice.indexOf('item.Total()')));
        assert.deepEqual(await edit(invoice),[]);
        assert.deepEqual(await entry(),{inputs:1,output:'int',consoleApp:true});
        const guests = fs.readFileSync(path.resolve(__dirname,'../../../examples/learn/GuestList.gv'),'utf8');
        assert.deepEqual(await edit(guests),[]);
        assert.deepEqual(await entry(),{inputs:1,output:'text',consoleApp:false});
        const cleanCall = guests.indexOf('Clean(');
        assert.deepEqual((await inspect('definition',guests,cleanCall+1)).range.start,
            location(guests,guests.lastIndexOf('Clean(')));
        assert.match((await inspect('hover',guests,cleanCall+1)).contents.value,/lines Clean\(lines names\)/);
        const badGuests = guests.replace('SplitLines(raw)','raw');
        const wrongArg = (await edit(badGuests)).find(d=>d.code==='MS5108');
        assert.match(wrongArg.message,/expects lines, got text/);
        assert.deepEqual(wrongArg.range.start,location(badGuests,badGuests.indexOf('raw);',cleanCall)));
        await assert.rejects(entry(),e=>e.code===-32803);
        // Columns in the LSP are UTF-16 offsets, including supplementary characters.
        const unicode = 'string main(int n) {\r\n    return "🚲 // " + n;\r\n}';
        assert.deepEqual(await edit(unicode),[]);
        const wide = unicode.replace('int n','long n');
        const badNumber = (await edit(wide)).find(d=>d.code==='MS5108');
        const numberAt = wide.lastIndexOf('n;');
        assert.deepEqual(badNumber.range,{start:location(wide,numberAt),end:location(wide,numberAt+1)});
        assert.deepEqual(await edit(unicode.replace('+ n;', '+ FormatInt(n);')),[]);
        assert.deepEqual(await edit(guests),[]);
        assert.deepEqual(await edit(head+'Console.WriteLine("Count: " + 7);return 0;}'),[]);
        const reversed = await edit(head+'Console.WriteLine(7 + " items");return 0;}');
        assert(reversed.some(d => d.code === 'MS5108' && d.message.includes('FormatInt')));
        assert.deepEqual(await edit(head+'Console.WriteLine("Hello, Give!" + " Me");return 0;}'),[]);
        assert.deepEqual(await entry(),{inputs:0,output:'int',consoleApp:true});
        assert((await completions(head+'con')).includes('Console'));
        assert.deepEqual(await completions(head+'Console.'),['Write','WriteLine','WriteLineStyled','WriteStyled']);
        assert.deepEqual(await edit(head+'Console.WriteLine(Console.SupportsColor()); return 0;}'),[]);
        assert.deepEqual(await entry(),{inputs:0,output:'int',consoleApp:true});
        assert.deepEqual(await edit(head+'Console.WriteLine(Console.DisplayWidth("界")); return 0;}'),[]);
        assert.deepEqual(await entry(),{inputs:0,output:'int',consoleApp:true});
        assert.deepEqual(await edit(head+'Console.Write("Prompt: "); int value=Console.Read(); return value;}'),[]);
        assert.deepEqual(await entry(),{inputs:0,output:'int',consoleApp:true,consoleInput:true});
        assert.deepEqual(await edit(head+'Console.WriteLine(); return 0;}'),[]);
        assert.deepEqual(await entry(),{inputs:0,output:'int',consoleApp:true});
        const scoped = 'namespace P; static class Fees { private int Cut(){return 1;} public int Get(){return Fees.Cut();} } '+
            'int Cut(){return 2;} public int main(){return Fees.Get();}';
        assert.deepEqual(await edit(scoped),[]);
        const insideClass = scoped.indexOf('Fees.Cut()') + 5;
        assert((await query('completion',insideClass)).some(x=>x.label==='Cut'));
        assert.equal((await query('definition',insideClass+1)).range.start.character,scoped.indexOf('Cut()'));
        const outside = scoped.indexOf('Fees.Get()') + 5;
        assert.deepEqual((await query('completion',outside)).map(x=>x.label),['Get']);
        assert((await edit(scoped.replace('Fees.Get()', 'Fees.Cut()'))).some(d=>d.code==='GV4014'));
        for(const method of ['definition','hover','signatureHelp'])
            assert.equal(await query(method,outside+(method==='signatureHelp'?4:1)),null);
        assert((await completions('namespace P; ')).includes('internal'));
        assert.deepEqual(await completions('static class Math { int Six(){return 6;} } int main(){return Math.'),['Six']);
        assert((await completions('record Box{int count; operation int Total(){return self.')).includes('count'));
        const types = await completions('');
        for (const type of ['int','long','bytes','lines','text','string','view','slices','longs','indexed','counts'])
            assert(types.includes(type),type);
        const names = await completions('long main(lines input){var value=');
        assert(names.includes('Decode') && names.includes('Narrow') && names.includes('Retain'));
        for (const op of ['Fold','FoldBytes','Require','Recover','true','false','if']) assert(names.includes(op),op);
        for (const arm of ['', 'x } else { ', 'if (true) { ']) {
            const items = await completions('int main(int x){return if (x > 0) { ' + arm);
            assert(items.includes('x') && items.includes('if') && !items.includes('return') && !items.includes('var'),
                'expected expressions inside an unfinished conditional');
        }
        for (const prefix of ['int main(int x){ ', 'int main(int x){if (x > 0) { ', 'int main(int x){var y = x; ']) {
            const items = await completions(prefix);
            assert(items.includes('return') && items.includes('var') && !items.includes('x'),
                'expected statements in a block');
        }
        assert.deepEqual(await edit('int main(){return Fold(100,0,F);}int F(int a,int i){return a+(10>>1);}'),[]);
        assert(!names.includes('ReadText') && !names.includes('read'));
        assert.deepEqual(await completions('long main(lines input){var value=Decode(input, '),['Numbers.Int32','Http.Status']);
        const stages = await completions('int Good(int n){return n;} long Bad(int n){return n;} long main(ints xs){return Map(xs, ');
        assert.deepEqual(stages,['Good']);
        assert.deepEqual(await completions('int Good(int n){return n;} long main(ints xs){return Map(Filter(xs,Good), '),['Good']);
        assert.deepEqual(await completions('int Add(int x,int i){return x+i;}int Bad(int x){return x;}int main(){return Fold(1,0, '),['Add']);
        const nested = 'int main(int n){if (n > 0) {var next = n + 1; if (next > 2) {return next;}';
        const alternatives = await completions(nested + ' ');
        assert(alternatives.includes('else') && alternatives.includes('return') && alternatives.includes('next'));
        assert.deepEqual(await completions(nested + ' else '), ['if']);
        const outer = nested + ' else if (next == 2) {return n;} else {return 0;} }';
        const afterOuter = await completions(outer + ' ');
        assert(afterOuter.includes('else') && afterOuter.includes('return') && !afterOuter.includes('next'));
        assert.deepEqual(await completions(outer + ' else '), ['if']);
        assert.deepEqual(await edit(outer + ' else {return -1;}}'), []);
        const local = await query('definition',nested.lastIndexOf('next;')+1);
        assert.equal(local.range.start.character,nested.indexOf('next ='));
        const otherArm = await completions(outer + ' else {return ');
        assert(otherArm.includes('n') && !otherArm.includes('next'));
        assert(!(await completions('int main(){return if (true) {1} else ')).includes('if'));
        const states = 'record State { int id; } record Nested { State item; } ' +
            'State Next(State value, int n) {return value;} ' +
            'Nested Bad(Nested x, int n) {return x;} bool FlagStep(bool x, int n){return x;} ' +
            'string LabelStep(text x, int n) {return x;} int Add(int x,int n){return x+n;} ' +
            'long Wide(long x,int n){return x+n;} ';
        const steps = seed => completions(states+'int main(State initial){return Fold(2,'+seed+', ');
        assert.deepEqual((await steps('0')).sort(),['Add','Wide']);
        assert.deepEqual(await steps('2147483648'),['Wide']);
        assert.deepEqual(await steps('-(2147483648)'),['Wide']);
        assert.deepEqual((await steps('+(-2147483648)')).sort(),['Add','Wide']);
        const signed = 'int main(int price){return -(+price);}';
        assert.deepEqual(await edit(signed),[]);
        assert.equal((await query('definition', signed.lastIndexOf('price')+1)).range.start.character,
            signed.indexOf('price'));
        const badSign = signed.replace('+price','false');
        const signError = (await edit(badSign)).find(d=>d.code==='MS5108');
        assert.equal(signError.range.start.character,badSign.indexOf('(' ,badSign.indexOf('-')));
        assert((await completions('int main(int price){return -')).includes('price'));
        assert.deepEqual(await edit(signed),[]);
        assert.deepEqual(await steps('State(1)'),['Next']);
        assert.deepEqual(await steps('initial'),['Next']);
        assert.deepEqual(await steps('true'),['FlagStep']);
        assert.deepEqual(await steps('"a"'),['LabelStep']);
        assert.deepEqual((await steps('unknown')).sort(),['Add','FlagStep','LabelStep','Next','Wide']);
        const expr = 'bytes main(bytes input){return Retain(';
        await edit(expr);
        assert.equal((await query('signatureHelp',expr.length)).signatures[0].label,'bytes Retain(view input)');
        assert.equal(manifest[0], '{');
        for (const invalid of ['{',manifest.replace('Readings','Other'),'{"profile":"data",'+manifest.slice(1),
            '{"schema":"give.project.v3",'+manifest.slice(1),' '.repeat(16385)])
            assert.equal((await attach(invalid))[0].code,'GVEDITOR');
        await attach(manifest);
        await edit('int main(){return 1;}');
        await diagnostics(()=>request('selectProfile',{profile:'integer'}));
        assert.equal((await request('run')).reference.values.result,1);
        assert.deepEqual(await attach('{'),[]); // explicit override survives manifest changes
        await diagnostics(()=>request('selectProfile',{profile:'auto'}));
        assert.equal(await request('profile'),'give');
        assert.deepEqual(await attach(null),[]);
        assert.equal(await request('profile'),'give-draft');
        await assert.rejects(request('run'), e=>e.code===-32803 && /Give Project/.test(e.message));
        await session.sendNotification('textDocument/didClose',{textDocument});
        await assert.rejects(request('giveProject',{manifest}),e=>e.code===-32602);
        // The consumer sees a record named string, but Label still returns
        // primitive text in the namespace where it was defined.
        const files = [
            ['Old','namespace Old; public record string {int n;} public string New(int n){return string(n);}'],
            ['Labels','namespace Labels; public string Label(string s){return s;} public const string Prefix = "💡";'],
            ['Client','namespace Client; import Old; import Labels; public int Test(int n){return New(n).n + Length(Label("x") + Prefix);}']
        ];
        const docs = [];
        for (const [name,text] of files) {
            textDocument = {uri:'file:///offline/'+name+'.gv',version:1};
            docs.push(textDocument);
            await diagnostics(()=>session.sendNotification('textDocument/didOpen',{
                textDocument:{...textDocument,languageId:'monadsharp',text}
            }));
        }
        const pack = await session.sendRequest('monadsharp/givePackage',{textDocuments:docs});
        assert(pack.valid);
        const client = files[2][1];
        const label = client.indexOf('Label("x")');
        assert.match((await query('hover',label+1)).contents.value,/text Label\(text s\)/);
        assert.equal((await query('signatureHelp',label+6)).signatures[0].label,'text Label(text s)');
        assert.equal((await query('definition',label+1)).uri,docs[1].uri);
        assert.equal((await query('definition',client.indexOf('.n ')+1)).uri,docs[0].uri);
        const prefix = client.indexOf('Prefix');
        assert.equal((await query('definition',prefix+1)).uri,docs[1].uri);
        assert.match((await query('hover',prefix+1)).contents.value,/const text Prefix$/);
        assert.equal((await query('completion',prefix)).find(i=>i.label==='Prefix').kind,21);
        await session.sendRequest('monadsharp/givePackage',{textDocuments:[]});
        beginGroup('constant and template projects');
        await require('./constants.cjs')(session, updates, beginGroup);
        beginGroup('member and application projects');
        await require('./access.cjs')(session, updates);
        await require('./operators.cjs')(session);
        await require('./capture.cjs')(session, updates);
        await require('./contextual.cjs')(session, updates);
        await require('./embedded.cjs')(session, updates);
        await require('./periods.cjs')(session, updates);
        await require('./application.cjs')(session, updates);
        beginGroup('pinned package and editable library');
        await require('./packageRun.cjs').protocol(session);
        await require('./consoleLibrary.cjs').protocol(session,updates);
        console.log('PASS six unified projects, check vs plan, borrowed lifetime, helpers, completion, stale and explicit profile');
    } finally {
        await session.sendRequest('shutdown');
        await session.sendNotification('exit');
        session.dispose();
        assert.equal((await exit)[0],0);
    }
}
// Each group includes its own checks and can invoke checkout builds. Limit
// each group independently so earlier builds cannot consume the last one's time.
let group = 'standalone projects and diagnostics';
const timeout = setTimeout(()=>{
    console.error('Give stdio timeout in ' + group);
    process.exit(1);
},20000);
function beginGroup(name) {
    group = name;
    timeout.refresh();
}
test().catch(error=>{ console.error(error); process.exitCode=1; }).finally(()=>clearTimeout(timeout));
