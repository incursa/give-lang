// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// node tests/libraryTokens.cjs <temperature example directory>
// Use the same published CLI and language server as the extension.
const assert = require('node:assert/strict');
const {spawn,execFileSync} = require('node:child_process');
const {createHash} = require('node:crypto');
const {once} = require('node:events');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const {pathToFileURL} = require('node:url');
const rpc = require('../client/node_modules/vscode-jsonrpc/node');
const server = path.resolve(process.argv[3] ?? path.join(__dirname,'../client/server'));
const cli = path.resolve(process.argv[4] ?? path.join(server,'tools/Monad.Library.dll'));

function pin(source,manifest,name='ThermalUnits') {
    const cwd = fs.mkdtempSync(path.join(os.tmpdir(),'give-library-'));
    try {
        fs.writeFileSync(path.join(cwd,name+'.gv'),source);
        fs.writeFileSync(path.join(cwd,name+'.gv.json'),manifest);
        const bytes = execFileSync('dotnet',[cli,'pack',name,name+'.gv'],{cwd});
        const sha256 = createHash('sha256').update(bytes).digest('hex');
        assert.deepEqual(JSON.parse(bytes).sources,[source]);
        return {text:source,uri:'give-module:/'+sha256+'/0.gv.txt',module:{sha256,bytes:bytes.toString('base64')}};
    } finally { fs.rmSync(cwd,{recursive:true,force:true}); }
}

function site(file,needle,word) {
    const [scope,anchor] = Array.isArray(needle) ? needle : ['',needle];
    const from = file.text.indexOf(scope);
    assert(from>=0,scope);
    const index = file.text.indexOf(anchor,from);
    assert(index>=0 && anchor.includes(word),anchor);
    const lines = file.text.slice(0,index+anchor.indexOf(word)).split(/\r\n|\r|\n/);
    const start = {line:lines.length-1,character:lines.at(-1).length};
    return {uri:file.uri,range:{start,end:{...start,character:start.character+word.length}}};
}

