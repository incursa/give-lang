// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

"use strict";
const fs = require("node:fs");
const path = require("node:path");

const programs = {};
for (const name of ["stock", "dialogue", "checks", "words"]) {
    const stem = path.join(__dirname, "../../tmp/plan-browser", name);
    programs[name] = {
        document: JSON.parse(fs.readFileSync(stem + ".json", "utf8")),
        bytes: Array.from(fs.readFileSync(stem + ".wasm"))
    };
}
const scripts = ["../Text/browser.js", "./browser.js", "./cases.js"];

// Exercise the v1 preview with the same template and inline host used by the packager.
async function checkPreview(page) {
    const read = file => fs.readFileSync(path.resolve(__dirname, file), "utf8");
    const html = read("../Preview/Dialogue.html")
        .replace("__TEXT__", () => read("../Text/browser.js"))
        .replace("__HOST__", () => read("./browser.js"))
        .replace("__PLAN__", () => JSON.stringify(programs.dialogue.document).replaceAll("<", "\\u003c"))
        .replace("__WASM__", Buffer.from(programs.dialogue.bytes).toString("base64"))
        .replace("__SOURCE__", () => read("../Dialogue/Rules/Conversation.msf").replaceAll("&", "&amp;").replaceAll("<", "&lt;"));
    page.setDefaultTimeout(10000);
    await page.setContent(html);
    const input = page.getByLabel("Your answer");
    for (const answer of ["Ada", "Oslo"]) {
        await input.fill(answer);
        await input.press("Enter");
    }
    await page.getByText("Hello, Ada from Oslo", { exact: true }).waitFor();
    console.log("Chromium: offline Dialogue preview passed");
}

async function main() {
    for (const script of scripts) require(script);
    console.log("Node:", await checkPlans(programs));
    if (process.argv.includes("--browser")) {
        const { chromium } = require("playwright");
        const browser = await chromium.launch({ executablePath: process.env.CHROMIUM });
        try {
            const page = await browser.newPage({ offline: true });
            for (const script of scripts) await page.addScriptTag({ path: path.resolve(__dirname, script) });
            console.log("Chromium:", await page.evaluate(data => globalThis.checkPlans(data), programs));
            await checkPreview(await browser.newPage({ offline: true }));
        } finally {
            await browser.close();
        }
    }
}

main().catch(error => { console.error(error); process.exitCode = 1; });
