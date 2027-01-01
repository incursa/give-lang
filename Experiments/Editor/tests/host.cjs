// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

const assert = require('node:assert/strict');
const path = require('node:path');
const fs = require('node:fs/promises');
const os = require('node:os');
const { formatComputation, launchApp, registerAppButtons } = require('../client/extension.js');

const snapshot = { version: 9, uri: 'untitled:input' };
const node = (id, op, line, inputs = []) => ({
    id, op, range: { start: { line } }, inputs, guards: [], success: [], order: []
});

function formatting() {
    const start = node('a', 'read', 0);
    const twice = node('b', 'add', 1, ['a', 'a']);
    const write = { ...node('c', 'write', 2, ['b']), guards: [{ id: 'a', nonzero: true }] };
    const after = { ...node('d', 'read', 3), function: 'main', success: ['b'], order: ['c'] };
    const flow = { ...snapshot, nodes: [start, twice, write, after] };
    const trace = { ...snapshot, origin: 'a', outputs: { answer: 'b' }, nodes: [
        { occurrence: start, via: [] },
        { occurrence: twice, via: [{ from: 'a', operand: 0 }, { from: 'a', operand: 1 }] },
        { occurrence: write, via: [{ from: 'b', operand: 0 }] }
    ] };
    const run = { ...snapshot, matchesSource: true, simulated: { values: { answer: 0 } }, schedule: [
        { id: 'a', state: 'ok', value: 0 }, { id: 'c', state: 'skipped', reason: 'guard a was zero' },
        { id: 'b', state: 'ok', value: 0 }, { id: 'd', state: 'ok', value: 0 }
    ] };
    const render = (t, r) => formatComputation(flow, t, r, range => 'step ' + range.start.line);
    const text = render(trace, run);
    assert.match(text, /Derived value · line 2 · step 1\n  b · add\n  Operand 1 from a\n  Operand 2 from a\n  Observed · ok = 0/);
    for (const op of ['sub', 'mul', 'div', 'mod']) {
        const operation = { ...twice, op };
        const changed = { ...trace, nodes: [trace.nodes[0], { ...trace.nodes[1], occurrence: operation }, trace.nodes[2]] };
        assert.match(render(changed, run), /Derived value · line 2/);
    }
    assert.match(text, /Observed · skipped \(guard a was zero\)/);
    assert.match(text, /answer from b · 0/);
    assert.match(text, /Guard · a != 0/);
    assert.match(text, /Requires success · b\n  Must settle · c/);
    assert.throws(() => render({ ...trace, version: 8 }, run), /versions/);
    assert.throws(() => render(trace, { ...run, uri: 'untitled:other' }), /documents/);
    assert.throws(() => render(trace, { ...run, schedule: [] }), /Missing simulated outcome/);
    assert.match(render(trace, { ...run, matchesSource: false }), /WARNING/);
    const opaque = node('external', 'opaque', 4, ['a']);
    const report = formatComputation({ ...snapshot, nodes: [start, opaque] },
        { ...snapshot, origin: 'a', outputs: { constructor: 'external' }, nodes: [
            { occurrence: start, via: [] }, { occurrence: opaque, via: [{ from: 'a', operand: 0 }] }
        ] },
        { ...run, fault: 'external', schedule: [run.schedule[0], { id: 'external', state: 'failed', reason: 'injected' }] },
        () => 'call');
    assert.match(report, /Opaque · modeled passthrough/);
    assert.match(report, /constructor from external · unavailable/);
    choices();
}

