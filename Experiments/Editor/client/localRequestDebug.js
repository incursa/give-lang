// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// One pre-authorized local request. The extension owns consent,
// launch identity and the transport. No DAP request can release a provider.
const path = require('node:path');
const qualified = /^[A-Za-z_][A-Za-z0-9_.]{0,209}$/;
const variable = (name, value) => ({name, value, variablesReference:0});
const site = e => '#' + e.occurrence + ' ' + e.provider + ' · slot ' + e.slot;
const phases = ['admitted','started','pending','settled','failed','canceled'];
const terminal = ['completed','failed','canceled'];

// The caller ticket is an opaque decimal string, including above 2^53.
// Authorization and source validation belong to this exact session.
function identity({entry, requestId, canPublish, maxProviders, localTable = false}) {
    if (typeof entry !== 'string' || !qualified.test(entry) ||
        typeof requestId !== 'string' || !/^[1-9][0-9]{0,18}$/.test(requestId) ||
        (requestId.length === 19 && requestId > '9223372036854775807') ||
        typeof canPublish !== 'boolean' || typeof localTable !== 'boolean' || (localTable && canPublish) ||
        !Number.isInteger(maxProviders) ||
        maxProviders < 1 || maxProviders > 4096) throw new Error('Invalid local request identity.');
    return Object.freeze({entry, requestId, canPublish, maxProviders, localTable});
}

function snapshot(raw, previous, {entry, requestId, canPublish, maxProviders, localTable}) {
    const {events, stage, publication, result, providerError, hostLimit, giveFailure, truncated, finished} = raw;
    const bad = () => { throw new Error('Inconsistent local request snapshot.'); };
    if (('entry' in raw && raw.entry !== entry) || ('requestId' in raw && raw.requestId !== requestId)) bad();
    if (canPublish ? !['Absent','Checking','Publishing','Unknown','Confirmed'].includes(publication)
                   : publication != null) bad();
    const problems = [providerError,hostLimit,giveFailure].filter(x => x != null);
    if (problems.length && (!localTable || stage !== 'failed' || problems.length !== 1 ||
        (providerError != null && providerError !== 'MissingRow') ||
        (hostLimit != null && !['Calls','Visits'].includes(hostLimit)) ||
        (giveFailure != null && !['Overflow','DivisionByZero','Bounds','Contract','InvalidValue'].includes(giveFailure)))) bad();
    if (result != null && (canPublish || stage !== 'completed' || typeof result !== 'string' ||
        result.length > 256 || /[^ -~]/.test(result))) bad();
    if (!Array.isArray(events) || events.length > 4096 || typeof truncated !== 'boolean' ||
        !['held','draining',...terminal].includes(stage) || finished !== terminal.includes(stage) ||
        (previous && (events.length < previous.events.length || (previous.truncated && !truncated)))) bad();
    const known = new Map();
    const copy = events.map(({occurrence,provider,slot,phase}, i) => {
        const old = previous?.events[i];
        if (old && (old.occurrence !== occurrence || old.provider !== provider ||
            old.slot !== slot || old.phase !== phase)) bad();
        if (occurrence === 0) {
            if (provider != null || slot != null ||
                !(phase === 'cancel-requested' || phase === 'cancel-callback-failed' ||
                    (finished && phase === stage && i === events.length - 1))) bad();
        } else {
            if (!Number.isSafeInteger(occurrence) || occurrence < 1 || occurrence > 4096 ||
                !Number.isSafeInteger(slot) || slot < 1 || typeof provider !== 'string' ||
                !qualified.test(provider) || !phases.includes(phase)) bad();
            const prior = known.get(occurrence);
            if (!prior && known.size >= maxProviders) bad();
            if (prior && (prior.provider !== provider || prior.slot !== slot)) bad();
            known.set(occurrence, {provider,slot});
        }
        return Object.freeze({occurrence,provider,slot,phase});
    });
    if (finished && !truncated && (copy.at(-1)?.occurrence !== 0 || copy.at(-1).phase !== stage)) bad();
    return Object.freeze({events:Object.freeze(copy),stage,publication,finished,truncated,
        result,providerError,hostLimit,giveFailure});
}

