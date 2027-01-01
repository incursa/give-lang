// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const path = require('node:path');
const readline = require('node:readline');
const { readFileSync } = require('node:fs');
const { createState, validOrigins, generatedPositions, positions } = require('./debugState');

const threadId = 1;
const transitions = new Set(['start', 'ok', 'failed', 'blocked', 'skipped', 'cancel-request', 'canceled', 'publish', 'drain']);

function sameFile(a, b) {
    return typeof a === 'string' && path.isAbsolute(a) && path.relative(a, b) === '';
}

// Let the scheduler drain already started providers. The longest modeled delay is 10 seconds.
function stopChild(child) {
    if (child.exitCode != null || child.signalCode != null) return;
    const timer = setTimeout(() => child.kill('SIGKILL'), 12000);
    timer.unref();
    child.once('close', () => clearTimeout(timer));
    if (child.stdin?.writable) child.stdin.end('stop\n');
    else child.kill();
}

class DebugAdapter {
    constructor(vscode, launch, onPosition = () => {}) {
        this.launch = launch;
        this.onPosition = onPosition;
        this.messages = new vscode.EventEmitter();
        this.onDidSendMessage = this.messages.event;
        this.seq = 0;
        this.index = -1;
        this.events = [];
        this.workspace = vscode.workspace;
        this.listeners = [];
        this.breakpoints = new Map();
        this.nextBreakpoint = 1;
        this.enteredCalls = new Set();
        this.callEntries = new Map();
        this.mode = 'configuring';
        this.stderr = '';
    }

    event(event, body = {}) {
        this.messages.fire({ seq: ++this.seq, type: 'event', event, body });
    }

    reply(request, body = {}, error) {
        this.messages.fire({ seq: ++this.seq, type: 'response', request_seq: request.seq,
            command: request.command, success: !error, body, ...(error && { message: error }) });
    }

    handleMessage(request) {
        if (request.type !== 'request') return;
        const args = request.arguments || {};
        let replied = false;
        const reply = body => {
            replied = true;
            this.reply(request, body);
        };
        try {
            if (['disconnect', 'terminate'].includes(request.command)) {
                reply();
                return this.finish();
            }
            if (this.done) throw new Error('Session has ended.');
            if (args.threadId != null && args.threadId !== threadId) throw new Error('Unknown scheduler thread.');
            switch (request.command) {
            case 'initialize':
                this.lineOffset = args.linesStartAt1 === false ? 1 : 0;
                this.columnOffset = args.columnsStartAt1 === false ? 1 : 0;
                return reply({ supportsConfigurationDoneRequest: true, supportsStepBack: true,
                    supportsTerminateRequest: true, supportsBreakpointLocationsRequest: true });
            case 'launch':
                if (this.launchRequest || this.child) throw new Error('Already launched.');
                if (!args.program || !path.isAbsolute(args.program)) throw new Error('Expected an absolute program path.');
                this.launchRequest = request;
                this.stopOnEntry = args.stopOnEntry !== false;
                return this.start(args);
            case 'source':
                if (args.sourceReference !== 1 || !this.program) throw new Error('Unknown source snapshot.');
                return reply({ content: this.program.source, mimeType: 'text/plain' });
            case 'breakpointLocations':
                return reply({ breakpoints: this.breakpointLocations(args) });
            case 'setBreakpoints':
                return reply(this.setBreakpoints(args));
            case 'setExceptionBreakpoints':
                return reply({ breakpoints: [] });
            case 'configurationDone':
                if (!this.program || this.mode !== 'configuring') throw new Error('Unexpected configurationDone.');
                this.mode = this.stopOnEntry ? 'entry' : 'continue';
                reply();
                return this.advance();
            case 'threads':
                return reply({ threads: [{ id: threadId, name: 'MonadSharp scheduler' }] });
            case 'stackTrace': {
                const frames = this.state().frames;
                const start = args.startFrame || 0;
                const stackFrames = frames.slice(start, args.levels ? start + args.levels : undefined)
                    .map(frame => this.clientFrame(frame));
                return reply({ stackFrames, totalFrames: frames.length });
            }
            case 'scopes':
                return reply({ scopes: this.state().scopes(args.frameId) });
            case 'variables': {
                const variables = this.state().variables(args.variablesReference);
                const start = args.start || 0;
                return reply({ variables: variables.slice(start, args.count ? start + args.count : undefined) });
            }
            case 'monadsharp/selectEvent':
                if (this.mode !== 'stopped') throw new Error('Scheduler is not stopped.');
                if (!Number.isInteger(args.index) || args.index < 0 || args.index >= this.events.length)
                    throw new Error('Select a recorded transition.');
                this.index = args.index;
                this.snapshot = undefined;
                reply();
                return this.stop('step');
            case 'pause':
                if (this.mode === 'configuring' || this.finishing) throw new Error('Scheduler is not running.');
                reply();
                if (this.mode !== 'stopped') {
                    this.mode = 'pause';
                    if (this.index >= 0) this.stop('pause');
                }
                return;
            case 'next': case 'stepIn': case 'stepOut': case 'continue':
            case 'stepBack': case 'reverseContinue':
                if (this.mode !== 'stopped') throw new Error('Scheduler is not stopped.');
                this.origin = this.location();
                this.mode = request.command;
                this.snapshot = undefined;
                reply(this.mode === 'continue' ? { allThreadsContinued: true } : {});
                this.onPosition(null);
                if (this.mode === 'stepBack' || this.mode === 'reverseContinue') {
                    if (this.index > 0) --this.index;
                    while (this.mode === 'reverseContinue' && this.index > 0 && !this.hit()) --this.index;
                    return this.stop(this.mode === 'reverseContinue' && this.hit() ? 'breakpoint' : 'step');
                }
                return this.advance();
            default:
                throw new Error('Unsupported request: ' + request.command);
            }
        } catch (error) {
            if (replied) this.finish(error.message);
            else this.reply(request, {}, error.message);
        }
    }

