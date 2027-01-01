// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class PositionChecks
{
    internal const string Line = "Frontend.Diagnostics.DiagnosticLine";
    internal const string Column = "Frontend.Diagnostics.DiagnosticColumn";
    internal const string LineText = "Frontend.Diagnostics.DiagnosticLineText";

    internal static string ExpectedText(SourceText file, int line)
    {
        int first = file.GetOffset(line, 0);
        int end = file.Text.IndexOfAny(['\r', '\n'], first);
        return end < 0 ? file.Text[first..] : file.Text[first..end];
    }

    internal static EntryPackage Build()
    {
        SourceText Read(string file) => new(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, file)), file);
        var package = new GivePackage([Read("Positions.gv"), Read("Locations.gv")], entries: [Line, Column, LineText]);
        return EntryPackage.Read(package.Model.Write());
    }

    internal static IEnumerable<(SourceText File, int Offset)> Points()
    {
        string[] samples =
        [
            "", "\n", "\r", "\r\n", "a\r\nb\rc\nd", "\r\r\n\n\r",
            "\t\U0001F3B8e\u0301\r\n\U00010400\n", "a\u2028b\u2029c\0\t<>&\n  "
        ];
        foreach (string text in samples)
        {
            var file = new SourceText(text);
            for (int offset = 0; offset <= text.Length; offset++)
                yield return (file, offset);
        }
        var longer = new SourceText(new string('x', 1024) + "\r\n\U0001F3B8end");
        yield return (longer, 1025);
        yield return (longer, longer.Text.Length);
        foreach (var example in Example.All.Where(e => e.Code != null))
        {
            var file = example.Source;
            yield return (file, example.Start);
            if (example.Width != 0) yield return (file, example.Start + example.Width);
        }
    }

    internal static void Run()
    {
        var links = Build().Link([Line, Column, LineText], []);
        EntryRunner Entry(string name) => new(links[name], (_, _) => throw new InvalidOperationException("Unexpected host call."));
        var line = Entry(Line);
        var column = Entry(Column);
        var lineText = Entry(LineText);
        int checkedPoints = 0;
        foreach (var (file, offset) in Points())
        {
            var expected = file.GetLinePosition(offset);
            object[] input = [file.Text, offset];
            var actual = ((int)line.Run(input), (int)column.Run(input));
            var reference = ((int)line.RunChecked(input), (int)column.RunChecked(input));
            Check.That(actual == expected && reference == expected,
                $"Offset {offset} of {file.Text.Length}: expected {expected}, got {actual} and {reference}.");
            var text = ExpectedText(file, expected.Line);
            Check.That((string)lineText.Run(input) == text && (string)lineText.RunChecked(input) == text,
                $"Wrong source line at offset {offset} of {file.Text.Length}.");
            checkedPoints++;
        }

        foreach (int offset in new[] { -1, 3, int.MinValue, int.MaxValue })
        {
            object[] input = ["\U0001F3B8", offset];
            foreach (var entry in new[] { line, column, lineText })
            {
                Refused(() => entry.Run(input), offset);
                Refused(() => entry.RunChecked(input), offset);
            }
        }
        Console.WriteLine($"Passed {checkedPoints} UTF-16 positions, source lines and offset refusals on checked and prepared entries.");
    }

    private static void Refused(Func<object> run, int offset)
    {
        try { run(); }
        catch (ContractException) { return; }
        throw new InvalidOperationException($"Expected a failed requirement for offset {offset}.");
    }
}
