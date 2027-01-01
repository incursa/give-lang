// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// Team the exact bundled tools with a new project in a separate user-data
// directory. No commands, launch configuration or paths come from the folder.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');

module.exports=async function inventory(api,{root,box,show,command,create,until,record,tasks,
    capture,toggle,selected,finish}) {
    const inputs=JSON.parse(fs.readFileSync(path.join(box,'inventory.json')));
    const launched=[];
    const observe=api.debug.onDidStartDebugSession(session=>launched.push(session.type));
    const request=(feature,doc,pos)=>api.commands.executeCommand('vscode.execute'+feature+'Provider',doc.uri,pos);
    async function run(name,input,result,failure=null,digest) {
        // Prefill a decimal suggestion only. The user-facing input still
        // needs explicit acceptance in VS Code, even for a zero value.
        let settled=false;
        const action=command('runGiveInput',String(input)).finally(()=>{settled=true;});
        await new Promise(resolve=>setTimeout(resolve,600));
        assert(!settled,'The run skipped the visible prompt');
        await api.commands.executeCommand('workbench.action.acceptSelectedQuickOpenItem');
        await until('input accepted',()=>settled);
        const reply=await action;
        assert.deepEqual([reply.entry,reply.mode,reply.input,reply.result,reply.failure],
            [name,'prepared',input,result,failure],JSON.stringify(reply));
        if (digest) assert.equal(reply.packageSha256,digest);
        return reply.packageSha256;
    }
    const range=(doc,needle,token)=>{
        const start=doc.getText().indexOf(needle);
        assert(start>=0 && needle.includes(token),needle);
        const from=start+needle.indexOf(token);
        return new api.Range(doc.positionAt(from),doc.positionAt(from+token.length));
    };
    const edit=async(doc,needle,token,replacement)=>{
        const view=await show(doc);
        assert(await view.edit(e=>e.replace(range(doc,needle,token),replacement)));
        assert(doc.isDirty);
    };
    try {
        fs.mkdirSync(path.join(root,'Picking'));
        fs.mkdirSync(path.join(root,'Queues'));
        const documents={};
        for (const [name,text] of Object.entries(inputs)) {
            if (name.endsWith('.gv')) documents[name]=await create(name,text);
        }
        const desk=documents['Desk.gv'],counter=documents['Counter.gv'];
        const key=documents['Locations.gv'],stock=documents['Stock.gv'],length=documents['Length.gv'];
        const libs=[stock,documents['FrozenDictionary.gv'],key,documents['Length.gv']];
        const bind=async (app,helpers=libs)=>{
            await show(app);
            const reply=await command('bindGiveLibrary',{sources:[...helpers,app].map(d=>d.uri)});
            assert.equal(reply?.valid,true,JSON.stringify(reply));
            return reply;
        };
        const position=()=>range(key,'equality(number)','number').start;
        const definition=async()=>{
            const result=await request('Definition',key,position());
            return result.some(item=>(item.uri ?? item.targetUri).toString()===key.uri.toString() &&
                (item.range ?? item.targetSelectionRange).isEqual(range(key,'BinId { int number','number')));
        };
        record('Created six inventory, three picking and two ticket projects.');
        await bind(desk);
        assert(!fs.existsSync(desk.fileName+'.tests.json'));
        const initial=await run('Desk.main',7,3302);
        await run('Desk.main',1,0,null,initial);
        assert.deepEqual(launched,[],'Run With Input started debugging without a replay command');
        for (const bin of [0,1000]) {
            await show(desk);
            await run('Desk.main',bin,null,'Contract',initial);
            const guard=await capture(desk,undefined,true);
            assert(!await guard.verified(length.fileName,11));
            assert.equal((await guard.step('continue')).reason,'exception');
            const failure=await guard.info();
            assert.equal(failure['Final failure'],'Contract');
            assert.equal(failure.Phase,'fault');
            const frames=(await guard.ask('stackTrace')).stackFrames;
            if (bin===0) {
                assert.equal(failure.Source,'Unmapped runtime operation');
                assert.equal(frames.length,1);
                assert.equal(frames[0].source,undefined);
                assert.match(failure.Operation,/Stock\.Cut #5 Require/);
            } else {
                assert.equal(frames[0].source.path,stock.fileName);
                assert.equal(frames[0].line,21);
                assert.match(failure.Operation,/Stock\.Lookup #7 Require/);
            }
            await finish(guard);
            record('Bin '+bin+' Contract · '+failure.Operation+' · '+failure.Source);
        }
        await show(desk);
        await run('Desk.main',12,null,'Overflow',initial);
        await toggle(length,11,true);
        const conversion=await capture(desk,undefined,true);
        assert(await conversion.verified(length.fileName,11));
        assert(!await conversion.verified(stock.fileName,18),'runtime breakpoint on a frozen initializer');
        for (let hit=0;hit<3;hit++) {
            const stop=await conversion.step('continue');
            if (stop.reason==='exception') break;
            assert.equal(stop.reason,'breakpoint');
        }
        const fault=await conversion.info();
        assert.equal(fault.Phase,'fault');
        assert.match(fault.Operation,/Length\.ToTenths #\d+ Mul/);
        assert.equal(fault['Final failure'],'Overflow');
        assert.equal(fault['Package SHA-256'],initial);
        const frames=(await conversion.ask('stackTrace')).stackFrames;
        assert.deepEqual(frames.map(f=>[f.source.path,f.line]),
            [[length.fileName,11],[stock.fileName,23],[stock.fileName,27],[desk.fileName,6]]);
        await command('showGiveReplaySite');
        await until('exact multiplication selection',()=>selected(length,'distance.amount * TenthsPerInch'));
        await conversion.step('stepBack');
        assert.notEqual((await conversion.info()).Event,fault.Event);
        await conversion.step('next');
        assert.equal((await conversion.info()).Event,fault.Event);
        await conversion.step('next');
        assert.equal((await conversion.info()).Phase,'propagated');
        await toggle(length,11,false);
        await show(desk);
        record('Desk → Stock.Cut → Stock.Lookup → Length.ToTenths, original Mul fault, reverse and propagation.');
        assert(!fs.existsSync(desk.fileName+'.tests.json'));
        record('Without saved suites, confirmed 7→3302, 1→0, 0/1000→Contract, 12→Overflow.');
        for (const [name,text] of Object.entries(inputs))
            if (name.endsWith('.tests.json')) fs.writeFileSync(path.join(root,name),text,{flag:'wx'});
        const first=await command('testGiveBound');
        assert.deepEqual([first.entry,first.count,first.mismatch],['Desk.main',11,null]);
        assert.match(first.packageSha256,/^[a-f0-9]{64}$/);
        assert.equal(first.packageSha256,initial);
        assert.equal(first.planSha256,undefined);
        record('Desk 11 cases '+first.packageSha256);
        await show(key);
        await until('key definition',definition);
        const references=await request('Reference',key,position());
        assert(references.some(location=>location.uri.toString()===stock.uri.toString() &&
            location.range.isEqual(range(stock,'bin.number','number'))));
        const hover=await request('Hover',key,range(key,'ordinal(number)','ordinal').start);
        assert(hover.flatMap(h=>h.contents).some(mark=>mark.value?.includes('BinId.number')));
        await edit(key,'ordinal(number)','number','missing');
        await until('source edit retires the saved input replay',()=>conversion.ended);
        await until('field diagnostic',()=>api.languages.getDiagnostics(key.uri).some(d=>
            d.range.contains(range(key,'ordinal(missing)','missing').start)));
        await until('withdrawal of invalid declaration',async()=>!await definition());
        await show(desk);
        assert.equal(await command('testGiveBound'),false);
        await edit(key,'ordinal(missing)','missing','number');
        assert(await key.save());
        await until('field repaired',definition);
        record('Exact key definition, precondition reference, hover, dirty refusal, repair.');
        await edit(stock,'Inches(13)','13','14');
        assert(await stock.save());
        await bind(desk);
        const failure=await command('testGiveBound');
        assert.deepEqual(failure.mismatch,{index:2,input:7,mode:'checked',expected:'3302',actual:'3556'});
        assert.notEqual(failure.packageSha256,first.packageSha256);
        await run('Desk.main',7,3556,null,failure.packageSha256);
        await edit(stock,'Inches(14)','14','13');
        assert(await stock.save());
        await bind(desk);
        assert.deepEqual(await command('testGiveBound'),first);
        record('Bin 7 changed 3302 to 3556, caught stale case 2, restored exact package.');
        await bind(counter);
        const second=await command('testGiveBound');
        assert.deepEqual([second.entry,second.count,second.mismatch],['Counter.main',5,null]);
        assert.notEqual(second.packageSha256,first.packageSha256);
        assert.equal(second.planSha256,undefined);
        await run('Counter.main',12,2,null,second.packageSha256);
        const positionOnly=await capture(counter,undefined,true);
        assert.equal((await positionOnly.info())['Final result'],'2');
        assert(!await positionOnly.verified(length.fileName,11),'Counter did not convert this cut');
        await finish(positionOnly);
        record('Counter 5 cases and queried bin 12 '+second.packageSha256);
        const picking=documents['Picking/Picking.gv'],local=documents['Picking/Locations.gv'];
        await bind(picking,[local,documents['Picking/Set.gv']]);
        const route=await command('testGiveBound');
        assert.deepEqual([route.entry,route.count,route.mismatch],['Picking.main',7,null]);
        await run('Picking.main',7,3,null,route.packageSha256);
        await run('Picking.main',8,4,null,route.packageSha256);
        await show(local);
        const target=await request('Definition',local,range(local,'equality(number)','number').start);
        assert.deepEqual(target.map(t=>(t.uri ?? t.targetUri).toString()),[local.uri.toString()]);
        const sorter=documents['Queues/Sorter.gv'],buckets=documents['Queues/Buckets.gv'];
        assert.equal((await bind(sorter,[buckets])).entries,0);
        const template=await request('Definition',sorter,range(sorter,'AddItem(groups','AddItem').start);
        assert.deepEqual(template.map(t=>(t.uri ?? t.targetUri).toString()),[buckets.uri.toString()]);
        const testSuite=async()=>{
            await show(sorter);
            const selected=range(sorter,'Queue[] Route(', 'Route');
            api.window.activeTextEditor.selection=new api.Selection(selected.start,selected.end);
            let settled=false;
            const attempt=command('testGiveComponent','Wrong.Entry').finally(()=>{settled=true;});
            await new Promise(resolve=>setTimeout(resolve,600));
            assert(!settled,'Missing component confirmation');
            await api.commands.executeCommand('workbench.action.acceptSelectedQuickOpenItem');
            await until('component tests completed',()=>settled);
            return await attempt;
        };
        const good=await testSuite();
        assert.deepEqual(good,{entry:'Sorter.Route',count:7,mismatch:null});
        const cases=sorter.fileName+'.tests.json';
        const saved=fs.readFileSync(cases,'utf8');
        const changed=JSON.parse(saved);
        changed.cases[1].value[0].fields.jobs[0].fields.id='9007199254740992';
        fs.writeFileSync(cases,JSON.stringify(changed));
        const ticket=await testSuite();
        assert.deepEqual(ticket.mismatch,{index:2,mode:'checked',path:'value[0].fields.jobs[0].fields.id',
            expected:'"9007199254740992"',actual:'"9007199254740993"'});
        fs.writeFileSync(cases,saved);
        assert.deepEqual(await testSuite(),good);
        record('PASS Sorter.Route 7 cases, wrong nested 64-bit ticket and repair');
        assert.deepEqual(tasks,[]);
        assert.deepEqual(launched,Array(4).fill('give-replay'));
        record('PASS typed inventory, Picking 7 cases and 7→3, 8→4, four explicit replays and no task '+route.packageSha256);
    } finally {
        observe.dispose();
    }
};
