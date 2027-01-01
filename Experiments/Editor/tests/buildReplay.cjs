// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// node Experiments/Editor/tests/giveReplay.cjs --compiler
// Exercise the real compiler and the inline adapter without a desktop host.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const {execFileSync, spawnSync} = require('node:child_process');
const {createHash} = require('node:crypto');
const {runCommand} = require('../client/give');
const profiles = require('../client/profile');

const squares = require('node:fs').readFileSync(path.join(__dirname,'../examples/Squares.gv'),'utf8');

module.exports = async ({root, recordSource, open, request, stop, frame, values, dispose, edit}) => {
    const dir = fs.realpathSync(fs.mkdtempSync(path.join(os.tmpdir(),'give-eval-')));
    const cli = path.join(root,'give');
    const args = ['Experiments/Library/bin/Release/net10.0/Monad.Library.dll','project-build-trace'];
    function project(name,text) {
        const file = path.join(dir,name+'.gv');
        fs.writeFileSync(file,text);
        fs.writeFileSync(file+'.json',`{"schema": "give.project.v3", "source": "${name}.gv"}\n`);
        const lines = text.split('\n');
        return {version:1,fileName:file,uri:{scheme:'file',fsPath:file,toString:()=>file},
            lineCount:lines.length,lineAt:i=>({text:lines[i]}),getText:()=>text};
    }
    function record(doc) {
        const trace = JSON.parse(execFileSync('dotnet',[...args,doc.fileName],{cwd:root,maxBuffer:16<<20}));
        assert.equal(trace.stage,'compiler');
        assert.equal(trace.sourceSha256,createHash('sha256').update(doc.getText()).digest('hex'));
        assert(!trace.events.some(e=>e.function==='main'));
        assert(!('plan' in trace));
        return trace;
    }
    const info = () => Object.fromEntries(values(1).map(v=>[v.name,v.value]));
    try {
        const normal = project('Squares',squares);
        const only = project('BuildOnly',squares.replace('Square(input)','input'));
        const overflow = project('Overflow',squares.replace('Square(5)','Square(50000)'));
        const plan = () => execFileSync(cli,['plan',normal.fileName],{cwd:root});
        const before = plan();
        for (const doc of [normal,only,overflow,
            project('Retained',squares.replace('Square(5)','Require(true,Square(5))')),
            project('RetainedOverflow',squares.replace('Square(5)','Require(true,Square(50000))'))]) {
            const bad = doc.getText().includes('50000');
            const evaluator = doc.getText().includes('Require') ? 'BuildConstant' : 'FoldConstant';
            const t = record(doc);
            const result = bad ? 'Overflow' : '25';
            assert.equal(t.success,!bad);
            assert.equal(t.truncated,false);
            assert.deepEqual(t.diagnostic,bad ? {code:'GV2015',line:8,column:30} : null);
            const mul = t.events.filter(e=>e.operation==='Mul');
            assert.equal(mul.length,1);
            assert.equal(mul[0].function,'Square');
            assert.equal(mul[0].value,result);
            assert.equal(t.events.at(-1).operation,bad ? 'Diagnostic' : 'Freeze');
            assert.equal(t.events.at(-1).value,bad ? 'GV2015' : '25');
            await open(t,doc);
            assert.equal(request('threads').threads[0].name,'Give compiler replay');
            const bp = request('setBreakpoints',{source:{path:doc.fileName},breakpoints:[{line:5},{line:12}]});
            assert.deepEqual(bp.breakpoints.map(b=>b.verified),[true,false]);
            stop('continue',bad?'exception':'breakpoint');
            assert.deepEqual([frame().line,frame().column],[5,12]);
            assert.equal(info().Stage,'Compiler evaluation');
            assert.equal(info().Initializer,'Baseline');
            assert.equal(info().Evaluator,evaluator);
            assert.equal(info().Value,result);
            assert.equal(info().Operands,bad?'50000, 50000':'5, 5');
            assert.equal(info().Calculation,bad?'50000 × 50000 → Overflow':'5 × 5 → 25');
            stop('continue',bad?'exception':'step');
            assert.deepEqual([frame().line,frame().column],[8,30]);
            assert.equal(info().Origin,bad?'diagnostic':'frozen result');
            stop('reverseContinue',bad?'exception':'breakpoint');
            assert.equal(info().Value,result);
            edit(doc);
            await assert.rejects(open(t,{...doc,getText:()=>doc.getText()+' '}),/different source/);
            await assert.rejects(open({...t,events:[{...mul[0],operands:'untrusted'}]},doc),/metadata/);
        }
        const rejected = spawnSync(cli,['plan',overflow.fileName],{cwd:root,encoding:'utf8'});
        assert.notEqual(rejected.status,0);
        assert.match(rejected.stderr,/GV2015/);
        assert.equal(rejected.stdout,'');
        assert.deepEqual(plan(),before);
        for (const doc of [normal,only]) {
            const {recording} = recordSource(doc.fileName,'4');
            assert.deepEqual(recording.events.filter(e=>e.operation==='Mul').map(e=>e.value),doc===normal?['16']:[]);
            assert.equal(recording.events.at(-1).value,doc===normal?'41':'29');
            await open(recording,doc);
            assert.equal(info().Storage,'Plan constant');
            assert.equal(info().Value,'25');
            dispose();
        }

        // A failed initializer must be debuggable even when the normal entry
        // description fails. Use the real checkout launcher and no user input.
        const log = [];
        const api = {workspace:{isTrusted:true,textDocuments:[overflow]},env:{},
            ProgressLocation:{},ExtensionMode:{Test:3},window:{
                withProgress:(_,fn)=>fn({report(){}},{onCancellationRequested:()=>({dispose(){}})}),
                showErrorMessage:async message=>log.push(message)
            }};
        profiles.projects.set(overflow,fs.readFileSync(overflow.fileName+'.json','utf8'));
        let launched = false;
        try {
            await runCommand(api,{extensionPath:path.join(root,'Experiments/Editor/client')},null,
                async()=>({source:overflow.fileName,cwd:root}),overflow,undefined,'build',
                {appendLine:s=>log.push(s),show(){}},async(doc,t)=>{
                    assert.deepEqual(t,record(doc));
                    launched = true;
                });
        } finally { profiles.projects.delete(overflow); }
        assert(launched,log.join('\n'));
        assert(log.some(s=>s.includes('GV2015 at 8:30')));

        const reuse = record(project('Reuse',squares.replace('Square(5);',
            'if(true){Square(5)}else{Square(50000)};\nprivate const int Other = Baseline + 1;')));
        assert.equal(reuse.success,true);
        assert.deepEqual(reuse.events.filter(e=>e.operation==='Mul').map(e=>e.value),['25']);
        assert.equal(reuse.events.filter(e=>e.origin==='previously frozen').length,1);
        assert.equal(reuse.events.at(-1).value,'26');

        const cached = record(project('Literal',`namespace Learn;
private string Tag() { return "confidential"; }
private const string Combined = Tag() + Tag();
public int main() { return Length(Combined); }
`));
        assert(cached.success && !JSON.stringify(cached).includes('confidential'));
        assert.deepEqual(cached.events.filter(e=>e.operation==='Text').map(e=>e.origin),
            ['evaluation','literal cache']);

        const consoleDoc = project('ConsoleTest',`namespace Learn;
import Give.Console;
private const string Greeting = "confidential";
public int main() { Console.WriteLine(Greeting); return 0; }
`);
        const consoleTrace = record(consoleDoc);
        assert(consoleTrace.success && consoleTrace.events.length);
        assert(!JSON.stringify(consoleTrace).includes('confidential'));

        // Console output in main is never run by the compiler. Even pure Console
        // measurements need an external provider, unavailable in a constant.
        for (const [name,type,call] of [
            ['Output',null,null], ['Scalar','int','Read()'], ['Line','string','ReadLine()'],
            ['Peek','bool','HasLine()'], ['Style','bool','SupportsStyle()'],
            ['Color','bool','SupportsColor()'], ['Terminal','bool','IsInteractive()'],
            ['Width','int','DisplayWidth("界")'], ['Count','int','GraphemeCount("👩🏽‍💻")'],
            ['At','string','GraphemeAt("sensitive",0)']
        ]) {
            const trace = record(project('Host'+name,`namespace Learn;
import Give.Console;
private const int Saved = 5 * 5;
${call ? 'private const '+type+' Trial = Console.'+call+';' : ''}
public int main() { Console.WriteLineStyled(Saved,"bold"); return 0; }
`));
            assert.equal(trace.success,!call);
            assert(!JSON.stringify(trace).includes('sensitive'));
            assert.deepEqual(trace.events.map(e=>[e.operation,e.value]),[
                ['Const','5'],['Const','5'],['Mul','25'],['Freeze','25'],
                ...(call ? [['Diagnostic','GV2015']] : [])
            ]);
            if (call) assert.equal(trace.diagnostic.line,4);
        }

        const long = project('Long',`namespace Learn;
private int Tally(int steps) {
    var amount = 0;
    for (var i = 0; i < steps; i++) {
        amount = amount + 1;
    }
    return amount;
}
private const int Total = Tally(6000);
public int main() { return Total; }
`);
        const prefix = record(long);
        assert(prefix.success && prefix.truncated);
        assert.equal(prefix.events.length,4096);
        assert(prefix.events.some(e=>e.iteration===1 && e.operation==='Add' && e.line===5 && e.value==='2'));
        await open(prefix,long);
        assert.match(info().Event,/truncated/);
        dispose();
        const late = record(project('Late',long.getText().replace('Tally(6000);','Tally(6000) + 2147483647;')));
        assert(late.truncated && !late.success);
        assert.equal(late.diagnostic.code,'GV2015');
        assert(!late.events.some(e=>e.phase==='fault'));
        console.log('PASS compiler replay · both evaluators, GV2015, source and reverse, runtime isolation, reuse, console and bounded prefix');
    } finally { fs.rmSync(dir,{recursive:true,force:true}); }
};
