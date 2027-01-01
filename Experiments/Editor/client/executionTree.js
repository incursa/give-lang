// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const { basename } = require('node:path');
const { positions } = require('./debugState');

// Rows point to recorded events, not merely a line. Multiple expansions of
// one helper and two operations on the same line stay independently inspectable.
function rows(program, events, index) {
    const nodes = new Map(program.graph.nodes.map(n => [n.id, n]));
    const latest = new Map();
    const history = [];
    function row(i, label) {
        const event = events[i];
        const site = program.sites[event.id];
        const stack = positions(program, event.id);
        const leaf = stack.at(-1);
        const location = p => p.path ? basename(p.path) + ':' + p.line + ':' + p.column : 'L' + p.line;
        const status = event.error ?? event.value;
        return {
            label: label || event.id, index: i,
            description: event.kind + (status == null ? '' : ' · ' + status) + ' · ' + location(leaf),
            tooltip: '#' + (i + 1) + ' · ' + event.id + '\n' +
                stack.map((p, depth) => site.calls[depth] + ' · ' + location(p)).join('\n'),
            icon: i === index ? 'debug-pause' : 'history'
        };
    }
    for (let i = 0; i <= index; i++) {
        const event = events[i];
        if (event.kind !== 'publish' && event.kind !== 'drain') latest.set(event.id, i);
        history.push(row(i, '#' + (i + 1) + '  ' + event.id));
    }
    const result = [row(index, (index + 1 < events.length ? 'History' : program.recorded ? 'Recording' : 'Live') + ' · ' + events[index].id)];
    if (index + 1 < events.length)
        result.push({ label:program.recorded ? 'Return to last visited event' : 'Return to live pause', icon:'debug-continue', index:events.length - 1 });
    const node = nodes.get(events[index].id);
    const deps = [];
    function link(label, id) {
        const i = latest.get(id);
        deps.push(i === undefined ? { label:label + ' · ' + id, description:'no event yet', icon:'clock' }
            : row(i, label + ' · ' + id));
    }
    for (const guard of node.guards) link('Guard ' + (guard.nonzero ? '≠ 0' : '= 0'), guard.id);
    if (node.op === 'select') {
        const [test, yes, no] = node.inputs;
        link('Condition', test);
        const decision = events[latest.get(test)];
        if (decision?.kind === 'ok') link('Chosen value', decision.value !== 0 ? yes : no);
    } else node.inputs.forEach((id, i) => link('Input ' + (i + 1), id));
    for (const id of node.success) link('Prior success', id);
    for (const id of node.order) link('Prior settlement', id);
    const active = [];
    for (const [id, i] of latest)
        if (['start','cancel-request'].includes(events[i].kind)) active.push(row(i, id));
    for (const [label, children] of [['In progress', active], ['Dependencies', deps], ['Recorded events', history.reverse()]])
        if (children.length) result.push({ label, description:String(children.length), children });
    return result;
}

function register(api, context) {
    const snapshots = new Map();
    const changed = new api.EventEmitter();
    function refresh() { changed.fire(undefined); }
    const provider = {
        onDidChangeTreeData: changed.event,
        getChildren(item) {
            if (item) return item.children || [];
            const session = api.debug.activeDebugSession;
            return snapshots.get(session?.id)?.items || [];
        },
        getTreeItem(item) {
            const expanded = item.label !== 'Recorded events';
            const tree = new api.TreeItem(item.label, !item.children ? api.TreeItemCollapsibleState.None :
                expanded ? api.TreeItemCollapsibleState.Expanded : api.TreeItemCollapsibleState.Collapsed);
            tree.description = item.description;
            tree.tooltip = item.tooltip;
            if (item.icon) tree.iconPath = new api.ThemeIcon(item.icon);
            if (item.index !== undefined) tree.command = {
                command: 'monadsharp.selectEvent', title: 'Inspect recorded event',
                arguments: [api.debug.activeDebugSession?.id, item.index]
            };
            return tree;
        }
    };
    context.subscriptions.push(changed, api.window.registerTreeDataProvider('monadsharp.execution', provider),
        api.debug.onDidChangeActiveDebugSession(refresh),
        api.debug.onDidTerminateDebugSession(session => { snapshots.delete(session.id); refresh(); }),
        api.commands.registerCommand('monadsharp.selectEvent', async (id, index) => {
            const session = api.debug.activeDebugSession;
            if (session?.id !== id || !snapshots.has(id)) return;
            try {
                await session.customRequest('monadsharp/selectEvent', { index });
                // Resolve again after selecting. An edit can switch every frame
                // to generated positions while a tree item remains on screen.
                const current = snapshots.get(id);
                if (current?.index !== index || api.debug.activeDebugSession?.id !== id) return;
                const p = current.leaf;
                const doc = await api.workspace.openTextDocument(api.Uri.file(p.path));
                if (snapshots.get(id) !== current || api.debug.activeDebugSession?.id !== id ||
                    doc.isDirty || doc.getText() !== current.program.documents[p.path]) return;
                const selection = new api.Range(p.line - 1, p.column - 1, p.endLine - 1, p.endColumn - 1);
                await api.window.showTextDocument(doc, { selection, preserveFocus: true });
            } catch (e) { api.window.showErrorMessage('MonadSharp · ' + e.message); }
        }));
    return (session, program, events, index) => {
        if (program) snapshots.set(session.id, {
            items: rows(program, events, index), program, index, leaf: positions(program, events[index].id).at(-1)
        });
        else snapshots.delete(session.id);
        refresh();
    };
}
module.exports = { register, rows };
