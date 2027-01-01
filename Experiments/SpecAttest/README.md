# Serial permission check

A read can fail after the value needed for a later write is already available.
In a serial block the write still needs the read to succeed. Run this check
from the repository root with the .NET 10 SDK and Bash.

```sh
bash Experiments/SpecAttest/run.sh
```

You can also run `dotnet run -c Release --project Experiments/SpecAttest`
without Bash. Both commands use the same [JSON input](../../examples/adversarial-serial.json)
and [test](SerialCase.cs). The runner verifies the input hash using LF line
endings, then compares the reference interpreter and every simulated schedule
with the expected result for each fault set.

| Injected faults | Schedules | Required observation in addition to available = 7 |
| --- | ---: | --- |
| None | 2 | Read 0 and write 7, published = 7, audit = 7 |
| Load | 3 | Failed read only, publish blocked, empty world |
| Publish | 2 | Read 0 and failed write attempt, empty world |
| Both | 3 | Same as load alone, no publish attempt or publish failure |

The test then removes the dependency on a successful load and fails the read
again. The altered graph must leak `audit=7` and `published=7`. This control
checks that the test can distinguish a ready value from permission to write.
A pass covers four fault sets and ten schedules for this input.

## Scope and records

The public check runs locally. The separate exchange test, its pinned tools
and its historical evidence depend on private sources and are omitted.
A passing run establishes the behavior of this checkout only. It doesn't
validate an exchange with an external service.

The [Apps](Apps/README.md), [Choice](Choice/README.md),
[Scheduling](Scheduling/README.md) and [Views](Views/README.md) experiments
each have their own offline checks. Their draft records retain the requirement
IDs and links to planned verifications. Optional references to private work
items are omitted. Run each suite to generate fresh evidence.
