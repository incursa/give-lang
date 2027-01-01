// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const {invalid} = require('./httpWorker');

const faults = new Set(['Contract','Overflow','DivisionByZero','Bounds','InvalidValue']);
const stopped = 'This request has already moved on. Select the current HTTP stop.';
const expired = 'The saved Give files or their binding changed. Save All, bind the pair and start HTTP again.';

function verify(ok) {
    if (!ok) throw new Error(invalid);
}

const variable = (name,value,type) => ({name,value:String(value),type,variablesReference:0});
const stepName = row => '#'+row.slot+' '+row.operation;

// An incoming request is a thread, not the permanently listening socket.
// The worker acknowledges one settlement at a time. No DAP request can
// reevaluate a slot, inspect a future operand or submit another HTTP call.
class HttpAdapter {
    constructor(api, selection, map, worker, ticket, announce, retire) {
        this.messages = new api.EventEmitter();
        this.onDidSendMessage = this.messages.event;
        this.selection = selection;
        this.sources = selection.paths();
        this.map = map;
        this.worker = worker;
        this.ticket = ticket;
        this.announce = announce;
        this.retire = retire;
        this.points = this.sources.map(()=>new Set());
        this.phase = 'new';
        this.sequence = this.lastRequest = this.handles = 0;
        this.lines = this.columns = 0;
    }
    event(event,body={}) {
        this.messages.fire({type:'event',seq:++this.sequence,event,body});
    }
    output(text) { this.event('output',{category:'console',output:text+'\n'}); }
    async check() {
        if (this.done) throw new Error(stopped);
        try {
            await this.selection.check();
            if (!this.selection.current()) throw new Error(expired);
        } catch {
            this.finish(expired);
            throw new Error(expired);
        }
        if (this.done) throw new Error(stopped);
    }
    finish(reason) {
        if (!this.done) {
            this.done = true;
            this.request = this.paused = undefined;
            this.selection.dispose();
            this.closed = this.worker.close().then(()=>{
                this.retire(reason);
                this.output(reason || 'Give HTTP stopped.');
                this.event('terminated');
                this.messages.dispose();
            });
        }
        return this.closed;
    }
    dispose() { void this.finish(); }

    setPoints(args) {
        const index = this.sources.findIndex(s=>s.path === args.source?.path);
        const here = index !== -1 && (args.source.sourceReference ?? 0) === 0;
        const wanted = Array.isArray(args.breakpoints) ? args.breakpoints : [];
        const slots = new Set();
        const breakpoints = wanted.map(bp=>{
            const line = bp?.line + this.lines;
            const column = bp?.column == null ? 1 : bp.column + this.columns;
            const valid = here && Number.isInteger(line) && Number.isInteger(column) &&
                !bp.condition && !bp.hitCondition && !bp.logMessage;
            const hits = valid ? this.map.operations.filter(({site})=>site.document === index &&
                site.line === line && (column === 1 || site.column === column)) : [];
            if (!hits.length) return {verified:false,message:'Choose an executable operation in this saved pair.'};
            for (const item of hits) slots.add(item.slot);
            return {verified:true,line:bp.line,...(column !== 1 && {column:bp.column})};
        });
        if (here) this.points[index] = slots;
        return {breakpoints};
    }

