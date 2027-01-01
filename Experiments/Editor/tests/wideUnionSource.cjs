// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';

// Each unrelated helper contributes 68 tokens. Put the union uses after
// the old 8,192-token cutoff without relying on trivia or deep recursion.
module.exports = Array.from({length:128},(_,i)=>
    `private int Pad${i}(int x) { return x${' + 0'.repeat(28)}; }\r\n`).join('');
