// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// Check the declaration captures, multi-character operators and editor indentation
// regexes independently of semantic tokens. VS Code still owns TextMate matching.
const assert = require('node:assert/strict');
const grammar = require('../client/grammar.json');
const pinned = require('../client/pinnedGrammar.json');
const manifest = require('../client/package.json');
const lock = require('../client/package-lock.json');
const {contributes} = manifest;
assert.equal(manifest.publisher+'.'+manifest.name,'incursa.give-research');
assert.equal(manifest.displayName,'Give');
for (const entry of [lock,lock.packages['']]) {
    assert.equal(entry.name,manifest.name);
    assert.equal(entry.version,manifest.version);
}
assert.deepEqual(contributes.languages.map(l=>l.id),['give','give-pinned']);
assert.deepEqual(contributes.languages[0].aliases,['Give']);
assert.deepEqual(contributes.grammars.map(g=>[g.language,g.scopeName]),
    [['give',grammar.scopeName],['give-pinned',pinned.scopeName]]);
assert.deepEqual(pinned.patterns,[{include:grammar.scopeName}]);
const commands = new Set(contributes.commands.map(c=>c.command));
assert.equal(commands.size,contributes.commands.length);
for (const id of commands) assert(id.startsWith('give.'),id);
for (const {command} of Object.values(contributes.menus).flat()) assert(commands.has(command),command);
assert.deepEqual(contributes.debuggers.map(d=>d.type),['give','give-http','give-replay','give-local-request']);
assert.deepEqual(contributes.languages.find(l => l.id === 'give-pinned'),
    {id:'give-pinned',aliases:['Give library (read only)']});
assert(contributes.breakpoints.some(b => b.language === 'give-pinned'));
const config = require('../client/language.json');
const matches = grammar.patterns.filter(p=>p.match).map(p=>({...p,re:new RegExp(p.match,'u')}));
function capture(text) {
    const m=matches.find(p=>p.captures && p.re.test(text));
    assert(m,text);
    return [m.captures[2].name, m.re.exec(text)[2]];
}
assert.deepEqual(capture('import Give.Console;'),['entity.name.namespace.give','Give.Console']);
assert.deepEqual(capture('record Rates {'),['entity.name.type.give','Rates']);
assert.deepEqual(capture('union Status {'),['entity.name.type.give','Status']);
assert(matches.some(p=>p.name==='keyword.control.give' && p.re.test('s switch {')));
assert(!matches.some(p=>p.name==='keyword.control.give' && p.re.test('switch(n)')));
assert(matches.some(p=>p.name==='keyword.control.give' && p.re.test('while (i<n && Skip(i)) {')));
assert(!matches.some(p=>p.name==='keyword.control.give' && p.re.test('x=while(n);')));
const record = grammar.patterns.find(p=>p.beginCaptures?.[2]?.name==='entity.name.type.give');
const clause = new RegExp(record.patterns[0].match,'u');
for(const name of ['equality','ordinal']) {
    assert.deepEqual(clause.exec(name+' ( number );').slice(1),[name,'number']);
    assert(!clause.test(name+' number;'));
    assert(!clause.test('int '+name+'(int number);'));
}
assert.deepEqual(capture('theorem Keep(int i) proves i+0 == i {'),['entity.name.function.give','Keep']);
assert(!matches.some(p=>p.captures && p.re.test('theorem Keep(int i) {')));
for(const op of ['>>>','<=','>=','==','!=','&&','||','|','-','>>'])assert.equal(matches.find(m=>m.name==='keyword.operator.give').re.exec(op)[0],op);
const indent=new RegExp(config.indentationRules.increaseIndentPattern);
assert(indent.test('public int main(){ // info'));
assert(!indent.test('  // if (n<0) {'));
assert(new RegExp(config.indentationRules.decreaseIndentPattern).test('  } else {'));
console.log('PASS TextMate match expressions and indentation pattern smoke probes');

