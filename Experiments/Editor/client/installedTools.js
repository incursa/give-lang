// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const path = require('node:path');
const fs = require('node:fs/promises');
const {hash} = require('./linkedLocations');

function requireValue(valid, message) {
    if (!valid) throw new Error(message);
}

// Only the fixed tool distributed with this extension can start here. No
// argument, cwd, executable or build script comes from the bound workspace.
module.exports = async function installed(extension, name) {
    const folder = path.join(extension,'server','tools');
    const stamp = 'give-tools.json';
    const read = async (name, size) => {
        const file = path.join(folder,name);
        const info = await fs.lstat(file);
        requireValue(info.isFile() && info.size <= size && await fs.realpath(file) === file,
            'Expected an ordinary bundled Give tool.');
        return fs.readFile(file);
    };
    const saved = JSON.parse(await read(stamp,1024));
    const names = (await fs.readdir(folder)).filter(name => name !== stamp).sort();
    requireValue(names.length <= 32 && names.includes(name) &&
        saved.schema === 'give.editor-tools.v1' && saved.version === require('./package.json').version,
        'Use the current Give extension with its bundled tools.');
    const pairs = [];
    for (const name of names) pairs.push([name,hash(await read(name,16<<20))]);
    requireValue(saved.payload === hash(JSON.stringify(pairs)), 'Changed Give tools. Rebuild the extension.');
    return folder;
};
