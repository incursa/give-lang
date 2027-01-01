// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const fs = require('node:fs/promises');
const os = require('node:os');
const path = require('node:path');
const execFile = require('node:util').promisify(require('node:child_process').execFile);
const profiles = require('./profile');
const folderSession = require('./folderSession');
let vscode, client, closeHttp;

async function activate(context) {
    vscode = require('vscode');
    const folder = await folderSession.configure(vscode,context);
    if (folder && !vscode.workspace.isTrusted) {
        const subscription = vscode.workspace.onDidGrantWorkspaceTrust(async ()=>{
            subscription.dispose();
            await start(context,folder);
        });
        context.subscriptions.push(subscription);
        return;
    }
    await start(context,folder);
}

async function start(context,folder) {
    folder?.check();
    const { LanguageClient, State } = require('vscode-languageclient/node');
    const output = vscode.window.createOutputChannel('MonadSharp Reference');
    context.subscriptions.push(output);
    if (folder) {
        const status = vscode.window.createStatusBarItem(vscode.StatusBarAlignment.Left,10);
        status.text = '$(package) Give · Local folder';
        status.tooltip = 'Create Give projects and use the bundled compiler for replay or live HTTP debugging.';
        status.show();
        context.subscriptions.push(status);
        output.appendLine('Give local folder · ' + folder.runtime + ' · ' + folder.tools);
    }
    const library = require('./library').setup(vscode, context, () => client);
    const option = 'monadsharp.embeddedLanguages.enabled';
    const enabled = () => vscode.workspace.getConfiguration().get(option, true);
    client = new LanguageClient('monadsharp', 'MonadSharp', {
        command: folder?.runtime ?? 'dotnet', args: [context.asAbsolutePath('server/Monad.LanguageServer.dll')],
        ...(folder && {options:{cwd:folder.server}})
    }, { initializationOptions: () => ({ embeddedLanguages: enabled() }),
        middleware: {handleDiagnostics:library.handleDiagnostics}, documentSelector: [{ language: 'monadsharp' }] });
    await registerAppButtons(vscode, context);
    require('./debug').register(vscode, context, appPaths, commandEditor);
    const dataTrace = require('./dataTrace').setup(vscode, context);
    await client.start();
    context.subscriptions.push(vscode.workspace.onDidChangeConfiguration(event => {
        if (event.affectsConfiguration(option) && client.state === State.Running)
            return client.sendNotification('workspace/didChangeConfiguration', {
                settings: { monadsharp: { embeddedLanguages: { enabled: enabled() } } }
            });
    }));
    const division = require('./divisionSafety').register(vscode, context, client);
    const entry = require('./entrySafety').register(vscode, context, client);
    const safety = {
        explain: division.explain,
        clear(doc) { division.clear(doc); entry.clear(doc); }
    };
    const update = profiles.register(vscode, context, client, State.Stopped, doc => {
        safety.clear(doc);
        dataTrace.profileChanged(doc);
    });
    await require('./give').setup(vscode, context, client, update, appPaths, commandEditor, State.Running, safety);
    if (folder) closeHttp = await require('./httpDebug').register(vscode,context,folder);
    context.subscriptions.push(vscode.commands.registerCommand('monadsharp.openCalculator', async () => {
        try {
            const folder = vscode.workspace.workspaceFolders?.[0];
            const root = folder?.uri.fsPath ?? path.resolve(context.extensionPath, '../../..');
            const uri = vscode.Uri.file(path.join(root, 'examples/apps/calculator.msf'));
            await appPaths(vscode, context, { uri });
            await vscode.window.showTextDocument(uri);
            return uri.toString();
        } catch (error) {
            vscode.window.showErrorMessage('MonadSharp · ' + error.message);
        }
    }));
    context.subscriptions.push(vscode.languages.registerCompletionItemProvider(
        { language: 'monadsharp', scheme: 'file' }, {
            provideCompletionItems: (doc, pos, token) => resourceNames(context, doc, pos, token)
        }, '.'));

    for (const action of ['run', 'fault', 'flow', 'trace', 'follow', 'runText', 'inspectData', 'explainData', 'explainLibrary', 'runConsoleApp', 'openBrowserApp']) {
        context.subscriptions.push(vscode.commands.registerCommand('monadsharp.' + action, async options => {
            try {
                const editor = commandEditor(options);
                if (!editor || editor.document.languageId !== 'monadsharp')
                    throw new Error('Open a MonadSharp file first.');
                const accepted = action === 'explainLibrary' ? ['auto'] :
                    action === 'inspectData' || action === 'explainData' ? ['data'] :
                    action === 'runText' ? ['text','data'] : ['integer'];
                const check = profiles.guard(editor.document, ...accepted);
                if (action === 'explainLibrary') return await library.explain(editor);
                if (action === 'explainData') return await dataTrace.explain(editor, client);
                if (action === 'inspectData' || action === 'runText') {
                    const doc = editor.document;
                    const version = doc.version;
                    const profile = await client.sendRequest('monadsharp/profile', {
                        textDocument: { uri: doc.uri.toString(), version, selection: profiles.selection(doc) }
                    });
                    check();
                    if (doc.isClosed || version !== doc.version) throw new Error('The source changed. Run again.');
                    if (profile === 'give-frozen') throw new Error('Use Give: Check Frozen Tables for this source.');
                    if (profile === 'integer') throw new Error('Use Run Reference or a compiled app for integer programs.');
                    const trace = action === 'inspectData' ? dataTrace : undefined;
                    const project = trace || profile === 'data' ? 'Data' : 'Text';
                    return await require('./textProgram').run(vscode, context, doc, appPaths, options, project, trace);
                }
                if (action === 'runConsoleApp') return await launchApp(vscode, context, editor.document, false);
                if (action === 'openBrowserApp') {
                    return await vscode.window.withProgress({
                        location: vscode.ProgressLocation.Notification, title: 'MonadSharp · Building browser app'
                    }, () => launchApp(vscode, context, editor.document, true));
                }
                return await execute(editor, action, output, options);
            } catch (e) {
                vscode.window.showErrorMessage('MonadSharp · ' + e.message);
            }
        }));
    }
}

