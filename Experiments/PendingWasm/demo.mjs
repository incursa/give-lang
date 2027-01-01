// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Supply the same loopback price service to each independently built target.
import {spawn} from "node:child_process";
import {once} from "node:events";
import {existsSync} from "node:fs";
import {resolve} from "node:path";
import {fileURLToPath} from "node:url";
import {serve} from "./serve.mjs";

const [target, folder = "."] = process.argv.slice(2);
if (!["cil", "aot", "wasm"].includes(target)) throw Error("Expected cil, aot or wasm and an optional build directory");
const image = resolve(folder, existsSync(resolve(folder, "wasm")) ? "wasm/GiveProgram.wasm" : "Calculator.wasm");
const {origin, server} = await serve(image);
try {
    const grant = ["--get", "price", origin + "/price"];
    const [command, ...args] = {
        cil: ["dotnet", resolve(folder, "cil/GiveProgram.dll"), ...grant],
        aot: [resolve(folder, "aot", process.platform === "win32" ? "GiveApp.exe" : "GiveApp"), ...grant],
        wasm: [process.execPath, "--single-threaded", fileURLToPath(new URL("desktop.mjs", import.meta.url)), image, origin, "--quiet"]
    }[target];
    console.log("Open " + origin + " in a browser while the terminal waits. Enter the terminal quantity last.");
    const child = spawn(command, args, {stdio:"inherit", windowsHide:!process.stdin.isTTY});
    const [status] = await once(child, "close");
    process.exitCode = status ?? 1;
} finally {
    server.close();
    server.closeAllConnections();
}
