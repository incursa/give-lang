// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

(() => {
    "use strict";
    const byId = id => document.getElementById(id);
    const program = byId("program");
    const input = byId("input");
    const output = byId("output");
    const dialog = document.querySelector("dialog");
    const packages = JSON.parse(byId("packages").textContent);
    const cities = "  Tokyo\nKyoto\nOsaka\n  Kyoto\n\n東京\n  Café";
    const ordinal = "Sorting is case-sensitive and follows UTF-16 order.";
    const hex = "Use two hexadecimal digits per byte, without spaces or a prefix.";
    const base64 = "Use standard Base64 with required padding and no spaces or line breaks.";
    const utf8 = "Text is encoded as UTF-8. Edits in the text box use LF line endings.";
    const presets = {
        sort: {
            description: "Trim lines, remove blanks and duplicates, then sort.",
            hint: ordinal, sample: cities
        },
        clean: {
            description: "Trim each line and remove empty lines.",
            hint: "Keeps duplicates and interior spaces. Trimming also removes a leading byte order mark.",
            sample: cities
        },
        unique: {
            description: "Trim lines, remove blanks and keep the first copy of each line.",
            hint: "Matching is exact and case-sensitive. The original order is preserved.",
            sample: cities
        },
        "sort-all": {
            description: "Trim lines, remove blanks and sort, keeping duplicates.",
            hint: ordinal, sample: cities
        },
        reverse: {
            description: "Reverse the order of the lines.",
            hint: "Blank lines and spaces are preserved. A final line break becomes a leading blank line.",
            sample: "First\n\nSecond\nThird"
        },
        hex: {
            description: "Encode text as lowercase hexadecimal.",
            hint: utf8, sample: "Hello 🌍", inverse: "unhex"
        },
        unhex: {
            description: "Decode hexadecimal bytes as UTF-8 text.",
            hint: hex, sample: "48656c6c6f20f09f8c8d", inverse: "hex"
        },
        base64: {
            description: "Encode UTF-8 text as standard Base64.",
            hint: utf8, sample: "Hello 🌍", inverse: "unbase64"
        },
        unbase64: {
            description: "Decode standard Base64 as UTF-8 text.",
            hint: base64, sample: "SGVsbG8g8J+MjQ==", inverse: "base64"
        },
        "hex-to-base64": {
            description: "Convert raw bytes from hexadecimal to Base64.",
            hint: hex, sample: "00ff80", inverse: "base64-to-hex"
        },
        "base64-to-hex": {
            description: "Convert raw bytes from Base64 to hexadecimal.",
            hint: base64, sample: "AP+A", inverse: "hex-to-base64"
        }
    };

    function count(text) {
        const lines = text ? 1 + (text.match(/\r\n?|\n/g) || []).length : 0;
        const bytes = new TextEncoder().encode(text).length;
        return lines + (lines === 1 ? " line" : " lines") + " · " + bytes + (bytes === 1 ? " byte" : " bytes");
    }

    // A textarea converts CR and CRLF to LF. Keep the exact values for copying
    // and for passing results straight to another program until the user edits.
    let rawInput = "";
    let rawOutput = "";
    let timer;
    function run() {
        const name = program.value;
        const preset = presets[name];
        byId("description").textContent = preset.description;
        byId("operation").setAttribute("href", preset.inverse ? "#code" : "#sort");
        byId("hint").textContent = preset.hint;
        byId("feedback").textContent = "";
        byId("clear").disabled = !rawInput;
        byId("input-count").textContent = rawInput.length > 1048576 ? "Input too long" : count(rawInput);

        let error = "";
        try {
            const bytes = Uint8Array.from(atob(packages[name].wasm), c => c.charCodeAt(0));
            rawOutput = globalThis.runText(bytes, rawInput);
        } catch (err) {
            rawOutput = "";
            error = err.message;
        }
        byId("error").textContent = error;
        input.setAttribute("aria-invalid", String(Boolean(error)));
        output.value = rawOutput;
        byId("output-count").textContent = error ? "No result" : count(rawOutput);
        byId("copy-output").disabled = byId("reuse").disabled = !rawOutput;
        byId("reuse").title = preset.inverse ? "Use output and switch to the reverse conversion" : "Replace input with output";
        if (rawOutput.includes("\r") || rawInput.includes("\r"))
            byId("hint").textContent += " The display uses LF. Use as input keeps the original line endings.";
    }

    function replace(text) {
        input.value = rawInput = text;
        run();
        input.focus({ preventScroll: true });
        input.setSelectionRange(0, 0);
        input.scrollTop = 0;
    }

    async function copy(source) {
        const feedback = byId(source ? "source-feedback" : "feedback");
        clearTimeout(timer);
        try {
            await navigator.clipboard.writeText(source ? byId("source").value : rawOutput);
            feedback.textContent = source ? "Source copied" : "Output copied";
        } catch {
            const field = source ? byId("source") : output;
            field.focus();
            field.select();
            feedback.textContent = "Clipboard unavailable. Use your device’s Copy command to copy the selection.";
        }
        timer = setTimeout(() => { feedback.textContent = ""; }, 4000);
    }

    program.addEventListener("change", run);
    input.addEventListener("input", () => { rawInput = input.value; run(); });
    byId("load").onclick = () => replace(presets[program.value].sample);
    byId("clear").onclick = () => replace("");
    byId("reuse").onclick = () => {
        const inverse = presets[program.value].inverse;
        if (inverse) program.value = inverse;
        replace(rawOutput);
    };
    byId("copy-output").onclick = () => copy(false);
    byId("copy-source").onclick = () => copy(true);
    byId("view").onclick = () => {
        const { source, operations } = packages[program.value];
        byId("filename").textContent = program.value + ".msf";
        byId("source").value = source;
        byId("source").rows = source.split("\n").length;
        byId("steps").textContent = operations.join(" → ");
        byId("source-feedback").textContent = byId("feedback").textContent = "";
        dialog.showModal();
    };
    byId("close").onclick = () => dialog.close();
    byId("view").disabled = false;

    replace(presets[program.value].sample);
    const runtime = byId("runtime");
    if (byId("error").textContent) {
        runtime.textContent = "Runtime unavailable";
        byId("fatal").textContent = "Could not start Text Lab. Enable WebAssembly or try a newer browser.";
    } else {
        byId("lab").inert = false;
        runtime.textContent = "WebAssembly · Offline";
        runtime.className = "ready";
    }
})();
