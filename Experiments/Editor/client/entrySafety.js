// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const {createHash} = require('node:crypto');
const profiles = require('./profile');

const digest = doc => createHash('sha256').update(doc.getText()).digest('hex');

function interval({low,high},type) {
    const value = n => type === 'bool' ? String(Boolean(n)) : String(n);
    return low === high ? value(low) : '[' + value(low) + ', ' + value(high) + ']';
}

function checkedSite(example,site) {
    if (site.rejectedCall) return 'Rejected call';
    if (site !== example.path.at(-1)) return 'Owning call';
    switch (example.obligation) {
        case 'EntryRequirement': return 'Entry requires';
        case 'CalleeRequirement': return 'Callee requires';
        case 'Postcondition': return 'Declared ensures';
        case 'ExplicitRequire': return 'Explicit Require';
        default: return 'Introducing ' + example.check.operation;
    }
}

function explainCheck(example) {
    const check = example.check;
    if (!check.right) return 'Checked predicate failed · ' + example.condition;
    return 'Operand bounds for ' + check.operation + ' · left ' + interval(check.left) + ', right ' + interval(check.right) +
        '\nLocal condition for this hazard only (mathematical integers) · ' + example.condition;
}

function decisions(example) {
    if (!example.decisions) return [];
    const lines = ['Decision context only · no execution order or extra requirements'];
    for (const d of example.context) {
        const calls = d.via.length ? ' via call slots ' + d.via.map(slot=>'%' + slot).join(' / ') : '';
        const predicate = d.operation === 'Guard' ? ' (expects ' + (d.predicate > 0) + ')' : '';
        lines.push('  ' + d.method + ' %' + d.slot + calls + ' · ' + d.operation + predicate +
            ' · predicate ' + d.outcome);
    }
    if (example.context.length < example.decisions)
        lines.push('  Showing ' + example.context.length + ' of ' + example.decisions + ' decisions.');
    return lines;
}

function successful(report,boxes) {
    const lines = ['','Successful input partitions · evidence only. The entry verdict remains ' + report.verdict + '.',
        'Each row stands alone. Keep all input ranges in a row together. Bounds are inclusive.'];
    for (const box of boxes)
        lines.push('  ' + box.map((r,i)=>'#' + (i+1) + ' ' + interval(r,report.inputs[i])).join(' and '));
    return lines.join('\n');
}

function describe(api, report, docs) {
    const lines = [
        report.entry + ' · ' + report.verdict,
        'Selected entry and dependencies · ' + report.methods.join(', '),
        'Inputs in call order · ' + (report.inputs.map((type,i) =>
            '#' + (i+1) + ' ' + (type === 'int' ? 'int [−2147483648, 2147483647]' :
                type === 'bool' ? 'bool [false, true]' : type + ' (unsupported)')).join(', ') || 'none'),
        'Advisory only. Pure retained calls, up to 16 int or bool inputs, demand depth 128, ' +
            report.budget + ' analysis units. Assumes normal resources and no cancellation.',
        'Requirements are checked. This report changes no contracts, checks or permissions.'
    ];
    const links = [];
    if (report.verdict === 'Unknown') {
        lines.push('Unknown · ' + report.unknownReason + ' No safety conclusion or checked path is available.');
    } else {
        lines.push('Reached in the analysis · ' + report.reached.join(', '),
            report.partitions + ' input partitions, ' + report.witnessed + ' with a checked escaping failure.');
        if (report.verdict === 'Proved')
            lines.push('The selected entry succeeds across the full input domain in the supported model.');
        if (report.witnessed > report.examples.length)
            lines.push('Showing ' + report.examples.length + ' checked examples across hazards.');
        for (const [i,example] of report.examples.entries()) {
            const args = example.inputs.map((x,j) => report.inputs[j] === 'bool' ? Boolean(x) : x);
            const title = (i+1) + ' · ' + report.entry + '(' + args.join(', ') + ') → ' + example.failure;
            lines.push('',title,explainCheck(example),'Checked path to the introducing operation');
            for (const site of example.path) {
                const doc = docs[site.file];
                const start = doc.positionAt(site.start), end = doc.positionAt(site.start + site.length);
                const label = checkedSite(example,site) + ' · ' + site.method + ' %' + site.slot;
                const detail = doc.fileName + ' (' + (start.line+1) + ', ' + (start.character+1) + ')';
                lines.push('  ' + label + ' · ' + detail);
                links.push({label,description:title,detail,doc,selection:new api.Range(start,end)});
            }
            lines.push(...decisions(example));
        }
        const secondary = Object.entries(report.predictions).map(([kind,count])=>kind+' × '+count);
        if (secondary.length) lines.push('', 'Other predicted checks · ' + secondary.join(', ') +
            '. These did not escape as checked failures. No independent witnesses or links.');
    }
    return {links,text:lines.join('\n')};
}

