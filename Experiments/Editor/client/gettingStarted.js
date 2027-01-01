// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const fs = require('node:fs/promises');
const path = require('node:path');
const profiles = require('./profile');
const folderSession = require('./folderSession');

// The private folder runs a bound caller and library. These are the two
// drafts in the kit's Start.md, including the line used for the breakpoint.
const folderStarters = {
    length: {
        detail:'Give library · inches to tenths of a millimetre',
        documentation:'Save as Length.gv with Give: Create or Save as Give Project. In a second Give draft, choose bench.',
        source:`namespace Length;

public record Inches { int amount; }
public record Millimetres { int amount; }

private const int TenthsPerInch = 254;

public int ToTenths(Inches distance)
    requires(distance.amount >= 0)
{
    return distance.amount * TenthsPerInch;
}
`
    },
    bench: {
        detail:'Give caller · try the Length library',
        documentation:'Save as Bench.gv. Use Give: Bind Library Consumer with Length.gv, then Give: Run With Input on Bench.gv. Try 12.',
        source:`namespace Bench;
import Length;

public int main(int n)
{
    return ToTenths(Inches(n));
}
`
    }
};

// Accepting a starter only edits the current buffer. Creating the sibling
// project is a separate action and never overwrites an existing file.
function register(api, context, editorFor, appPaths, sync, onDidChangeProfile) {
    const folder = folderSession.get(context);
    const selector = [{language:'monadsharp',scheme:'file',pattern:'**/*.{gv,give}'},
        {language:'monadsharp',scheme:'untitled'}];
    const standalone = doc => profiles.isDraft(doc) || (profiles.isGive(doc) && !profiles.members.has(doc));
    const canCreate = doc => profiles.isDraft(doc) && !doc.uri.authority &&
        api.workspace.isTrusted && !api.env.remoteName;
    const changed = new api.EventEmitter();
    context.subscriptions.push(
        changed, onDidChangeProfile(()=>changed.fire()),
        api.workspace.onDidGrantWorkspaceTrust(()=>changed.fire()),
        api.workspace.onDidSaveTextDocument(doc=>{ if (profiles.isDraft(doc)) changed.fire(); }),
        api.commands.registerCommand('monadsharp.suggest', async target => {
            const editor = editorFor(target);
            if (!editor || editor.document.languageId !== 'monadsharp') return;
            if (editor !== api.window.activeTextEditor)
                await api.window.showTextDocument(editor.document, editor.viewColumn);
            return api.commands.executeCommand('editor.action.triggerSuggest');
        }),
        api.languages.registerCompletionItemProvider(selector, {
            provideCompletionItems(doc, pos) {
                if (!standalone(doc) || doc.lineCount > 16) return [];
                const prefix = doc.lineAt(pos.line).text.slice(0,pos.character).trimStart();
                if (!/^[a-z]*(?:\.[a-z]*)?$/i.test(prefix) || doc.getText().trim() !== prefix) return [];
                const consoleNames = /^console\./i.test(prefix) ? ['console.WriteLine'] : ['console', 'hello', 'main'];
                const names = folder ? [...Object.keys(folderStarters), ...(prefix ? consoleNames : [])] : consoleNames;
                return names.filter(name => name.toLowerCase().startsWith(prefix.toLowerCase())).map(name => {
                    const item = new api.CompletionItem(name, api.CompletionItemKind.Snippet);
                    const starter = folderStarters[name];
                    if (starter) {
                        item.detail = starter.detail;
                        item.documentation = starter.documentation;
                        item.insertText = new api.SnippetString(starter.source);
                    } else {
                        item.detail = 'Give starter · write a line to the console';
                        item.documentation = folder ? 'Run this console program in a checkout. In this folder, start with length and bench.' :
                            'Create a console program. Use Create or Save as Give Project, then Run Give to see Output → Give.';
                        item.insertText = new api.SnippetString('namespace Learn;\nimport Give.Console;\n\npublic int main() {\n\tConsole.WriteLine("')
                            .appendPlaceholder('Hello, Give!').appendText('");\n\treturn 0;\n}\n');
                    }
                    item.range = new api.Range(pos.translate(0,-prefix.length),pos);
                    item.sortText = name === 'length' ? '00' : '0' + name;
                    return item;
                });
            }
        }, '.'),
        api.languages.registerCodeLensProvider(selector, {
            onDidChangeCodeLenses:changed.event,
            provideCodeLenses(doc) {
                if (!standalone(doc)) return [];
                const empty = doc.lineCount <= 16 && doc.getText().trim() === '';
                const lenses = [];
                const header = new api.Range(0,0,0,0);
                if (empty) lenses.push(new api.CodeLens(header, {
                    title:'Show Give suggestions',command:'monadsharp.suggest',arguments:[doc.uri]
                }));
                if (canCreate(doc))
                    lenses.push(new api.CodeLens(header, {
                        title:doc.isUntitled || doc.isDirty ? 'Save as Give project' : 'Create Give project',
                        command:'monadsharp.createProject',arguments:[doc.uri]
                    }));
                return lenses;
            }
        }),
        api.commands.registerCommand('monadsharp.createProject', async target => {
            try {
                const doc = editorFor(target)?.document;
                let project = await createProject(api,context,appPaths,doc,target?.destination);
                if (!project) return;
                if (project !== doc) {
                    // A file association such as Graphviz can own .gv outside
                    // Give 101. Only switch the newly requested document.
                    if (project.languageId !== 'monadsharp')
                        project = await api.languages.setTextDocumentLanguage(project,'monadsharp');
                    await api.window.showTextDocument(project,{preview:false});
                }
                await sync(project);
                if (!profiles.isGive(project) || project.isClosed)
                    throw new Error('The files were created. Reopen the saved source to check the project.');
                api.window.setStatusBarMessage('Created ' + path.basename(project.fileName) +
                    (folderSession.get(context) ? '.json · Open the saved sources and use Give: Bind Library Consumer' :
                        '.json · Check Problems, then use Run Give'),6000);
                return true;
            } catch (error) {
                api.window.showErrorMessage('Give · ' + (error.code === 'EEXIST' ?
                    'The source or project already exists. Choose another filename.' : error.message));
            }
        }));
}