function choices() {
    const left = node('left', 'const', 0);
    const right = node('right', 'read', 1);
    const condition = node('test', 'read', 2);
    const select = node('answer', 'select', 3, ['test', 'left', 'right']);
    const ok = (id, value) => ({ id, state: 'ok', value });
    const render = (schedule, values, choice = select) => formatComputation(
        { ...snapshot, nodes: [left, right, condition, choice] },
        { ...snapshot, origin: 'right', outputs: { result: 'answer' }, nodes: [
            { occurrence: right, via: [] },
            { occurrence: choice, via: [{ from: 'right', operand: 2 }] }
        ] },
        { ...snapshot, hold: 'right', partial: true, matchesSource: null, reference: null,
            schedule, simulated: { values } }, () => 'example');

    const published = render([ok('left', 0), ok('test', 1), ok('answer', 0)], { result: 0 });
    assert.match(published, /Published outputs · result = 0/);
    assert.match(published, /Drain · incomplete · 1 pending/);
    assert.match(published, /Possible link · else alternative from right/);
    assert.match(published, /Chosen dependency · then left/);
    assert.match(published, /Unneeded operand · else right/);
    assert.match(published, /Alternatives · then left if nonzero, else right if zero/);
    assert.doesNotMatch(published, /Value inputs · test, left, right|agrees|differs|WARNING/);
    const waiting = render([ok('left', 0), ok('test', 0)], {});
    assert.match(waiting, /Published outputs · none/);
    assert.match(waiting, /Chosen dependency · else right/);
    assert.match(waiting, /Unneeded operand · then left/);
    assert.match(waiting, /result from answer · pending/);
    assert.match(waiting, /Reference comparison unavailable/);

    const unknown = render([ok('left', 0)], {});
    assert.match(unknown, /Choice pending/);
    const blocked = render([{ id: 'answer', state: 'blocked' }], {});
    assert.match(blocked, /No choice · blocked before the condition settled/);
    const failed = render([{ id: 'test', state: 'failed' }, { id: 'answer', state: 'blocked' }], {});
    assert.match(failed, /No choice · condition failed/);
    assert.match(failed, /result from answer · unavailable/);
    const disabled = render([ok('test', 1), { id: 'answer', state: 'skipped' }], {});
    assert.match(disabled, /No choice · branch skipped/);
    const guarded = { ...select, guards: [{ id: 'left', nonzero: true }] };
    const guardPending = render([ok('test', 1)], {}, guarded);
    assert.match(guardPending, /Choice pending · waiting for guard left/);
    const guardFailed = render([{ id: 'left', state: 'failed' }, ok('test', 1),
        { id: 'answer', state: 'blocked' }], {}, guarded);
    assert.match(guardFailed, /No choice · guard prevented selection/);
    for (const text of [unknown, blocked, failed, disabled, guardPending, guardFailed])
        assert.doesNotMatch(text, /Chosen dependency ·|Unneeded operand ·/);
    const shared = render([ok('test', -1)], {}, { ...select, inputs: ['test', 'right', 'right'] });
    assert.match(shared, /Chosen dependency · then right/);
    assert.match(shared, /Unneeded operand · else right/);
}

async function appButtons(api, context, doc, manifest) {
    const {menus,commands} = require('../client/package.json').contributes;
    const title = id => menus['editor/title'].find(x => x.command === 'monadsharp.' + id);
    for (const id of ['debugApp','runConsoleApp']) {
        assert.match(title(id).when,/isWorkspaceTrusted/);
        assert.match(title(id).when,/resourcePath in monadsharp.appFiles/);
    }
    assert.match(title('run').when,/resourcePath not in monadsharp.appFiles/);
    assert.equal(commands.find(x => x.command === title('runConsoleApp').command).icon,'$(play)');

    let paths;
    const events = {};
    const listen = name => handler => {
        events[name] = handler;
        return { dispose() { delete events[name]; } };
    };
    const watcher = { dispose() {}, onDidCreate: listen('created'), onDidDelete: listen('deleted') };
    const document = { ...doc, languageId: 'monadsharp' };
    const window = { visibleTextEditors: [{ document }], onDidChangeVisibleTextEditors: listen('visible') };
    const workspace = { ...api.workspace, createFileSystemWatcher: () => watcher,
        onDidGrantWorkspaceTrust: listen('granted'), onDidChangeWorkspaceFolders: listen('folders'),
        onDidSaveTextDocument: listen('saved') };
    const command = (method, key, value) => {
        assert.equal(method, 'setContext');
        assert.equal(key, 'monadsharp.appFiles');
        paths = value;
    };
    await registerAppButtons({ window, workspace, env: api.env, commands: { executeCommand: command } }, context);
    assert.deepEqual(paths, []);
    await fs.writeFile(manifest, '{}');
    await events.created();
    assert.deepEqual(paths, [doc.uri.fsPath]);
    await fs.unlink(manifest);
    await events.deleted();
    assert.deepEqual(paths, []);
    workspace.isTrusted = false;
    await fs.writeFile(manifest, '{}');
    await events.created();
    assert.deepEqual(paths, []);
    workspace.isTrusted = true;
    await events.granted();
    assert.deepEqual(paths, [doc.uri.fsPath]);
    const stale = events.visible();
    window.visibleTextEditors = [];
    await events.visible();
    await stale;
    assert.deepEqual(paths, []);
}

