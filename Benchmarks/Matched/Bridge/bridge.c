#include "../Reference/control.c"

int run_array(const i64 *p, int count, i64 *value) {
    *value = 0;
    if (!p || count != 4) return 5;
    answer r = run(p[0],p[1],p[2],p[3]);
    *value = r.value;
    return r.status;
}
