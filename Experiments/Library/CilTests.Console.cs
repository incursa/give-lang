// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.Runtime;

namespace Monad.Library;

public static partial class CilTests
{
    private static Type ConsoleType(string source)
    {
        var tree = SyntaxTree.ParseGiveText(new SourceText("namespace Office; import Give.Console; " + source, "Office.gv"));
        var result = DataCompiler.AnalyzeGive(tree);
        if (result.Entries == null) throw new Exception(string.Join(Environment.NewLine, result.Diagnostics));
        var bytes = result.Entries.Write();
        var image = Cil.EmitConsole(EntryPackage.Read(bytes));
        Check(image.SequenceEqual(Cil.EmitConsole(result.Entries)));
        var assembly = Assembly.Load(image);
        var type = assembly.GetType("Give.Generated.Program", throwOnError: true)!;
        Check(type.IsPublic && type.IsSealed && type.BaseType == typeof(ConsoleProgram));
        Check(assembly.GetExportedTypes().SequenceEqual([type]));
        Check(assembly.EntryPoint is { Name: "Main", IsStatic: true, IsPublic: true } main &&
            main.ReturnType == typeof(int) && main.GetParameters() is [var args] && args.ParameterType == typeof(string[]));
        Check(assembly.GetManifestResourceNames().Length == 0);
        Check(assembly.GetReferencedAssemblies().All(a => a.Name is "Monad.Runtime" or "System.Private.CoreLib" or "System.Runtime"));
        return type;
    }

    private static void ConsoleRun(Type type, int argument, string expected, int status = 0, int exit = 0,
        string input = "", int? consumed = null)
    {
        using var source = new MemoryStream(Encoding.UTF8.GetBytes(input));
        using var destination = new MemoryStream();
        var app = (ConsoleProgram)Activator.CreateInstance(type)!;
        int actual = app.Run(source, destination, argument, out int result);
        Check(actual == status && result == exit);
        Check(destination.ToArray().SequenceEqual(Encoding.UTF8.GetBytes(expected)));
        Check(source.CanRead && destination.CanWrite);
        if (consumed != null) Check(source.Position == consumed);
    }

    private sealed class BrokenInput() : MemoryStream("0\n"u8.ToArray())
    {
        public override int ReadByte() => Position < Length ? base.ReadByte() : throw new IOException("Read failed.");
    }

