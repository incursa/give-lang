// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const profiles = require('./profile');

function short(text) {
    const clean = text.replace(/[\s\u0000-\u001f\u007f-\u009f\u202a-\u202e\u2066-\u2069]+/gu,' ').trim();
    return clean.length <= 96 ? clean : clean.slice(0,95).replace(/[\ud800-\udbff]$/,'') + '…';
}

function describe(api, doc, report) {
    const scope = 'Advice for checked main. Other operations can still fail. No entry requirements changed.';
    if (report.unknownReason)
        return {text:scope + '\nUnknown · ' + short(report.unknownReason), sites:[]};
    const fields = report.domain.map((f,i) => ({
        name: f.name.length > 96 ? 'Input ' + (i+1) + ' (' + short(f.name) + ')' : f.name,
        kind: f.kind
    }));
    const domain = 'Inputs · ' + (fields.map(f=>f.name + (f.kind==='bool' ?
        ' (false or true)' : ' (all signed 32-bit integers)')).join(', ') || 'main takes no inputs');
    function witness(inputs) {
        return fields.map((f,i)=>f.name+'='+
            (f.kind==='bool' ? Boolean(inputs[i]) : inputs[i])).join(', ') || 'main()';
    }
    function hazard(label, condition, advice) {
        if (condition.verdict === 'Proved')
            return label + ' · ruled out whenever both operands reach this division. ' + advice;
        if (condition.verdict !== 'Witness') return label + ' · unknown. ' + advice;
        return label + ' · checked first failure here with ' + witness(condition.inputs) + '. ' + advice;
    }
    const at = ({start})=>(start.line+1) + ':' + (start.character+1);
    const others = report.otherFailures.map(f=>at(f.range) + '  ' + f.failure +
        ' · checked first failure outside division with ' + witness(f.inputs));
    const sites = report.sites.map(site=>{
        const {start,end} = site.range;
        const range = new api.Range(start.line,start.character,end.line,end.character);
        const lines = [at(site.range) + '  ' + short(doc.getText(range))];
        if (!site.demanded) {
            lines.push('Undemanded across this domain. Neither hazard was reached. Recheck if the path changes.');
        } else {
            lines.push('Operand origins · dividend at ' + at(site.dividend) + ', divisor at ' + at(site.divisor),
                'Demanded in ' + site.reached + ' of ' + report.partitions + ' input partitions.',
                hazard('Division by zero',site.zero,'The divisor must be nonzero here.'),
                hazard('Overflow',site.overflow,'The pair -2147483648 and -1 must be excluded here.'));
            if ([site.zero,site.overflow].some(h=>h.verdict!=='Proved'))
                lines.push('You can guard this expression or choose an explicit contract if callers should be restricted.');
        }
        return {range, message:lines.join('\n')};
    });
    return {sites, scope, domain, text:[scope, domain, ...(sites.length ? sites.map(s=>s.message) :
        ['No integer divisions in the checked scalar plan.']), ...others].join('\n\n')};
}

function register(api,context,client) {
    const output = api.window.createOutputChannel('Give Division Safety');
    let active;
    function clear(doc) {
        if (!active || doc && active.doc!==doc) return;
        active = undefined;
        output.clear();
    }
    async function explain(doc,ready) {
        clear();
        if (!doc || doc.languageId !== 'monadsharp' || doc.uri.scheme!=='file' || doc.uri.authority ||
            !/\.(gv|give)$/.test(doc.uri.fsPath) || !api.workspace.isTrusted || api.env.remoteName ||
            profiles.selection(doc)!=='auto' || profiles.members.has(doc))
            throw new Error('Open an ordinary standalone Give source in Auto in a trusted local workspace.');
        if (!ready) throw new Error('Wait for project synchronization, then explain again.');
        const guard = profiles.guard(doc);
        const textDocument = {uri:doc.uri.toString(),version:doc.version,selection:'auto'};
        const request = active = {doc,version:doc.version};
        try {
            const reply = await client.sendRequest('monadsharp/explainDivisionSafety',
                {textDocument,expectedManifest:profiles.projects.get(doc) ?? null});
            if (request!==active || doc.isClosed || doc.version!==request.version || profiles.members.has(doc)) return;
            guard();
            if (reply.uri!==textDocument.uri || reply.version!==request.version)
                throw new Error('Source changed. Explain again.');
            const details = describe(api,doc,reply);
            request.details = details;
            output.appendLine(doc.uri.fsPath + ' · version ' + doc.version + '\n' + details.text);
            output.show(true);
            return reply;
        } catch (error) {
            if (request!==active) return;
            clear();
            throw error;
        }
    }
    context.subscriptions.push(output,
        api.workspace.onDidChangeTextDocument(e=>{ if (e.contentChanges.length) clear(e.document); }),
        api.workspace.onDidCloseTextDocument(clear), client.onDidChangeState(()=>clear()),
        api.languages.registerHoverProvider({language:'monadsharp',scheme:'file'}, {
            provideHover(doc,position) {
                if (doc!==active?.doc || doc.version!==active.version || !active.details) return;
                const {sites,scope,domain} = active.details;
                // For a nested expression show the innermost matching site.
                const found = sites.findLast(s=>s.range.contains(position) && !s.range.end.isEqual(position));
                if (!found) return;
                const text = new api.MarkdownString();
                text.appendText([found.message,domain,scope].join('\n\n'));
                return new api.Hover(text,found.range);
            }
        }));
    return {clear, explain};
}

module.exports = {register};
