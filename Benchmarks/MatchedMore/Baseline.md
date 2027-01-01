# Baseline on b5eb9f9

The independent workflow and sequential chain both used the [generic async frame](evidence/b5eb9f9.inspect.json). A sequence of three dependent reads and a sum of two independently admitted reads each have four graph nodes. The synchronous label pipeline used a nine-node getter frame. Input SHA-256, generated binary pins, 96 preflights and all 64 fresh timing launches are in [the raw bundle](evidence/b5eb9f9.json.gz).

Apple M4 Pro, macOS 27.2.1, .NET SDK 10.0.302, runtime 10.0.16, one visible processor. Each ratio is the median of the Give/C# ratios from repeats A and B. Times and bytes are the medians of the corresponding two arm medians. Async units are per request. The label table uses whole traversals, sharing the same snapshot, Unicode and sorting primitives.

| Async case | JIT ratio | JIT ns Give / C# | JIT bytes Give / C# | AOT ratio | AOT ns Give / C# | AOT bytes Give / C# |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Directory cached | 9.13 | 337 / 37 | 1,664 / 72 | 9.85 | 324 / 33 | 1,600 / 72 |
| Directory fresh | 6.59 | 351 / 53 | 1,880 / 288 | 5.77 | 317 / 55 | 1,816 / 288 |
| Directory held | 8.08 | 1,357 / 169 | 2,464 / 232 | 10.93 | 993 / 91 | 2,400 / 232 |
| Balance cached | 8.82 | 258 / 29 | 1,536 / 72 | 9.31 | 268 / 29 | 1,472 / 72 |
| Balance fresh | 6.48 | 257 / 40 | 1,680 / 216 | 7.27 | 285 / 39 | 1,616 / 216 |
| Balance held | 5.90 | 1,363 / 231 | 2,496 / 312 | 8.10 | 983 / 122 | 2,432 / 312 |

| Labels | JIT ratio | JIT µs Give / C# | AOT ratio | AOT µs Give / C# |
| --- | ---: | ---: | ---: | ---: |
| 16 distinct labels | 0.973 | 467 / 481 | 0.986 | 488 / 495 |
| 4,096 distinct labels | 1.018 | 1,194 / 1,173 | 0.984 | 1,120 / 1,138 |

**Spread matters.** All sixteen rows had at least one arm whose range exceeded 10% of its median. Four rows had a ratio shift over 10% relative to A. These were both fresh Directory deployments, held Directory JIT and unique Labels JIT. Both repeats of every async row exceeded 2×. All label repeats were below 1.10. Label allocations matched within each deployment. Small absolute timing differences are weak evidence.

## Allocation evidence

Fresh tasks add 216 bytes to both Directory arms and 144 bytes to both Balance arms compared with cached results. Each difference is consistent with 72 bytes per completed provider task. Caching leaves an extra 1,592 JIT bytes or 1,528 AOT bytes in Give for Directory, and 1,464 JIT or 1,400 AOT bytes for Balance. The cost of an incomplete first task relative to cached tasks is 800 bytes in Give and 160 in C# for Directory, 960 and 240 respectively for Balance. Those differences include caller release work, continuations and any runtime allocation counted by the process counter.

The baseline emits an object argument array and invokes the shared AsyncFrame. Its invocation holds per-slot state, creating a closure, delegate and lazy task on first demand. Both imports and arithmetic can produce object-valued tasks. The direct C# chain awaits each input in turn. The balance control starts both reads before joining when required. Callback ordering and exact replies agree, including the fault probes. The timing and allocation evidence points to per-call representation and continuation handling as investigation priorities. It does not apportion elapsed time to particular objects. A type-level allocation profile and an equivalent handwritten frame binding would distinguish these costs.
