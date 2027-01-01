// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const view = 'monadsharp.dataTrace';

// A recording needs previews, never the full result or the input buffer.
// Cap again after escaping control characters and avoid cutting surrogate pairs.
function preview(value) {
    if (typeof value !== 'string') return '';
    const text = value.slice(0, 101).replace(/\n/g, '\\n').replace(/\r/g, '\\r').replace(/\t/g, '\\t')
        .replace(/[\u0000-\u001f\u007f-\u009f\u2028\u2029]/g, '�');
    if (text.length <= 100) return text || '""';
    return text.slice(0, 99).replace(/[\ud800-\udbff]$/, '') + '…';
}

function staticDemand(value) {
    return ['required', 'possible', 'unused'].includes(value) ? value : 'unknown';
}

function project(doc, graph, input) {
    const source = doc.getText();
    function location(span) {
        const { start, length, end = start + length } = span;
        const bisectsPair = offset => /[\udc00-\udfff]/.test(source[offset]);
        if (!Number.isInteger(start) || !Number.isInteger(length) || length <= 0 ||
            start < 0 || end !== start + length || end > source.length || bisectsPair(start) || bisectsPair(end))
            throw new Error('Invalid data source span.');
        const from = doc.positionAt(start);
        const to = doc.positionAt(end);
        if (doc.offsetAt(from) !== start || doc.offsetAt(to) !== end)
            throw new Error('Data source positions do not match the document.');
        return { from, to, label: 'L' + (from.line + 1) + ':' + (from.character + 1) };
    }

    function slot(node, id) {
        if (node.id !== id) throw new Error('Unexpected data slot ' + node.id);
        return { guards: [], after: [], ...node, location: location(node.span),
            calls: (node.callSites || []).map(location) };
    }

    const slots = [input ? slot(input, 0) :
        { id: 0, op: 'Source', kind: 'text', inputs: [], after: [], guards: [], calls: [] }];
    for (const node of graph.nodes) slots.push(slot(node, slots.length));
    return { doc, source, version: doc.version, slots };
}

function record(doc, graph, report, { demand, explanations } = {}) {
    if (doc.isDirty || doc.isClosed) throw new Error('Save the source and run again to inspect it.');
    const snapshot = project(doc, graph);
    const { slots } = snapshot;
    if (explanations !== undefined && (!Array.isArray(explanations) || explanations.length !== report.events.length))
        throw new Error('Expected one explanation per recorded event.');
    const events = report.events.map((event, i) => {
        if (event.index !== i || !Number.isInteger(event.id) || !slots[event.id])
            throw new Error('Invalid data trace event ' + i);
        const why = explanations?.[i];
        if (explanations && (why?.index !== i || why.id !== event.id || typeof why.reason !== 'string' ||
            !Array.isArray(why.dependencies) || !why.dependencies.every(id => Number.isInteger(id) && slots[id])))
            throw new Error('Invalid explanation for event ' + i);
        const type = slots[event.id].kind;
        let value = preview(event.preview);
        if (type === 'bytes' && !/^\d+ bytes$/.test(value)) value = '';
        if (type === 'lines' && !/^\d+ lines$/.test(value)) value = '';
        return { index: i, kind: event.kind, id: event.id, live: event.live, value, error: preview(event.error), why };
    });
    if (!events.length || events.at(-1).kind !== 'drain' || events.at(-1).id !== graph.result)
        throw new Error('Expected a complete data recording through drain.');
    return { ...snapshot, events, success: report.success, demand };
}

function slotName(slot) {
    const detail = slot.resource != null ? '(input.' + preview(slot.resource) + ')' :
        slot.literal != null ? ' ' + slot.literal : '';
    return '$' + slot.id + ' ' + slot.op + detail;
}

function group(rows, label, children, expanded = true) {
    if (children.length) rows.push({ label, children, expanded, description: String(children.length) });
}

