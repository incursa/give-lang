// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// One completed Run per open document. Observe the editor's side of the
// pipes. A write to stdin need not be consumed and one chunk of stdout may
// span several calls. Never retain a Buffer, terminal, stream or user text.
const operations = require('./giveOperations');
const runs = new WeakMap();
const snapshots = new WeakMap();
const limit = 256;

const bytes = size=>size === 1 ? '1 byte' : size + ' bytes';

// Run admission owns the selection. Retire the previous history even when
// this child is canceled or cannot return a complete observation. Each debug
// session borrows the selection and has an independent cursor and lifetime.
function forget(doc) {
    const old=runs.get(doc);
    runs.delete(doc);
    old?.selection?.dispose();
}

function retain(doc,selection,record) {
    forget(doc);
    const sessions=new Set();
    selection.attach(()=>{
        if (runs.get(doc)?.selection===selection) runs.delete(doc);
        for (const retire of [...sessions]) retire();
        sessions.clear();
    });
    const history={...record,selection,sessions};
    runs.set(doc,history);
    return history;
}

function beginConsole(doc,selection,sites) {
    return capture({pending:retain(doc,selection,{pending:true}),sites});
}

function completeInput(doc,selection,reply) {
    const log=operations.decodeInput(reply,[doc,...selection.libraries].map(d=>d.getText()));
    if (!log) return false;
    const {entry,packageSha256,result,failure}=reply;
    // Do not retain the input, serialized package, raw source map or any
    // operand values. Only the checked source selection owns its documents.
    retain(doc,selection,{version:doc.version,inputRun:Object.freeze({entry,packageSha256,result,failure}),
        events:Object.freeze(log.events),unmapped:log.unmapped,skipped:log.skipped,settlements:log.settlements});
    return true;
}

async function inputSnapshot(doc) {
    const run=runs.get(doc);
    const unavailable='No complete input recording for this selection. Use Run With Input on the saved caller first.';
    if (!run?.inputRun) throw new Error(unavailable);
    await run.selection.check();
    if (runs.get(doc)!==run || doc.version!==run.version || !run.selection.current()) throw new Error(unavailable);
    const trace=Object.freeze({application:true,bound:true,inputRun:run.inputRun,recorded:true,
        events:run.events,unmapped:run.unmapped,skipped:run.skipped,settlements:run.settlements,
        failure:null,truncated:false});
    snapshots.set(trace,run);
    return trace;
}

const replaySelections = new WeakMap();
function session(trace) {
    const run=snapshots.get(trace);
    if (!run?.selection) return;
    const {selection,sessions}=run;
    let ended=false, retire;
    const linked={
        check:selection.check, paths:selection.paths, show:selection.show,
        current:()=>!ended && selection.current(),
        attach(stop) {
            if (retire || !this.current()) throw new Error('The recorded application run is unavailable.');
            retire=stop;
            sessions.add(stop);
        },
        dispose() {
            if (ended) return;
            ended=true;
            if (sessions.delete(retire)) retire();
        }
    };
    replaySelections.set(trace,linked);
    return linked;
}