// Title clicks can target an inactive editor group. Never silently launch
// the active app if the clicked tab has already closed.
function commandEditor(target) {
    return target instanceof vscode.Uri
        ? vscode.window.visibleTextEditors.find(e => e.document.uri.toString() === target.toString())
        : vscode.window.activeTextEditor;
}

// Title menus have a resource per editor group. Publish only eligible paths,
// never an active-window flag that can light up the wrong side of a split.
// Launch and debug repeat all checks including dirty buffers at invocation.
function registerAppButtons(api, context) {
    let revision = 0;
    async function refresh() {
        const request = ++revision;
        const files = new Set();
        if (api.workspace.isTrusted) {
            for (const { document: doc } of api.window.visibleTextEditors) {
                if (doc.languageId !== 'monadsharp' || doc.uri.scheme !== 'file') continue;
                try {
                    await appPaths(api, context, doc, { allowEdits: true });
                    files.add(doc.uri.fsPath);
                } catch {
                    // Non-app sources retain the ordinary reference action.
                }
                if (request !== revision) return;
            }
        }
        return api.commands.executeCommand('setContext', 'monadsharp.appFiles', [...files]);
    }
    const manifests = api.workspace.createFileSystemWatcher('**/*.app.json', false, true, false);
    context.subscriptions.push(manifests, manifests.onDidCreate(refresh), manifests.onDidDelete(refresh),
        api.window.onDidChangeVisibleTextEditors(refresh), api.workspace.onDidChangeWorkspaceFolders(refresh),
        api.workspace.onDidGrantWorkspaceTrust(refresh),
        api.workspace.onDidSaveTextDocument(doc => {
            if (doc.languageId === 'monadsharp' || doc.uri.fsPath.endsWith('.app.json')) return refresh();
        }));
    return refresh();
}

