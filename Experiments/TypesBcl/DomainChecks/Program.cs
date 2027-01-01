// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using static Monad.MapExecution.ScalarFailure;

if (args.Length > 1 || args.Length == 1 && args[0] != "--baseline")
    throw new ArgumentException("Expected no arguments or --baseline.");

const string v4 = "00112233-4455-4677-8899-aabbccddeeff";
const string v7 = "01234567-89ab-7def-8a00-112233445566";
var round = File.ReadAllText("examples/give/RoundCents.gv");
var domains = new Domain[] {
    new("Calendar", "Experiments/TypesBcl/Calendar.gv", [
        new("MonthIndex", "int", "text", "return ParseMonth(input).monthNumber;", [
            ("0001-01", 0), ("24-2", 277), ("2024-02", 24277), ("9999-12", 119987),
            ("0000-12", Contract), ("2024-13", Contract), ("2024-02-01", Contract), ("", Contract)]),
        new("FollowingDays", "int", "text",
            "var next = ParseMonth(input).AddMonths(1); return next.DaysInMonth();", [
            ("1900-01", 28), ("2000-01", 29), ("2024-12", 31), ("9999-12", Contract)]),
        new("MonthDays", "int", "int", "return MonthOnly(input).DaysInMonth();", [
            (0, 31), (24277, 29), (119987, 31), (-1, Contract), (119988, Contract)]),
        new("Elapsed", "long", "text", "return ParseFixed(input).ticks;", [
            ("PT0S", 0L), ("P1W", 7 * TimeSpan.TicksPerDay), ("PT1M", TimeSpan.TicksPerMinute),
            ("PT-1.25S", -12500000L), ("P1DT2H30M5.125S", 954051250000L),
            ("P1M", Contract), ("P1Y", Contract), ("PT", Contract), ("PT0.0001S", Contract),
            ("P10675200D", Overflow)])
    ]),
    new("Uuid", "examples/give/Uuid.gv", [
        new("Network", "bytes", "text", "return Canonical(ParseUuid(input));", [
            (v4.ToUpperInvariant(), Guid.Parse(v4).ToByteArray(bigEndian: true)),
            (v7, Guid.Parse(v7).ToByteArray(bigEndian: true)), ("bad", Contract),
            (v4.Replace("-8899-", "-4899-"), Contract), (v4.Replace("-4677-", "-1677-"), Contract)]),
        new("Millis", "long", "text", "return UnixMillis(ParseUuid(input));", [
            (v7, 0x0123456789ABL), ("00000000-0000-7000-8000-000000000000", 0L),
            ("ffffffff-ffff-7fff-bfff-ffffffffffff", 0xffffffffffffL), (v4, Contract)]),
        new("MakeV7", "bytes", "long", "return V7Bytes(CreateV7(input, Utf8(\"0123456789\")));", [
            (0L, Convert.FromHexString("0000000000007031b233343536373839")),
            (0xffffffffffffL, Convert.FromHexString("ffffffffffff7031b233343536373839")),
            (-1L, Contract), (0x1000000000000L, Contract)]),
        new("MakeV4", "bytes", "bytes", "return V4Bytes(CreateV4(input));", [
            (new byte[16], Convert.FromHexString("00000000000040008000000000000000")),
            (Enumerable.Repeat((byte)255, 16).ToArray(), Convert.FromHexString("ffffffffffff4fffbfffffffffffffff")),
            (new byte[15], Contract), (new byte[17], Contract)])
    ]),
    new("Decimal", "examples/give/Decimal.gv", [
        new("RoundCents", "long", "long", round[(round.IndexOf('{') + 1)..round.LastIndexOf('}')],
            new long[] {long.MinValue, -35, -25, -15, -5, 0, 5, 15, 25, 35, long.MaxValue}
                .Select(n => ((object)n, (object)(long)decimal.Round(n / 10m, MidpointRounding.ToEven))).ToArray(),
            Parameter: "thousandths"),
        new("PlusOne", "text", "text", "return FormatDecimal(Add(ParseDecimal(input), Decimal(1, 0)));", [
            ("-1.5", "-0.5"), ("9.00", "10.00"), ("0", "1"), ("12.", Contract),
            (".1", Contract), ("9223372036854775807", Overflow)]),
        new("Half", "long", "long", "return MultiplyTo(Decimal(input, 0), Decimal(5, 1), 0).coefficient;", [
            (3L, 2L), (5L, 2L), (-3L, -2L), (-5L, -2L), (long.MinValue, long.MinValue / 2)]),
        new("Unit", "long", "int", "return Rescale(Decimal(1, 0), input).coefficient;", [
            (0, 1L), (18, 1000000000000000000L), (-1, Contract), (19, Contract)])
    ])
};

