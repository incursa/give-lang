// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const fs = require('node:fs/promises');
const path = require('node:path');
const {createHash} = require('node:crypto');
const profiles = require('./profile');
const catalog = require('./localRequests.json');
const {review} = require('./localReadTable');

const local = uri => uri?.scheme === 'file' && !uri.authority && !uri.query && !uri.fragment;
const digest = bytes => createHash('sha256').update(bytes).digest('hex');
const rebind = 'Save and bind the local application with its exact source files and pinned libraries.';
// Module set, source, manifest, read table and saved review, respectively.
const maxSnapshot = (16 << 20) + (1 << 20) + 16384 + 2 * 65536;

// A snapshot of the selected project only. No launch, host selection or approval here.
module.exports = async function project(api, context, client, update, running, appPaths, doc, onStale) {
    const workspace = api.workspace;
    const binding = profiles.binding;
    if (!binding?.id || !local(doc?.uri) || !profiles.members.has(doc)) throw new Error(rebind);
    const id = binding.id;
    const directory = path.dirname(doc.uri.fsPath);
    const matches = [];
    for (const registration of catalog) {
        if (registration.sources[0] !== path.basename(doc.uri.fsPath)) continue;
        for (const version of registration.versions) {
            const pins = Object.entries(version.pins);
            if (binding.pins?.length === pins.length && pins.every(([name, hash]) =>
                binding.pins.some(p => local(p.uri) && p.uri.fsPath === path.join(directory,name) &&
                    p.sha256 === hash))) matches.push({registration,version});
        }
    }
    if (!matches.length && binding.recordEntries?.length === 0 && profiles.members.size === 1 &&
        workspace.isTrusted && !api.env.remoteName && client.state === running)
        matches.push(await review(doc,binding));
    if (matches.length !== 1) throw new Error(rebind);
    const {registration, version} = matches[0];
    const inputs = Object.keys(registration.files).concat(Object.keys(version.pins));
    const hashes = Object.freeze({...registration.files,...version.pins,'application.json':version.package});
    const modules = Object.keys(version.pins);
    const {sources,recordEntries} = registration;
    const paths = new Map(inputs.map(name => [path.join(directory,name),name]));
    const selected = [...profiles.members].map(file => ({
        file, version:file.version, guard:profiles.guard(file), name:paths.get(file.uri.fsPath)
    }));
    const listeners = [];
    let closed = false, checkout;

    function dispose() {
        closed = true;
        for (const listener of listeners.splice(0)) listener.dispose();
    }
    function stale() {
        if (closed) return;
        dispose();
        onStale();
    }
    function current() {
        if (closed) throw new Error('Local project is no longer current. '+rebind);
        if (!workspace.isTrusted || api.env.remoteName || client.state !== running)
            throw new Error('Use a trusted local checkout with a running Give language server.');
        if (profiles.binding !== binding || binding.id !== id || profiles.members.size !== sources.length ||
            binding.recordEntries?.length !== recordEntries.length ||
            !recordEntries.every((entry,i) => binding.recordEntries[i] === entry) ||
            binding.pins?.length !== modules.length || !modules.every(name => binding.pins.some(pin =>
                local(pin.uri) && paths.get(pin.uri.fsPath) === name && pin.sha256 === hashes[name])))
            throw new Error(rebind);
        if (!sources.every(source => selected.some(member => member.name === source))) throw new Error(rebind);
        for (const {file,version,guard,name} of selected) {
            guard();
            if (!sources.includes(name) || !profiles.members.has(file) ||
                !workspace.textDocuments.includes(file) || !local(file.uri) || paths.get(file.uri.fsPath) !== name ||
                file.isUntitled || file.languageId !== 'monadsharp' || file.version !== version ||
                !profiles.isGive(file) || typeof profiles.projects.get(file) !== 'string' ||
                digest(profiles.projects.get(file)) !== hashes[name+'.json'])
                throw new Error(rebind);
        }
        // Include open JSON buffers. Even a dirty buffer identical to disk is ineligible.
        for (const file of workspace.textDocuments) {
            const name = local(file.uri) && paths.get(file.uri.fsPath);
            if (name && (file.isDirty || file.isClosed || digest(file.getText()) !== hashes[name]))
                throw new Error('Save and verify '+name+' before starting a request.');
        }
    }
    function refresh() {
        try { current(); } catch { stale(); }
    }
    function changed(uri) {
        if (local(uri) && paths.has(uri.fsPath)) stale();
    }
    async function verify(snapshot) {
        current();
        for (const {file} of selected) {
            const {cwd,source} = await appPaths(api,context,file,{give:true});
            current();
            checkout ??= cwd;
            if (!cwd || cwd !== checkout || source !== file.uri.fsPath) throw new Error(rebind);
        }
        let total = 0;
        for (const [file,name] of paths) {
            const stat = await fs.lstat(file);
            if (!stat.isFile() || stat.size > 4 << 20 || (total += stat.size) > maxSnapshot ||
                await fs.realpath(file) !== file)
                throw new Error('Expected a regular saved local file for '+name+'.');
            const bytes = await fs.readFile(file);
            if (digest(bytes) !== hashes[name]) throw new Error('Unexpected '+name+'. '+rebind);
            if (snapshot) snapshot[name] = bytes.toString('base64');
        }
    }
    async function check() {
        try { await verify(); current(); } catch (error) { stale(); throw error; }
    }

    try {
        current();
        const watcher = workspace.createFileSystemWatcher(new api.RelativePattern(
            api.Uri.file(directory),'{'+inputs.join(',')+'}'));
        listeners.push(watcher);
        listeners.push(watcher.onDidChange(changed));
        listeners.push(watcher.onDidCreate(changed));
        listeners.push(watcher.onDidDelete(changed));
        listeners.push(workspace.onDidChangeTextDocument(event => {
            if (event.contentChanges.length || event.document.isDirty) changed(event.document.uri);
        }));
        listeners.push(workspace.onDidOpenTextDocument(file => {
            if (local(file.uri) && paths.has(file.uri.fsPath)) refresh();
        }));
        listeners.push(workspace.onDidCloseTextDocument(file => changed(file.uri)));
        listeners.push(workspace.onDidChangeWorkspaceFolders(stale));
        listeners.push(client.onDidChangeState(event => { if (event.newState !== running) stale(); }));
        listeners.push(update.onDidChange(refresh));
        const files = {};
        await verify(files);
        current();
        return {check,dispose,files:Object.freeze(files),doc,registration,hashes};
    } catch (error) {
        dispose();
        throw error;
    }
};
