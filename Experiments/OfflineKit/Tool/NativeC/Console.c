// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

/* Give Console program. Compile with a C11 compiler (Clang or GCC) on POSIX.
 * This translation unit contains all the code needed by the application.
 * Integer conversion, Unicode, and line endings follow Give.Console. */
#include <errno.h>
#include <inttypes.h>
#include <limits.h>
#include <signal.h>
#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>

enum { OK, OVERFLOW, DIVISION_BY_ZERO, BOUNDS, CONTRACT, INVALID, IO_READ, IO_WRITE, NO_MEMORY };
/* A join reports its first error. Recovery cannot mask a separate required
 * failure from the host, even when that failure occurred later. */
typedef struct { int first, required; } Fault;
static const Fault success = {0, 0};
static Fault failure(int e) { return (Fault){e, 0}; }
static Fault host_error(int e) { return (Fault){e, e}; }
static Fault join(Fault a, Fault b) {
    return (Fault){a.first ? a.first : b.first, a.required ? a.required : b.required};
}

static bool send_bytes(int fd, const unsigned char *data, size_t size) {
    while (size) {
        ssize_t n = write(fd, data, size);
        if (n < 0 && errno == EINTR) continue;
        if (n <= 0) return false;
        data += n;
        size -= (size_t)n;
    }
    return true;
}

static int diagnostic(const char *message) {
    send_bytes(2, (const unsigned char *)message, strlen(message));
    return 1;
}

static int report(Fault e) {
    switch (e.first) {
        case OVERFLOW: return diagnostic("Overflow\n");
        case DIVISION_BY_ZERO: return diagnostic("DivisionByZero\n");
        case BOUNDS: return diagnostic("Bounds\n");
        case CONTRACT: return diagnostic("Contract\n");
        case INVALID: return diagnostic("InvalidValue\n");
        case IO_READ: return diagnostic("Console read failed.\n");
        case IO_WRITE: return diagnostic("Console write failed.\n");
        case NO_MEMORY: return diagnostic("Insufficient memory for Console text.\n");
        default: return diagnostic("Unknown Console failure.\n");
    }
}

/* A literal has no owner. Shared dynamic strings are immutable and survive
 * the next loop visit only while a live value references their storage. */
enum { MAX_UNITS = 1048576 };
typedef struct { size_t refs, filled, capacity; unsigned char data[]; } Buffer;
typedef struct { size_t byte, unit; } Position;
typedef struct { size_t refs, count; Position end, starts[]; } ScalarIndex;
typedef struct {
    const unsigned char *bytes;
    size_t size, units;
    Buffer *owner;
    ScalarIndex *index;
} Text;
static Text retain(Text text) {
    if (text.owner) text.owner->refs++;
    if (text.index) text.index->refs++;
    return text;
}
static void drop(Text *text) {
    if (text->owner && --text->owner->refs == 0) free(text->owner);
    if (text->index && --text->index->refs == 0) free(text->index);
    *text = (Text){0};
}
static bool reserve_text(Text *out, size_t bytes, size_t units, size_t capacity) {
    Buffer *owner = malloc(sizeof(Buffer) + capacity);
    if (!owner) return false;
    owner->refs = 1;
    owner->filled = bytes;
    owner->capacity = capacity;
    *out = (Text){owner->data, bytes, units, owner, NULL};
    return true;
}
static bool allocate(Text *out, size_t bytes, size_t units) {
    return reserve_text(out, bytes, units, bytes);
}
/* Text enters through a verified literal, strict Console input or a
 * checked scalar. Ranges always begin and end at a scalar boundary.
 * Sequential iteration therefore needs only a byte position. */
static int32_t next_symbol(const unsigned char *bytes, size_t *offset) {
    unsigned first = bytes[(*offset)++];
    if (first < 0x80) return (int32_t)first;
    unsigned more = first < 0xe0 ? 1 : first < 0xf0 ? 2 : 3;
    unsigned value = first & (0x3fu >> more);
    while (more--) value = (value << 6) | (bytes[(*offset)++] & 63u);
    return (int32_t)value;
}
static void advance_symbol(Text text, Position *position) {
    int32_t scalar = next_symbol(text.bytes, &position->byte);
    position->unit += scalar < 0x10000 ? 1 : 2;
}

/* A view owns its own scalar coordinates. Copies of an indexed view
 * share the index. Its byte and UTF-16 offsets are relative to that
 * view, never the buffer's current high-water mark. */
enum { SCALAR_STRIDE = 64 };
static bool index_through(Text *text, size_t limit) {
    if (text->size == text->units || !limit) return true;
    ScalarIndex *index = text->index;
    if (!index) {
        size_t entries = text->units / SCALAR_STRIDE + 1;
        index = malloc(sizeof *index + entries * sizeof(Position));
        if (!index) return false;
        index->refs = 1;
        index->count = 0;
        index->end = index->starts[0] = (Position){0};
        text->index = index;
    }
    while (index->count < limit && index->end.byte < text->size) {
        advance_symbol(*text, &index->end);
        index->count++;
        if (index->count % SCALAR_STRIDE == 0)
            index->starts[index->count / SCALAR_STRIDE] = index->end;
    }
    return true;
}
/* The cached count is exact for ASCII. Otherwise it only certifies the
 * prefix requested so far, unless index_through has reached the end. */