    state() {
        // VS Code can finish expanding a previously suspended frame after
        // continue. Its references expire on resume, even during replay.
        if (this.mode !== 'stopped') {
            if (this.index >= 0) return { frames: [], scopes: () => [], variables: () => [] };
            throw new Error('No suspended scheduler state.');
        }
        this.refreshSources();
        return this.snapshot ??= createState(this.program, this.events, this.index);
    }

    clientFrame(frame) {
        const result = { ...frame };
        if (this.generatedChanged && frame.source)
            result.source = { name: frame.source.name + ' (compiled snapshot)', sourceReference: 1 };
        for (const key of ['line', 'endLine']) if (result[key] != null) result[key] -= this.lineOffset;
        for (const key of ['column', 'endColumn']) if (result[key] != null) result[key] -= this.columnOffset;
        return result;
    }

    // The compiled graph and transition history never change. Only the source
    // view switches when a document stops matching the verified snapshot.
    installSources(header) {
        this.generated = { ...header, documents: { [header.path]: header.source }, origins: undefined };
        this.original = validOrigins(header) ? header : this.generated;
        this.files = Object.keys(this.original.documents);
        this.diskChanges = new Set();
        const workspace = this.workspace;
        const changed = doc => {
            if (this.files.some(file => sameFile(doc.uri?.fsPath, file))) this.refreshSources();
        };
        if (workspace) {
            for (const name of ['onDidOpenTextDocument', 'onDidCloseTextDocument', 'onDidSaveTextDocument'])
                if (workspace[name]) this.listeners.push(workspace[name](changed));
            if (workspace.onDidChangeTextDocument)
                this.listeners.push(workspace.onDidChangeTextDocument(e => changed(e.document)));
            const watcher = workspace.createFileSystemWatcher?.('**/*.{gv,give,msf}');
            if (watcher) {
                const check = uri => {
                    const file = this.files.find(f => sameFile(uri.fsPath, f));
                    if (!file) return;
                    let current;
                    try { current = readFileSync(file, 'utf8').replace(/^\uFEFF/, ''); }
                    catch { /* Missing or unreadable sources must also invalidate the map. */ }
                    if (current === this.original.documents[file]) this.diskChanges.delete(file);
                    else this.diskChanges.add(file);
                    this.refreshSources();
                };
                this.listeners.push(watcher, watcher.onDidChange(check), watcher.onDidCreate(check), watcher.onDidDelete(check));
            }
        }
        this.refreshSources();
    }

    refreshSources() {
        const stale = new Set(this.diskChanges);
        for (const doc of this.workspace?.textDocuments || []) {
            if (doc.uri.scheme !== 'file' || doc.isClosed) continue;
            const file = this.files.find(f => sameFile(doc.uri.fsPath, f));
            if (file && (doc.isDirty || doc.getText() !== this.original.documents[file])) stale.add(file);
        }
        const program = stale.size ? this.generated : this.original;
        const generatedChanged = stale.has(program.path);
        if (program === this.program && generatedChanged === this.generatedChanged) return;
        const previous = this.program;
        this.program = program;
        this.generatedChanged = generatedChanged;
        this.snapshot = undefined;
        if (!previous || this.done) return;
        for (const [file, points] of this.breakpoints) {
            for (const point of points) {
                const verified = !generatedChanged && Object.hasOwn(program.documents, file);
                if (point.verified === verified) continue;
                point.verified = verified;
                this.event('breakpoint', { reason: 'changed', breakpoint: this.clientFrame(point) });
            }
        }
        if (this.mode === 'stopped') {
            this.onPosition(program, this.events, this.index);
            this.event('invalidated', { areas: ['stacks'], threadId });
        }
    }

