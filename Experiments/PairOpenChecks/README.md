# Checking generic helpers before specialization

Run from the repository root with .NET 10.

~~~sh
dotnet run -c Release --project Experiments/PairOpenChecks
~~~

[The open declaration checks](Program.cs) pass ordinary source through the public module writer and reader. They cover early return, break, accumulator updates, array operations, mismatched fields and dormant ill-typed branches. The names of a record’s two type variables can differ from those of a helper. Changing which variable uses equality moves that obligation through a second helper, even if the application is already pinned to a sealed copy of the library.

[The conversion checks](OrdinalChecks.cs) cover the [frozen dictionary](../../examples/collections/FrozenDictionary.gv), a conversion forwarded through the second variable, scalar domain boundaries and the 256-slot cutoff.

[The representation checks](RepresentationChecks.cs) use the [shared dictionary](../../examples/collections/Dictionary.gv) from source and as a pinned import. They check caller visibility, failed insert and replacement, aliases, stale pins, validator demand and field selection in checked and prepared execution.