// The language server never opens project files. Resolve a trusted sibling
// manifest only when the parser confirms this is a host resource argument.
async function resourceNames(context, doc, pos, token) {
    if (!vscode.workspace.isTrusted || !/\.\s*\w*$/.test(doc.lineAt(pos.line).text.slice(0, pos.character))) return [];
    const version = doc.version;
    try {
        const check = profiles.guard(doc, 'integer');
        const kind = await client.sendRequest('monadsharp/hostArgument', {
            textDocument: { uri: doc.uri.toString(), version },
            position: { line: pos.line, character: pos.character }
        }, token);
        if (!kind || token.isCancellationRequested) return [];
        const { manifest } = await appPaths(vscode, context, doc, { allowEdits: true });
        const open = vscode.workspace.textDocuments.find(d => d.uri.fsPath === manifest);
        if (open ? open.getText().length > 1048576 : (await fs.stat(manifest)).size > 1048576) return [];
        const data = JSON.parse(open ? open.getText() : await fs.readFile(manifest, 'utf8'));
        const entries = kind === 'input' ? data.inputs.map(i => [i.name, i.label]) : Object.entries(data.outputs);
        if (token.isCancellationRequested || doc.isClosed || doc.version !== version) return [];
        check();
        return entries.filter(([name, label]) => typeof name === 'string' &&
            /^[a-zA-Z_][a-zA-Z_0-9]*$/.test(name) && typeof label === 'string').map(([name, label]) => {
            const item = new vscode.CompletionItem(name, vscode.CompletionItemKind.Field);
            item.detail = 'Host ' + kind + ' · ' + label;
            return item;
        });
    } catch {
        // A missing or half-written manifest must not interrupt ordinary completion.
        return [];
    }
}

// App commands invoke only the fixed project in the checkout containing the source.
// Never discover a runnable project by walking up from an arbitrary active file.
async function appPaths(api, context, doc, { allowEdits = false, textProgram = false, give = false, newProject = false, newSource = false } = {}) {
    if (folderSession.get(context))
        throw new Error('In Folder Replay, use Give: Bind Library Consumer and Give: Replay Linked Scalar. ' +
            'Use the terminal to publish HTTP.');
    if (!api.workspace.isTrusted) throw new Error('App commands require a trusted MonadSharp checkout.');
    if (api.env.remoteName || doc.uri.scheme !== 'file' || doc.uri.authority || doc.isUntitled ||
        !['.gv', '.give', '.msf'].includes(path.extname(doc.uri.fsPath).toLowerCase()))
        throw new Error('Open a saved local .gv file to launch an app.');
    if (!allowEdits && doc.isDirty) throw new Error('Save the source file before launching an app.');

    const folder = api.workspace.getWorkspaceFolder(doc.uri);
    const checkout = path.resolve(context.extensionPath, '../../..');
    const development = context.extensionPath === path.join(checkout, 'Experiments', 'Editor', 'client');
    // try.command opens loose files from this development checkout. A packaged
    // extension needs an explicit workspace folder for the repository root.
    const root = folder?.uri.scheme === 'file' ? folder.uri.fsPath :
        development && !api.workspace.workspaceFolders?.length ? checkout : null;
    const outside = 'Open the MonadSharp repository root as a trusted folder and select an app inside it.';
    if (!root) throw new Error(outside);
    const relative = path.relative(root, doc.uri.fsPath);
    if (path.isAbsolute(relative) || relative === '..' || relative.startsWith('..' + path.sep))
        throw new Error(outside);

    const cwd = await fs.realpath(root);
    if (development && path.relative(cwd, await fs.realpath(checkout))) throw new Error(outside);
    const source = path.join(cwd, relative);
    const manifest = relative.slice(0, -path.extname(relative).length) + '.app.json';
    const project = path.join(cwd, 'Experiments', 'Apps');
    const marker = path.join(cwd, 'Experiments', 'Editor', 'client', 'package.json');
    if (!await regularFile(path.join(cwd, 'Monad.csproj')) ||
        !await regularFile(path.join(cwd, 'Compiler', 'Monad.Compiler.csproj')) ||
        !await regularFile(marker))
        throw new Error(outside);
    const identity = JSON.parse(await fs.readFile(marker, 'utf8'));
    if (identity.publisher !== 'incursa' || identity.name !== 'monadsharp-research') throw new Error(outside);
    if (newProject && newSource) {
        const dir = path.dirname(source);
        if (await fs.realpath(dir) !== dir || !(await fs.stat(dir)).isDirectory())
            throw new Error('Choose a local directory inside the checkout without symbolic links.');
    } else if (!await regularFile(source)) throw new Error('Choose a saved .gv file inside the checkout.');
    if (newProject) {
        if (!await regularFile(path.join(cwd,'give'))) throw new Error('Expected the checkout give launcher.');
        return {cwd,source};
    }
    if (give) {
        if (!await regularFile(path.join(cwd,'give')) || !await regularFile(source + '.json'))
            throw new Error('Expected the checkout give launcher and an adjacent project.');
        return { cwd, source };
    }
    if (textProgram) {
        const projectName = textProgram === 'Data' ? 'Data' : 'Text';
        if (!await regularFile(path.join(cwd, 'Experiments', projectName, projectName + '.csproj')))
            throw new Error('Expected the local MonadSharp ' + projectName + ' project.');
        return { cwd, source };
    }
    if (!await regularFile(path.join(cwd, manifest)))
        throw new Error('Expected an adjacent ' + path.basename(manifest) + ' file.');
    const projects = (await fs.readdir(project).catch(() => [])).filter(name => name.endsWith('.csproj'));
    if (projects.length !== 1 || !await regularFile(path.join(project, projects[0])))
        throw new Error('Expected one local .NET project in Experiments/Apps. Check the MonadSharp checkout.');
    return { cwd, source, manifest: path.join(root, manifest) };
}