static size_t indexed_prefix(Text text) {
    return text.index ? text.index->count : text.units;
}
static Position position_of(Text text, size_t at) {
    if (!text.index) return (Position){at, at};
    if (at == text.index->count) return text.index->end;
    Position p = text.index->starts[at / SCALAR_STRIDE];
    for (size_t i = 0; i < at % SCALAR_STRIDE; ++i) advance_symbol(text, &p);
    return p;
}
static Fault symbol_at(int32_t *out, Text *text, int32_t at) {
    if (at < 0 || (size_t)at >= text->units) return failure(BOUNDS);
    if (!index_through(text, (size_t)at + 1)) return host_error(NO_MEMORY);
    if ((size_t)at >= indexed_prefix(*text)) return failure(BOUNDS);
    Position p = position_of(*text, (size_t)at);
    *out = next_symbol(text->bytes, &p.byte);
    return success;
}
static Fault symbol_range(Text *out, Text *text, int32_t first, int32_t end) {
    if (first < 0 || end < first || (size_t)end > text->units) return failure(BOUNDS);
    if (!index_through(text, (size_t)end)) return host_error(NO_MEMORY);
    if ((size_t)end > indexed_prefix(*text)) return failure(BOUNDS);
    if (first == end) return success;
    Position to = position_of(*text, (size_t)end);
    if (first == 0 && to.byte == text->size) {
        *out = retain(*text);
        return success;
    }
    Position from = position_of(*text, (size_t)first);
    *out = retain((Text){text->bytes + from.byte, to.byte - from.byte, to.unit - from.unit,
                         text->owner, NULL});
    return success;
}

static bool same_text(Text a, Text b) {
    return a.size == b.size && (a.size == 0 || !memcmp(a.bytes, b.bytes, a.size));
}
static Fault concat(Text *out, Text a, Text b) {
    if (a.units + b.units > MAX_UNITS) return failure(INVALID);
    if (!a.size || !b.size) { *out = retain(a.size ? a : b); return success; }
    /* Existing text is an immutable slice. Only append to bytes beyond
     * every published slice. An append to an earlier prefix gets a copy.
     * A buffer with borrowed slices is never moved. */
    size_t bytes = a.size + b.size, units = a.units + b.units;
    Buffer *owner = a.owner;
    if (owner && a.bytes + a.size == owner->data + owner->filled &&
            b.size <= owner->capacity - owner->filled) {
        memcpy(owner->data + owner->filled, b.bytes, b.size);
        owner->filled += b.size;
        *out = retain((Text){a.bytes, bytes, units, owner, NULL});
        return success;
    }
    size_t capacity = bytes * 2;
    if (capacity > 3 * MAX_UNITS) capacity = 3 * MAX_UNITS;
    if (!reserve_text(out, bytes, units, capacity) && !allocate(out, bytes, units))
        return host_error(NO_MEMORY);
    memcpy(out->owner->data, a.bytes, a.size);
    memcpy(out->owner->data + a.size, b.bytes, b.size);
    return success;
}
/* Truncate a word, then sign extend arithmetically. Both conversions to
 * int64_t stay in range, including the most negative 64-bit pattern. */
static int64_t signed_bits(uint64_t bits, uint64_t mask) {
    bits &= mask;
    return bits <= (mask >> 1) ? (int64_t)bits : -1 - (int64_t)(mask ^ bits);
}
static Fault digits_text(Text *out, const char *digits, int n) {
    if (n <= 0 || n >= 32) return failure(INVALID);
    if (!allocate(out, (size_t)n, (size_t)n)) return host_error(NO_MEMORY);
    memcpy(out->owner->data, digits, (size_t)n);
    return success;
}

static Fault format_decimal(Text *out, int64_t x) {
    char digits[32];
    int n = snprintf(digits, sizeof digits, "%" PRId64, x);
    return digits_text(out, digits, n);
}
static Fault format_unsigned(Text *out, uint64_t x) {
    char digits[32];
    int n = snprintf(digits, sizeof digits, "%" PRIu64, x);
    return digits_text(out, digits, n);
}

/* ParseInt accepts only canonical decimal. Whole-input arguments also accept
 * a plus sign, leading zeroes and negative zero. Never parse past a NUL. */
static bool decimal(int32_t *value, const unsigned char *p, size_t n, bool canonical) {
    if (!n) return false;
    bool negative = *p == '-';
    if (negative || (!canonical && *p == '+')) { p++; n--; }
    if (!n || (canonical && *p == '0' && (n != 1 || negative))) return false;
    uint32_t limit = (uint32_t)INT32_MAX + negative;
    uint32_t x = 0;
    for (size_t i = 0; i < n; i++) {
        unsigned digit = (unsigned)p[i] - '0';
        if (digit > 9 || x > (limit - digit) / 10) return false;
        x = x * 10 + digit;
    }
    *value = negative ? (int32_t)(-(int64_t)x) : (int32_t)x;
    return true;
}

