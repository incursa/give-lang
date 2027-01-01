// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

const fs = require('node:fs/promises');
const path = require('node:path');

// Feed the same fenced examples to the editor on LF and CRLF checkouts.
module.exports = async function units() {
    const file = path.resolve(__dirname,'../../../examples/learn/Units.md');
    const lesson = (await fs.readFile(file,'utf8')).replace(/\r\n/g,'\n');
    const [lib,main] = [...lesson.matchAll(/^\x60{3}gv\n(.*?)^\x60{3}$/gms)].map(m=>m[1]);
    const suite = lesson.match(/^\x60{3}json\n(.*?)^\x60{3}$/ms)?.[1];
    if (!lib || !main || !suite) throw new Error('Expected the two Give programs and saved cases in Units.md.');
    return {lib,main,suite};
};