function capture(linked) {
    const observations = [];
    let read = ()=>'';
    let allowV2 = false;
    let failedExit;
    let inputBytes = 0, outputBytes = 0, omitted = 0;
    function observe(input, size) {
        if (input) inputBytes += size;
        else outputBytes += size;
        if (observations.length === limit) { omitted++; return; }
        observations.push({operation:input ? 'Stdin submitted' : 'Stdout received',
            value:bytes(size), inputBytes, outputBytes});
    }
    return {
        attach:(stream,request=false)=>{ read=operations.receiver(stream); allowV2=request; },
        failed:exit=>{ failedExit=exit; },
        failure(doc,manifest,binding) {
            if (failedExit!=null) return this.complete(doc,manifest,binding,failedExit,'',true);
        },
        input:size=>observe(true,size),
        output:size=>observe(false,size),
        complete(doc, manifest, binding, exit, result, failed=false) {
            if (linked && (runs.get(doc)!==linked.pending || !allowV2 || omitted ||
                !linked.pending.selection.current())) return false;
            const log=linked ? operations.decodeConsole(read(),linked.sites) :
                operations.decode(read(),doc,manifest,allowV2,binding.consoleApp);
            if (linked && (!log || failed===log.success || !Number.isInteger(exit) ||
                exit<0 || exit>125 || (failed && !exit))) return false;
            if (failed && !log) { runs.delete(doc); return; }
            if (log===null || (log && failed===log.success)) {
                runs.set(doc,{version:doc.version,manifest,invalid:true});
                return;
            }
            const events = observations.slice();
            if (omitted) events.push({operation:'Gap',value:omitted + ' further pipe events',inputBytes,outputBytes});
            // These are two separate ordered views, not a temporal join
            // between pipe chunks and individual host calls.
            if (log) events.push(...log.events);
            // Only known numeric and Boolean scalar results can be shown.
            // Console exit codes are separate from a program's output.
            if (!binding.consoleApp && /^(?:s?byte|u?(?:int|short|long)|bool|bit)$/.test(binding.output) &&
                result.length <= 32) {
                const match = /^("?)(-?\d{1,20}|true|false)\1$/.exec(result.trim());
                if (match) events.push({operation:'Result',value:match[2],inputBytes,outputBytes});
            }
            events.push({operation:'Process exit',value:String(exit),inputBytes,outputBytes});
            runs.set(doc,{version:doc.version,manifest,events,consoleApp:binding.consoleApp,omitted,
                ...(linked ? {selection:linked.pending.selection,sessions:linked.pending.sessions} : {}),
                failed, recorded:!!log, capped:log?.truncated, unmapped:log?.unmapped});
            return true;
        }
    };
}

async function snapshot(api,doc,manifest,bound=false) {
    const run = runs.get(doc);
    if (bound && (!run?.selection || run.pending))
        throw new Error('No complete Console recording for this binding. Replay needs one saved library and a completed Run within the recording limits.');
    if (!run || bound !== !!run.selection || run.version !== doc.version || run.manifest !== manifest)
        throw new Error('No completed run for this revision. Use Run Give on the saved application first.');
    if (run.invalid) throw new Error('Incomplete or mismatched recording. Run Give again on the saved source.');
    await run.selection?.check();
    // Obtain the precise main identifier from the language service, never a
    // match in a comment, nested declaration or string.
    const symbols = await api.commands.executeCommand('vscode.executeDocumentSymbolProvider',doc.uri);
    await run.selection?.check();
    if (runs.get(doc) !== run || run.version !== doc.version)
        throw new Error('Run history changed during replay setup. Run the saved application again.');
    const mains = symbols?.filter(s=>s.name === 'main' && s.kind === api.SymbolKind.Function);
    const start = mains?.length === 1 && mains[0].selectionRange?.start;
    if (!start || doc.lineAt(start.line).text.slice(start.character,start.character+4) !== 'main')
        throw new Error('No unambiguous main location for this recording. Check the language service.');
    const events = run.events.map(e=>e.slot ? e : Object.freeze({...e,function:'main',iteration:-1,slot:0,
        phase:'observed',line:start.line+1,column:start.character+1,...(bound ? {document:0,sites:Object.freeze([])} : {})}));
    const trace = Object.freeze({application:true,bound,consoleApp:run.consoleApp,omitted:run.omitted,
        events:Object.freeze(events),failure:null,truncated:!!run.capped,recorded:run.recorded,
        unmapped:run.unmapped,issue:run.failed?'Application failed':undefined});
    snapshots.set(trace,run);
    return trace;
}

// Recheck when a queued DAP session attaches. A new Run or manifest
// invalidation can supersede this recording without changing doc.version.
function current(doc, trace) {
    const run = snapshots.get(trace);
    return run && run === runs.get(doc) && run.version === doc.version && !doc.isDirty &&
        (!run.selection || run.selection.current());
}

function matches(trace,linked) {
    return !!trace.bound === !!linked && replaySelections.get(trace) === linked;
}

module.exports = {bytes, capture, snapshot, current, forget, beginConsole, completeInput, inputSnapshot, session, matches};
