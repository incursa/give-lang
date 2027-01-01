// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Load Text/browser.js, PlanBrowser/browser.js and text.js before this script.
// Use a trusted matching Wasm module from PlanWasm. No ambient DOM or I/O.
(() => {
    "use strict";
    const names = ["black", "red", "green", "yellow", "blue", "magenta", "cyan", "white"];
    function attributes(spec, caps) {
        const result = {};
        if (spec === "plain") return result;
        if (!spec.length || spec.length > 64) throw new TypeError("Invalid console style.");
        for (const word of spec.split(" ")) {
            const back = word.startsWith("on-");
            const name = back ? word.slice(3) : word;
            const emphasis = word === "bold" || word === "underline";
            const key = emphasis ? word : back ? "background" : "foreground";
            if (Object.hasOwn(result, key) || !emphasis && !names.includes(name))
                throw new TypeError("Unknown or duplicate console style.");
            result[key] = key === "bold" || key === "underline" ? true : name;
        }
        if (!caps.styled) return {};
        if (!caps.color) {
            delete result.foreground;
            delete result.background;
        }
        return result;
    }

    // Decode on demand, so a malformed suffix cannot poison a preceding line.
    async function* scalars(read) {
        const decoder = new TextDecoder("utf-8", { fatal: true, ignoreBOM: true });
        const bytes = new Uint8Array(4);
        let size = 0, need = 0, cr = false;
        for (;;) {
            const chunk = await read();
            if (chunk === null) break;
            if (!(chunk instanceof Uint8Array) || !chunk.length) throw new TypeError("Expected input bytes or EOF.");
            for (const byte of new Uint8Array(chunk)) {
                if (!size) {
                    const skip = cr && byte === 10;
                    cr = byte === 13;
                    if (skip) continue;
                    if (byte < 128) { yield cr ? 10 : byte; continue; }
                    if (byte < 194 || byte > 244) throw new TypeError("Invalid UTF-8.");
                    need = byte < 224 ? 2 : byte < 240 ? 3 : 4;
                } else if ((byte & 192) !== 128) throw new TypeError("Invalid UTF-8.");
                bytes[size++] = byte;
                if (size === need) {
                    yield decoder.decode(bytes.subarray(0, size)).codePointAt(0);
                    size = 0;
                }
            }
        }
        if (size) throw new TypeError("Truncated UTF-8.");
    }

    function input(read) {
        const iterator = scalars(read);
        let pending;
        const peek = () => pending ??= iterator.next().then(item => item.done ? -1 : item.value);
        const take = () => { const value = peek(); pending = undefined; return value; };
        return {
            HasLine: async () => await peek() !== -1,
            Read: take,
            async ReadLine() {
                let line = "", length = 0;
                for (;;) {
                    const cp = await take();
                    if (cp === -1 && !length) throw new TypeError("Console.ReadLine reached end of input.");
                    if (cp === -1 || cp === 10) return line;
                    length += cp < 128 ? 1 : cp < 2048 ? 2 : cp < 65536 ? 3 : 4;
                    if (length > 1048576) throw new TypeError("Console input line exceeds 1 MiB.");
                    line += String.fromCodePoint(cp);
                }
            }
        };
    }

    // [authority, result, ...inputs]. Reject mismatches even under false guards.
    const contracts = {
        Write: ["output","int","text"], WriteLine: ["output","int","text"],
        WriteStyled: ["output","int","text","text"], WriteLineStyled: ["output","int","text","text"],
        Read: ["input","int"], HasLine: ["input","bool"], ReadLine: ["input","text"],
        SupportsStyle: ["profile","bool"], SupportsColor: ["profile","bool"], IsInteractive: ["profile","bool"],
        GraphemeCount: ["pure","int","text"], DisplayWidth: ["pure","int","text"],
        GraphemeAt: ["pure","text","text","int"]
    };

    async function run(application, wasm, ranges, host, args = []) {
        const app = structuredClone(application);
        if (!["give.entries.v1", "give.entries.v4"].includes(app.schema) ||
            Object.keys(app).some(key => !["schema","exports","bodies"].includes(key)) ||
            app.exports.length !== 1 || app.bodies.length !== 1)
            throw new TypeError("Expected a flat console entry.");
        const name = app.exports[0], body = app.bodies[0];
        if (!name.endsWith(".main") || body.exports.length !== 1 || body.exports[0].name !== name ||
            body.schema !== (app.schema === "give.entries.v1" ? "monad.computation.v1" : "monad.computation.v3"))
            throw new TypeError("Invalid console entry.");
        const { steps, result } = body.exports[0].plan;
        const prefix = "host." + name.slice(0, -5) + ".Console.";
        const type = id => steps[id - 1].activity.type;
        if (type(result) !== "int" || args.length > 1)
            throw new TypeError("Invalid console signature.");
        const caps = { styled: host.styled === true, color: host.color === true, interactive: host.interactive === true };
        const operations = {
            ...giveConsoleText(ranges), ...input(host.read),
            SupportsStyle: () => caps.styled, SupportsColor: () => caps.styled && caps.color,
            IsInteractive: () => caps.interactive
        };
        const providers = Object.create(null);
        for (const {activity: a} of steps) {
            if (!a.name.startsWith("host.")) {
                // The generic preview wraps integer arithmetic. Refuse those
                // slots until it can also execute Give's checked semantics.
                if (!["Parameter","Const","Copy","Flag","Select","Less","Text","Concat","ParseInt","FormatInt","Length"].includes(a.name) ||
                    !["text","int","bool"].includes(a.type))
                    throw new TypeError("Unsupported console operation " + a.name);
                continue;
            }
            const op = a.name.slice(prefix.length);
            if (!a.name.startsWith(prefix) || !Object.hasOwn(contracts, op))
                throw new TypeError("Unknown console capability.");
            const [kind, out, ...inputs] = contracts[op];
            const pure = kind === "pure";
            if (a.type !== out || a.inputs.length !== inputs.length || inputs.some((t,i) => type(a.inputs[i]) !== t) ||
                a.effect !== (pure ? "pure" : "ordered") || a.resource !== (pure ? null : "stdout") ||
                Object.hasOwn(a, "groups")) throw new TypeError("Invalid console contract.");
            if (kind === "input" && (args.length || typeof host.read !== "function") ||
                kind === "output" && typeof host.write !== "function")
                throw new TypeError("Missing or conflicting console streams.");
            providers[a.name.slice(5)] = kind === "output" ? async (text, style) => {
                if (style !== undefined && /[\x00-\x1f\x7f-\x9f]/.test(text))
                    throw new TypeError("Styled text cannot contain controls.");
                await host.write(text + (op.startsWith("WriteLine") ? "\n" : ""), attributes(style ?? "plain", caps));
                return 0;
            } : operations[op];
        }
        const report = await runPlan(body, wasm, name, args, providers);
        if (report.success && (report.result < 0 || report.result > 125))
            throw new RangeError("Invalid console status.");
        return report;
    }

    // Each write produces an isolated text span. Never interpret output as HTML.
    const palette = {
        black: "#131820", red: "#e05a55", green: "#40b988", yellow: "#e4aa48",
        blue: "#5a91ea", magenta: "#c881ea", cyan: "#36b9d4", white: "#f5f5f5"
    };
    function browser(element, read, {color = true, interactive = false} = {}) {
        return { styled: true, color, interactive, read, write(text, style) {
            const span = element.ownerDocument.createElement("span");
            if (style.bold) span.style.fontWeight = "bold";
            if (style.underline) span.style.textDecoration = "underline";
            if (style.foreground) span.style.color = palette[style.foreground];
            if (style.background) span.style.backgroundColor = palette[style.background];
            span.textContent = text;
            element.appendChild(span);
        }};
    }
    globalThis.GiveConsole = Object.freeze({ run, browser });
})();