async function applicationCommands() {
    const temp = await fs.mkdtemp(path.join(os.tmpdir(), 'monadsharp-tests-'));
    const root = await fs.realpath(temp);
    const context = { extensionPath: path.join(root, 'Experiments/Editor/client'), subscriptions: [] };
    const folder = { uri: { scheme: 'file', fsPath: root } };
    const file = fsPath => ({ scheme: 'file', fsPath });
    const source = path.join(root, 'examples/apps/calc $(echo test); #1.gv');
    const manifest = source.replace(/\.gv$/, '.app.json');
    const doc = { uri: file(source), version: 1, isDirty: false };
    let terminal, closed, error, opened, buildCount = 0;
    const api = {
        workspace: { isTrusted: true, workspaceFolders: [folder], getWorkspaceFolder: () => folder, textDocuments: [doc] },
        Uri: { file },
        env: { openExternal: async uri => { opened = uri; return true; } },
        window: {
            createTerminal: options => terminal = { options, show() { this.visible = true; } },
            onDidCloseTerminal: callback => {
                closed = callback;
                return { dispose() { closed = null; } };
            },
            showErrorMessage: message => { error = message; }
        }
    };
    const args = ['run', '-c', 'Release', '--project', 'Experiments/Apps', '--'];
    const build = async (exe, argv, options) => {
        ++buildCount;
        assert.equal(exe, 'dotnet');
        assert.deepEqual(argv.slice(0, -1), [...args, 'build', source]);
        assert.equal(options.cwd, root);
        assert.equal(options.shell, false);
        const site = argv.at(-1);
        await fs.mkdir(site);
        await fs.writeFile(path.join(site, 'index.html'), 'calculator');
    };
    const launch = (browser = true, runner = build) => launchApp(api, context, doc, browser, runner);
    try {
        for (const name of ['Monad.csproj', 'Compiler/Monad.Compiler.csproj', 'Experiments/Apps/Apps.csproj',
            'Experiments/Editor/client/package.json', path.relative(root, source)]) {
            const target = path.join(root, name);
            await fs.mkdir(path.dirname(target), { recursive: true });
            await fs.writeFile(target, name.endsWith('.json') ? JSON.stringify(require('../client/package.json')) : '');
        }
        await assert.rejects(launch(), /adjacent .*\.app\.json/);
        await appButtons(api, context, doc, manifest);
        api.workspace.isTrusted = false;
        await assert.rejects(launch(false), /trusted/);
        api.workspace.isTrusted = true;
        api.env.remoteName = 'container';
        await assert.rejects(launch(), /saved local/);
        delete api.env.remoteName;
        doc.isDirty = true;
        await assert.rejects(launch(), /Save the source/);
        doc.isDirty = false;
        api.workspace.textDocuments.push({ uri: file(manifest), isDirty: true });
        await assert.rejects(launch(false), /Save .*\.app\.json/);
        api.workspace.textDocuments.pop();
        doc.uri = { scheme: 'untitled' };
        await assert.rejects(launch(), /saved local/);
        doc.uri = file(root + '-other/calculator.msf');
        await assert.rejects(launch(), /repository root/);
        doc.uri = file(source);
        api.workspace.getWorkspaceFolder = () => undefined;
        await assert.rejects(launch(), /repository root/);
        assert.equal(terminal, undefined);
        assert.equal(buildCount, 0);

        // The development launcher opens files directly without a workspace folder.
        api.workspace.workspaceFolders = undefined;
        await launch(false);
        assert.ok(terminal.visible);
        assert.equal(terminal.options.cwd, root);
        assert.equal(terminal.options.shellPath, 'dotnet');
        assert.deepEqual(terminal.options.shellArgs, [...args, 'run', source]);
        terminal.exitStatus = { code: 4 };
        closed(terminal);
        assert.match(error, /code 4/);
        assert.equal(closed, null);

        // An installed extension needs the checkout folder selected by the active file.
        context.extensionPath = path.join(root, 'installed');
        await assert.rejects(launch(), /repository root/);
        api.workspace.getWorkspaceFolder = () => folder;
        api.workspace.workspaceFolders = [folder];
        const metadata = path.join(root, 'Experiments/Editor/client/package.json');
        await fs.writeFile(metadata, '{}');
        await assert.rejects(launch(), /repository root/);
        await fs.writeFile(metadata, JSON.stringify(require('../client/package.json')));
        const project = path.join(root, 'Experiments/Apps/Apps.csproj');
        await fs.unlink(project);
        await assert.rejects(launch(false), /Experiments\/Apps/);
        await fs.writeFile(project, '');

        let failedSite;
        await assert.rejects(launch(true, async (_, argv) => {
            failedSite = argv.at(-1);
            throw Object.assign(new Error('exit 1'), { stderr: 'invalid manifest' });
        }), /build failed.*invalid manifest/);
        await assert.rejects(fs.stat(path.dirname(failedSite)), { code: 'ENOENT' });
        await assert.rejects(launch(true, async () => {}), /index\.html/);
        await assert.rejects(launch(true, async (...args) => {
            await build(...args);
            doc.version++;
        }), /source changed/);
        assert.equal(opened, undefined);

        await launch();
        const first = opened;
        assert.equal(first.scheme, 'file');
        assert.equal(path.basename(first.fsPath), 'index.html');
        assert.equal(await fs.readFile(first.fsPath, 'utf8'), 'calculator');
        await launch();
        assert.notEqual(first.fsPath, opened.fsPath);
        api.env.openExternal = async () => false;
        await assert.rejects(launch(), /default browser/);
        await Promise.all(context.subscriptions.splice(0).map(d => d.dispose()));
        for (const uri of [first, opened])
            await assert.rejects(fs.stat(uri.fsPath), { code: 'ENOENT' });

        if (process.platform !== 'win32') {
            await fs.rename(manifest, manifest + '.real');
            await fs.symlink(manifest + '.real', manifest);
            await assert.rejects(launch(false), /adjacent/);
        }
    } finally {
        await Promise.all(context.subscriptions.map(d => d.dispose()));
        await fs.rm(temp, { recursive: true, force: true });
    }
}

