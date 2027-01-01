// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Run after dotnet build Experiments/Bcl -c Release. Tests use only disposable output paths.
const assert = require('node:assert/strict');
const { spawnSync } = require('node:child_process');
const { createHash } = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');

const root = path.resolve(__dirname, '../..');
const driver = path.join(__dirname, 'bin/Release/net10.0/Bcl.dll');
const core = fs.readFileSync(path.join(__dirname, 'Core.msf'), 'utf8');
const scratch = path.join(root, 'tmp');
fs.mkdirSync(scratch, {recursive: true});
const work = fs.mkdtempSync(path.join(scratch, 'bcl-origins-'));
const manifest = '{"title":"Color","description":"Two calls","inputs":[],"outputs":{}}';

function paths(stem) {
    return [stem + '.msf', stem + '.app.json', stem + '.origins.json'];
}

function build(app, generated, reject) {
    const run = spawnSync('dotnet', [driver, 'build', app + '.msf', generated + '.msf'],
        {cwd: root, encoding: 'utf8', timeout: 30000});
    if (run.error) throw run.error;
    assert.equal(run.status, reject ? 1 : 0, run.stderr || run.stdout);
    if (reject) assert.match(run.stderr, reject);
}

const snapshot = stem => paths(stem).map(file => fs.readFileSync(file));

function inspect(app, generated, expectedSource, replacements) {
    const [bytes, json, rawMap] = snapshot(generated);
    const map = JSON.parse(rawMap);
    assert.deepEqual(Object.keys(map).sort(),
        ['appPath', 'appSource', 'edits', 'generatedHash', 'librarySource', 'version']);
    assert.equal(map.version, 1);
    assert.equal(map.appPath, path.resolve(root, app + '.msf'));
    assert.equal(map.appSource, expectedSource);
    assert.equal(map.librarySource, core);
    assert.equal(map.generatedHash, createHash('sha256').update(bytes).digest('hex').toUpperCase());
    assert.equal(json.toString(), fs.readFileSync(path.resolve(root, app + '.app.json'), 'utf8'));

    // Independent token expectations for this library. Skip comments, including the x in "x - y".
    const expected = [];
    for (const match of core.matchAll(/\/\/[^\r\n]*|[A-Za-z_]\w*/g)) {
        const replacement = replacements.get(match[0]);
        if (replacement) expected.push({start: match.index, length: match[0].length, replacement});
    }
    assert.deepEqual(map.edits, expected);
    let cursor = 0, replay = expectedSource + '\n\n';
    for (const {start, length, replacement} of map.edits) {
        assert.ok(start >= cursor && length > 0 && start + length <= core.length);
        replay += core.slice(cursor, start) + replacement;
        cursor = start + length;
    }
    assert.deepEqual(Buffer.from(replay + core.slice(cursor), 'utf8'), bytes);
    return map;
}

function checkBuilds() {
    const sample = 'Experiments/Bcl/sample/brightness';
    const bright = path.join(work, 'generated', 'brightness');
    build(sample, bright);
    inspect(sample, bright, fs.readFileSync(path.join(root, sample + '.msf'), 'utf8'), new Map());
    // Upgrade an exact pre-origins build and verify that regenerated metadata is byte stable.
    const first = snapshot(bright);
    fs.unlinkSync(paths(bright)[2]);
    build(sample, bright);
    assert.deepEqual(snapshot(bright), first);

    const input = path.join(work, 'color.tool');
    const output = path.join(work, 'generated', 'same.line');
    const source = [
        'int red(){return 1;} int __bcl_red(){return 2;} int x(){return 3;}',
        'int main(){var a=9; /* 😀 */ var b=BclPackRgb(a,a,a); var c=BclPackRgb(b,a,a); return c;}',
        '// final comment without newline'
    ].join('\r\n');
    fs.writeFileSync(input + '.msf', '\ufeff' + source);
    fs.writeFileSync(input + '.app.json', manifest);
    const replacements = new Map([['red','__bcl_red_'], ['x','__bcl_x']]);
    build(input, output);
    const original = inspect(input, output, source, replacements);
    assert.ok(original.edits.length > 2);
    const files = snapshot(output);
    build(input, output);
    assert.deepEqual(snapshot(output), files);
    const newer = source.replace('a=9', 'a=100').replace('😀', 'é\r😀');
    fs.writeFileSync(input + '.msf', newer);
    fs.writeFileSync(input + '.app.json', manifest.replace('Color', 'Changed'));
    build(input, output);
    const changed = inspect(input, output, newer, replacements);
    assert.notEqual(original.generatedHash, changed.generatedHash);
    assert.deepEqual(original.edits, changed.edits);

    const before = snapshot(output);
    fs.writeFileSync(input + '.msf', 'int main(){');
    build(input, output, /MS2\d+/);
    assert.deepEqual(snapshot(output), before);
    build(sample, output, /Conflicting/);
    assert.deepEqual(snapshot(output), before);
    fs.appendFileSync(bright + '.msf', '// manual edit');
    const edited = snapshot(bright);
    build(sample, bright, /Conflicting/);
    assert.deepEqual(snapshot(bright), edited);
}

function collisions() {
    const input = path.join(work, 'owner');
    fs.writeFileSync(input + '.msf', 'int main(){return 1;}');
    fs.writeFileSync(input + '.app.json', manifest);
    build(input, input, /separate/);
    for (let i = 0; i < 3; i++) {
        const output = path.join(work, 'collision' + i);
        const names = paths(output);
        const target = names[i];
        fs.mkdirSync(target);
        build(input, output, /regular output file/);
        fs.rmdirSync(target);
        fs.writeFileSync(target, 'unrelated');
        build(input, output, /./);
        assert.equal(fs.readFileSync(target, 'utf8'), 'unrelated');
        fs.unlinkSync(target);
        if (process.platform !== 'win32') {
            fs.symlinkSync(input + '.msf', target);
            build(input, output, /regular output file/);
            assert.ok(fs.lstatSync(target).isSymbolicLink());
            fs.unlinkSync(target);
        }
        assert.ok(names.every(file => !fs.existsSync(file)));
    }
    if (process.platform !== 'win32') {
        const link = path.join(work, 'redirect');
        fs.symlinkSync(work, link, 'dir');
        build(input, path.join(link, 'owner'), /Redirected output/);
    }
    assert.equal(fs.readFileSync(input + '.msf', 'utf8'), 'int main(){return 1;}');
    assert.equal(fs.readFileSync(input + '.app.json', 'utf8'), manifest);
    assert.ok(!fs.existsSync(input + '.origins.json'));
}

try {
    checkBuilds();
    collisions();
    console.log('PASS BCL source snapshots, UTF-16 edits, deterministic rebuilds and output collision checks');
} finally {
    fs.rmSync(work, {recursive: true, force: true});
}