// Only the explicit command can write. Dirty buffers are copied, never saved
// in place. Recheck the captured version after the picker and checkout checks.
async function createProject(api, context, appPaths, doc, destination) {
    const folderMode = folderSession.get(context);
    const version = doc?.version;
    function check() {
        folderMode?.check();
        if (!api.workspace.isTrusted || api.env.remoteName)
            throw new Error('Use a trusted local Give checkout to create a project.');
        if (!profiles.isDraft(doc) || doc.isClosed || doc.uri.authority || doc.version !== version)
            throw new Error('Select a current local Give draft in Auto without a project or package.');
    }
    check();
    const copy = doc.isUntitled || doc.isDirty || destination !== undefined;
    let uri = doc.uri;
    if (copy) {
        const folder = api.workspace.getWorkspaceFolder(doc.uri) ?? api.workspace.workspaceFolders?.[0];
        const checkout = path.resolve(context.extensionPath,'../../..');
        const development = context.extensionPath === path.join(checkout,'Experiments','Editor','client');
        const dir = folder?.uri ?? (development ? api.Uri.file(checkout) : undefined);
        uri = destination ?? await api.window.showSaveDialog({
            title:'Save a copy as a new Give project', saveLabel:'Create Give Project',
            defaultUri:dir && api.Uri.joinPath(dir,'Program.gv'), filters:{Give:['gv']}
        });
        if (!uri) return;
        if (!(uri instanceof api.Uri) || uri.scheme !== 'file' || uri.authority || uri.query || uri.fragment ||
            !uri.fsPath.endsWith('.gv'))
            throw new Error(folderMode ? 'Choose a new .gv file in the selected Give folder.' :
                'Choose a new local .gv file in the Give checkout.');
    }
    const source = folderMode ? await folderMode.file(uri,copy) :
        (await appPaths(api,context,copy ? {uri} : doc,{newProject:true,newSource:copy})).source;
    const name = path.basename(source);
    if (name === '.gv' || name === '.give' || /[\\:\x00-\x1f\x7f-\x9f]/.test(name))
        throw new Error('Choose a plain filename such as Hello.gv.');
    const manifest = source + '.json';
    const targets = copy ? [source,manifest] : [manifest];
    for (const file of targets) {
        try { await fs.lstat(file); }
        catch (e) { if (e.code === 'ENOENT') continue; throw e; }
        throw new Error(path.basename(file) + ' already exists. Choose another filename.');
    }
    check();
    if ((!copy && doc.isDirty) || api.workspace.textDocuments.some(d => !d.isClosed && targets.includes(d.uri.fsPath)))
        throw new Error('The source changed or a destination is open. Retry with a new filename.');
    if (folderMode) {
        await folderMode.file(uri,copy);
        check();
    }
    if (copy) {
        const text = doc.getText();
        if (Buffer.byteLength(text) > 1048576 || /[\uD800-\uDFFF]/u.test(text))
            throw new Error('Use a UTF-8 Give source up to 1 MiB.');
        await fs.writeFile(source,text,{flag:'wx'});
    }
    try {
        if (folderMode) await folderMode.file(uri);
        await fs.writeFile(manifest,JSON.stringify({schema:'give.project.v3',source:name}) + '\n',{flag:'wx'});
    } catch (error) {
        // A file can appear after preflight. Never unlink a potentially
        // replaced path or destroy the saved draft on a partial failure.
        if (copy) throw new Error('Saved ' + source + ' but could not create its project. ' + error.message);
        throw error;
    }
    return copy ? api.workspace.openTextDocument(api.Uri.file(source)) : doc;
}

module.exports = {register, createProject};
