#ifndef MONAD_DEDUP_HOOKS_H
#define MONAD_DEDUP_HOOKS_H

/* The Dedup subset of the PARSEC 3.0 instrumentation interface. */
enum __parsec_benchmark { __parsec_dedup = 3 };
void __parsec_bench_begin(enum __parsec_benchmark benchmark);
void __parsec_roi_begin(void);
void __parsec_roi_end(void);
void __parsec_bench_end(void);

#endif
