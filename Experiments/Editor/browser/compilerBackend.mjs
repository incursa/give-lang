// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

import {CompilerRefusal, requireSource, validEvaluation} from './compilerDiagnostics.mjs';

// Use the trusted compiler and its matching program loader. Only the
// submitted text goes to the compiler, even when the URL is unchanged.
export function createCompilerBackend(compileSource, loadProgram) {
    return Object.freeze({
        mode:'self-hosted-compiler-wasm',
        async compile({source}) {
            requireSource(source);

            const reply = await compileSource(source);
            if (!(reply?.bytes instanceof Uint8Array))
                throw new TypeError('The browser compiler returned an invalid response.');
            if (!reply.bytes.length) throw new CompilerRefusal(source, reply.offset);
            if (reply.offset !== -1)
                throw new Error('The browser compiler reported a refusal alongside a program.');

            const program = await loadProgram(reply.bytes);
            if (typeof program?.evaluate !== 'function')
                throw new TypeError('The browser loader returned an invalid program.');
            if (program.arity !== 1)
                throw new Error('The playground requires a main function with one integer input.');
            return input => {
                if (typeof input !== 'bigint' || input < -2147483648n || input > 2147483647n)
                    throw new RangeError('Expected a signed 32-bit integer input.');
                const result = program.evaluate(Number(input));
                if (!validEvaluation(result)) throw new TypeError('Invalid Give execution result.');
                const {value, error} = result;
                return error ? {output:'', diagnostics:[error]} : {output:String(value), diagnostics:[]};
            };
        }
    });
}
