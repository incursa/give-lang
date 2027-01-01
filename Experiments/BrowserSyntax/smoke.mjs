// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import {spawnSync} from "node:child_process";
import {mkdtempSync, readFileSync, writeFileSync} from "node:fs";
import {tmpdir} from "node:os";
import {join} from "node:path";
import {pathToFileURL} from "node:url";

// Exercise the same modules in an offline browser process.
// All inputs are local. No site, server or installed extension is required.
export function smoke(browser, runtime, adapter, standalone, client, images, library) {
    const directory = mkdtempSync(join(tmpdir(), "give-syntax-browser-"));
    const file = join(directory, "check.html");
    const link = path => "data:text/javascript;base64," + readFileSync(path).toString("base64");
    const encoded = Object.fromEntries(Object.entries(images).map(([name, bytes]) => [name, bytes.toString("base64")]));
    const page = `<!doctype html><meta charset="utf-8"><body><script type="module">
import {instantiateBrowserWasm as host} from "${link(runtime)}";
import {createWasmCompiler} from "${link(adapter)}";
import {createStandaloneCompiler} from "${link(standalone)}";
import {loadBrowserSyntax} from "${link(client)}";
document.body.replaceChildren();
try {
    const assets = ${JSON.stringify(encoded)};
    const images = {};
    for (const [name, data] of Object.entries(assets))
        images[name] = Uint8Array.from(atob(data), c => c.charCodeAt(0));
    const build = host(images.generator);
    const expected = new TextDecoder().decode(Uint8Array.from(atob("${Buffer.from(library).toString("base64")}"), c => c.charCodeAt(0)));
    if (build(0).value !== expected || build(2).value !== "" || host(images.problem)(2).value !== "duplicate kind")
        throw new Error("Unexpected schema result");
    const syntax = await loadBrowserSyntax(host, {base: document.baseURI, request(url) {
        const role = url.pathname.split("/").at(-1).split(".")[1].slice("Browser".length).toLowerCase();
        return new Response(images[role], {status: images[role] ? 200 : 404});
    }});
    const hosted = createWasmCompiler(host, images.emit, images.diagnostic);
    const native = createStandaloneCompiler(new WebAssembly.Module(images.image));
    function compile(text) {
        const result = native(text);
        const other = hosted(text);
        if (other.offset !== result.offset || other.bytes.length !== result.bytes.length ||
            other.bytes.some((byte, i) => byte !== result.bytes[i])) throw new Error("Compiler mismatch");
        return result;
    }
    function run(text, expectedValue = 35) {
        const result = compile(text);
        if (result.offset !== -1) throw new Error("Compiler refused source at " + result.offset);
        const program = new WebAssembly.Module(result.bytes);
        if (WebAssembly.Module.imports(program).length) throw new Error("Unexpected program import");
        const [status, value] = new WebAssembly.Instance(program).exports.run(4, 5);
        if (status !== 0 || value !== expectedValue) throw new Error("Unexpected execution result");
    }
    const steps = "x ? + y *";
    const doc = syntax.preview(steps);
    const fault = compile(doc.text);
    if (fault.bytes.length !== 0 || fault.offset !== doc.text.indexOf("*/)") + 2)
        throw new Error("Unexpected missing operand offset " + fault.offset);
    const row = syntax.locate(steps, doc.text, fault.offset);
    if (!doc.events[row].token.missing) throw new Error("Expected missing token");
    const {start, end} = syntax.range(doc, row);
    if (syntax.offsetAt(doc, start.line, start.column) !== fault.offset ||
        start.line !== end.line || start.column !== end.column) throw new Error("Unexpected insertion point");
    const fixed = syntax.edit(steps, doc.text, fault.offset, "3");
    run(fixed.text);
    run(syntax.source("x 3 + y *"));
    const pair = "? group ? group +";
    const first = syntax.preview(pair);
    const one = syntax.edit(pair, first, compile(first.text).offset, "12", false);
    const next = compile(one.text).offset;
    if (!one.events[syntax.locate(pair, one, next)].token.missing)
        throw new Error("Expected a second missing token after the edit");
    run(syntax.edit(pair, one, next, "30").text, 42);
    const nested = "x y total y pair wrap unwrap left";
    const original = syntax.preview(nested);
    run(original.text, 15);
    const stride = original.text.indexOf("1, acc");
    const stuck = syntax.edit(nested, original, stride, "0");
    const at = compile(stuck.text).offset;
    const call = syntax.locate(nested, stuck, at);
    if (at !== stuck.text.indexOf("Total(n -") || stuck.events[call].token.text !== "Total")
        throw new Error("Unexpected recursive call location");
    run(syntax.edit(nested, stuck, stride, "2").text, 11);
    const generic = "x int box int boxType id value";
    const box = syntax.preview(generic);
    run(syntax.source(generic), 4);
    const field = box.text.indexOf(".value") + 1;
    const wrong = syntax.edit(generic, box, field, "missing");
    const issue = compile(wrong.text);
    if (issue.bytes.length !== 0 || issue.offset !== field || issue.diagnostic.code !== "GB203" ||
        issue.diagnostic.end !== field + "missing".length) throw new Error("Unexpected generic field diagnostic");
    const repaired = syntax.edit(generic, wrong, issue.offset, "value");
    if (repaired.text !== box.text) throw new Error("Generic field repair changed the document");
    run(repaired.text, 4);
    run(syntax.source("int empty x append 0 y replace 0 at"), 5);
    run(syntax.source("x y int box int int boxType duo second value"), 5);
    const explicit = "x type? id";
    const broken = syntax.preview(explicit);
    const type = compile(broken.text).offset;
    if (!broken.events[syntax.locate(explicit, broken, type)].token.missing)
        throw new Error("Missing type not located");
    run(syntax.edit(explicit, broken, type, "int").text, 4);
    document.body.textContent = "PASS Give browser source, diagnostic, repair and execution";
} catch (error) {
    document.body.textContent = String(error);
}
</script></body>`;
    writeFileSync(file, page, {flag: "wx"});
    const result = spawnSync(browser, ["--headless", "--disable-gpu", "--disable-background-networking",
        "--no-first-run", "--user-data-dir=" + join(directory, "profile"), "--dump-dom", pathToFileURL(file).href],
        {encoding: "utf8", windowsHide: true, timeout: 240000, maxBuffer: Buffer.byteLength(page) + 65536});
    if (result.error) throw result.error;
    if (result.status !== 0 || !result.stdout.includes("<body>PASS Give browser source, diagnostic, repair and execution</body>"))
        throw new Error("Browser check failed in " + directory + "\n" + result.stdout.slice(0, 200) +
            "\n" + result.stderr.slice(-400));
    console.log("PASS offline browser generation, diagnostic, repair and execution in " + directory);
}