    private static void ConsoleMethods()
    {
        const BindingFlags instance = BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        var plain = ConsoleType("""
            public int main(int n) {
                Console.WriteLine("ready");
                return n;
            }
            """);
        // Only the write needs a computation. Its single root needs no cache.
        Check(plain.GetMethods(instance).Count(m => m.Name.StartsWith("Compute", StringComparison.Ordinal)) == 1);
        Check(plain.GetFields(instance).Length == 1);
        ConsoleRun(plain, 17, "ready\n", exit: 17);
        ConsoleRun(plain, 0, "ready\n");

        var shared = ConsoleType("""
            public int main() {
                var count = ParseInt(Console.ReadLine());
                Console.WriteLine(count + count);
                Console.WriteLine(Console.ReadLine());
                return 0;
            }
            """);
        Check(shared.GetFields(instance).Any(f => f.Name.StartsWith('s')));
        ConsoleRun(shared, 0, "42\nnext\n", input: "21\nnext\nunused\n", consumed: 8);

        var serial = ConsoleType("""
            public serial int main(int n) {
                Console.Write("start");
                var value = 8 / n;
                Console.WriteLine(" done");
                return 7;
            }
            """);
        ConsoleRun(serial, 1, "start done\n", exit: 7);
        ConsoleRun(serial, 0, "start", status: 2);

        var textOption = ConsoleType("""
            public int main(int n) { return Length(Optional(n > 0, "ab").value); }
            """);
        ConsoleRun(textOption, -2, "", exit: 0);
        ConsoleRun(textOption, 0, "", exit: 0);
        ConsoleRun(textOption, 2, "", exit: 2);

        var emptyOption = ConsoleType("""
            public int main(int n) { return if (Optional(n, "a").value == "") { 1 } else { n }; }
            """);
        ConsoleRun(emptyOption, 0, "", exit: 1);
        ConsoleRun(emptyOption, 3, "", exit: 3);

        var helperOption = ConsoleType("""
            TextOption Get(int n) { return Optional(n, "🎸"); }
            public int main(int n) { return Length(Get(n).value); }
            """);
        ConsoleRun(helperOption, 0, "", exit: 0);
        ConsoleRun(helperOption, 1, "", exit: 2);

        var guardedOption = ConsoleType("""
            public int main(int n) {
                var option = Optional(n, Require(n > 0, "ok"));
                Console.WriteLine(option.value);
                return option.hasValue + Length(option.value);
            }
            """);
        ConsoleRun(guardedOption, 0, "\n");
        ConsoleRun(guardedOption, 1, "ok\n", exit: 3);
        ConsoleRun(guardedOption, -1, "", status: 4);

        var optionLoop = ConsoleType("""
            public int main(int n) {
                int total = 0;
                for (var i = 0; i < n; i++) {
                    total += Length(Optional(i != 1, Require(i != 1, "ok")).value);
                }
                return total;
            }
            """);
        ConsoleRun(optionLoop, 1, "", exit: 2);
        ConsoleRun(optionLoop, 2, "", exit: 2);
        ConsoleRun(optionLoop, 3, "", exit: 4);

        var repeated = ConsoleType("""
            public int main(int n) {
                var value = 8 / n;
                Console.WriteLine(Recover(value, 7));
                Console.WriteLine(Recover(value, 9));
                return 0;
            }
            """);
        ConsoleRun(repeated, 0, "7\n9\n");
        ConsoleRun(repeated, -2, "-4\n-4\n");

        var fault = ConsoleType("""
            public int main() {
                var n = ParseInt(Console.ReadLine());
                var text = Console.ReadLine();
                Console.WriteLine(Recover((8 / n) + ParseInt(text), 99));
                return 0;
            }
            """);
        ConsoleRun(fault, 0, "99\n", input: "0\nx\n", consumed: 4);
        ConsoleRun(fault, 0, "10\n", input: "2\n6\n", consumed: 4);
        // A later device error must survive recovery of a prior value failure.
        using var broken = new BrokenInput();
        using var output = new MemoryStream();
        var app = (ConsoleProgram)Activator.CreateInstance(fault)!;
        Check(app.Run(broken, output, 0, out int result) == ConsoleProgram.ReadError);
        Check(result == 0 && output.Length == 0);

        var capture = ConsoleType("""
            public int main(int n) {
                int rate = 12 / (n - 2);
                int total = 0;
                for (var i = 0; i < n; i++) {
                    if (i < 2) { continue; }
                    total += rate;
                }
                Console.WriteLine(total);
                return 0;
            }
            """);
        ConsoleRun(capture, 2, "0\n");
        ConsoleRun(capture, 5, "12\n");
        ConsoleRun(capture, 7, "10\n");
        ConsoleRun(ConsoleType("""public int main() { Console.WriteLine(Console.GraphemeCount("a")); return 0; }"""), 0, "1\n");
        ConsoleRun(ConsoleType("""public int main() { Console.WriteLine(Console.GraphemeAt("a", 1)); return 0; }"""), 0, "", status: 3);
        ConsoleRun(ConsoleType("""public int main() { Console.WriteStyled("bad", "red red"); return 0; }"""), 0, "", status: 5);
        Reject(() => ConsoleType("""public int main(long n) { Console.WriteLine(n); return 0; }"""));
        ConsoleArithmetic();
    }

    private static void ConsoleArithmetic()
    {
        (string Token, Func<int, int, int> Apply)[] operations =
        [
            ("+", (x, y) => checked(x + y)), ("-", (x, y) => checked(x - y)),
            ("*", (x, y) => checked(x * y)), ("/", (x, y) => checked(x / y)),
            ("%", (x, y) => y == -1 ? 0 : x % y)
        ];
        int[] limits = [int.MinValue, int.MinValue + 1, -46341, -13, -1, 0, 1, 3, 46340, 46341, int.MaxValue];
        foreach (var (token, apply) in operations)
        {
            var type = ConsoleType($$"""
                public int main() {
                    var a = ParseInt(Console.ReadLine());
                    var b = ParseInt(Console.ReadLine());
                    Console.WriteLine(a {{token}} b);
                    return 9;
                }
                """);
            var handlers = type.GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .SelectMany(method => method.GetMethodBody()!.ExceptionHandlingClauses).Select(c => c.CatchType).ToArray();
            Check(handlers.Contains(typeof(IOException)) && handlers.Contains(typeof(InvalidDataException)));
            Check(!handlers.Contains(typeof(DivideByZeroException)) && !handlers.Contains(typeof(OverflowException)));
            foreach (int a in limits)
            foreach (int b in limits)
            {
                int code = 0;
                string text = "";
                try { text = FormattableString.Invariant($"{apply(a, b)}\n"); }
                catch (OverflowException) { code = 1; }
                catch (DivideByZeroException) { code = 2; }
                string input = FormattableString.Invariant($"{a}\n{b}\n");
                ConsoleRun(type, 0, text, code, code == 0 ? 9 : 0, input, input.Length);
            }
        }
        var order = ConsoleType("""
            public int main(int n) {
                if (n < 0) { Console.WriteLine((8 / (n + 1)) + (2147483647 - n)); }
                else { Console.WriteLine((2147483647 + n) + (8 / (n - 1))); }
                return 0;
            }
            """);
        ConsoleRun(order, -1, "", status: 2);
        ConsoleRun(order, 1, "", status: 1);
        ConsoleRun(order, 0, "2147483639\n");
    }
}
