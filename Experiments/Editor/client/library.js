// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const fs = require('node:fs/promises');
const path = require('node:path');

// Resolve only ordinary files in the active directory. The server receives
// buffer snapshots and never resolves paths or executes user code.
async function manifest(api, doc) {
    if (!api.workspace.isTrusted || api.env.remoteName || doc.uri.scheme !== 'file' ||
        doc.uri.authority || !/\.(?:gv|give|msf)$/.test(doc.uri.fsPath)) return;
    const folder = path.dirname(doc.uri.fsPath);
    const files = (await fs.readdir(folder)).filter(name => name.endsWith('.msproj.json'));
    if (files.length > 16) return;
    let match;
    for (const name of files) {
        const file = path.join(folder, name);
        const stat = await fs.lstat(file);
        if (!stat.isFile() || stat.size > 65536) continue;
        const open = api.workspace.textDocuments.find(d => d.uri.fsPath === file);
        const text = open ? open.getText() : new TextDecoder('utf-8', {fatal:true}).decode(await fs.readFile(file));
        if (Buffer.byteLength(text) > 65536) continue;
        let root;
        try { root = JSON.parse(text.replace(/^\uFEFF/, '')); } catch { continue; }
        if (!Array.isArray(root?.sources) || root.imports?.length || root.sources.length > 256 ||
            !root.sources.every(n => typeof n === 'string' && /^(?:\.\/)?[^/\\:]+\.(?:gv|give|msf)$/.test(n)) ||
            !root.sources.some(n => path.join(folder, n) === doc.uri.fsPath)) continue;
        if (match) return;
        match = { file, text, paths:root.sources };
    }
    if (!match) return;
    const sources = [];
    let remaining = 1024 * 1024;
    for (const name of match.paths) {
        const file = path.join(folder, name);
        const stat = await fs.lstat(file);
        if (!stat.isFile()) return;
        const open = api.workspace.textDocuments.find(d => !d.isClosed && d.uri.scheme === 'file' && d.uri.fsPath === file);
        if (!open && stat.size > remaining) return;
        const text = open ? open.getText() : new TextDecoder('utf-8', {fatal:true}).decode(await fs.readFile(file));
        remaining -= Buffer.byteLength(text);
        if (remaining < 0) return;
        sources.push({path:name, uri:(open?.uri ?? api.Uri.file(file)).toString(), version:open?.version ?? null, text});
    }
    return {file:match.file, text:match.text, sources};
}

function same(a, b) {
    return b && a.file === b.file && a.text === b.text && a.sources.length === b.sources.length &&
        a.sources.every((s,i) => s.path === b.sources[i].path && s.uri === b.sources[i].uri &&
            s.text === b.sources[i].text && s.version === b.sources[i].version);
}

const scopeRules = [
    'Reuse the provider scope for the same receiver.',
    'Distinct receiver names require distinct scopes within an invocation.',
    'Match groups as a set and claim them together until the task settles.'
];

// The server supplies the immediate predecessors. Find completion roots separately:
// each receiver group has its own tail, and several groups may share one slot.
function describe(entry, call) {
    const label = [entry.name, ...call.callSites.map(s => s.name), call.name].join(' → ');
    const slot = 'slot ' + call.id;
    if (call.effect !== 'ordered') return {label, summary:slot + ' · ' + call.effect, rules:[]};

    const chain = entry.calls.filter(c => c.effect === 'ordered' && c.resource === call.resource);
    const groups = call.groups;
    const summary = slot + ' · ordered on ' + call.resource + (groups ? ' · groups ' + groups.join(', ') : '');
    const ids = groups ? call.predecessors : call.previous === null ? [] : [call.previous];
    const previous = ids?.map(id => chain.find(c => c.id === id && c.id < call.id));
    const tails = groups ? groups.map(group => chain.findLast(c => c.groups?.includes(group))?.id)
        : [chain.at(-1).id];
    const roots = [...new Set(tails)].sort((a, b) => a - b);
    if (!call.resource || !previous || previous.some(c => !c) || !roots.length ||
        !roots.every(id => entry.roots?.includes(id)))
        return {label, summary, rules:['Ordering information unavailable']};

    const rules = [];
    if (previous.length) {
        const names = previous.map(c => c.id + ' (' + c.name + ')').join(', ');
        rules.push('Previous ' + (previous.length === 1 ? 'slot ' : 'slots ') + names +
            ' must succeed or skip before guards');
    } else rules.push(groups ? 'First in these groups' : 'First on this resource');
    rules.push(entry.roots.includes(call.id) ? 'Completion required directly'
        : 'Completion required via ' + (roots.length === 1 ? 'slot ' : 'slots ') + roots.join(', '));
    if (call.guards.length) rules.push('Guarded call may skip');
    if (call.after.length) rules.push('After guards, require success or skip of slots ' + call.after.join(', '));
    if (groups) rules.push(...scopeRules);
    return {label, summary, rules};
}

