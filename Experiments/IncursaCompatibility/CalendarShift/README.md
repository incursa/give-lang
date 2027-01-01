# Calendar-relative Duration.Calculate in Give

[Schedule.gv](Schedule.gv) applies an Incursa duration to a UTC instant.
It imports [Gregorian month arithmetic](Gregorian.gv) and [signed component
arithmetic](Units.gv) as separate libraries. The Window caller compares two
successive shifts with one combined shift. Starting on January 31, 1900,
adding a month twice gives March 28. Adding two months gives March 31.

Run the focused offline check from the Give root with Python 3.10+ and .NET 10.

```sh
python3 -B Experiments/IncursaCompatibility/CalendarShift/check.py
```

[The driver](check.py) builds Release with two nodes and an empty local
restore source. It requires byte-identical application packages for direct
sources and two pinned imports. It rejects an incorrect digest for each
module separately. The check stages only the entry package and RequestHost
runtime files, removes the build binaries and launches two fresh .NET
interpreter processes for the full checked and prepared runs.

## Behavior under test

- Apply accepts UTC ticks and seven signed 32-bit integers for years, months,
  weeks, days, hours, minutes and seconds in units of 1/1024. For example
  `-512` means half a unit backwards. A zero represents an omitted component.
  Every input in this domain converts exactly to a binary64 fraction. The
  smallest nonzero remainder exceeds the original epsilon of 0.000001.
- Take the floor, apply the whole amount and then apply the positive
  remainder rounded down to the next supported unit. Years use 365 days
  for the remainder and months use 30. Weeks convert to days first.
  Seconds resolve to milliseconds. The starting submillisecond ticks survive.
- Whole calendar years and months clamp the day at the target month's end.
  Each intermediate instant must be representable. Subtracting 1/1024
  second from half a second after the epoch fails while applying the whole
  negative second, before the positive remainder can compensate.
- Built evaluates a leap-day anniversary as a constant. Choose calls Apply
  conditionally. Window carries two successive dates through a loop and
  publishes a typed record. With zero iteration visits the constant and a
  skipped invalid input succeed. A live month search fails with IterationLimit.

[The corpus](Cases.cs) has 6,709 requests including 197 contract
failures. It covers all 4,800 month ends in one 400-year cycle, all 1,024
fractional residues in mixed durations, signed component extremes, invalid
instants and cancellation between successive arithmetic steps. Argument
range exceptions map to Contract. The three zero-visit controls run separately.

## Reference provenance

The reference is Samuel McAravey's Apache-2.0 `Incursa.Types/Duration.cs`
at revision `d6ce1c8392aa76149374b08d9cdb97c66d5f2084`. Its file SHA-256 is
`b88d8e0df97be377deff081f09e92acea8f24a602c301a43f5da2cbedecc5e83`.

For the initial comparison the isolated reference build omitted the JSON
converter, its annotation, the CommunityToolkit import and the interface
declaration. The original constructor, Calculate method, constants and helper
bodies were unchanged. The adapter supplied each component divided by
1024.0 and checked successful calculations again with zero components
omitted. Its JSON lines matched the [independent BCL calculation](Oracle.cs)
byte for byte. The driver pins that oracle's source and the original corpus
SHA-256 `d3c3cb1019dddf41386743fc4e94a36c84d228c0f3ce6d54c153d920fa5d021a`.
This oracle builds independently from its parent. It requires no sibling repository.

The comparison covers only this fixed-point UTC domain and the local
interpreted service. General floating-point inputs, nonzero offsets, ISO
parsing and formatting, direct numeric deployment and throughput lie outside it.

## Small compiler probes

These standalone probes reproduce the following diagnostics at Give
`b100aebbecf4087dd3efb3c330590678d808e6d5`. They run independently of the
passing acceptance test so that future compiler fixes can change the result.

```sh
d=Experiments/IncursaCompatibility/CalendarShift/Probes
./give check "$d/Float.gv.json"
./give check "$d/Nullable.gv.json"
./give package --entry B.Roll "$d/A.gv" "$d/B.gv"
```

| Probe | Observed result |
| --- | --- |
| [Floating-point identity](Probes/Float.gv) | GV2003, unknown type double |
| [Nullable parameter](Probes/Nullable.gv) | MS1001, unexpected U+003F |
| [A.Next](Probes/A.gv) called by [B.Roll](Probes/B.gv) inside a single-state loop | MS5299, invalid operation IterationResult at B.Loop0 slot 6 |

The last example should add four to a small integer. Putting both functions
in one namespace compiled. The application's two-state loop also compiled
across namespaces. Its previous and current dates are both used in the reply.

## Compare the single-state loop

On a build supporting nested loops across imports, run

```sh
python3 -B Experiments/IncursaCompatibility/CalendarShift/check.py --compare
```

The [alternate schedule](Nested/Schedule.gv) carries a single instant
through two calendar steps. The step calls the imported Shift function,
whose Gregorian month lookup contains another loop. The caller computes
the first date independently for the typed reply. Both versions run the
original 6,709 requests and three quota controls in both modes. Each is
built with source and with two pinned modules. The default command keeps
the original two-state caller.

The comparison also builds the unchanged A/B probe above with source
and pinned imports. It checks negative inputs, zero, signed boundaries
and overflow. At input 7 the two outer visits and four inner visits must
produce 11 with a quota of six and fail with IterationLimit at five.
