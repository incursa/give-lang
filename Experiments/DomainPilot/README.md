# Can this membership renew?

An offline C# consumer asks a compiled MonadSharp library to assess membership renewal. It uses a fixed membership (801), account (42) and seven-day grace policy. The caller supplies the calendar date. There is no dependency on the machine clock, network or external storage.

## Run from the repository root

Use the .NET 10 SDK and a POSIX shell.

```sh
sh Experiments/DomainPilot/run.sh
sh Experiments/DomainPilot/run.sh --test
```

The first command demonstrates four requests as of March 1, 2028. The first two expired on leap day. The third has no expiry. The last expires in 31 days.

```text
2028-03-01  Approved     late=1 grace=7 reads=1
2028-03-01  GraceElapsed late=1 grace=0 reads=0
2028-03-01  NoExpiry     late=- grace=- reads=0
2028-03-01  TooEarly     late=0 grace=- reads=0
```

Supply three arguments to try a single case. The first is the assessment date, the second is the expiry date or `none`, and the third is an override of 0–365 days or `auto`. Dates use `yyyy-MM-dd`. A dash in the output means the field does not apply. A policy rejection is a completed decision (exit 0). Invalid CLI input exits 1.

```sh
sh Experiments/DomainPilot/run.sh 2028-03-01 2028-02-29 auto
sh Experiments/DomainPilot/run.sh 2028-03-01 2028-02-29 0
sh Experiments/DomainPilot/run.sh 0001-01-01 none auto
```

[Renewal.msf](Rules/Renewal.msf) opens the renewal window 30 days before expiry. Memberships without an expiry do not renew. The expiry date itself is eligible. After expiry, approval requires days late to be at most the grace period. An explicit zero excludes every late renewal. Only an overdue request without an override demands the lookup. Both the decision and receipt use that one policy value.

## C# boundary

[run.sh](run.sh) builds `MembershipRules.dll`, uses the existing [adapter generator](../Adapters/README.md) to check [adapter.json](Rules/adapter.json) against the actual `api.json`, generates and verifies the facade, then compiles [Consumer](Consumer/Consumer.csproj) with file references to the rules DLL and `Monad.Runtime.dll`. Each run uses an empty local restore feed and removes its temporary directory. No generated application source is checked in.

```csharp
using Renewals;
using Renewals.Generated;

var request = new RenewalRequest(new MembershipId(801), new AccountId(42),
    new DateOnly(2028, 3, 1), new DateOnly(2028, 2, 29));
Review review = await Renewal.AssessAsync(request, (member, account, token) =>
{
    token.ThrowIfCancellationRequested();
    return Task.FromResult(7);
});
```

| Consumer value | Generated adapter and library representation |
| --- | --- |
| `MembershipId`, `AccountId` | Distinct generated C# record structs. Each unwraps to a positive `int`. |
| `DateOnly` | [Renewal.cs](Consumer/Renewal.cs) supplies `DayNumber` in 0–3,652,058. Every possible signed date difference fits in `int`. |
| `DateOnly?`, `int?` | The wrapper maps optional expiry to `int?`. The generated adapter encodes each optional integer as a flag and payload. Missing is (0, 0) and present zero is (1, 0). |
| Typed policy delegate | The generated CIL method accepts `Func<int,int,CancellationToken,Task<int>>`. The wrapper checks the keys before dispatching with nominal IDs. |
| `Review` | The library returns `lines` as a versioned `string[]`. The adapter verifies canonical integers, echoed inputs, bounds and decision codes. The wrapper checks day counts and override consistency. |

These domain types live in C#. The native library signature uses seven integers, a callback and a cancellation token, and returns `Task<string[]>`. A raw library caller bypasses the C# ID and range checks. The wrapper assumes a trusted rule assembly and a stable read-only policy. Dates model calendar days in a caller-selected calendar context. For elapsed durations with subsecond precision see [WideTime](../WideTime/README.md).

## Checks

[Checks.cs](Consumer/Checks.cs) exercises day zero versus absence, both date extremes, leap day, inclusive window boundaries, zero versus absent grace, bad IDs, out-of-range policy values, provider failure, concurrent calls with independent policies, cancellation and tampered receipts. The script also compiles a deliberately reversed ID call and requires C# diagnostic CS1503. No membership data changes.
