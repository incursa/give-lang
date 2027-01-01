// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using Give.ScopedTrial;
using Monad.MapExecution;
using Monad.ModelLanguage;

namespace ScopedStudy;

internal static class Commands
{
    internal static CheckedModel Close(Stage stage)
    {
        var package = stage.Package();
        var profile = package.Definitions.Any(p => p.Plan.Steps.Any(s => s.Activity.Type == "view"))
            ? ModelProfile.ViewEntries : ModelProfile.OwnedEntries;
        return new(package, profile);
    }

    internal static async Task<int> Invoke(string[] args)
    {
        if (args is not (["show", _, _] or ["before" or "after", _, _, _] or
            ["run", _, _, _, ..] or ["defer", _, _, _, _, ..]))
        {
            Console.Error.WriteLine("""
                Scoped borrow study (no arguments runs the checks)
                  show FILE.gvs RULE
                  before|after FILE.gvs RULE LOCAL|-
                  run FILE.gvs RULE HEX [INT|BOOL ...]
                  defer FILE.gvs RULE LOCAL|- HEX [INT|BOOL ...]
                Use - for no explicit preparation and "" for empty input.
                """);
            return 2;
        }
        try
        {
            string verb = args[0], name = args[2];
            if (!args[1].EndsWith(".gvs", StringComparison.Ordinal))
                throw new InvalidDataException("Supply a .gvs private trial source.");
            var program = new GiveSource(File.ReadAllText(args[1]));
            var callback = program.Module.Bind(name);
            int? slot = verb is "show" or "run" || args[3] == "-" ? null : program.Resolve(name, args[3]);
            if (verb is "show" or "before" or "after")
            {
                var stage = verb switch
                {
                    "before" => callback.Split(slot).Before ?? throw new InvalidDataException("No preparation needed."),
                    "after" => callback.Split(slot).After,
                    _ => callback.Complete
                };
                Console.OpenStandardOutput().Write(ModelText.Write(Close(stage)));
                return 0;
            }

            int index = verb == "run" ? 3 : 4;
            byte[] buffer = Convert.FromHexString(args[index]);
            int releases = 0;
            void Release() { Array.Clear(buffer); releases++; }
            object[] values = args[(index + 1)..].Select(Parse).ToArray();
            object result;
            try
            {
                result = verb == "run" ? CallbackHost.Run(callback, buffer, values, Release) :
                    await CallbackHost.Suspend(callback, buffer, values, slot, Release).Resume(false);
            }
            catch (Exception error) when (ScalarRunner.Classify(error) != null && error is not InvalidDataException
                || error is InvalidDataException { Message: "Byte index out of range." })
            {
                Console.Error.WriteLine(ScalarRunner.Classify(error));
                return 1;
            }
            finally
            {
                if (releases != 1) throw new InvalidOperationException("Unbalanced release.");
            }
            Console.WriteLine(result switch
            {
                int n => n.ToString(CultureInfo.InvariantCulture),
                bool b => b ? "true" : "false",
                byte[] owned => Convert.ToHexString(owned),
                _ => throw new InvalidDataException("Unexpected scoped result.")
            });
            return 0;
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or
            FormatException or OverflowException or ArgumentException)
        {
            Console.Error.WriteLine("Scoped study: " + e.Message);
            return 1;
        }
    }

    private static object Parse(string text) => text switch
    {
        "true" => true,
        "false" => false,
        _ => int.Parse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture)
    };
}