// Reject redirected sources, manifests, projects and generated pages, including symlinked parents.
async function regularFile(file) {
    try {
        return path.relative(file, await fs.realpath(file)) === '' && (await fs.stat(file)).isFile();
    } catch (error) {
        if (error.code === 'ENOENT' || error.code === 'ENOTDIR') return false;
        throw error;
    }
}

async function launchApp(api, context, doc, browser, executeFile = execFile) {
    const version = doc.version;
    const checkProfile = profiles.guard(doc, 'integer');
    const { cwd, source, manifest } = await appPaths(api, context, doc);
    function checkSaved() {
        checkProfile();
        if (doc.isClosed || doc.isDirty || doc.version !== version)
            throw new Error('The source changed. Save it and run the app again.');
        if (api.workspace.textDocuments.some(d => d.isDirty && d.uri.scheme === 'file' &&
            path.relative(d.uri.fsPath, manifest) === ''))
            throw new Error('Save ' + path.basename(manifest) + ' before launching the app.');
    }
    const args = ['run', '-c', 'Release', '--project', 'Experiments/Apps', '--'];
    if (!browser) {
        checkSaved();
        // dotnet itself is the terminal process. No shell command or task auto-save.
        const terminal = api.window.createTerminal({
            name: 'MonadSharp · ' + path.basename(source), cwd, isTransient: true,
            shellPath: 'dotnet', shellArgs: [...args, 'run', source]
        });
        const closed = api.window.onDidCloseTerminal(t => {
            if (t !== terminal) return;
            closed.dispose();
            if (t.exitStatus?.code)
                api.window.showErrorMessage('MonadSharp · Console app exited with code ' + t.exitStatus.code +
                    '. Check the build and app inputs.');
        });
        terminal.show();
        return;
    }

    const temp = await fs.mkdtemp(path.join(await fs.realpath(os.tmpdir()), 'monadsharp-app-'));
    const output = path.join(temp, 'site');
    const cleanup = () => fs.rm(temp, { recursive: true, force: true });
    let opened = false;
    try {
        checkSaved();
        try {
            await executeFile('dotnet', [...args, 'build', source, output], { cwd, shell: false, windowsHide: true });
        } catch (error) {
            const detail = [error.stdout, error.stderr].filter(Boolean).join('\n').trim() || error.message;
            throw new Error('App build failed. ' + detail.slice(-1500));
        }
        const page = path.join(output, 'index.html');
        if (!await regularFile(page)) throw new Error('The app build did not produce a local index.html.');
        checkSaved();
        opened = await api.env.openExternal(api.Uri.file(page));
        if (!opened) throw new Error('Could not open the generated app in the default browser.');
        // Keep assets available for reloads while this extension session is active.
        // VS Code does not await subscription disposal on shutdown.
        context.subscriptions.push({ dispose: () => require('node:fs').rmSync(temp, { recursive: true, force: true }) });
    } finally {
        if (!opened) await cleanup();
    }
}

