// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const path = require('node:path');
const application = require('./giveApplication');
const {buildIssue} = require('./linkedLocations');
const { createHash, randomUUID } = require('node:crypto');

const failures = new Set(['Overflow','DivisionByZero','Bounds','Contract','InvalidValue']);

function isScalar(value) {
    return value <= 0x10ffff && (value < 0xd800 || value > 0xdfff);
}

function validFields(e) {
    if (e.fields == null) return true;
    const count = /^([1-9]\d{0,2}) fields$/.exec(e.value);
    return e.phase === 'value' && count && +count[1] <= 256 && Array.isArray(e.fields) &&
        e.fields.length === Math.min(8, +count[1]) && e.fields.every(field =>
            typeof field === 'string' && field.length <= 32 &&
            (/^(?:(?:int|long|short|sbyte) -?\d+|(?:uint|ulong|ushort|byte) \d+|bit [01]|bool (?:true|false)|\d+ (?:bytes|UTF-16 units|lines)|unavailable)$/.test(field) ||
             /^char U\+[0-9A-F]{4,6}$/.test(field) && isScalar(parseInt(field.slice(7),16))));
}

// Older recordings can contain literal control characters or an oversized
// record summary. Never insert these verbatim in a DAP label or stop reason.
const unsafe = /[\p{Cc}\p{Cf}\p{Cs}\p{Zl}\p{Zp}]/u;
function displayValue(e) {
    const value = e?.value;
    if (typeof value !== 'string') return null;
    if (value.length > 120) {
        if (e.operation !== 'PublishRecord' || e.phase !== 'value' || value.length > 213 ||
            !/^[A-Za-z_]\w{0,199} \([1-9]\d{0,2} fields\)$/.test(value)) return null;
        return value.slice(0,80) + '…' + value.slice(-39);
    }
    if (e.phase === 'skipped') return '';
    if (e.operation === 'Lines') {
        if (e.phase === 'fault') return failures.has(value) ? value : null;
        // Older recordings have only a count (including "1 lines").
        const parts = /^(0|[1-9]\d{0,4}) (lines?)(?: · (0|[1-9]\d{0,6}) encoded bytes)?$/.exec(value);
        if (!parts || +parts[1] > 65536) return null;
        const count = +parts[1];
        if (parts[3] === undefined) return parts[2] === 'lines' ? value : null;
        const size = +parts[3];
        if (parts[2] !== (count === 1 ? 'line' : 'lines') || size > 1048576 ||
            size < count * 4 || (count === 0 && size !== 0)) return null;
    }
    if (e.operation === 'Bytes') {
        if (e.phase === 'fault') return failures.has(value) ? value : null;
        // A length-only summary is valid on older recorders. A prefix, if
        // present, must describe precisely the first min(16, length) bytes.
        const parts = /^(0|[1-9]\d{0,9}) bytes(?: · hex ([0-9A-F]{2,32})(…)?)?$/.exec(value);
        if (!parts || (parts[2] && (parts[2].length !== 2 * Math.min(16, +parts[1]) ||
            !!parts[3] !== (+parts[1] > 16)))) return null;
    }
    return unsafe.test(value) ? value.length + ' UTF-16 units (unsafe text hidden)' : value;
}

function compilerFields(e) {
    if (!['FoldConstant','BuildConstant'].includes(e.evaluator) ||
        !['evaluation','frozen result','literal cache','previously frozen','initializer anchor','diagnostic'].includes(e.origin) ||
        typeof e.initializer !== 'string' || !e.initializer || e.initializer.length > 200 || unsafe.test(e.initializer) ||
        (e.operands != null && (typeof e.operands !== 'string' || !/^-?\d{1,40}, -?\d{1,40}$/.test(e.operands))))
        throw new Error('Invalid compiler evaluation metadata.');
    return {initializer:e.initializer, evaluator:e.evaluator, origin:e.origin, operands:e.operands};
}

function validPosition(doc, {line,column}) {
    if (!Number.isInteger(line) || line < 1 || line > doc.lineCount || !Number.isInteger(column) || column < 1)
        return false;
    const text = doc.lineAt(line - 1).text;
    return column <= text.length + 1 && !/[\uDC00-\uDFFF]/.test(text[column - 1] ?? '');
}

