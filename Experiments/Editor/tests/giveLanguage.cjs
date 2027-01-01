// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const assert = require('node:assert/strict');
const {spawn} = require('node:child_process');
const {once, EventEmitter} = require('node:events');
const fs = require('node:fs');
const path = require('node:path');
const rpc = require('../client/node_modules/vscode-jsonrpc/node');

async function test() {
    const child = spawn('dotnet',[path.resolve(__dirname,'../client/server/Monad.LanguageServer.dll')],
        {stdio:['pipe','pipe','inherit']});
    const exit = once(child,'exit');
    const session = rpc.createMessageConnection(new rpc.StreamMessageReader(child.stdout),new rpc.StreamMessageWriter(child.stdin));
    const events = new EventEmitter();
    session.onNotification('textDocument/publishDiagnostics',p=>events.emit('update',p));
    session.listen();
    const uri = 'untitled:GiveLesson';
    let version = 0, text;
    const request = (name,args={})=>session.sendRequest('textDocument/'+name,{textDocument:{uri,version},...args});
    const lesson = name=>fs.readFileSync(path.resolve(__dirname,'../../../examples/learn/'+name+'.gv'),'utf8');
    const at = (needle,delta=0)=>{
        const i = text.indexOf(needle);
        assert(i>=0,needle);
        const lines = text.slice(0,i+delta).split('\n');
        return {line:lines.length-1,character:lines.at(-1).length};
    };
    const query = (name,needle,delta=0)=>request(name,{position:at(needle,delta)});
    const rename = (needle,newName)=>request('rename',{position:at(needle),newName});
    const format = (insertSpaces=true)=>request('formatting',{options:{tabSize:2,insertSpaces}});
    function apply(edits) {
        const lines = text.split('\n');
        for (const {range:{start,end},newText} of [...edits].reverse()) {
            assert.equal(start.line,end.line);
            const s = lines[start.line];
            lines[start.line]=s.slice(0,start.character)+newText+s.slice(end.character);
        }
        return lines.join('\n');
    }
    async function edit(next,valid=true) {
        text=next;
        const textDocument = {uri,version:++version};
        const update=once(events,'update');
        if (version===1) await session.sendNotification('textDocument/didOpen',{textDocument:{...textDocument,text,languageId:'monadsharp'}});
        else await session.sendNotification('textDocument/didChange',{textDocument,contentChanges:[{text}]});
        const [reply]=await update;
        assert.equal(reply.version,version);
        if (valid) assert.deepEqual(reply.diagnostics,[]);
        else assert(reply.diagnostics.length,text);
        return reply.diagnostics;
    }
    try {
        const {capabilities:c}=await session.sendRequest('initialize',{capabilities:{
            textDocument:{documentSymbol:{hierarchicalDocumentSymbolSupport:true}}
        }});
        assert(c.renameProvider.prepareProvider && c.documentFormattingProvider && c.documentHighlightProvider);
        const tokens=async()=>{
            const {data}=await request('semanticTokens/full');
            let line=0,col=0;
            const result=[];
            const lines=text.split('\n');
            for (let i=0;i<data.length;i+=5) {
                line+=data[i]; col=(data[i]?0:col)+data[i+1];
                const name=lines[line].slice(col,col+data[i+2]);
                result.push([name,c.semanticTokensProvider.legend.tokenTypes[data[i+3]],data[i+4]]);
            }
            return result;
        };
        const probes = [
            ['--alternatives',require('./alternatives.cjs')],
            ['--array-foreach',require('./arrayForeach.cjs')],
            ['--text-ranges',require('./textRanges.cjs')],
            ['--loop-updates',require('./loopUpdates.cjs')],
            ['--text-composition',require('./textComposition.cjs')]
        ];
        const focused = probes.filter(([flag])=>process.argv.includes(flag));
        for (const [,probe] of focused.length ? focused : probes)
            await probe({edit,query,request,tokens,apply,at,rename});
        if (focused.length) return;
        await edit(lesson('Freight'));
        assert.deepEqual((await query('definition','extra }')).range.start,at('extra;'));
        assert.equal((await request('references',{position:at('extra;'),context:{includeDeclaration:true}})).length,2);
        assert.deepEqual((await tokens()).filter(t=>t[0]==='extra'),[['extra','property',6],['extra','property',4]]);
        assert.deepEqual((await query('documentHighlight','total;')).map(t=>t.kind),[3,3,2,2]);
        assert.equal((await query('signatureHelp','7, 4',3)).activeParameter,1);
        assert((await query('completion','extra }')).some(i=>i.label==='extra'));
        assert.equal(await query('prepareRename','extra }'),null);
        const loop=await rename('i++','parcelIndex');
        assert.equal(loop.documentChanges[0].edits.length,4);
        assert.deepEqual(loop.documentChanges[0].textDocument,{uri,version});
        await edit(apply(loop.documentChanges[0].edits));
        await assert.rejects(request('rename',{textDocument:{uri,version:version-1},position:at('total;'),newName:'sum'}),e=>e.code===-32801);
        for (const name of ['price','return','false','a.b','x y','1x','X'.repeat(65)])
            await assert.rejects(rename('total;',name),e=>e.code===-32803);
        await edit(lesson('Tickets'));
        const main=(await request('documentSymbol')).find(n=>n.name==='main');
        assert(main.children.some(t=>t.kind===12 && t.name==='early'));
        const editLocal=async (token,name,count)=>{
            const change=(await rename(token,name)).documentChanges[0];
            assert.equal(change.edits.length,count,token);
            await edit(apply(change.edits));
        };
        await editLocal('price = 15','cost',4);
        await editLocal('count <=','earlyCount',3);
        assert(text.includes('(int count) => count * cost'));
        await editLocal('early(2)','special',3);
        await edit(lesson('Packing'));
        await editLocal('pencils =','amount',2);
        assert(text.includes('"pencils": {{amount}}'));
        assert.deepEqual(await format(false),[{range:{start:at('    var'),end:at('var')},newText:'\t'},
            {range:{start:at('    return'),end:at('return')},newText:'\t'}]);
        const body='int main(){\r\nvar n=1; // } 💡\r\nreturn n;\r\n  }';
        await edit(body);
        await edit(apply(await format()));
        assert.equal(text,'int main(){\r\n  var n=1; // } 💡\r\n  return n;\r\n}');
        assert.deepEqual(await format(),[]);
        await edit(body.replace('return n;', 'return missing;'),false);
        assert.deepEqual(await tokens(),[]);
        assert.deepEqual(await format(),[]);
        assert.equal(await query('prepareRename','n=1'),null);
        await assert.rejects(rename('n=1','a'),e=>e.code===-32803);
        await edit('// 💡 repaired\n'+body);
        assert.equal((await query('prepareRename','n=1')).placeholder,'n');
        await edit(lesson('Welcome'));
        assert.equal((await request('references',{position:at('Greeting()'),context:{includeDeclaration:false}})).length,1);
        assert((await tokens()).some(([n,k])=>n==='Greeting' && k==='method'));
        const action = range => request('codeAction',{range,context:{diagnostics:[],only:['quickfix']}});
        const prologue = 'namespace Lesson;\r\nimport Give.Console;\r\npublic int main(){\r\n';
        const example = prologue + '    int x = 5; // 💡\r\n    Console.WriteLine("Value of x: " + x);\r\n' +
            '    x = x + 10;\r\n    Console.WriteLine("New value of x: " + x);\r\n    return 0;\r\n}';
        await edit(example);
        assert.deepEqual(await action({start:at('int x'),end:at('return 0')}),[]);
        assert.equal((await query('definition','+ x);',2)).range.start.line,3);
        assert.match(JSON.stringify(await query('hover','x = 5')),/int x/);
        await editLocal('x = 5','quantity',5);
        assert(text.includes('int quantity = 5; // 💡'));
        const reversed = example.replace('"Value of x: " + x', 'x + " before"')
            .replace('"New value of x: " + x', 'x + " after"');
        let ds = await edit(reversed,false);
        for (let i=0; i<2; ++i) {
            const diagnostic = ds.find(d=>d.code==='MS5108');
            assert(diagnostic && diagnostic.message.includes('FormatInt'),JSON.stringify(ds));
            assert.deepEqual(await action({start:at('x = 5'),end:at('x = 5')}),[]);
            const items=await action(diagnostic.range);
            assert.equal(items.length,1);
            const [change] = items[0].edit.documentChanges;
            assert.deepEqual(change.textDocument,{uri,version});
            assert.deepEqual(change.edits,[{range:diagnostic.range,newText:'FormatInt(x)'}]);
            ds=await edit(apply(change.edits),i===1);
        }
        assert.equal(text,reversed.replaceAll('(x + "', '(FormatInt(x) + "'));
        ds=await edit('int main(){int x;return 0;}',false);
        assert(ds.some(d=>d.code==='GV2120' && d.message.includes('initializer')));
        ds=await edit('int main(){byte cost=256;return 0;}',false);
        assert(ds.some(d=>d.code==='MS5109' && d.message.includes('cost') && d.message.includes('byte')));
        assert.match((await query('hover','cost=256')).contents.value,/declared byte cost.*unverified/);
        await edit('long main(int amount){long result=amount;return result;}');
        assert.match(JSON.stringify(await query('hover','result;')),/long result/);
        await edit('record Price { int cents; } int main(int n){ Price item=Price(n); Price[] rows=Append(Price[](),item);return rows[0].cents;}');
        for (const marker of ['Price item','Price[] rows']) {
            const link = await query('definition',marker,1);
            assert.deepEqual(link?.range.start,at('Price {'),marker);
        }
        for (const bad of [
            'string main(long n){return "tag=" + n;}',
            'string main(int n){return FormatInt(n+true);}',
            'string FormatInt(int n){return "ignored";} string main(int n){return n + "x";}'
        ]) {
            ds=await edit(bad,false);
            for (const diagnostic of ds) assert.deepEqual(await action(diagnostic.range),[]);
        }
        ds=await edit('string main(int x){return (x /* note */ + 1) + " units";}',false);
        const grouped = (await action(ds[0].range))[0].edit.documentChanges[0];
        await edit(apply(grouped.edits));
        assert(text.includes('FormatInt((x /* note */ + 1))'));
        const consoleText = prologue+'    Console.Write("Count? ");\r\n    bool ok=Console.HasLine();\r\n' +
            '    if(ok){text line=Console.ReadLine(); Console.WriteLine(line);}\r\n' +
            '    int next=Console.Read(); Console.WriteLine(next); Console.WriteLine(); return 0;\r\n}';
        await edit(consoleText);
        for (const [name,kind] of [['HasLine','bool'],['ReadLine','text'],['Read','int']]) {
            const atCall='Console.'+name+'(';
            const signature=await query('signatureHelp',atCall,atCall.length);
            assert.equal(signature?.signatures[0].label,kind+' Console.'+name+'()');
            assert.match(JSON.stringify(await query('hover',atCall,9)),/EOF/);
        }
        const blank = await query('signatureHelp','Console.WriteLine();',18);
        assert.equal(blank.signatures[blank.activeSignature].label,'Console.WriteLine()');
        const arg = await query('signatureHelp','Console.WriteLine(next)',18);
        assert.match(arg.signatures[arg.activeSignature].label,/scalar/);
        const picks = async src=>{
            await edit(src,false);
            return (await query('completion','Console.',8)).map(i=>i.label).sort();
        };
        const measurements=['DisplayWidth','GraphemeAt','GraphemeCount'];
        const capabilities=['IsInteractive','SupportsColor','SupportsStyle'];
        const values=[...measurements,...capabilities];
        assert.deepEqual(await picks(prologue+'    Console.'),['Write','WriteLine','WriteLineStyled','WriteStyled']);
        assert.deepEqual(await picks(prologue+'    int n = Console.'),[...values,'HasLine','Read','ReadLine'].sort());
        assert.deepEqual(await picks(prologue.replace('main()','main(int s)')+'    int n = Console.'),values);
        assert.deepEqual(await picks(prologue.replace('public int main()', 'private int Cells(text value)')+
            '    return Console.'),measurements);
        const details=fs.readFileSync(path.resolve(__dirname,'../../ConsoleChecks/Details.gv'),'utf8');
        await edit(details);
        assert.match((await query('signatureHelp','42, "bold',4)).signatures[0].label,/text style/);
        assert.equal((await query('signatureHelp','B", 1',4)).activeParameter,1);
        assert.match(JSON.stringify(await query('hover','GraphemeAt')),/zero-based/);
        assert.match(JSON.stringify(await query('hover','SupportsColor')),/colors/);
        assert((await tokens()).some(([word,role])=>word==='GraphemeAt' && role==='method'));
        await edit(prologue+'    return Console.DisplayWidth("界");\r\n}');
        assert.match(JSON.stringify(await query('hover','DisplayWidth')),/Control characters fail with InvalidValue/);
        await edit('int main(int n){int total=n; return total;}');
        assert((await query('completion','{int total',1)).some(i=>i.label==='int'));
        assert((await query('completion','{int total',1)).some(i=>i.label==='string'));
        console.log('PASS typed locals, integer text fixes, Console signatures, suggestions and EOF help');
        await edit('namespace Learn;\n',false);
        assert((await query('completion','\n',1)).some(i=>i.label==='record'));
        console.log('PASS Give 101 language services, rename safety, indentation, semantic tokens, diagnostics and repair');
    } finally {
        await session.sendRequest('shutdown');
        await session.sendNotification('exit');
        assert.equal((await exit)[0],0);
        session.dispose();
    }
}
test().catch(e=>{console.error(e);process.exitCode=1;});
