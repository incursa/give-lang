// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Acme.Parcel;

using var document = JsonDocument.Parse(File.ReadAllBytes("cases.json"));
var exports = document.RootElement.GetProperty("exports");
var numbers = document.RootElement.GetProperty("numbers");
CheckSurface(exports);
CheckNumbers(numbers);
CheckDemand();
CheckBoundary();
CheckConcurrentCalls();
Console.WriteLine($"PASS exports={exports.GetArrayLength()} numeric pairs={numbers.GetArrayLength()} concurrent iterations=512");

static void Require(bool condition, [CallerArgumentExpression(nameof(condition))] string? check = null)
{
    if (!condition) throw new Exception($"Failed: {check}");
}

static void Reject(Action operation, [CallerArgumentExpression(nameof(operation))] string? check = null)
{
    try { operation(); }
    catch (InvalidDataException) { return; }
    throw new Exception($"Expected InvalidDataException: {check}");
}

static Type Clr(string? kind) => kind switch
{
    "int" => typeof(int),
    "text" => typeof(string),
    "lines" => typeof(string[]),
    "bytes" => typeof(byte[]),
    _ => throw new Exception($"Unexpected kind {kind}")
};

static void CheckSurface(JsonElement exports)
{
    var library = typeof(Rules).Assembly;
    Require(library.GetName().Name == "Parcel");
    Require(library.GetExportedTypes().SequenceEqual([typeof(Rules)]));
    Require(typeof(Rules).IsAbstract && typeof(Rules).IsSealed);
    var methods = typeof(Rules).GetMethods(BindingFlags.Public | BindingFlags.Static |
        BindingFlags.Instance | BindingFlags.DeclaredOnly).ToDictionary(m => m.Name);
    Require(methods.Count == exports.GetArrayLength());
    foreach (var export in exports.EnumerateArray())
    {
        var method = methods[export.GetProperty("name").GetString()!];
        Require(method.IsStatic && !method.IsGenericMethod);
        Require(method.ReturnType == Clr(export.GetProperty("returnKind").GetString()));
        var expected = export.GetProperty("parameters");
        var actual = method.GetParameters();
        Require(actual.Length == expected.GetArrayLength());
        for (int i = 0; i < actual.Length; i++)
        {
            Require(actual[i].Name == expected[i].GetProperty("name").GetString());
            Require(actual[i].ParameterType == Clr(expected[i].GetProperty("kind").GetString()));
        }
    }

    var runtime = Assembly.Load("Monad.Runtime");
    Require(library.GetReferencedAssemblies().Any(a => a.Name == runtime.GetName().Name));
    foreach (var assembly in new[] { library, runtime })
    {
        Require(assembly.Location == Path.Combine(AppContext.BaseDirectory, assembly.GetName().Name + ".dll"));
        foreach (var reference in assembly.GetReferencedAssemblies())
        {
            var dependency = Assembly.Load(reference);
            if (assembly == library && dependency == runtime) continue;
            Require(Path.GetDirectoryName(dependency.Location) == Path.GetDirectoryName(typeof(object).Assembly.Location));
        }
    }
}

static void CheckNumbers(JsonElement pairs)
{
    Require(Rules.Constant() == int.MinValue);
    Require(Rules.Wide(7, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15,
        16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31) == 731);
    Require(Rules.Deep("  deep\t") == "deep");
    foreach (var row in pairs.EnumerateArray())
    {
        int a = row[0].GetInt32(), b = row[1].GetInt32();
        Require(Rules.Mix(a, b) == row[2].GetInt32());
        if (row[3].ValueKind == JsonValueKind.Null)
        {
            Reject(() => Rules.Quotient(a, b));
            Reject(() => Rules.Remainder(a, b));
        }
        else
        {
            Require(Rules.Quotient(right: b, left: a) == row[3].GetInt32());
            Require(Rules.Remainder(a, b) == row[4].GetInt32());
        }
    }
}

