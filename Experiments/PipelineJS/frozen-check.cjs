// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
// node Experiments/PipelineJS/frozen-check.cjs [FrozenTableChecks.log [NEW_PAGE.html]]
const assert = require("node:assert/strict");
const fs = require("node:fs");
const {createHash} = require("node:crypto");
require("./frozen.js");

const hash = bytes => createHash("sha256").update(bytes).digest();
const raw = hash("give.frozen.type.v1\0raw-bytes.v1\0bytes");
const other = hash("other type");
const identity = row => hash(Buffer.concat([Buffer.from("FrozenResources/reference/1\0"), row]));
const MiB = 1 << 20;

// Independent encoder using Node buffers and crypto. Omit a payload to test
// admission of a large declared size without constructing that payload.
function frame(payloads, slots, sizes = payloads.map(b => b.length)) {
    const digests = payloads.map(hash);
    const order = payloads.map((_, i) => i).sort((a,b) => Buffer.compare(digests[a], digests[b]));
    const directory = Buffer.alloc(16 + 40 * order.length + 112 * slots.length);
    directory.write("GIVETB01");
    directory.writeInt32LE(order.length, 8);
    directory.writeInt32LE(slots.length, 12);
    let p = 16;
    for (const i of order) {
        digests[i].copy(directory, p);
        directory.writeBigInt64LE(BigInt(sizes[i]), p + 32);
        p += 40;
    }
    for (const [i, offset, count, type = raw] of slots) {
        type.copy(directory, p + 32);
        digests[i].copy(directory, p + 64);
        directory.writeBigInt64LE(BigInt(offset), p + 96);
        directory.writeBigInt64LE(BigInt(count), p + 104);
        identity(directory.subarray(p + 32, p + 112)).copy(directory, p);
        p += 112;
    }
    const wire = Buffer.concat([directory, ...order.map(i => payloads[i])]);
    return {wire, size:p, ...approval(wire, p)};
}

// Only the test producer can issue new approvals. Re-pin edited directories
// so malformed metadata must fail even when its outer hash is correct.
function approval(wire, size) {
    const refs = [];
    for (let p = 16 + 40 * wire.readInt32LE(8); p < size; p += 112)
        refs.push({id:wire.toString("hex", p, p + 32), typeId:wire.toString("hex", p + 32, p + 64)});
    return {pin:hash(wire.subarray(0, size)).toString("hex"), refs};
}

// Also run this exact probe in a browser with only the standalone library.
async function probe(bytes, pin, refs) {
    const check = ok => { if (!ok) throw new Error("Frozen fixture mismatch"); };
    const table = await GiveFrozen.load(bytes, pin, refs);
    bytes.fill(0);
    check(Object.isFrozen(table) && table.blobCount === 2 && table.bindingCount === 5 &&
        table.storedBytes === 6 && table.referencedBytes === 8 && table.pin === pin);
    const values = [[2,3], [11,12], [2,3], [], [2,3]];
    for (let i = 0; i < refs.length; i++) {
        const v = table.resolve(i, refs[i]);
        const expected = values[i];
        check(Object.isFrozen(v) && Object.isFrozen(table.referenceAt(i)));
        check(v.count === expected.length && v.count === table.lengthAt(i));
        check(String(v.toArray()) === String(expected));
        v.toArray().fill(0);
        for (let j = 0; j < v.count; j++) check(v.at(j) === expected[j] && v.byteAt(j) === expected[j]);
        for (const [method, code] of [["at",3n], ["byteAt",5n]]) {
            let fault;
            try { v[method](v.count); } catch (e) { fault = e.code; }
            check(fault === code);
        }
    }
    check(table.resolve(0, refs[0]).slice(1,1).at(0) === 3);
    let rejected = false;
    try { await GiveFrozen.load(bytes, pin, refs); } catch { rejected = true; }
    check(rejected);
}