// Activation ids count admissions. Settlements can be deferred, reordered
// or absent from a capped recording, so never rebuild a stack from event order.
function activationOwners(trace, events) {
    const {activations:rows, eventActivations:ids, activationTruncated:capped} = trace;
    function invalid() { throw new Error('Invalid scalar activation metadata.'); }
    if (!Array.isArray(rows) || !rows.length || rows.length > 4096 ||
        !Array.isArray(ids) || ids.length !== events.length ||
        typeof capped !== 'boolean' || (capped && (!trace.truncated || rows.length !== 4096))) invalid();

    const calls = new Map(), owners = [];
    for (const row of rows) {
        const id = owners.length + 1;
        if (!row || typeof row.method !== 'string' || !row.method || row.method.length > 200 ||
            unsafe.test(row.method)) invalid();
        const {method,parent,slot,iteration} = row;
        if (id === 1) {
            if (method !== 'main' || parent !== null || slot !== null || iteration !== null) invalid();
        } else {
            if (!Number.isInteger(parent) || parent < 1 || parent >= id ||
                !Number.isInteger(slot) || slot < 1 || slot > 256) invalid();
            const key = parent + ':' + slot;
            const call = calls.get(key) ?? {method, next:0};
            if (method !== call.method || iteration !== call.next) invalid();
            call.next++;
            calls.set(key,call);
        }
        owners.push(Object.freeze({id,method,parent:owners[parent-1],slot,iteration}));
    }
    const seen = new Set();
    const result = events.map((event,i) => {
        const id = ids[i];
        if (!Number.isInteger(id) || id < 1 || id > owners.length) invalid();
        const owner = owners[id-1];
        if (owner.method !== event.function || (owner.iteration ?? -1) !== event.iteration) invalid();
        const key = id + ':' + event.slot;
        if (seen.has(key)) invalid();
        seen.add(key);
        const call = calls.get(key);
        if (call && (event.phase === 'skipped' ||
            /^(?:Iterate(?:Bytes|Text)?|Fold(?:Bytes)?)\.(.+)$/u.exec(event.operation)?.[1] !== call.method)) invalid();
        return owner;
    });
    if (!trace.truncated && ([...calls.keys()].some(k => !seen.has(k)) || new Set(ids).size !== rows.length))
        invalid();
    return Object.freeze(result);
}

function snapshot(doc, trace, linked) {
    const build = trace?.schema === 'give.linked-build.v1';
    const runtime = trace?.schema === 'give.linked-trace.v1' || trace?.schema === 'give.linked-trace.v2';
    const bound = trace?.application === true && trace.bound === true;
    if (!!linked !== (build || runtime || bound) ||
        !!linked?.build !== build || (linked && build !== (trace.stage === 'compiler')))
        throw new Error('A linked recording requires its original library selection.');
    const annotated = trace && ['activations','eventActivations','activationTruncated'].some(k => Object.hasOwn(trace,k));
    if (annotated && (trace.application || trace.stage === 'compiler'))
        throw new Error('Expected scalar execution for activation metadata.');
    if (trace?.application) {
        if (!application.matches(trace,linked) || !application.current(doc,trace)) throw new Error('The saved run has changed. Select the latest run.');
        return trace;
    }
    const compiler = trace?.stage === 'compiler';
    let issue;
    if (build) {
        // The live selection matched both raw files and both decoded texts.
        // The diagnostic can name either file or have no usable range.
        if (trace.diagnostic) issue = buildIssue(trace.diagnostic);
    } else if (compiler) {
        if (trace.sourceSha256 !== createHash('sha256').update(doc.getText()).digest('hex'))
            throw new Error('Compiler recording belongs to different source. Save and retry.');
        const d = trace.diagnostic;
        if (trace.success !== (d === null) || (d !== null && (!d || typeof d.code !== 'string' ||
            !/^[A-Z]{2,4}\d{3,5}$/.test(d.code) || !validPosition(doc,d))))
            throw new Error('Invalid compiler diagnostic.');
        if (d) issue = d.code + ' at ' + d.line + ':' + d.column;
    }
    if (!Array.isArray(trace?.events) || !trace.events.length || trace.events.length > 4096 ||
        typeof trace.truncated !== 'boolean' || (!compiler && !(trace.failure === null || failures.has(trace.failure))))
        throw new Error('Expected a scalar recording of 1–4096 events.');
    const events = [];
    for (const e of trace.events) {
        const value = displayValue(e);
        if (!e || typeof e.function !== 'string' || !e.function || typeof e.operation !== 'string' ||
            !e.operation || value === null || !['value','fault','skipped'].includes(e.phase) ||
            e.function.length > 200 || e.operation.length > 210 || unsafe.test(e.function) ||
            unsafe.test(e.operation) || !validFields(e) ||
            (e.handledBy != null && (e.phase !== 'fault' || !failures.has(e.value) ||
                !['Recover','Attempt'].includes(e.handledBy))) ||
            (e.caught != null && (e.phase === 'skipped' || !failures.has(e.caught) ||
                !['Recover','RecoverRecord','RecordError','FailureCode','ValueOrDefault'].includes(e.operation))) ||
            (e.proven !== undefined && typeof e.proven !== 'boolean') ||
            !Number.isInteger(e.slot) || e.slot > 256 ||
            (compiler && ['Freeze','Diagnostic'].includes(e.operation) ? e.slot !== 0 : e.slot < 1) ||
            !Number.isInteger(e.iteration) || e.iteration < -1 || e.iteration >= 2147483647 ||
            (!linked && !validPosition(doc,e)))
            throw new Error('Invalid scalar event or source position.');
        // A standalone build reports the initializer's coordinates for a
        // synthetic slot. Keep that context out of frames and breakpoints.
        const anchor = compiler && !linked && e.origin === 'initializer anchor';
        // Copy only bounded wire fields before yielding to the debug host.
        // Breakpoint locations and earlier values must stay fixed on rewind.
        events.push(Object.freeze({
            ...(compiler ? compilerFields(e) : {}),
            function:e.function, iteration:e.iteration, slot:e.slot, operation:e.operation,
            phase:linked && e.propagated ? 'propagated' : e.phase, value, proven:e.proven,
            ...(anchor ? {document:-1,line:0,column:0,initializerSite:Object.freeze({line:e.line,column:e.column})} :
                {line:e.line,column:e.column}),
            ...(linked ? {document:e.document, endLine:e.endLine, endColumn:e.endColumn, sites:e.sites} : {}),
            ...(build ? {initializerSite:e.initializerSite} : {}),
            handledBy:e.handledBy, caught:e.caught, fields:e.fields && Object.freeze([...e.fields])
        }));
    }
    return Object.freeze({events:Object.freeze(events), truncated:trace.truncated, compiler, issue,
        ...(annotated ? {owners:activationOwners(trace, events), activationTruncated:trace.activationTruncated} : {}),
        ...(build ? {build:{source:trace.sourceSha256,library:trace.librarySha256,module:trace.moduleSha256}} :
            linked ? {linked:{entry:trace.entry, input:trace.input, output:trace.output,
                module:trace.moduleSha256, source:trace.sourceSha256, library:trace.librarySha256,
                plan:trace.planSha256}} : {}),
        failure:compiler ? null : trace.failure});
}

