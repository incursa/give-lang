// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// Only the isolated launcher writes this descriptor, beside the private
// extension's own code. Never look for tool paths in a workspace.
const fs = require('node:fs/promises');
const path = require('node:path');
const sessions = new WeakMap();
const message = 'Use the selected, trusted local Give folder. Reopen the folder session if it moved.';
const pair = 'Select one saved .gv caller and one saved library in this folder.';
const sources = 'Select one saved .gv caller and 1–15 different saved .gv library files in this folder. Use one library for linked scalar replay or HTTP.';

function inside(parent,file) {
    const name = path.relative(parent,file);
    return name && !path.isAbsolute(name) && name !== '..' && !name.startsWith('..'+path.sep);
}

async function regular(file) {
    return (await fs.lstat(file)).isFile() && await fs.realpath(file) === file;
}

async function configure(api,context) {
    const marker = path.join(context.extensionPath,'give-folder.json');
    let descriptor;
    try { descriptor = JSON.parse(await fs.readFile(marker,'utf8')); }
    catch (error) { if (error.code === 'ENOENT') return; throw error; }
    const {root,runtime} = descriptor;
    const server = path.join(context.extensionPath,'server');
    const tools = path.join(server,'tools');
    if (descriptor.schema !== 'give.folder.v1' || !path.isAbsolute(root) ||
        !path.isAbsolute(runtime) || path.basename(runtime) !== 'dotnet' ||
        inside(root,runtime) || inside(root,context.extensionPath) ||
        !await regular(runtime) || !await regular(path.join(server,'Monad.LanguageServer.dll')) ||
        !await regular(path.join(tools,'Monad.Library.dll'))) throw new Error(message);
    const original = await fs.lstat(root,{bigint:true});
    if (!original.isDirectory() || await fs.realpath(root) !== root) throw new Error(message);
    let changed = false;
    context.subscriptions.push(api.workspace.onDidChangeWorkspaceFolders(()=>{
        changed = true;
        require('./profile').clearPackage();
    }));
    function check() {
        const folders = api.workspace.workspaceFolders;
        if (changed || !api.workspace.isTrusted || api.env.remoteName || folders?.length !== 1 ||
            folders[0].uri.scheme !== 'file' || folders[0].uri.authority ||
            folders[0].uri.fsPath !== root) throw new Error(message);
    }
    async function file(uri,create=false) {
        check();
        const source = uri.fsPath;
        if (uri.scheme !== 'file' || uri.authority || uri.query || uri.fragment ||
            !source.endsWith('.gv') || !inside(root,source) || path.resolve(source) !== source)
            throw new Error(pair);
        const parent = path.dirname(source);
        const current = await fs.lstat(root,{bigint:true});
        if (current.dev !== original.dev || current.ino !== original.ino ||
            await fs.realpath(parent) !== parent || !(await fs.stat(parent)).isDirectory() ||
            (!create && !await regular(source))) throw new Error(message);
        check();
        return source;
    }
    const session=Object.freeze({runtime,server,tools,file,check});
    sessions.set(context,session);
    return session;
}

module.exports = {configure,get:context=>sessions.get(context),pair,sources};
