// Benchmark control only. The multivalue Wasm ABI matches the Give export.
typedef long long ticks;
typedef struct { int status; ticks value; } answer;

__attribute__((noinline))
answer run(ticks a, ticks b, ticks c, ticks d) {
    const ticks max = 3155378975999999999LL;
    if (a < 0 || b < a || b > max || c < 0 || d < c || d > max)
        return (answer){4, 0};
    ticks lo = a > c ? a : c, hi = b < d ? b : d;
    return (answer){0, hi > lo ? hi - lo : 0};
}

#ifndef __wasm__
#include <stdio.h>
#include <stdlib.h>
#include <time.h>

static ticks input[2048][4];

static unsigned long long nanoseconds(void) {
    struct timespec t;
    if (clock_gettime(CLOCK_MONOTONIC, &t)) abort();
    return t.tv_sec * 1000000000ULL + t.tv_nsec;
}

int main(int argc, char **argv) {
    if (argc != 4) return 1;
    FILE *file = fopen(argv[1], "r");
    if (!file) return 1;
    for (int i = 0; i < 2048; i++) {
        ticks *row = input[i], expected;
        int status;
        if (fscanf(file, "%lld,%lld,%lld,%lld,%d,%lld", row, row+1, row+2, row+3, &status, &expected) != 6)
            return 2;
        answer result = run(row[0], row[1], row[2], row[3]);
        if (result.status != status || result.value != expected) return 3;
    }
    fclose(file);
    int rounds = atoi(argv[2]), trials = atoi(argv[3]);
    puts("native");
    for (int trial = -3; trial < trials; trial++) {
        unsigned long long sum = 0, start = nanoseconds();
        int statuses = 0;
        for (int pass = 0; pass < rounds; pass++)
        for (int i = 0; i < 2048; i++) {
            const ticks *row = input[i];
            answer result = run(row[0], row[1], row[2], row[3]);
            statuses += result.status;
            sum += (unsigned long long)result.value;
        }
        printf("%d,%llu,1000000000,-1,%d,%llu\n", trial, nanoseconds() - start, statuses, sum);
    }
    return 0;
}
#endif
