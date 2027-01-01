// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Monad.Computation;

namespace Monad.PlanWasm;

internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            if (args is not ["build", var source, var destination])
                throw new ArgumentException("Usage: Monad.PlanWasm build PLAN.json OUTPUT.wasm");
            destination = Path.GetFullPath(destination);
            if (string.Equals(Path.GetFullPath(source), destination,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                throw new ArgumentException("Choose an output separate from the plan.");
            var functions = new List<(string, Activity)>();
            foreach (var export in PlanDocument.Read(File.ReadAllBytes(source)))
            {
                string Type(int id) => export.Plan.Steps[id - 1].Activity.Type;
                var providers = new Dictionary<string, Activity>(StringComparer.Ordinal);
                foreach (var step in export.Plan.Steps)
                {
                    var a = step.Activity;
                    string name = FormattableString.Invariant($"{export.Name}.{a.Id}");
                    if (a.Type is not ("int" or "bool" or "text" or "bytes" or "lines"))
                        throw new InvalidDataException($"Unsupported result type '{a.Type}' for '{a.Name}' at {name}.");
                    foreach (int guard in a.Guards)
                        if (Type(Math.Abs(guard)) != "int")
                            throw new InvalidDataException($"Expected an int guard at {name}. Check slot {Math.Abs(guard)}.");
                    if (!Valid(a, Type))
                        throw new InvalidDataException($"Invalid or unsupported operation '{a.Name}' at {name} " +
                            $"({string.Join(", ", a.Inputs.Select(Type))}) -> {a.Type}.");

                    // Host capabilities stay on the host even for pure integer signatures.
                    if (a.Name.StartsWith("host.", StringComparison.Ordinal))
                    {
                        if (!providers.TryAdd(a.Name, a) && !SameContract(providers[a.Name], a, Type))
                            throw new InvalidDataException($"Conflicting provider contract for '{a.Name}' at {name}. " +
                                $"Match the signature, effect and resource claims at slot {providers[a.Name].Id}.");
                    }
                    else if (a.Form is Form.Constant or Form.Apply && a.Type == "int" && a.Inputs.All(id => Type(id) == "int"))
                        functions.Add((name, a));
                }
            }
            Publish(destination, Wasm.Emit(functions));
            return 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            JsonException or InvalidDataException or ArgumentException or NotSupportedException)
        {
            Console.Error.WriteLine($"Cannot build Wasm plan. {error.Message}");
            return 1;
        }
    }

    // A failed write must not truncate a prior module or an aliased input.
    private static void Publish(string destination, byte[] image)
    {
        string temporary = Path.Combine(Path.GetDirectoryName(destination)!, $".give-wasm-{Guid.NewGuid():N}");
        var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (file) file.Write(image);
            File.Move(temporary, destination, overwrite: true);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }

    private static bool SameContract(Activity first, Activity next, Func<int, string> type) =>
        first.Effect == next.Effect && first.Resource == next.Resource && first.Type == next.Type &&
        first.Inputs.Select(type).SequenceEqual(next.Inputs.Select(type)) &&
        first.Groups.IsDefault == next.Groups.IsDefault && (first.Groups.IsDefault ||
            first.Groups.Length == next.Groups.Length && first.Groups.All(group => next.Groups.Contains(group)));

    private static bool Identifier(string value) => value.Length != 0 &&
        (char.IsAsciiLetter(value[0]) || value[0] == '_') && value.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    private static bool Valid(Activity a, Func<int, string> type)
    {
        if (a.Form == Form.Argument) return a.Name == "Parameter";
        if (a.Form == Form.Constant) return a.Text != null || a.Bytes != null || a.Name == "Const" && a.Type == "int";
        if (a.Form == Form.Select) return a.Name == "Select" && type(a.Inputs[0]) == "int";
        if (a.Name.StartsWith("host.", StringComparison.Ordinal))
        {
            // PlanBrowser accepts simple providers and qualified Console members.
            string key = a.Name[5..];
            return Identifier(key) && a.Inputs.Length is 1 or 2 ||
                key.Contains(".Console.", StringComparison.Ordinal) && key.Split('.').All(Identifier) && a.Inputs.Length <= 2;
        }
        if (a.Effect != Effect.Pure) return false;

        var inputs = a.Inputs.Select(type).ToArray();
        return a.Name switch
        {
            "Flag" => inputs is ["bool"] && a.Type == "int",
            "Copy" => inputs is [var value] && value == a.Type,
            "Add" or "Sub" or "Mul" or "Div" or "Mod" or "Less" => inputs is ["int", "int"] && a.Type == "int",
            "Concat" => inputs is ["text", "text"] && a.Type == "text",
            "ConcatBytes" => inputs is ["bytes", "bytes"] && a.Type == "bytes",
            "AppendLines" => inputs is ["lines", "lines"] && a.Type == "lines",
            "Utf8" or "Unhex" or "Unbase64" => inputs is ["text"] && a.Type == "bytes",
            "DecodeUtf8" or "Hex" or "Base64" => inputs is ["bytes"] && a.Type == "text",
            "SplitLines" => inputs is ["text"] && a.Type == "lines",
            "TrimLines" or "NonEmpty" or "Distinct" or "Sort" or "Reverse" => inputs is ["lines"] && a.Type == "lines",
            "JoinLines" => inputs is ["lines"] && a.Type == "text",
            "Trim" => inputs is ["text"] && a.Type == "text",
            "Length" or "ParseInt" => inputs is ["text"] && a.Type == "int",
            "ByteCount" => inputs is ["bytes"] && a.Type == "int",
            "Count" => inputs is ["lines"] && a.Type == "int",
            "FormatInt" => inputs is ["int"] && a.Type == "text",
            _ => false
        };
    }
}
