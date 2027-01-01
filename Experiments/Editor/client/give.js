// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const fs = require('node:fs/promises');
const path = require('node:path');
const {launch} = require('./giveRunner');
const {giveTerminal} = require('./giveTerminal');
const profiles = require('./profile');
const runHistory = require('./giveApplication');
const packageRun = require('./packageRun');

function sibling(api, doc) {
    return api.workspace.textDocuments.find(d => d.uri.scheme === 'file' && !d.isClosed &&
        d.uri.fsPath === doc.uri.fsPath + '.json');
}

// Never follow a path from JSON. Only the trusted local client can supply the
// literal sibling. An invalid or inaccessible project must not select legacy mode.
async function read(api, doc) {
    if (!api.workspace.isTrusted || api.env.remoteName || doc.uri.scheme !== 'file' ||
        doc.uri.authority || !/\.(gv|give)$/.test(doc.uri.fsPath)) return null;
    const file = doc.uri.fsPath + '.json';
    try {
        const stat = await fs.lstat(file);
        if (!stat.isFile() || stat.size > 16384 || await fs.realpath(file) !== file) return '';
        const open = sibling(api, doc);
        if (open) return Buffer.byteLength(open.getText()) <= 16384 ? open.getText() : '';
        return new TextDecoder('utf8',{fatal:true}).decode(await fs.readFile(file));
    } catch (error) {
        return error.code === 'ENOENT' ? null : '';
    }
}

function projectSync(api, client, update, safety) {
    const pending = new WeakMap();
    // A deletion may arrive more than once, including while the server is
    // processing a source edit. Keep trying until detachment is acknowledged.
    const attached = new WeakSet();
    const confirmed = new WeakSet();
    async function sync(doc, diskNotice = false) {
        if (doc.isClosed || doc.languageId !== 'monadsharp' || !/\.(gv|give)$/.test(doc.uri.fsPath)) return;
        safety.clear(doc);
        const token = {};
        pending.set(doc,token);
        token.done = attach(doc,token,diskNotice);
        // Open, explicit Create and the sibling watcher can all report the
        // same file. A caller waiting on a superseded read must join the
        // newest one, even if it arrived while the server was responding.
        let latest = token;
        do {
            await latest.done;
            if (doc.isClosed || pending.get(doc) === latest) return;
            latest = pending.get(doc);
        } while (latest);
    }
    async function attach(doc,token,diskNotice) {
        const manifest = await read(api,doc);
        if (pending.get(doc) !== token || doc.isClosed) return;
        // File creation can be reported after Bind has already synchronized
        // this exact sibling. Sending giveProject again detaches that package.
        // A pending update, open manifest or explicit refresh must still sync.
        if (diskNotice && manifest !== null && !sibling(api,doc) &&
            confirmed.has(doc) && profiles.projects.get(doc) === manifest) {
            token.ready = true;
            return;
        }
        if (!attached.has(doc) && manifest === null) {
            token.ready = true;
            return;
        }
        confirmed.delete(doc);
        if (manifest !== null) attached.add(doc);
        const textDocument = {uri:doc.uri.toString(),version:doc.version};
        try {
            await client.sendRequest('monadsharp/giveProject',{textDocument,manifest});
            if (doc.isClosed || pending.get(doc) !== token) return;
            // Only offer a saved Run after the server has accepted the same
            // project. A superseded reply cannot restore a detached project.
            if (manifest === null) {
                attached.delete(doc);
                profiles.projects.delete(doc);
            } else {
                profiles.projects.set(doc,manifest);
                confirmed.add(doc);
            }
            if (profiles.members.has(doc)) profiles.clearPackage();
            token.ready = true;
            await update();
        } catch (error) {
            if (doc.isClosed || pending.get(doc) !== token) return;
            if (doc.version !== textDocument.version) return sync(doc);
            api.window.showErrorMessage('Give project · ' + error.message);
        }
    }
    return {sync,pending};
}

