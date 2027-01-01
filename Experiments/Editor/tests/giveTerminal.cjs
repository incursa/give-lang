// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const assert = require('node:assert/strict');
const {EventEmitter} = require('node:events');
const path = require('node:path');
const {giveTerminal} = require('../client/giveTerminal');
const {launch} = require('../client/giveRunner');

class Signal {
    #events = new EventEmitter();
    event = callback => {
        this.#events.on('change',callback);
        return {dispose:()=>this.#events.off('change',callback)};
    };
    fire(data) { this.#events.emit('change',data); }
}

function session() {
    let pty, visible=false, done=false, text='';
    const api = {EventEmitter:Signal,window:{createTerminal(options) {
        assert.equal(options.name,'Give · Prompt.gv');
        assert.equal(options.isTransient,true);
        assert(!options.shellPath && !options.shellArgs);
        pty=options.pty;
        pty.onDidWrite(data=>{ text+=data; });
        pty.onDidClose(()=>{ done=true; pty.close(); });
        return {show(){ visible=true; }};
    }}};
    return {
        connect:(stdin,stop)=>giveTerminal(api,'Prompt.gv',stdin,stop),
        get text() { return text; }, get done() { return done; },
        open(){ assert(visible); pty.open(); },
        input(data){ pty.handleInput(data); },
        close(){ pty.close(); }
    };
}

function lines() {
    const s = session();
    let input='', eof=0, failure;
    const output = s.connect({write(data){input+=data;},end(data){input+=data; ++eof;}}, e=>failure=e);
    const prompt=Buffer.from('Name 🪁? ');
    for (const byte of prompt) output.write(Buffer.from([byte]));
    assert.equal(s.text,'');
    s.open();
    assert(s.text.endsWith('Name 🪁? '));
    s.input('Me🪁\x7f'); s.input('!'); s.input('\r');
    s.input('\ntwo\r\nthree\nfour'); s.input('\x04');
    s.input('ignored\r'); s.input('\x04');
    assert.equal(input,'Me!\ntwo\nthree\nfour');
    assert.equal(eof,1);
    for (const part of ['One\r', '\nTwo\r', 'Three\n']) output.write(Buffer.from(part));
    assert(s.text.endsWith('One\r\nTwo\r\nThree\r\n'));
    output.write(Buffer.from('ok\n\x1b]52;test\a'));
    output.finish();
    assert(!s.text.includes('\x1b') && s.text.includes('ok\r\n'));
    assert(s.done && !failure);
    const early=session();
    early.connect({},()=>assert.fail('finished before opening')).finish();
    early.open();
    assert(early.done);
    for (const [keys,pattern] of [['\x03',/canceled/],['\ud801',/UTF-8/],['🙂'.repeat(262145),/1 MiB/]]) {
        const cut=session();
        let reason;
        cut.connect({},e=>reason=e);
        cut.open(); cut.input(keys);
        assert.match(reason.message,pattern);
    }
}

async function prompt() {
    const cwd=path.resolve(__dirname,'../../..');
    const project=path.join(cwd,'Experiments/ConsoleChecks/Prompt.gv');
    const s=session();
    const token={onCancellationRequested:()=>({dispose(){}})};
    const job=launch({cwd,source:project,extensionPath:path.resolve(__dirname,'../client'),replay:false,
        consoleApp:true,connect:s.connect},token,45000);
    s.open();
    // Observe each flushed prompt on the actual launcher pipe before supplying
    // its line. Early exit is a failure even if a previous prompt was correct.
    let exited=false, failure;
    job.then(()=>{exited=true;},e=>{exited=true; failure=e;});
    async function waitFor(needle) {
        while (!s.text.endsWith(needle)) {
            if (failure) throw failure;
            assert(!exited,'Unexpected exit at '+s.text);
            await new Promise(resolve=>setTimeout(resolve,50));
        }
    }
    try {
        await waitFor('Name? ');
        s.input('Zoë🪁\r');
        await waitFor('Count? ');
        s.input('7\r');
        assert.deepEqual(await job,{result:'Name? Count? Zoë🪁: 7',exit:0});
        assert(s.done);
    } finally { if (!s.done) s.close(); }
}
lines();
prompt().then(()=>console.log('PASS interactive console, real prompt order, split Unicode, editing, EOF, cancellation and limits'))
    .catch(e=>{console.error(e); process.exitCode=1;});