function isEffect(node) {
    return ['read', 'write', 'opaque'].includes(node.op);
}

function choice(node, prefix = '') {
    return {
        label: prefix + node.op + (node.resource ? ' ' + node.resource : ''),
        description: node.id, detail: node.function + ' · line ' + (node.range.start.line + 1)
    };
}

async function execute(editor, action, output, options) {
    const doc = editor.document;
    const check = profiles.guard(doc,'integer');
    const textDocument = { ...client.code2ProtocolConverter.asVersionedTextDocumentIdentifier(doc),
        selection:profiles.selection(doc) };
    const request = async (method, extra = {}) => {
        check();
        const result = await client.sendRequest('monadsharp/' + method, { textDocument, ...extra });
        check();
        if (doc.isClosed || doc.version !== textDocument.version ||
            result.version !== textDocument.version || result.uri !== textDocument.uri)
            throw new Error('Document changed. Retry on the current version.');
        return result;
    };
    let flow, selected;
    if (action !== 'run') flow = await request('flow');
    if (action === 'trace' || action === 'follow' || action === 'fault') {
        const nodes = action === 'fault' ? flow.nodes.filter(isEffect) : flow.nodes;
        if (!nodes.length) throw new Error('No matching operations in the graph.');
        const cursor = editor.selection.active;
        const underCursor = nodes.filter(node => {
            const range = client.protocol2CodeConverter.asRange(node.range);
            return range.contains(cursor) && cursor.isBefore(range.end);
        });
        const title = { trace: 'Trace from an operation', follow: 'Follow computation from an operation',
            fault: 'Fail one effect if attempted' };
        selected = action !== 'fault' && underCursor.length === 1 ? underCursor[0] :
            await vscode.window.showQuickPick(nodes.map(n => ({ ...choice(n), id: n.id })), { title: title[action] });
        if (!selected) return;
    }
    if (action === 'follow') {
        const effects = flow.nodes.filter(isEffect);
        let { fault, hold } = options ?? {};
        if (fault === undefined && hold === undefined && effects.length) {
            const reads = effects.filter(n => n.op === 'read');
            const pick = await vscode.window.showQuickPick([
                { label: 'Run without a fault' },
                ...effects.map(n => ({ ...choice(n, 'Fail '), fault: n.id })),
                ...reads.map(n => ({ ...choice(n, 'Hold '), hold: n.id }))
            ], { title: 'Follow Computation · run normally, fail an effect or hold a read' });
            if (!pick) return;
            ({ fault, hold } = pick);
        }
        if (hold != null && fault != null) throw new Error('Choose either a held read or a fault.');
        if (hold != null && !effects.some(n => n.op === 'read' && n.id === hold))
            throw new Error('Choose a read in the current program to hold.');
        const trace = await request('trace', { id: selected.id });
        const run = await request('run', hold != null ? { hold } : { fault });
        if (hold != null && run.hold !== hold)
            throw new Error('The server did not confirm the held read. Rebuild the editor server.');
        const report = formatComputation(flow, trace, run,
            range => doc.getText(client.protocol2CodeConverter.asRange(range)));
        output.clear();
        output.appendLine(doc.fileName + ' · version ' + flow.version + '\n' + report);
        output.show(true);
        return report;
    }
    if (action === 'trace' || action === 'flow') {
        const result = selected ? await request('trace', { id: selected.id }) : flow;
        await vscode.window.showTextDocument(await vscode.workspace.openTextDocument({
            language: 'json', content: JSON.stringify(result, null, 2)
        }), { viewColumn: vscode.ViewColumn.Beside, preview: true, preserveFocus: true });
        return result;
    }

    const run = await request('run', { fault: selected?.id });
    const lines = [doc.fileName + ' · version ' + run.version,
        'Reference result   ' + JSON.stringify(run.reference.values),
        'Modeled world      ' + JSON.stringify(run.reference.world),
        'Failures           ' + JSON.stringify(run.reference.failures),
        'Simulator agrees   ' + (run.matchesSource ? 'yes' : 'NO')];
    if (run.fault) lines.push('Injected fault     ' + run.fault);
    if (run.waits.length) lines.push('', 'Static requirements for effects');
    for (const step of run.waits) {
        lines.push(step.id + ' · ' + step.resource);
        if (step.inputs.length) lines.push('  value from        ' + step.inputs.join(', '));
        for (const g of step.guards) lines.push('  guard             ' + g.id + (g.nonzero ? ' != 0' : ' == 0'));
        lines.push('  requires success  ' + (step.success.join(', ') || 'none'));
        if (step.order.length) lines.push('  must settle       ' + step.order.join(', '));
    }
    lines.push('', 'One simulated schedule · eligible operations may also skip or block');
    for (const frame of run.schedule) {
        lines.push(frame.state.padEnd(9) + frame.id + (frame.value == null ? '' : ' = ' + frame.value)
            + (frame.reason ? ' (' + frame.reason + ')' : ''));
        if (frame.eligible.length > 1) lines.push('          eligible   ' + frame.eligible.join(', '));
    }
    if (!run.matchesSource) lines.push('Simulator observation   ' + JSON.stringify(run.simulated));
    output.clear();
    output.appendLine(lines.join('\n'));
    output.show(true);
    return run;
}

