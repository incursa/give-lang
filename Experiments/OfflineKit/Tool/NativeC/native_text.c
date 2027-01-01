// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

/* Include the exact runtime emitted into a Console translation unit. */
#include <assert.h>
#include <stdlib.h>
#include <stddef.h>
static size_t live, allocations, total_capacity;
static void *acquire_memory(size_t bytes) {
    void *p = malloc(bytes);
    assert(p != NULL);
    live++;
    allocations++;
    total_capacity += bytes;
    return p;
}
static void release_memory(void *p) {
    if (p) { assert(live); live--; }
    free(p);
}
#define malloc acquire_memory
#define free release_memory
#include "Console.c"
#undef malloc
#undef free

static void growth(void) {
    Text symbol = {0}, active = {0}, copy = {0}, view = {0};
    assert(!format_scalar(&symbol, 0x1f680).first);
    allocations = total_capacity = 0;
    for (int i = 1; i <= MAX_UNITS / 2; ++i) {
        Text next = {0};
        assert(!concat(&next, active, symbol).first);
        drop(&active);
        active = next;
        if (i == 4096) copy = retain(active);
    }
    /* Geometric capacity, even when a prefix remains observable. */
    assert(allocations <= 22 && total_capacity < 7 * MAX_UNITS);
    assert(active.units == MAX_UNITS && copy.units == 8192);
    Text extra = {0};
    assert(concat(&extra, active, symbol).first == INVALID && extra.size == 0);
    assert(!symbol_range(&view, &copy, 128, 4096).first);
    assert(view.owner == copy.owner && view.size == (4096 - 128) * 4);
    drop(&copy);
    drop(&active);
    assert(view.owner->refs == 1);
    int32_t value;
    assert(!symbol_at(&value, &view, 0).first && value == 0x1f680);
    assert(view.index->count == 1);
    Text alias = retain(view);
    assert(!symbol_at(&value, &alias, 3967).first && value == 0x1f680);
    assert(view.index == alias.index && alias.index->count == 3968);
    drop(&alias);
    assert(symbol_at(&value, &view, 3968).first == BOUNDS);
    assert(symbol_range(&extra, &view, 3969, 3969).first == BOUNDS);
    drop(&view);
    drop(&symbol);
    assert(!live);
}

static void fork_prefix(void) {
    Text a = {0}, b = {0}, base = {0}, left = {0}, right = {0};
    assert(!format_scalar(&a, 0x80).first && !format_scalar(&b, 0x1f680).first);
    assert(!concat(&base, a, b).first);
    assert(!concat(&left, base, base).first);
    assert(base.owner == left.owner);
    assert(!concat(&right, base, b).first);
    assert(right.owner != left.owner);
    drop(&a);
    drop(&b);
    int32_t value;
    assert(!symbol_at(&value, &right, 2).first && value == 0x1f680);
    assert(!symbol_at(&value, &left, 2).first && value == 0x80);
    assert(symbol_at(&value, &base, 2).first == BOUNDS);
    drop(&base);
    drop(&left);
    drop(&right);
    assert(!live);
}

static void legal_scalars(void) {
    for (int32_t c = 0; c < 0x110000; ++c) {
        bool scalar = c < 0xd800 || c >= 0xe000;
        assert(valid_scalar(c) == scalar);
        if (!scalar) continue;
        unsigned char data[4];
        size_t n = encode(c, data);
        size_t offset = 0;
        assert(next_symbol(data, &offset) == c && offset == n);
        assert(n == (c < 128 ? 1 : c < 2048 ? 2 : c < 0x10000 ? 3 : 4));
    }
}

int main(void) {
    growth();
    fork_prefix();
    legal_scalars();
    puts("PASS Console scalar decoding, cursor bounds, distinct shared prefixes and append capacity");
}
