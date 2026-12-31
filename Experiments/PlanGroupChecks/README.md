# Grouped plan checks

Run `node Experiments/PlanGroupChecks/check.cjs` from the repository root with the .NET 10 SDK and a current Node release. No npm packages are required. The test builds Library and PlanWasm, compiles [Groups.msf](Groups.msf) through its [manifest](Groups.msproj.json) and runs the resulting v2 plan and Wasm in the JavaScript host. A temporary directory under `tmp/` holds the generated pair during the test.

* **Join** starts independent left and right callbacks. A compound operation waits for both in either completion order. The next compound operation has one distinct predecessor. The returned integer tests Wasm addition across the signed boundary.
* **Concurrent invocations** share a receiver by reusing its `ResourceScope`. A busy group delays conflicting calls through async settlement. Disjoint calls and separate receivers can progress. A queued compound request keeps priority over a later conflicting request.
* **Guarded** checks both branch outcomes. A failed left predecessor prevents even the guard probe and blocks the right successor through the compound step. A fresh invocation can reuse the same receiver after failure.
* **Binding** accepts reversed group order while retaining the declared order on events. A missing group, split identity, aliased receiver, missing Wasm function or incomplete predecessor list must fail before provider entry.

Promise gates hold callbacks open. Event-loop turns let queued work advance before assertions. A watchdog catches stalls. These are controlled schedules in one Node process. They do not establish ordering between processes or guarantee fairness for every possible workload.
