// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const {createHash} = require('node:crypto');
const hash = text=>createHash('sha256').update(text).digest('hex');
const identifier = /^[A-Za-z_][A-Za-z0-9_.]{0,209}$/;

// Private per-child socket. Bounded even if a broken tool emits an invalid
// frame. Keep draining bad recordings without affecting program output.
function receiver(stream) {
    const parts = [];
    let size=0, broken=false;
    stream.on('error',()=>{broken=true;});
    stream.on('data',chunk=>{
        size+=chunk.length;
        if (size > 12 << 20) broken=true;
        if (!broken) parts.push(chunk);
    });
    return ()=>broken ? null : Buffer.concat(parts).toString('utf8');
}

// Admission order differs from settlement order, particularly for lazy
// fields. Join all slots before discarding compiler-generated locations.
function retainedOwners(run,sites) {
    const {activations:rows,eventActivations:ids,events}=run;
    function invalid() { throw new Error('Invalid retained activations.'); }
    if (run.truncated) {
        if (rows!==null || ids!==null) invalid();
        return;
    }
    if (!Array.isArray(rows) || !rows.length || rows.length>4096 ||
        !Array.isArray(ids) || ids.length!==events.length) invalid();

    const slots=new Map();
    for (const [index,e] of events.entries()) {
        const id=ids[index];
        if (!Number.isInteger(id) || id<1 || id>rows.length || rows[id-1].method!==e.method) invalid();
        const key=id+':'+e.slot;
        if (slots.has(key)) invalid();
        slots.set(key,e);
    }
    const owners=[], next=new Map();
    for (const {id,method,parent,slot,iteration} of rows) {
        if (id!==owners.length+1 || !sites.has(method)) invalid();
        if (id===1) {
            if (!method.endsWith('.main') || parent!==null || slot!==null || iteration!==null) invalid();
        } else {
            if (!Number.isInteger(parent) || parent<1 || parent>=id || !Number.isInteger(slot) || slot<1) invalid();
            const key=parent+':'+slot, caller=slots.get(key);
            if (!caller || caller.phase==='skipped') invalid();
            if (caller.operation==='call.'+method) {
                if (iteration!==null || next.has(key)) invalid();
            } else if (/^(?:Iterate(?:Bytes|Text)?|Fold(?:Bytes)?)\.(.+)$/.exec(caller.operation)?.[1]!==method ||
                iteration!==(next.get(key)??0)) invalid();
            next.set(key,(next.get(key)??0)+1);
        }
        // Keep only the immediate caller. A deep chain must not recursively
        // expand each event when an editor inspects the snapshot.
        const p=owners[parent-1];
        const caller=p && Object.freeze({id:p.id,method:p.method,iteration:p.iteration});
        owners.push(Object.freeze({id,method,parent:caller,slot,iteration}));
    }
    return ids.map(id=>owners[id-1]);
}

// A mismatched, interrupted or malformed pair cannot supply even one site.
// Never attach source from an earlier build by filename, method or slot alone.
function decode(wire,doc,manifest,allowV2=false,consoleApp=false) {
    const marker='give.editor.retained.v2';
    if (allowV2 && wire===marker+'\n') return consoleApp ? null : undefined; // Standalone scalar Run.
    if (wire === '') return undefined; // Scalar or older tool.
    try {
        const lines=wire.split('\n');
        const v2=allowV2 && lines[1]===marker;
        const last=v2 ? 3 : 2;
        if (lines.length!==last+1 || lines[last]!=='') return null;
        const source=doc.getText();
        const map=JSON.parse(lines[0]), run=JSON.parse(lines[last-1]);
        if (map.schema!=='give.editor.sites.v1' || run.schema!==(v2?'give.editor.run.v2':'give.editor.run.v1') ||
            (!v2 && ('activations' in run || 'eventActivations' in run)) ||
            map.source!==hash(source) || map.manifest!==hash(manifest) ||
            typeof map.plan!=='string' || !/^[0-9a-f]{64}$/.test(map.plan) || map.plan!==run.plan ||
            !Array.isArray(map.methods) || map.methods.length>1024 ||
            typeof run.truncated!=='boolean' || typeof run.success!=='boolean' ||
            !Array.isArray(run.events) || run.events.length>4096 ||
            (!v2 && run.truncated && run.events.length!==4096)) return null;
        const sites=new Map();
        for (const m of map.methods) {
            if (typeof m.method!=='string' || !identifier.test(m.method) || sites.has(m.method) ||
                !Array.isArray(m.slots)) return null;
            sites.set(m.method,m.slots);
        }
        const owners=v2 ? retainedOwners(run,sites) : undefined;
        const range=require('./linkedLocations').ranges([source]);
        const events=[];
        for (const [index,{method,slot,operation,phase}] of run.events.entries()) {
            const span=sites.get(method)?.[slot-1];
            if (!Number.isInteger(slot) || slot<1 || !Array.isArray(span) || span.length!==2 ||
                typeof operation!=='string' || !identifier.test(operation) ||
                !['settled','skipped','fault','propagated'].includes(phase)) return null;
            const [offset,length]=span;
            if (!Number.isSafeInteger(offset) || !Number.isSafeInteger(length) || offset<0 ||
                length<0 || offset+length>source.length) return null;
            // Forwarded arguments, synthetic barriers and continuation calls
            // have no source operation. Never guess a neighbouring position.
            if (!length) continue;
            // Use the same UTF-16 and line-break boundaries as linked
            // recordings. The editor can clamp an invalid offset.
            const {line,column,endLine,endColumn}=range(0,offset,length);
            const owner=owners?.[index];
            events.push(Object.freeze({function:method,slot,operation,phase,value:phase,iteration:owner?.iteration??-1,
                ...(owner ? {owner} : {}),line,column,endLine,endColumn}));
        }
        return {events,truncated:run.truncated,success:run.success,unmapped:run.events.length-events.length};
    } catch { return null; }
}

