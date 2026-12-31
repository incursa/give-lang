# Order tasks with prerequisites

Import `Give.Dependencies` from [Dependencies.gv](../../examples/collections/Dependencies.gv).
Build a graph in two steps. First add each task, keeping its zero-based
insertion number. Then connect tasks by number. This lets a task depend on
a later one. A task can be any supported element type, including a record
containing an array. Equal payloads still represent separate tasks.

```give
var jobs = NewDependencies<int>();
jobs = AddTask(jobs, 10);
jobs = AddTask(jobs, 20);
jobs = AddTask(jobs, 30);
jobs = AddTask(jobs, 40);
var linked = Needs(Needs(jobs, 0, 2), 3, 1);
var order = OrderTasks(linked);
```

Here task 0 needs 2, and 3 needs 1. Scan the original order, taking any
task whose prerequisites are already complete. The first scan takes
1, 2 and 3. A second scan takes 0. The original `jobs` still has no links.

| Operation | Result for this example |
| --- | --- |
| `TaskCount(linked)` | 4 |
| `TaskAt(linked, 0)` | 10 |
| `ScheduledId(order, 0)` | 1 |
| `ScheduledTask(order, 0)` | 20 |
| `TaskPosition(order, 0)` | 3 |
| `BlockedCount(order)` | 0 |
| `LastBlocked(order)` | -1 |

## Handle incomplete orders

Check `BlockedCount` before using an order. Adding `Needs(linked, 2, 0)`
creates a cycle. Both 0 and 2 are blocked. If 3 also needs 0, then 3 is
blocked as well. `IsBlocked(order, id)` identifies every unfinished task.
`LastBlocked` gives the highest blocked insertion number. It can identify
a dependent outside the cycle. An empty graph has no blocked tasks.

* A repeated link is allowed. A self-link blocks the task.
* Both ends of a link must already exist. `Needs` rejects an invalid
  number with `Contract`.
* `ScheduledId`, `ScheduledTask` and `TaskPosition` require a complete
  order. Even an independent task in a blocked graph gets `Contract`.
* An out-of-range read from a complete order, `TaskAt` or `IsBlocked`
  fails with `Bounds`.

## How ordering works

The library stores a list of waiting tasks for each prerequisite. It
starts a queue with all tasks that have no prerequisites. Releasing a
task visits its outgoing links once. A dependent with an earlier insertion
number has missed its turn for this scan and needs the next one. A later
dependent can run in this scan. Take the maximum scan number required by
all prerequisites, then group the tasks by scan in insertion order.
This keeps the result independent of link order and queue order.

The number of loop visits grows with tasks plus links. That count doesn't
measure the cost of copying or sharing immutable arrays on a specific target.

## Try both callers

[Assembly.gv](Assembly.gv) dispatches a batch of manufacturing jobs. Each
job contains its part number and prerequisite job numbers. The result lists
parts in dispatch order and each job's slot in the batch. For a blocked
batch, it returns the waiting job numbers and leaves both output lists empty.

[CallOrder.gv](CallOrder.gv) uses the [parser rows](LocalReferences.gv)
and token stream to schedule a closed set of simple Give functions.
It indexes declarations before following calls, skips record constructors
and reports the last blocked declaration's name token on a cycle. A successful
result pairs a sequence of name tokens with a mapping from declaration
number to function slot. This example expects direct calls to declared
names in a single unit. It doesn't bind imports, resolve overloads, check
types or emit code.

From the repository root with the Release dependencies built, run

```sh
dotnet build Experiments/DictionaryExamples -c Release -m:1 -nr:false --no-restore
dotnet Experiments/DictionaryExamples/bin/Release/net10.0/DictionaryExamples.dll --filter dependencies
dotnet Experiments/DictionaryExamples/bin/Release/net10.0/DictionaryExamples.dll --filter calls
```

[DependencyChecks.cs](DependencyChecks.cs) compares the Give order with
repeated scans of every directed graph on three jobs and larger shuffled
batches. It also checks the exact loop budget for a reverse chain and one
visit less on checked, prepared and generated CIL paths.
[CallOrderChecks.cs](CallOrderChecks.cs) reads the frontend's output for
each source and checks both source libraries and pinned modules.

## Compare a browser compiler

The Give caller and the [browser check](BrowserCalls.mjs) share
[five inputs](BrowserCalls.json). They cover forward and repeated calls,
independent declarations, a cycle with a blocked caller and an unused
self-recursive function. Each declaration starts with `int` and a name.
The Give checks use token numbers. The browser checks locate the same
blocked declaration directly in the source.

With the [trusted compiler artifacts](IdSets.md#compile-with-an-offline-browser-compiler)
available, run

```sh
node Experiments/DictionaryExamples/BrowserCalls.mjs ./compiler-output
```

For an import-free compiler build, add `--standalone` after the directory.

For each complete input, the check compiles both the original and the
expected declaration order. Their WebAssembly bytes must match. Swapping
two independent functions in the control must change the bytes and keep
the result. A cycle must return an empty image and the name position of
the last blocked function. The check reuses one compiler instance across
successes and refusals. This compares the observable ordering without
changing the compiler's own scheduling code.
