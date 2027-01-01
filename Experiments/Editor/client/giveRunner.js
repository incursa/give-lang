// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const {spawn} = require('node:child_process');
const path = require('node:path');

// An older checkout leaves this private pipe empty. Require an exact
// acknowledgement before accepting activation metadata, without retrying.
const activationAck = Buffer.from('give.editor.activations.v1\n');

// The checkout launcher is a shell script. Killing just that shell on timeout
// leaves its compiler/runner alive. Use a new POSIX group for this launch only.
function launch({cwd,source,extensionPath,folder,folderTest,folderRun,component,replay,batch,runBatch,workers,pin,librarySource,additional=[],consoleApp,input,connect,consolePlan}, token, timeout=120000, capture) {
    return new Promise((resolve,reject) => {
        const grouped = process.platform !== 'win32';
        const binding = replay === 'binding';
        if (workers !== undefined && (!binding || (workers !== 1 && workers !== 2)))
            throw new Error('Choose one or two workers for independent batches.');
        if (binding && (!batch || typeof runBatch !== 'boolean' || input || connect || capture || consoleApp))
            throw new Error('Select a saved batch for this binding.');
        const linked = binding || replay === 'linked' || replay === 'linked-build';
        if (linked && (!!pin === !!librarySource || consolePlan))
            throw new Error('Select exactly one source library or pin for replay.');
        const library = pin ? ['--module',pin.file,pin.sha256] : ['--source',librarySource];
        if (component !== undefined && (!folderTest || !require('./linkedLocations').componentName(component)))
            throw new Error('Choose a qualified Give function to test.');
        const packageHost = folderTest || folderRun;
        if (packageHost ? !folder || replay || additional.length > 14 || (folderTest && folderRun) ||
            (folderRun ? !require('./linkedLocations').integer(input) : input !== undefined) : additional.length)
            throw new Error('Use saved sources and a single test or input action in a private folder session.');
        if (folder) {
            folder.check();
            if ((!packageHost && !binding && replay !== 'linked') || pin || !librarySource || consolePlan ||
                consoleApp || connect || capture || cwd !== folder.tools)
                throw new Error('Choose a saved caller and library in this folder.');
        }
        if (token.isCancellationRequested) throw new Error('Give launch canceled.');
        const args = binding ? [...(folder ? [path.join(folder.tools,'Monad.Library.dll')] : []),
            'explain-binding','--json',...(runBatch ? ['--run'] : []),
            ...(workers ? ['--batches','--workers',String(workers)] : []),...library,source,batch] :
            packageHost ? [path.join(folder.tools,'GiveLocalRequests.dll'),
                ...(component ? ['--folder-component',component] : [folderRun?'--folder-run':'--folder-test']),
                source,librarySource,...additional] :
            folder ? [path.join(folder.tools,'Monad.Library.dll'),'linked-source-trace',librarySource,source,'-'] :
            consolePlan ? ['run-plan',consolePlan,'-'] :
            replay === 'linked' ? ['trace',...library,source,'-'] :
            replay === 'linked-build' ? ['build-trace',...library,source] :
            replay === 'build' ? ['build-trace',source] : [replay ? 'trace' : 'run',source,'-'];
        const observe = !!capture && grouped;
        const request = replay === true && !consoleApp && grouped && !observe;
        const child = spawn(folder ? folder.runtime : path.join(cwd,'give'),args,{
            cwd, shell:false, detached:grouped, stdio:observe || request ? ['pipe','pipe','pipe','pipe'] : 'pipe',
            env:folder ? process.env : {...process.env,GIVE_EDITOR_ROOT:extensionPath,GIVE_EDITOR_RECORD:observe?'1':'0',
                GIVE_EDITOR_ACTIVATIONS:request?'1':'0', GIVE_EDITOR_RETAINED_ACTIVATIONS:observe?'1':'0'}
        });
        if (observe) capture.attach(child.stdio[3],true);
        const cap = (replay ? 16 : 4) * 1024 * 1024;
        const stdout = [], stderr = [];
        let failure, escalation, terminal;
        function signal(kind) {
            if (!child.pid) return false;
            try {
                return grouped ? process.kill(-child.pid,kind) : child.kill(kind);
            } catch (error) {
                if (error.code !== 'ESRCH') failure = error;
                return false;
            }
        }
        function stop(error) {
            if (failure) return;
            failure = error;
            if (signal('SIGTERM')) {
                escalation = setTimeout(() => {
                    signal('SIGKILL');
                    reject(failure);
                },500);
            }
        }
        const timer = setTimeout(()=>stop(new Error('Give timed out after ' + timeout/1000 +
            ' seconds. Check the .NET build and retry.')),timeout);
        const cancel = token.onCancellationRequested(()=>stop(new Error('Give launch canceled.')));
        function collect(stream,chunks) {
            let size = 0;
            stream.on('error',stop);
            stream.on('data',chunk=>{
                if (failure) return;
                size += chunk.length;
                if (size > cap) stop(new Error('Give output exceeded ' + cap + ' bytes. Reduce output and retry.'));
                else {
                    chunks.push(chunk);
                    if (stream === child.stdout) {
                        capture?.output(chunk.length);
                        terminal?.write(chunk);
                    }
                }
            });
        }
        let received = 0;
        if (request) {
            child.stdio[3].on('error',stop).on('data',chunk=>{
                if (failure) return;
                if (!activationAck.subarray(received,received+chunk.length).equals(chunk))
                    return stop(new Error('Invalid Give activation acknowledgement.'));
                received += chunk.length;
            });
        }
        collect(child.stdout,stdout);
        collect(child.stderr,stderr);
        child.on('error',error=>stop(new Error('Give launcher failed. Check the checkout and permissions. ' + error.message)));
        child.on('close',(exit,signalName)=>{
            clearTimeout(timer);
            cancel.dispose();
            terminal?.finish();
            // Descendants can close their pipes while ignoring SIGTERM.
            if (escalation && grouped && signal(0)) return;
            clearTimeout(escalation);
            if (failure) return reject(failure);
            const details = Buffer.concat(stderr).toString('utf8').trim();
            if (exit !== 0 && !(consoleApp && exit > 0 && exit <= 125 && !details)) {
                if (packageHost) {
                    const unavailable = !details.startsWith('Local request stopped. ');
                    const why = unavailable ? 'The bundled case runner is unavailable. Reopen the Give kit.' :
                        details.slice('Local request stopped. '.length,1500);
                    return reject(new Error(why));
                }
                if (replay === true && details.includes('Retained replay is unavailable.'))
                    return reject(new Error('This app keeps separate function bodies. Use Run Give, then Give: Replay Last Run to inspect operations.'));
                const reason = signalName ? 'Give stopped by ' + signalName : 'Give exited with status ' + exit;
                if (!signalName) capture?.failed(exit);
                const error = new Error(reason + '. Check Problems and Output → Give.' +
                    (details ? '\n' + details.slice(-1500) : ''));
                if (consoleApp) error.consoleOutput = Buffer.concat(stdout).toString('utf8');
                return reject(error);
            }
            if (received && received !== activationAck.length)
                return reject(new Error('Incomplete Give activation acknowledgement.'));
            resolve({result:Buffer.concat(stdout).toString('utf8'),exit,
                ...(request ? {activations:received === activationAck.length} : {})});
        });
        child.stdin.on('error',error=>{ if (error.code !== 'EPIPE') stop(error); });
        if (connect) {
            try { terminal = connect(child.stdin,stop); }
            catch (error) { stop(error); }
        } else {
            if (input) capture?.input(Buffer.byteLength(input));
            child.stdin.end(input,'utf8');
        }
    });
}

module.exports = {launch};
