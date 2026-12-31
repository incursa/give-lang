# Proving a container can freeze

This isolated study adds a finite model for user-defined containers whose private storage is writable during construction. The same checker applies to each nominal definition, including a type named `Library.FrozenArray`. It adds no package tags, compiler hooks or CLR trust annotations.

Run from the repository root with .NET 10.

```sh
dotnet build Experiments/FrozenOwnership -c Release -m:2 -nr:false --artifacts-path tmp/ownership
dotnet tmp/ownership/bin/FrozenOwnership/release/FrozenOwnership.dll
```

## What the checker knows

A checked family defines qualified names, element types and complete member bodies. Leaf elements are Give integers. A composite contains other members of the same family. All element chains must terminate, even when a particular instance would be empty. Only length, element read and detached array copy have an execution rule. The checker rejects raw backing getters, later writes, escaping writers, host calls and unknown bodies, including unused members. The body operation **is** the method here. A declaration that arbitrary code behaves like one of these operations would be insufficient.

`Construction.Build` snapshots the instruction list and checks the entire straight-line constructor before executing it. A handle names its defining instruction. `Allocate` creates a fresh owner. `Retain` represents a caller's existing array. Its only permitted use is `Copy`, which creates private storage. `Set` writes a live integer owner. `Move` consumes a complete child into a previously empty matching parent slot. A final `Freeze` consumes the sole remaining owner. Aliases, partial products, reuse, forward edges, cycles and unknown operations fail closed. Integers start at zero.

## Why no writable path survives

1. Initially there are no owned cells. Fresh allocation and explicit copying introduce disjoint storage. The caller can still mutate a retained array, but it cannot become a backing array.
2. A write changes an integer only. Moving a child consumes its one handle. The child must already contain only integers or earlier frozen children. The destination gains an immutable child and the constructor loses the child's write permission. Earlier handles cannot be reused.
3. Final publication consumes the last write permission. By induction on the acyclic element graph, each element read returns an integer or an already frozen child. Copying the outer array is sufficient because no reachable child is mutable. No checked method returns the actual array or writes any reachable cell.

The runtime enforces this even when host code retains several references to one `Draft`. Each write and transfer uses the same per-draft lock. Freeze hands the original array to a private constructor, clears the handle and releases the lock. A stale handle then throws `ObjectDisposedException`. Parent-to-child lock order follows the acyclic nominal graph. A failed shape or completeness check leaves the draft live. A weak table gives the tests an opaque per-array identity to distinguish transfer from copying without exposing the array.

## Evidence and limits

`Program.cs` checks a three-level container, identity at two transfers, mutation of caller and returned arrays, stale writes through methods, closures and host aliases, two competing freezes, rejected definitions and invalid construction histories. It also exercises the exact cell budget and one cell over. The concurrency test accepts either winner and does not exhaust interleavings.

The proof assumes ordinary safe managed execution, complete checked instructions and stable input while copying. Concurrent edits to a retained input can give a mixed snapshot. No array reference remains shared after copying. Reflection, unsafe access and arbitrary external method implementations are outside the model. The static limits are 64 definitions, 32 members per type, 256 constructor instructions, 65,536 cells per array and 1,048,576 allocated cells per checked construction. Individual direct draft calls enforce ownership and per-array bounds only.

Before language integration, lowering would need to establish complete effects across branches, virtual calls, exceptions and closure captures. Other open questions include immutable DAG sharing, recursive types, borrowing across host boundaries, and how to bind a checked family to a frozen type ID. This study changes neither the adjacent record snapshot codec nor its validation rules.