function replayName(trace) {
    if (trace.inputRun) return 'Give last run · ' + trace.inputRun.entry;
    if (trace.linked) return 'Give linked replay · ' + trace.linked.entry;
    return trace.application ? 'Give last run' : trace.compiler ? 'Give compiler replay' : 'Give scalar replay';
}

// Only a capture from the saved-project command can create a replay. Debug
// configurations carry neither the input nor executable paths nor the trace.
function register(api, context) {
    const pending = new Map(), active = new Map();
    context.subscriptions.push(api.debug.registerDebugAdapterDescriptorFactory('give-replay', {
        createDebugAdapterDescriptor(session) {
            const id = session.configuration.capture;
            const capture = pending.get(id);
            pending.delete(id);
            if (!capture || capture.doc.isClosed || capture.doc.isDirty || capture.doc.version !== capture.version ||
                !api.workspace.isTrusted ||
                (capture.linked && (!capture.linked.current() || !session.id || active.has(session.id) ||
                    session.configuration.request !== 'launch' || session.configuration.type !== 'give-replay')) ||
                (capture.trace.application && !application.current(capture.doc,capture.trace)))
                throw new Error(capture?.trace.inputRun ? 'Use Run With Input on the saved caller before replaying.' :
                    capture?.trace.application ? 'Use Run Give on the saved revision before replaying.' :
                    capture?.trace.compiler ? 'Choose Give: Replay Compiler Evaluation to make a new recording.' :
                    'Choose Give: Replay Scalar Trace to make a new recording.');
            const adapter = new Replay(api, capture.doc, capture.trace, capture.linked);
            if (capture.linked) {
                adapter.capture = id;
                capture.linked.attach(() => { active.delete(session.id); adapter.finish(); });
                active.set(session.id,adapter);
            }
            return new api.DebugAdapterInlineImplementation(adapter);
        }
    }));
    const start = async (doc, trace, linked) => {
        const capture = randomUUID();
        const checked = snapshot(doc, trace, linked);
        pending.set(capture, {doc, trace:checked, version:doc.version, linked});
        try {
            const ok = await api.debug.startDebugging(api.workspace.getWorkspaceFolder(doc.uri),
                {type:'give-replay', request:'launch', name:replayName(checked), capture});
            return linked ? ok && !pending.has(capture) && linked.current() : ok;
        } finally {
            pending.delete(capture);
        }
    };
    start.showSite = () => {
        const session = api.debug.activeDebugSession;
        const adapter = active.get(session?.id);
        if (!adapter || adapter.capture !== session.configuration.capture || adapter.index < 0)
            throw new Error('Select an active linked Give replay first.');
        const generation = adapter.generation;
        return adapter.linked.show(adapter.trace.events[adapter.index].sites, () =>
            !adapter.done && generation === adapter.generation && api.debug.activeDebugSession?.id === session.id);
    };
    return start;
}

