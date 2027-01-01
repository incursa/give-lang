// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const fs = require('node:fs/promises');
const path = require('node:path');
const {isDeepStrictEqual} = require('node:util');
const profiles = require('./profile');
const {readPin} = require('./packageRun');
const {launch} = require('./giveRunner');
const {hash, integer, locate, locateBuild, buildIssue} = require('./linkedLocations');

const stale = 'Linked replay expired. Save the caller, check the library and bind again.';
const casesChanged = 'The saved files or binding changed. No result accepted. Save All, bind again and retry.';

async function saved(api,file,text,limit) {
    let stat;
    try { stat = await fs.lstat(file); }
    catch (error) {
        if (error.code === 'ENOENT' && text === undefined &&
            !api.workspace.textDocuments.some(d=>!d.isClosed && d.uri.fsPath === file)) return null;
        throw error;
    }
    if (text === undefined || !stat.isFile() || stat.size > limit || await fs.realpath(file) !== file)
        throw new Error('Choose a regular local Give source and its adjacent project.');
    const bytes = await fs.readFile(file);
    if (bytes.length > limit || new TextDecoder('utf8',{fatal:true}).decode(bytes) !== text ||
        api.workspace.textDocuments.some(d => d.uri.scheme === 'file' && d.uri.fsPath === file &&
            !d.isClosed && (d.isDirty || d.getText() !== text))) throw new Error(stale);
    return hash(bytes);
}

async function dataBytes(api,file,work) {
    let info;
    try { info = await fs.lstat(file); }
    catch (error) {
        if (error.code !== 'ENOENT') throw error;
        if (work) throw new Error('Choose a saved JSON batch.');
        throw new Error('Save '+path.basename(file)+' beside the caller. Example for the units lesson '+
            '{"schema":"give.tests.v1","cases":[{"input":"12","value":"3048"}]}');
    }
    if (!info.isFile() || info.size > 1<<20 || await fs.realpath(file) !== file)
        throw new Error(work ? 'Use a regular JSON file of at most 1 MiB.' :
            'Save the cases as a regular file of at most 1 MiB.');
    const data = await fs.readFile(file);
    if (data.length > 1<<20 || api.workspace.textDocuments.some(d => d.uri.scheme === 'file' &&
        d.uri.fsPath === file && !d.isClosed && (d.isDirty ||
            d.getText() !== new TextDecoder('utf8',{fatal:true}).decode(data))))
        throw new Error(work ? 'Save the JSON file and try again.' : 'Save the cases and try again.');
    return data;
}

async function revision(file) {
    try {
        const s = await fs.lstat(file,{bigint:true});
        return [s.dev,s.ino,s.size,s.mtimeNs,s.ctimeNs].join(':');
    } catch (error) {
        if (error.code === 'ENOENT') return null;
        throw error;
    }
}

