// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const fs = require('node:fs/promises');
const path = require('node:path');
const os = require('node:os');
const {createHash} = require('node:crypto');
const {execFile} = require('node:child_process');
const profiles = require('./profile');

async function readPin(api, {uri, sha256}) {
    if (uri.scheme !== 'file' || uri.authority || !/^[a-f0-9]{64}$/.test(sha256))
        throw new Error('Select a local module and its expected lowercase SHA-256.');
    const stat = await fs.lstat(uri.fsPath);
    if (!stat.isFile() || stat.size > 4 << 20 || await fs.realpath(uri.fsPath) !== uri.fsPath)
        throw new Error('Select a regular local module up to 4 MiB.');
    const bytes = await fs.readFile(uri.fsPath);
    if (api.workspace.textDocuments.some(d => d.isDirty && d.uri.fsPath === uri.fsPath) ||
        createHash('sha256').update(bytes).digest('hex') !== sha256)
        throw new Error('Unsaved or incorrect module pin for ' + path.basename(uri.fsPath) + '. Check the artifact and rebind.');
    return bytes;
}

// A selected module may live outside the workspace. Watch just its parent
// directory, filter to the actual pin and compare bytes again. Run performs
// its own checks regardless of whether a file notification arrived.
async function watchPins(api, binding, withdraw) {
    if (!binding.pins.length) return;
    const byFile = new Map(binding.pins.map(pin => [pin.uri.fsPath, pin]));
    const watchers = [];
    let disposed = false;
    binding.dispose = () => {
        disposed = true;
        for (const listener of watchers.splice(0)) listener.dispose();
    };
    async function changed(uri) {
        const pin = byFile.get(uri.fsPath);
        if (!pin || disposed) return;
        try { await readPin(api, pin); }
        catch {
            if (disposed) return;
            binding.dispose();
            withdraw(binding);
        }
    }
    try {
        const directories = new Set([...byFile.keys()].map(file => path.dirname(file)));
        for (const directory of directories) {
            const scope = new api.RelativePattern(api.Uri.file(directory), '*');
            const watcher = api.workspace.createFileSystemWatcher(scope);
            watchers.push(watcher, watcher.onDidCreate(changed), watcher.onDidChange(changed),
                watcher.onDidDelete(changed));
        }
        // A file may already have changed while the server was binding.
        for (const pin of binding.pins) await readPin(api, pin);
    } catch (error) {
        binding.dispose();
        throw error;
    }
}

async function select(api, options) {
    if (!api.workspace.isTrusted || api.env.remoteName) throw new Error('Use a trusted local workspace.');
    let pins = options?.modules;
    if (!pins) {
        const choice = await api.window.showQuickPick(['Add pinned modules', 'Use sources only'],
            {title:'Give · Library dependencies'});
        if (!choice) return;
        pins = [];
        if (choice === 'Add pinned modules') {
            const files = await api.window.showOpenDialog({canSelectMany:true, title:'Give · Select compiled Give libraries'});
            if (!files) return;
            for (const uri of files) {
                const sha256 = await api.window.showInputBox({prompt:'Expected SHA-256 for ' + path.basename(uri.fsPath)});
                if (sha256 === undefined) return;
                pins.push({uri, sha256});
            }
        }
    }
    let recordEntries = options?.recordEntries;
    if (!recordEntries) {
        const input = await api.window.showInputBox({
            prompt:'Qualified record entries separated by commas, or leave blank for scalar entries'});
        if (input === undefined) return;
        recordEntries = input.trim() ? input.split(',').map(s => s.trim()) : [];
    }
    if (pins.length > 63 || recordEntries.length > 1024 || recordEntries.some(n => !n || n.length > 512))
        throw new Error('Select up to 63 modules and 1024 qualified record entries.');
    // Capture the expected digest independently of the caller's options.
    pins = pins.map(({uri,sha256}) => ({uri,sha256}));
    const modules = [], views = new Map();
    let total = 0;
    for (const pin of pins) {
        const bytes = await readPin(api, pin);
        if ((total += bytes.length) > 8 << 20) throw new Error('Select at most 8 MiB of modules.');
        const {sources} = JSON.parse(bytes.toString('utf8'));
        if (!Array.isArray(sources) || sources.length > 64) throw new Error('Expected a scoped Give module.');
        sources.forEach((text, i) => views.set('/' + pin.sha256 + '/' + i + '.gv.txt', text));
        modules.push({sha256:pin.sha256, bytes:bytes.toString('base64')});
    }
    return {pins, views, library:{modules, recordEntries}};
}

