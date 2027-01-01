// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Packaging inputs only. These files never enter the compiler or the program it emits.
import {lstatSync, readFileSync, writeFileSync} from "node:fs";
import {join} from "node:path";

export const compilerNotices = new Map();
for (const source of ["../../LICENSE", "../../NOTICE", "../ConsolePortable/Unicode-LICENSE.txt"]) {
    const bytes = readFileSync(new URL(source, import.meta.url));
    if (!bytes.toString("utf8").trim()) throw new Error("Empty compiler notice: " + source);
    compilerNotices.set(source.split("/").at(-1), bytes);
}

export function writeCompilerNotices(directory) {
    for (const [name, bytes] of compilerNotices)
        writeFileSync(join(directory, name), bytes, {flag: "wx"});
}

export function checkCompilerNotices(directory) {
    for (const [name, bytes] of compilerNotices) {
        const file = join(directory, name);
        if (!lstatSync(file, {throwIfNoEntry: false})?.isFile() || !readFileSync(file).equals(bytes))
            throw new Error("Missing or changed compiler notice: " + name);
    }
}
