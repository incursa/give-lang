// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const assert=require('node:assert/strict');
const fs=require('node:fs/promises');
const path=require('node:path');
const {runFolderTool}=require('./linkedFixture.cjs');
const {decodeInput}=require('../client/giveOperations');

module.exports=async function check({root,tools}) {
    const paths=['caller','library'].map(dir=>path.join(root,'origins',dir,'Main.gv'));
    for (const file of paths) {
        await fs.mkdir(path.dirname(file),{recursive:true});
        await fs.writeFile(file+'.json',JSON.stringify({schema:'give.project.v3',source:'Main.gv'}));
    }
    const call='Both(n)', product='n *   2';
    const source=(header,expr)=>header.padEnd(75)+'\n    return '+expr+';\n}\n';
    const main=source('namespace Desk;\nimport Left;\npublic int main(int n) {',call);
    const helper=source('namespace Left;\n\npublic int Both(int n) {',product);
    const span=(text,expr)=>[text.indexOf(expr),expr.length];
    assert.deepEqual(span(main,call),span(helper,product));

    async function run(text,expected) {
        const texts=[main,text];
        for (const [i,file] of paths.entries()) await fs.writeFile(file,texts[i]);
        const result=runFolderTool([path.join(tools,'GiveLocalRequests.dll'),'--folder-run',...paths],
            {input:'3\n',timeout:10000,maxBuffer:3<<20});
        assert.equal(result.status,0,result.stderr);
        assert.equal(result.stderr,'');
        const reply=JSON.parse(result.stdout);
        assert.deepEqual([reply.entry,reply.result,reply.failure],['Desk.main',expected,null]);
        const trace=decodeInput(reply,texts);
        assert(trace?.success);
        const log=JSON.parse(Buffer.from(reply.recording.payload,'base64').toString('utf8'));
        function site(method,operation,document,expr) {
            const body=log.methods.find(m=>m.method===method);
            const e=trace.events.find(e=>e.function===method && e.operation===operation);
            assert.equal(body.document,document);
            assert.deepEqual(body.slots[e.slot-1],span(texts[document],expr));
            const lines=texts[document].split('\n'), line=lines.findIndex(s=>s.includes(expr))+1;
            const column=lines[line-1].indexOf(expr)+1;
            assert.deepEqual(e.sites,[{document,line,column,endLine:line,endColumn:column+expr.length}]);
        }
        site('Desk.main','call.Left.Both',0,call);
        return {reply,log,site};
    }
    const first=await run(helper,6);
    first.site('Left.Both','Mul',1,product);
    const moved=helper.replace('    return','    // 📐\n    /* 📏 */ return').replaceAll('\n','\r\n');
    const second=await run(moved,6);
    second.site('Left.Both','Mul',1,product);
    assert.equal(first.reply.packageSha256,second.reply.packageSha256);
    assert.equal(decodeInput(first.reply,[main,moved]),null);

    // A generated suffix changes slot numbers. Neither part owns a source
    // range, but the physical caller still has an exact, usable location.
    const split=await run('namespace Left;\npublic int Both(int n) {\n    var s = n;\n'+
        '    s = s + 1;\n'.repeat(130)+'    return s;\n}\n',133);
    assert(split.log.events.some(e=>e.method.startsWith('Left.Both.Continuation.')));
    for (const m of split.log.methods.filter(m=>m.method.startsWith('Left.')))
        assert.deepEqual([m.document,m.slots,m.sourceSha256],[-1,[],null]);
    console.log('PASS same-span input origins, UTF-16 rebind and unmapped split body');
};