function setup(api, context, client, update, appPaths, editorFor, running, safety) {
    const folder = require('./folderSession').get(context);
    const launchReplay = require('./giveReplay').register(api, context);
    require('./localRequestLaunch').register(api,context,client,update,appPaths,running);
    const messages = api.window.createOutputChannel('Give');
    context.subscriptions.push(messages);
    require('./bindingWork').register(api,context,appPaths);
    if (folder) require('./boundCases').register(api,context,folder,messages);
    const {sync,pending} = projectSync(api,client,update,safety);
    function changed(uri, diskNotice = false) {
        if (uri.scheme !== 'file' || !/\.(gv|give)\.json$/.test(uri.fsPath)) return;
        for (const doc of api.workspace.textDocuments)
            if (doc.uri.fsPath + '.json' === uri.fsPath) {
                runHistory.forget(doc);
                return sync(doc,diskNotice);
            }
    }
    const refresh = () => Promise.all(api.workspace.textDocuments.map(doc => sync(doc)));
    // Only selected buffers already synchronized by this local client can
    // join a package. No workspace scan or paths supplied by a document.
    let application;
    async function bindApplication(options) {
        if (!api.workspace.isTrusted || api.env.remoteName) {
            void api.window.showErrorMessage('Give application · Use a trusted local workspace.');
            return;
        }
        const open = api.workspace.textDocuments.filter(doc => !doc.isClosed && doc.uri.scheme === 'file' &&
            !doc.uri.authority && doc.fileName.endsWith('.json') && !/\.(gv|give)\.json$/.test(doc.fileName));
        if (!open.length) {
            void api.window.showInformationMessage('Open the give.application.v1 JSON file and its Give sources first.');
            return;
        }
        const manifest = options?.manifest ? open.find(d => d.uri.toString() === options.manifest.toString()) :
            (await api.window.showQuickPick(open.map(doc => ({
                label:path.basename(doc.fileName), description:doc.fileName, doc
            })), {title:'Give · Select the open application manifest'}))?.doc;
        if (!manifest || manifest.isClosed) return;
        return bindPackage(false, options?.sources, manifest);
    }
    function invalidate(doc) {
        runHistory.forget(doc);
        const dirtyPin = doc.isDirty && profiles.binding?.pins.some(pin => pin.uri.fsPath === doc.uri.fsPath);
        if (application !== doc && !dirtyPin) return;
        application = undefined;
        if (profiles.members.size) return bindPackage(true);
    }
    // Serialize binding changes. A delayed pin notification can retire
    // only its own selection, never a successful replacement.
    let changes = Promise.resolve();
    function openMembers(manifest, library) {
        return api.workspace.textDocuments.filter(doc => !doc.isClosed && doc.languageId === 'monadsharp' &&
            doc.uri.scheme === 'file' && !doc.uri.authority && doc.uri.fsPath.endsWith('.gv') &&
            profiles.selection(doc) === 'auto' && (manifest || library || !profiles.projects.has(doc)));
    }
    async function bindPackage(detach, uris, manifest, library, expected) {
        // Never make a stale pin wait behind an interactive picker. Validate
        // the selected documents again when it is their turn to bind.
        if (!detach && !uris && api.workspace.isTrusted && !api.env.remoteName) {
            const choices = openMembers(manifest,library).map(doc => ({
                label:path.basename(doc.fileName),description:doc.fileName,
                picked:profiles.members.has(doc),uri:doc.uri
            }));
            if (choices.length) {
                const picks = await api.window.showQuickPick(choices, {
                    title:manifest ? 'Give · Select open parts, libraries and optional service sources' :
                        'Give · Select all source files for this package',canPickMany:true
                });
                if (!picks) return;
                uris = picks.map(p => p.uri);
            }
        }
        const pending = () => bind(detach,uris,manifest,library,expected);
        changes = changes.then(pending,pending);
        return changes;
    }
    function withdrawPin(binding) {
        return bindPackage(true, undefined, undefined, undefined, binding);
    }
    async function bind(detach, uris, manifest, library, expected) {
        if (expected && profiles.binding !== expected) return;
        try {
            if (!api.workspace.isTrusted || api.env.remoteName) throw new Error('Use a trusted local workspace.');
            const open = openMembers(manifest,library);
            let docs = [];
            if (!detach) {
                if (!open.length) throw new Error(manifest || library ? 'Open the selected .gv sources in Auto.' :
                    'Open .gv sources in Auto without adjacent project manifests.');
                docs = (uris ?? []).map(uri => open.find(d => d.uri.toString() === uri.toString()));
                if (docs.some(d => !d)) throw new Error('Select only open package sources.');
                if (docs.length < 1 || docs.length > 64) throw new Error('Select 1–64 open sources.');
                if (folder) {
                    if (!library || manifest || docs.length < 2 || docs.length > 16 ||
                        new Set(docs).size !== docs.length || docs.some(d=>d.isDirty))
                        throw new Error(require('./folderSession').sources);
                    for (const doc of docs) await folder.file(doc.uri);
                }
            }
            // Finish any sibling checks initiated by opening the tabs.
            // A late profile change would otherwise detach the new session.
            // Already bound documents are synchronized. Sending another
            // giveProject for them would discard the current application even
            // when the new selection turns out to be invalid.
            if (manifest || library) await Promise.all(docs.filter(d => !profiles.members.has(d)).map(sync));
            if (manifest && (manifest.isClosed || Buffer.byteLength(manifest.getText()) > 1 << 20))
                throw new Error('Select an open application manifest of at most 1 MiB.');
            const version = manifest?.version;
            const request = {textDocuments:docs.map(doc => ({uri:doc.uri.toString(),version:doc.version}))};
            if (manifest) request.application = {uri:manifest.uri.toString(), manifest:manifest.getText()};
            if (!detach && !manifest) request.library = library?.library ?? {modules:[],recordEntries:[]};
            folder?.check();
            const {id, ...reply} = await client.sendRequest('monadsharp/givePackage', request);
            folder?.check();
            safety.clear();
            profiles.clearPackage();
            application = manifest;
            if (manifest && (manifest.isClosed || manifest.version !== version)) {
                await bind(true);
                throw new Error('Application manifest changed. Bind the current version.');
            }
            if (docs.some(doc => doc.isClosed)) throw new Error('A member closed during binding. Reopen and bind again.');
            for (const doc of docs) profiles.members.add(doc);
            if (id) {
                const consoleCaller = docs.find(doc=>doc.uri.toString() === reply.consoleCaller);
                if (reply.consoleCaller !== undefined && (!consoleCaller || !profiles.isGive(consoleCaller))) {
                    await bind(true);
                    throw new Error('The selected Console project changed. Bind again.');
                }
                const binding = profiles.binding = {id,pins:library?.pins ?? [],views:library?.views,
                    consoleCaller,recordEntries:library?.library.recordEntries ?? []};
                try { await packageRun.watchPins(api, binding, withdrawPin); }
                catch (error) { await bind(true); throw error; }
            }
            await update();
            if (id && profiles.binding?.id !== id)
                throw new Error('Selection changed while binding. Bind the current documents.');
            api.window.setStatusBarMessage(expected ? 'Give module changed. Check the pin and bind again.' :
                detach ? 'Give package detached' : reply.valid ?
                reply.consoleCaller ? 'Give · Run Give on the bound Console main' :
                folder && reply.entries === 0 ? 'Give library checked · Test Component runs saved cases for a pure function' :
                'Give package · ' + reply.entries + ' entries' : 'Give package · check Problems',5000);
            return reply;
        } catch (error) { api.window.showErrorMessage('Give package · ' + error.message); }
    }
    require('./gettingStarted').register(api, context, editorFor, appPaths, sync, update.onDidChange);
    // Use the synchronized editor snapshot, including unsaved edits. The
    // server checks into a null stream. This command has no launcher path.
    const checking = new WeakSet();
    async function checkFrozen(target) {
        const doc = editorFor(target)?.document;
        if (!doc || doc.languageId !== 'monadsharp' || doc.uri.scheme !== 'file' || doc.uri.authority ||
            !/\.(gv|give)$/.test(doc.uri.fsPath) || !api.workspace.isTrusted || api.env.remoteName ||
            profiles.selection(doc) !== 'auto' || profiles.members.has(doc))
            throw new Error('Open a standalone .gv source in Auto in a trusted local workspace.');
        if (checking.has(doc)) return;
        const project = pending.get(doc);
        if (!project?.ready) throw new Error('Wait for project synchronization, then check again.');
        const current = profiles.guard(doc);
        const version = doc.version;
        const textDocument = {uri:doc.uri.toString(), version, selection:'auto'};
        checking.add(doc);
        try {
            const expectedManifest = profiles.projects.get(doc) ?? null;
            const result = await client.sendRequest('monadsharp/checkFrozen',{textDocument,expectedManifest});
            if (doc.isClosed || doc.version !== version || profiles.members.has(doc) || pending.get(doc) !== project)
                return;
            current();
            api.window.setStatusBarMessage(result.valid ?
                'Give · Checked ' + result.tables + ' frozen table' + (result.tables === 1 ? '' : 's') :
                'Give · Frozen table check failed. See Problems.',5000);
            return result;
        } finally { checking.delete(doc); }
    }
    // A virtual library is a read-only snapshot. It supports syntax coloring
    // and source breakpoints, but never enters the language server as an
    // editable file. No filename extension selects this language.
    function moduleText(uri) {
        if (uri.scheme === 'give-module' && uri.toString() === 'give-module:' + uri.path)
            return profiles.binding?.views?.get(uri.path);
    }
    async function colorModule(doc) {
        if (doc.languageId !== 'plaintext' || doc.uri.scheme !== 'give-module') return;
        const binding = profiles.binding;
        const text = moduleText(doc.uri);
        const pin = binding?.pins.find(p => doc.uri.path.startsWith('/' + p.sha256 + '/'));
        if (!pin || text !== doc.getText()) return;
        try {
            await packageRun.readPin(api,pin);
            if (profiles.binding === binding && !doc.isClosed && doc.languageId === 'plaintext' &&
                doc.getText() === text && moduleText(doc.uri) === text)
                await api.languages.setTextDocumentLanguage(doc,'give-pinned');
        } catch {
            // A disappearing view needs no editor. Replay checks bytes
            // independently before it can verify any source breakpoint.
        }
    }
    const watcher = api.workspace.createFileSystemWatcher('**/*.{gv,give}.json');
    context.subscriptions.push(
        {dispose:() => profiles.clearPackage()},
        api.workspace.registerTextDocumentContentProvider('give-module', {
            provideTextDocumentContent:moduleText
        }),
        api.commands.registerCommand('monadsharp.explainDivisionSafety', async () => {
            const doc = api.window.activeTextEditor?.document;
            try { return await safety.explain(doc,pending.get(doc)?.ready); }
            catch (error) { api.window.showErrorMessage('Give · ' + error.message); }
        }),
        api.commands.registerCommand('monadsharp.checkFrozen', async target => {
            try { return await checkFrozen(target); }
            catch (error) { api.window.showErrorMessage('Give · ' + error.message); }
        }),
        api.commands.registerCommand('monadsharp.bindGiveLibrary', async options => {
            try {
                if (folder && (options?.modules?.length || options?.recordEntries?.length))
                    throw new Error(require('./folderSession').sources);
                const selection = await packageRun.select(api,folder ? {modules:[],recordEntries:[]} : options);
                if (selection) return bindPackage(false,options?.sources,undefined,selection);
            } catch (error) { api.window.showErrorMessage('Give library · ' + error.message); }
        }),
        api.commands.registerCommand('monadsharp.replayGiveLinked', async options => {
            try {
                const doc = editorFor(options)?.document;
                return await require('./linkedReplay').record(api,context,appPaths,doc,options?.input,launchReplay);
            } catch (error) { void api.window.showErrorMessage('Give linked replay · ' + error.message); }
        }),
        api.commands.registerCommand('monadsharp.showGiveReplaySite', async () => {
            try { return await launchReplay.showSite(); }
            catch (error) { void api.window.showErrorMessage('Give linked replay · ' + error.message); }
        }),
        api.commands.registerCommand('monadsharp.runGivePackage', async options => {
            try {
                return await packageRun.run(api,context,client,appPaths,editorFor(options)?.document,options,read);
            } catch (error) { api.window.showErrorMessage('Give package · ' + error.message); }
        }),
        api.commands.registerCommand('monadsharp.bindGivePackage', uris => bindPackage(false, uris)),
        api.commands.registerCommand('monadsharp.bindGiveApplication', bindApplication),
        api.commands.registerCommand('monadsharp.detachGivePackage', () => bindPackage(true)),
        watcher, watcher.onDidChange(uri => changed(uri,true)), watcher.onDidCreate(uri => changed(uri,true)),
        watcher.onDidDelete(changed), api.workspace.onDidGrantWorkspaceTrust(refresh),
        client.onDidChangeState(e => { if (e.newState === running) return refresh(); }),
        api.workspace.onDidOpenTextDocument(d => d.uri.scheme === 'give-module' ? colorModule(d) : sync(d)),
        api.workspace.onDidSaveTextDocument(d => changed(d.uri)),
        api.workspace.onDidChangeTextDocument(e => {
            if (e.contentChanges.length) invalidate(e.document);
            return changed(e.document.uri);
        }),
        api.workspace.onDidCloseTextDocument(d => { invalidate(d); return changed(d.uri); }),
        ...Object.entries({runGive:false, replayGive:true, replayGiveBuild:'build', replayGiveRun:'last'})
            .map(([action,mode]) => api.commands.registerCommand('monadsharp.' + action, options =>
                runCommand(api, context, client, appPaths, editorFor(options)?.document, options?.input,
                    mode, messages, launchReplay))));
    return refresh();
}

