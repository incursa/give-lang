// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');

module.exports = async (session, updates) => {
    const files = new Map();
    const diagnostics = new Map();
    const save = item => diagnostics.set(item.uri, item);
    const locate = (text, index) => {
        assert.ok(index >= 0);
        const lines = text.slice(0, index).split(/\r\n|\r|\n/);
        return {line:lines.length-1, character:lines.at(-1).length};
    };
    function query(method, name, token, offset = 1) {
        const {doc, text} = files.get(name);
        const index = text.indexOf(token);
        assert.ok(index >= 0, token);
        return session.sendRequest('textDocument/' + method,
            {textDocument:doc, position:locate(text, index + offset)});
    }
    const bind = names => session.sendRequest('monadsharp/givePackage',
        {textDocuments:names.map(name => files.get(name).doc)});
    const edit = (name, text) => {
        const file = files.get(name);
        file.text = text;
        file.doc.version++;
        return session.sendNotification('textDocument/didChange', {textDocument:file.doc, contentChanges:[{text}]});
    };
    function problems(name) {
        const {doc} = files.get(name);
        const status = diagnostics.get(doc.uri);
        assert.equal(status.version, doc.version);
        return status.diagnostics;
    }
    async function target(name, token, file, declaration, offset = 0) {
        const {doc, text} = files.get(file);
        const found = await query('definition', name, token);
        assert.equal(found.uri, doc.uri);
        assert.deepEqual(found.range.start, locate(text, text.indexOf(declaration) + offset));
    }

    updates.on('update', save);
    const group = ['Agenda', 'Move', 'Periods', 'Instants'];
    const all = [...group, 'Window'];
    try {
        // Model the four open buffers of the guide. No sibling manifest,
        // package search or path read by the server.
        for (const name of all) {
            const text = fs.readFileSync(path.resolve(__dirname, '../../../examples/periods', name + '.gv'), 'utf8');
            const doc = {uri:'file:///offline/periods/' + name + '.gv', version:1};
            files.set(name, {doc,text});
            await session.sendNotification('textDocument/didOpen', {textDocument:{...doc,text,languageId:'monadsharp'}});
        }
        assert.equal((await bind(all)).valid, false);
        const [foreign] = problems('Window');
        assert.equal(foreign.code, 'GV4011');
        assert.match(foreign.message, /foreign type 'Period'/);
        assert.deepEqual(foreign.range, {start:{line:3,character:7},end:{line:3,character:13}});
        assert.deepEqual(await bind(group), {documents:4, valid:true, entries:2});
        for (const name of group) assert.deepEqual(problems(name), []);
        await target('Agenda','Move(original','Move','Move(Period');
        await target('Agenda','end.ticks','Periods','end;');
        await target('Agenda','ticks;','Instants','ticks;');
        await target('Agenda','shared;','Move','shared;');
        await target('Move','SharedTicks','Periods','SharedTicks(');
        assert.match((await query('hover','Agenda','end.ticks')).contents.value,/Instant Period\.end/);
        const completions = (await query('completion','Agenda','end.ticks',0)).map(item => item.label);
        for (const member of ['start','end','SharedTicks','Contains']) assert.ok(completions.includes(member), member);
        const values = (await query('completion','Agenda','Move(original',0)).map(item => item.label);
        for (const visible of ['Move','FromTicks','original','newStart']) assert.ok(values.includes(visible), visible);
        for (const hidden of ['Later','Earlier','ValidInstant','Ordered','var','return']) assert.ok(!values.includes(hidden), hidden);
        const no = (await query('completion','Agenda','original };',0)).map(item => item.label);
        assert.ok(no.includes('original') && !no.includes('return'));

        const agenda = files.get('Agenda').text;
        const wrong = agenda.replace('Move(original, newStart)','Move(original, accept)');
        await edit('Agenda', wrong);
        assert.equal(await query('definition','Agenda','Move(original'), null);
        assert.ok(!(await query('completion','Agenda','Move(original',0)).some(item => item.label === 'Move'));
        const [fault] = problems('Agenda');
        assert.equal(fault.code, 'MS5108');
        assert.deepEqual(fault.range.start, locate(wrong, wrong.indexOf('accept) }')));
        await edit('Agenda', agenda);
        await target('Agenda','Move(original','Move','Move(Period');
        assert.deepEqual(problems('Agenda'), []);
        assert.deepEqual(await bind([...group].reverse()), {documents:4, valid:true, entries:2});
        await target('Agenda','ticks;','Instants','ticks;');
        console.log('PASS four-file Period update, foreign result, member navigation, visibility and repair');
    } finally {
        updates.off('update', save);
        await bind([]);
        for (const {doc} of files.values())
            await session.sendNotification('textDocument/didClose',{textDocument:doc});
    }
};