function register(api, context, client) {
    const output = api.window.createOutputChannel('Give Entry Safety');
    let active;
    function clear(doc) {
        if (!active || doc && !active.docs.includes(doc) &&
            !active.binding.pins.some(p => p.uri.fsPath === doc.uri.fsPath)) return;
        active.cancel.cancel();
        active.cancel.dispose();
        active = undefined;
        output.clear();
    }
    async function explain() {
        clear();
        const binding = profiles.binding, docs = [...profiles.members];
        if (!binding || !docs.includes(api.window.activeTextEditor?.document) ||
            !api.workspace.isTrusted || api.env.remoteName)
            return api.window.showErrorMessage('Give · Select a bound package source in a trusted local workspace.');
        const request = active = {binding,docs,cancel:new api.CancellationTokenSource()};
        try {
            const guards = docs.map(doc => profiles.guard(doc));
            const textDocuments = docs.map(doc => ({uri:doc.uri.toString(),version:doc.version,sha256:digest(doc)}));
            function current() {
                if (request !== active) return false;
                if (!api.workspace.isTrusted || api.env.remoteName || binding !== profiles.binding ||
                    docs.length !== profiles.members.size || docs.some((doc,i) =>
                        !profiles.members.has(doc) || doc.version !== textDocuments[i].version ||
                        digest(doc) !== textDocuments[i].sha256)) throw new Error('Package changed. Explain again.');
                for (const guard of guards) guard();
                return true;
            }
            const query = (entry,showSuccessful) => client.sendRequest('monadsharp/explainEntrySafety',
                {id:binding.id,textDocuments,entry,showSuccessful});
            const list = await query();
            if (!current()) return;
            if (list.id !== binding.id || !list.entries.length) throw new Error('No current public entries.');
            const entry = await api.window.showQuickPick(list.entries,
                {title:'Give · Explain safety for one entry over all inputs'},request.cancel.token);
            if (!current()) return;
            if (!entry) return clear();
            const report = await query(entry);
            if (!current()) return;
            if (report.id !== binding.id || report.entry !== entry) throw new Error('Entry changed. Explain again.');
            const {links,text} = describe(api,report,docs);
            output.appendLine(text);
            output.show(true);
            if (report.canShowSuccessful)
                links.push({label:'Show successful input partitions',description:'Evidence only',success:true});
            if (links.length) {
                const link = await api.window.showQuickPick(links,
                    {title:'Give · Inspect entry evidence'},request.cancel.token);
                if (!current()) return;
                if (link?.success) {
                    const evidence = await query(entry,true);
                    if (!current()) return;
                    if (evidence.id !== binding.id || evidence.entry !== entry ||
                        evidence.verdict !== report.verdict ||
                        evidence.successfulPartitions?.length !== report.partitions - report.witnessed)
                        throw new Error(evidence.unknownReason ?? 'Entry evidence changed. Explain again.');
                    output.appendLine(successful(report,evidence.successfulPartitions));
                    output.show(true);
                } else if (link) await api.window.showTextDocument(link.doc,{selection:link.selection});
            }
            if (current()) return report;
        } catch (error) {
            if (request !== active) return;
            clear();
            api.window.showErrorMessage('Give · ' + error.message);
        }
    }
    context.subscriptions.push(output,
        api.commands.registerCommand('monadsharp.explainEntrySafety',explain),
        api.workspace.onDidChangeTextDocument(e => { if (e.contentChanges.length) clear(e.document); }),
        api.workspace.onDidCloseTextDocument(clear), client.onDidChangeState(()=>clear()));
    return {clear};
}
module.exports = {register};