int checks = 0;
void Verify(Probe probe, string path, Func<object, object> run)
{
    foreach (var (input, expected) in probe.Cases)
    {
        object actual;
        try { actual = run(input); }
        catch (Exception e) when (ScalarRunner.Classify(e) is ScalarFailure failure) { actual = failure; }
        if (!(expected is byte[] a && actual is byte[] b ? a.SequenceEqual(b) : Equals(actual, expected)))
            throw new Exception($"{path} {probe.Name}({input}) expected {expected}, got {actual}.");
        checks++;
    }
}

void VerifyLinked(GiveModule module, SourceText source, Probe probe)
{
    var tree = SyntaxTree.ParseGiveText(source);
    var result = module.Link(tree).Plan();
    if (result.Scalar is not { } scalar || !result.Diagnostics.IsEmpty)
        throw new Exception(probe.Name + ": " + string.Join("\n", result.Diagnostics.Select(d => module.Format(tree, d))));
    var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(scalar.Write()));
    Verify(probe, "link", input => ScalarRunner.Run(plan, input));
    Verify(probe, "link checked", input => ScalarRunner.RunChecked(plan, input));
}

foreach (var domain in domains)
{
    var original = File.ReadAllText(domain.Path);
    var wire = GiveModule.Create(domain.Name, SyntaxTree.ParseGiveText(new(original, domain.Path))).Write();
    var module = GiveModule.Read(wire, Convert.ToHexStringLower(SHA256.HashData(wire)));
    foreach (var probe in domain.Probes)
        VerifyLinked(module, new(probe.Function("main"), probe.Name + ".gv"), probe);
    Console.WriteLine($"PASS pinned {domain.Name} ({domain.Probes.Length} consumers)");
}
Console.WriteLine($"PASS {checks} scalar checks");
if (args.Length != 0) return;