// The artifact can be byte-identical in two directories. Keep this physical
// selection private to one command and its one adapter. Neither a file on
// disk nor a debug configuration can supply the recording or its sources.
function select(api,doc,purpose='scalar',batch) {
    const work = purpose === 'work';
    const local = purpose === 'cases' || purpose === 'input';
    const expiredMessage = work ? 'Bound work expired. Check the saved files and select the batch again.' :
        local ? casesChanged : stale;
    const build = purpose === 'build';
    const pair = work || build || purpose === 'console';
    const binding = profiles.binding;
    if (local) {
        if (!binding?.id || binding.consoleCaller || binding.pins.length || binding.recordEntries?.length ||
            !profiles.members.has(doc) || !profiles.isGive(doc) || profiles.members.size < 2 || profiles.members.size > 16)
            throw new Error('Bind the caller and 1–15 editable library files first.');
    } else if (pair) {
        if (!profiles.canRecordBuild(doc) || (work && binding.consoleCaller)) throw new Error('Select the caller and bind one pure library.');
    } else if (!binding || binding.consoleCaller || !profiles.members.has(doc) || !profiles.isGive(doc) ||
        !doc.uri.fsPath.endsWith('.gv') ||
        (binding.pins.length === 0 ? !profiles.canRecordBuild(doc) : binding.pins.length !== 1))
        throw new Error('Bind an int main(int) caller with one saved library source or one pinned library.');

    const pin = binding.pins[0], id = binding.id;
    const helper = pin ? undefined : [...profiles.members].find(d=>d !== doc);
    const caseFile = purpose === 'cases' ? doc.uri.fsPath+'.tests.json' : undefined;
    const libraries = local ? [...profiles.members].filter(d=>d !== doc) : helper ? [helper] : [];
    const sources = [doc,...libraries].map((member,i) => {
        const file = member.uri.fsPath;
        if (!file.endsWith('.gv') || member.uri.scheme !== 'file' || member.uri.authority ||
            profiles.selection(member) !== 'auto') throw new Error(expiredMessage);
        const name = (pair || helper ? (i ? 'Library · ' : 'Caller · ') : '') + path.basename(file);
        return {uri:member.uri,text:member.getText(),name,path:file,member,version:member.version,
            guard:profiles.guard(member),manifest:profiles.projects.get(member)};
    });
    const members = sources.slice();
    const files = new Set(members.flatMap(s=>[s.path,s.path+'.json']));
    const moduleFile = pin?.uri.fsPath, expected = pin?.sha256;
    if (pin) files.add(moduleFile);
    if (files.size !== members.length*2 + (pin ? 1 : 0)) throw new Error(expiredMessage);
    if (caseFile) {
        if (api.workspace.textDocuments.some(d=>d.uri.fsPath === caseFile && d.isDirty))
            throw new Error('Save '+path.basename(caseFile)+' before testing.');
        files.add(caseFile);
    }
    if (batch) {
        if (!work || files.has(batch)) throw new Error('Choose a separate JSON file for binding inputs.');
        files.add(batch);
    }
    const listeners = [];
    let expired = false, retire;
    function dispose() {
        if (expired) return;
        expired = true;
        binding.retire?.delete(dispose);
        for (const listener of listeners.splice(0)) listener.dispose();
        retire?.();
    }
    function current() {
        try {
            for (const s of members) s.guard();
            return !expired && api.workspace.isTrusted && !api.env.remoteName &&
                profiles.binding === binding && binding.id === id &&
                (local ? profiles.members.size === members.length && !binding.recordEntries?.length :
                    !(pair || helper) || profiles.canRecordBuild(doc)) &&
                (pair || !binding.consoleCaller) &&
                members.every(({member,version})=>!member.isDirty && member.version === version &&
                    profiles.members.has(member) && api.workspace.textDocuments.includes(member)) &&
                binding.pins[0] === pin && pin?.uri.fsPath === moduleFile && pin?.sha256 === expected &&
                !api.workspace.textDocuments.some(d => d.isDirty && d.uri.scheme === 'file' && files.has(d.uri.fsPath));
        } catch { return false; }
    }
    function ensure() {
        if (!current()) { dispose(); throw new Error(expiredMessage); }
    }

    ensure();
    // Capture the selected files before the first asynchronous path check.
    const revisions = Promise.all([...files].map(revision));
    revisions.catch(dispose);
    let identity, data;
    async function check() {
        ensure();
        try {
            // A byte-identical replacement is a new file. Track it even
            // when notifications lag behind a debug protocol request.
            const [original,nowOnDisk] = await Promise.all([revisions,Promise.all([...files].map(revision))]);
            if (original.some((r,i)=>r !== nowOnDisk[i])) throw new Error(expiredMessage);
            const [digests,bytes,contents] = await Promise.all([
                Promise.all(members.map(s=>Promise.all([
                    saved(api,s.path,s.text,1<<20),saved(api,s.path+'.json',s.manifest,16384)
                ]))),
                pin ? readPin(api,pin) : null,
                caseFile || batch ? dataBytes(api,caseFile || batch,work) : null
            ]);
            ensure();
            const [[sourceSha256,manifestSha256],[librarySha256,libraryManifestSha256]=[null,null]] = digests;
            const now = {sourceSha256,manifestSha256,librarySha256,libraryManifestSha256,moduleSha256:expected ?? null};
            if (local) now.documents = digests.map(([sourceSha256,manifestSha256],i)=>
                ({sourceSha256,manifestSha256,textSha256:hash(members[i].text)}));
            if (caseFile || batch) {
                now[work ? 'inputsSha256' : 'testsSha256'] = hash(contents);
                data ??= contents;
            }
            if (!identity && pin) {
                const module = JSON.parse(bytes.toString('utf8'));
                if (!Array.isArray(module.sources) || !module.sources.length || module.sources.length > 64 ||
                    (pair && module.sources.length !== 1))
                    throw new Error('Select one self-contained, single-source pure module for this command.');
                module.sources.forEach((text,i) => {
                    const key = '/' + pin.sha256 + '/' + i + '.gv.txt';
                    if (typeof text !== 'string' || binding.views.get(key) !== text) throw new Error(expiredMessage);
                    // A virtual document has one line ending. If it would
                    // normalize the pin, even a saved breakpoint is unsafe.
                    if (text.includes('\r') && /\r(?!\n)|(?<!\r)\n/.test(text))
                        throw new Error('Use consistent LF or CRLF in each library file, then repack and bind again.');
                    const uri = api.Uri.parse('give-module:' + key);
                    const name = pair ? 'Library · ' + module.name : module.name + ' [' + i + ']';
                    sources.push({uri, text, path:uri.toString(), name});
                });
            }
            identity ??= now;
            if (!isDeepStrictEqual(now,identity)) throw new Error(expiredMessage);
            if (pin) for (const src of sources.slice(1)) {
                if (binding.views.get(src.uri.path) !== src.text ||
                    api.workspace.textDocuments.some(d => !d.isClosed && d.uri.toString() === src.path &&
                        (d.isDirty || d.getText() !== src.text))) throw new Error(expiredMessage);
            }
        } catch (error) { dispose(); throw error; }
    }

    try {
        // Retire even when the original text is restored before a reread.
        (binding.retire ??= new Set()).add(dispose);
        listeners.push(api.workspace.onDidChangeTextDocument(e => {
            if (e.contentChanges.length && (members.some(s=>s.member === e.document) ||
                e.document.uri.scheme === 'file' && files.has(e.document.uri.fsPath) ||
                sources.some(s => s.path === e.document.uri.toString()))) dispose();
        }),api.workspace.onDidCloseTextDocument(d => { if (members.some(s=>s.member === d)) dispose(); }),
        api.workspace.onDidOpenTextDocument(d => {
            if (sources.some(s => s.path === d.uri.toString() && s.text !== d.getText())) dispose();
        }));
        const retireFile = uri => { if (files.has(uri.fsPath)) dispose(); };
        const changed = uri => {
            if (!files.has(uri.fsPath)) return;
            // A new optional manifest always retires a manifestless selection,
            // even if removed before we read it. For existing files, creation
            // and save notifications can arrive after a fresh Bind. Compare
            // file identity and bytes against that selection.
            if (members.some(s=>s.manifest === undefined && s.path+'.json' === uri.fsPath))
                return dispose();
            void check().catch(dispose);
        };
        for (const dir of new Set([...files].map(f=>path.dirname(f)))) {
            const watcher = api.workspace.createFileSystemWatcher(new api.RelativePattern(api.Uri.file(dir),'*'));
            listeners.push(watcher,watcher.onDidChange(changed),watcher.onDidDelete(retireFile),watcher.onDidCreate(changed));
        }
    } catch (error) { dispose(); throw error; }

    async function show(sites,stillHere) {
        if (!sites.length) throw new Error('This observation has no recorded source location.');
        const choices = sites.map((site,i) => {
            const source = sources[site.document];
            return {site,source,label:(i === sites.length-1 ? 'Operation' : build ? 'Initializer' : 'Lexical site ' + (i+1)) +
                ' · ' + source.name + ':' + site.line + ':' + site.column, description:source.path};
        });
        await check();
        if (!stillHere()) return;
        const active = api.window.activeTextEditor?.document;
        // The common case is a single inlined call into a library. Toggle
        // directly between the two files and leave the replay cursor alone.
        const choice = choices.length === 1 ? choices[0] :
            choices.length === 2 && choices[0].site.document !== choices[1].site.document ?
                choices[active?.uri.toString() === choices[0].source.uri.toString() ? 1 : 0] :
                await api.window.showQuickPick(choices,{title:'Give · Recorded source locations'});
        if (!choice || !choices.includes(choice) || !stillHere()) return;
        await check();
        if (!stillHere()) return;
        const {site,source} = choice;
        const target = await api.workspace.openTextDocument(source.uri);
        await check();
        if (!stillHere() || target.uri.toString() !== source.uri.toString() ||
            target.getText() !== source.text || (source.member && target !== source.member)) return;
        const editor = await api.window.showTextDocument(target,{preview:false});
        await check();
        if (!stillHere() || editor.document !== target || target.isClosed) return;
        const span = new api.Selection(site.line-1,site.column-1,site.endLine-1,site.endColumn-1);
        editor.selection = span;
        editor.revealRange(span);
        return true;
    }
    return {
        check, current, dispose, show, build, helper, libraries,
        attach(onRetire) { ensure(); retire = onRetire; },
        paths() { return sources.map(({name,path}) => Object.freeze({name,path})); },
        caseReport(reply,component) {
            ensure();
            if (!caseFile || !identity) throw new Error(stale);
            const reports = require('./linkedLocations');
            const read = component === undefined ? reports.caseReport : reports.componentReport;
            return read(reply,identity,sources.map(s=>s.text),data,component);
        },
        inputReport(reply,input) {
            ensure();
            if (purpose !== 'input' || !identity) throw new Error(stale);
            return require('./linkedLocations').inputReport(reply,identity,sources.map(s=>s.text),input);
        },
        multipleBatches() {
            ensure();
            if (!work || !batch || !identity) throw new Error(expiredMessage);
            const input = JSON.parse(new TextDecoder('utf8',{fatal:true}).decode(data));
            return input !== null && Object.hasOwn(input,'batches');
        },
        workReport(reply,run,workers) {
            ensure();
            if (!work || !batch || !identity) throw new Error(expiredMessage);
            return require('./bindingReport').read(reply,identity,sources.map(s=>s.text),data,run,workers);
        },
        httpMap(ready) {
            ensure();
            if (purpose !== 'http' || pin || !helper || !identity) throw new Error(stale);
            return require('./linkedLocations').httpMap(ready,identity,sources.map(s=>s.text));
        },
        consoleSites(map,plan) {
            ensure();
            if (purpose !== 'console' || binding.consoleCaller !== doc || !identity) throw new Error(stale);
            return require('./giveOperations').consoleSites(map,plan,id,identity.moduleSha256,sources.map(s=>s.text));
        },
        read(trace,input) {
            ensure();
            const texts = sources.map(s=>s.text);
            return build ? locateBuild(trace,identity,texts) : locate(trace,{...identity,input},texts);
        },
        pin:pin && {file:moduleFile,sha256:expected}
    };
}

