// Track A host driver. PARSEC supplies the Rabin, SHA-1 and table objects.
// Binary stdout per sample: LE64 ns, LE64 count, count * (LE64 size, tag, SHA-1).
#include <stdio.h>
#include <string.h>
#include <time.h>
#include "dedupdef.h"
#include "rabin.h"
#include "hashtable.h"

typedef struct {
    uint64_t length;
    unsigned char key[SHA1_LEN];
    unsigned char tag;
} Decision;

static unsigned int bucket(void *key) {
    unsigned int word;
    memcpy(&word, key, sizeof word);
    return word;
}

static int equal(void *a, void *b) {
    return !memcmp(a, b, SHA1_LEN);
}

static uint64_t now_ns(void) {
    struct timespec t;
    if (clock_gettime(CLOCK_MONOTONIC, &t)) exit(2);
    return (uint64_t)t.tv_sec * 1000000000 + t.tv_nsec;
}

static void sample(unsigned char *data, int size, Decision *out) {
    uint32_t table[256], outgoing[256];
    uint64_t count = 0;
    uint64_t start = now_ns();
    struct hashtable *seen = hashtable_create(65536, bucket, equal, 0);
    if (!seen) exit(2);
    rabininit(0, table, outgoing);
    for (int pos = 0; pos < size; ) {
        int n = rabinseg(data + pos, size - pos, 0, table, outgoing);
        if (n <= 0 || n > size - pos) exit(2);
        Decision *d = out + count++;
        d->length = n;
        SHA1_Digest(data + pos, n, d->key);
        d->tag = hashtable_search(seen, d->key) == NULL;
        if (d->tag && !hashtable_insert(seen, d->key, d)) exit(2);
        pos += n;
    }
    hashtable_destroy(seen, 0);
    uint64_t elapsed = now_ns() - start;
    fwrite(&elapsed, sizeof elapsed, 1, stdout);
    fwrite(&count, sizeof count, 1, stdout);
    for (uint64_t i = 0; i < count; ++i) {
        fwrite(&out[i].length, sizeof out[i].length, 1, stdout);
        fputc(out[i].tag, stdout);
        fwrite(out[i].key, SHA1_LEN, 1, stdout);
    }
}

int main(int argc, char **argv) {
    if (argc != 3) return 2;
    char *end;
    long samples = strtol(argv[2], &end, 10);
    if (*end || samples < 1 || samples > 1000) return 2;
    FILE *in = fopen(argv[1], "rb");
    if (!in || fseek(in, 0, SEEK_END)) return 2;
    long size = ftell(in);
    if (size <= 0 || size > MAXBUF || fseek(in, 0, SEEK_SET)) return 2;
    unsigned char *data = malloc(size);
    Decision *out = malloc((size / NWINDOW + 1) * sizeof *out);
    if (!data || !out || fread(data, 1, size, in) != (size_t)size) return 2;
    fclose(in);
    for (long i = 0; i < samples; ++i) sample(data, (int)size, out);
    free(data);
    free(out);
    return fflush(stdout) || ferror(stdout);
}
