// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// Run from a caller-owned directory. No checkout paths are allowed in the
// project or in a relocated copy of the extension's tool inventory.
const assert = require('node:assert/strict');
const {spawnSync} = require('node:child_process');
const {createHash} = require('node:crypto');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const {test} = require('node:test');
const installed = require('../client/installedTools');
const manifest = require('../client/package.json');

const root = path.resolve(__dirname, '../../..');
const checkout = path.join(root, 'give');
const offline = path.join(root, 'Experiments/OfflineKit');
const tool = ['dotnet', path.join(offline, 'Tool/bin/Release/net10.0/give.dll')];
const driver = (project, name) => ['dotnet', path.join(root,'Experiments',project,'bin/Release/net10.0',name)];
const compiler = driver('Library','Monad.Library.dll');
const runner = driver('RecordRunner','RecordRunner.dll');
const hash = bytes => createHash('sha256').update(bytes).digest('hex');
const read = file => JSON.parse(fs.readFileSync(file, 'utf8'));

function workspace(t) {
    const cwd = fs.realpathSync(fs.mkdtempSync(path.join(os.tmpdir(), 'Give delivery ')));
    t.after(() => fs.rmSync(cwd, {recursive:true, force:true}));
    return cwd;
}

function invoke(cwd, command, args, status = 0, input = '', prefix = '') {
    const result = spawnSync(command[0], [...command.slice(1), ...args], {
        cwd, input, encoding:'utf8', timeout:180000, windowsHide:true
    });
    assert.ifError(result.error);
    const context = [command.join(' '), ...args, result.stdout, result.stderr].join('\n');
    assert.equal(result.status, status, context);
    assert.equal(status ? result.stdout : result.stderr, prefix, context);
    return status ? result.stderr : result.stdout;
}

function launcher(file) {
    return process.platform === 'win32' ? ['sh', file] : [file];
}

test('checkout help and target migration work before any build', t => {
    const cwd = workspace(t);
    const give = (...args) => invoke(cwd, launcher(checkout), args);
    const help = give('--help');
    assert.equal(give('help'), help);
    assert.equal(give('-h'), help);
    for (const syntax of ['new NEW_DIRECTORY', 'test', 'check', 'run', 'trace', 'build-trace',
        'bundle', 'verify', 'compile --target cil|aot|wasm|cil,wasm',
        'compile-plan --target cil|aot|wasm|cil,wasm'])
        assert(help.includes('give ' + syntax), syntax);
    for (const action of ['compile', 'compile-plan']) {
        const file = action === 'compile' ? 'My project.gv' : 'My plan.json';
        for (const args of [[action.replace('compile','build')], [action], [action,'--target','c'],
            [action,'--target','wasm,cil']]) {
            const error = invoke(cwd, launcher(checkout), [...args, file, 'output'], 2);
            assert(error.includes('give ' + action + ' --target'));
            assert.match(error, /cil,wasm/);
        }
    }
    assert.match(invoke(cwd, launcher(checkout), ['emit-c'], 2), /Direct C compilation is disabled/);
    assert.match(invoke(cwd, launcher(checkout), ['unknown'], 2), /give new NEW_DIRECTORY/);
    assert.deepEqual(fs.readdirSync(cwd), []);
});

test('checkout starter uses caller paths, v3 projects and saved cases without replacement', t => {
    const cwd = workspace(t);
    const name = 'My first shop';
    const project = path.join(cwd, name);
    const args = ['new', name];
    invoke(cwd, launcher(checkout), args);
    assert.deepEqual(fs.readdirSync(project).sort(), ['Booklet.gv','Booklet.gv.json','Booklet.gv.tests.json']);
    assert.deepEqual(read(path.join(project, 'Booklet.gv.json')), {schema:'give.project.v3',source:'Booklet.gv'});
    const cases = read(path.join(project, 'Booklet.gv.tests.json'));
    assert.equal(cases.schema, 'give.tests.v1');
    assert(cases.cases.some(row => row.input === '14' && row.value === '48'));
    const file = path.join(project, 'Booklet.gv');
    fs.writeFileSync(file, 'keep my edit');
    assert.match(invoke(cwd, launcher(checkout), args, 1), /exists/i);
    assert.equal(fs.readFileSync(file, 'utf8'), 'keep my edit');
});