var failures = new List<string>();
foreach (var domain in domains)
{
    string owner = "Private" + domain.Name;
    string client = "Use" + domain.Name;
    // These three files start each top-level declaration at column zero.
    // Do not rewrite nested members, operations, conditions or statements.
    string body = Regex.Replace(File.ReadAllText(domain.Path),
        @"(?m)^(?=(shape|interface|record) |[A-Za-z]\w* [A-Za-z]\w*\()", "private ");
    var source = $"namespace {owner};\n{body}\n" +
        string.Join("\n", domain.Probes.Select(p => "public " + p.Function(p.Name)));
    var caller = $"namespace {client};\nimport {owner};\n" +
        string.Join("\n", domain.Probes.Select(p =>
            $"public {p.Output} Read{p.Name}({p.Input} value) {{ return {p.Name}(value); }}"));
    string Root(Probe p) => client + ".Read" + p.Name;
    var definitions = new SourceText(source, owner + ".gv");
    var consumer = new SourceText(caller, client + ".gv");
    void CheckPackage(GivePackage app, bool pinned)
    {
        var visible = app.VisibleFrom(client + ".gv").Select(item => item.Declaration).ToArray();
        if (visible.OfType<TypeDeclarationSyntax>().Any() ||
            !visible.OfType<FunctionSyntax>().Select(fn => fn.Name.Text).Order(StringComparer.Ordinal)
                .SequenceEqual(domain.Probes.Select(p => p.Name).Order(StringComparer.Ordinal)))
            throw new Exception("Private declarations leaked through an import or a wrapper is missing.");
        var model = EntryPackage.Read(app.Model.Write());
        IEnumerable<string> expected = domain.Probes.Select(Root);
        if (!pinned) expected = expected.Concat(domain.Probes.Select(p => owner + "." + p.Name));
        if (!model.Exports.SequenceEqual(expected.Order(StringComparer.Ordinal)))
            throw new Exception("Unexpected public roots: " + string.Join(", ", model.Exports));
        var entries = model.Link([.. domain.Probes.Select(Root)], []);
        foreach (var probe in domain.Probes)
        {
            var runner = new EntryRunner(entries[Root(probe)], (_, _) => throw new Exception("Unexpected host effect."));
            Verify(probe, "package", input => runner.Run([input]));
            Verify(probe, "package checked", input => runner.RunChecked([input]));
        }
    }

    void Stage(string label, Action action)
    {
        try { action(); Console.WriteLine($"PASS {domain.Name} {label}"); }
        catch (Exception e)
        {
            Console.Error.WriteLine($"{domain.Name} {label} {e.Message}");
            failures.Add(domain.Name + "." + label);
        }
    }

    // Compiling the original wrapper expression in another namespace must
    // fail. Only the public scalar wrapper can call its private dependencies.
    var hidden = new SourceText($"namespace {client}; import {owner}; public " +
        domain.Probes[0].Function("Sneak"), "Hidden.gv");
    void CheckHidden(Func<GivePackage> compile)
    {
        try { _ = compile(); }
        catch (InvalidDataException ex) when (ex.Message.Contains("MS5106", StringComparison.Ordinal)) { return; }
        throw new Exception("Private function accessible across namespaces.");
    }

    Stage("source privacy", () => CheckHidden(() => new([definitions, hidden])));
    Stage("source package", () => CheckPackage(new([definitions, consumer]), false));
    GiveModule? library = null;
    Stage("pack/read", () =>
    {
        var bytes = GiveModule.Create(owner, [definitions]).Write();
        var surface = JsonElement.Parse(bytes);
        if (surface.GetProperty("types").GetArrayLength() != 0 ||
            !surface.GetProperty("exports").EnumerateArray().Select(f => f.GetProperty("name").GetString())
                .Order(StringComparer.Ordinal).SequenceEqual(domain.Probes.Select(p => p.Name).Order(StringComparer.Ordinal)))
            throw new Exception("Expected only the scalar wrappers on the pinned surface.");
        library = GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    });
    if (library == null) continue;
    Stage("pinned privacy", () => CheckHidden(() => new([hidden], modules: [library])));
    Stage("pinned package", () => CheckPackage(new([consumer], modules: [library]), true));
    foreach (var probe in domain.Probes)
    {
        Stage("link " + probe.Name, () =>
        {
            var code = $"namespace {client}; import {owner}; " +
                $"public {probe.Output} main({probe.Input} value) {{ return {probe.Name}(value); }}";
            VerifyLinked(library, new(code, client + ".gv"), probe);
        });
    }
}
if (failures.Count != 0)
{
    Console.Error.WriteLine("Failed stages " + string.Join(", ", failures));
    Environment.ExitCode = 1;
    return;
}
Console.WriteLine($"PASS {checks} total domain checks");

sealed record Domain(string Name, string Path, Probe[] Probes);
sealed record Probe(string Name, string Output, string Input, string Body,
    (object Input, object Expected)[] Cases, string Parameter = "input")
{
    public string Function(string name) => $"{Output} {name}({Input} {Parameter}) {{ {Body} }}";
}
