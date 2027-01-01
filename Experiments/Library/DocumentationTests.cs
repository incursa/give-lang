// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Xml.Linq;
using Monad.Compiler;

namespace Monad.Library;

internal static class DocumentationTests
{
    public static void Test()
    {
        var directory = Directory.CreateTempSubdirectory("monad-docs-");
        try
        {
            string FileIn(string name) => Path.Combine(directory.FullName, name);
            File.WriteAllText(FileIn("shipping.msproj.json"), """
                {"assembly":"Test","type":"Demo.Test","sources":["A.msf","B.msf"],
                 "exports":["Identity","Pack","Zero"]}
                """);
            File.WriteAllText(FileIn("A.msf"), "/// Does not belong to the next file.");
            File.WriteAllText(FileIn("B.msf"), """
                text Identity(text data) { return data; }

                /// Use <existing> & copy
                /// if the flag is set.
                serial bytes Pack(int flag, bytes existing, lines labels) { return existing; }

                /// Zero.
                int Zero() { return 0; }
                """);
            var project = LibraryProject.Load(FileIn("shipping.msproj.json"));
            var analysis = DataCompiler.AnalyzeLibrary(project.Tree, project.Exports);
            using var stream = new MemoryStream(Documentation.Create(project, analysis.Functions)
                ?? throw new InvalidDataException("Missing member descriptions."));
            var members = XDocument.Load(stream).Descendants("member")
                .ToDictionary(m => (string)m.Attribute("name")!, m => (string)m.Element("summary")!);
            if (members.Count != 2 ||
                members["M:Demo.Test.Pack(System.Int32,System.Byte[],System.String[])"] !=
                    "Use <existing> & copy if the flag is set." ||
                members["M:Demo.Test.Zero"] != "Zero.")
                throw new InvalidDataException("Unexpected exported documentation.");

            // A provider contract is useful in C# even without authored comments.
            File.WriteAllText(FileIn("counter.msproj.json"), """
                {"assembly":"Counter","type":"Demo.Counter","sources":["Count.msf"],"exports":["Bump"],
                 "clrImports":[{"name":"Move","input":"int","output":"int","effect":"ordered",
                    "resource":"counter","groups":["x","y"]}]}
                """);
            File.WriteAllText(FileIn("Count.msf"), "int Bump(int delta){var n=Move(delta);return n;}");
            var counter = LibraryProject.Load(FileIn("counter.msproj.json"));
            var grouped = DataCompiler.AnalyzeLibrary(counter.Tree, counter.Exports, counter.ClrImports);
            using var xml = new MemoryStream(Documentation.Create(counter, grouped.Functions)!);
            var method = XDocument.Load(xml).Descendants("member").Single();
            if ((string?)method.Attribute("name") != "M:Demo.Counter.Bump(System.Int32,Monad.Runtime.ResourceMethod{" +
                    "System.Func{System.Int32,System.Threading.CancellationToken,System.Threading.Tasks.Task{System.Int32}}}," +
                    "System.Threading.CancellationToken)" ||
                (string?)method.Element("param")?.Attribute("name") != "Move" ||
                method.Element("param")?.Value != "Receiver counter requires exclusive access to x, y." ||
                method.Element("remarks") == null)
                throw new InvalidDataException("Missing provider access contract in XML documentation.");
        }
        finally { directory.Delete(true); }
    }
}