static bool space(unsigned char c) { return c == ' ' || c == '\t' || c == '\n' || c == '\r'; }
static int read_argument(int32_t *out, int argc, char **argv) {
    if (argc != 2) return diagnostic("Supply one integer argument, or - to read it from stdin.\n");
    const unsigned char *p = (const unsigned char *)argv[1];
    size_t n = strlen(argv[1]);
    unsigned char buffer[257];
    if (n == 1 && *p == '-') {
        n = 0;
        while (n < sizeof buffer) {
            ssize_t got = read(0, buffer + n, sizeof buffer - n);
            if (got < 0 && errno == EINTR) continue;
            if (got < 0) return report(host_error(IO_READ));
            if (!got) break;
            n += (size_t)got;
        }
        if (n == sizeof buffer) return diagnostic("Expected at most 256 bytes of integer input.\n");
        p = buffer;
        while (n && space(p[n-1])) n--;
        while (n && space(*p)) { p++; n--; }
    }
    return decimal(out, p, n, false) ? 0 : diagnostic("Expected a decimal int in range.\n");
}

static Fault write_text(Text message, bool newline) {
    if (!send_bytes(1, message.bytes, message.size) ||
        (newline && !send_bytes(1, (const unsigned char *)"\n", 1))) return host_error(IO_WRITE);
    return success;
}

/* Demand one scalar. Don't read ahead into the next program's input.
 * CR submits immediately. Consume its possible LF only on the next demand. */
enum { END_INPUT = -1, READ_ERROR = -2, UNSET = -3 };
static int read_byte(void) {
    unsigned char b;
    ssize_t n;
    do { n = read(0, &b, 1); } while (n < 0 && errno == EINTR);
    return n > 0 ? (int)b : n == 0 ? END_INPUT : READ_ERROR;
}
static int pending = UNSET;
static bool after_cr;
static Fault peek_scalar(void) {
    if (pending != UNSET) return success;
    int c = read_byte();
    if (after_cr && c == '\n') c = read_byte();
    after_cr = c == '\r';
    if (c == READ_ERROR) return host_error(IO_READ);
    if (c < 128) { pending = after_cr ? '\n' : c; return success; }
    if (c < 0xc2 || c > 0xf4) return host_error(INVALID);
    int extra = c < 0xe0 ? 1 : c < 0xf0 ? 2 : 3;
    int scalar = c & (0x3f >> extra);
    for (int i = 0; i < extra; i++) {
        int b = read_byte();
        if (b == READ_ERROR) return host_error(IO_READ);
        if (b < 0x80 || b >= 0xc0) return host_error(INVALID);
        scalar = (scalar << 6) | (b & 63);
        if (!i && ((c == 0xe0 && b < 0xa0) || (c == 0xed && b >= 0xa0) ||
                   (c == 0xf0 && b < 0x90) || (c == 0xf4 && b >= 0x90))) return host_error(INVALID);
    }
    pending = scalar;
    return success;
}
static Fault take_scalar(int32_t *out) {
    Fault f = peek_scalar();
    if (f.first) return f;
    *out = pending;
    if (pending != END_INPUT) pending = UNSET;
    return success;
}
static size_t encode(int32_t c, unsigned char bytes[4]) {
    if (c < 0x80) { bytes[0] = (unsigned char)c; return 1; }
    int extra = c < 0x800 ? 1 : c < 0x10000 ? 2 : 3;
    for (int i = extra; i > 0; i--) {
        bytes[i] = (unsigned char)(0x80 | (c & 63));
        c >>= 6;
    }
    bytes[0] = (unsigned char)((extra == 1 ? 0xc0 : extra == 2 ? 0xe0 : 0xf0) | c);
    return (size_t)extra + 1;
}
static bool valid_scalar(uint64_t c) {
    return c <= 0x10ffff && (c < 0xd800 || c > 0xdfff);
}
static Fault format_scalar(Text *out, int32_t c) {
    unsigned char bytes[4];
    size_t n = encode(c, bytes);
    if (!allocate(out, n, c < 0x10000 ? 1 : 2)) return host_error(NO_MEMORY);
    memcpy(out->owner->data, bytes, n);
    return success;
}
static Fault read_line(Text *out) {
    size_t capacity = 0;
    for (;;) {
        int32_t c;
        Fault f = take_scalar(&c);
        if (f.first) return f;
        if (c == '\n') return success;
        if (c == END_INPUT) return out->size ? success : host_error(INVALID);
        unsigned char bytes[4];
        size_t n = encode(c, bytes);
        if (out->size + n > MAX_UNITS) return host_error(INVALID);
        if (capacity < out->size + n) {
            capacity = capacity ? capacity * 2 : 128;
            Buffer *b = realloc(out->owner, sizeof(Buffer) + capacity);
            if (!b) return host_error(NO_MEMORY);
            b->refs = 1;
            b->capacity = capacity;
            out->owner = b;
            out->bytes = b->data;
        }
        memcpy(out->owner->data + out->size, bytes, n);
        out->size += n;
        out->owner->filled = out->size;
        out->units += c > 0xffff ? 2 : 1;
    }
}
