// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const { basename, isAbsolute } = require('node:path');

// The host verifies composition and file provenance. Check the complete wire
// map before exposing any of it. JS string lengths count UTF-16 code units.
function validOrigins(program) {
    const { origins, documents, sites } = program;
    if (!origins || !documents || documents[program.path] !== program.source) return false;
    const files = new Map();
    for (const [file, source] of Object.entries(documents)) {
        if (!isAbsolute(file) || typeof source !== 'string') return false;
        files.set(file, source.split(/\r\n|[\r\n]/));
    }
    function valid(frame) {
        if (!frame) return false;
        const { path, line, column, endLine, endColumn } = frame;
        const lines = files.get(path);
        const inside = (l, c) => Number.isInteger(l) && Number.isInteger(c) && l > 0 && l <= lines.length
            && c > 0 && c <= lines[l - 1].length + 1;
        return lines && inside(line, column) && inside(endLine, endColumn)
            && (endLine > line || (endLine === line && endColumn > column));
    }
    return Object.entries(sites).every(([id, site]) => Array.isArray(origins[id]) &&
        origins[id].length === site.calls.length && origins[id].every(valid));
}

// Outermost call to leaf. Older headers only carry the line of each caller.
function generatedPositions(program, id) {
    const { callLines = [], line, column, endLine, endColumn } = program.sites[id];
    return [...callLines.map(line => ({ path: program.path, line, column: 1 })),
        { path: program.path, line, column, endLine, endColumn }];
}

// Source headers are immutable over the lifetime of a run. Cache the check
// so a tree with many events validates a given document set only once.
const checked = new WeakMap();
function positions(program, id) {
    if (!program.origins) return generatedPositions(program, id);
    if (!checked.has(program)) checked.set(program, validOrigins(program));
    return checked.get(program) ? program.origins[id] : generatedPositions(program, id);
}

function sourceFrames(program, id) {
    const calls = program.sites[id].calls;
    return positions(program, id).map(({ path, ...position }, i) => ({
        id: calls.length - i, name: calls[i], source: { name: basename(path), path }, ...position
    })).reverse();
}

function variable(name, value, type) {
    return { name, value: String(value), type, variablesReference: 0 };
}

// Keep the original operand indices, including repeated uses of one value.
// A select consumes its test and at most one alternative.
function operands(node, settled) {
    if (node.op !== 'select') return node.inputs.map((id, i) => [i, id]);
    const test = settled.get(node.inputs[0]);
    const result = [[0, node.inputs[0]]];
    if (test?.kind === 'ok') {
        const i = test.value !== 0 ? 1 : 2;
        result.push([i, node.inputs[i]]);
    }
    return result;
}

// Match Runtime.Ready. Report the first decisive blocker ahead of waits.
// Ordering requires settlement only, including failure or cancellation.
function dependency(node, settled) {
    for (const guard of node.guards) {
        const test = settled.get(guard.id);
        if (!test) return 'waiting for guard ' + guard.id;
        if (test.kind !== 'ok') return 'guard ' + guard.id + ' ' + test.kind;
        if ((test.value !== 0) !== guard.nonzero) return 'unselected by guard ' + guard.id;
    }
    let wait;
    for (const id of node.success) {
        const prior = settled.get(id);
        if (!prior) wait ??= 'waiting for serial success of ' + id;
        else if (prior.kind !== 'ok' && prior.kind !== 'skipped') return 'serial predecessor ' + id + ' ' + prior.kind;
    }
    for (const [, id] of operands(node, settled)) {
        const input = settled.get(id);
        if (!input) wait ??= 'waiting for input ' + id;
        else if (input.kind !== 'ok') return 'input ' + id + ' ' + input.kind;
    }
    if (wait) return wait;
    const earlier = node.order.find(id => !settled.has(id));
    if (earlier) return 'waiting for resource order after ' + earlier;
}

function createState(program, events, index = events.length - 1) {
    const groups = new Map();
    const scopes = [];
    function scope(name, entries) {
        const variablesReference = groups.size + 1;
        groups.set(variablesReference, entries);
        scopes.push({ name, variablesReference, namedVariables: entries.length, expensive: false });
    }

    const frames = [];
    const state = {
        frames,
        scopes: id => frames.some(f => f.id === id) ? scopes : [],
        variables: ref => groups.get(ref) ?? []
    };
    if (!Number.isInteger(index) || index < 0 || index >= events.length) return state;

    const nodes = new Map(program.graph.nodes.map(n => [n.id, n]));
    const current = events[index];
    const node = nodes.get(current.id);
    frames.push(...sourceFrames(program, node.id));

    const settled = new Map();
    const active = new Map();
    const blocked = new Map();
    const finished = [];
    const issues = [];
    // Replay only this prefix. Publication and drain are notifications, not
    // new outcomes. A cancellation request leaves the provider outstanding.
    for (let i = 0; i <= index; i++) {
        const event = events[i];
        const { id, kind, value, error } = event;
        if (kind === 'publish' || kind === 'drain') continue;
        if (kind === 'start') {
            if (nodes.get(id).op === 'read') active.set(id, 'running');
            continue;
        }
        if (kind === 'cancel-request') {
            active.set(id, 'cancel requested');
        } else {
            active.delete(id);
            // Preserve the reason at settlement even if another input fails later.
            if (kind === 'blocked') blocked.set(id, dependency(nodes.get(id), settled) ?? error ?? 'blocked');
            settled.set(id, event);
            if (kind === 'ok') finished.push(variable(id, value, 'int'));
            if (kind !== 'failed' && kind !== 'canceled') continue;
        }
        issues.push(variable(id + ' · ' + kind, error ?? kind, kind));
    }

    const operation = [
        variable('Node', node.id, 'occurrence'),
        variable('Operation', node.op, 'operation'),
        variable('Event', current.kind, 'transition')
    ];
    if (node.resource != null) operation.push(variable('Resource', node.resource, 'resource'));
    if (current.value != null) operation.push(variable('Value', current.value, 'int'));
    if (current.error != null) operation.push(variable('Error', current.error, 'string'));
    if (blocked.has(node.id)) operation.push(variable('Reason', blocked.get(node.id), 'dependency'));
    scope('Current operation', operation);

    scope('Inputs', operands(node, settled).map(([i, id]) => {
        const input = settled.get(id);
        return variable('[' + i + '] ' + id, input?.value ?? input?.kind ?? active.get(id) ?? 'pending',
            input?.kind === 'ok' ? 'int' : 'state');
    }));
    scope('Active reads', Array.from(active, ([id, status]) =>
        variable(id, nodes.get(id).resource + ' · ' + status, 'read')));
    scope('Finished values', finished);

    const dependencies = [];
    for (const n of nodes.values()) {
        if (blocked.has(n.id)) dependencies.push(variable(n.id, blocked.get(n.id), 'blocked'));
        else if (!settled.has(n.id) && !active.has(n.id)) {
            const reason = dependency(n, settled);
            if (reason) dependencies.push(variable(n.id, reason, 'pending'));
        }
    }
    scope('Blocked dependencies', dependencies);
    scope('Failures and cancellation', issues);
    return state;
}

module.exports = { createState, validOrigins, generatedPositions, positions };
