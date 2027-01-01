// WASI Preview 1 command adapter. All text and transfer buffers live in
// the module. Only demanded descriptors are used, with no terminal queries.
@external("wasi_snapshot_preview1", "fd_read")
declare function fdRead(fd: i32, vec: usize, count: i32, size: usize): i32;
@external("wasi_snapshot_preview1", "fd_write")
declare function fdWrite(fd: i32, vec: usize, count: i32, size: usize): i32;
@external("wasi_snapshot_preview1", "proc_exit")
declare function exit(code: i32): void;
@external("wasi_snapshot_preview1", "args_sizes_get")
declare function sizes(count: usize, length: usize): i32;
@external("wasi_snapshot_preview1", "args_get")
declare function argsGet(vector: usize, buffer: usize): i32;

const scratch = memory.data(16);
const limit = 1048576;
let failure = 0, intArg = 0;
let textArg = "";

function join(a: i32, b: i32): i32 {
    return ((a & 255) || (b & 255)) | ((a & ~255) || (b & ~255));
}

function narrow(n: i64): i32 {
    if (n != i64(i32(n))) failure = 1;
    return i32(n);
}

function parseDecimal(text: string, canonical: bool): i32 {
    let negative = text.startsWith("-");
    let i = negative || (!canonical && text.startsWith("+")) ? 1 : 0;
    if (i == text.length) failure = 5;
    let n: i64 = 0;
    for (; i < text.length; i++) {
        let digit = text.charCodeAt(i) - 48;
        n = n * 10 + digit;
        if (u32(digit) > 9 || n > 2147483648) {
            failure = 5;
            return 0;
        }
    }
    if (negative) n = -n;
    if (n > i32.MAX_VALUE || (canonical && text != n.toString())) failure = 5;
    return i32(n);
}

function write(fd: i32, message: string, newline: bool): i32 {
    let bytes = String.UTF8.encode(newline ? message + "\n" : message);
    let offset = 0;
    while (offset < bytes.byteLength) {
        let left = bytes.byteLength - offset;
        store<usize>(scratch, changetype<usize>(bytes) + offset);
        store<i32>(scratch + 4, left);
        let error = fdWrite(fd, scratch, 1, scratch + 8);
        let n = load<i32>(scratch + 8);
        if (error || n <= 0 || n > left) {
            failure = 7 * 257;
            break;
        }
        offset += n;
    }
    return 0;
}

function finish(status: i32, result: i32): void {
    if (!status && u32(result) <= 125) {
        if (result) exit(result);
        return;
    }
    write(2, status == 1 ? "Overflow" : status == 2 ? "DivisionByZero" :
        status == 3 ? "Bounds" : status == 4 ? "Contract" : status == 5 ? "InvalidValue" :
        status == 6 ? "Console read failed." : status == 7 ? "Console write failed." :
        "Expected a Console exit status of 0 through 125.", true);
    exit(1);
}

function control(cp: i32): bool { return cp < 32 || (cp >= 127 && cp <= 159); }

function styled(message: string, style: string, newline: bool): i32 {
    for (let i = 0; i < message.length; i++)
        if (control(message.charCodeAt(i))) failure = 5;
    if (!style.length || style.length > 64) failure = 5;
    if (!failure && style != "plain") {
        let seen = 0;
        let words = style.split(" ");
        for (let i = 0; i < words.length; i++) {
            let word = words[i];
            let bit = word == "bold" ? 1 : word == "underline" ? 2 : 0;
            if (!bit) {
                bit = word.startsWith("on-") ? 4 : 8;
                if (bit == 4) word = word.slice(3);
                if (word != "black" && word != "red" && word != "green" && word != "yellow" &&
                    word != "blue" && word != "magenta" && word != "cyan" && word != "white") failure = 5;
            }
            if (seen & bit) failure = 5;
            seen |= bit;
        }
    }
    return failure ? 0 : write(1, message, newline);
}

// One-byte reads avoid consuming another command's input at a bare CR.
let pending = -2, afterCr = false;
function readByte(): i32 {
    store<usize>(scratch, scratch + 12);
    store<i32>(scratch + 4, 1);
    if (fdRead(0, scratch, 1, scratch + 8) || load<u32>(scratch + 8) > 1) {
        failure = 6 * 257;
        return -1;
    }
    return load<i32>(scratch + 8) ? load<u8>(scratch + 12) : -1;
}

function peek(): i32 {
    if (pending != -2) return pending;
    let b = readByte();
    if (afterCr && b == 10) b = readByte();
    afterCr = b == 13;
    if (b < 128) return pending = afterCr ? 10 : b;
    let count = b < 224 ? 1 : b < 240 ? 2 : 3;
    let cp = b & (63 >> count);
    if (b < 194 || b > 244) failure = 5;
    for (let i = 0; i < count && !failure; i++) {
        let next = readByte();
        if (!failure && (next < 128 || next > 191 ||
            (i == 0 && ((b == 224 && next < 160) || (b == 237 && next >= 160) ||
                        (b == 240 && next < 144) || (b == 244 && next >= 144))))) failure = 5;
        cp = (cp << 6) | (next & 63);
    }
    if (failure) return -1;
    return pending = cp;
}

function HasLine(): i32 { return i32(peek() >= 0); }
function Read(): i32 {
    let cp = peek();
    if (cp >= 0) pending = -2;
    return cp;
}

