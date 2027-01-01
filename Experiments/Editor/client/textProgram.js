// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const { execFile } = require('node:child_process');
const path = require('node:path');
const build = require('node:util').promisify(execFile);

async function chooseInput(api) {
    const documents = api.workspace.textDocuments.filter(doc => !doc.isClosed &&
        ['file', 'untitled'].includes(doc.uri.scheme) && doc.languageId !== 'monadsharp');
    const choice = await api.window.showQuickPick([
        { label:'Enter a single line' },
        ...documents.map(doc => ({label:path.basename(doc.fileName), description:doc.fileName, doc}))
    ], { title:'Choose text for this local run', placeHolder:'Enter a line or use an open document as input' });
    if (!choice) return;
    if (choice.doc) return choice.doc.getText();
    return api.window.showInputBox({ prompt:'Text input', ignoreFocusOut:true });
}

async function run(api, context, doc, appPaths, options, project, trace) {
    const checkProfile = require('./profile').guard(doc, project.toLowerCase());
    const version = doc.version;
    const { cwd, source } = await appPaths(api, context, doc, { textProgram:project });
    const input = typeof options?.input === 'string' ? options.input : await chooseInput(api);
    if (input === undefined) return;
    if (input.length > 1048576 || /[\uD800-\uDFFF]/u.test(input))
        throw new Error('Expected well-formed text of at most 1,048,576 UTF-16 units.');
    let policy = options?.demand;
    if (trace && policy === undefined && options?.input === undefined) {
        const choice = await api.window.showQuickPick([
            { label:'Deferred', value:'deferred', description:'Start only when needed' },
            { label:'Prefetch', value:'prefetch', description:'Allow early reads and safe operations' },
            { label:'Eager', value:'eager', description:'Require all enabled operations' }
        ], { title:'Choose execution policy' });
        if (!choice) return;
        policy = choice.value;
    }
    policy ??= 'deferred';
    if (!['deferred','prefetch','eager'].includes(policy)) throw new Error('Unknown execution policy.');
    const result = await api.window.withProgress({
        location:api.ProgressLocation.Notification, title:trace ? 'MonadSharp · Recording data events' : 'MonadSharp · Running text program'
    }, async () => {
        checkProfile();
        try {
            await build('dotnet', ['build', '-c', 'Release', `Experiments/${project}/${project}.csproj`],
                { cwd, shell:false, windowsHide:true });
        } catch (error) {
            throw new Error(project + ' project build failed. ' + (error.stdout || error.message).slice(-1500));
        }
        checkProfile();
        if (doc.isClosed || doc.isDirty || doc.version !== version)
            throw new Error('The source changed. Save it and run again.');
        return new Promise((resolve, reject) => {
            const host = `Experiments/${project}/bin/Release/net10.0/Monad.${project}.dll`;
            const args = [host, trace ? 'inspect' : 'run', source];
            if (project === 'Data') args.push('--demand', policy);
            const p = execFile('dotnet', args,
                { cwd, shell:false, windowsHide:true, maxBuffer:(trace ? 24 : 4) * 1024 * 1024 },
                (error, stdout, stderr) => error && !(trace && error.code === 2 && stdout)
                    ? reject(new Error(stderr.trim() || error.message)) : resolve(stdout));
            // A compilation error can close stdin early. Preserve the compiler diagnostic.
            p.stdin.on('error', error => { if (error.code !== 'EPIPE') reject(error); });
            p.stdin.end(input, 'utf8');
        });
    });
    checkProfile();
    if (doc.isDirty || doc.version !== version) throw new Error('Source changed. Save and retry.');
    if (trace) {
        const { source:compiled, graph, report, demand, explanations } = JSON.parse(result);
        if (doc.isClosed || doc.isDirty || doc.version !== version || doc.getText() !== compiled)
            throw new Error('The source changed. Save it and run again.');
        await trace.show(doc, graph, report, { demand, explanations });
        return report;
    }
    const output = await api.workspace.openTextDocument({ language:'plaintext', content:result });
    await api.window.showTextDocument(output, { viewColumn:api.ViewColumn.Beside, preview:false });
    return result;
}

module.exports = { run };
