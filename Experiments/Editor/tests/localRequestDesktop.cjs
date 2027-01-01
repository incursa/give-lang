// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
// Isolated VS Code extension tests only. Exercise the real bound project,
// the fixed local provider and VS Code's UI, debug service and DAP tracker.
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const registrations = require('../client/localRequests.json');
const expected = registrations.find(r=>r.entry==='Fulfillment.Api.Submit').versions[0].pins;
const tariffs = registrations.find(r=>r.entry==='Counter.Quote').versions;
const wait = ms => new Promise(resolve=>setTimeout(resolve,ms));
async function until(label,check) {
    for (let i=0;i<180;i++) {
        if (await check()) return;
        await wait(100);
    }
    throw new Error('Timeout waiting for '+label);
}
async function bounded(label,job) {
    let timer;
    try {
        return await Promise.race([job,new Promise((_,reject)=>{
            timer=setTimeout(()=>reject(new Error('Timeout in '+label)),20000);
        })]);
    } finally { clearTimeout(timer); }
}

exports.run = () => exercise(require('vscode'),process.env.GIVE_HELD_WORK);
exports.exercise = exercise;

async function exercise(api,dir) {
    assert(dir && path.basename(dir).startsWith('held-editor.'));
    const cmd = (name,...args)=>api.commands.executeCommand(name,...args);
    const uri = name=>api.Uri.file(path.join(dir,name));
    const show = doc=>api.window.showTextDocument(doc,{viewColumn:api.ViewColumn.One,preview:false});
    const docs=[];
    for (const name of ['Gateway.gv','Api.gv']) {
        const doc=await api.workspace.openTextDocument(uri(name));
        docs.push(doc);
        await show(doc);
    }
    const [,source]=docs;
    await api.extensions.getExtension('incursa.monadsharp-research').activate();
    const pins=['orders.json','binary.json'].map(name=>({uri:uri(name),sha256:expected[name]}));
    async function bind() {
        const active=await cmd('monadsharp.bindGiveLibrary',{sources:docs.map(d=>d.uri),
            modules:pins,recordEntries:['Fulfillment.Gateway.InspectOrder']});
        console.log('Fulfillment binding',JSON.stringify(active));
        assert(active?.valid && active.documents===2);
        await show(source);
    }
    await bind();
    const orders = 'give-module:/' + expected['orders.json'] + '/0.gv.txt';
    const sites = await cmd('vscode.executeDefinitionProvider',source.uri,
        source.positionAt(source.getText().indexOf('Charge(')+1));
    assert(sites.some(s=>(s.uri ?? s.targetUri).toString()===orders));
    // No local provider bindings are attached to the ordinary package command.
    assert.equal(await cmd('monadsharp.runGivePackage',{entry:'Fulfillment.Api.Submit',
        input:'["AAAAAAAAABEABwAD"]'}),undefined);

    let session;
    const stops=[],ended=new Set(),outputs=[],sessions=new Map();
    const tracker=api.debug.registerDebugAdapterTrackerFactory('give-local-request',{
        createDebugAdapterTracker(s) {
            session=s;
            sessions.set(s.id,s);
            return {onDidSendMessage(m){
                if (m.event==='stopped') stops.push(m.body);
                if (m.event==='output') outputs.push(m.body.output);
            }};
        }
    });
    const closed=api.debug.onDidTerminateDebugSession(s=>ended.add(s.id));
    async function choose(name,accept=true) {
        // Drive a real picker in this test profile. Cancel is the default.
        let settled=false;
        const action=cmd('monadsharp.'+name+'LocalRequest').finally(()=>{settled=true;});
        await wait(600);
        if (!settled) {
            if (accept) await cmd('workbench.action.quickOpenSelectNext');
            await cmd('workbench.action.acceptSelectedQuickOpenItem');
        }
        return bounded(name,action);
    }
    const dap=(name,args)=>session.customRequest(name,args);
    const variables=async variablesReference=>(await dap('variables',{variablesReference})).variables;
    const frame=async threadId=>(await dap('stackTrace',{threadId})).stackFrames[0];
    const status=async()=>Object.fromEntries((await variables(1)).map(v=>[v.name,v.value]));
    async function hold() {
        await show(source);
        const before=stops.length;
        assert.equal(await choose('debug'),true,'Held order launch was declined or rejected.');
        await until('both reads',()=>stops.length>before);
        assert.equal(session.configuration.name,'Fulfillment.Api.Submit · 17');
        assert.equal((await status()).Request,'held');
        assert.deepEqual((await dap('threads')).threads.map(t=>t.id),[1,2,3]);
        const peers=await variables(2);
        assert.equal(peers.length,2);
        assert(peers.every(p=>p.value.startsWith('pending')));
        for (const [id,call] of [[2,'Available(order.sku)'],[3,'UnitPrice(order.sku)']]) {
            const f=await frame(id);
            const pos=source.positionAt(source.getText().indexOf(call));
            assert.equal(f.source?.path,source.fileName);
            assert.deepEqual([f.line,f.column],[pos.line+1,pos.character+1]);
        }
        console.log('Fulfillment held both reads at their source locations');
    }
    async function chooseInput(ticket,accept) {
        const before=stops.length, previous=session;
        let settled=false;
        const action=cmd('monadsharp.debugLocalRequest',ticket).finally(()=>{settled=true;});
        await wait(600);
        if (!settled) {
            await cmd('workbench.action.acceptSelectedQuickOpenItem');
            await wait(600);
            if (!settled) {
                if (accept) await cmd('workbench.action.quickOpenSelectNext');
                await cmd('workbench.action.acceptSelectedQuickOpenItem');
            }
        }
        if (!accept) {
            assert.equal(await bounded('decline '+ticket,action),false);
            assert.equal(session,previous);
            assert.equal(stops.length,before);
            return;
        }
        assert.equal(await bounded('launch '+ticket,action),true,'Request declined or rejected');
        await until('held '+ticket,()=>session!==previous && stops.length>before);
    }
    async function tableDesk({folder,labels,library,entry,callee,provider,direct,expanded,file='Desk.gv'}) {
        const source=await api.workspace.openTextDocument(uri(folder+file));
        const saved=uri(folder+file+'.binding.json'), table=uri(folder+file+'.reads.json');
        const receipt=JSON.parse(await fs.readFile(saved.fsPath,'utf8'));
        assert.equal(receipt.identity.entry,entry);
        assert.deepEqual(receipt.identity.modules.map(m=>m.name),Object.keys(labels).sort());
        const modules=receipt.identity.modules.map(({name,sha256})=>({uri:uri(folder+labels[name]),sha256}));
        const pin=receipt.identity.modules.find(m=>m.name===library).sha256;
        const bindDesk=async()=>{
            await show(source);
            const active=await cmd('monadsharp.bindGiveLibrary',{sources:[source.uri],
                modules,recordEntries:[]});
            assert(active?.valid && active.documents===1,'Cannot bind the read library');
            const offset=source.getText().indexOf(callee+'(');
            assert(offset>=0);
            const sites=await cmd('vscode.executeDefinitionProvider',source.uri,source.positionAt(offset+1));
            const site=sites.find(s=>(s.uri ?? s.targetUri).toString()==='give-module:/'+pin+'/0.gv.txt');
            assert(site,'Missing definition in the selected pin for '+callee);
            const view=await api.workspace.openTextDocument(site.uri ?? site.targetUri);
            const moduleFile=await fs.readFile(uri(folder+labels[library]).fsPath,'utf8');
            assert.equal(view.getText(),JSON.parse(moduleFile).sources[0]);
            assert.equal(view.getText(site.range ?? site.targetSelectionRange),callee);
        };
        const start=async input=>{
            const editor=await show(source);
            if (direct || expanded) editor.selection=new api.Selection(0,0,0,0);
            await chooseInput(input,true);
            assert(session.configuration.name.startsWith(entry+'('+input+') · '));
            await until('active table',()=>api.debug.activeDebugSession?.id===session.id);
            assert.deepEqual((await dap('scopes',{frameId:1})).scopes.map(s=>s.name),['Request','Providers']);
            assert.deepEqual(await variables(3),[]);
            if (!(direct || expanded) || (await status()).Request!=='held') assert.equal((await frame(1)).source,undefined);
        };
        const pending=async (live=true)=>{
            const peers=await variables(2);
            assert.equal(peers.length,1);
            assert.match(peers[0].name,provider);
            assert.match(peers[0].value,/pending/);
            if (!live || !direct) {
                assert.match(peers[0].name,/unmapped/);
                assert.equal((await frame(1)).source,undefined);
                return;
            }
            const text=source.getText(), start=text.indexOf(direct);
            assert(start>0 && start===text.lastIndexOf(direct));
            const from=source.positionAt(start), to=source.positionAt(start+direct.length);
            assert(peers[0].name.endsWith('(Desk.gv '+(from.line+1)+':'+(from.character+1)+')'));
            for (const thread of [1,2]) {
                const f=await frame(thread);
                assert.equal(f.source?.path,source.fileName);
                assert.deepEqual([f.line,f.column,f.endLine,f.endColumn],
                    [from.line+1,from.character+1,to.line+1,to.character+1]);
            }
            await until('pending call in the bound caller',()=>{
                const editor=api.window.activeTextEditor;
                return editor?.document===source && editor.selection.start.isEqual(from);
            });
            console.log('Held table lookup',direct,from.line+1,from.character+1,to.character+1);
        };
        const cancel=async()=>{
            assert.equal(await cmd('monadsharp.cancelLocalRequest'),'draining');
            await pending(false);
            assert.equal(await cmd('monadsharp.drainLocalRequest'),'canceled');
            assert.equal((await status()).Request,'canceled');
            assert.equal((await status()).Result,undefined);
            await stop();
        };
        const finish=async expected=>{
            await pending();
            assert.equal(await cmd('monadsharp.releaseLocalRequest'),'completed');
            const result=await status();
            assert.equal(result.Result,expected);
            assert.equal((await frame(1)).source,undefined);
            await dap('stepBack',{threadId:1});
            assert.equal((await status()).Result,undefined);
            await dap('stepBack',{threadId:1});
            assert.equal((await status()).Request,'replay');
            await pending(false);
            await dap('continue',{threadId:1});
            assert.deepEqual(await status(),result);
            await stop();
        };
        const replaceReview=async replacement=>{
            // A packaged extension sees changes from the workspace watcher even
            // after the copy has returned. Wait for the *old* revision's event
            // before binding the new one. A live session must stay invalidated.
            if (api.workspace.getWorkspaceFolder(saved)) {
                const watch=api.workspace.createFileSystemWatcher(new api.RelativePattern(
                    api.Uri.file(path.dirname(saved.fsPath)),path.basename(saved.fsPath)));
                try {
                    const delivered=new Promise(resolve=>{
                        const changed=u=>{ if (u.fsPath===saved.fsPath) resolve(); };
                        watch.onDidChange(changed);
                        watch.onDidCreate(changed);
                    });
                    await fs.copyFile(replacement,saved.fsPath);
                    await bounded('workspace sees replacement review',delivered);
                    console.log('Received table review change before rebinding');
                } finally { watch.dispose(); }
            } else await fs.copyFile(replacement,saved.fsPath);
        };
        await bindDesk();
        return {source,table,start,pending,cancel,finish,replaceReview,bindDesk};
    }
    async function supplierJourney() {
        const {source,start,pending,cancel,finish,replaceReview,bindDesk}=await tableDesk({
            folder:'Supply desk/',library:'Stock',entry:'Desk.main',callee:'WithDelivery',
            labels:{Stock:'stock.json',Length:'length.json',Locations:'bins.json',FrozenCollections:'map.json'},
            provider:/host\.Desk\.Supplier.*slot 4/,direct:'Supplier(number)'
        });
        await start('2');
        assert.equal((await status()).Request,'held');
        await finish('1270');

        await start('2');
        await pending();
        await cancel();

        // Change only the flag, while waiting on the earlier revision.
        await start('2');
        await pending();
        const editor=await show(source);
        const offset=source.getText().indexOf('false');
        assert(offset>0);
        const range=new api.Range(source.positionAt(offset),source.positionAt(offset+5));
        assert(await editor.edit(edit=>edit.replace(range,'true')));
        assert(await source.save());
        assert.equal(await bounded('stale lookup',cmd('monadsharp.releaseLocalRequest')),undefined);
        await pending(false);
        await cancel();

        // The old review cannot launch this project, even for a hit.
        await show(source);
        const count=sessions.size;
        assert.equal(await bounded('stale approval',cmd('monadsharp.debugLocalRequest','2')),undefined);
        assert.equal(sessions.size,count);
        await replaceReview(uri('arrival.json').fsPath);
        await bindDesk();
        await start('2');
        assert.deepEqual(await variables(2),[]);
        assert.equal((await status()).Result,'0');
        await stop();
        // Same result as bin 2. This zero still needs the table.
        await start('8');
        assert.equal((await status()).Request,'held');
        assert.equal((await status()).Result,undefined);
        await finish('0');
        await start('12');
        assert.deepEqual(await variables(2),[]);
        assert.equal((await status())['Give failure'],'Overflow');
        await stop();
        console.log('Supplier: four pins, exact live call, unmapped history, cancellation, stale refusal, local zero, supplier zero and local overflow');
    }
    async function orderJourney() {
        const {source,start,replaceReview,bindDesk}=await tableDesk({
            folder:'Supply desk/',file:'Order.gv',expanded:true,library:'Stock',entry:'Desk.main',callee:'WithDelivery',
            labels:{Stock:'stock.json',Length:'length.json',Locations:'bins.json',FrozenCollections:'map.json'}
        });
        const original=source.getText();
        const at=slot=>slot===4 ? [12,17,30] : slot===9 ? [13,18,31] : [13,18,26];
        const selected=(thread,slot)=>{
            const editor=api.window.activeTextEditor, item=api.debug.activeStackItem;
            const [line,column]=at(slot);
            return item?.session.id===session.id && item.threadId===thread && item.frameId===thread &&
                editor?.document===source && editor.selection.start.isEqual(new api.Position(line-1,column-1));
        };
        async function chooseFrame(thread,slot) {
            // Choose in the real picker. Only Code's debug service moves the caret.
            const before=stops.length;
            const action=cmd('monadsharp.switchLocalRequest');
            await wait(600);
            if (thread===3) await cmd('workbench.action.quickOpenSelectNext');
            await cmd('workbench.action.acceptSelectedQuickOpenItem');
            assert.equal(await bounded('switch lookup',action),true);
            assert.equal(stops.length,before+1);
            assert.equal(stops.at(-1).threadId,thread);
            await until('selected peer '+thread,()=>selected(thread,slot));
            assert.equal((await status()).Request,'held');
            assert.equal((await status()).Event,'6 / 6');
            console.log('Selected Supply desk/Order.gv',thread,slot,...at(slot));
        }
        async function held(slots,selectPeers=false) {
            await start('2');
            assert.equal((await status()).Request,'held');
            assert.deepEqual((await dap('threads')).threads.map(t=>t.id),[1,...slots.map((_,i)=>i+2)]);
            const peers=await variables(2);
            assert.equal(peers.length,slots.length);
            for (const [i,slot] of slots.entries()) {
                const [line,column,end]=at(slot);
                assert.equal(peers[i].name,'#'+(i+1)+' host.Desk.Supplier · slot '+slot+
                    ' (Order.gv '+line+':'+column+')');
                assert.equal(peers[i].value,'pending · awaiting provider · Supplier call inside Quote at Order.gv 8:40');
                const stack=await dap('stackTrace',{threadId:i+2});
                assert.equal(stack.totalFrames,1);
                assert.equal(stack.stackFrames.length,1);
                const [f]=stack.stackFrames;
                assert.equal(f.source?.path,source.fileName);
                assert.deepEqual([f.line,f.column,f.endLine,f.endColumn],[line,column,line,end]);
                const expression=source.getText(new api.Range(line-1,column-1,line-1,end-1));
                assert.equal(expression,slot===10?'Quote(8)':'Quote(number)');
            }
            await until('primary expanded call '+slots[0],()=>selected(1,slots[0]));
            if (selectPeers) {
                await chooseFrame(3,slots[1]);
                await chooseFrame(2,slots[0]);
                assert.deepEqual(await variables(2),peers);
            } else if (slots.length===1) assert.equal(await cmd('monadsharp.switchLocalRequest'),false);
        }
        async function unmapped(count) {
            assert.equal(await cmd('monadsharp.switchLocalRequest'),false);
            const peers=await variables(2);
            assert.equal(peers.length,count);
            assert(peers.every(p=>p.name.includes('unmapped') && !p.value.includes('inside')));
            for (const {id} of (await dap('threads')).threads) assert.equal((await frame(id)).source,undefined);
        }
        async function release(count,result) {
            assert.equal(await cmd('monadsharp.releaseLocalRequest'),'completed');
            assert.equal((await status()).Result,result);
            await unmapped(count);
            for (let i=0;i<=count;i++) await dap('stepBack',{threadId:1});
            assert.equal((await status()).Request,'replay');
            assert((await variables(2)).every(p=>p.value.startsWith('pending')));
            await unmapped(count);
            await dap('continue',{threadId:1});
            assert.equal((await status()).Result,result);
            await stop();
        }
        const cancelBoth=async()=>{
            assert.equal(await cmd('monadsharp.cancelLocalRequest'),'draining');
            await unmapped(2);
            assert.equal(await cmd('monadsharp.drainLocalRequest'),'canceled');
            await unmapped(2);
            await stop();
        };
        const replace=async body=>{
            const editor=await show(source);
            const range=new api.Range(source.positionAt(0),source.positionAt(source.getText().length));
            assert(await editor.edit(edit=>edit.replace(range,body)));
            assert(await source.save());
            assert.equal(source.getText(),body);
        };
        await held([4,10],true);
        await release(2,'1270');
        await held([4,10]);
        await cancelBoth();
        await held([4,10]);
        await replace(original.replace('first + second','second + first'));
        assert.equal(await bounded('expired order',cmd('monadsharp.releaseLocalRequest')),undefined);
        await unmapped(2);
        await cancelBoth();

        for (const [variant,slots,result] of [
            ['flipped',[10,4],'1270'], ['identical',[4,9],'2540'], ['shared',[4],'2540']
        ]) {
            if (variant!=='flipped') await replace(original.replace('Quote(8)',variant==='identical'?'Quote(number)':'first'));
            await replaceReview(uri(variant+'.json').fsPath);
            await bindDesk();
            await held(slots,slots.length===2);
            await release(slots.length,result);
        }
        console.log('Order peers, reversed demand, identical expressions, reuse, cancellation, stale and replay');
    }
    async function tableJourney() {
        const {source,table,start,pending,cancel,finish,replaceReview,bindDesk}=await tableDesk({
            folder:'desk/',library:'Bookshop.Shelf',entry:'Bookshop.Desk.Order',callee:'Restock',
            labels:{'Bookshop.Shelf':'shelf.json'},provider:/OnHand.*unmapped/
        });
        assert.equal(await cmd('monadsharp.debugLocalRequest','2147483648'),undefined);
        await chooseInput('2',false);
        assert.equal(sessions.size,8);
        await start('1');
        assert.deepEqual(await variables(2),[]);
        assert.equal((await status()).Result,'4');
        await stop();
        await start('3');
        await finish('7');
        await start('2');
        await pending();
        await cancel();
        await start('2');
        await pending();
        await fs.copyFile(uri('changed/Desk.gv.reads.json').fsPath,table.fsPath);
        assert.equal(await bounded('no changed table release',cmd('monadsharp.releaseLocalRequest')),undefined);
        await cancel();
        // The source, module, case input and compiled package did not change.
        // Reusing the first review would still authorize different data.
        await show(source);
        assert.equal(await bounded('no changed table launch',cmd('monadsharp.debugLocalRequest','2')),undefined);
        assert.equal(sessions.size,12);
        await replaceReview(uri('changed/Desk.gv.binding.json').fsPath);
        await bindDesk();
        await start('2');
        await finish('5');
        for (const [input,field,detail] of [
            ['6','Give failure','Contract'],
            ['7','Local provider','No matching row in the approved table']
        ]) {
            await start(input);
            await pending();
            assert.equal(await cmd('monadsharp.releaseLocalRequest'),'failed');
            const result=await status();
            assert.equal(result[field],detail);
            assert.equal(result.Result,undefined);
            await dap('stepBack',{threadId:1});
            assert.equal((await status())[field],undefined);
            await dap('continue',{threadId:1});
            assert.deepEqual(await status(),result);
            await stop();
        }
        console.log('User table: pinned definition, unmapped expanded read, skip, drain, stale refusal and reapproval');
    }
    async function quoteJourney() {
        const quote=await api.workspace.openTextDocument(uri('initial/Counter.gv'));
        const weight=uri('initial/weight.json');
        async function bindQuote(revision) {
            await show(quote);
            const sha256=tariffs[revision].pins['weight.json'];
            const bound=await cmd('monadsharp.bindGiveLibrary',{sources:[quote.uri],
                modules:[{uri:weight,sha256}],recordEntries:['Counter.Quote']});
            assert(bound?.valid && bound.documents===1,'Cannot bind quote');
            const sites=await cmd('vscode.executeDefinitionProvider',quote.uri,
                quote.positionAt(quote.getText().indexOf('Fee(')+1));
            assert(sites.some(s=>(s.uri ?? s.targetUri).toString()==='give-module:/'+sha256+'/0.gv.txt'));
        }
        async function holdQuote(ticket, accept=true) {
            await show(quote);
            await chooseInput(ticket,accept);
            if (!accept) return;
            assert.equal(session.configuration.name,'Counter.Quote · '+ticket);
            const view=await status();
            assert.equal(view['Request ID'],ticket);
            assert.equal(view.Request,'held');
            assert.deepEqual((await dap('scopes',{frameId:1})).scopes.map(s=>s.name),['Request','Providers']);
            assert.deepEqual(await variables(3),[]);
            const providers=await variables(2);
            assert.equal(providers.length,1);
            assert.match(providers[0].value,/pending/);
            const f=await frame(2), at=quote.positionAt(quote.getText().indexOf('Rate(zone)'));
            assert.equal(f.source?.path,quote.fileName);
            assert.deepEqual([f.line,f.column],[at.line+1,at.character+1]);
            await until('focused quote',()=>sessions.has(api.debug.activeDebugSession?.id) &&
                !ended.has(api.debug.activeDebugSession.id));
            return session;
        }
        async function finishQuote(cents) {
            assert.equal(await cmd('monadsharp.releaseLocalRequest'),'completed');
            const current=await status();
            assert.equal(current.Result,'Available, '+cents+' cents');
            await dap('stepBack',{threadId:1});
            assert.equal((await status()).Result,undefined);
            assert.match((await frame(1)).name,/Rate.*settled/);
            await dap('continue',{threadId:1});
            assert.deepEqual(await status(),current);
            await stop();
        }
        const low='9007199254740992', high='9007199254740993';
        await bindQuote(0);
        assert.equal(await cmd('monadsharp.debugLocalRequest','09'),undefined);
        await holdQuote(low,false);
        assert.equal(sessions.size,4);
        const first=await holdQuote(low);
        const second=await holdQuote(high);
        assert.notEqual(first.id,second.id);
        // VS Code may leave the first stopped session in focus. Commands
        // must follow the actual selection, never whichever process is newest.
        const active=api.debug.activeDebugSession.id;
        assert([first.id,second.id].includes(active));
        const [target,survivor]=active===first.id ? [first,second] : [second,first];
        const [canceledId,liveId]=target===first ? [low,high] : [high,low];
        session=target;
        assert.equal((await status())['Request ID'],canceledId);
        assert.equal(await cmd('monadsharp.cancelLocalRequest'),'draining');
        assert.equal(await cmd('monadsharp.drainLocalRequest'),'canceled');
        assert.equal((await status())['Request ID'],canceledId);
        await stop();
        session=survivor;
        await until('remaining quote selected',()=>api.debug.activeDebugSession?.id===survivor.id);
        assert.equal((await status()).Request,'held');
        assert.equal((await status())['Request ID'],liveId);
        await finishQuote(34);
        console.log('Counter quotes kept both exact ticket IDs independent');
        await holdQuote(high);
        await fs.copyFile(uri('edited/weight.json').fsPath,weight.fsPath);
        await until('tariff withdrawal',async()=>!(await frame(1))?.source);
        assert.equal(await bounded('no stale release',cmd('monadsharp.releaseLocalRequest')),undefined);
        assert.equal(await cmd('monadsharp.cancelLocalRequest'),'draining');
        assert.equal(await cmd('monadsharp.drainLocalRequest'),'canceled');
        await stop();
        await bindQuote(1);
        await holdQuote(high);
        await finishQuote(51);
        console.log('Counter quote required a fresh tariff pin, 34 to 51 cents');
    }
    async function stop() {
        const s=session;
        await api.debug.stopDebugging(s);
        await until('stop',()=>ended.has(s.id));
    }
    try {
        assert.equal(await cmd('monadsharp.debugLocalRequest','18'),undefined);
        assert.equal(await choose('debug',false),false);
        assert(!session);
        await hold();
        assert.equal(await cmd('monadsharp.cancelLocalRequest'),'draining');
        assert.match((await status()).Request,/cancellation requested.*draining/);
        const pending=await variables(2);
        assert.match(pending[0].value,/cancellation observed/);
        assert.match(pending[1].value,/pending/);
        assert.equal(await cmd('monadsharp.drainLocalRequest'),'canceled');
        assert.equal((await status()).Request,'canceled');
        await dap('stepBack',{threadId:1});
        assert.match((await frame(1)).name,/UnitPrice.*settled/);
        assert.equal((await variables(3))[1].value,'Absent');
        await dap('continue',{threadId:1});
        assert.equal((await status()).Request,'canceled');
        await stop();
        await hold();
        assert.equal(await choose('release',false),false);
        assert.equal((await status()).Request,'held');
        assert.equal(await choose('release'),'completed');
        assert.equal((await variables(3))[1].value,'Confirmed');
        await dap('stepBack',{threadId:1});
        const publish=await frame(1);
        const at=source.positionAt(source.getText().indexOf('Publish(order.id'));
        assert.match(publish.name,/Publish.*settled/);
        assert.equal(publish.source?.path,source.fileName);
        assert.deepEqual([publish.line,publish.column],[at.line+1,at.character+1]);
        await dap('reverseContinue',{threadId:1});
        assert.equal((await variables(3))[1].value,'Confirmed');
        await dap('continue',{threadId:1});
        assert.equal((await status()).Request,'completed');
        await stop();

        await hold();
        const original=await fs.readFile(uri('binary.json').fsPath);
        try {
            await fs.appendFile(uri('binary.json').fsPath,' ');
            await until('pin withdrawal',async()=>!(await frame(1))?.source);
            assert.equal(await bounded('blocked publication',cmd('monadsharp.releaseLocalRequest')),undefined);
        } finally { await fs.writeFile(uri('binary.json').fsPath,original); }
        assert((await variables(2)).every(v=>v.name.includes('unmapped')));
        assert.equal(await cmd('monadsharp.cancelLocalRequest'),'draining');
        assert.equal(await cmd('monadsharp.drainLocalRequest'),'canceled');
        assert.equal((await variables(3))[1].value,'Absent');
        await stop();
        await bind();

        await hold();
        const editor=await show(docs[0]);
        assert(await editor.edit(edit=>edit.insert(new api.Position(0,0),' ')));
        await until('sibling edit withdrawal',async()=>!(await frame(1))?.source);
        assert.equal(await bounded('blocked after edit',cmd('monadsharp.releaseLocalRequest')),undefined);
        assert((await variables(2)).every(v=>v.name.includes('unmapped')));
        await stop();
        assert(outputs.some(x=>x.includes('requesting cancellation and drain')));
        assert(!outputs.some(x=>x.includes('unconfirmed')));
        await show(docs[0]);
        await cmd('workbench.action.files.revert');
        assert.equal(ended.size,4);
        await quoteJourney();
        assert.equal(ended.size,8);
        await tableJourney();
        assert.equal(ended.size,15);
        await supplierJourney();
        assert.equal(ended.size,21);
        await orderJourney();
        assert.equal(ended.size,27);
        await fs.writeFile(path.join(dir,'result'),'PASS desktop orders, quotes and two user tables, twenty-seven launches, distinct tickets and tariff switch, pin definition, two pending reads, exact locations, cancellation, cleanup, success, replay and withdrawal\n');
    } finally {
        tracker.dispose();
        closed.dispose();
        for (const s of sessions.values()) if (!ended.has(s.id)) await api.debug.stopDebugging(s);
        if (outputs.length) console.log('Fulfillment session',outputs.join(' '));
    }
};