if (require.main === module) {
    formatting();
    applicationCommands().then(() => console.log('PASS Follow Computation formatting and app commands'))
        .catch(error => { console.error(error); process.exitCode = 1; });
}

async function until(fn) {
    for (let i = 0; i < 100; ++i) {
        const result = await fn();
        if (result) return result;
        await new Promise(resolve => setTimeout(resolve, 100));
    }
    throw new Error('Timed out waiting for the editor');
}

async function branchReturn(vscode, editor) {
    const source = editor.document.getText();
    const held = async (target, site) => {
        const index = target.document.getText().indexOf(site);
        assert.ok(index >= 0, 'Missing ' + site);
        const point = target.document.positionAt(index);
        target.selection = new vscode.Selection(point, point);
        return vscode.commands.executeCommand('monadsharp.follow', { hold: 'main/second' });
    };
    const second = await held(editor, 'var second');
    assert.match(second, /Follow Computation · main\/second/);
    assert.match(second, /Observed · pending \(held read\)/);
    assert.match(second, /Possible link · else alternative from main\/answer\/validated/);
    assert.match(second, /main\/answer\/validated · check[\s\S]*Observed · skipped/);
    const upstream = await vscode.commands.executeCommand('monadsharp.follow', { fault: 'main/second' });
    assert.match(upstream, /main\/second · read\n  Observed · failed \(injected\)/);
    assert.match(upstream, /Published outputs · result = 1/);
    assert.match(upstream, /Drain · complete/);
    const number = await held(editor, 'var number');
    assert.match(number, /Follow Computation · main\/number/);
    assert.match(number, /Derived value · line .*\n  .* · less/);
    assert.match(number, /Possible link · condition from /);
    for (const report of [second, number]) {
        assert.match(report, /Published outputs · result = 1/);
        assert.match(report, /Drain · incomplete/);
        assert.match(report, /Chosen dependency · then /);
        assert.match(report, /Unneeded operand · else main\/answer\/validated/);
        assert.match(report, /Reference comparison unavailable/);
        assert.doesNotMatch(report, /agrees with|differs from|WARNING/);
    }

    const changed = source.replace(/var number\s*=\s*1\b/, 'var number = 10');
    assert.notEqual(changed, source);
    const copy = await vscode.workspace.openTextDocument({ language: 'monadsharp', content: changed });
    const other = await vscode.window.showTextDocument(copy);
    await vscode.commands.executeCommand('monadsharp.selectProfile','integer');
    try {
        const waiting = await held(other, 'var second');
        assert.match(waiting, /Chosen dependency · else main\/answer\/validated/);
        assert.match(waiting, /Published outputs · none/);
        assert.match(waiting, /result from .* · pending/);
        const drained = await vscode.commands.executeCommand('monadsharp.follow', { fault: null });
        assert.match(drained, /Drain · complete/);
        assert.match(drained, /Observed · failed \(validation\)/);
        assert.match(drained, /result from .* · unavailable/);
    } finally {
        await vscode.commands.executeCommand('workbench.action.revertAndCloseActiveEditor');
    }
}

