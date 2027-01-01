// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Unicode 17.0. Property bits and cluster rules match ConsoleText.cs.
(() => {
    "use strict";
    globalThis.giveConsoleText = function (ranges) {
        const table = Int32Array.from(ranges);
        function flags(cp) {
            let lo = 0, hi = table.length / 2;
            while (hi - lo > 1) {
                const mid = (hi + lo) >> 1;
                if (table[mid * 2] <= cp) lo = mid;
                else hi = mid;
            }
            return table[lo * 2 + 1];
        }
        const Control = 1, Cr = 2, Extend = 3, L = 4, Lf = 5, Lv = 6, Lvt = 7,
            T = 8, V = 9, Spacing = 10, Prepend = 11, Regional = 12, Zwj = 17;
        const control = g => g === Control || g === Cr || g === Lf;
        function scan(text, index, measure) {
            if (typeof text !== "string" || text.length > 1048576 || /[\uD800-\uDFFF]/u.test(text))
                throw new TypeError("Invalid text");
            let start = 0, offset = 0, width = 0, count = 0;
            let last, regional, indic, joined, pictograph, emoji, visible, wide, presentation;
            function reset() {
                regional = indic = 0;
                joined = pictograph = emoji = visible = wide = presentation = false;
            }
            function continues(g, incb, pict) {
                if (last === Cr && g === Lf) return true;
                if (control(last) || control(g)) return false;
                return last === L && [L,V,Lv,Lvt].includes(g) ||
                    (last === Lv || last === V) && (g === V || g === T) ||
                    (last === Lvt || last === T) && g === T ||
                    g === Extend || g === Zwj || g === Spacing || last === Prepend ||
                    indic === 3 && incb === 1 || joined && pict || regional === 1 && g === Regional;
            }
            function finish() {
                if (visible) width += wide || presentation ? 2 : 1;
                count++;
            }
            reset();
            for (const rune of text) {
                const cp = rune.codePointAt(0), bits = flags(cp);
                if (measure && (cp < 32 || cp >= 127 && cp <= 159))
                    throw new TypeError("DisplayWidth expects one line without control characters.");
                const g = bits & 31, incb = bits >> 5 & 3, pict = !!(bits & 128);
                if (offset && !continues(g, incb, pict)) {
                    if (count === index) return text.slice(start, offset);
                    finish();
                    start = offset;
                    reset();
                }
                last = g;
                regional = g === Regional ? regional + 1 : 0;
                indic = incb === 1 ? 1 : incb === 2 ? indic : incb === 3 && indic ? 3 : 0;
                joined = g === Zwj && pictograph;
                pictograph = pict || g === Extend && pictograph;
                if (!(bits & 1024)) {
                    visible = true;
                    wide ||= !!(bits & 256);
                    presentation ||= !!(bits & 512);
                }
                if (emoji && (cp === 0xfe0f || cp === 0x20e3)) presentation = true;
                if (cp === 0xfe0e) presentation = false;
                emoji ||= !!(bits & 2048);
                offset += rune.length;
            }
            if (index !== null) {
                if (offset && count === index) return text.slice(start);
                throw new RangeError("Grapheme index out of range.");
            }
            if (offset) finish();
            return measure ? width : count;
        }
        return {
            GraphemeCount: text => scan(text, null, false),
            GraphemeAt: (text, index) => scan(text, index, false),
            DisplayWidth: text => scan(text, null, true)
        };
    };
})();