test('checkout new explains an existing directory and leaves an incomplete starter unpublished', t => {
    const cwd = workspace(t);
    assert.match(invoke(cwd, launcher(checkout), ['new','.'], 1), /exists.*give new /);
    assert.deepEqual(fs.readdirSync(cwd), []);
    const partial = path.join(cwd, 'partial checkout');
    for (const name of ['give','Experiments/DeveloperPreview/tools.py','examples/print/Booklet.gv']) {
        const target = path.join(partial, name);
        fs.mkdirSync(path.dirname(target), {recursive:true});
        fs.copyFileSync(path.join(root,name), target);
    }
    fs.chmodSync(path.join(partial,'give'),0o700);
    const error = invoke(cwd, launcher(path.join(partial,'give')), ['new','shop'], 1);
    assert.match(error, /Booklet\.gv\.json/);
    assert(!fs.existsSync(path.join(cwd,'shop')));
    const source = path.join(partial,'examples/print/Booklet.gv');
    fs.copyFileSync(path.join(root,'examples/print/Booklet.gv.json'),source + '.json');
    fs.writeFileSync(source + '.tests.json', '{"schema":"give.tests.v1","cases":[]}');
    assert.match(invoke(cwd, launcher(path.join(partial,'give')), ['new','shop'], 1), /give\.tests\.v1/);
    assert(!fs.existsSync(path.join(cwd,'shop')));
});

test('a detached kit launcher refuses an incomplete installation before creating files', t => {
    const cwd = workspace(t);
    const file = path.join(cwd, 'give');
    fs.copyFileSync(path.join(offline, 'launch.sh'), file);
    fs.chmodSync(file, 0o700);
    assert.match(invoke(cwd, launcher(file), ['new', 'Shop'], 1), /Missing the bundled runtime/);
    assert.deepEqual(fs.readdirSync(cwd), ['give']);
});

test('the managed kit driver keeps checked packaging separate from compilation', t => {
    const cwd = workspace(t);
    const help = invoke(cwd, tool, ['--help']);
    assert.match(help, /give build FILE\.gv NEW_DIRECTORY\s+\(package a checked player\)/);
    assert.match(help, /give compile-plan --target cil\|aot\|wasm\|cil,wasm/);
    assert.match(invoke(cwd, tool, ['compile','--target','c','Price.gv','output'], 2), /give compile --target/);
    assert.deepEqual(fs.readdirSync(cwd), []);
    invoke(cwd, tool, ['new','.']);
    for (const file of ['Hello.gv','Price.gv']) {
        assert.deepEqual(read(path.join(cwd,file + '.json')), {schema:'give.project.v3',source:file});
        assert.equal(read(path.join(cwd,file + '.tests.json')).schema, 'give.tests.v1');
        assert.match(invoke(cwd, tool, ['test',file]), /^PASS /);
    }
    assert.equal(invoke(cwd, tool, ['run','Hello.gv']), 'Hello, Give!\n');
    assert.equal(invoke(cwd, tool, ['run','Price.gv','4']), '100\n');
    assert.equal(invoke(cwd, tool, ['run','Price.gv','-'], 0, '4\n'), '100\n');
    assert.equal(invoke(cwd, tool, ['run','Price.gv','-1'], 1), 'Contract\n');
    assert.match(invoke(cwd, tool, ['run','Price.gv','four'], 1), /decimal int/);
    assert.match(invoke(cwd, tool, ['new','.'], 1), /empty folder/);
    assert.match(invoke(cwd, tool, ['compile','--target','cil,wasm','Price.gv','output']), /Built cil,wasm/);
    const output = path.join(cwd, 'output');
    assert.deepEqual(fs.readdirSync(output).sort(), ['GiveNumeric.dll','GiveNumeric.wasm','api.json']);
    const api = read(path.join(output, 'api.json'));
    assert.equal(api.assemblySha256, hash(fs.readFileSync(path.join(output,'GiveNumeric.dll'))));
    assert.equal(api.wasmSha256, hash(fs.readFileSync(path.join(output,'GiveNumeric.wasm'))));
    assert.deepEqual([api.method,api.wasmExport], ['Run','run']);
    const wasm = new WebAssembly.Instance(new WebAssembly.Module(fs.readFileSync(path.join(output,'GiveNumeric.wasm'))));
    assert.deepEqual(wasm.exports.run(4n), [0,100n]);
    const source = path.join(cwd,'Price.gv');
    fs.writeFileSync(source, fs.readFileSync(source,'utf8').replace('return 25;', 'return 30;'));
    assert.equal(invoke(cwd, tool, ['run','Price.gv','4']), '120\n');
    assert.match(invoke(cwd, tool, ['test','Price.gv'], 1), /case 2: Expected 100, got 120/);
    assert.deepEqual(wasm.exports.run(4n), [0,100n]);
    fs.unlinkSync(source + '.tests.json');
    assert.match(invoke(cwd, tool, ['test','Price.gv'], 1), /Price\.gv\.tests\.json/);
    fs.writeFileSync(source + '.json', '{"schema":"give.project.v3","source":"Other.gv"}');
    for (const [command,action] of [[tool,'check'],[compiler,'project-check']])
        assert.match(invoke(cwd, command, [action,'Price.gv'], 1), /different source/);
});

