// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
const fs = require("node:fs");
const path = require("node:path");
const { execFileSync } = require("node:child_process");
const output = path.resolve(process.argv[2]);
const source = path.join(__dirname, "../ConsoleChecks");
const read = file => fs.readFileSync(path.join(__dirname, file), "utf8");
fs.mkdirSync(output, {recursive:true});
function tool(project, name, ...args) {
    return execFileSync("dotnet", [path.join(__dirname, "..", project, "bin/Release/net10.0", name + ".dll"), ...args],
        {encoding:"utf8"});
}
// Exercise the actual .NET prompt and failure streams under a terminal.
fs.writeFileSync(path.join(output, "Prompt.json"),
    tool("Library", "Monad.Library", "project-plan", path.join(source, "Prompt.gv")));
for (const name of ["Welcome", "Details", "Legacy", "Measure"]) {
    const json = name === "Legacy" ? read("../ConsoleChecks/Legacy.json") :
        tool("Library", "Monad.Library", "project-plan", path.join(source, name + ".gv"));
    const app = JSON.parse(json);
    const stem = path.join(output, name);
    fs.writeFileSync(stem + ".json", json);
    fs.writeFileSync(stem + ".body.json", JSON.stringify(app.bodies[0]));
    tool("PlanWasm", "Monad.PlanWasm", "build", stem + ".body.json", stem + ".wasm");
    if (name !== "Welcome") continue;
    const bundle = {
        app, ranges: JSON.parse(read("unicode17.json")),
        wasm: fs.readFileSync(stem + ".wasm").toString("base64"),
        source: read("../ConsoleChecks/Welcome.gv")
    };
    const js = ["../Text/browser.js", "../PlanBrowser/browser.js", "text.js", "console.js"]
        .map(file => read(file)).join("\n");
    const page = read("demo.html").replace("/* HOST */", () => js)
        .replace("/* DATA */", () => JSON.stringify(bundle).replaceAll("<", "\\u003c"));
    fs.writeFileSync(stem + ".html", page + "\n<!-- " + read("Unicode-LICENSE.txt") + " -->\n");
}
