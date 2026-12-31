# Condition and dialogue edit checks

Run `dotnet run -c Release --project Experiments/ConditionChecks` from the repository root with .NET 10. The project copies the dialogue rules into its build output. It only parses source and queries syntax snapshots. No host callbacks run.

Two deletion regressions cover typed bodies. Removing the opening parenthesis from a comparison should retain both return arms. Removing the equals sign from a compact binding such as `var city=ReadLine(stream);` merges two identifiers. Recovery keeps the merged token as the callee, inserts a missing binding name and preserves the arguments, later steps and following function. Both malformed edits still produce diagnostics.

The checks also exercise a reference changing to a signed literal, trivia and UTF-16 navigation, truncated input, named branches and the block depth limit. They make no assertions about binding or execution plans.