function shortName(name) {
    if (name.length <= 44) return name;
    return name.slice(0,28).replace(/[\uD800-\uDBFF]$/, '') + '…' +
        name.slice(-15).replace(/^[\uDC00-\uDFFF]/, '');
}

function label(event) {
    if (event.load) return shortName(event.function) + ' #' + event.slot +
        ' Load frozen constant · ' + shortName(event.operation.slice(5));
    const iteration = event.iteration < 0 ? '' : '[' + event.iteration + ']';
    const middle = event.slot === 0 ? ' · ' : iteration + ' #' + event.slot + ' ';
    // Reserve room for a visit prefix plus the maximum iteration and slot.
    if (event.function.length + event.operation.length <= 88)
        return event.function + middle + event.operation;
    return shortName(event.function) + middle + shortName(event.operation);
}

// Only explicit guard skips and dependency faults explain non-executable
// sites. An absent event alone says nothing about which guard or input won.
function executable(event) {
    return event.phase !== 'skipped' && event.phase !== 'propagated';
}

// Iteration numbers restart at a second Fold call and legacy application recordings
// have no iteration counter. Count executions of the same recorded operation,
// never infer a caller or loop depth. Links point strictly into the past.
function indexVisits(events) {
    const last = new Map();
    const visits = [];
    for (const [i,e] of events.entries()) {
        if (!e.slot || !executable(e) || e.document === -1) continue;
        const key = JSON.stringify([e.function,e.sites ? e.document : e.slot,e.operation,
            e.line,e.column,e.endLine,e.endColumn]);
        const previous = last.get(key);
        if (previous !== undefined) {
            visits[previous] ??= {number:1};
            visits[i] = {number:visits[previous].number+1,previous};
        }
        last.set(key,i);
    }
    return visits;
}

// Retained v2 validates at most 4096 admissions, parents before children.
// Settlement order can differ. Join only mapped call sites, so a gap ends
// the visible chain even when a grandparent has an exact source location.
function indexCallers(events) {
    const sites=new Map(), owners=[], links=[];
    for (const e of events) {
        if (!e.owner || e.document === -1) continue;
        owners[e.owner.id]=e.owner;
        sites.set(e.owner.id + ':' + e.slot,e);
    }
    for (const owner of owners) {
        const parent=owner?.parent?.id;
        if (!parent || parent>=owner.id) continue;
        const site=sites.get(parent + ':' + owner.slot);
        if (!site) continue;
        // Store ids, never nested frame objects. jump[k] moves 2^k levels
        // toward the root so a page seek needs at most 12 hops.
        const jump=[parent];
        for (let k=0;;k++) {
            const ancestor=links[jump[k]]?.jump[k];
            if (!ancestor) break;
            jump.push(ancestor);
        }
        links[owner.id]={site,jump,depth:1+(links[parent]?.depth??0)};
    }
    return links;
}

function observation(item) {
    // An application observation already has its phase as the entire value.
    return (item.phase === 'value' || item.phase === item.value ? '' : item.phase + ' ') + item.value +
        (item.handledBy ? ' · handled by ' + item.handledBy : '') +
        (item.caught ? ' · caught ' + item.caught : '');
}

function explanation(trace, event) {
    if (event.phase === 'skipped') return 'Skipped because a guard did not select this operation.';
    if (event.phase === 'propagated') return 'A dependency fault propagated to this operation.';
    if (event.phase !== 'fault') return '';
    if (trace.application) return 'This operation raised a fault. The recording omits error details.';
    if (event.handledBy) return 'Failure handled by ' + event.handledBy + '.';
    if (trace.compiler) return 'Fault during compiler evaluation of ' + shortName(event.initializer) + '.';
    return 'Failure observed here. Earlier events may show its origin.';
}

