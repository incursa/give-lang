// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const path = require('node:path');
const fs = require('node:fs/promises');
const {ranges} = require('./linkedLocations');
const {createHash,randomBytes} = require('node:crypto');

const host = 'Give.Local.Table';
const hash = data => createHash('sha256').update(data).digest('hex');
const hex = /^[0-9a-f]{64}$/;
const qualified = /^[A-Za-z_][A-Za-z0-9_]*(?:\.[A-Za-z_][A-Za-z0-9_]*)+$/;
const sibling = /^[A-Za-z0-9_][A-Za-z0-9_. -]{0,199}$/;
const expected = 'Save the output of give inspect --package beside the bound source as SOURCE.gv.binding.json. '+
    'Use SOURCE.gv.reads.json as the table and bind all the pinned modules from that directory.';

function requireValue(test) {
    if (!test) throw new Error(expected);
}

// This receipt describes the exact CLI build. It cannot supply a path,
// command, approval, debugger configuration or alternative provider.
async function review(doc, binding) {
    const file = path.basename(doc.uri.fsPath);
    const folder = path.dirname(doc.uri.fsPath);
    const table = file+'.reads.json', receipt = file+'.binding.json';
    const location = path.join(folder,receipt);
    requireValue(sibling.test(file) && /\.(gv|give)$/.test(file) &&
        binding.recordEntries?.length === 0 && binding.pins?.length >= 1 && binding.pins.length <= 63);
    let bytes, saved;
    try {
        const info = await fs.lstat(location);
        requireValue(info.isFile() && info.size <= 65536 && await fs.realpath(location) === location);
        bytes = await fs.readFile(location);
        saved = JSON.parse(bytes.toString('utf8'));
    } catch { throw new Error(expected); }
    const identity = saved?.identity;
    const {entry,source,modules,packageSha256,read,tableSha256} = identity ?? {};
    const name = read?.name;
    requireValue(typeof entry === 'string' && entry.length <= 210 && qualified.test(entry) &&
        typeof name === 'string' && name.length <= 210 && name.startsWith('host.') && qualified.test(name) &&
        source?.file === file && [packageSha256,source.sha256,source.projectSha256,tableSha256,saved.grantSha256]
            .every(digest => typeof digest === 'string' && hex.test(digest)) &&
        Array.isArray(modules) && modules.length === binding.pins.length);
    const pins = Object.create(null);
    const files = {[file]:source.sha256,[file+'.json']:source.projectSha256,[table]:tableSha256,[receipt]:hash(bytes)};
    let previous = '';
    for (const item of modules) {
        requireValue(typeof item?.name === 'string' && item.name > previous && item.name.length <= 210 &&
            /^[A-Za-z_][A-Za-z0-9_.]*$/.test(item.name) &&
            typeof item.sha256 === 'string' && hex.test(item.sha256));
        const pin = binding.pins.find(p=>p.sha256 === item.sha256);
        requireValue(pin?.uri?.scheme === 'file' && !pin.uri.authority && !pin.uri.query && !pin.uri.fragment &&
            path.dirname(pin.uri.fsPath) === folder);
        const label = path.basename(pin.uri.fsPath);
        requireValue(sibling.test(label) && !Object.hasOwn(files,label) && !Object.hasOwn(pins,label) &&
            label !== 'application.json');
        pins[label] = item.sha256;
        previous = item.name;
    }
    // Canonical CLI output uses ASCII labels, ordered module names and a
    // fixed typed contract. The kit rebinds the source again before start.
    const ports = {inputs:['int'],output:'int'};
    const description = {
        schema:'give.local-binding.v1',host,entry,...ports,
        source:{file,sha256:source.sha256,projectSha256:source.projectSha256},
        modules:modules.map(({name,sha256})=>({name,sha256})),packageSha256,
        read:{name,...ports,effect:'read'},tableSha256
    };
    const grantSha256 = hash(JSON.stringify(description));
    requireValue(grantSha256 === saved.grantSha256 &&
        JSON.stringify({identity:description,grantSha256}) === bytes.toString('utf8').trimEnd());
    return {
        registration:{host,entry,sources:[file],recordEntries:[],canPublish:false,
            operations:[name],files,table:Object.freeze({source:file,grantSha256,modules:Object.freeze(Object.keys(pins))})},
        version:{pins,package:packageSha256}
    };
}