test('the checkout and kit accept the same editable project and reject stale inputs', t => {
    const cwd = workspace(t);
    invoke(cwd, launcher(checkout), ['new','Print shop']);
    const name = 'Print shop/Booklet.gv';
    const plan = invoke(cwd, compiler, ['project-plan',name]);
    fs.writeFileSync(path.join(cwd,'saved.json'),plan);
    const result = () => JSON.parse(invoke(cwd,runner,['saved.json','-'],0,'14'));
    assert.equal(result(), '48');
    assert.equal(invoke(cwd,tool,['run',name,'14']), '48\n');
    assert.match(invoke(cwd,tool,['test',name]), /9 cases/);
    const source = path.join(cwd,name);
    fs.writeFileSync(source,fs.readFileSync(source,'utf8').replace('Job(pages, 12)','Job(pages, 10)'));
    assert.equal(invoke(cwd,tool,['run',name,'14']), '40\n');
    assert.match(invoke(cwd,tool,['test',name],1), /case 1: Expected 12, got 10/);
    fs.unlinkSync(source);
    assert.equal(result(), '48');
    for (const [command,action] of [[tool,'check'],[compiler,'project-check']])
        assert.match(invoke(cwd,command,[action,name],1), /Booklet\.gv/);
});

test('an incomplete or damaged player cannot publish a checked package', t => {
    const cwd = workspace(t), kit = path.join(cwd,'kit');
    fs.mkdirSync(kit);
    const bin = path.dirname(tool[1]);
    for (const name of fs.readdirSync(bin).filter(name => /\.(dll|json)$/.test(name)))
        fs.copyFileSync(path.join(bin,name),path.join(kit,name));
    const detached = ['dotnet',path.join(kit,'give.dll')];
    invoke(cwd,detached,['new','shop']);
    const inventory = path.join(kit,'player.sha256');
    const refuse = pattern => {
        assert.match(invoke(cwd,detached,['build','shop/Price.gv','checked'],1),pattern);
        assert.deepEqual(fs.readdirSync(cwd).sort(),['kit','shop']);
    };
    refuse(/player\.sha256/);
    fs.writeFileSync(inventory,hash('player')+'  ../run\n');
    refuse(/Invalid player file name/);
    fs.writeFileSync(inventory,hash('player')+'  run\n');
    fs.writeFileSync(path.join(kit,'run'),'changed');
    refuse(/Damaged player file: run/);
});

test('the split shop preserves the prompt, price, failures and model across deployments', t => {
    const cwd = workspace(t);
    for (const name of ['Rates.gv','Kiosk.gv','Kiosk.gv.json.in','Kiosk.gv.tests.json'])
        fs.copyFileSync(path.join(offline,'Split',name),path.join(cwd,name.replace(/\.in$/,'')));
    const sources = ['--source','Rates.gv','Kiosk.gv'];
    const plan = invoke(cwd,compiler,['console-plan',...sources]);
    fs.writeFileSync(path.join(cwd,'shop.json'),plan);
    assert.match(invoke(cwd,tool,['test',...sources]), /7 cases/);
    const commands = [[...tool,'run',...sources]];
    for (const target of ['cil','wasm']) {
        const output = path.join(cwd,target);
        invoke(cwd,tool,['compile','--target',target,...sources,output]);
        const api = read(path.join(output,'api.json'));
        assert.deepEqual([api.schema,api.target,api.program,api.planSha256],
            ['give.compilation.v1',target,'console',hash(plan)]);
        assert.equal(api.imageSha256,hash(fs.readFileSync(path.join(output,api.file))));
        commands.push(target === 'cil' ? ['dotnet','cil/GiveConsole.dll'] : [process.execPath,'wasm/GiveConsole.mjs']);
    }
    const prompt = 'How many labels?\n';
    for (const command of [[...runner,'shop.json','-'], ...commands])
        assert.equal(invoke(cwd,command,[],0,'13\n'),prompt + 'Price 160 cents\n');
    for (const [input,fault] of [['-1','Contract'],['four','InvalidValue'],['322122541','Overflow']]) {
        // The checkout runner prints a human diagnostic. Its test mode
        // checks the failure category independently of the wording.
        assert.equal(invoke(cwd,runner,['--expect-console-failure',fault,'shop.json','-'],0,input+'\n'),prompt);
        for (const command of commands)
            assert.equal(invoke(cwd,command,[],1,input+'\n',prompt), fault+'\n');
    }
    for (const deps of [['--source','Missing.gv'],['--module','Missing.json','0'.repeat(64)]]) {
        assert.match(invoke(cwd,compiler,['console-plan',...deps,'Kiosk.gv'],1), /Missing/);
        assert.match(invoke(cwd,tool,['compile','--target','cil',...deps,'Kiosk.gv','refused'],1), /Missing/);
        assert(!fs.existsSync(path.join(cwd,'refused')));
    }
    fs.writeFileSync(path.join(cwd,'Rates.gv.json'),JSON.stringify({schema:'give.project.v3',source:'Rates.gv'}));
    const module = invoke(cwd,compiler,['pack','Rates','Rates.gv']);
    const pinned = ['--module','rates.json',hash(module),'Kiosk.gv'];
    fs.writeFileSync(path.join(cwd,'rates.json'),module);
    assert.equal(invoke(cwd,compiler,['console-plan',...pinned]),plan);
    assert.equal(invoke(cwd,tool,['run',...pinned],0,'13\n'),prompt+'Price 160 cents\n');
    fs.appendFileSync(path.join(cwd,'rates.json'),' ');
    assert.match(invoke(cwd,compiler,['console-plan',...pinned],1),/incorrect SHA-256 pin/);
    assert.match(invoke(cwd,tool,['compile','--target','cil',...pinned,'refused'],1),/incorrect SHA-256 pin/);
    assert(!fs.existsSync(path.join(cwd,'refused')));
});

