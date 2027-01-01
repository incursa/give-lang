// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const {spawn} = require('node:child_process');
const path = require('node:path');

const tool = 'GiveHttpDebug.dll';
const invalid = 'Incomplete or invalid reply from the Give HTTP debugger.';

// Metadata can contain many source ranges. Bound a line even when the
// producer exits without a newline. Never interpret a line as a command.
async function* messages(stream) {
    const decoder = new TextDecoder('utf8',{fatal:true});
    let parts = [], total = 0;
    for await (const chunk of stream) {
        let start = 0;
        while (start < chunk.length) {
            const newline = chunk.indexOf(10,start);
            const bytes = chunk.subarray(start,newline < 0 ? chunk.length : newline);
            total += bytes.length;
            if (total > 4 << 20) throw new Error(invalid);
            parts.push(bytes);
            if (newline < 0) break;
            const line = Buffer.concat(parts,total);
            parts = [];
            total = 0;
            start = newline + 1;
            yield JSON.parse(decoder.decode(line));
        }
    }
    if (parts.length) throw new Error(invalid);
}

function start(folder, sources, lost) {
    folder.check();
    const child = spawn(folder.runtime,[path.join(folder.tools,tool),...sources.map(s=>s.path)],{
        cwd:folder.tools,shell:false,stdio:'pipe',windowsHide:true
    });
    const stream = messages(child.stdout);
    let closing = false, closed = false, error = '', timeout, kill;
    const fail = () => {
        if (!closing) lost(error.trim() || 'Give HTTP host disconnected. Start a new session.');
    };
    child.stderr.setEncoding('utf8');
    child.stderr.on('data',chunk=>{ if (error.length < 4096) error += chunk.slice(0,4096-error.length); });
    for (const source of [child,child.stdin,child.stdout,child.stderr])
        source.on('error',fail);
    const done = new Promise(resolve=>child.once('close',()=>{
        closed = true;
        clearTimeout(kill);
        clearTimeout(timeout);
        resolve();
        fail();
    }));
    function send(line) {
        if (closing || closed || !child.stdin.writable) throw new Error(invalid);
        child.stdin.write(line+'\n');
    }
    async function expect(kind) {
        timeout = setTimeout(()=>lost('Give HTTP took too long to start.'),30000);
        try {
            const {value,done:ended} = await stream.next();
            // Compiler diagnostics use stderr. Wait for both pipes to
            // drain on early EOF, under the same bounded startup timeout.
            if (ended) await done;
            if (value?.kind !== kind) throw new Error(error.trim() || invalid);
            return value;
        } finally { clearTimeout(timeout); }
    }
    return {
        ready:()=>expect('ready'),
        async listen() {
            send('listen');
            const {url} = await expect('listening');
            const port = typeof url === 'string' && /^http:\/\/127\.0\.0\.1:([1-9]\d{0,4})$/.exec(url);
            if (!port || Number(port[1]) > 65535) throw new Error(invalid);
            return url;
        },
        async run(receive) {
            try {
                for await (const message of stream) {
                    if (closing) return;
                    await receive(message);
                }
                fail();
            } catch (e) {
                if (!closing) lost(e.message || invalid);
            }
        },
        advance(request,step) { send('advance '+request+' '+step); },
        close() {
            if (!closing) {
                closing = true;
                clearTimeout(timeout);
                // EOF also requests a drain if we disappear between writes.
                if (!closed) {
                    if (child.stdin.writable) child.stdin.end('stop\n');
                    // This is our own child. Never find or kill a process by port.
                    kill = setTimeout(()=>{ if (!closed) child.kill('SIGKILL'); },5000);
                }
            }
            return done;
        }
    };
}

module.exports = {start, tool, invalid};