class Replay {
    constructor(api, doc, trace, linked) {
        this.linked = linked;
        this.generation = 0;
        this.trace = trace;
        this.visits = indexVisits(trace.events);
        // 1 and 2 are the existing scopes, i + 3 addresses record fields.
        // Use a separate reference per stop so an old request after a rewind
        // cannot return another operation's history.
        this.earlierBase = trace.events.length + 3;
        // Only a complete suffix can identify where an escaping failure
        // propagated. The final visible event of a prefix may be unrelated.
        this.escapeStart = trace.events.length;
        if (!trace.truncated && trace.failure !== null) {
            while (this.escapeStart > 0) {
                const tail = trace.events[this.escapeStart - 1];
                if (!['fault','propagated'].includes(tail.phase) || tail.handledBy) break;
                this.escapeStart--;
            }
        }
        this.sources = linked ? linked.paths() : [{name:path.basename(doc.uri.fsPath), path:doc.uri.fsPath}];
        const version = doc.version;
        this.current = () => (!linked || linked.current()) && api.workspace.isTrusted && !doc.isClosed && !doc.isDirty &&
            doc.version === version && (!trace.application || application.current(doc, trace));
        // The same site may be skipped on one visit and executed on another.
        // Only executed visits verify breakpoints, in either direction.
        this.locations = this.sources.map(() => new Map());
        this.breakpoints = this.sources.map(() => new Set());
        this.callers = trace.application ? indexCallers(trace.events) : [];
        for (const e of trace.events) {
            if ((trace.application && !e.slot) || e.document === -1) continue;
            const locations = this.locations[e.document ?? 0];
            for (const key of [e.line, e.line + ':' + e.column]) {
                if (executable(e) || !locations.has(key)) locations.set(key, e);
            }
        }
        this.index = -1;
        this.seq = 0;
        this.messages = new api.EventEmitter();
        this.onDidSendMessage = this.messages.event;
        // A recorded location always refers to the original source revision.
        this.listeners = [
            api.workspace.onDidChangeTextDocument(e => {
                if (e.document === doc && e.contentChanges.length) this.finish();
            }),
            api.workspace.onDidCloseTextDocument(d => { if (d === doc) this.finish(); })
        ];
    }

    event(event, body = {}) {
        this.messages.fire({type:'event', seq:++this.seq, event, body});
    }

    finish() {
        if (this.done) return;
        this.done = true;
        this.trace = null;
        this.visits = null;
        this.current = null;
        this.locations = this.breakpoints = null;
        this.linked?.dispose();
        this.callers = null;
        for (const listener of this.listeners) listener.dispose();
        this.event('terminated');
    }

    dispose() {
        this.finish();
        this.messages.dispose();
    }

    site(event) {
        if (event.document === -1) return this.trace.inputRun ? 'Unmapped runtime operation' : 'Unmapped compiler operation';
        const source = this.sources[event.document ?? 0];
        const name = unsafe.test(source.name) ? 'Source' : shortName(source.name);
        return name + ':' + event.line + ':' + event.column;
    }

    missing(event) {
        if (event) return explanation(this.trace, event) + ' ' + label(event) + ' at ' + this.site(event);
        if (this.trace.truncated) return 'No matching operation in the recorded prefix. Later events were omitted.';
        if (this.trace.compiler) return 'No compiler evaluation recorded here. Use scalar replay for runtime operations.';
        if (this.trace.unmapped) return 'No matching source location. Some recorded operations have no source mapping.';
        return 'No operation was recorded here. An unused producer may never have been demanded.';
    }

    owner(i) {
        return this.trace.owners?.[i] ?? this.trace.events[i].owner;
    }

    stop(reason) {
        this.generation++;
        const { events, truncated, failure } = this.trace;
        const event = events[this.index];
        const last = this.index === events.length - 1;
        if (event.phase === 'fault' && !event.handledBy) reason = 'exception';
        const visit = this.visits[this.index];
        const description = (this.trace.application ? 'Last run · ' : this.trace.compiler ? 'Compiler ' : 'Replay ') + (this.index + 1) + '/' + events.length +
            (truncated ? ' · truncated' : '') + ' · ' + event.phase +
            (visit ? ' · visit ' + visit.number : '') +
            (this.owner(this.index) ? ' · activation ' + this.owner(this.index).id : '') +
            (event.handledBy ? ' handled by ' + event.handledBy : '') +
            (event.caught ? ' · caught ' + event.caught : '') +
            (!executable(event) ? ' · ' + explanation(this.trace, event) : '');
        this.event('stopped', {reason, threadId:1, allThreadsStopped:true, description,
            text:last && failure && !truncated ? failure :
                event.phase === 'fault' && !event.handledBy ? event.value : description});
    }

    move(command) {
        const direction = ['reverseContinue','stepBack'].includes(command) ? -1 : 1;
        const seeking = ['continue','reverseContinue'].includes(command);
        const { events } = this.trace;
        do {
            if (this.index + direction >= events.length) return this.finish();
            if (this.index + direction < 0) break;
            this.index += direction;
            const e = events[this.index];
            const points = this.breakpoints[e.document ?? 0];
            if (points && executable(e) && (!this.trace.application || e.slot) &&
                (points.has(e.line) || points.has(e.line + ':' + e.column))) return this.stop('breakpoint');
            if (e.phase === 'fault' && !e.handledBy) break;
        } while (seeking && this.index > 0 && this.index < events.length - 1);
        this.stop('step');
    }

