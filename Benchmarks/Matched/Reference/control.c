#include "control.h"
#define INVALID ((answer){4, 0})
#define OUT(x, lo, hi) ((x) < (lo) || (x) > (hi))

answer run(i64 a, i64 b, i64 c, i64 d) {
#if defined(CAPACITY)
    if (a < 0 || b < 0 || c < 0 || d < 0) return INVALID;
    if (a > b && !c) return (answer){2, 0};
    i64 extra = a <= b ? 0 : (a - b - 1) / c + 1;
    if (d > 9223372036854775807LL - extra) return (answer){1, 0};
    return (answer){0, d + extra};
#elif defined(ALPHA)
    if (OUT(a,0,255) || OUT(b,0,255) || OUT(c,0,255) || OUT(d,0,255)) return INVALID;
    i64 front = b * 255, back = d * (255 - b), total = front + back;
    return (answer){0, total ? (a * front + c * back + total / 2) / total : 0};
#elif defined(ROUTE)
    if (OUT(a,0,4294967295LL) || OUT(b,0,4294967295LL) || OUT(c,0,32) || OUT(d,0,4294967295LL)) return INVALID;
    int shift = 32 - (int)c;
    return (answer){0, (a >> shift) == (b >> shift) ? d : -1};
#elif defined(ORIENT)
    if (OUT(a,-2147483648LL,2147483647LL) || OUT(b,-2147483648LL,2147483647LL)
        || OUT(c,-2147483648LL,2147483647LL) || OUT(d,-2147483648LL,2147483647LL)) return INVALID;
    // With signed 32-bit inputs |det| <= 2^63 - 2^31, including both extremes.
    return (answer){0, a * d - b * c};
#elif defined(CIVIL)
    if (OUT(a,1,9999) || OUT(b,1,12) || c < 1 || OUT(d,0,1439)) return INVALID;
    int leap = a % 4 == 0 && (a % 100 != 0 || a % 400 == 0);
    int days = b == 2 ? (leap ? 29 : 28) : (b == 4 || b == 6 || b == 9 || b == 11) ? 30 : 31;
    if (c > days) return INVALID;
    i64 y = a - 1;
    i64 ordinal = y * 365 + y / 4 - y / 100 + y / 400 + (367 * b - 362) / 12
        - (b <= 2 ? 0 : leap ? 1 : 2) + c - 1;
    return (answer){0, ordinal * 1440 + d};
#else
#error Unknown workload
#endif
}
