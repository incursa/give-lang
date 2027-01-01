// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// This function runs unchanged in Node and inside each offline worker.
// The only test data the compiler sees is original source text.
export function observe(compile, trials) {
    function execute({bytes, offset}, {name, source, inputs}) {
        if (!bytes.length) {
            if (!Number.isInteger(offset) || offset < 0 || offset > source.length)
                throw new Error(name + ' invalid refusal offset ' + offset);
            return {name, offset};
        }
        if (offset !== -1 || !WebAssembly.validate(bytes)) throw new Error(name + ' invalid program');
        const module = new WebAssembly.Module(bytes);
        const exports = WebAssembly.Module.exports(module);
        if (WebAssembly.Module.imports(module).length || exports.length !== 2 ||
            !exports.every(e => e.kind === 'function' && ['run', 'main'].includes(e.name)))
            throw new Error(name + ' unexpected imports or exports');
        const {run, main} = new WebAssembly.Instance(module).exports;
        const results = inputs.map(args => {
            if (run.length !== args.length || main.length !== args.length)
                throw new Error(name + ' unexpected arity');
            const result = run(...args);
            if (!Array.isArray(result) || result.length !== 2 || !result.every(Number.isInteger))
                throw new Error(name + ' invalid run result');
            const [status, value] = result;
            if (status === 0) {
                if (main(...args) !== value) throw new Error(name + ' main and run disagree');
            } else {
                if (value !== 0) throw new Error(name + ' nonzero payload on fault');
                try {
                    main(...args);
                    throw new Error(name + ' missing trap');
                } catch (error) {
                    if (!(error instanceof WebAssembly.RuntimeError)) throw error;
                }
            }
            return result;
        });
        let binary = '';
        for (const byte of bytes) binary += String.fromCharCode(byte);
        return {name, offset, results, image: btoa(binary)};
    }

    const rows = [];
    let saved;
    for (const trial of trials) {
        try {
            const reply = compile(trial.source);
            const row = execute(reply, trial);
            rows.push(row);
            if (!saved && row.image) saved = {trial, reply, row};
        } catch (error) {
            throw new Error(trial.name + ' ' + String(error) + '\n' + error.stack);
        }
    }
    if (saved) {
        const {trial, reply, row} = saved;
        for (const again of [reply, compile(trial.source)]) {
            if (JSON.stringify(execute(again, trial)) !== JSON.stringify(row))
                throw new Error('Stale output after edits for ' + trial.name);
        }
    }
    return rows;
}