async function selectedFiles(api, context, appPaths, doc, selection) {
    const folder = require('./folderSession').get(context);
    if (folder) {
        if (selection.build || selection.pin || !selection.helper) throw new Error(require('./folderSession').pair);
        const source = await folder.file(doc.uri);
        const librarySource = await folder.file(selection.helper.uri);
        return {cwd:folder.tools,source,librarySource,folder};
    }
    const {cwd,source} = await appPaths(api,context,doc,{give:true});
    if (source !== doc.uri.fsPath) throw new Error(stale);
    let librarySource;
    if (selection.helper) {
        const file = await appPaths(api,context,selection.helper,{newProject:true});
        if (file.cwd !== cwd || file.source !== selection.helper.uri.fsPath)
            throw new Error('Select both saved files in the same Give checkout.');
        librarySource = file.source;
    }
    return {cwd,source,extensionPath:context.extensionPath,pin:selection.pin,librarySource};
}

async function record(api, context, appPaths, doc, supplied, start) {
    const selection = select(api,doc);
    let launched = false;
    try {
        const files = await selectedFiles(api,context,appPaths,doc,selection);
        await selection.check();
        const input = supplied ?? await api.window.showInputBox({
            prompt:path.basename(files.source) + ' · signed int for this caller and its library', value:'0',
            validateInput:value => integer(value) ? undefined : 'Enter an int from −2147483648 to 2147483647.'
        });
        if (input === undefined) return;
        if (!integer(input)) throw new Error('Expected a signed decimal int.');
        launched = await api.window.withProgress({location:api.ProgressLocation.Notification,
            title:files.folder ? 'Give · Replaying input with bundled compiler' : 'Give · Recording linked scalar',
            cancellable:true},async (_,token) => {
            await selection.check();
            if (token.isCancellationRequested) return false;
            const {result} = await launch({...files,replay:'linked',input},token);
            await selection.check();
            if (token.isCancellationRequested) return false;
            return start(doc,selection.read(JSON.parse(result),input),selection);
        });
        return launched;
    } finally { if (!launched) selection.dispose(); }
}

