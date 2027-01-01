// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Browser and Node share exactly the same import-free module contract.
export async function loadProgram(bytes) {
    if (!WebAssembly.validate(bytes)) throw new TypeError("Invalid WebAssembly module");
    const module = await WebAssembly.compile(bytes);
    if (WebAssembly.Module.imports(module).length !== 0)
        throw new TypeError("Playground modules must not import host capabilities");
    const names = WebAssembly.Module.exports(module).map(item => item.name).sort();
    if (names.length !== 2 || names[0] !== "main" || names[1] !== "run")
        throw new TypeError("Expected only main and run exports");
    const {main, run} = (await WebAssembly.instantiate(module)).exports;
    if (typeof main !== "function" || typeof run !== "function" || main.length !== run.length)
        throw new TypeError("Invalid playground entry points");
    const failures = [null, "Overflow", "DivisionByZero", "Bounds", "Contract", "InvalidValue"];
    function evaluate(...args) {
        if (args.length !== run.length || args.some(x => !Number.isInteger(x) || (x | 0) !== x))
            throw new RangeError(`Expected ${run.length} signed 32-bit integer arguments`);
        const pair = run(...args);
        if (!Array.isArray(pair) || pair.length !== 2)
            throw new TypeError("Expected a status and a value");
        const [status, value] = pair;
        if (!Number.isInteger(status) || status < 0 || status >= failures.length ||
            !Number.isInteger(value) || (value | 0) !== value || (status !== 0 && value !== 0))
            throw new TypeError("Invalid playground result");
        return {status, value, error: failures[status]};
    }
    return {arity: run.length, evaluate, main};
}