    // Keep the composed file addressable even when the visible frames are
    // original sources. File, line and optional column all participate in hits.
    locations(id) {
        const visible = positions(this.program, id);
        return this.program.origins && visible.some(p => p.path !== this.program.path)
            ? [visible, generatedPositions(this.program, id)] : [visible];
    }

    sourcePoints(file) {
        if (!this.program || !file || this.generatedChanged || !Object.hasOwn(this.program.documents, file)) return [];
        const points = new Map();
        for (const id of Object.keys(this.program.sites)) {
            for (const stack of this.locations(id)) {
                for (const frame of stack) {
                    if (frame.path === file) points.set(frame.line + '/' + frame.column, frame);
                }
            }
        }
        return [...points.values()].sort((a, b) => a.line - b.line || a.column - b.column);
    }

    breakpointLocations(args) {
        if (!this.program) return { breakpoints: [] };
        this.refreshSources();
        const file = this.files.find(f => sameFile(args.source?.path, f));
        return this.sourcePoints(file).map(({ path, ...span }) => this.clientFrame(span))
            .filter(p => (p.line > args.line || (p.line === args.line && p.column >= (args.column ?? 0))) &&
                (p.line < (args.endLine ?? args.line) ||
                (p.line === (args.endLine ?? args.line) && p.column <= (args.endColumn ?? Infinity))));
    }

    setBreakpoints(args) {
        if (this.program) this.refreshSources();
        const file = this.files?.find(f => sameFile(args.source?.path, f));
        const points = this.sourcePoints(file);
        const active = [];
        if (file) this.breakpoints.set(file, active);
        const requested = args.breakpoints ?? (args.lines ?? []).map(line => ({ line }));
        return { breakpoints: requested.map(({ line, column }) => {
            const at = line + this.lineOffset;
            const col = column == null ? undefined : column + this.columnOffset;
            if (!points.some(p => p.line === at && (col == null || p.column === col)))
                return { line, verified: false, message: 'No current operation or call at this position.' };
            const point = { id: this.nextBreakpoint++, verified: true, line: at };
            if (col != null) point.column = col;
            active.push(point);
            return this.clientFrame(point);
        }) };
    }

    async start(args) {
        this.watch();
        try {
            const child = await this.launch(args);
            const fail = error => this.finish(error.message);
            child.on('error', fail);
            for (const stream of [child.stdin, child.stdout, child.stderr]) stream?.on('error', fail);
            if (this.done) return stopChild(child);
            this.child = child;
            child.once('close', code => {
                this.child = undefined;
                if (this.done) return;
                const error = this.finishing && code === 0 ? undefined :
                    this.stderr.trim() || 'Scheduler exited unexpectedly (code ' + code + ').';
                this.finish(error, code ?? 1);
            });
            child.stderr?.setEncoding('utf8').on('data', chunk => {
                if (this.done) return;
                this.stderr = (this.stderr + chunk).slice(-4096);
                this.event('output', { category: 'stderr', output: chunk });
            });
            if (!child.stdin || !child.stdout) throw new Error('Scheduler requires piped stdin and stdout.');
            const lines = readline.createInterface({ input: child.stdout, crlfDelay: Infinity });
            lines.on('error', fail);
            lines.on('line', line => {
                if (this.done) return;
                try { this.receive(JSON.parse(line), args.program); }
                catch (error) { fail(error); }
            });
        } catch (error) {
            this.finish(error.message);
        }
    }

    watch(timeout = 30000) {
        clearTimeout(this.timer);
        this.timer = setTimeout(() => this.finish('Scheduler did not respond within ' + timeout / 1000 + ' seconds.'), timeout);
        this.timer.unref();
    }

