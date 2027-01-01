// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Structural types for consumers of the browser ES module.
type Program = {url: string; source: string};
type Result = {output: string; diagnostics: string[]};
type Executable = (input: bigint) => Promise<Result>;

export interface CompilerRefusal extends SyntaxError {
    matches(source: string): boolean;
    locationFor(source: string): Readonly<{offset: number; line: number; column: number}> | null;
    diagnosticFor(source: string): Readonly<{code: string; message: string; end: number}> | null;
}

export declare class BrowserCompiler {
    readonly mode: "self-hosted-compiler-wasm";
    constructor(options?: {start?: () => Worker; timeoutMs?: number});
    compile(program: Program): Promise<Executable>;
    dispose(): void;
}

declare const backend: BrowserCompiler;
export default backend;
