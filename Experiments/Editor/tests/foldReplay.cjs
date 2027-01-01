// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const {spawnSync} = require('node:child_process');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const {PassThrough} = require('node:stream');
const history = require('../client/giveApplication');

// Run against the packaged tools or local Release builds. fd 3 carries the private site and
// settlement records. Compiler replay has values, runtime settlement does not.
module.exports = async function foldReplay({open,request,stop,frame,values,dispose}) {
    const dir=fs.mkdtempSync(path.join(os.tmpdir(),'give-retained-fold-'));
    try {
        const file=path.join(dir,'Trial.gv');
        const manifest=JSON.stringify({schema:'give.project.v3',source:'Trial.gv'});
        // Keep main out of the small scalar path, even when the seed is known.
        const chain=Array.from({length:140},(_,i)=>'var v'+i+'='+(i?'v'+(i-1):'n')+'+1;').join('\n');
        const code=`namespace Trial;
private int Step(int n,int i){
    return n+i;
}
private const int Offset=Fold(3,2,Step);
private const int Answer=FoldBytes(Byte(9),Offset,Step);
private int Chain(int n){
${chain}
return v139;
}
public int main(int n){
    var counted=Fold(3,Chain(n),Step);
    return FoldBytes(Byte(9),counted,Step)+Answer;
}`;
        const lines=code.split('\n');
        const positionAt=n=>{
            const before=code.slice(0,n).split('\n');
            return {line:before.length-1,character:before.at(-1).length};
        };
        const doc={uri:{fsPath:file},version:1,getText:()=>code,lineCount:lines.length,
            lineAt:i=>({text:lines[i]}),positionAt};
        fs.writeFileSync(file,code);
        fs.writeFileSync(file+'.json',manifest);
        function tool(project,name,args,input) {
            const dll=process.argv.includes('--published')
                ? path.resolve(__dirname,'../client/server/tools',name+'.dll')
                : path.resolve(__dirname,'../..',project,'bin/Release/net10.0',name+'.dll');
            const result=spawnSync('dotnet',[dll,...args],{encoding:'utf8',input,stdio:['pipe','pipe','pipe','pipe']});
            assert.equal(result.status,0,result.stderr);
            return result;
        }
        const compile=command=>tool('Library','Monad.Library',[command,file]);
        const breakpoint=()=>request('setBreakpoints',{source:{path:file},breakpoints:[{line:3}]}).breakpoints[0];
        const info=()=>Object.fromEntries(values(1).map(x=>[x.name,x.value]));
        const build=JSON.parse(compile('project-build-trace').stdout);
        assert(build.success && !build.truncated);
        assert.deepEqual(build.events.filter(e=>e.operation==='Add').map(e=>[e.iteration,e.value]),
            [[0,'2'],[1,'3'],[2,'5'],[0,'14']]);
        await open(build,doc);
        assert(breakpoint().verified);
        for (const result of ['2','3','5','14']) {
            stop('continue','breakpoint');
            assert.equal(frame().line,3);
            assert.equal(info().Value,result);
        }
        stop('reverseContinue','breakpoint');
        assert.equal(info().Value,'5');
        dispose();

        const plan=compile('project-observed');
        assert.equal(JSON.parse(plan.stdout).schema,'give.transform.v1');
        const model=path.join(dir,'plan.json');
        fs.writeFileSync(model,plan.stdout);
        const run=tool('RecordRunner','RecordRunner',['--observe',model,'-'],'2');
        assert.equal(Number(JSON.parse(run.stdout)),168);
        const log=history.capture(), channel=new PassThrough();
        log.attach(channel);
        channel.end(plan.output[3]+run.output[3]);
        log.input(1);
        log.complete(doc,manifest,{output:'int'},0,run.stdout);
        const api={SymbolKind:{Function:11},commands:{executeCommand:async()=>[
            {kind:11,name:'main',selectionRange:{start:positionAt(code.indexOf('main('))}}
        ]}};
        const trace=await history.snapshot(api,doc,manifest);
        assert(trace.recorded && !trace.truncated);
        const folds=trace.events.filter(e=>e.operation.startsWith('Fold'));
        assert.deepEqual(folds.map(e=>lines[e.line-1].slice(e.column-1,e.endColumn-1)),
            ['Fold(3,Chain(n),Step)','FoldBytes(Byte(9),counted,Step)']);
        await open(trace,doc);
        assert(breakpoint().verified);
        for (let i=0;i<4;i++) {
            stop('continue','breakpoint');
            assert.equal(frame().line,3);
            assert.equal(info().Value,'settled');
        }
        stop('continue','step');
        assert.equal(info().Result,'168');
        stop('reverseContinue','breakpoint');
        assert.equal(frame().line,3);
        dispose();
        doc.version++;
        await assert.rejects(history.snapshot(api,doc,manifest),/revision/);
        console.log('PASS retained Fold and FoldBytes real compiler and runtime replay, mapped visits, reverse and stale revision');
    } finally {
        fs.rmSync(dir,{recursive:true,force:true});
    }
};
