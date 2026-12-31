"use strict";
// The same module runs in a Node worker_thread and in a browser Web Worker.
const node = typeof require === "function" ? require("node:worker_threads") : null;
const send = value => (node ? node.parentPort : self).postMessage(value);
let spin;
function receive({ module, seed, rounds, probe }) {
    if (module) {
        spin = new WebAssembly.Instance(module).exports.spin;
        send({ ready: true });
    } else if (!probe) {
        send(spin(seed, rounds));
    } else {
        // Thread CPU counters are optional on older Node releases. Elapsed
        // intervals alone cannot prove simultaneous physical CPU execution.
        const cpu = node && process.threadCpuUsage?.();
        const start = performance.timeOrigin + performance.now();
        const result = spin(seed, rounds);
        const end = performance.timeOrigin + performance.now();
        const used = cpu && process.threadCpuUsage(cpu);
        send({ result, thread: node?.threadId ?? null, start, end,
            cpuMs: used ? (used.user + used.system) / 1000 : null });
    }
}
if (node) node.parentPort.on("message", receive);
else self.onmessage = ({ data }) => receive(data);