function integer(text) {
    if (typeof text !== 'string' || !/^(0|-?[1-9][0-9]{0,9})$/.test(text) ||
        Number(text) < -2147483648 || Number(text) > 2147483647)
        return 'Enter one signed 32-bit decimal integer without leading zeros.';
}

async function choose(window, guard, suggested) {
    const {entry,operations:[provider],table} = guard.registration;
    if (suggested.length && (suggested.length !== 1 || integer(suggested[0])))
        throw new Error('Only one signed integer can be suggested for a table request.');
    const text = await window.showInputBox({
        title:entry+' · '+provider, prompt:'Input for one local request. Approval comes next.',
        value:suggested[0],validateInput:integer
    });
    if (text === undefined) return;
    if (integer(text)) throw new Error(integer(text));
    await guard.check();
    const allow = {label:'Start one read-only request',description:entry+'('+text+')',
        detail:'Read '+provider+' · SHA-256 '+table.grantSha256};
    const pick = await window.showQuickPick([{label:'Cancel'},allow],{
        title:host+' · '+provider,placeHolder:'Use this reviewed table once, in memory. No writes or network.'
    });
    if (pick !== allow) return;
    // A signed input can repeat. It is never a session identity.
    // Sample the full positive Int64 range uniformly. Zero is reserved.
    let id;
    do {
        id = randomBytes(8).readBigUInt64BE() >> 1n;
    } while (id === 0n);
    return Object.freeze({requestId:id.toString(),scenario:'table',input:Number(text)});
}

// Optional navigation evidence from the same reviewed host invocation.
// Neither a table approval nor a replayed event identifies an editable site.
function pendingLookup(view, {doc,registration}) {
    const {entry,operations,table} = registration;
    const {events,pendingSites:sites,calls} = view;
    if (view.stage !== 'held' || view.finished !== false || view.truncated !== false ||
        view.writes !== 0 || operations.length !== 1 || !Array.isArray(sites) ||
        sites.length !== calls || calls < 1 || events.length !== 3 * calls) return;
    const pending = new Map(), slots = new Set(), starts = new Set();
    const provider = operations[0], read = provider.split('.').pop();
    try {
        const text = doc.getText();
        const position = ranges([text]);
        const check = (s,name) => {
            const {line,column,endLine,endColumn} = position(0,s.start,s.length);
            const call = text.slice(s.start,s.start+s.length);
            if (s.file !== table.source || s.line !== line || s.column !== column ||
                s.endLine !== endLine || s.endColumn !== endColumn || !call.startsWith(name) ||
                !call.slice(name.length).trimStart().startsWith('(') || !call.endsWith(')')) return;
            return {line,column,endLine,endColumn};
        };
        for (const [i,s] of sites.entries()) {
            if (s.provider !== provider || s.occurrence !== i + 1 || !Number.isSafeInteger(s.slot) ||
                s.slot <= 0 || slots.has(s.slot) || s.outer.method !== entry || starts.has(s.outer.start) ||
                !['admitted','started','pending'].every((phase,j) => {
                    const e = events[3*i+j];
                    return e.phase === phase && e.occurrence === s.occurrence && e.slot === s.slot &&
                        e.provider === provider;
                })) return;
            slots.add(s.slot);
            starts.add(s.outer.start);
            let inside;
            if (s.inside !== undefined) {
                const name = s.inside.method;
                if (typeof name !== 'string' || !qualified.test(name) || name === entry ||
                    name.slice(0,name.lastIndexOf('.')) !== entry.slice(0,entry.lastIndexOf('.'))) return;
                const inner = check(s.inside,read);
                if (!inner) return;
                inside = Object.freeze({...inner,read,helper:name.split('.').pop()});
            }
            const outer = check(s.outer,inside?.helper ?? read);
            if (!outer) return;
            const row = Object.freeze(events[3*i+2]);
            pending.set(row,Object.freeze({uri:doc.uri,...outer,...(inside && {inside})}));
        }
        return pending;
    } catch { /* Invalid navigation evidence must not prevent cancellation and drain. */ }
}

module.exports = {review,choose,pendingLookup};
