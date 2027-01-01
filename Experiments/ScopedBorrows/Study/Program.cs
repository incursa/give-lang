// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Give.ScopedTrial;
using Monad.Computation;
using Monad.MapExecution;
using Monad.ModelLanguage;
using ScopedStudy;

if (args.Length != 0)
{
    Environment.ExitCode = await Commands.Invoke(args);
    return;
}

var folder = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../Examples"));
string source = File.ReadAllText(Path.Combine(folder, "Labels.gvs"));
var labels = new GiveSource(source);
var inspect = labels.Module.Bind("Inspect");

static void Check(bool valid, string why)
{
    if (!valid) throw new InvalidOperationException(why);
}

static void Reject(Action test, string expected)
{
    try { test(); }
    catch (InvalidDataException e) when (e.Message.Contains(expected, StringComparison.Ordinal)) { return; }
    throw new InvalidOperationException("Expected rejection: " + expected);
}

static EntryRunner RoundTrip(Stage stage)
{
    var package = stage.Package();
    var model = Commands.Close(stage);
    var profile = model.Profile;
    var binary = CompactModel.Write(model);
    var listing = ModelText.Write(CompactModel.Read(binary, profile));
    var restored = ModelText.Read(listing, profile);
    Check(package.Write().SequenceEqual(restored.Package.Write()) &&
        binary.SequenceEqual(CompactModel.Write(restored)), "Noncanonical trial package.");
    return CallbackHost.Runner(restored.Package);
}

static string Outcome(Func<object> read)
{
    try
    {
        var value = read();
        return value switch { int n => n.ToString(), byte[] bytes => Convert.ToHexString(bytes), _ => throw new Exception() };
    }
    catch (ContractException) { return "Contract"; }
    catch (ArgumentOutOfRangeException) { return "Bounds"; }
    catch (InvalidDataException e) when (e.Message.Contains("Byte index out of range")) { return "InvalidValue"; }
    catch (OverflowException) { return "Overflow"; }
    catch (DivideByZeroException) { return "DivisionByZero"; }
}

var byHand = ModelText.Read(File.ReadAllBytes(Path.Combine(folder, "Inspect.gasm")), ModelProfile.ViewEntries);
var binary = CompactModel.Write(byHand);
var reference = CallbackHost.Runner(CompactModel.Read(binary, ModelProfile.ViewEntries).Package);
var generated = RoundTrip(inspect.Complete);
Check(inspect.Complete.Sources.SequenceEqual([1, 2, 3]), "input order");
Check(!byHand.Package.Write().SequenceEqual(inspect.Complete.Package().Write()), "need independent graphs");
int trials = 0;
foreach (int size in new[] { 0, 1, 2, 3, 7, 32 })
foreach (byte number in new byte[] { 0, 1, 98, 99, 100, 101, 255 })
foreach (int length in new[] { int.MinValue, -1, 0, 1, 2, size - 1, size, size + 1, int.MaxValue }.Distinct())
foreach (bool detail in new[] { false, true })
{
    byte[] data = [.. Enumerable.Range(0, size).Select(i => i == 0 ? number : (byte)(i + 17))];
    string expected = size == 0 ? "InvalidValue" : number >= 100 ? "Contract" :
        !detail ? number.ToString() : length < 0 || length > size - 1 ? "Bounds" : length.ToString();
    string label = $"{size}/{number}/{length}/{detail} ⇒ {expected}";
    foreach (var runner in new[] { generated, reference })
    {
        object[] values = [data, length, detail];
        Check(Outcome(() => runner.RunChecked(values)) == expected, "checked " + label);
        Check(Outcome(() => runner.Run(values)) == expected, "guided " + label);
    }
    var trace = new List<string>();
    int closed = 0;
    var result = Outcome(() => CallbackHost.Run(inspect, data, [length, detail], () => closed++, trace.Add));
    Check(result == expected && closed == 1 && !trace.Contains("Retain"), $"stack {result} " + label);
    Check(trace.Count(s => s == "ByteAt") == (size == 0 ? 0 : 1), "shared number " + label);
    if (!detail || number >= 100) Check(trace.Count(s => s == "Slice") == 1, "forced inactive window " + label);
    trials++;
}
Console.WriteLine($"PASS {trials} borrowed callbacks, checked/guided source and independent models, exact release on every exit");

