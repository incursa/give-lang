// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;

internal static class RecordReaders
{
    // The baseline predates the record emitter. Load only the public entry
    // point from the revision being checked, using its matching compiler.
    public static int Emit(string source, string library)
    {
        var emitter = Assembly.LoadFrom(Path.GetFullPath(library))
            .GetType("Monad.Library.NumericWasm", throwOnError: true)!
            .GetMethod("EmitRecord", [typeof(ScalarPlan)])
            ?.CreateDelegate<Func<ScalarPlan, byte[]>>()
            ?? throw new MissingMethodException("Expected NumericWasm.EmitRecord(ScalarPlan).");

        const string wide = "public VarUInt64 main(bytes b) { return ReadVarUInt64(b, 0); }";
        const string narrow = "public VarUInt32 main(bytes b) { return ReadVarUInt32(b, 0); }";
        const string pair = """
            public record Header { int tag; uint count; ulong size; int next; }
            public Header main(bytes b) {
                var tag = b[0];
                var a = ReadVarUInt32(b, 1);
                var z = ReadVarUInt64(b, a.next);
                return Header(tag, a.value, z.value, z.next);
            }
            """;
        string words = File.ReadAllText(Path.Combine(source, "Experiments", "TypesBcl", "Binary", "VarInt.gv"));
        var binary = Module(words);
        var changed = Module(ReplaceOnce(words, "octet != 0", "octet != 1"));
        EmitOne("u32", narrow, binary);
        EmitOne("u64", wide, binary);
        EmitOne("header", pair, binary);
        EmitOne("different-terminal", wide, changed);
        EmitOne("repeated-start", ReplaceOnce(pair, "b, a.next", "b, 1"), binary);
        EmitOne("scalar", "public int main(int n) { return n; }", binary);
        EmitOne("variable-leaf", "public record Blob { bytes data; } public Blob main(bytes b) { return Blob(b); }", binary);
        return 0;

        void EmitOne(string name, string body, GiveModule module)
        {
            var tree = SyntaxTree.ParseGiveText(new SourceText("namespace Test; import Give.Binary; " + body, "Test.gv"));
            var result = module.Link(tree).Plan();
            var plan = result.Scalar ?? throw new InvalidDataException($"{name} did not link: {string.Join(", ", result.Diagnostics)}");
            try
            {
                byte[] bytes = emitter(plan);
                Console.WriteLine(JsonSerializer.Serialize(new { name, bytes }));
            }
            catch (InvalidDataException ex) when (ex.Message.StartsWith("GV3010:", StringComparison.Ordinal))
            {
                Console.WriteLine(JsonSerializer.Serialize(new { name, refusal = ex.Message }));
            }
        }
    }

    private static GiveModule Module(string words) =>
        GiveModule.Create("Give.Binary", [new SourceText(words, "VarInt.gv")]);

    private static string ReplaceOnce(string text, string before, string after)
    {
        int index = text.IndexOf(before, StringComparison.Ordinal);
        if (index < 0 || index != text.LastIndexOf(before, StringComparison.Ordinal))
            throw new InvalidDataException($"Expected exactly one occurrence of '{before}'.");
        return text.Replace(before, after, StringComparison.Ordinal);
    }
}