// Validate the map from the very same LSP response as the private plan.
// Only operation names, verified spans and identifiers survive admission.
// In particular no literals, source text, stream contents or argv are saved.
function consoleSites(map,bytes,id,module,texts) {
    const invalid = () => { throw new Error('No matching Console operation map.'); };
    if (texts.length!==2 || !map || map.id!==id || map.module!==module ||
        !Array.isArray(map.documents) || map.documents.length!==2 ||
        !texts.every((text,i)=>hash(text)===map.documents[i]) || bytes.at(-1)!==10) invalid();
    // The server hashes the model before appending a single platform newline.
    const end = bytes.at(-2)===13 ? -2 : -1;
    if (map.plan!==hash(bytes.subarray(0,end))) invalid();
    return retainedSites(map,bytes,texts,invalid);
}

function retainedSites(map,bytes,texts,invalid) {
    if (!Array.isArray(map.methods) || !map.methods.length || map.methods.length>1024) invalid();
    const plan=JSON.parse(bytes.toString('utf8'));
    if (!Array.isArray(plan.exports) || plan.exports.length!==1 || !Array.isArray(plan.bodies)) invalid();
    const bodies=plan.bodies.flatMap(b=>b.exports);
    if (bodies.length!==map.methods.length) invalid();
    const slots=new Map(), range=require('./linkedLocations').ranges(texts);
    for (const {method,document,frozen,slots:spans} of map.methods) {
        if (typeof method!=='string' || !identifier.test(method) || slots.has(method) ||
            !Number.isInteger(document) || document < -1 || document>=texts.length ||
            typeof frozen!=='boolean' || !Array.isArray(spans) ||
            (document===-1 && (spans.length || frozen))) invalid();
        slots.set(method,{document,frozen,spans});
    }
    for (const {name,plan:{steps,result,roots}} of bodies) {
        const item=slots.get(name);
        if (!item || item.steps || !Array.isArray(steps) || !steps.length ||
            !Number.isInteger(result) || !steps[result-1] ||
            (item.document!==-1 && item.spans.length!==steps.length)) invalid();
        item.steps=steps.map(({activity},i)=>{
            if (activity.id!==i+1 || typeof activity.name!=='string' || !identifier.test(activity.name)) invalid();
            let site;
            if (item.document!==-1) {
                const pair=item.spans[i];
                if (!Array.isArray(pair) || pair.length!==2) invalid();
                if (pair[1]!==0 || pair[0]!==0) site=range(item.document,...pair);
            }
            return {operation:activity.name,site,argument:activity.form==='argument'};
        });
        delete item.spans;
        if (!Array.isArray(roots) || !roots.includes(result) ||
            roots.some(i=>!Number.isInteger(i) || !item.steps[i-1])) invalid();
        item.roots=roots.filter(i=>!item.steps[i-1].argument);
    }
    const root=plan.exports[0];
    if (slots.get(root)?.document!==0 || !root.endsWith('.main')) invalid();
    return {plan:map.plan,root,slots};
}