    receive(message, file) {
        if (!this.program) {
            if (message.kind !== 'program' || !sameFile(message.path, file) || !message.sites || !message.graph)
                throw new Error('Expected the source map for the launched program.');
            this.installSources(message);
            // Record mode may run a whole serial program before its first stop.
            const budget = message.recorded ? message.manifest.inputs.reduce((sum, i) => sum + i.delayMs, 0) : 0;
            this.watch(30000 + budget);
            this.waiting = true; // The first transition needs no command.
            const request = this.launchRequest;
            this.launchRequest = undefined;
            this.reply(request);
            this.event('initialized');
            return;
        }
        if (!this.waiting || this.finishing || !transitions.has(message.kind) ||
            !Object.hasOwn(this.program.sites, message.id))
            throw new Error('Unexpected scheduler transition: ' + message.kind + ' ' + message.id);
        clearTimeout(this.timer);
        this.waiting = false;
        const index = this.events.push(message) - 1;
        if (message.kind === 'start') {
            // A caller line maps to an entire expanded subtree. Break on the first
            // start at that call path, so stepOut can leave a multi-operation helper.
            const entries = [];
            // Stable identities survive a switch to the generated source view.
            const calls = positions(this.original, message.id).slice(0, -1);
            const prefix = [];
            for (const { path, line, column } of calls) {
                prefix.push([path, line, column]);
                const key = JSON.stringify(prefix);
                if (this.enteredCalls.has(key)) continue;
                this.enteredCalls.add(key);
                entries.push(prefix.length - 1);
            }
            if (entries.length) this.callEntries.set(index, entries);
        }
        if (message.kind === 'publish' || message.kind === 'failed' || message.kind === 'drain')
            this.event('output', { category: 'console',
                output: [message.kind, message.id, message.error ?? message.value].filter(v => v != null).join(' ') + '\n' });
        this.advance();
    }

    location() { return positions(this.original, this.events[this.index].id); }

    hit() {
        // A skipped/blocked operation has no start. Never break again on its settlement.
        if (this.events[this.index].kind !== 'start') return false;
        const entries = this.callEntries.get(this.index);
        return this.locations(this.events[this.index].id).some(stack => stack.some((frame, depth) =>
            (depth === stack.length - 1 || entries?.includes(depth)) &&
            this.breakpoints.get(frame.path)?.some(p => p.verified && p.line === frame.line &&
                (p.column == null || p.column === frame.column))));
    }

    // A graph can interleave unrelated calls. Only a strict ancestor of the
    // original expanded call counts as returning to a caller.
    stepTarget() {
        if (this.mode === 'stepIn') return true;
        if (this.mode === 'continue') return false;
        if (this.events[this.index].kind === 'drain') return true;
        const current = this.location();
        const ancestor = current.slice(0, -1).every((p, i) => p.path === this.origin[i]?.path &&
            p.line === this.origin[i].line && p.column === this.origin[i].column);
        if (this.mode === 'stepOut') return ancestor && current.length < this.origin.length;
        const leaf = current.at(-1);
        return current.length !== this.origin.length || !ancestor ||
            leaf.path !== this.origin.at(-1).path || leaf.line !== this.origin.at(-1).line;
    }

    // The child stays parked at the live end of the log. Moving through a
    // recorded prefix never releases a provider or duplicates an effect.
    advance() {
        if (this.done || this.mode === 'configuring' || this.mode === 'stopped') return;
        while (this.index + 1 < this.events.length) {
            ++this.index;
            if (this.mode === 'entry' || this.mode === 'pause') return this.stop(this.mode);
            if (this.hit()) return this.stop('breakpoint');
            if (this.stepTarget()) return this.stop('step');
        }
        if (this.waiting) return;
        this.waiting = true;
        this.finishing = this.events[this.index].kind === 'drain';
        this.watch();
        this.child.stdin.write('next\n');
    }

    stop(reason) {
        this.refreshSources();
        this.mode = 'stopped';
        const current = this.events[this.index];
        this.onPosition(this.program, this.events, this.index);
        this.event('stopped', { threadId, reason, allThreadsStopped: true,
            description: current.kind + ' ' + current.id });
    }

    finish(error, code) {
        if (this.done) return;
        this.done = true;
        for (const listener of this.listeners) listener.dispose();
        clearTimeout(this.timer);
        if (this.child) stopChild(this.child);
        if (this.launchRequest) this.reply(this.launchRequest, {}, error || 'Launch canceled.');
        else if (error) this.event('output', { category: 'stderr', output: error + '\n' });
        try { this.onPosition(null); }
        catch (e) { this.event('output', { category: 'stderr', output: e.message + '\n' }); }
        if (code != null) this.event('exited', { exitCode: code });
        this.event('terminated');
    }

    dispose() {
        this.finish();
        this.messages.dispose();
    }
}

module.exports = { DebugAdapter };