async function main() {
    const {load, LimitError} = GiveFrozen;
    const small = frame([Buffer.from([1,2,3,4]), Buffer.from([11,12])],
        [[0,1,2], [1,0,2], [0,1,2,other], [0,4,0], [0,1,2]]);
    const {wire, size, pin, refs} = small;
    assert.equal(pin, "4e31c7a6e826a2d12e709144b1b641e020e452408c6b8812076860409ab6d719");
    assert.equal(GiveFrozen.rawBytesTypeId, raw.toString("hex"));
    assert.deepEqual(refs[0], refs[4]);
    assert.notEqual(refs[0].id, refs[2].id);
    const log = process.argv[2] && fs.readFileSync(process.argv[2], "utf8").trim().split("\n");
    if (log) {
        const fixture = JSON.parse(log[0]);
        assert.deepEqual(fixture, {Pin:pin, frame:wire.toString("hex")});
        if (process.argv[3]) {
            const script = fs.readFileSync(require.resolve("./frozen.js"), "utf8");
            const args = [Array.from(wire), pin, refs].map(v => JSON.stringify(v));
            fs.writeFileSync(process.argv[3], `<!doctype html><meta charset=utf-8><body>Pending<script>
${script}
(${probe})(Uint8Array.from(${args[0]}),${args[1]},${args[2]}).then(
    () => document.body.textContent = "PASS GIVETB01",
    e => document.body.textContent = "FAIL " + e);
</script>`, {flag:"wx"});
        }
    }
    await probe(Buffer.from(wire), pin, refs);
    const exact = {blobs:2, bindings:5, blobBytes:4, storedBytes:6, referencedBytes:8};
    const input = Buffer.concat([Buffer.from([7]), wire, Buffer.from([9])]).subarray(1,-1);
    const expected = refs.map(r => ({...r}));
    const pending = load(input, pin, expected, exact);
    expected[0].id = "";
    const table = await pending;
    input.fill(0);
    assert.deepEqual(table.referenceAt(0), refs[0]);
    const v = table.resolve(0, refs[0]);
    const dst = new Uint8Array(4);
    dst.set = () => assert.fail("Provider method received backing bytes");
    v.copyTo(dst);
    dst[0] = 255;
    assert.equal(v.at(0), 2);
    assert.equal(dst[1], 3);
    assert.throws(() => v.copyTo(new Uint8Array(1)), RangeError);
    assert.throws(() => v.copyTo(new Uint16Array(2)), TypeError);
    assert.equal(v.slice(2,0).count, 0);
    assert.throws(() => v.slice(0,1).slice(0,2), {code:3n});
    for (const i of [-1, 2, 0.5, NaN, Infinity, 2**32, "0", null]) {
        assert.throws(() => v.at(i), {code:3n});
        assert.throws(() => v.byteAt(i), {code:5n});
        assert.throws(() => v.slice(i,1), {code:3n});
        assert.throws(() => v.slice(1,i), {code:3n});
    }
    for (const slot of [-1,5,1.5,"0"]) assert.throws(() => table.resolve(slot,refs[0]), RangeError);
    for (const wrong of [null, refs[1], {...refs[0], typeId:refs[2].typeId}])
        assert.throws(() => table.resolve(0,wrong), /binding/);
    for (const wrong of [null, refs.slice(1), [...refs].reverse(), [...refs.slice(0,4),refs[2]]])
        await assert.rejects(load(wire,pin,wrong), /binding/);
    for (const wrong of [null, pin.toUpperCase(), "0".repeat(64), pin + "\n"])
        await assert.rejects(load(wire,wrong,refs), /SHA-256|Unapproved/);
    const fake = Object.defineProperty(new Uint16Array(1), Symbol.toStringTag, {value:"Uint8Array"});
    await assert.rejects(load(fake,pin,refs), TypeError);
    for (let i = 0; i < wire.length; i++) await assert.rejects(load(wire.subarray(0,i),pin,refs));
    await assert.rejects(load(Buffer.concat([wire, Buffer.alloc(1)]),pin,refs), /payload length/);
    // A caller cannot swap a different payload into an admitted view while
    // the directory digest is pending.
    const inFlight = Buffer.from(wire);
    const loading = load(inFlight,pin,refs);
    inFlight[size] ^= 1;
    await assert.rejects(loading, /payload digest/);
    for (const i of [size, size + 5]) {
        const damaged = Buffer.from(wire);
        damaged[i] ^= 1;
        await assert.rejects(load(damaged,pin,refs), /payload digest/);
    }
    for (const [p,n] of [[0,0],[8,-1],[8,0],[8,6],[8,4097],[12,-1],[12,0],[12,65537]]) {
        const bad = Buffer.from(wire);
        bad.writeInt32LE(n,p);
        await assert.rejects(load(bad,pin,refs), /header|counts/);
    }
    async function broken(edit, error, reidentify = false) {
        const bad = Buffer.from(wire);
        edit(bad);
        if (reidentify) identity(bad.subarray(128,208)).copy(bad,96);
        const approved = approval(bad,size);
        await assert.rejects(load(bad,approved.pin,approved.refs), error);
    }
    await broken(d => d.copy(d,56,16,56), /unordered/);
    await broken(d => { wire.copy(d,16,56,96); wire.copy(d,56,16,56); }, /unordered/);
    await broken(d => d.copy(d,208,96,208), /Unreferenced/);
    for (const p of [96,128]) await broken(d => d[p] ^= 1, /identity/);
    await broken(d => d[160] ^= 1, /Unknown/, true);
    for (const n of [-1n, 1n<<60n, 256n*1024n*1024n+1n])
        await broken(d => d.writeBigInt64LE(n,48), /blob length/);
    for (const n of [-1n, 4n, 1n<<60n]) {
        await broken(d => d.writeBigInt64LE(n,192), /offset|window/, true);
        await broken(d => d.writeBigInt64LE(n,200), /window/, true);
    }

    // No payload is present. Policy must reject before copying or hashing it.
    for (const [key,n] of Object.entries(exact)) {
        await assert.rejects(load(wire.subarray(0,size),pin,refs,{[key]:n-1}),
            e => e instanceof LimitError && e.resource === key && e.required === n && e.limit === n-1);
    }
    for (const bad of [{bytes:0},{blobs:-1},{blobBytes:1.5},{bindings:Infinity},{storedBytes:2**53}])
        await assert.rejects(load(wire,pin,refs,bad), TypeError);
    const open = f => load(f.wire,f.pin,f.refs,{blobBytes:256*MiB, storedBytes:1024*MiB});
    assert.equal((await open(frame([],[]))).bindingCount,0);
    const empty = frame([Buffer.alloc(0)],[[0,0,0]]);
    assert.equal((await open(empty)).resolve(0,empty.refs[0]).count,0);
    // The reference's checked producer repeats 42,43 in 64 KiB chunks.
    // Raw payload sizes, pins and reference IDs are independently encoded here.
    for (const [row,n] of [[1,4*MiB],[2,16*MiB]]) {
        const big = frame([Buffer.alloc(n,Buffer.from([42,43]))],[[0,0,n],[0,0,n],[0,n-1,1]]);
        const loaded = await load(big.wire,big.pin,big.refs);
        big.wire.fill(0);
        const full = loaded.resolve(0,big.refs[0]), twin = loaded.resolve(1,big.refs[1]);
        assert.equal(loaded.storedBytes,n);
        assert.equal(loaded.referencedBytes,2*n+1);
        assert.equal(loaded.resolve(2,big.refs[2]).at(0),43);
        assert.equal(full.at(n-1),43);
        assert.throws(() => full.toArray(), /1 MiB/);
        assert.equal(full.slice(0,MiB).toArray()[MiB-1],43);
        let sum = 0;
        for (let i = 0; i < 65536; i++) sum += (i % 2 ? twin : full).byteAt(i);
        assert.equal(sum, 85*32768);
        if (log) {
            const result = JSON.parse(log[row]);
            assert.deepEqual([result.size, result.Pin, result.Id, result.sum], [n, big.pin, big.refs[0].id, sum]);
        }
    }
    const max = 256*MiB;
    await assert.rejects(open(frame([Buffer.alloc(0)],Array(1025).fill([0,0,max]),[max])), /reference limit/);
    await assert.rejects(open(frame([0,1,2,3,4].map(i=>Buffer.from([i])),
        [0,1,2,3,4].map(i=>[i,0,1]),Array(5).fill(max))), /storage limit/);
    console.log("PASS GIVETB01 pins, ordered typed slots, immutable windows, limits and malformed frames");
}
module.exports = {frame};
if (require.main === module) main().catch(e => { console.error(e); process.exitCode = 1; });
