// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

const long ticks = 638400000000000000L;
const string raw = "Canada\nJapan\nCanada\n";
const string names = "Canada\nJapan";
var atlas = new Pin("countries", "local/countries.txt", "bytes/utf8", "fixture-v1",
    "372d75b105ec52f0c9ea75d0f97a5b481bfba4ef31d80efb52ff7fc6e9b53f0c");
var clock = new Pin("clock", "build-start", "long/100ns/0001-01-01T00:00:00Z", "fixture-v1",
    "a2460813ad5d36ce76cbb5688fcd2d182fa31761411ea00b69a1776435886869");
var original = Encoding.UTF8.GetBytes(raw);
var data = new Countries(atlas, original);
var time = new Clock(clock, ticks);
original[0] = 0; // Mutating the acquisition buffer cannot affect the captured bytes.
int rejected = 0;

void Check(bool ok, string reason)
{
    if (!ok) throw new Exception(reason);
}

void Reject(Action test, params string[] reasons)
{
    try { test(); }
    catch (InvalidDataException ex) when (reasons.All(r => ex.Message.Contains(r, StringComparison.Ordinal)))
    {
        rejected++;
        return;
    }
    throw new Exception("expected rejection " + string.Join(", ", reasons));
}

void Rebound(GivePackage package, params string[] expected) =>
    Check(package.Rebound.ToHashSet().SetEquals(expected), string.Join(", ", package.Rebound));

Snapshot Admit(Pin[] requests, params Capture[] supplied) => Snapshot.Bind(atlas, clock, requests, supplied);
var requests = new[] { atlas, clock };
var snapshot = Admit(requests, data, time);
var app = Example.Build(snapshot);
var model = Example.Verify(app, names, ticks);
var receipt = Receipt.Save(snapshot);
var copy = JsonSerializer.Deserialize<Receipt>(receipt)!;
Check(Example.Verify(Example.Build(copy.Restore(atlas, clock)), names, ticks) == model, "fresh replay");
var reused = Example.Build(Admit([clock, atlas], time, data), app);
Rebound(reused);
Check(Example.Verify(reused, names, ticks) == model, "order independent replay");
var edited = Example.Build(snapshot, app, edit:true);
Rebound(edited, "Other");
Check(Example.Verify(edited, names, ticks) == model, "unrelated edit");
Console.WriteLine(receipt);
Console.WriteLine($"PASS replay and unrelated edit, artifact {model}");

Reject(() => Admit(requests, time), "missing input");
Reject(() => Admit(requests, data), "missing input");
Reject(() => Admit([clock], time, data), "undeclared input");
Reject(() => Admit([atlas], data), "missing input");
Reject(() => Admit([atlas, clock, atlas], data, time), "duplicate declaration");
Reject(() => Admit(requests, data, data, time), "duplicate input");
Reject(() => Admit(requests, data, time, new Clock(clock, ticks + 1)), "duplicate input");
Reject(() => Admit(requests, data, new Clock(clock, ticks + 1)), "stale value");
Reject(() => Admit(requests, new Countries(atlas, "stale"u8), time), "stale value");
Reject(() => Admit(requests, new Clock(atlas, ticks), time), "wrong type");
Reject(() => Admit(requests, data, new Countries(clock, "ticks"u8)), "wrong type");
Reject(() => new Countries(atlas, new byte[1025]), "oversize");
var other = clock with { Key = "environment" };
Reject(() => Admit([atlas, clock, other], data, time), "unapproved declaration");
Reject(() => Admit(requests, data, time, new Clock(other, ticks)), "undeclared input");
foreach (var forged in new[] {
    clock with { Identity = "machine-now" }, clock with { Type = "long/milliseconds/unix" },
    clock with { Origin = "project" }, clock with { Scope = "process" },
    clock with { Sha256 = Pin.Digest("new"u8) }
})
{
    Check(forged.Dependency() != clock.Dependency(), "dependency did not change");
    Reject(() => Admit([atlas, forged], data, new Clock(forged, ticks)), "unapproved declaration");
    Reject(() => Admit(requests, data, new Clock(forged, ticks)), "pin mismatch");
}

var nextAtlas = atlas with { Sha256 = "a55455c83f36633864c4928b2955a15946a0937c0361287ea6e3b852262e19e1" };
var nextData = new Countries(nextAtlas, "Canada\nJapan\nPeru\n"u8);
Reject(() => Admit([nextAtlas, clock], nextData, time), "unapproved declaration");
Reject(() => copy.Restore(nextAtlas, clock), "pin mismatch");
Reject(() => (copy with { Hex = nextData.Hex }).Restore(atlas, clock), "stale value");
var refreshed = Snapshot.Bind(nextAtlas, clock, [nextAtlas, clock], [nextData, time]);
var changed = Example.Build(refreshed, app);
Rebound(changed, "Atlas");
Check(Example.Verify(changed, names + "\nPeru", ticks) != model, "changed countries");
Check(changed.Model.Write().SequenceEqual(Example.Build(refreshed).Model.Write()), "stale country model");
var nextClock = clock with { Sha256 = "826460a56a46aeffa9b324bf982a799d102fd98ec8adcc83fd020c4c59204f11" };
Reject(() => copy.Restore(atlas, nextClock), "pin mismatch");
var retimed = Snapshot.Bind(atlas, nextClock, [atlas, nextClock], [data, new Clock(nextClock, ticks + 1)]);
var restored = JsonSerializer.Deserialize<Receipt>(Receipt.Save(retimed))!.Restore(atlas, nextClock);
var later = Example.Build(restored, app);
Rebound(later, "Stamp");
Check(Example.Verify(later, names, ticks + 1) != model, "changed clock");
Check(later.Model.Write().SequenceEqual(Example.Build(retimed).Model.Write()), "stale stamp model");
Check(Example.Verify(app, names, ticks) == model, "old snapshot changed");