function setup(api, context, getClient) {
    const current = new Map();
    const pending = new Map();
    function forget(doc) {
        current.delete(doc.uri.toString());
        pending.delete(doc.uri.toString());
    }
    context.subscriptions.push(api.workspace.onDidCloseTextDocument(forget));
    const toRange = r => new api.Range(r.start.line, r.start.character, r.end.line, r.end.character);

    async function analyze(doc) {
        const version = doc.version;
        const uri = doc.uri.toString();
        const project = await manifest(api, doc);
        if (!project || doc.isClosed || doc.version !== version) return;
        const result = await getClient().sendRequest('monadsharp/explainLibrary', {
            textDocument:{ uri, version }, manifest:project.text, sources:project.sources
        });
        if (result.version !== version || result.uri !== uri || !same(project, await manifest(api, doc)) ||
            doc.isClosed || doc.version !== version) return;
        return {result, project};
    }

    function handleDiagnostics(uri, diagnostics, next) {
        const key = uri.toString();
        const doc = api.workspace.textDocuments.find(d => d.uri.toString() === key);
        if (!doc || doc.isClosed || doc.uri.scheme !== 'file') return next(uri, diagnostics);
        if (require('./profile').selection(doc) !== 'auto' || require('./profile').isGive(doc)) {
            forget(doc);
            return next(uri, diagnostics);
        }
        const request = { doc, diagnostics, next, version:doc.version };
        pending.set(key, request);
        current.delete(key);
        const active = () => !doc.isClosed && pending.get(key) === request && doc.version === request.version;
        analyze(doc).then(snapshot => {
            const result = snapshot?.result;
            if (!active()) return;
            if (!result || result.diagnostics.some(d => d.target !== 'source')) return next(uri, diagnostics);
            current.set(key, result);
            next(uri, result.diagnostics.filter(d => d.uri === key).map(d => {
                const item = new api.Diagnostic(toRange(d.range), d.message,
                    d.range.start.line === doc.lineCount - 1 && doc.offsetAt(toRange(d.range).start) === doc.getText().length
                        ? api.DiagnosticSeverity.Information : api.DiagnosticSeverity.Error);
                item.code = d.code;
                item.source = 'MonadSharp Library';
                return item;
            }));
        }).catch(() => { if (active()) next(uri, diagnostics); });
    }

    function refresh(file) {
        if (file.scheme !== 'file' || !/\.(msproj\.json|msf|gv|give)$/.test(file.fsPath)) return;
        for (const {doc, diagnostics, next} of [...pending.values()])
            if (!doc.isClosed && file.fsPath !== doc.uri.fsPath && path.dirname(doc.uri.fsPath) === path.dirname(file.fsPath))
                handleDiagnostics(doc.uri, diagnostics, next);
    }
    const watcher = api.workspace.createFileSystemWatcher('**/*.{msproj.json,msf,gv,give}');
    context.subscriptions.push(watcher, watcher.onDidChange(refresh), watcher.onDidCreate(refresh),
        watcher.onDidDelete(refresh), api.workspace.onDidOpenTextDocument(d => refresh(d.uri)), api.workspace.onDidChangeTextDocument(e => refresh(e.document.uri)),
        api.workspace.onDidCloseTextDocument(d => refresh(d.uri)));

    const local = {language:'monadsharp',scheme:'file'};
    function symbol(doc, position) {
        const uri = doc.uri.toString();
        const result = current.get(uri);
        if (result?.version !== doc.version || !api.workspace.isTrusted) return;
        const offset = doc.offsetAt(position);
        const contains = site => site.uri === uri && offset >= site.span.start && offset < site.span.end;
        return result.definitions?.find(d => contains(d) || d.uses.some(contains));
    }
    const location = site => new api.Location(api.Uri.parse(site.uri), toRange(site.range));
    context.subscriptions.push(api.languages.registerDefinitionProvider(local, {
        provideDefinition(doc, position) {
            const target = symbol(doc, position);
            if (target && target.uri !== doc.uri.toString()) return location(target);
        }
    }), api.languages.registerReferenceProvider(local, {
        provideReferences(doc, position, options) {
            const target = symbol(doc, position);
            if (!target) return;
            const others = target.uses.filter(site => site.uri !== doc.uri.toString());
            if (options.includeDeclaration && target.uri !== doc.uri.toString()) others.unshift(target);
            return others.map(location);
        }
    }));

    context.subscriptions.push(api.languages.registerHoverProvider(local, {
        provideHover(doc, position) {
            const result = current.get(doc.uri.toString());
            if (result?.version !== doc.version || !api.workspace.isTrusted) return;
            const offset = doc.offsetAt(position);
            const lines = new Set();
            for (const entry of result.exports) for (const call of entry.calls) {
                if (call.uri !== doc.uri.toString() || offset < call.span.start || offset >= call.span.start + call.name.length) continue;
                const contract = result.imports.find(i => i.name === call.name);
                const {label, summary, rules} = describe(entry, call);
                lines.add('Static CLR calls · ' + contract.signature);
                lines.add([label + ' · ' + summary, ...rules].join('\n'));
            }
            if (lines.size) return new api.Hover(new api.MarkdownString().appendCodeblock([...lines].join('\n'), 'text'));
        }
    }));

    return {handleDiagnostics, async explain(editor) {
        const doc = editor.document;
        const {result, project} = await analyze(doc) ?? {};
        if (!result) throw new Error('Open a library with one matching .msproj.json and all source files in the same folder in a trusted local workspace.');
        if (!result.complete) throw new Error(result.diagnostics[0]?.message || 'Incomplete library.');
        const items = result.exports.flatMap(entry => entry.calls.map(call => {
            const {label, summary, rules} = describe(entry, call);
            const file = path.basename(api.Uri.parse(call.uri).fsPath);
            const {line, character} = call.range.start;
            const signature = result.imports.find(i => i.name === call.name).signature;
            return {
                label, description:summary + ' · ' + file + ':' + (line + 1) + ':' + (character + 1),
                detail:[...rules, signature].join(' · '), uri:call.uri, range:toRange(call.range)
            };
        }));
        if (!items.length) { api.window.showInformationMessage('This library calls no CLR imports.'); return result; }
        const pick = await api.window.showQuickPick(items, {title:'MonadSharp · Static CLR calls by export',
            placeHolder:result.imports.some(i => i.groups)
                ? 'One provider scope per receiver · no aliases within a call · match group sets' : undefined,
            matchOnDescription:true, matchOnDetail:true});
        if (!pick) return;
        if (!same(project, await manifest(api, doc)) || doc.isClosed || doc.version !== result.version || api.window.activeTextEditor !== editor)
            throw new Error('Source changed. Inspect the library again.');
        const target = await api.workspace.openTextDocument(api.Uri.parse(pick.uri));
        const source = project.sources.find(s => s.uri === pick.uri);
        if (!source || target.getText() !== source.text || doc.isClosed || doc.version !== result.version)
            throw new Error('Source changed. Inspect the library again.');
        await api.window.showTextDocument(target, {selection:pick.range});
        return result;
    }};
}

module.exports = { setup };
