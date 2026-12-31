// Local serial DFS control. No frontend, frontier, worker pool or BOTS source.
#define _POSIX_C_SOURCE 200809L
#include <stdio.h>
#include <stdlib.h>
#include <time.h>

typedef struct { long long solutions, candidates, rejected, pairs; } Counts;

static int match(int a, int b, int d) {
#if OFFSET
    return a == b || a == b + d || a == b - d;
#else
    int delta = a - b;
    return delta == 0 || delta - d == 0 || delta + d == 0;
#endif
}

static void visit(unsigned char *board, int row, int n, Counts *state) {
    for (int col = 0; col < n; ++col) {
        board[row] = (unsigned char)col;
        int tested = 0, found = 0;
        for (int i = 0; i < row; ++i)
            for (int j = i + 1; j <= row; ++j) {
                ++tested;
                if (match(board[i], board[j], j-i)) { found = 1; goto choose; }
            }
    choose:
#if COUNT
        ++state->candidates;
        state->pairs += tested;
        state->rejected += found;
#endif
        if (found) continue;
        if (row + 1 == n) ++state->solutions;
        else visit(board, row + 1, n, state);
    }
}

static long long now(void) {
    struct timespec t;
    if (clock_gettime(CLOCK_MONOTONIC, &t)) exit(1);
    return t.tv_sec * 1000000000LL + t.tv_nsec;
}

int main(int argc, char **argv) {
    if (argc != 3) return 2;
    int n = atoi(argv[1]), rounds = atoi(argv[2]);
    if (n < 1 || n > 12 || rounds < 1 || rounds > 30) return 2;
    for (int r = 0; r <= rounds; r++) {
        unsigned char board[12];
        Counts state = {0};
        long long start = now();
        visit(board, 0, n, &state);
        long long ns = now() - start;
        printf("%lld %lld %lld %lld %lld\n", state.solutions, state.candidates,
               state.rejected, state.pairs, ns);
    }
}