module.exports = class LocalRequestDebug {
    // Only the live row can name the transport's exact pending event.
    // Copies in a later snapshot may have identical fields.
    #pending;

    constructor(api, session) {
        this.identity = identity(session);
        this.session = session;
        this.messages = new api.EventEmitter();
        this.onDidSendMessage = this.messages.event;
        this.seq = 0;
    }

    event(event, body = {}) {
        this.messages.fire({type:'event', event, body, seq:++this.seq});
    }

    output(text) {
        this.event('output', {category:'console', output:text + '\n'});
    }

    close(reason) {
        if (!this.closing) {
            this.closing = Promise.resolve().then(() => this.session.close(reason)).catch(() => {
                this.output(this.identity.canPublish ? 'Cleanup unconfirmed. Consult the original host journal.' :
                    'Cleanup unconfirmed.');
            }).finally(() => this.event('terminated'));
            const action = reason === 'detach' ? 'Detach' : 'Stop';
            this.output(action + (this.log?.finished ? ' · ending inspection.' :
                ' · requesting cancellation and drain. Work may continue during cleanup. No rollback.'));
        }
        return this.closing;
    }

    dispose() {
        return this.close('dispose').finally(() => this.messages.dispose());
    }

    // Project identity cannot be restored by editing back to the same text.
    // Outstanding source lookups must also lose their results.
    invalidate() {
        if (this.stale || this.closing) return;
        this.stale = true;
        this.#pending = undefined;
        if (!this.view) return;
        this.output('Project changed. Source navigation and release are unavailable.');
        if (this.invalidations) this.event('invalidated', {areas:['stacks','variables']});
        else this.stop('pause');
    }

    // Extension commands only. A stale or duplicate command cannot become
    // another invocation, even when two confirmations finish concurrently.
    async control(action) {
        const stage = this.log?.stage;
        const allowed = stage === 'held' && (action === 'cancel' ||
            (action === 'release' && !this.stale && !this.log.truncated)) ||
            stage === 'draining' && action === 'drain';
        if (!allowed) throw new Error('Unavailable at this request stage.');
        return this.advance(action);
    }

    async advance(action) {
        if (this.busy || this.closing) throw new Error('Request is busy or closing.');
        this.busy = true;
        try {
            this.#pending = undefined;
            const raw = await this.session[action]();
            const next = snapshot(raw, this.log, this.identity);
            if (this.closing) throw new Error('Session closed.');
            if (!next.finished && !((action === 'start' && next.stage === 'held') ||
                (action === 'cancel' && next.stage === 'draining'))) throw new Error('Unexpected transition.');
            if (this.identity.localTable && !this.stale && next.stage === 'held' && !next.truncated) {
                this.#pending = new Map();
                next.events.forEach((row,i) => {
                    if (row.phase === 'pending') this.#pending.set(row,raw.events[i]);
                });
            }
            this.log = next;
            this.select(next.events.length - 1);
        } catch {
            void this.close('stop');
            throw new Error(this.identity.canPublish ? 'Request observation unavailable. Check the host journal.' :
                'Request observation unavailable.');
        } finally {
            this.busy = false;
        }
        this.stop(action === 'start' ? 'entry' : 'pause');
        return this.log;
    }

    select(index) {
        const {events, truncated, stage} = this.log;
        const peers = new Map();
        let requested = false, diagnostic = false;
        for (let i = 0; i <= index; ++i) {
            const e = events[i];
            if (e.occurrence) peers.set(e.occurrence, e);
            else if (e.phase === 'cancel-requested') requested = true;
            else if (e.phase === 'cancel-callback-failed') diagnostic = true;
        }
        const providers = [...peers.values()];
        const selected = events[index];
        const live = !this.log.finished && !truncated;
        const focus = live ? providers.find(e => e.phase === 'pending') ?? selected : selected;
        const status = truncated ? stage + ' · incomplete prefix' :
            (stage === 'draining' || (requested && index < events.length - 1)) ?
                'cancellation requested · draining' : index === events.length - 1 ? stage : 'replay';
        // Peer lookups are selectable logical occurrences, never callers of
        // one another. The request frame follows the first pending lookup.
        const threads = new Map([[1, focus]]);
        if (live) for (const e of providers) threads.set(e.occurrence + 1, e);
        this.view = {index, status, diagnostic, providers, threads};
    }

    get canSwitch() {
        return !!(this.#pending && !this.busy && !this.closing && this.session.canSwitch);
    }

    // Select an existing logical thread. Never advance the request or
    // reconstruct a pending event from a slot or a line number.
    async switchLookup(pick, active) {
        const held = this.#pending;
        const current = () => held === this.#pending && this.canSwitch && active();
        if (!current()) return false;
        const rows = [...held.keys()];
        const locations = await Promise.all(rows.map(row => this.location(row)));
        if (!current() || !locations.every(Boolean)) return false;
        const choices = rows.map((row,i) => {
            const {uri,line,column,inside} = locations[i];
            return {label:site(row), description:(inside ? inside.helper+' · ' : '') +
                path.basename(uri.fsPath)+' '+line+':'+column};
        });
        const selected = await pick(choices);
        const row = rows[choices.indexOf(selected)];
        if (!row || !current() || !await this.location(row) || !current()) return false;
        this.stop('pause',row.occurrence + 1);
        return true;
    }

    stop(reason, threadId = 1) {
        const {finished,truncated} = this.log;
        const hint = truncated ? 'Full replay unavailable.' : finished ? 'Read-only history.' :
            'Inspect only. Use the demo commands to control the request.';
        this.event('stopped', {reason, threadId, allThreadsStopped:true,
            description:this.view.status + ' · ' + hint});
    }

    async location(e) {
        if (!e?.occurrence || this.stale || this.closing || this.log.truncated) return;
        const table = this.identity.localTable;
        const held = this.#pending;
        if (table && (this.busy || !held?.has(e))) return;
        try {
            const loc = await this.session.location(table ? held.get(e) : e);
            if (this.stale || this.closing || (table && held !== this.#pending)) return;
            if (loc?.uri?.scheme !== 'file' || loc.uri.authority || !path.isAbsolute(loc.uri.fsPath) ||
                !(table ? /\.(gv|give)$/.test(loc.uri.fsPath) : path.extname(loc.uri.fsPath) === '.gv') ||
                !Number.isSafeInteger(loc.line) || loc.line < 1 ||
                !Number.isSafeInteger(loc.column) || loc.column < 1) return;
            if (table && (!Number.isSafeInteger(loc.endLine) || !Number.isSafeInteger(loc.endColumn) ||
                loc.endColumn < 1 || loc.endLine < loc.line ||
                loc.endLine === loc.line && loc.endColumn <= loc.column)) return;
            return loc;
        } catch { /* Stale evidence still permits model inspection and cleanup. */ }
    }

    async handleMessage(request) {
        if (request.type !== 'request') return;
        const {command} = request;
        const args = request.arguments ?? {};
        const reply = (body = {}, message) => this.messages.fire({type:'response', command, seq:++this.seq,
            request_seq:request.seq, success:!message, body, ...(message && {message})});
        const fail = message => reply({}, message);
        if (command === 'disconnect' || command === 'terminate') {
            reply();
            return this.close(command === 'disconnect' && !args.terminateDebuggee ? 'detach' : 'stop');
        }
        if (this.closing) {
            // VS Code may refresh the call stack while the last session
            // drains or focus moves to another request. Retire all handles.
            switch (command) {
            case 'threads': return reply({threads:[]});
            case 'stackTrace': return reply({stackFrames:[],totalFrames:0});
            case 'scopes': return reply({scopes:[]});
            case 'variables': return reply({variables:[]});
            default: return fail('Request inspection ended.');
            }
        }
        switch (command) {
        case 'initialize':
            if (this.lines !== undefined) return fail('Already initialized.');
            this.invalidations = args.supportsInvalidatedEvent === true;
            this.lines = args.linesStartAt1 === false ? 1 : 0;
            this.columns = args.columnsStartAt1 === false ? 1 : 0;
            return reply({supportsConfigurationDoneRequest:true, supportsTerminateRequest:true, supportsStepBack:true});
        case 'launch':
            if (this.launched || this.lines === undefined) return fail('Unexpected launch.');
            this.launched = true;
            reply();
            return this.event('initialized');
        case 'setBreakpoints':
            if (!Array.isArray(args.breakpoints ?? [])) return fail('Invalid breakpoints.');
            return reply({breakpoints:(args.breakpoints ?? []).map(() => ({
                verified:false, message:'Provider snapshots do not stop execution.'}))});
        case 'setExceptionBreakpoints': return reply({breakpoints:[]});
        case 'configurationDone':
            if (!this.launched || this.configured) return fail('Unexpected configurationDone.');
            if (this.stale) {
                fail('Project changed before launch.');
                return this.close('stop');
            }
            this.configured = true;
            reply();
            try { await this.advance('start'); }
            catch (error) { this.output(error.message); }
            return;
        }
        const view = this.view;
        // VS Code asks for a thread list as soon as configuration is acknowledged.
        // No provider has a recorded state until the first host reply arrives.
        if (!view && command === 'threads') return reply({threads:[]});
        if (!view) return fail('Waiting for the first request snapshot.');
        const {entry, requestId, canPublish} = this.identity;
        const {threads, providers, status, index} = view;
        const {events, finished, truncated, publication} = this.log;
        const current = () => this.view === view && !this.closing;
        const mapped = loc => this.stale || (this.identity.localTable && !this.#pending) ? null : loc;
        switch (command) {
        case 'threads':
            return reply({threads:[...threads].map(([id, e]) =>
                ({id, name:id === 1 ? entry : 'Logical occurrence ' + site(e)}))});
        case 'stackTrace': {
            const id = args.threadId ?? 1;
            if (!threads.has(id)) return reply({stackFrames:[],totalFrames:0});
            if (args.startFrame > 0) return reply({stackFrames:[],totalFrames:1});
            const e = threads.get(id);
            const loc = mapped(await this.location(e));
            if (!current()) return reply({stackFrames:[],totalFrames:0});
            const detail = e?.occurrence ? site(e) + ' · ' + e.phase + (loc ? '' : ' (unmapped)') : e?.phase;
            const frame = {id, name:[entry,status,detail !== status && detail].filter(Boolean).join(' · '), line:0,column:0};
            if (loc) Object.assign(frame, {source:{path:loc.uri.fsPath},
                line:loc.line-this.lines, column:loc.column-this.columns});
            if (loc && this.identity.localTable) Object.assign(frame,
                {endLine:loc.endLine-this.lines,endColumn:loc.endColumn-this.columns});
            return reply({stackFrames:[frame], totalFrames:1});
        }
        case 'scopes': {
            const names = canPublish ? ['Request','Providers','Publication'] : ['Request','Providers'];
            return reply({scopes:threads.has(args.frameId) ? names.map(
                (name,i) => ({name,variablesReference:i+1,expensive:false})) : []});
        }
        case 'variables': {
            let variables = [];
            if (args.variablesReference === 1) {
                variables = [variable('Request', status), variable('Event', (index + 1) + ' / ' + events.length)];
                variables.push(variable('Request ID',requestId));
                // A terminal host reply is independent of the observation
                // prefix. Never attribute it to a step in the replay.
                if (finished && index === events.length - 1) {
                    const {result,providerError,hostLimit,giveFailure} = this.log;
                    if (result != null && (!truncated || this.identity.localTable))
                        variables.push(variable(truncated ? 'Host result' : 'Result',result));
                    if (providerError === 'MissingRow')
                        variables.push(variable('Local provider','No matching row in the approved table'));
                    if (hostLimit != null)
                        variables.push(variable('Host limit',hostLimit === 'Calls' ? '65,536 calls' : '100,000 visits'));
                    if (giveFailure != null) variables.push(variable('Give failure',giveFailure));
                }
                if (view.diagnostic) variables.push(variable('Diagnostic','cancel-callback-failed'));
            } else if (args.variablesReference === 2) {
                const locations = await Promise.all(providers.map(e => this.location(e)));
                variables = providers.map((e,i) => {
                    const loc = mapped(locations[i]);
                    const at = loc ? path.basename(loc.uri.fsPath) + ' ' + loc.line + ':' + loc.column : 'unmapped';
                    const phase = e.phase === 'pending' ? 'pending · awaiting provider' :
                        e.phase === 'canceled' ? 'canceled · cancellation observed' : e.phase;
                    // The helper was expanded. Its provider expression is
                    // lexical context, never another runtime frame.
                    const inner = loc?.inside;
                    const detail = inner ? ' · ' + inner.read + ' call inside ' + inner.helper + ' at ' +
                        path.basename(loc.uri.fsPath) + ' ' + inner.line + ':' + inner.column : '';
                    return variable(site(e) + ' (' + at + ')',
                        truncated ? 'last recorded: ' + e.phase : phase + detail);
                });
            } else if (canPublish && args.variablesReference === 3) {
                variables = [variable('Request ID',requestId), variable('Current host journal',publication)];
            }
            return reply({variables:current() ? variables : []});
        }
        case 'next': case 'stepIn': case 'stepBack': case 'continue': case 'reverseContinue': {
            if (!finished || truncated) return fail('Only a complete, drained log allows read-only replay.');
            const target = command === 'continue' ? events.length - 1 : command === 'reverseContinue' ? 0 :
                index + (command === 'stepBack' ? -1 : 1);
            if (target === index || target < 0 || target >= events.length) return fail('End of recorded history.');
            this.select(target);
            reply(command === 'continue' ? {allThreadsContinued:true} : {});
            return this.stop('step');
        }
        default: return fail('Unsupported local debug request.');
        }
    }
};
