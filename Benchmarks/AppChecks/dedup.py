"""Independent model for the pinned PARSEC Dedup record stream (little-endian LP64)."""

from hashlib import sha1, sha256, shake_256
import struct
import zlib

HEADER = struct.pack("<IB", 123456, 0)  # upstream "gzip" uses individual zlib streams
RECORD = struct.Struct("<BQ")
JUMP = 2 * 1024 * 1024


def cut(data, start, limit):
    # Direct polynomial division, without the encoder's lookup tables.
    # The pinned code initializes the outgoing table with winlen zero.
    # Consequently the outgoing byte itself is XORed before the next shift.
    state = 0
    for i in range(start, limit):
        if i - start >= 32:
            state ^= data[i - 32]
        state = (state << 8) | data[i]
        while state.bit_length() > 32:
            state ^= 0x145C2B6A1 << (state.bit_length() - 33)
        if i - start >= 31 and state & 4095 == 0:
            return i + 1
    return limit


def chunks(data, policy):
    if policy not in ("serial", "pthreads"):
        raise ValueError(f"Unknown policy: {policy}")
    pos = 0
    while pos < len(data):
        # Pthreads refines each coarse segment independently.
        end = cut(data, pos + JUMP, len(data)) if policy == "pthreads" else len(data)
        while pos < end:
            stop = cut(data, pos, end)
            yield data[pos:stop]
            pos = stop


def fixtures():
    yield "below-window", bytes(range(31))
    yield "tail", bytes(32 * 9 + 1)
    # Force a duplicate nonzero chunk with an intervening different chunk.
    block = shake_256(b"appchecks-recurrence").digest(65536)
    first = block[:cut(block, 0, len(block))]
    yield "recurrence", first + bytes(32) + first + first + b"end"
    # A single incompressible literal and its reference both cross the 64 KiB
    # decoder buffer. The edited byte offsets prevent earlier Rabin anchors.
    long_block = bytearray(shake_256(b"no-boundary").digest(69789))
    for i in (6526, 12165, 17084, 25655, 38532, 38891, 40915, 45943,
              47970, 49460, 51496, 62467, 62761, 63739, 64648):
        long_block[i] ^= 1
    yield "long-literal", bytes(long_block) * 2
    yield "coarse", shake_256(b"appchecks-coarse").digest(JUMP + 65537)


def summarize(blocks):
    seen = set()
    decisions = sha256()
    count = 0
    for block in blocks:
        digest = sha1(block).digest()
        decisions.update(struct.pack("<QB", len(block), int(block not in seen)) + digest)
        seen.add(block)
        count += 1
    return dict(chunks=count, unique=len(seen), duplicates=count - len(seen),
                decisions_sha256=decisions.hexdigest())


def inspect(stream, data, blocks):
    """Validate every boundary, first occurrence, reference and compressed byte."""
    if not stream.startswith(HEADER):
        raise ValueError("Unexpected Dedup header or compression")
    cache = {}
    offset = len(HEADER)
    for index, expected in enumerate(blocks):
        if len(stream) - offset < RECORD.size:
            raise ValueError(f"Missing record {index}")
        tag, length = RECORD.unpack_from(stream, offset)
        offset += RECORD.size
        if not 0 < length <= len(stream) - offset:
            raise ValueError(f"Invalid length at record {index}")
        payload = stream[offset:offset + length]
        offset += length
        if tag == 1:
            decoder = zlib.decompressobj()
            try:
                actual = decoder.decompress(payload, len(expected) + 1)
            except zlib.error as error:
                raise ValueError(f"Invalid zlib payload at record {index}") from error
            if not decoder.eof or decoder.unused_data or decoder.unconsumed_tail:
                raise ValueError(f"Wrong zlib extent at record {index}")
            digest = sha1(actual).digest()
            if digest in cache:
                raise ValueError(f"Repeated literal at record {index}")
            cache[digest] = actual
        elif tag == 0 and payload in cache:
            actual = cache[payload]
        else:
            raise ValueError(f"Invalid tag or reference at record {index}")
        if actual != expected:
            raise ValueError(f"Wrong content or cut at record {index}")
    if offset != len(stream) or b"".join(blocks) != data:
        raise ValueError("Unconsumed records or input")
    return dict(output_bytes=len(stream), output_sha256=sha256(stream).hexdigest())


def controls():
    # These are constructed parser fixtures. They are never attributed to upstream.
    block = bytes(32)
    data = block * 2
    blocks = list(chunks(data, "serial"))
    payload = zlib.compress(block)
    literal = RECORD.pack(1, len(payload)) + payload
    ref = RECORD.pack(0, 20) + sha1(block).digest()
    valid = HEADER + literal + ref
    inspect(valid, data, blocks)
    whole = zlib.compress(data)
    corrupt = {
        "forward-reference": HEADER + ref + literal,
        "duplicate-literal": HEADER + literal * 2,
        "round-trip-wrong-cut": HEADER + RECORD.pack(1, len(whole)) + whole,
        "truncated": valid[:-1],
        "trailing": valid + b"x",
        "junk-after-zlib": HEADER + RECORD.pack(1, len(payload) + 1) + payload + b"x" + ref,
    }
    for name, stream in corrupt.items():
        try:
            inspect(stream, data, blocks)
        except ValueError:
            continue
        raise AssertionError(f"Undetected negative control: {name}")
    return list(corrupt)
