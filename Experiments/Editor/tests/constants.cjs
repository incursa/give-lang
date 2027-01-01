// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');

module.exports = async function constants(session, updates, beginGroup) {
    const folder = 'file:///offline/constants/';
    const documents = [];
    const send = (method, args) => session.sendRequest('monadsharp/' + method, args);
    async function open(name, text, project = false) {
        const doc = {uri:folder + name, version:1};
        documents.push(doc);
        await session.sendNotification('textDocument/didOpen', {textDocument:{...doc, languageId:'monadsharp', text}});
        if (project) assert((await send('giveProject', {textDocument:doc,
            manifest:JSON.stringify({schema:'give.project.v3', source:name})})).valid);
        return {doc, text};
    }
    async function change(file, text, stale = false) {
        if (!stale) { file.doc.version++; file.text = text; }
        await session.sendNotification('textDocument/didChange', {
            textDocument:{...file.doc, version:file.doc.version - Number(stale)}, contentChanges:[{text}]
        });
    }
    function at(file, needle, delta = 0) {
        let start = file.text.indexOf(needle);
        // Keep pinned source bytes and offsets intact on CRLF checkouts.
        if (start < 0 && needle.includes('\n')) start = file.text.indexOf(needle.replace(/\r?\n/g,'\r\n'));
        assert(start >= 0, needle);
        const lines = file.text.slice(0, start + delta).split(/\r\n|\r|\n/);
        return {line:lines.length - 1, character:lines.at(-1).length};
    }
    const query = (method, file, needle) => session.sendRequest('textDocument/' + method,
        {textDocument:file.doc, position:at(file, needle)});
    const suggestion = async (file, name, use = name) =>
        (await query('completion', file, use)).find(item => item.label === name);
    async function check(file, name, type, summary, owner = file, use = name) {
        const hover = await query('hover', file, use);
        assert.equal(hover?.contents.value, 'Give · ' + summary + ' · const ' + type + ' ' + name);
        const proposal = await suggestion(file, name, use);
        assert.equal(proposal?.kind, 21);
        assert.equal(proposal.detail, 'const ' + type + ' ' + name);
        assert.equal(proposal.documentation, summary);
        assert.equal(proposal.textEdit.newText, name);
        const target = await query('definition', file, use);
        assert.equal(target?.uri, owner.doc.uri);
        const token = owner.text.match(new RegExp('\\b' + name + '\\s*='))?.[0];
        assert(token, name);
        assert.deepEqual(target.range.start, at(owner, token));
        assert.deepEqual(target.range.end, at(owner, token, name.length));
    }

    try {
        const probes = [
            ['--snapshots',require('./snapshots.cjs')],
            ['--semantic-queries',require('./semanticQueries.cjs')],
            ['--operation-sites',require('./operationSites.cjs')],
            ['--collection-helpers',require('./collectionHelpers.cjs')],
            ['--contracts',require('./privateContracts.cjs')],
            ['--folds',require('./folds.cjs')],
            ['--generic-receivers',require('./genericReceivers.cjs')],
            ['--nested-receivers',require('./nestedReceivers.cjs')],
            ['--multiline-lists',require('./multilineLists.cjs')],
            ['--generic-aliases',require('./genericAliases.cjs')],
            ['--projected-foreach',require('./projectedForeach.cjs')],
            ['--peer-helpers',require('./peerHelpers.cjs')],
            ['--peer-foreach',require('./peerForeach.cjs')],
            ['--nested-fields',require('./nestedFields.cjs')],
            ['--fixed-fields',require('./fixedFields.cjs')],
            ['--private-unary',require('./privateUnary.cjs')],
            ['--guarded-members',require('./guardedMembers.cjs')],
            ['--inferred-calls',require('./inferredCalls.cjs')],
            ['--inferred-peers',require('./inferredPeers.cjs')],
            ['--inferred-constants',require('./inferredConstants.cjs')],
            ['--component-library',require('./componentLibrary.cjs')],
            ['--inferred-pairs',require('./inferredPairs.cjs')],
            ['--template-pairs',require('./templatePairs.cjs')],
            ['--indexed-dictionary',require('./indexedDictionary.cjs')],
            ['--record-recovery',require('./recordRecovery.cjs')],
            ['--fulfillment',require('./fulfillment.cjs')]
        ];
        const focused = probes.filter(([flag])=>process.argv.includes(flag));
        for (const [flag, probe] of focused.length ? focused : probes) {
            beginGroup('template project ' + flag);
            await probe({session,updates,open,change,query,send,check,at});
        }
        if (focused.length) return;
        beginGroup('constant projects');
        const source = 'int main(){return ByteCount(Table);}\r\nconst bytes Table=ConcatBytes(Utf8("🎸"),Unhex("FF"));';
        const main = await open('Main.gv', source, true);
        await check(main, 'Table', 'bytes', '5 bytes');
        assert.match((await query('hover', main, 'Table=')).contents.value, /5 bytes/);
        await change(main, source.replace('FF', 'ZZ'));
        assert.doesNotMatch((await query('hover', main, 'Table')).contents.value, /5 bytes/);
        assert.equal((await suggestion(main, 'Table')).documentation, undefined);
        await change(main, source.replace('FF', ''));
        await change(main, source, true);
        await check(main, 'Table', 'bytes', '4 bytes');

        for (const [type, expr, value] of [
            ['ulong','0xFFFF_FFFF_FFFF_FFFFUL','18446744073709551615'],
            ['long','-9223372036854775808','-9223372036854775808'],
            ['bool','1<2','true'], ['char',"'🎸'",'U+1F3B8'], ['string','"é" + "🎸"','6 UTF-8 bytes'],
            ['bytes','Unhex("")','0 bytes'], ['bytes','Byte(42)','1 byte'],
            ['bytes','Utf8("' + 'x'.repeat(65536) + '")','65536 bytes']
        ]) {
            await change(main, type + ' main(){return Value;} const ' + type + ' Value=' + expr + ';');
            await check(main, 'Value', type, value);
        }
        const longName = 'Value' + 'x'.repeat(4096);
        await change(main, 'int main(){return ' + longName + ';} const int ' + longName + '=1;');
        assert((await query('hover', main, longName)).contents.value.length < 256);
        assert.equal((await suggestion(main, longName)).textEdit.newText, longName);
        await change(main, 'int main(){return Twice;} const int Twice=Value+Value; const int Value=7;');
        await check(main, 'Value', 'int', '7');
        await check(main, 'Twice', 'int', '14');

        // A broken package withdraws imported definitions. Repair must
        // retrieve facts and declaration offsets from the new snapshot.
        const api = await open('Names.gv','namespace Names; public const bytes Codes=Unhex("0102"); private const int Hidden=4;');
        const use = await open('Use.gv','namespace Use; import Names; public int Size(){return ByteCount(Codes);}');
        const bind = (...files) => send('givePackage',{textDocuments:files.map(f => f.doc)});
        assert((await bind(api, use)).valid);
        await check(use, 'Codes', 'bytes', '2 bytes', api);
        assert(!(await query('completion', use, 'Codes')).some(s => s.label === 'Hidden'));
        await change(api, api.text.replace('0102','X'));
        assert.equal(await query('definition', use, 'Codes'), null);
        assert.equal(await query('hover', use, 'Codes'), null);
        assert.equal(await suggestion(use, 'Codes'), undefined);
        await change(api, '// moved 🎸\n' + api.text.replace('"X"', '"01"'));
        await check(use, 'Codes', 'bytes', '1 byte', api);
        await change(api, api.text.replace('public const', 'private const'));
        assert.equal(await query('definition', use, 'Codes'), null);
        assert.equal(await suggestion(use, 'Codes'), undefined);
        await bind();

        await require('./generics.cjs')({session, updates, open, change, query, send, check, at});
        await require('./genericRecords.cjs')({session, updates, open, change, query, send, check, at});
        await require('./templateImports.cjs')({session, updates, open, change, query, send, at});
        await require('./arrays.cjs')({session, updates, open, change, query, send, at});
        await require('./dictionary.cjs')({session, updates, open, change, query, send, at});
        await require('./checkedConstants.cjs')({updates, open, change, query, send, check, at});
        await require('./theorems.cjs')({session, updates, open, change, query, send, at});
        await require('./updates.cjs')({session, updates, open, change, query, send, at});
        await require('./recordState.cjs')({session, updates, open, change, query, send, at});
        await require('./frozenDictionary.cjs')({session, updates, open, change, query, send, at});
        await require('./hashDictionary.cjs')({session, updates, open, change, query, send, at});
        const linked = await open('App.gv','int main(int n){return n+Mask;}', false);
        const library = await open('Library.gv','const int Mask=(1<<5)-1;');
        const application = {uri:folder+'Parts.json', manifest:JSON.stringify({schema:'give.application.v1',
            parts:[{name:'App.Part', source:'App.gv', library:'Library.gv'}],
            entries:[{name:'App.Main', calls:['App.Part']}]})};
        const attach = async file => send('giveProject',{textDocument:file.doc, manifest:JSON.stringify({
            schema:'give.project.v3', source:file.doc.uri.split('/').at(-1)})});
        await attach(linked);
        await attach(library);
        assert((await send('givePackage',{textDocuments:[linked.doc,library.doc],application})).valid);
        await check(linked, 'Mask', 'int', '31', library);
        await change(library, library.text.replace('<<5','<<6'));
        await check(linked, 'Mask', 'int', '63', library);
        console.log('PASS Give constant summaries, exact scalars, lengths, visibility, edits and repair');
    } finally {
        await send('givePackage',{textDocuments:[]});
        for (const textDocument of documents) await session.sendNotification('textDocument/didClose',{textDocument});
    }
};