var later = labels.Module.Bind("Later");
var deferred = labels.Module.Bind("DeferredNumber");
var first = labels.Module.Bind("First");
Reject(() => later.Split(), "still needs borrowed input");
Reject(() => first.Split(), "still needs borrowed input");
Reject(() => deferred.Split(), "still needs borrowed input");
Reject(() => later.Split(labels.Resolve("Later", "label")), "owned scalar");
int selected = labels.Resolve("Later", "bytesToKeep");
int scalar = labels.Resolve("DeferredNumber", "number");
foreach (var (cb, slot) in new[] { (later, selected), (deferred, scalar) })
{
    var (before, after) = cb.Split(slot);
    Check(before != null && after.Sources.SequenceEqual([0]), "only the completed value may leave");
    _ = RoundTrip(before!);
    _ = RoundTrip(after);
}
foreach (bool guided in new[] { false, true })
{
    foreach (var (cb, slot, expected, copies) in new[] { (later, selected, 42, 1), (deferred, scalar, 8, 0) })
    {
        byte[] pool = [7, 42, 43, 44];
        int returned = 0;
        var trace = new List<string>();
        var pending = CallbackHost.Suspend(cb, pool, [cb == later ? 2 : int.MaxValue], slot, () =>
        {
            Array.Fill(pool, (byte)0xee);
            returned++;
        }, trace.Add);
        Check(returned == 1 && trace.Count(s => s == "Retain") == copies, "release before await");
        Check((int)await pending.Resume(guided) == expected, "resume observed recycled storage");
    }
}
Console.WriteLine("PASS completed snapshots and scalar discharge, poisoned buffer before suspension and closed continuation");

var obligations = new GiveSource(File.ReadAllText(Path.Combine(folder, "Obligations.gvs")));
var checks = obligations.Module;
Reject(() => checks.Bind("Leak"), "Cannot publish view");
Reject(() => checks.Bind("LeakNested"), "Cannot publish Envelope");
Reject(() => checks.Bind("Depending").Split(obligations.Resolve("Depending", "a")), "still needs borrowed input");
Reject(() => checks.Bind("Chosen").Split(obligations.Resolve("Chosen", "suffix")), "owned scalar");
Reject(() => checks.Bind("Maybe").Split(), "still needs borrowed input");
var validated = checks.Bind("Validated");
Reject(() => validated.Split(), "still needs borrowed input");
int score = obligations.Resolve("Validated", "score");
int releases = 0;
var accepted = CallbackHost.Suspend(validated, [1], [], score, () => releases++);
Check(releases == 1 && (int)await accepted.Resume(false) == 7, "validated scalar did not detach");
Check(Outcome(() => CallbackHost.Suspend(validated, [0], [], score, () => releases++)) == "Contract" &&
    releases == 2, "lost delayed validator fault");

foreach (var (rule, expected) in new[] { ("Outer", 17), ("Ignored", 42) })
{
    var ignored = checks.Bind(rule);
    var split = ignored.Split();
    Check(split.Before == null && split.After.Sources.IsEmpty, "undemanded operands did not disappear");
    int released = 0;
    var pending = CallbackHost.Suspend(ignored, [], [int.MinValue], null, () => released++);
    Check(released == 1 && (int)await pending.Resume(true) == expected, "read an unused field or call operand");
}

foreach (var (name, input, arg, expected) in new (string, byte[], object, string)[] {
    ("Maybe", [], false, "17"), ("Maybe", [], true, "InvalidValue"),
    ("CheckedChild", [99, 1], 1, "9"), ("CheckedChild", [99, 0], 1, "Contract"),
    ("CheckedChild", [], int.MinValue, "Bounds"), ("CheckedChild", [0], 0, "InvalidValue"),
    ("Increment", [1], int.MaxValue, "Overflow"), ("Arithmetic", [7], 0, "DivisionByZero"),
    ("Chosen", [91, 42, 43, 93], 2, "2A2B"), ("Chosen", [91], 0, ""), ("Chosen", [], 0, "Bounds")
})
{
    var callback = checks.Bind(name);
    var matching = RoundTrip(callback.Complete);
    var inputs = callback.Complete.Sources.Select(i => i == 1 ? input : arg).ToArray();
    Check(Outcome(() => matching.RunChecked(inputs)) == expected && Outcome(() => matching.Run(inputs)) == expected,
        "model divergence " + name);
    int released = 0;
    Check(Outcome(() => CallbackHost.Run(callback, input, [arg], () => released++)) == expected && released == 1,
        "lifetime or result " + name);
}
Console.WriteLine("PASS transitive projections, validator-only obligations, ignored arguments, nested escape and all typed failures");

static void Cancelled(Action run)
{
    try { run(); }
    catch (OperationCanceledException) { return; }
    throw new InvalidOperationException("Expected cancellation");
}

