// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

'use strict';
const fs = require('node:fs');
const assert = require('node:assert/strict');
const moduleBytes = fs.readFileSync(process.argv[2]);
const kernels = new WebAssembly.Module(moduleBytes);
assert.deepEqual(WebAssembly.Module.imports(kernels), []);
const slots = new WebAssembly.Instance(kernels).exports;
const quote = amount => slots['Pricing.Quote.4'](amount, slots['Pricing.Quote.3'](0, 0));
assert.equal(quote(100), 105);
assert.equal(quote(2147483647), -2147483644);
console.log('PASS legacy PlanWasm slots only, signed max + 5 wraps to', quote(2147483647));
