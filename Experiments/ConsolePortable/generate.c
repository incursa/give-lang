// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Generate the shared range table once, never during a normal build.
// Input is the Unicode 17.0 database in ICU 78. See Unicode-LICENSE.txt.
#include <unicode/uchar.h>
#include <stdio.h>

int main(void) {
    UVersionInfo version;
    u_getUnicodeVersion(version);
    if (version[0] != 17 || version[1] != 0) return 1;
    int previous = -1, count = 0;
    printf("[");
    for (int c = 0; c <= 0x10ffff; c++) {
        int g = u_getIntPropertyValue(c, UCHAR_GRAPHEME_CLUSTER_BREAK);
        int i = u_getIntPropertyValue(c, UCHAR_INDIC_CONJUNCT_BREAK);
        int e = u_getIntPropertyValue(c, UCHAR_EAST_ASIAN_WIDTH);
        int category = U_MASK(u_charType(c));
        int flags = g | (i << 5);
        if (u_hasBinaryProperty(c, UCHAR_EXTENDED_PICTOGRAPHIC)) flags |= 128;
        if (e == U_EA_WIDE || e == U_EA_FULLWIDTH) flags |= 256;
        if (u_hasBinaryProperty(c, UCHAR_EMOJI_PRESENTATION)) flags |= 512;
        if ((category & (U_GC_M_MASK | U_GC_CF_MASK)) || u_hasBinaryProperty(c, UCHAR_DEFAULT_IGNORABLE_CODE_POINT)
            || g == U_GCB_EXTEND) flags |= 1024;
        if (u_hasBinaryProperty(c, UCHAR_EMOJI)) flags |= 2048;
        if (flags == previous) continue;
        if (count++) printf(",");
        if (count % 10 == 1) printf("\n");
        printf("%d,%d", c, flags);
        previous = flags;
    }
    puts("\n]");
}