static void CheckDemand()
{
    Require(Rules.Deferred(0, "bogus") == 17);
    Require(Rules.Deferred(-1, "6") == 6);
    Reject(() => Rules.Deferred(-1, "bogus"));
    Require(Rules.Strict(0, "6") == 17);
    Reject(() => Rules.Strict(0, "bogus"));
    Require(Rules.Required(0, "bogus") == 17);
    Require(Rules.Required(1, "6") == 42);
    Reject(() => Rules.Required(1, "bogus"));
    Require(Rules.SelectBuffer(1, [1], "xyz").SequenceEqual(new byte[] { 1 }));
    Require(Rules.SelectBuffer(0, [], "00fF").SequenceEqual(new byte[] { 0, 255 }));
    Reject(() => Rules.SelectBuffer(0, [], "xyz"));
    Require(Rules.Decode(0, [0xff], "ok") == "ok");
    Require(Rules.Decode(-2, [0xef, 0xbb, 0xbf, 65], "") == "\ufeffA");
    Reject(() => Rules.Decode(1, [0xff], "ok"));
    var overLimit = new string('\n', 65536);
    Require(Rules.SelectRows(int.MinValue, ["chosen"], overLimit).SequenceEqual(["chosen"]));
    Require(Rules.SelectRows(0, [], "a\r\nb\r\n").SequenceEqual(["a", "b", ""]));
    Reject(() => Rules.SelectRows(int.MaxValue, [], overLimit));
}

static void CheckBoundary()
{
    foreach (var valid in new[] { "0", "2147483647", "-2147483648" })
        Require(Rules.Render(valid) == valid);
    foreach (var invalid in new[] { "", "-0", "00", "+2", "٢", " 1", "0\0", "2147483648", "-2147483649" })
        Reject(() => Rules.Render(invalid));

    Require(Rules.Size("😀", [1, 2, 3], ["x", ""], -1) == 20301);
    string[] rows = ["\ufeffa ", "a", " ", "\ue000", "😀", "e\u0301", "é"];
    var snapshot = rows.ToArray();
    Require(Rules.Order(rows).SequenceEqual(["a", "e\u0301", "é", "😀", "\ue000"]));
    Require(rows.SequenceEqual(snapshot));

    const int max = 1 << 20;
    var large = new string('a', max - 2) + "😀";
    var lines = Enumerable.Repeat("", 65536).ToArray();
    lines[0] = large;
    Require(Rules.Unused(large, new byte[max], lines) == 19);
    Reject(() => Rules.Unused(null!, [], []));
    Reject(() => Rules.Unused("", null!, []));
    Reject(() => Rules.Unused("", [], null!));
    Reject(() => Rules.Unused("", [], [null!]));
    Reject(() => Rules.Unused("\ud800", [], []));
    Reject(() => Rules.Unused("", [], ["\udfff"]));
    Reject(() => Rules.Unused(large + "x", [], []));
    Reject(() => Rules.Unused("", new byte[max + 1], []));
    Reject(() => Rules.Unused("", [], [large, "a"]));
    Reject(() => Rules.Unused("", [], Enumerable.Repeat("", 65537).ToArray()));

    foreach (var bytes in new[] { Array.Empty<byte>(), new byte[] { 4, 5 } })
    {
        var copy = Rules.Buffer(bytes);
        Require(!ReferenceEquals(copy, bytes) && copy.SequenceEqual(bytes));
        if (copy.Length > 0) { copy[0] = 0; Require(bytes[0] == 4); }
    }
    foreach (var entries in new[] { Array.Empty<string>(), new[] { "original" } })
    {
        var copy = Rules.Entries(entries);
        Require(!ReferenceEquals(copy, entries) && copy.SequenceEqual(entries));
        if (copy.Length > 0) { entries[0] = "changed"; Require(copy[0] == "original"); }
    }
}

static void CheckConcurrentCalls()
{
    byte[] shared = [10, 20];
    Parallel.For(0, 512, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
    {
        var output = Rules.SelectBuffer(-1, shared, "invalid");
        Require(output.SequenceEqual(new byte[] { 10, 20 }));
        output[0] = 0;
        Require(Rules.Deferred(1, i.ToString(System.Globalization.CultureInfo.InvariantCulture)) == i);
        Reject(() => Rules.Strict(0, "invalid"));
        Require(Rules.Deferred(0, "invalid") == 17);
    });
    Require(shared[0] == 10);
}
