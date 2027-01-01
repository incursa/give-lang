/* Included only by the scratch copy of encoder.c. Each row has a single writer. */
#include <stdio.h>
#include <stdlib.h>
#include <stdint.h>
#include <time.h>
#include <string.h>

enum stage { FRAGMENT, FETCH, FINE, LOOKUP, COMPRESS, WRITE, STAGES };
enum { LANES = 2, CAPACITY = 8192 };
struct event {
    uint64_t start, end;
    unsigned segment, value;
};
static struct {
    struct event events[CAPACITY];
    unsigned used;
    char padding[128];
} traces[STAGES][LANES];

static uint64_t stamp(void) {
    struct timespec t;
    if (clock_gettime(CLOCK_MONOTONIC, &t)) abort();
    return (uint64_t)t.tv_sec * 1000000000 + t.tv_nsec;
}

static void record(enum stage stage, unsigned lane, uint64_t start,
                   unsigned segment, unsigned value) {
    uint64_t stop = stamp();
    if (lane >= LANES || traces[stage][lane].used >= CAPACITY) abort();
    unsigned i = traces[stage][lane].used++;
    traces[stage][lane].events[i] = (struct event){start, stop, segment, value};
}

static void dump_trace(void) {
    FILE *out = fopen("trace.tsv", "w");
    if (!out) abort();
    for (int s = 0; s < STAGES; ++s)
        for (int lane = 0; lane < LANES; ++lane)
            for (unsigned i = 0; i < traces[s][lane].used; ++i) {
                const struct event *e = &traces[s][lane].events[i];
                fprintf(out, "%d\t%d\t%llu\t%llu\t%u\t%u\n", s, lane,
                        (unsigned long long)e->start, (unsigned long long)e->end,
                        e->segment, e->value);
            }
    if (fclose(out)) abort();
}
