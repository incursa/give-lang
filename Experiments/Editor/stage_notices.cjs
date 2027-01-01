// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

const fs = require('node:fs');
const path = require('node:path');

// VSCE uses the root license of the extension for the manifest's License asset.
for (const name of ['LICENSE', 'NOTICE']) {
    const source = path.resolve(__dirname, '../..', name);
    fs.copyFileSync(source, path.join(__dirname, 'client', name + '.txt'));
}
