// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// Only accept the reply from the command launched for this selection. The
// compiler owns validation and evaluation of the batch. The view checks its
// identities, cross-references and accounting without evaluating Give.
const {isDeepStrictEqual} = require('node:util');
const {pairMatches,locations,hash,digest} = require('./linkedLocations');

function requireMatch(ok) {
    if (!ok) throw new Error('Bound work does not match the selected files, batch or command.');
}

const names = items => Array.isArray(items) && new Set(items).size === items.length &&
    items.every(s=>typeof s === 'string' && s.length && !/[\s.]/u.test(s));
const same = (a,b) => Array.isArray(b) && a.length === b.length && a.every((v,i)=>v===b[i]);
const slot = n => Number.isInteger(n) && n > 0 && n <= 256;
const word = s => typeof s === 'string' && /^[a-zA-Z]\w*$/.test(s);
const number = s => typeof s === 'string' && /^-?\d{1,19}$/.test(s);

// Direct operands can repeat. Control edges are signed and all predecessors
// must be earlier slots. Older v1 reports lacked the optional edge lists.
function checkEdges(p) {
    if (p.inputs === undefined && p.guards === undefined && p.after === undefined) return;
    for (const key of ['inputs','guards','after'])
        requireMatch(Array.isArray(p[key]) && p[key].every(n=>Number.isInteger(n) &&
            slot(key === 'guards' ? Math.abs(n) : n) && Math.abs(n)<p.slot));
}

function account(row,p,total,seen) {
    const {action,reason,guard,settlement,value,failure,handledBy} = row;
    const fault = failure !== null;
    requireMatch(row.slot === p.slot && (!fault || word(failure)) &&
        (handledBy === null || (fault && word(handledBy))) &&
        (guard === null || (Number.isInteger(guard) && slot(Math.abs(guard)) && Math.abs(guard)<p.slot &&
            (!p.guards || p.guards.includes(guard)))));
    if (settlement === null) requireMatch(value === null && !fault);
    else {
        requireMatch(slot(settlement) && !seen.has(settlement));
        seen.add(settlement);
        requireMatch(fault ? value === null : number(value) || value === 'true' || value === 'false');
    }
    if (action === 'skipped') {
        // A failed prerequisite can propagate through an operator that
        // never ran. Keep the settlement distinct from an execution.
        requireMatch(value === null && reason === (guard !== null ? 'excluded by guard' :
            fault ? 'prerequisite failed' : 'not demanded'));
        total.skipped++;
        return;
    }
    requireMatch(guard === null && settlement !== null);
    if (action === 'reused') {
        requireMatch(p.eligible && !fault && reason === 'prior success' && total.saved === value);
        total.reuses++;
    } else {
        requireMatch(total.saved === undefined && (total.executions === 0 ?
            action === 'first' && reason === 'first demand' :
            action === 'recomputed' && reason === (p.eligible ? 'prior failure' : 'per-call input')));
        total.executions++;
        if (p.eligible && !fault) total.saved = value;
    }
}

// JSON.parse has already established the grammar. Preserve the exact bytes
// of each object inside the single top-level array, including internal
// formatting and escapes. Reserializing would lose that identity.
function batchDigests(data) {
    const hashes=[];
    let depth=0, start, quoted=false;
    for (let i=0; i<data.length; ++i) {
        const c=data[i];
        if (quoted && c===92) { ++i; continue; } // backslash
        if (c===34) quoted=!quoted;
        if (quoted) continue;
        if (c===123 && ++depth===2) start=i;
        if (c===125 && depth--===2) hashes.push(hash(data.subarray(start,i+1)));
    }
    return hashes;
}

