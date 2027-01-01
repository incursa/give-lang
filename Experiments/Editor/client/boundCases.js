// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const path = require('node:path');
const installed = require('./installedTools');
const runner = require('./giveRunner');
const history = require('./giveApplication');
const {selectCases,selectInput,casesChanged} = require('./linkedReplay');
const {integer,componentName} = require('./linkedLocations');

const unavailable = 'The bundled package runner is unavailable. Reopen the Give kit.';

function summary({entry,count,mismatch:m}) {
    if (m?.path) return entry+' · Case '+m.index+' of '+count+' ('+m.mode+') failed at '+m.path+
        '. Expected '+m.expected+', got '+m.actual+'.';
    if (m) return entry+' · Case '+m.index+' of '+count+' ('+m.mode+'), input '+m.input+
        ' failed. Expected '+m.expected+', got '+m.actual+'.';
    return 'PASS '+entry+' · '+count+(count === 1 ? ' case' : ' cases')+', checked and prepared.';
}

// A selection is only a suggestion. The language service can be mid-refresh,
// so require acceptance in the visible prompt and verify the public owner
// against the selected bytes in the bundled tool.
function suggestedFunction(editor,doc) {
    if (editor?.document !== doc || !editor.selection || editor.selection.isEmpty) return;
    const selected = doc.getText(editor.selection);
    if (componentName(selected)) return selected;
    if (/^[A-Za-z_]\w*$/.test(selected)) {
        const namespace = /^\s*namespace\s+([A-Za-z_]\w*(?:\.[A-Za-z_]\w*)*)\s*;/.exec(doc.getText());
        const name = namespace?.[1]+'.'+selected;
        if (namespace && componentName(name)) return name;
    }
}

// A test also checks the caller's suite. A one-off invocation always needs
// an accepted visible input. Neither path opens a server or a debugger.
function register(api,context,folder,messages) {
    const {window} = api;
    let active;
    context.subscriptions.push({dispose:()=>active?.cancel()},
        api.commands.registerCommand('monadsharp.testGiveBound',()=>execute('test')),
        api.commands.registerCommand('monadsharp.testGiveComponent',()=>execute('component')),
        api.commands.registerCommand('monadsharp.runGiveInput',suggestion=>execute('input',suggestion)));
    async function execute(action,suggestion) {
        const run = action === 'input';
        if (active) {
            void window.showWarningMessage('A Give command is running in this folder. Wait for it or cancel it.');
            return false;
        }
        const canceledText = run ? 'Run canceled.' : 'Testing canceled.';
        const label = run ? 'Give input · ' : 'Give tests · ';
        const doc = window.activeTextEditor?.document;
        const stop = active = new api.CancellationTokenSource();
        let selection, checking = false, expired = false, retained = false;
        try {
            folder.check();
            if (!doc) throw new Error('Open the saved caller and bind its library.');
            if (run) history.forget(doc);
            selection = run ? selectInput(api,doc) : selectCases(api,doc);
            const source = await folder.file(doc.uri);
            const libraries = [];
            for (const doc of selection.libraries) {
                const saved = await folder.file(doc.uri);
                if (saved !== doc.uri.fsPath) throw new Error(casesChanged);
                libraries.push(saved);
            }
            if (source !== doc.uri.fsPath) throw new Error(casesChanged);
            await selection.check();
            selection.attach(()=>{ expired = true; stop.cancel(); });
            checking = true;
            let input, component;
            if (action === 'component') {
                const hint = 'Enter a public function from '+path.basename(source)+' with its namespace, such as Sorter.Route.';
                component = await window.showInputBox({
                    title:'Give · Test Component', prompt:hint, placeHolder:'Namespace.Function',
                    value:suggestedFunction(window.activeTextEditor,doc),
                    validateInput:value=>componentName(value) ? undefined : hint
                },stop.token);
                await selection.check();
                if (component === undefined) { stop.cancel(); return false; }
                if (!componentName(component)) throw new Error(hint);
            }
            if (run) {
                const hint = 'Enter a signed decimal integer from −2147483648 to 2147483647.';
                if (suggestion !== undefined && !integer(suggestion)) throw new Error(hint);
                input = await window.showInputBox({
                    title:'Give · Run With Input', prompt:source+' · '+hint,
                    value:suggestion, validateInput:value=>integer(value) ? undefined : hint
                },stop.token);
                await selection.check();
                if (input === undefined) { stop.cancel(); return false; }
                if (!integer(input)) throw new Error(hint);
            }
            const result = await window.withProgress({location:api.ProgressLocation.Notification,
                title:run ? 'Give · Running '+path.basename(source) :
                    'Give · Testing '+path.basename(source)+'.tests.json',cancellable:true}, async (_,token) => {
                const cancel = token.onCancellationRequested(()=>stop.cancel());
                try {
                    if (token.isCancellationRequested) stop.cancel();
                    if (stop.token.isCancellationRequested) return;
                    const tools = await installed(context.extensionPath,'GiveLocalRequests.dll').catch(()=>null);
                    if (tools !== folder.tools) throw new Error(unavailable);
                    await selection.check();
                    if (stop.token.isCancellationRequested) return;
                    const [librarySource,...additional] = libraries;
                    return await runner.launch({folder,cwd:tools,source,librarySource,
                        ...(run ? {folderRun:true,input} : {folderTest:true}),
                        ...(component ? {component} : {}),
                        ...(additional.length ? {additional} : {})},stop.token);
                } finally { cancel.dispose(); }
            });
            await selection.check();
            folder.check();
            if (!result || stop.token.isCancellationRequested) throw new Error(canceledText);
            const reply = JSON.parse(result.result);
            if (run) {
                const report = selection.inputReport(reply,input);
                const message = report.entry+'('+input+') · '+(report.failure ?? report.result);
                messages.appendLine('Ran package SHA-256 · '+report.packageSha256+' · '+report.mode);
                retained = history.completeInput(doc,selection,reply);
                messages.appendLine(retained ? 'Replay Last Run is available on this saved caller.' :
                    'Replay unavailable. The run has no complete verified source recording.');
                messages.appendLine(source+' · '+message);
                if (report.failure) void window.showErrorMessage(message);
                else void window.showInformationMessage(message);
                return report;
            }
            const report = selection.caseReport(reply,component);
            const message = summary(report);
            if (component) messages.appendLine('Tested cases SHA-256 · '+reply.testsSha256);
            else {
                messages.appendLine('Tested package SHA-256 · '+report.packageSha256);
                messages.appendLine(report.planSha256 ? 'Linked scalar plan SHA-256 · '+report.planSha256 :
                    'Package tests only. Use Run With Input to record a case. Linked scalar replay and HTTP need a single scalar body.');
            }
            messages.appendLine(source+'.tests.json · '+message);
            if (report.mismatch) void window.showErrorMessage(message);
            else void window.showInformationMessage(message);
            return report;
        } catch (error) {
            // Suppress even compiler diagnostics if the suite was replaced.
            if (checking && !stop.token.isCancellationRequested) await selection.check().catch(()=>{});
            const canceled = stop.token.isCancellationRequested && !expired;
            const reason = expired ? casesChanged :
                canceled ? canceledText : error.message;
            messages.appendLine(label+reason);
            if (!canceled) void window.showErrorMessage(label+reason);
            return false;
        } finally {
            if (!retained) selection?.dispose();
            stop.dispose();
            active = undefined;
        }
    }
}

module.exports = {register};
