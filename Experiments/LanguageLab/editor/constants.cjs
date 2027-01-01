// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
// Run the real providers and buffers process without starting a desktop.
// Only the VS Code registration, document and presentation APIs are in memory.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const {register} = require('./extension.cjs');

class Position {
    constructor(line,character) { Object.assign(this,{line,character}); }
    translate(line,character) { return new Position(this.line+line,this.character+character); }
}
class Range { constructor(start,end) { Object.assign(this,{start,end}); } }
class TabInputText { constructor(uri) { this.uri=uri; } }
const workspace = {textDocuments:[], onDidChangeTextDocument:f=>workspace.change=f, onDidCloseTextDocument:f=>workspace.close=f};
const window = {tabGroups:{all:[{tabs:[]}]}, setStatusBarMessage(){}, showErrorMessage(message){throw Error(message);}};
const providers = {}, problems = new Map(), context = {subscriptions:[]};
register(context,{
    workspace, window, Position, Range, TabInputText, Uri:{parse:s=>s},
    commands:{registerCommand:(_,f)=>providers.check=f},
    languages:{
        createDiagnosticCollection:()=>problems, match:()=>true,
        registerDefinitionProvider:(_,p)=>providers.definition=p.provideDefinition,
        registerHoverProvider:(_,p)=>providers.hover=p.provideHover,
        registerCompletionItemProvider:(_,p)=>providers.complete=p.provideCompletionItems
    },
    Location:class {constructor(uri,range){Object.assign(this,{uri,range});}},
    CompletionItem:class {constructor(label,kind){Object.assign(this,{label,kind});}},
    CompletionItemKind:{Constant:21,Property:10},
    Diagnostic:class {constructor(range,message){Object.assign(this,{range,message});}},
    DiagnosticSeverity:{Error:0},
    MarkdownString:class {value=''; appendText(s){this.value+=s;}},
    Hover:class {constructor(markdown){this.value=markdown.value;}}
});

function open(name,text=fs.readFileSync(path.join(__dirname,'../examples',name+'.gvx'),'utf8')) {
    const doc = {uri:'file:///unsaved/'+name+'.gvx',version:1,text,getText(){return this.text;},
        offsetAt(pos){return this.text.split('\n').slice(0,pos.line).join('\n').length + Number(pos.line>0) + pos.character;}};
    workspace.textDocuments.push(doc);
    window.tabGroups.all[0].tabs.push({input:new TabInputText(doc.uri)});
    window.activeTextEditor={document:doc};
    return doc;
}
function edit(doc,text) {
    doc.text=text;
    doc.version++;
    workspace.change({document:doc,contentChanges:[{text}]});
}
function at(doc,word,delta=0) {
    const start=doc.text.indexOf(word);
    assert.notEqual(start,-1,word);
    const lines=doc.text.slice(0,start+delta).split('\n');
    return new Position(lines.length-1,lines.at(-1).length);
}
const hover=(doc,word,delta)=>providers.hover(doc,at(doc,word,delta))?.value;
const targets=(doc,word,delta)=>providers.definition(doc,at(doc,word,delta));
function target(doc,word,other,decl,delta=0) {
    const items=targets(doc,word,delta);
    assert(items.some(i=>i.uri===other.uri && i.range.start.line===at(other,decl).line &&
        i.range.start.character===at(other,decl).character),JSON.stringify({word,items}));
}
const complete=(doc,prefix)=>providers.complete(doc,at(doc,prefix,prefix.length),
    {onCancellationRequested:()=>({dispose(){}})});