// Re-approve the same bytes from another origin. The provider name itself
// can contain source-shaped text and must never appear in the template.
var moved = atlas with { Origin = "moved\npublic int Injected(){return 1;}" };
var newSource = new Countries(moved, Encoding.UTF8.GetBytes(raw));
Reject(() => Admit(requests, newSource, time), "pin mismatch");
var rebound = Example.Build(Snapshot.Bind(moved, clock, [moved, clock], [newSource, time]), app);
Rebound(rebound, "Atlas");
Check(Example.Verify(rebound, names, ticks) == model, "metadata-only invalidation");
Console.WriteLine("PASS independent pins and selective rebuilds");

// Only the trusted fixture author uses this helper to define fresh test cases.
// Never approve the digest from a request or receipt.
Snapshot Fixture(ReadOnlySpan<byte> payload)
{
    var pin = atlas with { Sha256 = Pin.Digest(payload) };
    return Snapshot.Bind(pin, clock, [pin,clock], [new Countries(pin, payload), time]);
}
var crlf = Fixture("Canada\r\nJapan\r\nCanada\r\n"u8);
Check(crlf.Countries.Pin.Dependency() != atlas.Dependency(), "raw byte dependency");
var equivalent = Example.Build(crlf, app);
Rebound(equivalent, "Atlas");
Check(Example.Verify(equivalent, names, ticks) == model, "equal normalized result");
const string literal = "\")); } public int Injected(){return 7;} // $\"{Now()}\" \\ 北";
Check(Example.Verify(Example.Build(Fixture(Encoding.UTF8.GetBytes(literal))), literal, ticks) != model, "escaped data");
Reject(() => Example.Build(Fixture(" \n "u8), app), "GV2015", "Contract", "Names");
Reject(() => Example.Build(Fixture("A\0B"u8), app), "GV2015", "Contract", "Names");
Reject(() => Example.Build(Fixture([0xff]), app), "GV2015", "Names");
var negative = clock with { Sha256 = Pin.Digest("-1"u8) };
var invalid = Snapshot.Bind(atlas, negative, [atlas, negative], [data, new Clock(negative, -1)]);
Reject(() => Example.Build(invalid, app), "GV2015", "Contract", "Created");
Console.WriteLine("PASS raw bytes, source-shaped text and invalid payloads");

var exact = new GiveConstantLimits(Iterations:raw.Length, OutputBytes:Encoding.UTF8.GetByteCount(names) + 16);
foreach (var prior in new GivePackage?[] { null, app })
{
    Check(Example.Verify(Example.Build(snapshot, prior, exact), names, ticks) == model, "exact allowance");
    Reject(() => Example.Build(snapshot, prior, new(Slots:0)), "GV2080", "--const-slots");
    Reject(() => Example.Build(snapshot, prior, new(DataBytes:0)), "GV2080", "--const-bytes");
    Reject(() => Example.Build(snapshot, prior, exact with { Iterations = raw.Length - 1 }), "GV2080", "--const-iterations");
    Reject(() => Example.Build(snapshot, prior, exact with { OutputBytes = exact.OutputBytes - 1 }), "GV2080", "--const-output");
}
Console.WriteLine("PASS all four compile limits cold and cached, zero runtime loop visits");

string[] denied = ["Now()", "Helper()", "Ignore(Helper())", "if(false){Helper()}else{0L}", "Recover(Helper(),0L)"];
foreach (var expression in denied)
{
    var code = new SourceText($$"""
        namespace Closed;
        read long Now();
        private long Helper(){return Now();}
        private long Ignore(long value){return 7L;}
        private const long Saved={{expression}};
        public long ReadStamp(){return Saved;}
        """, "Closed.gv");
    Reject(() => _ = new GivePackage([code]), "GV2015", "Saved");
}
var consumer = new SourceText("""
    namespace Closed; import Remote;
    private const int Saved=if(false){ByteCount(Via())}else{1};
    public int ReadSize(){return Saved;}
    """, "Closed.gv");
foreach (var provider in new[] { "ReadFile", "FetchRemote" })
{
    var remote = new SourceText($$"""
        namespace Remote;
        read bytes {{provider}}();
        public bytes Via(){return {{provider}}();}
        """, "Remote.gv");
    Reject(() => _ = new GivePackage([consumer, remote]), "GV2015", "Saved");
}
Console.WriteLine($"PASS direct, hidden and imported host reads refused, {rejected} negative checks total");

// Keep even adjacent ticks above 2^53 exact when viewing the sample as JSON.
internal sealed record Receipt(Pin CountryPin, string Hex, Pin ClockPin,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString)]
    long Ticks)
{
    public static string Save(Snapshot s) => JsonSerializer.Serialize(
        new Receipt(s.Countries.Pin, s.Countries.Hex, s.Clock.Pin, s.Clock.Ticks));

    public Snapshot Restore(Pin countries, Pin clock) =>
        Snapshot.Bind(countries, clock, [countries, clock],
            [new Countries(CountryPin, Convert.FromHexString(Hex)), new Clock(ClockPin, Ticks)]);
}
