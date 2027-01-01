// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const fs = require('node:fs/promises');
const os = require('node:os');
const path = require('node:path');
const {createHash} = require('node:crypto');
const profiles = require('./profile');
const {readPin} = require('./packageRun');
const {launch} = require('./giveRunner');
const history = require('./giveApplication');
const {giveTerminal} = require('./giveTerminal');

const planLimit = 8 << 20;
const changed = 'Console project changed. Save the selected sources, verify the libraries and bind again.';

// Compare bytes as well as decoded text. An editor version does not cover
// disk-only changes, an optional sibling appearing, or a changed BOM.
async function saved(file, text, limit) {
    let stat;
    try { stat = await fs.lstat(file); }
    catch (error) {
        if (error.code === 'ENOENT' && text === undefined) return null;
        throw error;
    }
    if (text === undefined || !stat.isFile() || stat.size > limit || await fs.realpath(file) !== file)
        throw new Error(changed);
    const data = await fs.readFile(file);
    if (data.length > limit || new TextDecoder('utf-8',{fatal:true}).decode(data) !== text)
        throw new Error(changed);
    return createHash('sha256').update(data).digest('hex');
}

// Capture the selection before the first await. A rebind with identical
// content still invalidates an outstanding request for input.
function select(api,context,doc,appPaths,record=false) {
    const binding = profiles.binding;
    if (!binding || binding.consoleCaller !== doc || !profiles.members.has(doc) || !profiles.isGive(doc))
        throw new Error('Select the saved Console main in this library binding.');
    const members = [...profiles.members].map(source => ({
        source, version:source.version, guard:profiles.guard(source), text:source.getText(),
        manifest:profiles.projects.get(source)
    }));
    const paths = new Set([...members.flatMap(({source})=>[source.uri.fsPath,source.uri.fsPath+'.json']),
        ...binding.pins.map(pin=>pin.uri.fsPath)]);
    const request = {id:binding.id,uri:doc.uri.toString(),
        textDocuments:members.map(({source,version})=>({uri:source.uri.toString(),version}))};
    let identity, selection, sites;
    function dispose() {
        selection?.dispose();
        selection=undefined;
    }
    // Observation is optional. An older server or a wider library closure
    // must not prevent an otherwise valid Console run.
    async function verifyRecording() {
        if (!selection) return false;
        try { await selection.check(); return true; }
        catch { dispose(); return false; }
    }
    function current() {
        if (!api.workspace.isTrusted || api.env.remoteName || profiles.binding !== binding ||
            profiles.members.size !== members.length || members.some(({source,version})=>
                !profiles.members.has(source) || source.version !== version || source.isDirty ||
                !api.workspace.textDocuments.includes(source)) ||
            api.workspace.textDocuments.some(d=>d.isDirty && d.uri.scheme === 'file' && paths.has(d.uri.fsPath)))
            throw new Error(changed);
        for (const member of members) member.guard();
    }
    async function check() {
        current();
        const snapshots = await Promise.all(members.map(async ({source,text,manifest})=>{
            const {cwd,source:file} = await appPaths(api,context,source,source===doc ? {give:true} : {newProject:true});
            return [cwd,file,await saved(file,text,1<<20),await saved(file+'.json',manifest,16384)];
        }));
        const cwd = snapshots[0][0];
        if (snapshots.some(s=>s[0] !== cwd)) throw new Error('Select Console sources in the same checkout.');
        for (const pin of binding.pins) await readPin(api,pin);
        current();
        await verifyRecording();
        current();
        const now = JSON.stringify(snapshots);
        identity ??= now;
        if (identity !== now) throw new Error(changed);
        return cwd;
    }
    // Validate the response before prompting and keep the admitted bytes
    // independent of the RPC object across the wait for user input.
    function decode(plan) {
        if (plan?.consoleApp !== true || typeof plan.consoleInput !== 'boolean' ||
            ![0,1].includes(plan.inputs) || plan.output !== 'int' || (plan.consoleInput && plan.inputs) ||
            typeof plan.bytes !== 'string' || !plan.bytes || plan.bytes.length > 4 * Math.ceil(planLimit / 3))
            throw new Error('Expected a checked Console main.');
        const bytes = Buffer.from(plan.bytes,'base64');
        if (bytes.length > planLimit || bytes.toString('base64') !== plan.bytes) throw new Error('Invalid Console plan.');
        if (selection) {
            try { sites=selection.consoleSites(plan.sites,bytes); }
            catch { dispose(); }
        }
        return {inputs:plan.inputs,consoleApp:true,consoleInput:plan.consoleInput,bytes};
    }
    async function run(bindingInfo,input,interactive,token,report) {
        const {bytes}=bindingInfo;
        const dir = await fs.mkdtemp(path.join(os.tmpdir(),'give-console-'));
        try {
            const consolePlan = path.join(dir,'plan.json');
            await fs.writeFile(consolePlan,bytes,{flag:'wx',mode:0o600});
            const cwd = await check();
            if (token.isCancellationRequested) return;
            report('Starting the checked Console main…');
            if (interactive) report('Use the Give terminal for input. Enter submits a line. Ctrl+D sends EOF.');
            current();
            const capture = selection?.current() && sites ? history.beginConsole(doc,selection,sites) : undefined;
            const connect = interactive ?
                (stdin,stop)=>giveTerminal(api,path.basename(doc.fileName),stdin,stop,capture) : undefined;
            async function finish(result) {
                if (!capture || token.isCancellationRequested || !await verifyRecording() ||
                    token.isCancellationRequested || !selection?.current()) return;
                const manifest=profiles.projects.get(doc);
                const retained=result ? capture.complete(doc,manifest,bindingInfo,result.exit,'') :
                    capture.failure(doc,manifest,bindingInfo);
                if (retained) selection=undefined; // The history now owns the watchers.
                else report('Replay unavailable. The recording was incomplete, over its limit or mismatched.');
            }
            // Admission ends here. Edits during a session must not lose
            // earlier output, substitute a new plan or submit another run.
            let result;
            try {
                result = await launch({cwd,consolePlan,extensionPath:context.extensionPath,
                    consoleApp:true,input,connect},token,undefined,capture);
            } catch (error) {
                await finish();
                throw error;
            }
            await finish(result);
            return {...result,consoleApp:true};
        } finally { await fs.rm(dir,{recursive:true,force:true}); }
    }
    current();
    if (record && profiles.canRecordBuild(doc)) {
        try {
            selection=require('./linkedReplay').selectConsole(api,doc);
            request.record=true;
        } catch { dispose(); }
    }
    return {request,check,decode,run,dispose};
}

module.exports = {select};
