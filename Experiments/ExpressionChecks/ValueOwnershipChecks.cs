// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class ValueOwnershipChecks
{
    private const string Entry = "Values.Main";

    // Hosts own the objects they receive. A boxed scalar must not expose
    // a cached literal or a previous invocation's object, even for a struct.
    internal static void Run()
    {
        Check("char", "'A'", new Rune('A'));
        Check("bit", "Low", new Bit(0), "private const bit Low=0;");
        Check("ulong", "42UL", 42UL);

        static void Check(string type, string literal, object expected, string prelude = "")
        {
            var seen = new HashSet<object>(ReferenceEqualityComparer.Instance) { expected };
            void Own(object value)
            {
                if (!expected.Equals(value) || !seen.Add(value))
                    throw new Exception($"Repeated or invalid {type} snapshot at boundary {seen.Count}.");
            }

            EntryPackage Compile(string body, bool record = false)
            {
                var source = new SourceText("namespace Values;" + body, "Values.gv");
                var package = record ? new GivePackage([source], recordEntries: [Entry])
                                     : new GivePackage([source], entries: [Entry]);
                return EntryPackage.Read(package.Model.Write());
            }
            void Verify(string body, object[] args, bool record = false)
            {
                var package = Compile(body, record);
                var bindings = package.Analyze(Entry).Requirements.Select(r => new HostBinding(r, r.Resource));
                var runner = new EntryRunner(package.Link([Entry], [.. bindings])[Entry], (_, inputs) =>
                {
                    Own(inputs.Single());
                    return expected;
                });
                for (int i = 0; i < 2; i++)
                {
                    foreach (var result in new[] { runner.Run(args), runner.RunChecked(args),
                                                 runner.RunObserved(args, new ApplicationLog()) })
                    {
                        if (record) Own(((PublishedRecord)result).Fields["value"]);
                        else Own(result);
                    }
                }
            }

            Verify($"{prelude}public {type} Main(){{return {literal};}}", []);
            Verify($"read {type} Echo({type} input);{prelude}public {type} Main(){{return Echo({literal});}}", []);
            Verify($"read {type} Echo({type} input);public {type} Main({type} x){{return Echo(x);}}", [expected]);
            Verify($"public record Item{{{type} value;}}{prelude}public Item Main(){{return Item({literal});}}", [], true);
            var plan = new TransformPlan(Compile($"public {type} Main({type} x){{return x;}}"));
            Own(TransformArguments.Bind(plan, expected).Single());
            var scalar = DataCompiler.BindGive(SyntaxTree.ParseGiveText(
                new SourceText($"{type} main({type} x){{return x;}}", "Id.gv"))).Plan().Scalar!;
            Own(ScalarRunner.Run(scalar, expected));
            Own(ScalarRunner.RunChecked(scalar, expected));
        }
    }
}
