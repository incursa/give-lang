/* Generated correctness control. Both binaries are single-threaded C host code. */
#include <errno.h>
#include <inttypes.h>
#include <stdio.h>
#include <stdlib.h>

static uint32_t advance(uint32_t x) {
    x ^= x << 13;
    x ^= x >> 17;
    return x ^ (x << 5);
}

int main(int argc, char **argv) {
    if (argc != 4) return 2;
    uint32_t arg[3];
    for (int i = 0; i < 3; ++i) {
        char *end;
        errno = 0;
        unsigned long n = strtoul(argv[i+1], &end, 10);
        if (errno || end == argv[i+1] || *end || n > UINT32_MAX) return 2;
        arg[i] = (uint32_t)n;
    }
    uint32_t a = arg[0], b = arg[1];
    uint64_t updates = 0;
#ifdef INTERLEAVE
    for (uint32_t i = 0; i < arg[2]; ++i) {
        a = advance(a);
        b = advance(b);
        updates += 2;
    }
#else
    for (uint32_t i = 0; i < arg[2]; ++i) {
        a = advance(a);
        updates++;
    }
    for (uint32_t i = 0; i < arg[2]; ++i) {
        b = advance(b);
        updates++;
    }
#endif
    printf("{\"left\":%"PRIu32",\"right\":%"PRIu32",\"result\":%"PRIu32",\"updates\":%"PRIu64
           ",\"metrics\":{\"updates\":%"PRIu64",\"tasks\":0,\"skips\":0}}\n",
           a, b, (uint32_t)(a + b), updates, updates);
    return 0;
}