// Keep integer tokens intact even for ulong values outside JS precision.
// Only the trusted checkout launcher receives the verified temporary plan.
async function serve(cwd, plan, entry, args, check) {
    if (!plan.entries.includes(entry)) throw new Error('Select a current public entry.');
    if (typeof args !== 'string' || Buffer.byteLength(args) > 1 << 20 ||
        /[\r\n\uD800-\uDFFF]/u.test(args) || !Array.isArray(JSON.parse(args)))
        throw new Error('Enter one JSON array of arguments on a single line.');
    const frame = '{"id":"editor","entry":' + JSON.stringify(entry) + ',"args":' + args + '}\n';
    if (Buffer.byteLength(frame) > 1 << 20) throw new Error('Request exceeds 1 MiB.');
    const dir = await fs.mkdtemp(path.join(os.tmpdir(),'give-package-'));
    try {
        const file = path.join(dir,'package.json');
        await fs.writeFile(file,Buffer.from(plan.bytes,'base64'),{mode:0o600,flag:'wx'});
        await check();
        return await new Promise((resolve,reject) => {
            const child = execFile(path.join(cwd,'give'),['serve',file,'--checked'],
                {cwd,shell:false,timeout:120000,maxBuffer:4 << 20}, (error,stdout,stderr) => {
                    if (error) return reject(new Error((stderr || error.message).slice(-1500)));
                    resolve(stdout);
                });
            child.stdin.on('error',e => { if (e.code !== 'EPIPE') reject(e); });
            child.stdin.end(frame,'utf8');
        });
    } finally { await fs.rm(dir,{recursive:true,force:true}); }
}

async function run(api, context, client, appPaths, doc, options, read) {
    const binding = profiles.binding;
    if (!binding || !profiles.members.has(doc)) throw new Error('Bind a source package or library consumer first.');
    if (binding.consoleCaller) throw new Error('Use Run Give on the bound Console main.');
    const members = [...profiles.members].map(doc => ({doc, version:doc.version, guard:profiles.guard(doc)}));
    function current() {
        if (!api.workspace.isTrusted || api.env.remoteName || profiles.binding !== binding ||
            members.some(m => !profiles.members.has(m.doc) || m.doc.version !== m.version))
            throw new Error('Package changed. Retry with the current selection.');
        for (const m of members) m.guard();
    }
    // Use the same checkout guard as project creation. Neither command
    // requires a saved sibling manifest for the selected document.
    const {cwd} = await appPaths(api,context,doc,{allowEdits:true,newProject:true});
    const check = async () => {
        current();
        for (const pin of binding.pins) await readPin(api,pin);
        for (const m of members)
            if (await read(api,m.doc) !== (profiles.projects.get(m.doc) ?? null))
                throw new Error('Adjacent project changed. Bind again.');
        current();
    };
    const textDocuments = members.map(m => ({uri:m.doc.uri.toString(), version:m.version}));
    const plan = await client.sendRequest('monadsharp/givePackagePlan',{id:binding.id,textDocuments});
    current();
    const entry = options?.entry ?? (plan.entries.length === 1 ? plan.entries[0] :
        await api.window.showQuickPick(plan.entries,{title:'Give · Select a package entry'}));
    if (!entry) return;
    const input = options?.input ?? await api.window.showInputBox({prompt:entry + ' · JSON argument array',value:'[]'});
    if (input === undefined) return;
    const result = await serve(cwd,plan,entry,input,check);
    await check();
    const output = await api.workspace.openTextDocument({language:'json',content:result});
    current();
    await api.window.showTextDocument(output,{viewColumn:api.ViewColumn.Beside,preview:false,preserveFocus:true});
    return result;
}

module.exports = {select, run, watchPins, readPin};
