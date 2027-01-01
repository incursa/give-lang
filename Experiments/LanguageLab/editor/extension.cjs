// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const {execFile} = require('node:child_process');
const path = require('node:path');

const dll = path.resolve(__dirname, '../bin/Release/net10.0/LanguageLab.dll');
const selector = {language:'give-lab', scheme:'file'};
const key = doc => doc.uri.toString();

function inspect(documents, cursor, signal) {
    return new Promise((resolve, reject) => {
        const child = execFile('dotnet', [dll, 'buffers'], {
            signal, cwd:__dirname, timeout:30000, maxBuffer:8*1024*1024
        }, (error, stdout, stderr) => {
            if (signal.aborted) return resolve(null);
            if (error) return reject(new Error(stderr.trim() || error.message));
            try { resolve(JSON.parse(stdout)); } catch (e) { reject(e); }
        });
        // The reader can stop early on an oversized snapshot. The exit
        // callback reports the reason and handles a cancelled request.
        child.stdin.on('error', () => {});
        child.stdin.end(JSON.stringify({documents, cursor}));
    });
}

exports.activate = context => register(context, require('vscode'));

function register(context, vscode) {
    function range(location) {
        const start = new vscode.Position(location.line-1, location.column-1);
        return new vscode.Range(start, start.translate(0, location.length));
    }

    const api = vscode.languages;
    const problems = api.createDiagnosticCollection('Give Lab');
    let group = [], bindings = [], pending, timer, invalidConstant;
    function reset() {
        clearTimeout(timer);
        pending?.abort();
        bindings = [];
        invalidConstant = false;
        problems.clear();
    }

    const snapshot = () => group.map(doc => ({file:key(doc), text:doc.getText()}));
    async function check(explicit) {
        reset();
        const request = pending = new AbortController();
        try {
            const result = await inspect(snapshot(), null, request.signal);
            if (!result || request.signal.aborted) return;
            if (result.diagnostic) {
                const {code, message, location} = result.diagnostic;
                invalidConstant = code.startsWith('GV');
                const problem = new vscode.Diagnostic(range(location), message, vscode.DiagnosticSeverity.Error);
                problem.source = 'Give Lab';
                problem.code = code;
                problems.set(vscode.Uri.parse(location.file), [problem]);
                if (explicit) vscode.window.setStatusBarMessage('Give Lab · ' + message, 6000);
                return result;
            }
            // A constant can be named in an unspecialized generic body or
            // emitted many times. Use exactly one source binding per token.
            bindings = result.bindings.filter(b => b.use && b.declaration && !b.constant)
                .concat(result.sourceBindings ?? []);
            if (explicit) vscode.window.setStatusBarMessage('Give Lab · ' + result.entries.join(', '), 6000);
            return result;
        } catch (e) {
            if (!request.signal.aborted) void vscode.window.showErrorMessage('Give Lab · ' + e.message);
        }
    }

    function bound(doc, position) {
        if (!group.includes(doc)) return [];
        return bindings.filter(b => b.use.file === key(doc) && b.use.line === position.line + 1 &&
            b.use.column - 1 <= position.character && position.character < b.use.column - 1 + b.use.length);
    }

    context.subscriptions.push(problems, {dispose() { clearTimeout(timer); pending?.abort(); }},
        vscode.commands.registerCommand('giveLab.check', () => {
            const doc = vscode.window.activeTextEditor?.document;
            if (!doc || !api.match(selector, doc)) {
                void vscode.window.showInformationMessage('Open the application .gvx file first.');
                return;
            }
            // Only the explicitly open trial tabs. Opening another tab
            // never changes an existing binding until the next Check.
            const open = new Set(vscode.window.tabGroups.all.flatMap(g => g.tabs)
                .filter(tab => tab.input instanceof vscode.TabInputText).map(tab => tab.input.uri.toString()));
            group = [doc, ...vscode.workspace.textDocuments.filter(d =>
                d !== doc && api.match(selector, d) && open.has(key(d)))];
            return check(true);
        }),
        vscode.workspace.onDidChangeTextDocument(({document, contentChanges}) => {
            if (!group.includes(document) || !contentChanges.length) return;
            reset();
            timer = setTimeout(() => { void check(false); }, 180);
        }),
        vscode.workspace.onDidCloseTextDocument(doc => {
            if (group.includes(doc)) {
                reset();
                group = [];
            }
        }),
        api.registerDefinitionProvider(selector, {
            provideDefinition(doc, position) {
                const targets = new Map();
                for (const b of bound(doc, position)) {
                    for (const at of [b.requiredBy, b.declaration].filter(Boolean)) {
                        targets.set(JSON.stringify(at), new vscode.Location(vscode.Uri.parse(at.file), range(at)));
                    }
                }
                return Array.from(targets.values());
            }
        }),
        api.registerHoverProvider(selector, {
            provideHover(doc, position) {
                const choices = bound(doc, position);
                if (!choices.length) return;
                const text = new vscode.MarkdownString();
                for (const b of choices) {
                    if (b.constant) {
                        text.appendText(b.label + '\n');
                        continue;
                    }
                    const name = b.type ?? (b.property ? b.receiver + '.' + b.property :
                        b.function ? b.function + (b.argument ? '<' + b.argument + '>' : '') :
                        Object.hasOwn(b, 'constructor') ? b.constructor : b.target);
                    const kind = b.property ? b.resolution + ' in ' + b.origin : b.function ? 'function' : b.role ?? 'constructor';
                    const generic = b.generic ? (b.inferred ? ' · inferred' : ' · explicit') : '';
                    text.appendText(name + ' · ' + kind + generic + (b.constraint ? ' via ' + b.constraint : '') + '\n');
                }
                return new vscode.Hover(text, range(choices[0].use));
            }
        }),
        api.registerCompletionItemProvider(selector, {
            async provideCompletionItems(doc, position, token) {
                if (!group.includes(doc) || token.isCancellationRequested) return [];
                const documents = snapshot();
                const file = key(doc), source = documents.find(d => d.file === file);
                const cursor = doc.offsetAt(position);
                let offset = cursor;
                while (offset > 0 && /\w/.test(source.text[offset - 1])) offset--;
                const member = source.text[offset - 1] === '.';
                if (invalidConstant || (!member && offset === cursor &&
                    !/(?:\breturn|[=(,])\s*$/.test(source.text.slice(0, cursor)))) return [];
                const tail = source.text.slice(cursor).replace(/^\w*/, '');
                const head = source.text.slice(0, offset);
                const placeholder = head.endsWith('>.') && !tail.trimStart().startsWith('(') ? 'Member()' : 'Member';
                source.text = head + placeholder + tail;
                const request = new AbortController();
                const cancelled = token.onCancellationRequested(() => request.abort());
                const version = group.map(d => d.version);
                const original = group;
                try {
                    const result = await inspect(documents, {file, offset}, request.signal);
                    if (token.isCancellationRequested || original !== group ||
                        group.some((d, i) => d.version !== version[i])) return [];
                    if (invalidConstant) return [];
                    if (!member) return Object.entries(result?.constants ?? {}).map(([name, detail]) => {
                        const item = new vscode.CompletionItem(name, vscode.CompletionItemKind.Constant);
                        item.detail = detail;
                        return item;
                    });
                    return (result?.suggestions ?? []).map(name =>
                        new vscode.CompletionItem(name, vscode.CompletionItemKind.Property));
                } catch { return []; }
                finally { cancelled.dispose(); }
            }
        }, '.'));
}

exports.register = register;
