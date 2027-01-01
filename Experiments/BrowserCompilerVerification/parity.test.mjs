// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import assert from "node:assert/strict";
import { test } from "node:test";
import { editorOffset, verifyImage, verifyRefusal } from "./parity.mjs";

const prefix = "// 🚲\r\n/*e\u0301*/\r";
const invalid = {
    Source: prefix + "bad", Code: "MS5105", At: prefix.length, ReferenceAt: prefix.length, KnownAt: null
};

test("worker and reference positions count UTF-16 units, including EOF", () => {
    const end = { ...invalid, Source: prefix };
    verifyRefusal(end, { offset: end.At });
    for (const offset of [-1, 0, [...prefix].length, Buffer.byteLength(prefix), end.At + 1]) {
        assert.throws(() => verifyRefusal(end, { offset }));
        // Giving both producer and consumer the wrong coordinate must fail too.
        assert.throws(() => verifyRefusal({ ...end, At: offset }, { offset }));
    }
});

test("only the marked historical token or the corrected reference token can match", () => {
    const old = { ...invalid, KnownAt: 2, At: 2 };
    verifyRefusal(old, { offset: 2 });
    verifyRefusal({ ...old, At: old.ReferenceAt }, { offset: old.ReferenceAt });
    assert.throws(() => verifyRefusal(old, { offset: old.ReferenceAt }));
    const unsupported = { ...old, ReferenceAt: null, Code: null };
    verifyRefusal(unsupported, { offset: 2, bytes: [] });
    assert.throws(() => verifyRefusal({ ...unsupported, At: 3 }, { offset: 3 }));
});

test("a refusal cannot publish stale data or mask an exception", () => {
    for (const extra of [{ result: {} }, { problem: "I/O" }, { arity: 0 }, { bytes: [0] }])
        assert.throws(() => verifyRefusal(invalid, { offset: invalid.At, ...extra }));
});

test("a shared false acceptance still reports the reference diagnostic and emitted size", () => {
    const forward = { ...invalid, Code: "GV2082", At: -1, ReferenceAt: 59 };
    for (const output of [{ offset: -1 }, { result: { status: 0, value: 1 } }])
        assert.throws(() => verifyRefusal(forward, { ...output, bytes: new Uint8Array(118) }),
            /Published 118 bytes for GV2082 at 59/);
});

test("the editor accepts raw insertion and HTML newline normalization only", () => {
    const normalized = invalid.Source.replace(/\r\n?/g, "\n");
    assert.equal(editorOffset(invalid, invalid.Source), prefix.length);
    assert.equal(editorOffset(invalid, normalized), prefix.length - 1);
    for (const altered of [normalized.normalize("NFC"), normalized.slice(1), normalized + "x"])
        assert.throws(() => editorOffset(invalid, altered));
});

test("worker image, first call and direct offset are independent checks", () => {
    const sample = { Name: "zero", Image: "AQI=", Calls: [{ Args: [0], Status: 2, Value: 0 }] };
    const result = { status: 2, value: 0, error: "DivisionByZero" };
    const bytes = [1, 2];
    assert.deepEqual(verifyImage(sample, { bytes, result }, true).inputs, [[0]]);
    verifyImage(sample, { bytes, offset: -1 }, false);
    assert.throws(() => verifyImage(sample, { bytes, offset: 0 }, false));
    for (const change of [{ bytes: [1, 3] }, { result: {status: 0, value: 0} }, { offset: -1 }, { arity: 1 }])
        assert.throws(() => verifyImage(sample, { bytes, result, ...change }, true));
});

test("a trap with the right status and the wrong public label is still a failure", () => {
    for (const [status, error] of [[4, "Contract"], [5, "InvalidValue"]]) {
        const sample = { Name: error, Image: "AQI=", Calls: [{ Args: [0], Status: status, Value: 0 }] };
        const result = { status, value: 0, error };
        verifyImage(sample, { bytes: [1, 2], result }, true);
        assert.throws(() => verifyImage(sample, { bytes: [1, 2], result: { ...result, error: "Bounds" } }, true));
    }
});
