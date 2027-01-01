// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const path = require('node:path');
const {randomUUID} = require('node:crypto');
const {selectWork,selectedFiles} = require('./linkedReplay');
const runner = require('./giveRunner');

const view = 'monadsharp.boundWork';
const expired = 'Bound work expired. Check the saved files, bind again and choose the batch.';
const list = items=>items.join(', ') || 'none';
// The CLI accepts decimal strings with leading zeroes. Never round long
// inputs through a JS Number or fill a tree label with arbitrary padding.
const values = obj=>list(Object.entries(obj).map(([k,v])=>
    k+'='+String(v).replace(/^([+-]?)0+(?=[0-9])/,'$1')));
const leaf = (label,description,children)=>({label,description,children});

// Keep the request list cheap to open even for the maximum batch. Expanding
// an operation projects existing evidence. No command here runs another call.
function rows(session) {
    const {report,selection,batch,id} = session;
    const {mode,entry,batches} = report;
    const paths = selection.paths();
    const input = leaf(entry,batches ? batches.length+' batches' : 'fixed '+values(report.fixed),()=>[
        leaf(batches ? 'Batches' : 'Batch',batch),leaf('Inputs SHA-256',report.inputsSha256),
        leaf('Plan SHA-256',report.planSha256),
        ...paths.map(({name,path})=>leaf(name,path)),
        ...(selection.pin ? [leaf('Module',selection.pin.file),leaf('Pin',report.moduleSha256)] : [])
    ]);
    if (!batches) return [input,...batchRows(report,mode,paths,id)];
    return [
        input,
        leaf('Independent nonempty batches',String(report.possibleConcurrency)),
        leaf('Worker limit',String(report.workerLimit)+' · includes caller'),
        leaf('Peak active evaluations',String(report.observedPeak)+' · overlapping checked calls'),
        leaf(mode==='run' ? 'Run' : 'Inspection only',
            report.executedCalls+' calls executed · '+report.callCount+' validated'),
        ...batches.map(b=>leaf('Batch '+b.index+' · '+b.callCount+(b.callCount===1?' call':' calls'),
            'fixed '+values(b.fixed),()=>[
                ...batchRows(b,mode,paths,id,b.index),leaf('Batch SHA-256',b.batchSha256)
            ]))
    ];
}

function batchRows({calls,callCount,predictions,observations,totals},mode,paths,id,batchIndex) {
    const slots = new Map(predictions.map(p=>[p.slot,p.operation]));
    const describe = n=>'#'+Math.abs(n)+(slots.has(Math.abs(n)) ? ' '+slots.get(Math.abs(n)) : '');
    const totalsText = t=>t.executions+' executed · '+t.reuses+' reused · '+t.skipped+' skipped';
    const firstEligible = predictions.findIndex(p=>p.eligible);
    const operation = (p,i,call)=>{
        const key = '#'+p.slot+' '+p.operation;
        const prediction = p.eligible ? 'eligible after success' : 'per-call · '+list(p.varying);
        const t = totals[i];
        const w = call?.work[i];
        const action = w && (w.action === 'first' ? 'first execution' : w.action);
        const decision = w && (w.failure ? ' · '+w.failure : w.value !== null ? ' = '+w.value : '');
        const why = w && (w.reason+(w.guard === null ? '' : ' '+w.guard));
        const row = leaf(key+(w ? ' · '+action+decision : ''),w ? why : prediction,()=>{
            const details = [
                leaf('Value depends on',list(p.valueFields)),
                leaf('Including control and order',list(p.requiredFields))
            ];
            if (w) {
                details.unshift(leaf('Prediction',prediction),leaf('Observed',why));
                if (w.settlement !== null) details.push(leaf('Settlement',String(w.settlement)));
                if (w.handledBy) details.push(leaf('Handled by',w.handledBy));
            }
            if (p.inputs) details.push(leaf('Direct operands',list(p.inputs.map(describe))));
            if (p.guards?.length) details.push(leaf('Guard conditions',list(p.guards.map(n=>
                describe(n)+(n>0 ? ' nonzero' : ' zero')))));
            if (p.after?.length) details.push(leaf('After',list(p.after.map(describe))));
            if (mode === 'run') details.push(leaf('Batch',totalsText(t)));
            if (!p.origins.length) details.push(leaf('Source unavailable'));
            p.origins.forEach((site,j)=>{
                const source = paths[site.document];
                const title = j === p.origins.length-1 ? 'Expression' : 'Call site '+(j+1);
                details.push({
                    label:title+' · '+site.excerpt,
                    description:source.name+':'+site.line+':'+site.column,
                    tooltip:source.path+':'+site.line+':'+site.column,
                    command:{command:view+'.select',title:'Show verified site',arguments:
                        batchIndex ? [id,p.slot,j,batchIndex,call?.index ?? 0] : [id,p.slot,j]}
                });
            });
            return details;
        });
        row.expanded = mode==='inspect' && i===firstEligible;
        return row;
    };
    const operations = call=>predictions.length ? predictions.map((p,i)=>operation(p,i,call)) :
        [leaf('No tracked computations')];
    const predictionsRow = leaf(mode==='run' ? 'Predictions' : 'Predictions · 0 calls executed',
        callCount+' validated',()=>operations());
    predictionsRow.expanded = mode==='inspect';
    const rows = [predictionsRow];
    if (mode === 'run') {
        rows.push(leaf('Observed totals',observations.length+' calls',()=>predictions.length ?
            predictions.map((p,i)=>leaf(describe(p.slot),totalsText(totals[i]))) : [leaf('No tracked computations')]));
        for (const call of observations) {
            const row = leaf('Call '+call.index+' → '+(call.failure ?? call.result),
                values(calls[call.index-1]),()=>operations(call));
            row.expanded = call.index===1;
            rows.push(row);
        }
    }
    return rows;
}