// Optional real TextMate pass. Resolve the two packages from the supplied
// VS Code distribution so the extension has no additional runtime dependency.
async function tokenize(directory) {
    const fs = require('node:fs');
    const path = require('node:path');
    const modules = path.resolve(directory);
    const tm = require(path.join(modules,'vscode-textmate'));
    const onig = require(path.join(modules,'vscode-oniguruma'));
    await onig.loadWASM(fs.readFileSync(path.join(modules,'vscode-oniguruma/release/onig.wasm')));
    const registry = new tm.Registry({
        onigLib: Promise.resolve(onig),
        loadGrammar: async scope => {
            const loaded=[grammar,pinned].find(g => g.scopeName===scope);
            return loaded ? tm.parseRawGrammar(JSON.stringify(loaded),'grammar.json') : null;
        }
    });
    try {
        const language = await registry.loadGrammar(grammar.scopeName);
        const readOnly = await registry.loadGrammar(pinned.scopeName);
        function scan(lines,mode=language) {
            let state = tm.INITIAL;
            const result = [];
            for (const line of lines) {
                const row = mode.tokenizeLine(line,state);
                assert(!row.stoppedEarly);
                state = row.ruleStack;
                result.push(row.tokens.map(t=>[line.slice(t.startIndex,t.endIndex),t.scopes.at(-1)]));
            }
            assert.equal(state.depth,1,'unclosed TextMate rule');
            return result;
        }
        const tokens = scan([
            'import Give.Console;',
            'int x = 0xff; // 2 + 1',
            'Console.WriteLine($"Value: {x + 1} {{raw}}");',
            'var text = $$"""literal {x} and {{x + 1}}""";',
            "char key = '\\U0001F511';",
            'var raw = """', '// no comment', '""";',
            'var shifted = 42 >>> 1;',
            'public theorem Keep(int x) proves x == x {}'
        ]);
        for (const [line,part,expected] of [
            [0,'Give.Console','entity.name.namespace.give'],
            [1,'int','storage.type.give'], [1,'0xff','constant.numeric.give'],
            [1,'// 2 + 1','comment.line.double-slash.give'],
            [2,'WriteLine','entity.name.function.give'], [2,'{{','constant.character.escape.give'],
            [2,'x ','meta.embedded.inline.give'], [3,'x ','meta.embedded.inline.give'],
            [3,'literal {x} and ','string.quoted.triple.give'], [4,'\\U0001F511','constant.character.escape.give'],
            [6,'// no comment','string.quoted.triple.give'], [8,'>>>','keyword.operator.give'],
            [9,'Keep','entity.name.function.give']
        ]) assert(tokens[line].some(([name,scope])=>name===part && scope===expected),part);
        for(const mode of [language,readOnly]) {
            const keys=scan([
                'public record BinId { int number; equality(number);',
                '  ordinal ( number ); // equality(number);',
                '  public operation int call(int n) { return equality(n); }',
                '  public operation int other(int n) { if(n>0){return ordinal(n);}return n; }',
                '}',
                'public record Other { equality value; int ordinal; }',
                'int equality(int n) { return ordinal(n); }',
                'var string = "equality(n);";'
            ],mode);
            for(const [line,word] of [[0,'equality'],[1,'ordinal']]) {
                assert(keys[line].some(([n,s])=>n===word && s==='keyword.control.give'));
                assert(keys[line].some(([n,s])=>n==='number' && s==='variable.other.property.give'));
            }
            for(const [line,word] of [[2,'equality'],[3,'ordinal'],[6,'equality'],[6,'ordinal']])
                assert(keys[line].some(([n,s])=>n===word && s==='entity.name.function.give'));
            for(const row of keys.slice(2))
                assert(!row.some(([n,s])=>/^(equality|ordinal)$/.test(n) && s==='keyword.control.give'));
        }
        const lessons = path.join(__dirname,'../../../examples/learn');
        const files = fs.readdirSync(lessons,{recursive:true}).filter(p=>p.endsWith('.gv'));
        assert(files.length);
        for (const name of files) {
            const lines = fs.readFileSync(path.join(lessons,name),'utf8').split(/\r\n?|\n/);
            const comparable = rows => rows.map(row => row.map(([text,scope]) =>
                [text,scope===pinned.scopeName ? grammar.scopeName : scope]));
            assert.deepEqual(comparable(scan(lines,readOnly)),scan(lines),name);
        }
        console.log('PASS VS Code TextMate and Oniguruma, embedded expressions, comments, raw text and '+files.length+' lessons');
    } finally { registry.dispose(); }
}

if (process.argv[2]==='--textmate')
    tokenize(process.argv[3]).catch(error=>{ console.error(error); process.exitCode=1; });