    async receive(message) {
        if (this.done) return;
        if (!this.selection.current()) return this.finish(expired);
        const {kind,request,step} = message;
        verify(Number.isSafeInteger(request) && request > 0 && request <= 2147483647);
        if (kind === 'begin') {
            verify(!this.request && request === this.lastRequest+1 && step === 0);
            await this.check();
            this.lastRequest = request;
            this.request = {id:request,rows:new Map()};
            this.event('thread',{reason:'started',threadId:request});
            return this.worker.advance(request,step);
        }
        // A caller can disconnect before admission, even before the first
        // message crosses the pipe. Retire that identity without a stop.
        if (kind === 'aborted' && !this.request && message.admitted === false && request === this.lastRequest+1) {
            this.lastRequest = request;
            return;
        }
        const run = this.request;
        verify(run && run.id === request);
        if (kind === 'end' || kind === 'aborted') {
            verify(kind === 'aborted' || (run.status && message.status === run.status));
            if (this.paused) this.event('continued',{threadId:request,allThreadsContinued:true});
            this.request = this.paused = undefined;
            this.event('thread',{reason:'exited',threadId:request});
            this.output('POST #'+request+(kind === 'aborted' ? ' disconnected.' : ' · HTTP '+run.status));
            return;
        }
        verify(!this.paused && !run.status && step === run.rows.size+1);
        if (kind === 'finish') {
            const status = message.status;
            verify((status === 200 || status === 422) &&
                run.rows.get(this.map.resultSlot)?.phase === (status === 200 ? 'value' : 'fault'));
            await this.check();
            run.status = status;
            return this.worker.advance(request,step);
        }
        verify(kind === 'settled');
        const {row,origin} = message;
        const op = this.map.operations[row?.slot-1];
        verify(op && op.slot === row.slot && op.operation === row.operation && !run.rows.has(row.slot) &&
            row.function === 'main' && row.iteration === -1 && row.proven === false &&
            ['value','fault','skipped'].includes(row.phase) && typeof row.value === 'string' &&
            row.value.length <= 1024 && (row.caught === null || faults.has(row.caught)));
        const fault = row.phase === 'fault';
        const primary = fault && origin === row.slot;
        if (!fault) verify(origin === null);
        else verify(faults.has(row.value) && (primary || (run.rows.get(origin)?.origin === origin &&
            run.rows.get(origin)?.value === row.value)));
        run.rows.set(row.slot,{...row,origin});
        const breakpoint = this.points[op.site.document].has(row.slot);
        const exception = primary && this.breakOnFault;
        if ((row.phase === 'value' || primary) && (run.step || breakpoint || exception)) {
            await this.check();
            const reason = exception ? 'exception' : run.step ? 'step' : 'breakpoint';
            run.step = false;
            const handle = this.handles += 4;
            this.paused = {run,step,op,row,handle};
            const description = 'POST #'+request+' · '+row.operation+
                (primary ? ' raised '+row.value : ' completed');
            this.event('stopped',{threadId:request,reason,description,text:description,allThreadsStopped:true});
        } else {
            this.worker.advance(request,step);
        }
    }

    variables(p, reference) {
        const {run,op,row,handle} = p;
        if (reference === handle+1) {
            const fields = [
                variable('Request','POST #'+run.id),
                variable('Completed operation',stepName(row)),
                variable('Settlement',p.step),
                row.phase === 'fault' ? variable('Fault',row.value) : variable('Value',row.value,op.type)
            ];
            if (row.caught) fields.push(variable('Caught',row.caught));
            return fields;
        }
        if (reference === handle+2) {
            const inputs = [];
            for (const [i,id] of op.inputs.entries()) {
                const input = run.rows.get(id);
                if (input && input.phase !== 'skipped') inputs.push(variable(
                    (i+1)+' · '+stepName(input),input.phase === 'fault' ? 'Raised '+input.value : input.value,
                    this.map.operations[id-1].type));
            }
            return inputs;
        }
        if (reference !== handle+3) throw new Error(stopped);
        return [
            ...op.sites.map((site,i)=>variable(i === op.sites.length-1 ? 'Operation' : 'Call '+(i+1),
                this.sources[site.document].path+':'+site.line+':'+site.column)),
            variable('Entry',this.map.entry),
            variable('Plan SHA-256',this.map.plan),
            variable('Caller SHA-256',this.map.sourceSha256),
            variable('Library SHA-256',this.map.librarySha256)
        ];
    }

    handleMessage(request) {
        if (request?.type !== 'request') return;
        const reply = (body = {}, message) => this.messages.fire({type:'response',seq:++this.sequence,
            command:request.command,request_seq:request.seq,success:!message,body,message});
        void this.handle(request.command,request.arguments ?? {},reply).catch(error=>reply({},error.message));
    }

