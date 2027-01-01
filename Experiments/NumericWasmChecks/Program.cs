// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Monad.Computation;
using Monad.Library;

if (args is ["--compile-browser" or "--emit-browser-compiler" or "--emit-standalone" or "--emit-browser", ..])
{
    try
    {
        byte[] image = args switch
        {
            ["--compile-browser", var checkout] => TypedChecks.CompileBrowser(checkout),
            ["--emit-browser-compiler", var path] =>
                TypedChecks.EmitBrowserCompiler(EntryPackage.Read(File.ReadAllBytes(path))),
            ["--emit-standalone", var path, var entry, .. var extra] when extra.Length <= 1 =>
                BrowserWasm.EmitStandalone(EntryPackage.Read(File.ReadAllBytes(path)), entry, extra.SingleOrDefault()),
            ["--emit-browser", var path, var entry] =>
                BrowserWasm.Emit(EntryPackage.Read(File.ReadAllBytes(path)), entry),
            _ => throw new InvalidDataException("Expected a source checkout or a model and exported entry names.")
        };
        Console.OpenStandardOutput().Write(image);
    }
    catch (Exception error) when (error is InvalidDataException or IOException or JsonException)
    {
        Console.Error.WriteLine(error.Message);
        Environment.ExitCode = 1;
    }
    return;
}

if (args is ["--standalone-cases"])
{
    TypedChecks.BrowserCases(standalone: true);
    return;
}
if (args is ["--browser-reference", var sourceModel, var sourceEntry])
{
    TypedChecks.BrowserReference(EntryPackage.Read(File.ReadAllBytes(sourceModel)), sourceEntry);
    return;
}

if (args is ["--browser-cases"])
{
    TypedChecks.BrowserCases();
    return;
}

if (args is ["--records"])
{
    TypedChecks.Records();
    return;
}
if (args is ["--writers"])
{
    TypedChecks.Writers();
    return;
}
if (args is ["--arrays"])
{
    TypedChecks.Arrays();
    return;
}
if (args is ["--transforms"])
{
    TypedChecks.Transforms();
    return;
}
if (args is ["--maps"])
{
    TypedChecks.Maps();
    return;
}
if (args is ["--segments"])
{
    TypedChecks.SegmentModels();
    return;
}

static Activity Index(string type) => new(1, Form.Argument, "Parameter", type, [], [], [], Literal: 0);
static Activity Table(int id, byte[] bytes) => new(id, Form.Constant, "Bytes", "bytes", [], [], []) { Bytes = new(bytes) };
static Activity Read(int id, int table) => new(id, Form.Apply, "ByteAt", "int", [table, 1], [], []);

// Pin both legacy numeric ABIs to their pre-table identity modules.
static void Identity(string type, string hex)
{
    var plan = new ScalarPlan(Plan.Create([Index(type)], 1));
    if (!NumericWasm.Emit(plan).SequenceEqual(Convert.FromHexString(hex)))
        throw new Exception($"Changed {type} identity module.");
}
Identity("long", "0061736D0100000001070160017E027F7E030201000707010372756E00000A0B010901007E410020000F0B");
Identity("ushort", "0061736D0100000001070160017E027F7E030201000707010372756E00000A1A011801007E200042FFFF03560440410542000F0B410020000F0B");

static void Write(ScalarPlan plan, int length, int tables = 1)
{
    byte[] wasm = NumericWasm.Emit(plan);
    if (!wasm.SequenceEqual(NumericWasm.Emit(plan))) throw new Exception("Unstable table module.");
    Console.WriteLine(JsonSerializer.Serialize(new { wasm, length, tables }));
}

foreach (int length in new[] { 0, 1, 127, 128, 65535, 65536, 65537, TextConstants.MaxBodyBytes })
{
    byte[] data = new byte[length];
    for (int i = 0; i < length; i++) data[i] = (byte)(255 - (i ^ (i >> 8) ^ (i >> 16)));
    var first = Table(2, data);
    Write(new(Plan.Create([Index("int"), first, Read(3, 2)], 3)), length);

    if (length != 65537) continue;
    // Two distinct objects with equal contents, plus a different table at
    // a multi-byte offset. Re-read the first payload after the second.
    var duplicate = Table(4, data);
    Array.Fill(data, (byte)128);
    var other = Table(3, data);
    Array.Clear(data);
    Write(new(Plan.Create([Index("int"), first, other, duplicate,
        Read(5, 2), Read(6, 3), Read(7, 4),
        new(8, Form.Apply, "Add", "int", [5, 6], [], []),
        new(9, Form.Apply, "Add", "int", [8, 7], [], [])], 9)), length, tables: 2);
}

// The package limit spans eight definitions and needs a two-byte page
// count. Each loop reads its own table twice at the captured input index.
List<Activity> main = [Index("int"),
    new(2, Form.Constant, "Const", "int", [], [], [], Literal: 2),
    new(3, Form.Constant, "Const", "int", [], [], [], Literal: 0)];
var steps = new List<NamedPlan>();
var payload = new byte[TextConstants.MaxBodyBytes];
for (int n = 1; n <= 8; n++)
{
    Array.Fill(payload, (byte)n);
    string name = $"Step{n}";
    steps.Add(new(name, Plan.Create([Index("int"),
        new(2, Form.Argument, "Parameter", "int", [], [], [], Literal: 1),
        new(3, Form.Argument, "Parameter", "int", [], [], [], Literal: 2),
        Table(4, payload),
        new(5, Form.Apply, "ByteAt", "int", [4, 3], [], []),
        new(6, Form.Apply, "Add", "int", [1, 5], [], []),
        new(7, Form.Apply, "Different", "bool", [2, 2], [], []),
        new(8, Form.Apply, "IterationResult", "iteration.int", [7, 6], [], [])], 8)));
    main.Add(new(main.Count + 1, Form.Apply, "Iterate." + name, "int", [2, main.Count, 1], [], []));
}
Write(new(Plan.Create([.. main], main.Count), [.. steps]), payload.Length, tables: 8);
