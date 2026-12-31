#include "hooks.h"
#include <inttypes.h>
#include <stdio.h>
#include <stdlib.h>
#include <time.h>

/* Dedup calls all four hooks on the main thread, exactly once. */
static enum { INITIAL, READY, TIMING, COMPLETE, REPORTED } state;
static uint64_t wall_start, cpu_start, wall_ns, cpu_ns;

static uint64_t read_ns(clockid_t id) {
    struct timespec t;
    if (clock_gettime(id, &t) != 0) {
        perror("clock_gettime");
        exit(EXIT_FAILURE);
    }
    return (uint64_t)t.tv_sec * UINT64_C(1000000000) + t.tv_nsec;
}

void __parsec_bench_begin(enum __parsec_benchmark benchmark) {
    if (benchmark != __parsec_dedup || state != INITIAL) exit(EXIT_FAILURE);
    state = READY;
}

void __parsec_roi_begin(void) {
    if (state != READY) exit(EXIT_FAILURE);
    state = TIMING;
    wall_start = read_ns(CLOCK_MONOTONIC);
    cpu_start = read_ns(CLOCK_PROCESS_CPUTIME_ID);
}

void __parsec_roi_end(void) {
    uint64_t cpu_end = read_ns(CLOCK_PROCESS_CPUTIME_ID);
    uint64_t wall_end = read_ns(CLOCK_MONOTONIC);
    if (state != TIMING || cpu_end < cpu_start || wall_end < wall_start)
        exit(EXIT_FAILURE);
    cpu_ns = cpu_end - cpu_start;
    wall_ns = wall_end - wall_start;
    state = COMPLETE;
}

void __parsec_bench_end(void) {
    if (state != COMPLETE) exit(EXIT_FAILURE);
    state = REPORTED;
    if (fprintf(stderr, "MONAD_ROI {\"wall_ns\":%" PRIu64 ",\"cpu_ns\":%" PRIu64 "}\n",
                wall_ns, cpu_ns) < 0 || fflush(stderr) != 0)
        exit(EXIT_FAILURE);
}