foreach (string stop in new[] { "entry", "Slice", "ByteAt", "Require", "Retain" })
{
    using var cancel = new CancellationTokenSource();
    int released = 0;
    if (stop == "entry") cancel.Cancel();
    Cancelled(() => CallbackHost.Suspend(later, [7, 8], [1], selected, () => released++, operation =>
    {
        Check(released == 0, "callback observed released storage");
        if (operation == stop) cancel.Cancel();
    }, cancel.Token));
    Check(released == 1, "release on cancellation at " + stop);
}
int unhandled = 0;
try
{
    CallbackHost.Run(first, [9, 10], [1], () => unhandled++, _ => throw new ApplicationException("observer"));
    throw new InvalidOperationException("Expected an observer failure.");
}
catch (ApplicationException e) when (e.Message == "observer") { }
Check(unhandled == 1, "exceptional release");
using (var cancellation = new CancellationTokenSource())
{
    var pending = CallbackHost.Suspend(later, [1, 2], [1], selected, () => unhandled++);
    cancellation.Cancel();
    try { _ = await pending.Resume(true, cancellation.Token); throw new InvalidOperationException("resume ran"); }
    catch (OperationCanceledException) { }
    Check(unhandled == 2, "released again after resume");
}
await Task.WhenAll(Enumerable.Range(0, 128).Select(async i =>
{
    byte[] array = [7, (byte)i, 88];
    int count = 0;
    var pending = CallbackHost.Suspend(later, array, [2], selected, () => { count++; Array.Clear(array); });
    Check(count == 1 && (int)await pending.Resume(i % 2 == 0) == i, "overlapping continuations");
}));
Console.WriteLine("PASS cancellation before and during capture and after release, observer failure and 128 private resumptions");

foreach (var (name, field, values, expected) in new (string, string, object[], string)[] {
    ("OptionalCopy", "selected", [false], "99"), ("OptionalCopy", "selected", [true], "Bounds"),
    ("NoCopy", "unused", [], "7"), ("EarlierFault", "next", [0], "DivisionByZero"),
    ("EarlierFault", "next", [1], "InvalidValue"), ("Guard", "next", [false], "Contract"),
    ("Guard", "next", [true], "InvalidValue")
})
{
    var callback = checks.Bind(name);
    int cut = obligations.Resolve(name, field);
    var operations = new List<string>();
    int exits = 0;
    Reject(() => CallbackHost.Suspend(callback, [], values, cut, () => exits++, operations.Add), "earlier failure");
    Check(exits == 1 && operations.Count == 0, "unsafe cut touched storage " + name);
    var complete = RoundTrip(callback.Complete);
    var inputs = callback.Complete.Sources.Select(i => i == 1 ? Array.Empty<byte>() : values[i - 2]).ToArray();
    Check(Outcome(() => CallbackHost.Run(callback, [], values, () => exits++, operations.Add)) == expected &&
        exits == 2 && !operations.Contains("Retain"), "lost demand prefix " + name);
    Check(Outcome(() => complete.RunChecked(inputs)) == expected && Outcome(() => complete.Run(inputs)) == expected,
        "wrong failure order " + name);
}
var both = checks.Bind("BothPaths");
foreach (var increase in new[] { false, true })
{
    int cut = obligations.Resolve("BothPaths", "value");
    var (before, after) = both.Split(cut);
    Check(before!.Sources.SequenceEqual([1]) && after.Sources.SequenceEqual([2, 0]), "wrong ports after split");
    _ = RoundTrip(after);
    var operations = new List<string>();
    int exits = 0;
    var pending = CallbackHost.Suspend(both, [41], [increase], cut, () => exits++, operations.Add);
    Check(exits == 1 && operations.Count(o => o == "ByteAt") == 1 &&
        (int)await pending.Resume(increase) == (increase ? 42 : 40), "preparation on both paths");
}
Console.WriteLine("PASS snapshot demand prefix, prior fault and validator order, both branches, release on refused cuts");
Adversarial.Run(source);

int releasesOnFault = 0;
var failure = new IOException("owner refused cleanup");
void FaultingRelease() { releasesOnFault++; throw failure; }
try
{
    CallbackHost.Suspend(later, [1, 42], [1], selected, FaultingRelease);
    throw new InvalidOperationException("published an unreleased continuation");
}
catch (IOException e) when (ReferenceEquals(e, failure)) { }
try
{
    CallbackHost.Run(first, [200], [1], FaultingRelease);
    throw new InvalidOperationException("lost callback contract");
}
catch (AggregateException e) when (e.InnerExceptions is [ContractException, var cleanup] && ReferenceEquals(cleanup, failure)) { }
Check(releasesOnFault == 2, "cleanup retry or leak");

int limit = Monad.Runtime.Library.MaxUnits;
var large = new byte[limit + 1];
var sizeProbe = new GiveSource("namespace Size; int SizeOf(view bytes) { return ByteCount(bytes); }")
    .Module.Bind("SizeOf");
int lengthReleases = 0;
Check((int)CallbackHost.Run(sizeProbe, large.AsSpan(0, limit), [], () => lengthReleases++) == limit,
    "size boundary");
Reject(() => CallbackHost.Run(sizeProbe, large, [], () => lengthReleases++), "exceeds");
Reject(() => CallbackHost.Suspend(sizeProbe, large, [], 2, () => lengthReleases++), "exceeds");
var transported = RoundTrip(sizeProbe.Complete);
Check((int)transported.Run([large[..limit]]) == limit, "ordinary byte boundary");
Reject(() => transported.RunChecked([large]), "exceeds");
Reject(() => transported.Run([large]), "exceeds");
Check(lengthReleases == 3, "release on size refusal");
Console.WriteLine("PASS byte limit parity, release failures alone and alongside the original contract fault");