function ReadLine(): string {
    let units = new Array<i32>();
    let bytes = 0;
    while (true) {
        let cp = Read();
        if (cp < 0 || cp == 10) {
            if (!failure && cp < 0 && !bytes) failure = 5;
            break;
        }
        bytes += cp < 128 ? 1 : cp < 2048 ? 2 : cp < 65536 ? 3 : 4;
        if (bytes > limit) { failure = 5; break; }
        if (cp >= 65536) {
            units.push(0xd800 + ((cp - 65536) >> 10));
            cp = 0xdc00 + (cp & 1023);
        }
        units.push(cp);
    }
    return String.fromCharCodes(units);
}

function integerArgument(input: string): i32 {
    if (input != "-") return parseDecimal(input, false);
    let text = "";
    for (let i = 0; i <= 256; i++) {
        let b = readByte();
        if (failure) return 0;
        if (b < 0) return parseDecimal(text.trim(), false);
        text += String.fromCharCode(b);
    }
    failure = 5;
    return 0;
}

function argument(): string {
    if (sizes(scratch, scratch + 4) || load<i32>(scratch) != 2 ||
        load<u32>(scratch + 4) > 8 * limit) {
        failure = 5;
        return "";
    }
    let buffer = new ArrayBuffer(load<i32>(scratch + 4));
    if (argsGet(scratch, changetype<usize>(buffer))) { failure = 5; return ""; }
    let start = load<usize>(scratch + 4);
    let length = changetype<usize>(buffer) + buffer.byteLength - start - 1;
    let text = String.UTF8.decodeUnsafe(start, length);
    if (text.length > limit) failure = 5;
    return text;
}

function Concat(x: string, y: string): string {
    if (x.length + y.length > limit) { failure = 5; return ""; }
    return x + y;
}
function CodePoint(cp: i32): string {
    if (u32(cp) > 0x10ffff || (cp >= 0xd800 && cp <= 0xdfff)) { failure = 3; return ""; }
    return String.fromCodePoint(cp);
}
function advance(s: string, pos: i32, n: i32): i32 {
    if (n < 0 || n > s.length - pos) { failure = 3; return 0; }
    while (n-- > 0) {
        if (pos == s.length) { failure = 3; return 0; }
        pos += s.codePointAt(pos) > 65535 ? 2 : 1;
    }
    return pos;
}
function CodePointCount(s: string): i32 {
    let count = 0;
    for (let i = 0; i < s.length; i += s.codePointAt(i) > 65535 ? 2 : 1) count++;
    return count;
}
function CodePointAt(s: string, index: i32): i32 {
    let pos = advance(s, 0, index);
    if (pos == s.length) failure = 3;
    return failure ? 0 : s.codePointAt(pos);
}
function CodePointRange(s: string, first: i32, end: i32): string {
    let start = advance(s, 0, first);
    let stop = advance(s, start, end - first);
    return failure ? "" : s.slice(start, stop);
}

// Unicode 17. Same packed properties and cluster state as ConsoleText.
function flags(cp: i32): i32 {
    let lo = 0, hi = ranges.length >> 1;
    while (hi - lo > 1) {
        let mid = (hi + lo) >> 1;
        if (ranges[mid * 2] <= cp) lo = mid;
        else hi = mid;
    }
    return ranges[lo * 2 + 1];
}
let cluster = "";
function scan(s: string, index: i32, measure: bool): i32 {
    let start = 0, width = 0, count = 0;
    let last = 0, regional = 0, indic = 0;
    let joined = false, pictograph = false, emoji = false, visible = false, wide = false, presentation = false;
    for (let i = 0; i < s.length;) {
        let cp = s.codePointAt(i), bits = flags(cp);
        if (measure && control(cp)) { failure = 5; return 0; }
        let g = bits & 31, incb = (bits >> 5) & 3, pict = (bits & 128) != 0;
        let continues = last == 2 && g == 5 ||
            !(last == 1 || last == 2 || last == 5 || g == 1 || g == 2 || g == 5) && (
            last == 4 && (g == 4 || g == 9 || g == 6 || g == 7) ||
            (last == 6 || last == 9) && (g == 9 || g == 8) ||
            (last == 7 || last == 8) && g == 8 ||
            g == 3 || g == 17 || g == 10 || last == 11 ||
            indic == 3 && incb == 1 || joined && pict || regional == 1 && g == 12);
        if (i && !continues) {
            if (count == index) { cluster = s.slice(start, i); return 0; }
            if (visible) width += wide || presentation ? 2 : 1;
            count++;
            start = i;
            regional = indic = 0;
            joined = pictograph = emoji = visible = wide = presentation = false;
        }
        last = g;
        regional = g == 12 ? regional + 1 : 0;
        indic = incb == 1 ? 1 : incb == 2 ? indic : incb == 3 && indic != 0 ? 3 : 0;
        joined = g == 17 && pictograph;
        pictograph = pict || g == 3 && pictograph;
        if (!(bits & 1024)) {
            visible = true;
            wide = wide || (bits & 256) != 0;
            presentation = presentation || (bits & 512) != 0;
        }
        if (emoji && (cp == 0xfe0f || cp == 0x20e3)) presentation = true;
        if (cp == 0xfe0e) presentation = false;
        emoji = emoji || (bits & 2048) != 0;
        i += cp > 65535 ? 2 : 1;
    }
    if (index >= 0) {
        if (s.length && count == index) cluster = s.slice(start);
        else failure = 3;
    }
    if (visible) width += wide || presentation ? 2 : 1;
    return measure ? width : count + i32(s.length > 0);
}
function GraphemeCount(s: string): i32 { return scan(s, -1, false); }
function DisplayWidth(s: string): i32 { return scan(s, -1, true); }
function GraphemeAt(s: string, index: i32): string {
    if (index < 0) failure = 3;
    else scan(s, index, false);
    return failure ? "" : cluster;
}