// A choice is determined by the condition, never by matching output values.
// The same producer can legally occupy both alternative positions.
function describeChoice(node, frames) {
    const [condition, yes, no] = node.inputs;
    const state = frames.get(node.id)?.state;
    if (state === 'skipped') return ['  No choice · branch skipped'];
    for (const guard of node.guards) {
        const frame = frames.get(guard.id);
        if (!frame) return ['  Choice pending · waiting for guard ' + guard.id];
        if (frame.state !== 'ok' || (frame.value !== 0) !== guard.nonzero)
            return ['  No choice · guard prevented selection'];
    }
    const test = frames.get(condition);
    if (!test && state === 'blocked') return ['  No choice · blocked before the condition settled'];
    if (!test) return ['  Choice pending · waiting for condition ' + condition];
    if (test.state !== 'ok') return ['  No choice · condition ' + test.state];
    const takeThen = test.value !== 0;
    return [
        '  Condition · ' + condition + ' = ' + test.value,
        '  Chosen dependency · ' + (takeThen ? 'then ' + yes : 'else ' + no),
        '  Unneeded operand · ' + (takeThen ? 'else ' + no : 'then ' + yes)
    ];
}

// The trace identifies operand edges. Only the schedule says which operations ran.
function formatComputation(flow, trace, run, source) {
    if ([trace, run].some(r => r.version !== flow.version || r.uri !== flow.uri))
        throw new Error('Cannot combine results from different documents or versions.');

    const frames = new Map(run.schedule.map(f => [f.id, f]));
    const followed = new Set(trace.nodes.map(n => n.occurrence.id));
    const published = Object.entries(run.simulated.values).map(([name, value]) => name + ' = ' + value);
    const pending = flow.nodes.filter(n => !frames.has(n.id));
    if (pending.length && !run.partial) throw new Error('Missing simulated outcome for ' + pending[0].id);
    const lines = ['Follow Computation · ' + trace.origin,
        run.hold ? 'Hold requested · ' + run.hold :
            run.fault ? 'Fault if attempted · ' + run.fault : 'No fault requested',
        'Published outputs · ' + (published.join(', ') || 'none'),
        pending.length ? 'Drain · incomplete · ' + pending.length + ' pending' : 'Drain · complete'];
    if (published.length && pending.length)
        lines.push('The program published a value while other work was still pending.');
    if (run.hold || run.partial || run.matchesSource == null)
        lines.push('Reference comparison unavailable for this snapshot.');
    else lines.push(run.matchesSource ? 'This simulation agrees with the reference.' :
        'WARNING · Simulation differs from the reference.');
    lines.push('', 'Possible operand uses',
        'A use does not prove the input changed the result. This view omits indirect links through storage, control and external code.',
        'Observed outcomes show one simulated schedule.');

    function describe(node, label, via = []) {
        const frame = frames.get(node.id);
        const snippet = source(node.range).replace(/\s+/g, ' ').trim();
        lines.push('', label + ' · line ' + (node.range.start.line + 1) + ' · ' + snippet,
            '  ' + node.id + ' · ' + node.op);
        if (node.op === 'select') {
            const roles = ['condition', 'then alternative', 'else alternative'];
            for (const edge of via) lines.push('  Possible link · ' + roles[edge.operand] + ' from ' + edge.from);
            lines.push(...describeChoice(node, frames));
        } else {
            for (const edge of via) lines.push('  Operand ' + (edge.operand + 1) + ' from ' + edge.from);
        }
        if (!frame) {
            lines.push(node.id === run.hold ? '  Observed · pending (held read)' : '  Observed · pending');
            return;
        }
        lines.push('  Observed · ' + frame.state + (frame.value == null ? '' : ' = ' + frame.value)
            + (frame.reason ? ' (' + frame.reason + ')' : ''));
    }

    for (const { occurrence: node, via } of trace.nodes) {
        // Labels apply to this step, even if its input was already transformed upstream.
        const kind = node.id === trace.origin ? 'Origin' :
            node.op === 'opaque' ? 'Opaque · modeled passthrough' :
            ['copy', 'check', 'write'].includes(node.op) ? 'Forwards its input on success' :
            node.op === 'select' ? 'Branch result' :
            ['add', 'sub', 'mul', 'div', 'mod', 'less'].includes(node.op) ? 'Derived value' : 'Operand use';
        describe(node, kind, via);
    }
    lines.push('', 'Possible program outputs along this path');
    if (trace.nodes.some(n => n.occurrence.op === 'select'))
        lines.push('A result may come from the other alternative. Unneeded operands do not cancel upstream work.');
    const outputs = Object.entries(trace.outputs);
    if (!outputs.length) lines.push('  None');
    for (const [name, id] of outputs) {
        const values = run.simulated.values;
        const status = Object.hasOwn(values, name) ? values[name] : frames.has(id) ? 'unavailable' : 'pending';
        lines.push('  ' + name + ' from ' + id + ' · ' + status);
    }

    const others = flow.nodes.filter(n => !followed.has(n.id));
    if (others.length) lines.push('', 'Other operations · outside the operand path');
    for (const node of others) describe(node, node.function);

    lines.push('', 'Static requirements · independent of this run');
    const waits = flow.nodes.filter(n => n.inputs.length || n.guards.length || n.success.length || n.order.length);
    if (waits.length) lines.push('Guards select branches. Skipped predecessors satisfy success requirements.',
        'Resource order allows an attempt after a predecessor settles, even if it failed.');
    else lines.push('  None');
    for (const n of waits) {
        lines.push(n.id + ' · line ' + (n.range.start.line + 1));
        if (n.op === 'select') {
            const [condition, yes, no] = n.inputs;
            lines.push('  Condition · ' + condition,
                '  Alternatives · then ' + yes + ' if nonzero, else ' + no + ' if zero');
        } else if (n.inputs.length) lines.push('  Value inputs · ' + n.inputs.join(', '));
        for (const g of n.guards) lines.push('  Guard · ' + g.id + (g.nonzero ? ' != 0' : ' == 0'));
        if (n.success.length) lines.push('  Requires success · ' + n.success.join(', '));
        if (n.order.length) lines.push('  Must settle · ' + n.order.join(', '));
    }
    return lines.join('\n');
}

module.exports = { activate, deactivate: async () => { await closeHttp?.(); await client?.stop(); }, formatComputation, launchApp, registerAppButtons, appPaths };