    variables(reference) {
        const { events, truncated, failure } = this.trace;
        const e = events[this.index];
        const variable = (name, value, i) =>
            ({name, value:String(value), variablesReference:events[i]?.fields ? i + 3 : 0,
                presentationHint:{attributes:['readOnly']}});
        const visit = this.visits[this.index];
        if (reference === this.earlierBase + this.index) {
            const rows = [];
            for (let i=visit?.previous; i!==undefined && rows.length<64; i=this.visits[i].previous) {
                const item = events[i];
                const name = 'Visit ' + this.visits[i].number + ' · event ' + (i+1) +
                    (item.iteration < 0 ? '' : ' · iteration ' + item.iteration) +
                    (this.owner(i) ? ' · activation ' + this.owner(i).id : '');
                // Older summaries remain readable. Only recent records permit expansion.
                rows.push(variable(name, observation(item), i > this.index-64 ? i : undefined));
            }
            return rows;
        }
        if (Number.isInteger(reference) && reference >= 3) {
            const i = reference - 3;
            if (i > this.index || i <= this.index - 64 || !events[i]?.fields) return [];
            const item = events[i];
            const fields = item.fields.map((field, index) => variable('[' + index + ']', field));
            const hidden = parseInt(item.value, 10) - fields.length;
            if (hidden) fields.push(variable('Omitted', hidden + ' more fields'));
            return fields;
        }
        if (reference === 1) {
            const info = [variable('Operation', label(e)), variable('Phase', e.phase),
                ...(this.trace.inputRun ? [] : [variable('Value', e.value, this.index)]),
                variable('Event', (this.index + 1) + '/' + events.length + (truncated ? ' (truncated)' : ''))];
            info.push(variable('Source', this.site(e)));
            if (this.trace.linked) {
                const {entry,input,output,module,plan,source,library} = this.trace.linked;
                info.push(variable('Entry',entry), variable('Input',input));
                for (const [i,site] of e.sites.slice(0,-1).entries())
                    info.push(variable('Lexical site ' + (i+1), this.site(site)));
                if (this.index === events.length-1 && output !== null) info.push(variable('Result',output));
                if (module) info.push(variable('Module SHA-256', module));
                else info.push(variable('Caller SHA-256', source), variable('Library SHA-256', library));
                info.push(variable('Plan SHA-256', plan));
            }
            if (visit) info.push(variable('Recorded visit', visit.number));
            const owner = this.owner(this.index);
            if (owner) {
                info.push(variable('Activation', owner.id));
                if (owner.parent) {
                    info.push(variable('Caller activation', owner.parent.id), variable('Caller slot', owner.slot),
                        variable('Caller', shortName(owner.parent.method) +
                            (owner.parent.iteration === null ? '' : '[' + owner.parent.iteration + ']')));
                }
                if (this.trace.activationTruncated) info.push(variable('Activation limit', 'Recorded prefix only'));
            }
            const reason = explanation(this.trace, e);
            if (reason) info.push(variable('Reason', reason));
            if (this.trace.application) {
                if (this.trace.inputRun) {
                    const {entry,result,failure,packageSha256} = this.trace.inputRun;
                    info.push(variable('Stage', 'Saved package execution'),variable('Entry',entry),
                        variable(failure ? 'Final failure' : 'Final result',failure ?? result),
                        variable('Settlement',e.settlement+'/'+this.trace.settlements),
                        variable('Package SHA-256',packageSha256));
                    if (this.trace.skipped) info.push(variable('Skipped slots',this.trace.skipped));
                } else info.push(variable('Stage', this.trace.consoleApp ? 'Console process' : 'Application process'));
                if (e.slot) {
                    info.push(variable('Location',e.document === -1 ? 'No verified source location' :
                        'Recorded operation · settlement order'));
                    if (e.load) info.push(variable('Load', 'Frozen constant at its use'));
                    if (e.phase === 'propagated') info.push(variable('Fault', 'From a dependency'));
                } else {
                    info.push(variable('Location', 'main declaration · process observation'),
                        variable('Stdin submitted', application.bytes(e.inputBytes)),
                        variable('Stdout received', application.bytes(e.outputBytes)));
                }
                if (this.trace.unmapped) info.push(variable('Unmapped slots',this.trace.unmapped));
                if (this.trace.issue) info.push(variable('Outcome',this.trace.issue));
                if (e.operation === 'Process exit' && events[this.index - 1]?.operation === 'Result')
                    info.push(variable('Result',events[this.index - 1].value));
                if (this.trace.omitted) info.push(variable('Omitted events',this.trace.omitted));
            }
            if (this.trace.compiler) {
                info.push(variable('Stage', 'Compiler evaluation'), variable('Initializer', e.initializer),
                    variable('Evaluator', e.evaluator), variable('Origin', e.origin));
                if (e.initializerSite) info.push(variable('Initializer site', this.site(e.initializerSite)));
                if (this.trace.build) {
                    const {source,library,module} = this.trace.build;
                    info.push(variable('Build outcome', this.trace.issue ? 'Failed' : 'Succeeded'),
                        variable('Caller SHA-256', source),
                        variable(module ? 'Module SHA-256' : 'Library SHA-256', module ?? library));
                }
                if (e.operands) info.push(variable('Operands', e.operands));
                if (e.operands && e.operation === 'Mul')
                    info.push(variable('Calculation', e.operands.replace(', ', ' × ') + ' → ' + e.value));
                if (this.trace.issue) info.push(variable('Build diagnostic', this.trace.issue));
            }
            if (!this.trace.application && !this.trace.compiler) info.push(variable('Stage', 'Scalar execution'));
            // Runtime recordings identify plan literals without declaration names.
            if (!this.trace.compiler && e.phase === 'value' && ['Const','Bytes','Text','Lines'].includes(e.operation))
                info.push(variable('Storage', 'Plan constant'));
            if (e.handledBy) info.push(variable('Handled by', e.handledBy));
            if (e.caught) info.push(variable('Caught', e.caught));
            if (this.index >= this.escapeStart) info.push(variable('Escaping failure', failure));
            if (e.proven === true) info.push(variable('Check', 'Proven safe'));
            if (this.index === events.length - 1 && failure !== null) info.push(variable('Run failed', failure));
            return info;
        }
        if (reference !== 2) return [];
        // Label each observation with its ordinal. Repeated calls can reuse
        // a step's slot and iteration, so they cannot be treated as one local.
        const recent = [];
        for (let i = this.index; i >= 0 && recent.length < 64; i--) {
            const item = events[i];
            recent.push(variable((i + 1) + ' · ' + label(item), observation(item), i));
        }
        return recent;
    }