const launching = new Set();

// Do not hold the launch lock while a notification is on screen. Retry is
// explicit and goes through all the normal trust, profile and saved checks.
async function recovery(api, doc, replay, message) {
    const retry = replay ? 'Retry Replay' : 'Retry Run';
    const action = await api.window.showErrorMessage('Give · ' + message, 'Show Problems', retry);
    if (action === 'Show Problems') await api.commands.executeCommand('workbench.actions.view.problems');
    if (action === retry && !doc.isClosed && api.window.visibleTextEditors.some(e=>e.document===doc))
        await api.commands.executeCommand(replay === 'build' ? 'monadsharp.replayGiveBuild' :
            replay ? 'monadsharp.replayGive' : 'monadsharp.runGive', doc.uri);
}

async function runCommand(api, context, client, appPaths, doc, input, replay, messages, launchReplay) {
    if (!doc || !profiles.isGive(doc)) {
        api.window.showErrorMessage('Give · ' + (profiles.isDraft(doc) ? profiles.draftHelp :
            'Open a saved Give v3 project in Auto.'));
        return;
    }
    const key = doc.uri.toString();
    const name = path.basename(doc.fileName);
    if (launching.has(key)) {
        api.window.showWarningMessage('Give · ' + name + ' is already running. See Output → Give.');
        return;
    }
    if (!replay) runHistory.forget(doc);
    let canceled = false, project;
    launching.add(key);
    try {
        if (replay === 'build' && profiles.canRecordBuild(doc))
            return await require('./linkedReplay').recordBuild(api,context,appPaths,doc,messages,launchReplay);
        const consoleMember = profiles.members.has(doc) && profiles.binding?.consoleCaller;
        if (consoleMember && replay && (replay !== 'last' || !profiles.canRecordBuild(doc)))
            throw new Error('Bound Console projects support Run Give. Replay is unavailable for this selection or command.');
        if (consoleMember) project = require('./consoleProject').select(api,context,doc,appPaths,!replay);
        const action = replay === 'last' ? 'Replay last run · ' : replay === 'build' ? 'Replay compiler evaluation · ' :
            replay ? 'Replay ' : 'Run ';
        const title = 'Give · ' + action + name;
        messages.appendLine(title + ' · Checking saved source and project…');
        if (replay !== 'last') messages.show(true);
        const run = await api.window.withProgress({location:api.ProgressLocation.Notification,title,cancellable:true},
            async (progress,token) => {
                try {
                    return await invoke(api,context,client,appPaths,doc,input,replay,token,message => {
                        progress.report({message});
                        messages.appendLine(name + ' · ' + message);
                    },project);
                } finally { canceled = token.isCancellationRequested; }
            });
        if (canceled || !run) {
            messages.appendLine(name + ' · Canceled.');
            return;
        }
        if (replay === 'last') {
            messages.appendLine(name + (run.trace.inputRun ? ' · Recorded package operations.' :
                run.trace.recorded ? ' · Recorded operation order and separate process I/O.' :
                ' · Recorded process I/O only.') + ' No new run.');
            const linked = runHistory.session(run.trace);
            let launched;
            try {
                launched=await launchReplay(doc,run.trace,linked);
                return launched;
            } finally { if (!launched) linked?.dispose(); }
        }
        const {result,consoleApp,exit} = run;
        if (consoleApp) {
            writeConsole(messages,result);
            messages.appendLine('Process exited with status ' + exit);
            messages.show(true);
            return result;
        }
        if (replay === 'build') {
            const trace = JSON.parse(result);
            if (trace.stage !== 'compiler') throw new Error('Expected a Give compiler recording.');
            const d = trace.diagnostic;
            if (d) messages.appendLine(name + ' · ' + d.code + ' at ' + d.line + ':' + d.column);
            if (!trace.events.length)
                throw new Error(d ? 'No evaluation recorded. See Problems and Output → Give.' :
                    'No constant initializers were evaluated in this file.');
            messages.appendLine(name + ' · Compiler evaluation' + (trace.truncated ? ' (truncated prefix)' : '') +
                ' · main was not run.');
            return await launchReplay(doc, trace);
        }
        messages.appendLine(name + ' · Completed.');
        if (replay) {
            const trace = JSON.parse(result);
            if (!trace || trace.application || trace.stage !== undefined ||
                Array.isArray(trace.activations) !== !!run.activations)
                throw new Error('Give scalar recording does not match the launcher response.');
            return await launchReplay(doc, trace);
        }
        const output = await api.workspace.openTextDocument({language:'json',content:result});
        await api.window.showTextDocument(output,{viewColumn:api.ViewColumn.Beside,preview:false,preserveFocus:true});
        return result;
    } catch (error) {
        if (canceled) { messages.appendLine(name + ' · Canceled.'); return; }
        if (context.extensionMode === api.ExtensionMode.Test) console.error(error.message);
        if (error.consoleOutput) writeConsole(messages,error.consoleOutput);
        messages.appendLine(name + ' · ' + error.message);
        if (replay === 'last') {
            void api.window.showErrorMessage('Give · ' + error.message);
            return;
        }
        messages.show(true);
        void recovery(api,doc,replay,error.message).catch(e=>messages.appendLine(name + ' · ' + e.message));
    } finally {
        project?.dispose();
        launching.delete(key);
    }
}

