// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.Json;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.MapExecution;

// The browser consumes the saved bodies directly. Verify the compiler's
// application contract separately from the rules for ordinary entry packages.
internal static class CompilerModelChecks
{
    private const string Emit = "Browser.main", Offset = "Playground.ErrorOffset";

    // Supply the envelope independently, including noncanonical definition order.
    internal static byte[] Wire(params NamedPlan[] definitions) => Encoding.UTF8.GetBytes(
        """{"schema":"give.entries.v20","exports":["Browser.main","Playground.ErrorOffset"],"bodies":[""" +
        string.Join(',', definitions.Select(d => PlanDocument.Write([d]))) + "]}");

    internal static EntryPackage Verify(byte[] bytes)
    {
        var package = EntryPackage.Read(bytes);
        if (package.Version != EntryPackage.CountedRangeSchema || package.Library != null ||
            package.RecordResults.Count != 0 || package.Exports is not [Emit, Offset])
            throw new InvalidDataException("Expected the closed browser compiler package with both exports.");
        foreach (var (name, type) in new[] { (Emit, "bytes"), (Offset, "int") })
        {
            var entry = package.Analyze(name);
            if (entry.Inputs is not ["text"] || entry.Output != type)
                throw new InvalidDataException($"Expected {name}(text) to return {type}.");
        }

        // An omitted effect defaults to Pure in the general reader. The
        // browser requires an explicit label. Check every field, including
        // private definitions, without depending on object key order or spacing.
        var definitions = package.Definitions.ToDictionary(d => d.Name, StringComparer.Ordinal);
        using var wire = JsonDocument.Parse(bytes);
        foreach (var body in wire.RootElement.GetProperty("bodies").EnumerateArray())
        {
            var name = body.GetProperty("exports")[0].GetProperty("name").GetString()!;
            var definition = definitions[name];
            foreach (var step in definition.Plan.Steps)
            {
                var a = step.Activity;
                if (a.Effect != Effect.Pure || a.Name.StartsWith("host.", StringComparison.Ordinal))
                    throw new InvalidDataException($"Unexpected host or effect at {name}.{a.Id}.");
            }
            using var written = JsonDocument.Parse(PlanDocument.Write([definition]));
            if (!JsonElement.DeepEquals(body, written.RootElement))
                throw new InvalidDataException($"Incomplete or changed wire fields in {name}.");
        }
        package.Link(package.Exports, []);
        return package;
    }

    internal static void CheckFile(string file, string? mode)
    {
        using var input = File.OpenRead(file);
        long length = input.Length;
        if (length > EntryPackage.MaxBytes) throw new InvalidDataException("Oversized entry package.");
        var bytes = new byte[length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1) throw new InvalidDataException("Entry package changed while reading.");
        var package = Verify(bytes);
        if (mode == "--compile-probes")
        {
            CompilerSamples.CompileProbes(Console.OpenStandardInput(), Console.OpenStandardOutput(),
                Runner(package, Emit), Runner(package, Offset));
            return;
        }
        Console.WriteLine($"PASS {package.Version}, {package.Definitions.Length} verified compiler bodies, " +
            $"{package.Definitions.Sum(d => d.Plan.Steps.Length)} activities, both exports without host bindings");
        if (mode == "--exercise") Exercise(package);
        if (mode == "--compare-samples")
            CompilerSamples.Compare(Path.GetDirectoryName(Path.GetFullPath(file))!, Runner(package, Emit), Runner(package, Offset));
    }

    internal static EntryRunner Runner(EntryPackage package, string entry) =>
        new(package.Link([entry], [])[entry], (_, _) => throw new Exception("Unexpected host call."));

    private static void Exercise(EntryPackage package)
    {
        const string valid = "namespace Sample; public int main(int x){return x+3;}";
        const string invalid = "namespace Sample; public int main(int x){return x+;}";
        const string comment = "// \U0001F4E6";
        var emit = Runner(package, Emit);
        var locate = Runner(package, Offset);
        byte[]? first = null;
        foreach (var (text, expected) in new[] {
            (valid, -1), (invalid, invalid.LastIndexOf(';')), ("", 0), (comment, comment.Length), (valid, -1)
        })
        foreach (bool prepared in new[] { false, true })
        {
            object Run(EntryRunner runner) => prepared ? runner.Run([text]) : runner.RunChecked([text]);
            var image = (byte[])Run(emit);
            if ((int)Run(locate) != expected || (expected < 0
                ? image is not [0, 97, 115, 109, 1, 0, 0, 0, ..] : image.Length != 0))
                throw new InvalidDataException($"Unexpected compiler output for input of length {text.Length}.");
            if (expected >= 0) continue;
            first ??= image.ToArray();
            if (!image.SequenceEqual(first)) throw new InvalidDataException("Compiler image changed across runs.");
            image[0] ^= 1;
        }
        Console.WriteLine("PASS checked and prepared compilation, byte ownership, UTF-16 refusals and recovery");
    }