async function give101(vscode, until) {
    await require('./giveLanguageHost.cjs')(vscode, until);
    await require('./giveConsoleHost.cjs')(vscode, until);
    await require('./applicationReplayHost.cjs')(vscode, until);
    await require('./buildReplayHost.cjs')(vscode, until);
}

exports.run = async () => {
    const vscode = require('vscode');
    const focused = process.env.MONAD_HOST_GIVE101_ONLY === '1' ? give101 :
        process.env.MONAD_HOST_PROJECT_ONLY === '1' ? require('./projectHost.cjs') :
        process.env.MONAD_HOST_COLLECTIONS_ONLY === '1' ? require('./collectionHelpersHost.cjs') :
        process.env.MONAD_HOST_DICTIONARY_ONLY === '1' ? require('./dictionaryHost.cjs') :
        process.env.MONAD_HOST_DIVISION_ONLY === '1' ? require('./divisionHost.cjs') :
        process.env.MONAD_HOST_FROZEN_ONLY === '1' ? require('./frozenHost.cjs') : null;
    if (focused) {
        await focused(vscode, until);
        if (process.env.MONAD_HOST_FROZEN_ONLY === '1') await require('./typedFrozenHost.cjs')(vscode, until);
        await fs.writeFile(process.env.MONAD_HOST_PASS, 'passed');
        return;
    }
    formatting();
    await applicationCommands();
    const open = async name => vscode.window.showTextDocument(await vscode.workspace.openTextDocument(
        vscode.Uri.file(path.join(__dirname, '../../../examples/typed', name + '.msf'))));
    const example = await open('process-order');
    const source = example.document;
    const pos = source.positionAt(source.getText().indexOf('ProcessOrder'));
    assert.equal(source.languageId, 'monadsharp');
    await vscode.extensions.getExtension('incursa.monadsharp-research').activate();
    const commands = await vscode.commands.getCommands();
    for (const name of ['monadsharp.runConsoleApp', 'monadsharp.openBrowserApp'])
        assert.ok(commands.includes(name), 'Missing ' + name);
    await until(async () => (await vscode.commands.executeCommand('vscode.executeHoverProvider', source.uri, pos))
        .some(h => h.contents.some(c => (c.value ?? c).includes('Serial'))));
    const def = await vscode.commands.executeCommand('vscode.executeDefinitionProvider',source.uri,pos);
    assert.equal((def[0].range ?? def[0].targetSelectionRange).start.line,10);
    const doc = await vscode.workspace.openTextDocument({language:'monadsharp',content:source.getText()});
    const editor = await vscode.window.showTextDocument(doc);
    await vscode.commands.executeCommand('monadsharp.selectProfile','integer');
    const offset = doc.getText().indexOf('ProcessOrder(order)') + 'ProcessOrder('.length;
    const replace = async (len, str) =>
        assert.ok(await editor.edit(e => e.replace(new vscode.Range(doc.positionAt(offset),doc.positionAt(offset+len)),str)));
    await replace(5,'raw');
    await until(() => vscode.languages.getDiagnostics(doc.uri).some(d => String(d.code).startsWith('MS304')));
    await replace(3,'order');
    await until(() => !vscode.languages.getDiagnostics(doc.uri).length);
    const run = await vscode.commands.executeCommand('monadsharp.run');
    assert.equal(run.reference.values.result,42);
    assert.equal(run.matchesSource,true);
    const follow = fault => vscode.commands.executeCommand('monadsharp.follow', { fault });
    const raw = doc.positionAt(doc.getText().indexOf('var raw'));
    editor.selection = new vscode.Selection(raw, raw);
    const payment = 'main/receipt/validation/paid';
    const serial = await follow(payment);
    assert.match(serial, /Forwards its input on success · line 6 · var order = OrderId\(raw\);/);
    assert.match(serial, /main\/receipt\/shipment\/sent · write\n  Operand 1 from .*\n  Observed · blocked/);
    const modifier = doc.getText().indexOf('serial ');
    assert.ok(await editor.edit(e => e.delete(new vscode.Range(doc.positionAt(modifier), doc.positionAt(modifier + 7)))));
    const independent = await follow(payment);
    assert.match(independent, /main\/receipt\/shipment\/sent · write\n  Operand 1 from .*\n  Observed · ok = 42/);
    await vscode.commands.executeCommand('workbench.action.revertAndCloseActiveEditor');
    const input = await open('input-flow');
    const start = input.document.positionAt(input.document.getText().indexOf('read('));
    input.selection = new vscode.Selection(start,start);
    const normal = await follow(null);
    assert.match(normal, /Origin · line 4 · var input = read\(textBox\);/);
    assert.match(normal, /Derived value · line 21 · var result = add\(entry, offset\);/);
    assert.match(normal, /Forwards its input on success · line 12 · var stored = write\(database, normalized\);/);
    assert.match(normal, /result from main\/saved\/stored · 1/);
    assert.doesNotMatch(normal.split('Other operations')[0], /write\(audit/);
    assert.match(normal, /main\/saved\/logged · line 14[\s\S]*Requires success · .*main\/saved\/stored/);
    const failed = await follow('main/input');
    assert.match(failed, /Observed · failed \(injected\)/);
    assert.match(failed, /Observed · blocked \(input main\/input failed\)/);
    assert.match(failed, /result from main\/saved\/stored · unavailable/);
    const trace = await vscode.commands.executeCommand('monadsharp.trace');
    assert.equal(trace.nodes.length,3);
    assert.equal(trace.origin,'main/input');
    const contacts = (await open('contacts')).document;
    const at = token => contacts.positionAt(contacts.getText().indexOf(token));
    for (const [site, rule] of [['Send(employee)', 'Shape'], ['SendVerified(customer)', 'Interface'],
        ['SendCustomer(customer)', 'Record']]) {
        await until(async () => (await vscode.commands.executeCommand('vscode.executeHoverProvider',
            contacts.uri, at(site))).some(h => h.contents.some(c => (c.value ?? c).includes(rule))));
    }
    const location = contacts.positionAt(contacts.getText().indexOf('p.Email') + 2);
    const member = (await vscode.commands.executeCommand('vscode.executeDefinitionProvider',contacts.uri,location))[0];
    assert.equal((member.range ?? member.targetSelectionRange).start.line,at('shape Contact').line);
    assert.equal((await vscode.commands.executeCommand('monadsharp.run')).reference.values.result, 21);
    await branchReturn(vscode, await open('branch-return'));
    await require("./live.cjs").intelligence(vscode, until);
    await require("./live.cjs").debug(vscode, until);
    await require("./profile.cjs")(vscode, until);
    await require('./frozenHost.cjs')(vscode, until);
    await require('./typedFrozenHost.cjs')(vscode, until);
    await require('./divisionHost.cjs')(vscode, until);
    await require('./collectionHelpersHost.cjs')(vscode, until);
    await require('./dictionaryHost.cjs')(vscode, until);
    await require('./projectHost.cjs')(vscode, until);
    await require('./theoremHost.cjs')(vscode, until);
    await require('./updateHost.cjs')(vscode, until);
    await give101(vscode, until);
    require('node:fs').writeFileSync(process.env.MONAD_HOST_PASS, 'passed');
    console.log('PASS VS Code host · app commands, hover, definition, unsaved diagnostics, repair, run, follow and trace');
};
