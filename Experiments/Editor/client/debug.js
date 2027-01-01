// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const path = require('node:path');
const { positions } = require('./debugState');
const { execFile, spawn } = require('node:child_process');
const build = require('node:util').promisify(execFile);

function hostOptions(config) {
    const options = [];
    if (config.record === true) options.push('--record');
    const inputs = config.inputs ?? {};
    if (typeof inputs !== 'object' || Array.isArray(inputs)) throw new Error('Expected an input object.');
    for (const [name, value] of Object.entries(inputs)) {
        if (!/^[A-Za-z_][A-Za-z_0-9]*$/.test(name) || !Number.isInteger(value) ||
            value < -2147483648 || value > 2147483647)
            throw new Error('Expected a named 32-bit integer input for ' + name);
        options.push(name + '=' + value);
    }
    if (config.maxReads !== undefined) {
        if (!Number.isInteger(config.maxReads) || config.maxReads < 1 || config.maxReads > 256)
            throw new Error('maxReads must be between 1 and 256.');
        options.push('--max-reads', String(config.maxReads));
    }
    for (const [name, option] of [['fail', '--fail'], ['ignoreCancel', '--ignore-cancel']]) {
        if (config[name] === undefined) continue;
        if (typeof config[name] !== 'string' || !/^[A-Za-z_][A-Za-z_0-9]*$/.test(config[name]))
            throw new Error('Expected a resource name for ' + name);
        options.push(option, config[name]);
    }
    return options;
}

// A graph occurrence may have multiple source sites. Rebuild on reverse steps,
// using just the observed prefix, never extrapolating from timer durations.
function activeIds(events, index) {
    const active = new Set();
    for (let i = 0; i <= index; i++) {
        const { id, kind } = events[i];
        if (kind === 'start') active.add(id);
        else if (kind !== 'cancel-request') active.delete(id);
    }
    return active;
}

function activeLines(program, events, index) {
    const active = activeIds(events, index);
    const lines = new Map();
    for (const id of active) {
        const site = program.sites[id];
        if (!site) continue;
        for (const line of new Set([site.line, ...site.callLines])) {
            if (!lines.has(line)) lines.set(line, []);
            lines.get(line).push(id);
        }
    }
    return lines;
}

function activeSpans(program, events, index) {
    const files = new Map();
    for (const id of activeIds(events, index)) {
        for (const span of positions(program, id)) {
            if (!files.has(span.path)) files.set(span.path, new Map());
            const ranges = files.get(span.path);
            const key = [span.line, span.column, span.endLine, span.endColumn].join('/');
            if (!ranges.has(key)) ranges.set(key, { span, ids: new Set() });
            ranges.get(key).ids.add(id);
        }
    }
    return files;
}

function highlights(api, session) {
    const brush = api.window.createTextEditorDecorationType({
        backgroundColor: 'rgba(65, 148, 224, 0.15)',
        borderWidth: '0 0 0 2px', borderStyle: 'solid', borderColor: '#4194e0'
    });
    let snapshot;
    function render() {
        for (const editor of api.window.visibleTextEditors) {
            const doc = editor.document;
            const file = doc.uri.fsPath;
            const spans = snapshot?.files.get(file);
            const matches = spans && api.debug.activeDebugSession?.id === session.id &&
                doc.uri.scheme === 'file' && !doc.isDirty && doc.getText() === snapshot.documents[file];
            const ranges = matches ? Array.from(spans.values(), ({ span, ids }) => ({
                range: span.endLine ? new api.Range(span.line - 1, span.column - 1, span.endLine - 1, span.endColumn - 1)
                    : doc.lineAt(span.line - 1).range,
                hoverMessage: new api.MarkdownString().appendText('In progress · ' + [...ids].join(', '))
            })) : [];
            editor.setDecorations(brush, ranges);
        }
    }
    const disposables = [brush, api.window.onDidChangeVisibleTextEditors(render),
        api.debug.onDidChangeActiveDebugSession(render),
        api.workspace.onDidChangeTextDocument(e => {
            if (snapshot?.files.has(e.document.uri.fsPath)) render();
        })];
    let disposed = false;
    return {
        update(program, events, index) {
            if (disposed) return;
            snapshot = program ? { documents: program.documents, files: activeSpans(program, events, index) } : null;
            render();
        },
        dispose() {
            disposed = true;
            for (const d of disposables) d.dispose();
        }
    };
}

function register(api, context, appPaths, commandEditor) {
    const { DebugAdapter } = require('./debugAdapter');
    const defaults = { type: 'monadsharp', request: 'launch', name: 'Debug MonadSharp app', stopOnEntry: true };
    const updateTree = require('./executionTree').register(api, context);
    const factory = {
        createDebugAdapterDescriptor(session) {
            const marks = highlights(api, session);
            const launch = async config => {
                const opts = hostOptions(config);
                if (typeof config.program !== 'string' || !path.isAbsolute(config.program))
                    throw new Error('Choose a saved local .gv program.');
                const doc = await api.workspace.openTextDocument(api.Uri.file(config.program));
                const checkProfile = require('./profile').guard(doc, 'integer');
                const version = doc.version;
                const { cwd, source, manifest } = await appPaths(api, context, doc);
                function checkSaved() {
                    checkProfile();
                    if (doc.isClosed || doc.isDirty || doc.version !== version ||
                        api.workspace.textDocuments.some(d => d.isDirty && d.uri.fsPath === manifest))
                        throw new Error('Save both the source and manifest before debugging.');
                }
                checkSaved();
                try {
                    await build('dotnet', ['build', '-c', 'Release', 'Experiments/Apps/Apps.csproj'],
                        { cwd, shell: false, windowsHide: true });
                } catch (e) {
                    throw new Error('App host build failed. ' + (e.stdout || e.stderr || e.message).slice(-1600));
                }
                checkSaved();
                return spawn('dotnet', ['Experiments/Apps/bin/Release/net10.0/Apps.dll', 'debug', source, ...opts],
                    { cwd, stdio: 'pipe', shell: false, windowsHide: true });
            };
            const adapter = new DebugAdapter(api, launch, (program, events, index) => {
                marks.update(program, events, index);
                updateTree(session, program, events, index);
            });
            const handle = api.debug.onDidTerminateDebugSession(ended => {
                if (ended.id !== session.id) return;
                marks.dispose();
                handle.dispose();
            });
            return new api.DebugAdapterInlineImplementation(adapter);
        }
    };
    context.subscriptions.push(
        api.debug.registerDebugAdapterDescriptorFactory('monadsharp', factory),
        api.debug.registerDebugConfigurationProvider('monadsharp', {
            resolveDebugConfiguration(folder, config) {
                const doc = api.window.activeTextEditor?.document;
                if (!config.type && doc?.languageId !== 'monadsharp') return undefined;
                return { ...defaults, program: doc?.uri.fsPath, ...config };
            }
        }),
        ...['debugApp','recordApp'].map(action => api.commands.registerCommand('monadsharp.' + action, async target => {
            try {
                const doc = commandEditor(target)?.document;
                if (!doc) throw new Error('Open a saved app first.');
                const checkProfile = require('./profile').guard(doc, 'integer');
                await appPaths(api, context, doc);
                checkProfile();
                return await api.debug.startDebugging(api.workspace.getWorkspaceFolder(doc.uri),
                    { ...defaults, program: doc.uri.fsPath, record: action === 'recordApp' });
            } catch (e) {
                api.window.showErrorMessage('MonadSharp · ' + e.message);
                return false;
            }
        }))
    );
}

module.exports = { register, hostOptions, activeLines, highlights };