// Bound Console replay needs a complete retained invocation join. A clipped
// prefix, an older launcher or an interrupted process cannot supply it.
function decodeConsole(wire,map) {
    try {
        const lines=wire.split('\n');
        if (lines.length!==3 || lines[0]!=='give.editor.retained.v2' || lines[2]!=='') return null;
        const run=JSON.parse(lines[1]);
        if (run.schema!=='give.editor.run.v2' || run.plan!==map.plan) return null;
        return decodeRetained(run,map);
    } catch { return null; }
}

function decodeRetained(run,map,inputRun=false) {
    if (run.truncated!==false ||
        typeof run.success!=='boolean' || !Array.isArray(run.events) || run.events.length>4096 ||
        run.activations?.[0]?.method!==map.root) return null;
    const owners=retainedOwners(run,map.slots);
    const pending=new Set(map.slots.get(map.root).roots);
    const calls=new Set(run.activations.map(a=>a.parent+':'+a.slot));
    let failed=false, skipped=0, unmapped=0;
    const events=[];
    for (const [i,{method,slot,operation,phase}] of run.events.entries()) {
        const body=map.slots.get(method), step=body?.steps[slot-1];
        if (!Number.isInteger(slot) || slot<1 || !step || step.operation!==operation ||
            !['settled','skipped','fault','propagated'].includes(phase)) return null;
        const owner=owners[i];
        if (owner.id===1 && pending.delete(slot) && (phase==='fault' || phase==='propagated')) failed=true;
        if (phase==='settled' && operation.startsWith('call.') &&
            !calls.has(owner.id+':'+slot)) return null;
        // A constant body contains its build-time initializer span.
        // Its actual load is the recorded call at the use site.
        if (inputRun && phase==='skipped') { skipped++; continue; }
        const site=body.frozen ? undefined : step.site;
        if (!site) {
            unmapped++;
            // A generated validator can be the first fault. Keep the
            // observation without attributing it to a later propagation.
            if (!inputRun || phase!=='fault') continue;
        }
        const load=phase==='settled' && operation.startsWith('call.') &&
            map.slots.get(operation.slice(5))?.frozen===true;
        events.push(Object.freeze({function:method,slot,operation,phase,value:phase,owner,load,
            iteration:owner.iteration??-1, ...(site ?? {document:-1}),
            sites:Object.freeze(site ? [site] : []),
            ...(inputRun ? {settlement:i+1} : {})}));
    }
    // The root runner settles every mandatory root, including those
    // after a fault. Argument cells are already supplied at admission.
    if (pending.size || run.success===failed || (inputRun &&
        (!events.length || (failed && !events.some(event=>event.phase==='fault'))))) return null;
    return {events,success:run.success,truncated:false,unmapped,
        ...(inputRun ? {skipped,settlements:run.events.length} : {})};
}

// The one-input result is already verified separately. No recording defect
// can change it. Admit only a complete log for that exact result, package
// and ordered source set, from this same private process reply.
function decodeInput(reply,texts) {
    try {
        const {payload,sha256}=reply.recording;
        const bytes=Buffer.from(payload,'base64');
        if (bytes.length>2<<20 || bytes.toString('base64')!==payload || hash(bytes)!==sha256) return null;
        const run=JSON.parse(bytes.toString('utf8'));
        if (run.schema!=='give.folder-recording.v1' || run.input!==reply.input ||
            run.result!==reply.result || run.failure!==reply.failure ||
            !require('node:util').isDeepStrictEqual(run.documents,reply.documents) ||
            texts.length<2 || texts.length>16 || run.documents.length!==texts.length ||
            !texts.every((s,i)=>hash(s)===run.documents[i].textSha256) ||
            !run.methods.every(m=>m.sourceSha256===(m.document===-1 ? null :
                run.documents[m.document].sourceSha256))) return null;
        const plan=Buffer.from(run.plan,'base64');
        if (plan.length>1<<20 || plan.toString('base64')!==run.plan || hash(plan)!==reply.packageSha256) return null;
        const map=retainedSites(run,plan,texts,()=>{ throw new Error('Invalid bound source map.'); });
        if (map.root!==reply.entry) return null;
        return decodeRetained({...run,success:reply.failure===null},map,true);
    } catch { return null; }
}

module.exports = {receiver,decode,consoleSites,decodeConsole,decodeInput};
