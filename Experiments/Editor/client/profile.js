// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// An override belongs to an open document, including its unsaved edits.
// Object identity also invalidates old results after an A → B → A switch.
const states = new Map();
const projects = new Map();
const members = new Set();
function clearPackage() {
    for (const retire of module.exports.binding?.retire ?? []) retire();
    module.exports.binding?.dispose?.();
    members.clear();
    module.exports.binding = undefined;
}
const isGive = doc => selection(doc) === 'auto' && projects.has(doc);
// Recognize drafts before the asynchronous sibling lookup finishes. An
// explicit per-document override is still available for legacy scratch work.
const isDraft = doc => doc?.languageId === 'monadsharp' && selection(doc) === 'auto' &&
    !projects.has(doc) && !members.has(doc) && (doc.uri.scheme === 'untitled'
        ? !/\.msf$/i.test(doc.uri.fsPath) : doc.uri.scheme === 'file' && /\.(gv|give)$/.test(doc.uri.fsPath));
const draftHelp = 'Use Give: Create or Save as Give Project for this draft. For legacy code, select a MonadSharp profile.';
const choices = [
    { id:'auto', label:'Auto', description:'Detect from source and sibling projects' },
    { id:'integer', label:'Integer', description:'Run Reference or debug an app with a manifest' },
    { id:'text', label:'Text', description:'Straight-line text operations' },
    { id:'data', label:'Data', description:'Mixed data, deferred execution and inspection' }
];
const selection = doc => states.get(doc)?.id ?? 'auto';

function guard(doc, ...accepted) {
    const state = states.get(doc);
    const project = projects.get(doc);
    const check = () => {
        if (doc.isClosed || states.get(doc) !== state || state?.pending || projects.get(doc) !== project)
            throw new Error('Document or profile changed. Retry on the current selection.');
        if (accepted.length && isDraft(doc) && !accepted.includes('auto')) throw new Error(draftHelp);
        if (accepted.length && members.has(doc))
            throw new Error(module.exports.binding ? 'Use Run Open Package for a bound Give library consumer.' :
                'Use give package and give serve for the active application.');
        if (accepted.length && isGive(doc) && !accepted.includes('give'))
            throw new Error('Use Run Give for Give projects. The app debugger and legacy inspectors are unavailable.');
        if (accepted.length && selection(doc) !== 'auto' && !accepted.includes(selection(doc)))
            throw new Error('This command needs ' + accepted.join(' or ') +
                '. Use MonadSharp: Select Profile to change the current ' + selection(doc) + ' profile.');
    };
    check();
    return check;
}

// Failed bindings still have a selection. The compiler command needs
// those exact inputs so that it can show why a build stopped.
function canRecordBuild(doc) {
    const binding = module.exports.binding;
    return !!binding?.id && members.has(doc) && isGive(doc) &&
        (!binding.consoleCaller || binding.consoleCaller === doc) &&
        !binding.recordEntries?.length && members.size + binding.pins.length === 2;
}

