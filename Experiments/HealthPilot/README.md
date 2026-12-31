# Compare cache decisions with Incursa.Platform.Health

Build the existing Incursa.Platform.Health project for .NET 10 or point the trial at its prebuilt assembly. From the research repository with the platform checkout next to it, run

```sh
PLATFORM_HEALTH="$PWD/../platform/src/Incursa.Platform.Health/bin/Release/net10.0/Incursa.Platform.Health.dll" sh Experiments/HealthPilot/run.sh
```

The [consumer](Consumer/Program.cs) runs the original CachedHealthCheck beside a test implementation. It shares options and a simulated clock, gives each check its own probe, and compares status, probe sequence and call count after each decision. There is no production traffic. The original binary stays outside the research project and the preview kit.

[Cache.msf](Rules/Cache.msf) decides whether a previous result is current. [Status.msf](Rules/Status.msf) selects its lifetime by status. C# owns the timestamp, cached response, waiting callers and cancellation. MSBuild compiles the two rule files into AvailabilityRules.dll. The strict comparison `elapsed < limit` means the first tick at expiry refreshes the result.

The test covers exact boundaries, a backwards clock, a long jump, 10,000 seeded changes, fallback status codes and a held probe with 32 clients plus a canceled waiter. It compares observable outcomes on these schedules. The preview uses Int32 ticks, so each configured lifetime must be nonnegative and at most 2,147,483,647 ticks (about 215 seconds). The host checks conversion and saturates elapsed time. This preserves the strict comparison for those lifetimes. Longer policies need wider integers or different units with a stated precision.