function register(api,context,appPaths) {
    const changed = new api.EventEmitter();
    let active, generation, cursor = 0;
    function clear() {
        generation=randomUUID();
        const old=active;
        active=undefined;
        old?.selection.dispose();
        changed.fire();
    }
    const provider = {
        onDidChangeTreeData:changed.event,
        async getChildren(parent) {
            const s=active;
            if (!s?.report) return parent ? [] : [leaf(s ? 'Checking saved files…' : expired)];
            if (parent && parent.id !== s.id) return [];
            try { await s.selection.check(); } catch { return []; }
            if (active !== s) return [];
            const children = parent ? parent.children?.() ?? [] : rows(s);
            return children.map(item=>({...item,id:s.id}));
        },
        getTreeItem(row) {
            const state = api.TreeItemCollapsibleState;
            const item = new api.TreeItem(row.label,!row.children ? state.None :
                row.expanded ? state.Expanded : state.Collapsed);
            item.description = row.description;
            item.tooltip = row.tooltip ?? [row.label,row.description].filter(Boolean).join('\n');
            if (row.command) item.command = row.command;
            return item;
        }
    };

    async function show(id,slot,index,batchIndex,callIndex) {
        const s=active;
        if (!s?.report || id !== s.id || !Number.isInteger(index)) return false;
        let source=s.report;
        if (source.batches) {
            if (!Number.isInteger(batchIndex) || batchIndex<1 ||
                !Number.isInteger(callIndex) || callIndex<0) return false;
            source=source.batches[batchIndex-1];
            if (!source || (callIndex && source.observations[callIndex-1]?.index!==callIndex)) return false;
        } else if (batchIndex!==undefined || callIndex!==undefined) return false;
        const site=source.predictions.find(p=>p.slot===slot)?.origins[index];
        if (!site) return false;
        const turn=++cursor;
        const here=()=>active === s && turn === cursor && s.selection.current();
        try {
            const selected = await s.selection.show([site],here);
            return selected === true && here();
        } catch (error) {
            if (here()) void api.window.showErrorMessage('Give · Bound location · '+error.message);
            return false;
        }
    }

    async function start(run,uri,workers) {
        clear();
        const id=generation;
        const doc=api.window.activeTextEditor?.document;
        let pending,selection,accepted=false;
        try {
            if (!doc) throw new Error('Select the bound Give caller.');
            // Cover the file picker too. A change followed by an undo must
            // not silently transfer the user's choice to a different binding.
            if (!uri) {
                pending=selectWork(api,doc);
                await pending.check();
                if (id!==generation) return;
                [uri]=await api.window.showOpenDialog({title:run ? 'Run checked batch once' :
                    'Inspect batch · no calls executed',filters:{'Give inputs':['json']},
                    canSelectMany:false,defaultUri:api.Uri.file(path.dirname(doc.uri.fsPath))}) ?? [];
                if (!uri || id!==generation) return;
                await pending.check();
            }
            const root=api.workspace.getWorkspaceFolder(doc.uri);
            if (!root || uri.scheme!=='file' || uri.authority || uri.query || uri.fragment ||
                !uri.fsPath?.endsWith('.json') || path.resolve(uri.fsPath)!==uri.fsPath ||
                api.workspace.getWorkspaceFolder(api.Uri.file(uri.fsPath))?.uri.toString()!==root.uri.toString())
                throw new Error('Select a saved JSON batch in the caller’s workspace folder.');
            if (id!==generation) return;
            const batch=uri.fsPath;
            selection=selectWork(api,doc,batch);
            pending?.dispose();
            const s=active={id,selection,batch};
            const cancel=new api.CancellationTokenSource();
            selection.attach(()=>{
                cancel.cancel();
                cancel.dispose();
                if (s===active) {
                    active=undefined;
                    changed.fire();
                }
            });
            const files=await selectedFiles(api,context,appPaths,doc,selection);
            await selection.check();
            if (s!==active) return;
            if (selection.multipleBatches()) {
                if (workers===undefined) {
                    const choices=[
                        {label:'1 worker',description:'One batch at a time',limit:1},
                        {label:'2 workers',description:'Allow independent batches to overlap',limit:2}
                    ];
                    const choice=await api.window.showQuickPick(choices,{
                        title:run ? 'Give · Run batches once' : 'Give · Inspect batches · zero calls',
                        placeHolder:'Choose a limit. Calls within each batch stay in order.'
                    });
                    if (s!==active || !choices.includes(choice)) return;
                    workers=choice.limit;
                }
                if (workers!==1 && workers!==2) throw new Error('Choose one or two workers.');
            } else if (workers!==undefined) throw new Error('Choose a batches file to set a worker limit.');
            const title=run ? 'Give · Run bound work once' : 'Give · Predict bound work without running calls';
            await api.window.withProgress({location:api.ProgressLocation.Notification,title,cancellable:true},async (_,token)=>{
                const stop=token.onCancellationRequested(()=>cancel.cancel());
                try {
                    await selection.check();
                    if (token.isCancellationRequested || s!==active) return;
                    const {result}=await runner.launch({...files,replay:'binding',batch,runBatch:run,workers},cancel.token);
                    await selection.check();
                    if (token.isCancellationRequested || s!==active) return;
                    s.report=selection.workReport(JSON.parse(result),run,workers);
                } catch (error) {
                    if (!token.isCancellationRequested) throw error;
                } finally { stop.dispose(); }
            });
            if (s!==active || !s.report) return;
            await api.commands.executeCommand('setContext',view+'.active',true);
            if (s!==active) return;
            changed.fire();
            await api.commands.executeCommand(view+'.focus');
            if (s!==active) return;
            accepted=true;
            return id;
        } catch (error) {
            if (id===generation) void api.window.showErrorMessage('Give · Bound work · '+error.message);
        } finally {
            pending?.dispose();
            if (!accepted) selection?.dispose();
        }
    }

    const command=(name,f)=>api.commands.registerCommand('monadsharp.'+name,f);
    context.subscriptions.push(changed,api.window.registerTreeDataProvider(view,provider),
        command('inspectGiveWork',(uri,workers)=>start(false,uri,workers)),
        command('runGiveWork',(uri,workers)=>start(true,uri,workers)),
        command('boundWork.select',show),
        command('boundWork.clear',()=>{
            clear();
            return api.commands.executeCommand('setContext',view+'.active',false);
        }),
        {dispose:clear});
}

module.exports = {register};