const labels=async(doc,prefix)=>(await complete(doc,prefix)).map(i=>i.label);
async function expectError(code,doc,token) {
    const result=await providers.check();
    assert.equal(result?.diagnostic?.code,code,JSON.stringify(result?.diagnostic));
    assert(!result.bindings && !result.entries);
    const [d]=problems.get(doc.uri);
    assert.equal(d.code,code);
    assert.deepEqual(d.range.start,at(doc,token));
    return d.message;
}
async function check() {
    const result=await providers.check();
    assert(result?.entries?.length,JSON.stringify(result?.diagnostic));
    assert.equal(problems.size,0);
}
async function test() {
    const pricing=open('Pricing'),pairs=open('Pairs'),app=open('FrozenPrices');
    const source=app.text, library=pricing.text;
    await check();
    const basket='private const Pricing.Box<Pairs.Pair<Pricing.Line>> Store.Basket';
    assert.equal(hover(app,'Basket =').trim(),basket);
    assert.equal(hover(app,'Basket.Value').trim(),basket);
    assert.equal(hover(app,'Basket.Value',6),undefined);
    target(app,'Basket.Value',app,'Basket =');
    target(app,'Box<Pair<Line',pricing,'Box<T> {');
    target(app,'Pair<Line',pairs,'Pair<T> {');
    target(app,'Line>> Basket',pricing,'Line : Priced');
    target(app,'Line>(Open',pricing,'Line : Priced');
    target(app,'Priced {',pricing,'Priced {\n    int Total');
    assert.match(hover(app,'Totals<Line>'),/Pricing.Line.*explicit.*Pricing.Priced/);
    assert.deepEqual(await labels(app,'items.First.'),['Total']);
    assert.deepEqual(await labels(app,'Basket.Value.First.'),['Quantity','Total','UnitPrice']);
    assert.equal((await complete(app,'return Bas')).find(i=>i.label==='Basket')?.detail,basket);

    const stale=complete(app,'Basket.Value.');
    edit(app,source.replace('Totals<Line>','Totals'));
    assert.equal(hover(app,'Basket.Value'),undefined);
    assert.deepEqual(await stale,[]);
    await check();
    assert.match(hover(app,'Totals(Open'),/Pricing.Line.*inferred.*Pricing.Priced/);
    edit(app,source.replace('where T : Priced ', ''));
    await expectError('LAB230',app,'Total, items');
    assert.equal(hover(app,'Totals<Line>'),undefined);
    edit(app,source.replace('Totals<Line>','Totals<Fee>'));
    await expectError('LAB221',app,'Open(Basket)');
    edit(app,source.replace('Totals<Line>(Open(Basket))','Totals<Fee>(Pair(Fee(7), Fee(11)))'));
    await check();
    assert.match(hover(app,'Totals<Fee>'),/Pricing.Fee.*explicit.*Pricing.Priced/);
    edit(app,source);
    edit(pricing,library.replace('Line : Priced','Line'));
    await expectError('LAB210',app,'Pack(Pair');
    assert.deepEqual(targets(app,'Basket.Value'),[]);
    edit(pricing,library.replace('Quantity >= 0','Quantity > 3'));
    assert.match(await expectError('GV2015',app,'Basket ='),/Store.Basket.*Contract/);
    assert.deepEqual(await labels(app,'return Bas'),[]);
    assert.deepEqual(await labels(app,'Basket.Value.First.'),[]);
    edit(pricing,library);
    edit(app,source.replace('Line(1, 50)','Line(1, 1 / 0)'));
    assert.match(await expectError('GV2015',app,'Basket ='),/DivisionByZero/);
    edit(app,source);
    await check();
    assert.equal(hover(app,'Basket.Value').trim(),basket);

    workspace.close(app);
    assert.equal(hover(app,'Basket.Value'),undefined);
    window.tabGroups.all[0].tabs=[];
    const values=open('Values','namespace Values; public const int Amount = 7; private const int Secret = 8;');
    const use=open('Use','namespace Use; import Values; public int Get(){ return Amount; } public int Echo(int Amount){return Amount;} int Cold<T>(T x){ return Amount + 1; }');
    await check();
    target(use,'Amount; }',values,'Amount =');
    assert.equal(hover(use,'Amount; }').trim(),'public const int Values.Amount');
    assert.equal(hover(use,'Amount;}'),undefined);
    target(use,'Amount + 1',values,'Amount =');
    assert.deepEqual(await labels(use,'Get(){ return '),['Amount']);
    assert.deepEqual(await labels(use,'Get(){ return Am'),['Amount']);
    assert.deepEqual(await labels(use,'Echo(int Amount){return Am'),[]);
    const original=values.text;
    const oldNames=complete(use,'Get(){ return Am');
    edit(values,original.replace('public const','private const'));
    assert.deepEqual(await oldNames,[]);
    await expectError('LAB223',use,'Amount; }');
    assert.equal(hover(use,'Amount; }'),undefined);
    assert.deepEqual(await labels(use,'Get(){ return Am'),[]);
    edit(values,original.replace('= 8','= 1 / 0'));
    assert.match(await expectError('GV2015',values,'Secret ='),/Values.Secret.*DivideByZero/);
    edit(values,'// moved 💡\r\n'+original);
    await check();
    target(use,'Amount; }',values,'Amount =');
    const consumer=use.text;
    edit(use,consumer.replace('import Values;', 'import Values; import Other;'));
    open('Other','namespace Other; public const int Amount = 9;');
    window.activeTextEditor={document:use};
    await expectError('LAB204',use,'Amount; }');
    assert.deepEqual(await labels(use,'Get(){ return Am'),[]);
    edit(use,consumer);
    await check();
    target(use,'Amount; }',values,'Amount =');
    workspace.close(use);
    window.tabGroups.all[0].tabs=[];
    const consoleApp=open('Invoice');
    const invoice=consoleApp.text;
    edit(consoleApp,invoice+'\nprivate const int Hidden = 1 / 0;\n');
    assert.match(await expectError('GV2015',consoleApp,'Hidden ='),/Store.Hidden/);
    edit(consoleApp,invoice);
    await check();
    console.log('PASS lab buffers and providers, typed constants, constraints, stale completion, private access, checked diagnostics and repair');
}
test().catch(e=>{console.error(e);process.exitCode=1;}).finally(()=>{
    for (const subscription of context.subscriptions) subscription?.dispose?.();
});
