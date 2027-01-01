// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using FrozenContracts;
using static FrozenContracts.Access;
using static FrozenContracts.Analysis;
using Writer = FrozenContracts.FrozenList.Writable;

int checks = 0;
void Check(bool condition, string why)
{
    if (!condition) throw new Exception(why);
    checks++;
}
void Reject<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { checks++; return; }
    throw new Exception($"Expected {typeof(T).Name}");
}
void Invalid(params Method[] methods) => Reject<InvalidDataException>(() => Analysis.Check(methods));
Method Private(string name, ImmutableArray<Access> ports, params Fact[] body) =>
    new(name, Visibility.Private, ports, [.. body]);

var count = Private("Count", [Infer], new Use(0, UseKind.Read));
var add = Private("Add", [Infer], new Use(0, UseKind.Write));
var retain = Private("Retain", [Infer], new Use(0, UseKind.Escape));
var edit = Private("EditOther", [Infer, Infer], new Call("Add", [1]));
var via = Private("Reorder", [Infer, Infer], new Call("EditOther", [1, 0]));
var keep = Private("KeepOther", [Infer, Infer], new Call("Retain", [1]));
var calculate = Private("Calculate", [Infer], new Call("EditOther", [0, Local]), new Call("Count", [0]));
var effects = Analysis.Check(via, calculate, keep, edit, add, count, retain);

Check(effects["Count"].Ports is [Readable] && effects["Count"].Accepts(Writable) &&
    effects["Count"].Accepts(Frozen) && effects["Count"].Accepts(Readable), "Shared read projection");
Check(!effects["Count"].CanStage(Writable) && !effects["Count"].CanStage(Readable) &&
    effects["Count"].CanStage(Frozen), "Read permission alone cannot freeze an input");
Check(effects["Add"].Contract == new Effects(Writes: 1) && effects["Add"].Accepts(Writable) &&
    !effects["Add"].Accepts(Frozen) && !effects["Add"].Accepts(Readable), "Writer required");
Check(effects["EditOther"].Contract == new Effects(Writes: 2) &&
    effects["EditOther"].Accepts(Frozen, Writable) && !effects["EditOther"].Accepts(Writable, Frozen),
    "Argument write incorrectly attributed to receiver");
Check(effects["Reorder"].Contract == new Effects(Writes: 1) &&
    effects["Reorder"].Ports is [Writable, Readable], "Argument substitution");
Check(effects["Retain"].Contract == new Effects(Escapes: 1) &&
    effects["KeepOther"].Contract == new Effects(Escapes: 2), "Receiver or argument escape");
Check(effects["Calculate"].CanStage(Frozen) && effects["Calculate"].WritesLocal &&
    effects["Calculate"].Contract == default, "Private mutation leaked");
Invalid(Private("Leak", [Infer], new Call("KeepOther", [0, Local])), keep, retain);
Invalid(Private("Capture", [Infer], new Use(Local, UseKind.Escape)));
Invalid(Private("ReadLeak", [Readable], new Use(0, UseKind.Escape)));
Invalid(Private("Direct", [Frozen], new Use(0, UseKind.Write)));
Invalid(Private("Indirect", [Frozen, Infer], new Call("Reorder", [0, 1])), via, edit, add);
Invalid(Private("Alias", [Readable], new Call("EditOther", [0, 0])), edit, add);
var frozenOnly = Private("Stable", [Frozen], new Use(0, UseKind.Read));
Invalid(Private("Conflict", [Infer], new Call("Add", [0]), new Call("Stable", [0])), add, frozenOnly);
Invalid(Private("Unsealed", [Infer], new Call("Stable", [Local])), frozenOnly);
var save = Analysis.Check(Private("Keep", [Frozen], new Use(0, UseKind.Escape)))["Keep"];
Check(save.Accepts(Frozen) && !save.Accepts(Readable) && !save.CanStage(Frozen), "Frozen retention");

// A stable writable contract remains writable even for an empty implementation.
var declared = new Method("Public", Visibility.Public, [Writable], [], new Effects(Writes: 1));
var call = Private("Call", [Infer], new Call("Public", [0]));
var before = Analysis.Check(call, declared);
var after = Analysis.Check(declared with { Body = [new Use(0, UseKind.Write)] }, call);
Check(before["Public"].Implementation == new Effects() && before["Public"].Contract == new Effects(Writes: 1) &&
    before["Call"].Contract == after["Call"].Contract && !before["Call"].Accepts(Frozen), "Public ABI weakened");
var noWrite = declared with { Declaration = new Effects() };
Invalid(Private("StillWrong", [Frozen], new Call("Public", [0])), noWrite);
Invalid(noWrite with { Body = [new Call("Add", [0])] }, add);
Invalid(declared with { Ports = [Readable] });
Invalid(declared with { Ports = [Infer] });
Invalid(declared with { Declaration = null });
Invalid(count with { Declaration = new Effects() });