    internal static void Run()
    {
        // A small independent producer exercises the same public ports,
        // private call, byte columns and counted step. It echoes UTF-8.
        static Activity Arg(int id, string type) =>
            new(id, Form.Argument, "Parameter", type, [], [], [], Literal: id - 1);
        static Activity Int(int id, int value) => new(id, Form.Constant, "Const", "int", [], [], [], Literal: value);
        static Activity Op(int id, string name, string type, params int[] inputs) =>
            new(id, Form.Apply, name, type, [.. inputs], [], []);

        var text = Arg(1, "text");
        var main = new NamedPlan(Emit, Plan.Create([text, Op(2, "call.Playground.Encode", "bytes", 1)], 2));
        NamedPlan Encode(int index) => new("Playground.Encode", Plan.Create([
            text, Op(2, "Length", "int", 1), Op(3, "Utf8", "bytes", 1),
            new Activity(4, Form.Constant, "Bytes", "bytes", [], [], []) { Bytes = new(OwnedColumn.Empty("bytes")) },
            Op(5, "ColumnAppend.bytes", "bytes", 4, 3) with { Guards = [2] }, Int(6, index),
            Op(7, "ColumnGet.bytes", "bytes", 5, 6) with { Guards = [2] },
            new(8, Form.Select, "Select", "bytes", [2, 7, 3], [], [])
        ], 8));
        var step = new NamedPlan("Playground.Step", Plan.Create([
            Arg(1, "int"), Arg(2, "int"), Arg(3, "int"), Op(4, "Same", "bool", 2, 3),
            Int(5, 1), Op(6, "Add", "int", 1, 5), Op(7, "IterationResult", "iteration.int", 4, 6)
        ], 7));
        var offset = new NamedPlan(Offset, Plan.Create([
            text, Op(2, "Length", "int", 1), Int(3, 0), Int(4, -1),
            Op(5, "IterateRange.Playground.Step", "int", 3, 3, 2),
            new(6, Form.Select, "Select", "int", [5, 4, 3], [], [])
        ], 6));

        var encode = Encode(0);
        var wire = Wire(step, main, encode, offset);
        var model = Verify(wire);
        var emit = Runner(model, Emit);
        var locate = Runner(model, Offset);
        foreach (var input in new[] { "", "a\0\u00e9\U0001F4E6", "a\0\u00e9\U0001F4E6" })
        foreach (bool prepared in new[] { false, true })
        {
            object Run(EntryRunner runner) => prepared ? runner.Run([input]) : runner.RunChecked([input]);
            var bytes = (byte[])Run(emit);
            if (!bytes.SequenceEqual(Encoding.UTF8.GetBytes(input)) || (int)Run(locate) != (input.Length == 0 ? 0 : -1))
                throw new Exception("The independent compiler ports changed.");
            if (bytes.Length > 0) bytes[0] ^= 1;
        }

        CompilerSamples.Test(emit, locate);

        // A valid model can still fault. An out-of-range get only runs on
        // the selected arm. A fault must not poison the next invocation.
        var failing = Runner(Verify(Wire(step, main, Encode(1), offset)), Emit);
        foreach (bool prepared in new[] { false, true })
        {
            byte[] Run(string s) => (byte[])(prepared ? failing.Run([s]) : failing.RunChecked([s]));
            if (Run("").Length != 0) throw new Exception("Demanded a dormant column get.");
            try { Run("x"); throw new Exception("Lost the selected column fault."); }
            catch (ArgumentOutOfRangeException) { }
            if (Run("").Length != 0) throw new Exception("A column fault leaked across calls.");
        }

        static void Reject(byte[] bytes, string reason)
        {
            // Each control is a valid general package. Only the compiler
            // contract should reject it.
            _ = EntryPackage.Read(bytes);
            try { Verify(bytes); }
            catch (InvalidDataException error) when (error.Message.Contains(reason, StringComparison.Ordinal)) { return; }
            throw new Exception($"Expected compiler refusal for {reason}.");
        }

        var wrongInput = Plan.Create([Arg(1, "int"), Op(2, "Byte", "bytes", 1)], 2);
        Reject(Wire(step, main with { Plan = wrongInput }, encode, offset), Emit);
        Reject(Wire(step, main with { Plan = offset.Plan }, encode, offset), Emit);
        Reject(Wire(step, main, encode, offset with { Plan = main.Plan },
            new("Playground.Private", offset.Plan)), Offset);
        foreach (var effect in new[] { Effect.Pure, Effect.Read })
        {
            var hidden = new NamedPlan("Playground.Hidden", Plan.Create([Arg(1, "int"),
                Op(2, "host.Observe", "int", 1) with { Effect = effect }], 1));
            Reject(Wire(step, main, encode, offset, hidden), hidden.Name);
        }
        string document = Encoding.UTF8.GetString(wire);
        string one = document.Replace("""["Browser.main","Playground.ErrorOffset"]""", """["Browser.main"]""");
        Reject(Encoding.UTF8.GetBytes(one), "both exports");
        string defaults = document.Replace("\"effect\": \"pure\",", "");
        Reject(Encoding.UTF8.GetBytes(defaults), "wire fields");
        Console.WriteLine("PASS independent compiler package, columns, counted visits, exports and private bodies");
    }
}