function read(reply,identity,texts,data,run,workers) {
    const many = workers !== undefined;
    const schema = many ? 'give.binding-batches.v1' : 'give.binding.v1';
    requireMatch(reply?.schema === schema && reply.mode === (run ? 'run' : 'inspect') &&
        pairMatches(reply,identity,texts) && digest(reply.planSha256) &&
        reply.inputsSha256 === identity.inputsSha256 && reply.inputsSha256 === hash(data));
    const {entry,input,output} = reply;
    requireMatch(typeof entry === 'string' && entry.endsWith('.main') && typeof input === 'string' &&
        input.startsWith('record.') && ['bool','int','long'].includes(output));
    const saved = JSON.parse(new TextDecoder('utf8',{fatal:true}).decode(data));
    const locate = locations(texts);
    if (!many) {
        requireMatch(!Object.hasOwn(saved,'batches') && !Object.hasOwn(reply,'batches'));
        return checkBatch(reply,saved,output,run,locate,texts);
    }

    const {batches,batchCount,callCount,executedCalls,possibleConcurrency,workerLimit,observedPeak} = reply;
    requireMatch((workers===1 || workers===2) && workerLimit===workers &&
        Object.keys(saved).length===1 && Array.isArray(saved.batches) && Array.isArray(batches) &&
        batchCount===saved.batches.length && batchCount===batches.length && batchCount>=1 && batchCount<=16);
    const digests=batchDigests(data);
    requireMatch(digests.length===batchCount);
    const seen=new Map();
    let count=0, possible=0, shape;
    const checked=batches.map((b,i)=>{
        requireMatch(b.index===i+1 && b.batchSha256===digests[i]);
        const row=checkBatch(b,saved.batches[i],output,run,locate,texts);
        count+=row.callCount;
        if (row.callCount) possible++;
        // Only eligibility and the varying inputs depend on the snapshot.
        // Every row must describe the same operations and source paths.
        const common=row.predictions.map(({eligible,varying,...rest})=>rest);
        requireMatch(common.every(p=>p.inputs && p.guards && p.after));
        shape ??= common;
        requireMatch(isDeepStrictEqual(shape,common));
        // Even byte-identical batches have separate indices and histories.
        const prior=seen.get(b.batchSha256);
        if (prior) requireMatch(isDeepStrictEqual(prior,row.observations));
        else seen.set(b.batchSha256,row.observations);
        return row;
    });
    requireMatch(count<=64 && callCount===count && executedCalls===(run ? count : 0) &&
        possibleConcurrency===possible && Number.isInteger(observedPeak) &&
        (run ? observedPeak>=1 && observedPeak<=Math.min(possible,workers) : observedPeak===0));
    return {...reply,batches:checked};
}

function checkBatch(reply,{fixed,calls=[]},output,run,locate,texts) {
    const {fixedFields,callCount,predictions,observations,totals} = reply;
    requireMatch(
        names(fixedFields) && same(Object.keys(fixed).sort(),[...fixedFields].sort()) &&
        Array.isArray(calls) && callCount === calls.length && callCount <= 64 && (!run || callCount > 0) &&
        Array.isArray(predictions) && predictions.length <= 256 &&
        Array.isArray(observations) && observations.length === (run ? callCount : 0) &&
        Array.isArray(totals) && totals.length === predictions.length);

    const counts = predictions.map((p,i)=>{
        requireMatch(slot(p.slot) && (!i || p.slot>predictions[i-1].slot) && word(p.operation) &&
            names(p.valueFields) && names(p.requiredFields) && p.valueFields.every(k=>p.requiredFields.includes(k)) &&
            same(p.valueFields.filter(k=>!Object.hasOwn(fixed,k)),p.varying) &&
            p.eligible === !p.varying.length && Array.isArray(p.origins));
        checkEdges(p);
        p.origins = p.origins.map(span=>{
            const site = locate(span);
            const text = texts[span.document];
            let end = span.start+Math.min(span.length,120);
            if (/[\uDC00-\uDFFF]/.test(text[end] ?? '')) end--;
            const excerpt = text.slice(span.start,end).replace(/\s+/gu,' ');
            return {...site,excerpt:excerpt + (span.length>120 ? '…' : '')};
        });
        return {executions:0,reuses:0,skipped:0};
    });
    observations.forEach(({index,result,failure,work},i)=>{
        requireMatch(index === i+1 && Array.isArray(work) && work.length === predictions.length &&
            (failure === null ? (output === 'bool' ? typeof result === 'boolean' : number(result)) :
                result === null && word(failure)));
        const seen = new Set();
        work.forEach((row,j)=>account(row,predictions[j],counts[j],seen));
    });
    totals.forEach(({slot,executions,reuses,skipped},i)=>{
        const t=counts[i];
        requireMatch(slot === predictions[i].slot && executions === t.executions &&
            reuses === t.reuses && skipped === t.skipped);
    });
    return {...reply,fixed,calls};
}

module.exports = {read};