test('the editor reads a relocated v1 tool stamp and rejects changed or missing tools', async t => {
    // Match the native realpath used by the editor, including mapped drives.
    const extension = fs.realpathSync.native(workspace(t));
    assert.equal(manifest.publisher + '.' + manifest.name, 'incursa.monadsharp-research');
    const tools = path.join(extension, 'server', 'tools');
    fs.mkdirSync(tools, {recursive:true});
    const name = 'Monad.Library.dll';
    const file = path.join(tools, name);
    const bytes = Buffer.from('fixture');
    fs.writeFileSync(file, bytes);
    const stamp = {schema:'give.editor-tools.v1',version:manifest.version,
        source:hash('source'),payload:hash(JSON.stringify([[name,hash(bytes)]]))};
    fs.writeFileSync(path.join(tools, 'give-tools.json'), JSON.stringify(stamp));
    assert.equal(await installed(extension, name), tools);
    fs.writeFileSync(path.join(tools,'give-tools.json'),JSON.stringify({...stamp,version:'0.0.0'}));
    await assert.rejects(installed(extension,name), /current Give extension/);
    fs.writeFileSync(path.join(tools,'give-tools.json'),JSON.stringify(stamp));
    fs.writeFileSync(file, 'changed');
    await assert.rejects(installed(extension, name), /Changed Give tools/);
    fs.unlinkSync(file);
    await assert.rejects(installed(extension, name), /bundled tools/);
});

if (process.argv.includes('--published')) test('published and checkout tools agree before and after a saved edit', async t => {
    const cwd = workspace(t);
    const extension = fs.realpathSync(process.env.GIVE_EDITOR_ROOT || path.join(__dirname,'../client'));
    const tools = await installed(extension,'Monad.Library.dll');
    await installed(extension,'RecordRunner.dll');
    const published = ['dotnet',path.join(tools,'Monad.Library.dll')];
    const player = ['dotnet',path.join(tools,'RecordRunner.dll')];
    invoke(cwd,launcher(checkout),['new','First project']);
    const name = 'First project/Booklet.gv';
    const file = path.join(cwd,name);
    const text = fs.readFileSync(file,'utf8');
    for (const [count,result] of [[12,'48'],[10,'40']]) {
        fs.writeFileSync(file,text.replace('Job(pages, 12)','Job(pages, '+count+')'));
        const plan = invoke(cwd,compiler,['project-plan',name]);
        assert.equal(invoke(cwd,published,['project-plan',name]),plan);
        fs.writeFileSync(path.join(cwd,'plan.json'),plan);
        for (const command of [runner,player])
            assert.equal(JSON.parse(invoke(cwd,command,['plan.json','-'],0,'14')),result);
    }
    fs.unlinkSync(file+'.json');
    for (const command of [compiler,published])
        assert.match(invoke(cwd,command,['project-plan',name],1),/Booklet\.gv\.json/);
});
