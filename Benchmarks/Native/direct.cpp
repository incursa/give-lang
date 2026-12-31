// Independent native comparator, compiled separately from the timed loop without LTO.
#include <cstdint>
using U = std::uint32_t;
extern "C" void bench_submit(U (*)(U,U), U, U);
extern "C" U bench_join();

static __attribute__((noinline)) U spin(U x, U rounds) {
    for (U i = 0; i < rounds; ++i) {
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
    }
    return x;
}
extern "C" U direct_pair(U l, U r, U n) { return spin(l, n) + spin(r, n); }
extern "C" U direct_fork(U l, U r, U n) {
    bench_submit(spin, l, n);
    U right = spin(r, n);
    return bench_join() + right;
}
extern "C" U direct_dense(U x, U key) {
    for (int i = 0; i < 16; i++) {
        U y = x * 1664525u + key;
        x = y * (y - 17u) + 1013904223u;
    }
    return x;
}