function callers(rows, node, index) {
    group(rows, 'Call sites', node.calls.map((location, i) => ({
        label: 'Caller ' + (i + 1), description: location.label, location, index, icon: 'call-outgoing'
    })));
}

const roles = {
    input: 'Input', after: 'Prior success or skip', guardTrue: 'Guard ≠ 0', guardFalse: 'Guard = 0',
    condition: 'Condition', then: 'If nonzero', else: 'If zero'
};

// Static rows navigate by slot. Do not manufacture a timeline or imply that
// a possible input executed just because its producer appears in the graph.
function explainSlot({ slots, result }, id) {
    const node = slots[id];
    function link(slot, role, edge) {
        let demand = staticDemand(slot.demand);
        if (edge) {
            demand = 'unknown';
            if (edge.required === true) demand = 'required';
            if (edge.required === false && staticDemand(node.demand) !== 'unknown')
                demand = node.demand === 'unused' ? 'unused' : 'conditional';
        } else if (slot.settlementRequired === true && demand !== 'required') demand += ' · must settle';
        return { label: role + ' · ' + slotName(slot), index: slot.id, location: slot.location,
            description: [slot.kind, demand, slot.location.label].join(' · '), icon: 'references' };
    }
    const rows = [
        { label: 'Static dependencies', description: 'No execution', icon: 'type-hierarchy' },
        link(node, id === result ? 'Result' : 'Current'),
        { label: node.reason, icon: 'info' }
    ];
    callers(rows, node, id);
    group(rows, 'Dependencies', node.dependencies.map(edge =>
        link(slots[edge.id], roles[edge.role], edge)));
    group(rows, 'Slots', slots.map(slot => link(slot, slot.id === result ? 'Result' : 'Slot')), false);
    return rows;
}

// Rebuild from the prefix on every move. Publication and drain are scope events,
// not replacements for the operation that produced the value.
function inspect(trace, cursor) {
    const { slots, events } = trace;
    const current = events[cursor];
    const node = slots[current.id];
    const latest = new Map();
    const issues = [];
    let published;
    let peak = 0;
    for (let i = 0; i <= cursor; ++i) {
        const event = events[i];
        peak = Math.max(peak, event.live);
        if (event.kind === 'publish') published = event;
        else if (event.kind !== 'drain') latest.set(event.id, event);
        if (['failed', 'cancel-request', 'canceled'].includes(event.kind)) issues.push(event);
    }

    function link(label, id, event, icon, location = slots[id].location) {
        const detail = event ? [event.kind, event.error || event.value] : ['no event yet'];
        return { label, icon, index: event?.index ?? cursor, location,
            description: [slots[id].kind, ...detail, location?.label].filter(Boolean).join(' · ') };
    }
    function eventRow(event, label, icon = 'history') {
        return link(label + ' · ' + slotName(slots[event.id]), event.id, event, icon);
    }
    const summary = current.kind === 'drain' ? (trace.success ? 'Completed' : 'Failed') : 'Recorded';
    const rows = [
        { label: summary + ' · Event #' + cursor,
            icon: current.kind !== 'drain' ? 'history' : trace.success ? 'pass' : 'error',
            description: current.live + ' live · peak ' + peak },
        eventRow(current, 'Current', 'debug-pause')
    ];
    if (published && published !== current) rows.push(eventRow(published, 'Published', 'export'));

    const policy = ['deferred', 'prefetch', 'eager'].includes(trace.demand) ? trace.demand : 'unknown';
    rows.push({ label: 'Demand', description: policy, icon: 'settings-gear' });
    if (current.why) {
        rows.push({ label: preview(current.why.reason), icon: 'info' });
        group(rows, 'Event dependencies', current.why.dependencies.map(id =>
            link(slotName(slots[id]), id, latest.get(id), 'references')));
    }
    callers(rows, node, cursor);

    const dependencies = [];
    function edge(role, id) {
        dependencies.push(link(role + ' · ' + slotName(slots[id]), id, latest.get(id), 'references'));
    }
    for (const guard of node.guards)
        edge(guard > 0 ? 'Guard ≠ 0' : 'Guard = 0', Math.abs(guard));
    if (node.op === 'Select') {
        const [predicate, yes, no] = node.inputs;
        edge('Condition', predicate);
        const test = latest.get(predicate);
        if (test?.kind === 'ok' && /^-?\d+$/.test(test.value)) {
            const truth = Number(test.value) !== 0;
            edge('Chosen value', truth ? yes : no);
            edge('Ignored value', truth ? no : yes);
        } else {
            edge('If nonzero', yes);
            edge('If zero', no);
        }
    } else node.inputs.forEach((id, i) => edge('Input ' + (i + 1), id));
    for (const id of node.after) edge('Prior success', id);
    group(rows, current.why ? 'Graph dependencies' : 'Dependencies', dependencies);
    group(rows, 'In progress', [...latest.values()].filter(e => e.kind === 'start' || e.kind === 'cancel-request')
        .map(e => eventRow(e, 'Started', 'watch')));
    group(rows, 'Failures and cancellation', issues.map(e => eventRow(e, '#' + e.index,
        e.kind === 'failed' ? 'error' : 'circle-slash')));
    group(rows, 'Slots', slots.map(slot => link(slotName(slot), slot.id, latest.get(slot.id), 'symbol-variable')), false);
    group(rows, 'Recorded events', events.map((e, i) => i > cursor
        ? { label: '#' + i + ' · Later event', index: i, icon: 'arrow-right', location: slots[e.id].location }
        : eventRow(e, '#' + i, i === cursor ? 'debug-pause' : 'history')), false);
    return rows;
}

