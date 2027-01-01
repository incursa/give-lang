// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
const assert = require("node:assert/strict");
const {readFileSync} = require("node:fs");
require("../PipelineJS/scalar.js");

const [raw, cast, format] = process.argv.slice(2).map(p => readFileSync(p));
for (const proof of [false, true]) {
    const little = GiveScalar.read(raw, {proof});
    const checked = GiveScalar.read(cast, {proof});
    const display = GiveScalar.read(format, {proof});
    const values = new Set([-1n, 0n, 1n, 0x0123456789abcdefn, 0x7fffffffffffffffn]);
    for (let i = 0n; i < 64n; i++) {
        values.add(BigInt.asIntN(64, 1n << i));
        values.add(BigInt.asIntN(64, ~(1n << i)));
    }
    for (const value of values) {
        const bytes = Buffer.alloc(8);
        bytes.writeBigInt64LE(value);
        const word = bytes.readBigUInt64LE();
        assert.equal(little(value), bytes.readBigUInt64BE());
        assert.equal(display(word), word.toString());
        if (value < 0n)
            assert.throws(() => checked(value), e => e.code === 1n);
        else
            assert.equal(checked(value), word);
    }
    console.log("PASS pinned Give word, casting and decimal clients in JS", {proof, values:values.size});
}
