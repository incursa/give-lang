// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import {existsSync} from "node:fs";

// In a standalone demo the published Wasm directory is next to the scripts.
// In a checkout use the same files that the compiler embeds.
const published = new URL("wasm/host.mjs", import.meta.url);
export const host = existsSync(published) ? published : new URL("../Runtime/Duplex/host.mjs", import.meta.url);
