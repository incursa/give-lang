// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const {execFileSync} = require('node:child_process');
const root = path.resolve(__dirname, '../../..');

module.exports = async function application(session, updates) {
    const sources = {
        Schedule:'examples/reminders/Schedule.gv',
        ReadDelay:'examples/reminders/ReadDelay.gv',
        Calendar:'Experiments/TypesBcl/Calendar.gv',
        Periods:'examples/periods/Periods.gv',
        Instants:'examples/periods/Instants.gv'
    };
    const read = file => fs.readFileSync(path.join(root, file), 'utf8');
    const manifest = read('examples/reminders/Parts.json');
    const app = {uri:'file:///offline/examples/reminders/Parts.json', manifest};
    const events = new Map();
    const save = item => events.set(item.uri, item);
    const files = {};
    const names = Object.keys(sources);
    const bind = (group = names, application = app) =>
        session.sendRequest('monadsharp/givePackage',{textDocuments:group.map(n => files[n].doc), application});
    function issue(n) {
        const {doc} = files[n];
        const update = events.get(doc.uri);
        assert.equal(update.version, doc.version, n);
        return update.diagnostics;
    }
    const at = (text, token, delta = 0) => {
        assert(text.includes(token), token);
        const lines = text.slice(0, text.indexOf(token)+delta).split(/\r\n|\n|\r/);
        return {line:lines.length-1,character:lines.at(-1).length};
    };
    const ask = (method, n, token, delta = 1) => session.sendRequest('textDocument/'+method,
        {textDocument:files[n].doc, position:at(files[n].text,token,delta)});
    async function target(n, use, d, token, delta = 0) {
        const result = await ask('definition', n, use);
        assert.equal(result?.uri,files[d].doc.uri,use);
        assert.deepEqual(result.range.start, at(files[d].text,token,delta), use);
    }
    async function change(n, text) {
        const file = files[n];
        file.text = text;
        file.doc.version++;
        await session.sendNotification('textDocument/didChange', {textDocument:file.doc,contentChanges:[{text}]});
    }
    updates.on('update', save);
    try {
        for (const [name, relative] of Object.entries(sources)) {
            const text = read(relative);
            const doc = {uri:'file:///offline/'+relative,version:1};
            files[name] = {doc,text};
            await session.sendNotification('textDocument/didOpen', {textDocument:{...doc,languageId:'monadsharp',text}});
            if (name !== 'Schedule')
                await session.sendRequest('monadsharp/giveProject', {textDocument:doc,manifest:read(relative+'.json')});
        }
        // Use the CLI on disk while the server sees only fictional paths and open buffers.
        fs.mkdirSync(path.join(root, 'tmp'), {recursive:true});
        const dir = fs.mkdtempSync(path.join(root, 'tmp/editor-application.'));
        const give = (...args) => execFileSync(path.join(root,'give'),args,
            {cwd:root,stdio:['ignore','pipe','pipe'],timeout:120000,maxBuffer:16<<20});
        const hash = buffer => crypto.createHash('sha256').update(buffer).digest('hex');
        let composition, service;
        try {
            const compiled = give('compose','examples/reminders/Parts.json');
            const file = path.join(dir,'application.json');
            fs.writeFileSync(file, compiled);
            composition = hash(compiled.toString().trimEnd());
            service = hash(give('package','--library',file,sources.Periods,sources.Schedule,sources.Instants));
        } finally { fs.rmSync(dir,{recursive:true,force:true}); }
        const pure = await bind(['Calendar','ReadDelay']);
        assert.deepEqual(pure,{documents:2,valid:true,entries:1,composition,package:null});
        await target('ReadDelay','TryParseFixed','Calendar','TryParseFixed(');
        const baseline = await bind();
        assert.deepEqual(baseline,{documents:5,valid:true,entries:2,composition,package:service});
        for (const n of names) assert.deepEqual(issue(n), []);
        await target('Schedule','ReadDelay(raw)','ReadDelay','main(string');
        await target('Schedule','supplied &&','ReadDelay','supplied;');
        await target('Schedule','FromTicks','Periods','FromTicks(');
        await target('Schedule','end.ticks','Periods','end;');
        await target('ReadDelay','FixedDuration elapsed','Calendar','record FixedDuration',7);
        assert.match((await ask('hover','Schedule','ReadDelay(raw)')).contents.value,/Delay ReadDelay\(text raw\)/);
        const proposals = async (n,t) => (await ask('completion',n,t,0)).map(x => x.label);
        const fields = await proposals('Schedule','supplied &&');
        for (const label of ['supplied','error','ticks']) assert(fields.includes(label), JSON.stringify(fields));
        const visible = await proposals('Schedule','ReadDelay(raw)');
        assert(visible.includes('ReadDelay'));
        for (const label of ['Delay','ParseDelay','TryParseFixed','FixedDuration','ValidInstant'])
            assert(!visible.includes(label), label);
        assert((await proposals('ReadDelay','TryParseFixed(input)')).includes('TryParseFixed'));
        assert((await proposals('Calendar','DurationStep);')).includes('DurationStep'));

        assert.equal(manifest[0], '{');
        for (const broken of ['{', manifest.replace('ReadDelay.gv','Missing.gv'), manifest.replace('ReadDelay.gv','/private.gv'),
            manifest.replace('"library":','"module":'), '{"schema":"duplicate",' + manifest.slice(1),
            manifest.replace('"schema"', '"other"')])
            await assert.rejects(bind(names, {...app,manifest:broken}), e=>e.code===-32602);
        await assert.rejects(bind(['Schedule','ReadDelay']), e=>e.code===-32602);
        await target('Schedule','ReadDelay(raw)','ReadDelay','main(string');
        const prior = files.ReadDelay.text;
        await change('ReadDelay',prior.replace('TryParseFixed(input)','TryParseFixed(1)'));
        await assert.rejects(session.sendRequest('monadsharp/givePackage',{textDocuments:[{...files.ReadDelay.doc,version:1}],
            application:app}),e=>e.code===-32801);
        assert.equal(await ask('definition','Schedule','ReadDelay(raw)'),null);
        assert.equal(issue('ReadDelay')[0].code,'MS5108');
        assert.deepEqual(issue('Schedule'), []);
        await change('ReadDelay',prior);
        await target('Schedule','supplied &&','ReadDelay','supplied;');
        assert.deepEqual(issue('ReadDelay'),[]);
        const bcl = files.Calendar.text;
        await change('Calendar',bcl.replace('FoldBytes(tail,','FoldBytes(false,'));
        assert.equal(await ask('definition','Schedule','ReadDelay(raw)'), null);
        assert.equal(issue('Calendar')[0].code,'MS5108');
        await change('Calendar',bcl);
        await target('ReadDelay','TryParseFixed','Calendar','TryParseFixed(');
        assert.deepEqual(issue('Calendar'),[]);
        // An unsaved body edit changes both plans even with an unchanged signature.
        await change('ReadDelay',prior.replace('true, code, 0','true, code + 10, 0'));
        const edited = await bind();
        assert(edited.valid);
        assert.notEqual(edited.composition,baseline.composition);
        assert.notEqual(edited.package,baseline.package);
        await change('ReadDelay',prior);
        assert.deepEqual(await bind([...names].reverse()), baseline);
        const schedule = files.Schedule.text;
        await change('Schedule',schedule.replace('delay.supplied &&','delay.other &&'));
        assert.equal(await ask('definition','ReadDelay','TryParseFixed'), null);
        assert.match(issue('Schedule')[0].message,/other/);
        await change('Schedule', schedule);
        await target('Schedule','ReadDelay(raw)','ReadDelay','main(string');
        // Two independently compiled bodies. The exposed parameter belongs
        // to the first main. The return type and its fields come from the last.
        const text = 'string main(string line) { return Trim(line); }';
        const doc = {uri:'file:///offline/examples/reminders/Clean.gv',version:1};
        files.Clean = {doc, text};
        await session.sendNotification('textDocument/didOpen', {textDocument:{...doc, languageId:'monadsharp', text}});
        await session.sendRequest('monadsharp/giveProject', {textDocument:doc,
            manifest:JSON.stringify({schema:'give.project.v3',source:'Clean.gv'})});
        const chain = JSON.parse(manifest);
        chain.parts.push({name:'Paste.Clean',source:'Clean.gv'});
        chain.entries[0].calls.unshift('Paste.Clean');
        const route = () => bind([...names,'Clean'], {...app,manifest:JSON.stringify(chain)});
        const composed = await route();
        assert(composed.valid,JSON.stringify(names.map(issue)));
        assert.notEqual(composed.composition,baseline.composition);
        await target('Schedule','ReadDelay(raw)','Clean','main(string');
        await target('Schedule','supplied &&','ReadDelay','supplied;');
        assert.match((await ask('hover','Schedule','ReadDelay(raw)')).contents.value,/Delay ReadDelay\(text line\)/);
        await change('Clean','int main(string line) { return 1; }');
        assert.equal(await ask('definition','Schedule','ReadDelay(raw)'),null);
        assert.match(issue('Clean')[0].message,/Cannot pass int/);
        await change('Clean',text);
        await target('Schedule','ReadDelay(raw)','Clean','main(string');
        assert.deepEqual(await route(),composed);
        assert.deepEqual(await bind(),baseline);
        await session.sendNotification('textDocument/didClose',{textDocument:files.Calendar.doc});
        assert.equal(await ask('definition','Schedule','ReadDelay(raw)'),null);
        console.log('PASS unsaved Give application, CLI byte equality, cross-project definitions, failure recovery and detach');
    } finally {
        updates.off('update',save);
        await session.sendRequest('monadsharp/givePackage',{textDocuments:[]});
        for (const file of Object.values(files))
            await session.sendNotification('textDocument/didClose',{textDocument:file.doc});
    }
};