var host = new Method("Host", Visibility.Import, [Readable], [], new Effects(Outside: External.File));
var observed = Private("ReadClock", [Infer], new Observe(External.Clock), new Call("Host", [0]));
var network = Private("Send", [Infer], new Observe(External.Network), new Call("ReadClock", [0]));
var all = Analysis.Check(network, observed, host)["Send"];
Check(all.Accepts(Frozen) && !all.CanStage(Frozen) && all.Contract ==
    new Effects(Outside: External.File | External.Clock | External.Network), "Effect closure");
var pureHost = host with { Declaration = new Effects() };
var bridge = new Method("Bridge", Visibility.Public, [Readable], [new Call("Host", [0])], new Effects());
var top = Private("Top", [Infer], new Call("Bridge", [0]));
var bridgeSummary = Analysis.Check(top, bridge, pureHost)["Top"];
Check(bridgeSummary.ReachesImport && bridgeSummary.Contract == default &&
    !bridgeSummary.CanStage(Frozen), "Unchecked imported implementation");
Invalid(host, bridge);
var retainHost = host with { Ports = [Writable], Declaration = new Effects(Escapes: 1) };
Invalid(retainHost, Private("HiddenEscape", [Infer], new Call("Host", [Local])));
Invalid(retainHost, Private("WrongReceiver", [Frozen], new Call("Host", [0])));
Invalid(Private("Unpublished", [Infer], new Call("Hidden", [0])),
    new Method("Hidden", Visibility.Public, [Writable], [new Call("Retain", [0])], new Effects()), retain);
var pure = Analysis.Check(top, bridge with { Body = [new Call("Count", [0])] }, count);
Check(pure["Top"].CanStage(Frozen) && !pure["Top"].ReachesImport,
    "A checked public implementation should permit read-only staging");
var explicitWrite = new Method("EditLocal", Visibility.Public, [Readable],
    [new Call("Public", [Local])], new Effects());
var confined = Analysis.Check(explicitWrite, declared)["EditLocal"];
Check(confined.CanStage(Frozen) && confined.WritesLocal && confined.Contract == default,
    "Confined public helper write");
var repeat = Private("Both", [Infer], new Call("EditOther", [0, 0]), new Call("Retain", [0]));
Check(Analysis.Check(repeat, edit, add, retain)["Both"].Contract == new Effects(Writes: 1, Escapes: 1),
    "Repeated actual argument must union effects");
Invalid(host with { Declaration = null });
Invalid(host with { Body = [new Use(0, UseKind.Read)] });
Invalid(host with { Declaration = new Effects(Outside: (External)8) });
Invalid(host with { Declaration = new Effects(Escapes: 1) });
Invalid(host with { Declaration = new Effects(Writes: 2) });
Invalid(Private("UnknownEffect", [Infer], new Observe((External)8)));
Invalid(Private("UnknownBody", [Infer], new Unknown()));
Invalid(count, count);
Invalid(Private("UnknownPort", [(Access)88]));
Invalid(Private("Missing", [Infer], new Call("Unknown", [0])));
Invalid(Private("WrongArity", [Infer], new Call("Count", [])), count);
Invalid(Private("Invalid", [Infer], new Use(-2, UseKind.Read)));
Invalid(Private("Invalid", [Infer], new Use(1, UseKind.Write)));
Invalid(Private("Invalid", [Infer], new Use(0, (UseKind)100)));

// A fixed point for a cyclic call graph is an effect bound, not a termination proof.
var a = Private("A", [Infer, Infer], new Call("B", [1, 0]));
var b = Private("B", [Infer, Infer], new Call("A", [0, 1]), new Use(0, UseKind.Write));
foreach (var cycle in new[] { Analysis.Check(a, b), Analysis.Check(b, a) })
    Check(cycle.Values.All(s => s.Contract.Writes == 3 && s.Ports is [Writable, Writable]),
        "Cyclic alias propagation depended on order");

// The same read-only API for a writable instance, a frozen instance and a
// deeply immutable type. The projection cannot be cast back to the writer.
int Sum(ReadList value) => Enumerable.Range(0, value.Count).Sum(value.At);
int[] input = [1, 2];
var writer = new Writer(input);
var sibling = new Writer(input);
var immutable = new ImmutableSeries(input);
var reader = writer.Read;
input[0] = 99;
Check(Sum(reader) == 3 && Sum(immutable.Read) == 3, "Borrowed input retained");
writer.Set(1, 5);
Check(Sum(reader) == 6, "Live readable view expected");
var frozen = writer.Freeze();
sibling.Set(1, 8);
Check(Sum(frozen.Read) == 6 && Sum(sibling.Read) == 9 && Sum(immutable.Read) == 3, "Instance independence");
Reject<InvalidCastException>(() => _ = (Writer)(object)reader);
Reject<InvalidCastException>(() => _ = (Writer)(object)frozen);
Reject<ObjectDisposedException>(() => writer.Set(0, 10));
Reject<ObjectDisposedException>(() => writer.Freeze());
Check(Sum(reader) == 6 && Sum(frozen.Read) == 6, "Stale write leaked");
Console.WriteLine($"PASS {checks} capability and effect checks");

sealed record Unknown : Fact;