// A failed build is still a recording. Do not ask the running program
// for its signature, its input or a plan before inspecting the compiler.
async function recordBuild(api,context,appPaths,doc,messages,start) {
    const selection = select(api,doc,'build');
    const title = 'Give · Replay compiler evaluation · ' + path.basename(doc.uri.fsPath);
    let launched = false;
    try {
        messages.appendLine(title + ' · Checking caller and library…');
        messages.show(true);
        const files = await selectedFiles(api,context,appPaths,doc,selection);
        launched = await api.window.withProgress({location:api.ProgressLocation.Notification,
            title,cancellable:true},async (_,token) => {
            try {
                await selection.check();
                if (token.isCancellationRequested) return false;
                const {result} = await launch({...files,replay:'linked-build'},token);
                await selection.check();
                if (token.isCancellationRequested) return false;
                const trace = selection.read(JSON.parse(result));
                messages.appendLine((trace.success ? 'Build succeeded' : buildIssue(trace.diagnostic)) +
                    ' · ' + trace.events.length + ' events' + (trace.truncated ? ' (truncated prefix)' : '') +
                    ' · main was not run.');
                if (!trace.events.length) {
                    messages.appendLine('No constant evaluations to replay.');
                    return false;
                }
                return start(doc,trace,selection);
            } catch (error) {
                if (!token.isCancellationRequested) throw error;
                return false;
            } finally {
                if (token.isCancellationRequested) messages.appendLine('Compiler recording canceled.');
            }
        });
        return launched;
    } finally { if (!launched) selection.dispose(); }
}

module.exports = {record,recordBuild,casesChanged,selectedFiles,
    selectWork:(api,doc,batch)=>select(api,doc,'work',batch),selectHttp:(api,doc)=>select(api,doc,'http'),
    selectCases:(api,doc)=>select(api,doc,'cases'),
    selectInput:(api,doc)=>select(api,doc,'input'),
    selectConsole:(api,doc)=>select(api,doc,'console')};