    async handle(command,args,reply) {
        const reject = message => reply({},message);
        if (command === 'disconnect' || command === 'terminate') {
            reply();
            return this.finish();
        }
        if (this.done && command === 'setBreakpoints' && !args.breakpoints?.length)
            return reply({breakpoints:[]});
        if (this.done) return reject(stopped);
        if (command === 'initialize' && this.phase === 'new') {
            this.lines = args.linesStartAt1 === false ? 1 : 0;
            this.columns = args.columnsStartAt1 === false ? 1 : 0;
            this.phase = 'initialized';
            return reply({supportsConfigurationDoneRequest:true,supportsTerminateRequest:true,
                exceptionBreakpointFilters:[{filter:'fault',label:'Give fault at its source (including recovered)',default:false}]});
        }
        if (command === 'launch') {
            if (this.phase !== 'initialized' || args.capture !== this.ticket || args.noDebug || args.__restart) {
                reject('Choose Give: Debug Local HTTP to start a new session.');
                return this.finish();
            }
            this.phase = 'launching';
            await this.check();
            this.phase = 'configuring';
            reply();
            this.event('initialized');
            return;
        }
        if (this.phase !== 'configuring' && this.phase !== 'starting' && this.phase !== 'running')
            return reject('Use Give: Debug Local HTTP from a saved caller.');
        switch (command) {
        case 'setBreakpoints':
            await this.check();
            return reply(this.setPoints(args));
        case 'setExceptionBreakpoints':
            this.breakOnFault = Array.isArray(args.filters) && args.filters.includes('fault');
            return reply({breakpoints:[]});
        case 'configurationDone': {
            if (this.phase !== 'configuring') return reject('This debugger is already configured.');
            this.phase = 'starting';
            try {
                await this.check();
                const url = await this.worker.listen();
                await this.check();
                this.phase = 'running';
                this.url = url;
                reply();
                this.announce(url);
                this.output('Give HTTP · checked execution of '+this.map.entry+
                    '\nCaller   '+this.sources[0].path+'\nLibrary  '+this.sources[1].path+
                    '\nPlan     '+this.map.plan+'\nListening on '+url+
                    '\nSend a POST from a terminal or click Give HTTP in the status bar to copy the command.'+
                    '\n'+curl(url)+
                    '\nStep Over advances one completed operation. Continue resumes this POST. Stop closes the server.');
                void this.worker.run(message=>this.receive(message));
            } catch (error) {
                reject(error.message);
                return this.finish(error.message);
            }
            return;
        }
        case 'threads': return reply({threads:this.request ?
            [{id:this.request.id,name:'POST #'+this.request.id+' · '+this.map.entry}] : []});
        }
        const p = this.paused;
        if (!p || (args.threadId !== undefined && args.threadId !== p.run.id)) return reject(stopped);
        await this.check();
        // During a disk check the socket may have closed and an entirely
        // different request may have reached the very same operation.
        if (p !== this.paused) return reject(stopped);
        const {run,op,row,handle} = p;
        switch (command) {
        case 'stackTrace': {
            if (args.threadId !== run.id) return reject(stopped);
            const site = op.site;
            const frame = {id:handle,name:this.map.entry+' · '+stepName(row)+
                (row.phase === 'fault' ? ' raised '+row.value : ' completed'),
                source:this.sources[site.document],line:site.line-this.lines,column:site.column-this.columns,
                endLine:site.endLine-this.lines,endColumn:site.endColumn-this.columns};
            return reply({stackFrames:args.startFrame ? [] : [frame],totalFrames:1});
        }
        case 'scopes':
            if (args.frameId !== handle) return reject(stopped);
            return reply({scopes:['Operation','Evaluated operands','Saved sources'].map((name,i)=>({
                name,variablesReference:handle+i+1,expensive:false}))});
        case 'variables':
            return reply({variables:this.variables(p,args.variablesReference)});
        case 'continue': case 'next': case 'stepIn': {
            if (args.threadId !== run.id) return reject(stopped);
            run.step = command !== 'continue';
            this.paused = undefined;
            try { this.worker.advance(run.id,p.step); }
            catch (error) { reject(error.message); return this.finish(error.message); }
            reply(run.step ? {} : {allThreadsContinued:true});
            this.event('continued',{threadId:run.id,allThreadsContinued:true});
            return;
        }
        default: return reject('Use Step Over, Continue or Stop for a live HTTP request.');
        }
    }
}

function curl(url) {
    return 'curl -q --noproxy \'*\' -sS -i -H \'Content-Type: application/json\' --data \'{"input":12}\' '+url+'/run';
}

module.exports = {HttpAdapter,curl,expired};