    handleMessage(request) {
        if (request.type !== 'request') return;
        if (!this.linked || this.done) return this.respond(request);
        // Serialize linked requests across the async disk checks. A stop,
        // detach or file notification can still retire this adapter at once.
        const next = async () => {
            if (!this.done && !['disconnect','terminate'].includes(request.command)) {
                try { await this.linked.check(); }
                catch { this.finish(); }
            }
            return this.respond(request);
        };
        this.queue = (this.queue ?? Promise.resolve()).then(next,next);
        return this.queue;
    }

    respond(request) {
        const args = request.arguments || {};
        const reply = (body = {}, message) => this.messages.fire({type:'response', seq:++this.seq,
            request_seq:request.seq, command:request.command, success:!message, body, ...(message && {message})});
        const fail = message => reply({}, message);
        if (request.command === 'disconnect' || request.command === 'terminate') {
            reply();
            return this.finish();
        }
        // VS Code can detach its breakpoint list after the trace terminates.
        if (this.done && request.command === 'setBreakpoints' && !args.breakpoints?.length)
            return reply({breakpoints:[]});
        if (this.done) return fail('Replay has ended.');
        // Manifest invalidation and replacement runs can retire a recording
        // while the source is unchanged and no document listener fires.
        if (!this.current()) {
            fail('Replay is stale. Start a new recording from the saved source.');
            return this.finish();
        }
        if (args.threadId != null && args.threadId !== 1) return fail('Unknown thread.');
        switch (request.command) {
        case 'initialize':
            this.linesOffset = args.linesStartAt1 === false ? 1 : 0;
            this.columnsOffset = args.columnsStartAt1 === false ? 1 : 0;
            return reply({supportsConfigurationDoneRequest:true, supportsStepBack:true, supportsTerminateRequest:true});
        case 'launch':
            if (this.launched) return fail('Already launched.');
            if (this.linked && args.capture !== this.capture) {
                fail('The linked recording belongs to another session.');
                return this.finish();
            }
            this.launched = true;
            reply();
            this.event('initialized');
            return;
        case 'setBreakpoints': {
            if (args.breakpoints != null && (!Array.isArray(args.breakpoints) ||
                args.breakpoints.some(bp => !Number.isInteger(bp?.line)))) return fail('Expected line breakpoints.');
            const id = this.sources.findIndex(src => src.path === args.source?.path);
            const here = id >= 0 && (!this.linked || (args.source.sourceReference ?? 0) === 0);
            if (here) this.breakpoints[id].clear();
            const breakpoints = (args.breakpoints ?? []).map(bp => {
                if (this.trace.application && !this.trace.recorded)
                    return {verified:false,message:'Process I/O has no statement breakpoints. Use Step and Step Back.'};
                const line = bp.line + this.linesOffset;
                // VS Code uses the first column for a gutter breakpoint.
                const column = bp.column == null ? 1 : bp.column + this.columnsOffset;
                const key = column === 1 ? line : line + ':' + column;
                if (!here || !Number.isInteger(column) || bp.condition || bp.hitCondition || bp.logMessage)
                    return {verified:false, message:'Choose a location in the recorded source and an unconditional breakpoint.'};
                const event = this.locations[id].get(key);
                if (!event || !executable(event))
                    return {verified:false, message:this.missing(event)};
                this.breakpoints[id].add(key);
                return column === 1 ? {verified:true, line:bp.line} : {verified:true, line:bp.line, column:bp.column};
            });
            return reply({breakpoints});
        }
        case 'setExceptionBreakpoints': return reply({breakpoints:[]});
        case 'configurationDone':
            if (!this.launched || this.index !== -1) return fail('Unexpected configurationDone.');
            reply();
            this.index = 0;
            this.event('output', {category:'console', output:
                (this.trace.inputRun ? 'Offline Give run · ' + this.trace.inputRun.entry + ' · ' +
                    (this.trace.inputRun.failure ?? this.trace.inputRun.result) + ' · ' :
                    this.trace.recorded ? 'Offline Give run · process I/O and separate operation order · ' :
                    this.trace.application ? 'Offline Give run · process I/O only · ' :
                    this.trace.compiler ? 'Offline Give compiler replay · main was not run · ' : 'Offline Give replay · ') + this.trace.events.length +
                ' recorded events' + (this.trace.issue ? ' · ' + this.trace.issue : '') + (this.trace.truncated ? ' (truncated prefix)' : '') + '\n'});
            return this.stop('entry');
        case 'threads': return reply({threads:[{id:1, name:replayName(this.trace)}]});
        }
        if (this.index < 0) return fail('Replay has not started.');
        switch (request.command) {
        case 'stackTrace': {
            const e = this.trace.events[this.index];
            const visit = this.visits[this.index];
            const frame = (id,name,site) => {
                if (site.document === -1) return {id,name,line:0,column:0};
                return {id,name,source:this.sources[site.document ?? 0],
                    line:site.line-this.linesOffset,column:site.column-this.columnsOffset,
                    ...(site.endLine ? {endLine:site.endLine-this.linesOffset,endColumn:site.endColumn-this.columnsOffset} : {})};
            };
            const start=args.startFrame ?? 0, levels=args.levels ?? 0;
            if (!Number.isSafeInteger(start) || start<0 || !Number.isSafeInteger(levels) || levels<0)
                return fail('Expected a nonnegative frame range.');
            let link=e.document === -1 ? undefined : this.callers[e.owner?.id];
            const totalFrames=1+(link?.depth??0);
            const frames=[];
            if (start>=totalFrames) return reply({totalFrames,stackFrames:frames});
            if (start===0) frames.push(frame(1,(visit ? 'Visit ' + visit.number + ' · ' : '') + label(e),e));
            // Only recorded admissions have caller frames. Skip directly to the requested page.
            const first=Math.max(1,start);
            for (let skip=first-1,k=0;skip;skip>>=1,k++)
                if (skip&1) link=this.callers[link.jump[k]];
            for (let i=first;link && (!levels || frames.length<levels);i++) {
                const caller=link.site;
                frames.push(frame(i+1,'Admitted by activation ' + caller.owner.id + ' · ' + label(caller),caller));
                link=this.callers[link.jump[0]];
            }
            return reply({totalFrames,stackFrames:frames});
        }
        case 'scopes': return reply({scopes:args.frameId>1 ? [] : [
            {name:'Recorded event', variablesReference:1, expensive:false},
            {name:'Recent observations (up to 64)', variablesReference:2, expensive:false},
            ...(this.visits[this.index]?.previous === undefined ? [] : [
                {name:'Earlier visits to this operation (up to 64)', variablesReference:this.earlierBase+this.index, expensive:false}
            ])
        ]});
        case 'variables': {
            const values = this.variables(args.variablesReference);
            const start = args.start || 0;
            return reply({variables:values.slice(start, args.count ? start + args.count : undefined)});
        }
        case 'stepBack': case 'reverseContinue': case 'next': case 'stepIn': case 'stepOut': case 'continue':
            reply(request.command === 'continue' ? {allThreadsContinued:true} : {});
            return this.move(request.command);
        default: return fail('Unsupported replay request.');
        }
    }
}

module.exports = { register };