function register(api, context, client, stopped, profileChanged) {
    const isolated = !!require('./folderSession').get(context);
    const changed = new api.EventEmitter();
    context.subscriptions.push(changed);
    const command = 'monadsharp.selectProfile';
    const status = api.window.createStatusBarItem(api.StatusBarAlignment.Right, 90);
    status.command = command;
    status.tooltip = 'Select the profile for this open document';
    function render() {
        const doc = api.window.activeTextEditor?.document;
        if (doc?.languageId !== 'monadsharp') return status.hide();
        status.text = members.has(doc) ? 'Give package · Auto' : isGive(doc) ? 'Give project · Auto' :
            isDraft(doc) ? 'Give draft · Auto' : 'MonadSharp · ' + choices.find(x => x.id === selection(doc)).label;
        status.show();
    }
    function update() {
        render();
        changed.fire();
        const paths = [...states].filter(([,s]) => s.id === 'text' || s.id === 'data').map(([doc]) => doc.uri.fsPath);
        // A service member has no standalone Run or Replay command, even
        // when a CLI project for the source is open beside it.
        const give = new Set([...projects.keys()].filter(isGive));
        const standalone = isolated ? [] : [...give].filter(doc => !members.has(doc)).map(doc => doc.uri.fsPath);
        const build = isolated ? [] : [...standalone, ...[...members].filter(canRecordBuild).map(doc => doc.uri.fsPath)];
        const caller = module.exports.binding?.consoleCaller;
        const packageFiles = module.exports.binding ? [...members].map(doc => doc.uri.fsPath) : [];
        for (const doc of members) give.add(doc);
        const overrides = [...states].filter(([,s]) => s.id !== 'auto').map(([doc]) => doc.uri.fsPath);
        return Promise.all([api.commands.executeCommand('setContext','monadsharp.overrideFiles',overrides),
            api.commands.executeCommand('setContext','monadsharp.giveFiles',[...give].map(doc => doc.uri.fsPath)),
            api.commands.executeCommand('setContext','monadsharp.standaloneGiveFiles',standalone),
            api.commands.executeCommand('setContext','monadsharp.buildGiveFiles',build),
            api.commands.executeCommand('setContext','monadsharp.runHistoryGiveFiles',
                isolated && !caller ? packageFiles :
                    !isolated && caller && canRecordBuild(caller) ? [...standalone,caller.uri.fsPath] : standalone),
            api.commands.executeCommand('setContext','monadsharp.runnableGiveFiles',
                !isolated && caller ? [...standalone,caller.uri.fsPath] : standalone),
            api.commands.executeCommand('setContext','monadsharp.givePackageFiles',isolated ? [] : packageFiles),
            api.commands.executeCommand('setContext','monadsharp.giveLibraryFiles',
                caller || (isolated && packageFiles.length !== 2) ? [] : packageFiles),
            api.commands.executeCommand('setContext','monadsharp.giveCaseFiles',
                isolated && !caller ? packageFiles : []),
            api.commands.executeCommand('setContext','monadsharp.textFiles',paths)]);
    }
    async function select(id) {
        const doc = api.window.activeTextEditor?.document;
        if (doc?.languageId !== 'monadsharp') throw new Error('Open a MonadSharp document first.');
        const version = doc.version;
        const check = guard(doc);
        if (id === undefined) {
            const pick = await api.window.showQuickPick(choices, {title:'MonadSharp · Select profile for this document'});
            if (!pick) return;
            id = pick.id;
        }
        if (!choices.some(x => x.id === id)) throw new Error('Unknown MonadSharp profile.');
        check();
        if (doc.version !== version || api.window.activeTextEditor?.document !== doc)
            throw new Error('Document changed while choosing a profile. Retry.');
        const previous = states.get(doc);
        const textDocument = { uri:doc.uri.toString(), version, selection:selection(doc) };
        const state = {id, pending:true};
        // The server publishes diagnostics before acknowledging the selection.
        states.set(doc,state);
        try {
            const reply = await client.sendRequest('monadsharp/selectProfile',{textDocument,profile:id});
            if (reply.uri !== textDocument.uri || reply.version !== version || reply.selection !== id ||
                (id !== 'auto' && reply.profile !== id) || states.get(doc) !== state || doc.isClosed)
                throw new Error('Profile response no longer matches this document.');
            if (members.has(doc)) clearPackage();
            state.pending = false;
            profileChanged(doc);
            return reply;
        } catch (error) {
            if (states.get(doc) === state) {
                if (previous) states.set(doc,previous);
                else states.delete(doc);
            }
            throw error;
        } finally { await update(); }
    }
    context.subscriptions.push(status, api.window.onDidChangeActiveTextEditor(render),
        api.workspace.onDidCloseTextDocument(doc => {
            const project = projects.delete(doc);
            const bound = members.has(doc);
            if (bound) clearPackage();
            if (states.delete(doc) || project || bound) return update();
        }),
        client.onDidChangeState(e => { if (e.newState === stopped) { states.clear(); clearPackage(); return update(); } }),
        api.commands.registerCommand(command, async id => {
            try { return await select(id); }
            catch (error) { api.window.showErrorMessage('MonadSharp · ' + error.message); }
        }));
    render();
    update.onDidChange = changed.event;
    return update;
}
module.exports = { register, selection, guard, projects, members, clearPackage, canRecordBuild, isGive, isDraft, draftHelp };
