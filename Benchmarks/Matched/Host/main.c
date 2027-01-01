#include "../Reference/control.h"
#include <stdio.h>
#include <stdlib.h>
#include <time.h>

static i64 input[2048][4];
static unsigned long long now(void) {
    struct timespec t;
    if (clock_gettime(CLOCK_MONOTONIC, &t)) abort();
    return t.tv_sec * 1000000000ULL + t.tv_nsec;
}
int main(int argc, char **argv) {
    if (argc != 4) return 1;
    FILE *file = fopen(argv[1], "r");
    if (!file) return 1;
    int passes = atoi(argv[2]), trials = atoi(argv[3]);
    for (int i = 0; i < (passes ? 2048 : 1); i++) {
        i64 *p = input[i], value;
        int status;
        if (fscanf(file, "%lld,%lld,%lld,%lld,%d,%lld", p,p+1,p+2,p+3,&status,&value) != 6) return 2;
        answer r = run(p[0],p[1],p[2],p[3]);
        if (r.status != status || r.value != value) {
            fprintf(stderr,"Mismatch at %d: %d,%lld\n",i,r.status,r.value);
            return 3;
        }
        if (!passes) printf("%d,%lld\n",r.status,r.value);
    }
    fclose(file);
    if (!passes) return 0;
    puts("native");
    if (!trials) return 0;
    for (int trial = -3; trial < trials; trial++) {
        unsigned long long sum = 0;
        int statuses = 0, failures = 0;
        unsigned long long start = now();
        for (int pass = 0; pass < passes; pass++)
        for (int i = 0; i < 2048; i++) {
            const i64 *p = input[i];
            answer r = run(p[0],p[1],p[2],p[3]);
            statuses += r.status;
            failures += r.status != 0;
            sum += (unsigned long long)r.value;
        }
        printf("%d,%llu,1000000000,-1,%d,%d,%llu\n", trial, now()-start, statuses, failures, sum);
    }
    return 0;
}