async function test(dir) {
    assert(dir,'Expected a directory containing ThermalUnits.gv and both consumer projects');
    const child = spawn('dotnet',[path.join(server,'Monad.LanguageServer.dll')],
        {stdio:['pipe','pipe','inherit']});
    const exit = once(child,'exit');
    const rpcClient = rpc.createMessageConnection(new rpc.StreamMessageReader(child.stdout),new rpc.StreamMessageWriter(child.stdin));
    const issues = new Map();
    rpcClient.onNotification('textDocument/publishDiagnostics',p=>issues.set(p.uri,p.diagnostics));
    rpcClient.listen();
    const doc = ({uri,version})=>({uri,version});
    const ask = (method,file,args={})=>rpcClient.sendRequest('textDocument/'+method,{textDocument:doc(file),...args});
    async function open(name) {
        const file = path.resolve(dir,name+'.gv');
        const text = fs.readFileSync(file,'utf8'), manifest = fs.readFileSync(file+'.json','utf8');
        const f = {uri:pathToFileURL(file).href,version:1,text,manifest};
        await rpcClient.sendNotification('textDocument/didOpen',{textDocument:{...doc(f),languageId:'monadsharp',text}});
        await rpcClient.sendRequest('monadsharp/giveProject',{textDocument:doc(f),manifest});
        return f;
    }
    async function change(f,text) {
        f.text=text;
        f.version++;
        await rpcClient.sendNotification('textDocument/didChange',{textDocument:doc(f),contentChanges:[{text}]});
    }
    const bind = (files,...pins)=>rpcClient.sendRequest('monadsharp/givePackage',{
        textDocuments:files.map(doc),library:{modules:pins.map(p=>p.module),recordEntries:[]}});
    const data = async f=>(await ask('semanticTokens/full',f)).data;
    let legend;
    async function marks(file,count) {
        const tokens = await data(file);
        assert.deepEqual(issues.get(file.uri),[],file.uri);
        assert.equal(tokens.length%5,0);
        let line=0, column=0, end=0;
        const lines=file.text.split(/\r\n|\r|\n/);
        const result = new Map();
        for (let i=0;i<tokens.length;i+=5) {
            const [delta,offset,length,kind,flags] = tokens.slice(i,i+5);
            line+=delta;
            column=(delta ? 0 : column)+offset;
            assert((delta || column>=end) && length>0 && column+length<=lines[line].length);
            end=column+length;
            result.set(line+':'+column,[lines[line].slice(column,end),legend.tokenTypes[kind],flags]);
        }
        if (count!==undefined) assert.equal(result.size,count,file.uri);
        // Definitions are independent evidence for the exact owner of each use.
        return async (anchor,word,kind,flags,owner,decl)=>{
            const {start} = site(file,anchor,word).range;
            assert.deepEqual(result.get(start.line+':'+start.character),[word,kind,flags],String(anchor));
            if (owner) assert.deepEqual(await ask('definition',file,{position:start}),site(owner,decl,word),String(anchor));
        };
    }
    async function withdrawn(files) {
        for (const f of files) assert.deepEqual(await data(f),[],f.uri);
    }
    try {
        const init = await rpcClient.sendRequest('initialize',{capabilities:{}});
        legend=init.capabilities.semanticTokensProvider.legend;
        assert.deepEqual(legend.tokenTypes,['keyword','variable','parameter','function','type','property','method','operator']);
        assert.deepEqual(legend.tokenModifiers,['modification','declaration','readonly']);
        const declaration=2, readonly=4;
        const lib=await open('ThermalUnits'), reading=await open('Reading'), difference=await open('Difference');
        const clients=[reading,difference], all=[lib,...clients], source=lib.text;
        const cases=[[reading,'Reading','celsiusTenths','reading'],[difference,'Difference','differenceTenths','difference']];
        async function checked(owner) {
            const own = owner===lib && await marks(lib,26);
            if (own) {
                for (const name of ['Nine','Five','FahrenheitZero'])
                    await own(name+' =',name,'variable',declaration|readonly);
                await own('FahrenheitZero;','FahrenheitZero','variable',readonly,lib,'FahrenheitZero =');
            }
            for (const [client,stem,input,param] of cases) {
                const fn=stem+'FahrenheitTenths', type='Celsius'+stem+'Tenths';
                const field=type+' { int amount';
                if (own) {
                    await own(type+' {',type,'type',declaration);
                    await own(field,'amount','property',declaration|readonly);
                    await own(fn+'(',fn,'function',declaration);
                    await own(type+' '+param,type,'type',0,lib,type+' {');
                    await own(type+' '+param,param,'parameter',declaration);
                    await own(param+'.amount',param,'parameter',0,lib,type+' '+param);
                    await own(param+'.amount','amount','property',readonly,lib,field);
                    await own([fn,'numerator ='],'numerator','variable',declaration);
                    await own([fn,'numerator /'],'numerator','variable',0,lib,[fn,'numerator =']);
                    await own([fn,'Nine *'],'Nine','variable',readonly,lib,'Nine =');
                    await own([fn,'Five)'],'Five','variable',readonly,lib,'Five =');
                }
                const mark=await marks(client,5);
                await mark('main(','main','function',declaration);
                await mark('int '+input,input,'parameter',declaration);
                await mark(fn+'(',fn,'function',0,owner,fn+'(');
                await mark(type+'(',type,'type',0,owner,type+' {');
                await mark(input+'))',input,'parameter',0,client,'int '+input);
                const position=site(client,fn,fn).range.start;
                assert.equal(await ask('prepareRename',client,{position}),null);
                await assert.rejects(ask('rename',client,{position,newName:'Converted'}),e=>e.code===-32803);
            }
        }
        async function swaps(files,owner) {
            for (const [file,stem,input] of cases) {
                const before=file.text;
                const wrong=stem==='Reading'?'CelsiusDifferenceTenths':'CelsiusReadingTenths';
                await change(file,before.replace('Celsius'+stem+'Tenths',wrong));
                await withdrawn(files);
                const expression=wrong+'('+input+')';
                assert.deepEqual(issues.get(file.uri).find(d=>d.code==='MS3058')?.range,site(file,expression,expression).range);
                await change(file,before);
                await checked(owner);
            }
        }
        assert((await bind(all)).valid);
        await checked(lib);
        const local=site(lib,'numerator /','numerator').range.start;
        assert.equal(await ask('prepareRename',lib,{position:local}),null);
        await assert.rejects(ask('rename',lib,{position:local,newName:'scaled'}),e=>e.code===-32803);
        await swaps(all,lib);
        const versions=clients.map(doc);
        const hidden=source.replace('public int ReadingFahrenheit','private int ReadingFahrenheit');
        await change(lib,hidden);
        await withdrawn(all);
        assert(issues.get(reading.uri).some(d=>d.code==='MS5106'));
        await change(lib,'// shifted 🎸\r\n'+source);
        await checked(lib);
        assert.deepEqual(clients.map(doc),versions);

        const sealed=pin(source,lib.manifest);
        assert((await bind(clients,sealed)).valid);
        await checked(sealed);
        await swaps(clients,sealed);
        const untouched=clients.map(doc);
        assert.equal((await bind(clients,pin(hidden,lib.manifest))).valid,false);
        await withdrawn(clients);
        const moved=pin('// moved 🎸\r\n'+source,lib.manifest);
        assert((await bind(clients,moved)).valid);
        await checked(moved);
        assert.deepEqual(clients.map(doc),untouched);

        // The caller's Offset has the same UTF-16 span as the declaration in a
        // different file. Its readonly bit survives, its declaration bit must not.
        const prefix='namespace ReadingNominalClient; import ThermalUnits; public int main(int n){ return /*🎸*/ ';
        const header='namespace ThermalUnits;', decl='public const int ';
        const edited=header.padEnd(prefix.length-decl.length)+decl+'Offset = 3;\r\n'+source.slice(header.length);
        await change(lib,edited);
        await change(reading,prefix+'Offset + ReadingFahrenheitTenths(CelsiusReadingTenths(n)); }');
        await change(difference,difference.text.replaceAll('differenceTenths','Nine'));
        assert((await bind(all)).valid);
        assert.deepEqual(site(reading,'Offset','Offset').range,site(lib,'Offset','Offset').range);
        await (await marks(lib))('Offset','Offset','variable',declaration|readonly);
        async function extra(owner) {
            const r=await marks(reading), d=await marks(difference);
            await r('Offset','Offset','variable',readonly,owner,'Offset');
            await d('int Nine','Nine','parameter',declaration);
            await d('Nine))','Nine','parameter',0,difference,'int Nine');
        }
        await extra(lib);
        const added=pin(edited,lib.manifest);
        assert((await bind(clients,added)).valid);
        await extra(added);
        await change(reading,prefix+'CelsiusReadingTenths(n).amount; }');
        await (await marks(reading))('.amount','amount','property',readonly,added,'CelsiusReadingTenths { int amount');
        await change(reading,prefix+'Narrow(Nine); }');
        await withdrawn(clients);
        assert.equal(await ask('definition',reading,{position:site(reading,'Nine','Nine').range.start}),null);
        const other={uri:pathToFileURL(path.resolve(dir,'Other.gv')).href,version:1};
        await rpcClient.sendNotification('textDocument/didOpen',{textDocument:{...other,languageId:'monadsharp',
            text:'namespace Other; public int ReadingFahrenheitTenths(int n){return n;}'}});
        await change(reading,prefix.replace('import ThermalUnits;','import ThermalUnits; import Other;')+
            'ReadingFahrenheitTenths(CelsiusReadingTenths(n)); }');
        assert.equal((await bind([...all,other])).valid,false);
        await withdrawn([...all,other]);
        assert.equal(await ask('definition',reading,
            {position:site(reading,'ReadingFahrenheitTenths','ReadingFahrenheitTenths').range.start}),null);
        console.log('PASS ThermalUnits package tokens, owners, nominal swaps, hidden names and pin repair');
        await require('./recordKeys.cjs')({open,change,bind,ask,marks,withdrawn,issues,site,pin});
        await require('./alternativeOwners.cjs')({open,change,bind,ask,marks,withdrawn,issues,site,pin});
    } finally {
        await rpcClient.sendRequest('shutdown');
        await rpcClient.sendNotification('exit');
        assert.equal((await exit)[0],0);
        rpcClient.dispose();
    }
}
test(process.argv[2]).catch(error=>{console.error(error);process.exitCode=1;});
