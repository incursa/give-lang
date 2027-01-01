// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');

// Exercise the service's real builder in a single-file numeric application.
// Use the encoder's declaration, including the original ordering of its keys.
module.exports = function builtAlphabet() {
    const base = path.resolve(__dirname, '../../../examples/fastid');
    const codec = fs.readFileSync(path.join(base,'library/Codec.gv'),'utf8');
    const source = fs.readFileSync(path.join(base,'scalars/built/Alphabet.gv'),'utf8');
    const keys = codec.match(/^private const string Alphabet = .*;$/m)?.[0];
    const [builder, digit] = source.split('private int Digit(');
    assert(keys && digit && builder.includes('const bytes Letters'));
    // Same line, distinct UTF-16 columns for the value and use breakpoints.
    return builder.replace('private const bytes Letters',keys + '\nprivate const bytes Letters').trimEnd() +
        ' public int main(int n){return Letters[n];}\n';
};