/**
 * Register one tree and its navigation commands for the extension lifetime.
 * show(doc, graph, report, { demand, explanations }?) replays a complete recording.
 * The caller checks the compiled source against the saved document before show.
 * explain(editor, client) queries the current LSP buffer, including unsaved edits.
 * It returns the response with the selected slot, or undefined on cancel or replacement.
 */
function setup(vscode, context) {
    const changed = new vscode.EventEmitter();
    const { commands, workspace, window } = vscode;
    let trace, cursor, tree = [], revision = 0, request = 0;
    const provider = {
        onDidChangeTreeData: changed.event,
        getChildren: item => item ? item.children || [] : tree,
        getTreeItem(row) {
            const states = vscode.TreeItemCollapsibleState;
            const item = new vscode.TreeItem(row.label, row.children ?
                (row.expanded ? states.Expanded : states.Collapsed) : states.None);
            item.description = row.description;
            if (row.children) item.id = row.label;
            item.tooltip = [row.label, row.description].filter(Boolean).join(' · ');
            if (row.icon) item.iconPath = new vscode.ThemeIcon(row.icon);
            // Keep command arguments opaque. Never accept a document or range from a caller.
            if (row.index !== undefined) item.command = { command: view + '.select',
                title: 'Inspect source', arguments: [row.revision, row.key] };
            return item;
        }
    };

    let links = [];
    function refresh(rows) {
        tree = rows;
        links = [];
        for (const row of rows) {
            for (const child of row.children || [row]) {
                if (child.index === undefined) continue;
                child.revision = revision;
                child.key = links.push(child) - 1;
            }
        }
        changed.fire(undefined);
        return Promise.all([
            commands.executeCommand('setContext', view + '.active', true),
            commands.executeCommand('setContext', view + '.canBack', !!trace?.events && cursor > 0),
            commands.executeCommand('setContext', view + '.canForward', !!trace?.events && cursor < trace.events.length - 1)
        ]);
    }

    function invalidate(doc, reason = 'Source changed or closed. ') {
        if (!trace || doc !== trace.doc) return;
        const action = trace.events ? 'Record again.' : 'Explain again.';
        trace = undefined;
        ++revision;
        return refresh([{ label: reason + action, icon: 'warning' }]);
    }

    function current(token) {
        if (!trace || token !== revision) return false;
        const { doc, source, version } = trace;
        if (!doc.isClosed && (!trace.events || !doc.isDirty) &&
            doc.version === version && doc.getText() === source) return true;
        invalidate(doc);
        return false;
    }

    async function move(index, location, focus = false) {
        if (!current(revision)) return;
        const point = (trace.events ?? trace.slots)[index];
        if (!point) return;
        const token = ++revision;
        cursor = index;
        const target = location ?? trace.slots[point.id].location;
        await refresh(trace.events ? inspect(trace, index) : explainSlot(trace, index));
        if (focus && current(token)) await commands.executeCommand(view + '.focus');
        if (!target || !current(token)) return;
        let editor;
        try {
            editor = await window.showTextDocument(trace.doc, { preserveFocus: true });
        } catch (error) {
            if (current(token)) throw error;
            return; // Closing or replacing the document can also reject the open.
        }
        if (!current(token) || editor.document !== trace.doc) return;
        const selection = new vscode.Selection(target.from, target.to);
        editor.selection = selection;
        editor.revealRange(selection, vscode.TextEditorRevealType.InCenterIfOutsideViewport);
    }

    context.subscriptions.push(changed, window.registerTreeDataProvider(view, provider),
        workspace.onDidChangeTextDocument(e => {
            if (e.document === trace?.doc) current(revision);
        }),
        workspace.onDidCloseTextDocument(invalidate),
        commands.registerCommand(view + '.back', () => trace?.events && move(cursor - 1)),
        commands.registerCommand(view + '.forward', () => trace?.events && move(cursor + 1)),
        commands.registerCommand(view + '.select', (token, key) => {
            if (!current(token) || !Number.isInteger(key)) return;
            const row = links[key];
            if (row) return move(row.index, row.location);
        }),
        { dispose() { ++request; ++revision; trace = undefined; tree = []; links = []; } });

    return {
        profileChanged(doc) {
            return invalidate(doc, 'Profile changed. ');
        },
        show(doc, graph, report, details) {
            ++request;
            trace = record(doc, graph, report, details);
            return move(trace.events.length - 1, undefined, true);
        },

        async explain(editor, client) {
            const token = ++request;
            const doc = editor.document;
            const checkProfile = require('./profile').guard(doc, 'data');
            const source = doc.getText();
            const textDocument = { uri: doc.uri.toString(), version: doc.version };
            const { line, character } = editor.selection.active;
            const response = await client.sendRequest('monadsharp/explainData', {
                textDocument, position: { line, character }
            });
            function checkVersion() {
                checkProfile();
                if (doc.isClosed || doc.version !== textDocument.version || doc.getText() !== source ||
                    response.version !== textDocument.version || response.uri !== textDocument.uri)
                    throw new Error('Document changed. Explain again on the current version.');
            }
            if (request !== token) return;
            checkVersion();
            if (!response.complete || !response.graph || !response.input)
                throw new Error(response.diagnostics?.[0]?.message ||
                    'Explain Data Dependencies requires a complete mixed data program.');

            const { graph, matches } = response;
            const snapshot = project(doc, graph, response.input);
            if (![graph.result, ...matches].every(id => Number.isInteger(id) && snapshot.slots[id]))
                throw new Error('Invalid data slot in explanation.');
            let selected = matches[0] ?? graph.result;
            if (matches.length > 1) {
                const choices = matches.map(id => {
                    const slot = snapshot.slots[id];
                    return { id, label: slotName(slot), description: slot.kind + ' · ' + staticDemand(slot.demand),
                        detail: [...slot.calls, slot.location].map(p => p.label).join(' → ') };
                });
                const pick = await window.showQuickPick(choices, { title: 'Explain a data operation' });
                if (!pick || token !== request) return;
                checkVersion();
                selected = pick.id;
            }
            trace = { ...snapshot, result: graph.result };
            await move(selected, undefined, true);
            if (token !== request) return;
            checkVersion();
            return { ...response, selected };
        }
    };
}

module.exports = { setup };
