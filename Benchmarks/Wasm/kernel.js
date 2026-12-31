// Original fixed-size Wasm encoder for spin(i32 seed, i32 rounds) -> i32.
// Every vector length and unsigned index fits in a single LEB128 byte.
globalThis.spinBytes = (() => {
    const getX = [0x20, 0], getN = [0x20, 1];
    // x = x ^ (x << k) or x ^ (x >>> k)
    const mix = (op, k) => [...getX, ...getX, 0x41, k, op, 0x73, 0x21, 0];
    const body = [
        0,                         // no additional locals
        0x02, 0x40, 0x03, 0x40,    // block, loop
        ...getN, 0x45, 0x0d, 1,    // exit block if n == 0
        ...mix(0x74, 13),          // i32.shl
        ...mix(0x76, 17),          // i32.shr_u
        ...mix(0x74, 5),
        ...getN, 0x41, 1, 0x6b, 0x21, 1,  // --n
        0x0c, 0, 0x0b, 0x0b,       // continue, end loop, end block
        ...getX, 0x0b
    ];
    const section = (id, data) => [id, data.length, ...data];
    return Uint8Array.of(0, 97, 115, 109, 1, 0, 0, 0,
        ...section(1, [1, 0x60, 2, 0x7f, 0x7f, 1, 0x7f]),
        ...section(3, [1, 0]),
        ...section(7, [1, 4, 115, 112, 105, 110, 0, 0]), // "spin"
        ...section(10, [1, body.length, ...body]));
})();
