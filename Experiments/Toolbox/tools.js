// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

(() => {
    "use strict";
    const byId = id => document.getElementById(id);
    const programs = new Map();

    function unavailable(error) {
        console.error(error);
        byId("tools").inert = true;
        byId("runtime").classList.remove("ready");
        byId("runtime").textContent = "Unavailable";
        byId("fatal").textContent = "Could not run the local tools. " + error.message;
    }

    // The four generated programs own the numeric conversions and range checks.
    // Read named writes, since the single scalar result cannot carry every field.
    async function execute(name, values) {
        const { graph, manifest, evaluate } = programs.get(name);
        const report = await runApp(graph, manifest, evaluate, values);
        if (!report.success) return null;
        const writes = new Map(report.events.filter(e => e.kind === "ok" && e.resource != null)
            .map(e => [e.resource, e.value]));
        const outputs = {};
        for (const key of Object.keys(manifest.outputs)) {
            if (!writes.has(key)) throw new Error("Missing output " + key);
            outputs[key] = writes.get(key);
        }
        return outputs;
    }

    let feedbackTimer;
    async function copy(field) {
        const feedback = byId("feedback");
        try {
            await navigator.clipboard.writeText(field.value);
            feedback.textContent = field.labels[0].textContent + " copied";
        } catch {
            // Some browsers restrict clipboard writes on file URLs.
            field.focus();
            field.select();
            let copied = false;
            try { copied = document.execCommand("copy"); } catch { /* Leave the value selected. */ }
            feedback.textContent = copied ? "Copied" : "Value selected. Use your device’s Copy command.";
        }
        clearTimeout(feedbackTimer);
        feedbackTimer = setTimeout(() => { feedback.textContent = ""; }, 2200);
    }

    function presets(container, values, choose, color = false) {
        for (const value of values) {
            const button = document.createElement("button");
            button.type = "button";
            if (color) {
                button.style.backgroundColor = value;
                button.setAttribute("aria-label", "Use " + value);
            } else button.textContent = value;
            button.value = value;
            button.addEventListener("click", () => choose(value));
            container.append(button);
        }
    }

    // Keep the edited field intact while typing. Each panel has its own revision
    // so a stale asynchronous conversion cannot overwrite a newer edit.
    function bind(fields, prefix, convert, render, presetRow, messages) {
        const error = byId(prefix + "-error");
        let revision = 0;
        let canonical = null;
        async function edit(index, source, keep = false) {
            const current = ++revision;
            canonical = null;
            try {
                const text = source.trim();
                const values = text ? await convert(index, text) : null;
                if (current !== revision) return;
                canonical = values;
                error.textContent = text && !values ? messages[index] : "";
                fields.forEach((field, i) => {
                    if (i !== index || !keep) field.value = values?.[i] ?? "";
                    field.setAttribute("aria-invalid", String(i === index && !!error.textContent));
                    field.nextElementSibling.disabled = !values;
                });
                for (const button of presetRow.children)
                    button.setAttribute("aria-pressed", String(button.value === values?.[0]));
                render(values);
                byId(prefix + "-status").textContent = values
                    ? fields[1 - index].labels[0].textContent + " " + values[1 - index] : "";
            } catch (e) {
                unavailable(e);
            }
        }
        fields.forEach((field, index) => {
            field.addEventListener("input", () => edit(index, field.value, true));
            field.addEventListener("blur", () => {
                if (canonical) field.value = canonical[index];
            });
            field.addEventListener("keydown", event => {
                if (event.key === "Enter" && canonical) field.value = canonical[index];
            });
            field.nextElementSibling.addEventListener("click", () => copy(field));
        });
        return edit;
    }

    async function convertColor(index, text) {
        if (index === 0) {
            if (!/^#?(?:[0-9a-f]{3}|[0-9a-f]{6})$/i.test(text)) return null;
            let hex = text.replace(/^#/, "").toLowerCase();
            if (hex.length === 3) hex = [...hex].map(c => c + c).join("");
            const channels = await execute("rgb-unpack", { packed: parseInt(hex, 16) });
            return channels && ["#" + hex, [channels.red, channels.green, channels.blue].join(", ")];
        }
        const parts = text.split(",").map(v => v.trim());
        if (parts.length !== 3 || parts.some(v => !/^\d{1,3}$/.test(v))) return null;
        const [red, green, blue] = parts.map(Number);
        const color = await execute("rgb-pack", { red, green, blue });
        return color && ["#" + color.packed.toString(16).padStart(6, "0"), [red, green, blue].join(", ")];
    }

    function colors() {
        const picker = byId("picker");
        const palette = byId("palette");
        const edit = bind([byId("hex-input"), byId("rgb-input")], "color", convertColor, values => {
            byId("preview").style.backgroundColor = values?.[0] ?? "";
            if (values) picker.value = values[0];
        }, palette, ["Use 3 or 6 hex digits, such as #0ea5e9.", "Enter three whole numbers from 0 to 255, separated by commas."]);
        const choose = hex => edit(0, hex);
        const initial = "#0ea5e9";
        presets(palette, [initial, "#8b5cf6", "#f968aa", "#fb923c", "#facc15", "#22c783", "#84cc36", "#718497"], choose, true);
        picker.addEventListener("input", () => choose(picker.value));
        byId("color-reset").addEventListener("click", () => choose(initial));
        return choose(initial);
    }

    const letters = "rwxrwxrwx";
    const bits = [];
    async function convertMode(index, text) {
        if (index === 0) {
            if (!/^0?\d{3}$/.test(text)) return null;
            const flags = await execute("permissions-unpack", { mode: Number(text) });
            return flags && [text.slice(-3), bits.map((box, i) => flags[box.name] ? letters[i] : "-").join("")];
        }
        const cleaned = text.replace(/\s/g, "");
        if (!/^[bcdlps-]?(?:[r-][w-][x-]){3}$/.test(cleaned)) return null;
        const symbolic = cleaned.slice(-9);
        const flags = Object.fromEntries(bits.map((box, i) => [box.name, Number(symbolic[i] !== "-")]));
        const result = await execute("permissions-pack", flags);
        return result && [String(result.mode).padStart(3, "0"), symbolic];
    }

    function permissions() {
        const modes = byId("modes");
        const edit = bind([byId("perm-octal"), byId("perm-symbolic")], "perm", convertMode, values => {
            bits.forEach((box, i) => { box.checked = !!values && values[1][i] !== "-"; });
        }, modes, ["Use three digits from 0 to 7, such as 644.", "Use read, write and execute positions, such as rw-r--r--."]);
        const grid = byId("permissions");
        for (const role of ["Owner", "Group", "Others"]) {
            const row = grid.insertRow();
            const heading = document.createElement("th");
            heading.scope = "row";
            heading.textContent = role;
            row.append(heading);
            for (const right of ["Read", "Write", "Execute"]) {
                const label = document.createElement("label");
                const box = document.createElement("input");
                box.type = "checkbox";
                box.name = (role === "Others" ? "other" : role.toLowerCase()) + right;
                box.setAttribute("aria-label", role + " " + right.toLowerCase());
                label.append(box);
                row.insertCell().append(label);
                bits.push(box);
            }
        }
        grid.addEventListener("change", () => edit(1, bits.map((box, i) => box.checked ? letters[i] : "-").join("")));
        const choose = mode => edit(0, mode);
        presets(modes, ["600", "644", "755", "777"], choose);
        byId("permission-reset").addEventListener("click", () => choose("644"));
        return choose("644");
    }

    async function init() {
        const packages = JSON.parse(byId("packages").textContent);
        const names = ["rgb-pack", "rgb-unpack", "permissions-pack", "permissions-unpack"];
        if (!packages || Object.keys(packages).length !== names.length ||
            names.some(name => !Object.hasOwn(packages, name) || !packages[name]))
            throw new TypeError("Expected the four color and permission programs. Rebuild the Toolbox.");
        for (const name of names) {
            const app = packages[name];
            try { programs.set(name, {...app, evaluate: await loadAppWasm(app)}); }
            catch (error) { throw new Error("Cannot load " + name + ". " + error.message); }
        }
        await Promise.all([colors(), permissions()]);
        if (byId("fatal").textContent) return;
        byId("runtime").textContent = "WebAssembly · Offline";
        byId("runtime").classList.add("ready");
        byId("tools").inert = false;
    }
    init().catch(unavailable);
})();