function writeConsole(messages,result) {
    messages.append(result);
    if (result && !result.endsWith('\n')) messages.appendLine('');
}

// Bound only the server request. Waiting for user input has no deadline, and
// a late server reply must never continue into the launcher.
async function entry(client, params, token, method='monadsharp/profile') {
    let timer, cancel;
    try {
        return await Promise.race([client.sendRequest(method,params,token), new Promise((_,reject) => {
            cancel = token.onCancellationRequested(()=>reject(new Error('Give launch canceled.')));
            timer = setTimeout(() => reject(new Error('Give language server timed out. Reload the window and retry.')),30000);
        })]);
    } finally { clearTimeout(timer); cancel?.dispose(); }
}

// Run and replay validate the same saved source, project and profile before
// executing. Reject a stale capture even if the child exited successfully.
async function invoke(api, context, client, appPaths, doc, supplied, replay, token, report, project) {
    const folder = require('./folderSession').get(context);
    if (replay === 'last' && folder) {
        folder.check();
        const trace = await runHistory.inputSnapshot(doc);
        folder.check();
        return {trace};
    }
    const version = doc.version;
    const check = project ? null : profiles.guard(doc,'give');
    if (project) await project.check();
    const {source,cwd} = project ? {} : await appPaths(api,context,doc,{give:true});
    const manifest = profiles.projects.get(doc);
    if (token.isCancellationRequested) return;
    if (replay === 'last') {
        if (project) return {trace:await runHistory.snapshot(api,doc,manifest,true)};
        await saved();
        if (token.isCancellationRequested) return;
        const trace = await runHistory.snapshot(api,doc,manifest);
        await saved();
        return {trace};
    }
    // The ordinary entry check rejects failing initializers before a replay
    // can see them. Build recording needs no runtime entry or arguments.
    const reply = project ? await entry(client,project.request,token,'monadsharp/giveConsolePlan') :
        replay === 'build' ? {inputs:0,consoleApp:false} : await entry(client,{
        textDocument:{uri:doc.uri.toString(),version,selection:'auto'},expectedManifest:manifest,describeEntry:true
    },token);
    if (token.isCancellationRequested) return;
    const binding = project ? project.decode(reply) : reply;
    if (project) await project.check();
    if (binding.consoleApp && replay)
        throw new Error('Use Run Give, then Give: Replay Last Run to inspect Console operations. Scalar replay requires a pure scalar plan.');
    if (binding.inputs > 1) throw new Error('Run supports main with zero or one input.');
    if (supplied == null && binding.inputs !== 0) report('Waiting for input…');
    const input = replay === 'build' ? '' : supplied ?? (binding.inputs === 0 ? '' :
        await api.window.showInputBox({prompt:'Give input · one UTF-8 line'},token));
    if (input === undefined) return;
    if (typeof input !== 'string' || Buffer.byteLength(input) > 1048576 || /[\uD800-\uDFFF]/u.test(input))
        throw new Error('Expected UTF-8 input up to 1 MiB.');
    const interactive = !replay && binding.consoleApp && binding.consoleInput && supplied == null;
    if (project) return project.run(binding,input,interactive,token,report);
    async function saved() {
        const stat = await fs.lstat(source);
        if (!stat.isFile() || stat.size > 1048576 || await fs.realpath(source) !== source)
            throw new Error('Expected a local Give source up to 1 MiB.');
        const disk = await fs.readFile(source,'utf8');
        const current = await read(api,doc);
        if (!current) throw new Error('Save a valid adjacent project first.');
        const savedManifest = (await fs.readFile(source + '.json','utf8')).replace(/^\uFEFF/,'');
        check();
        if (!api.workspace.isTrusted || current !== savedManifest || current !== manifest || doc.version !== version || doc.isDirty ||
            sibling(api,doc)?.isDirty || disk.replace(/^\uFEFF/,'') !== doc.getText())
            throw new Error('Save the source and project, then run again.');
    }
    await saved();
    if (token.isCancellationRequested) return;
    report('Starting give ' + (replay === 'build' ? 'build-trace' : replay ? 'trace' : 'run') + ' · building if needed…');
    if (interactive) report('Use the Give terminal for input. Enter submits a line. Ctrl+D sends EOF.');
    const capture = !replay ? runHistory.capture() : undefined;
    const connect = interactive ? (stdin,stop)=>giveTerminal(api,path.basename(source),stdin,stop,capture) : undefined;
    let run;
    try {
        run = await launch({cwd,source,extensionPath:context.extensionPath,
            replay,consoleApp:binding.consoleApp,input,...(connect ? {connect} : {})},token,undefined,capture);
    } catch (error) {
        if (capture && !token.isCancellationRequested) {
            await saved();
            capture.failure(doc,manifest,binding);
        }
        throw error;
    }
    const {result,exit}=run;
    await saved();
    if (!token.isCancellationRequested) capture?.complete(doc,manifest,binding,exit,result);
    return {...run, consoleApp:binding.consoleApp};
}

module.exports = {setup, runCommand, projectSync};
