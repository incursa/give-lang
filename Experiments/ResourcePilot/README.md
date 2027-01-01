# One pair of cursors, three methods

From the repository root with the .NET 10 SDK, run

```sh
dotnet run -c Release --project Experiments/ResourcePilot
```

From this directory, the equivalent command is `dotnet run -c Release`. MSBuild compiles [Cursors.msf](Rules/Cursors.msf) into CursorRules.dll. [Program.cs](Program.cs) calls the generated methods directly. The first call prints `left=4 right=8`. After a second call moves just the left cursor, a separate inspection returns `left=7 right=8`. The command then exercises the same library with controlled providers.

## What the program says

```csharp
text AdvanceBoth(int dx, int dy, text leftLabel, text rightLabel)
{
    var movedLeft = AdvanceLeft(dx);
    var movedRight = AdvanceRight(dy);
    var view = Snapshot(leftLabel, rightLabel);
    return view;
}
```

Snapshot takes two labels. Neither is the result of a move. The [manifest](Rules/Cursors.msproj.json) still gives the snapshot a reason to wait. All three operations are ordered on the same logical resource, `pair`, with these groups.

| Method | Groups used | Implication |
| --- | --- | --- |
| AdvanceLeft | left | Can overlap AdvanceRight |
| AdvanceRight | right | Can overlap AdvanceLeft |
| Snapshot | left, right | Waits for both prior moves and holds both groups while reading |

The two updates remain required even though no expression uses their return values. The compiler records ordering inside the export. The runtime uses the physical instance supplied by the host to coordinate calls from different invocations.

To inspect the plan from the repository root, run

```sh
dotnet run -c Release --project Experiments/Library -- plan Experiments/ResourcePilot/Rules/Cursors.msproj.json
```

In AdvanceBoth, steps 5 and 6 are the two advances. Each has an empty `predecessors` array. Step 7 has value inputs `[3, 4]` (the labels) and ordering predecessors `[5, 6]` (the moves). That distinction is why no artificial argument needs to carry the result of a move.

## How C# supplies the instance

[CursorPair](CursorPair.cs) owns a private ResourceScope for its two positions. Its properties return typed method bindings. For example, `scope.Bind<int, int>(["left"], AdvanceLeftAsync)` ties the method to the scope and its group. Fetching the property again produces a fresh binding to the same state. A second CursorPair owns a separate scope and can advance its own left cursor at the same time.

The export validates the bindings on entry. Supplying left and right from different pairs fails, as does supplying a right-only method for a left-only parameter. A disabled branch still needs a valid binding. The provider must accurately declare the state its methods touch, use the same scope for every route to that state, and keep its task pending until access finishes.

## Checks and limits

[Checks.cs](Checks.cs) pauses callbacks after admission and awaits specific entries before allowing them to finish. A 15-second timeout catches stalls. The checks do not infer order from elapsed time.

- Both moves enter before either can finish. A zero-distance move from another invocation observes the first position while the other cursor is still held. Both completion orders are tested.
- A second call on a held group waits. A disjoint call and a separate instance using the same group name proceed.
- A queued snapshot cannot be overtaken by a later conflicting update. Once admitted, it holds both groups together.
- A failed move prevents the dependent snapshot. The successful sibling remains visible. Canceling a queued snapshot lets the right cursor proceed while the left owner is still working.
- Mixed scopes and incorrect groups fail before any method body, including a call in a dormant branch.

Exclusion covers one callback at a time. Another invocation can change a released position before the snapshot runs. The whole export has no transaction or rollback guarantee. The scope coordinates cooperating code in one process. Separate processes and unsynchronized access to the same underlying object are outside this example.
