// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Monad.Compiler;

namespace Monad.Apps;

public sealed record Input(string Name, string Label, int Value, int DelayMs = 0, bool Cancelable = false,
    string[]? Choices = null, string Provider = "external");

public sealed record Manifest(string Title, string Description, Input[] Inputs, Dictionary<string, string> Outputs)
{
    /// <summary>Resolve source defaults once. Packages serialize the resulting Boolean for both hosts.</summary>
    public static Manifest Parse(string json)
    {
        string normalized;
        try
        {
            // Reject duplicate keys before mutation. Only supply a missing field so that
            // explicit false survives and malformed values still fail strict deserialization.
            var root = JsonNode.Parse(json, documentOptions: new() { AllowDuplicateProperties = false }) as JsonObject
                ?? throw new InvalidDataException("Expected an app manifest object.");
            if (root["inputs"] is JsonArray inputs)
            {
                foreach (var input in inputs.OfType<JsonObject>())
                {
                    if (input.ContainsKey("cancelable")) continue;
                    if (input["provider"] is JsonValue tag && tag.TryGetValue<string>(out var provider) &&
                        provider == "timer" && input["delayMs"] is JsonValue delay &&
                        delay.TryGetValue<int>(out var ms) && ms > 0)
                        input["cancelable"] = true;
                }
            }
            normalized = root.ToJsonString();
        }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException)
        {
            // Invalid UTF-16 can also fail while materializing a JSON key or string.
            throw new InvalidDataException($"Invalid app manifest. {error.Message}", error);
        }

        var manifest = Format.Parse<Manifest>(normalized);
        manifest.ValidateFields();
        return manifest;
    }

    /// <summary>Check the console host contract after structural verification of the Flow graph.</summary>
    public void Validate(Flow graph)
    {
        if (graph is not { Version: 1, Nodes.Length: >= 1 and <= 256, Outputs.Count: 1 } ||
            graph.Outputs.Single() is not { Key: "result", Value: { Length: > 0 } result })
            throw new InvalidDataException("Expected Flow v1 with 1..256 nodes and one output named 'result'.");

        var inputs = ValidateFields();
        var writes = new HashSet<string>(StringComparer.Ordinal);
        var cancelable = new HashSet<string>(StringComparer.Ordinal);
        bool foundResult = false;
        foreach (var node in graph.Nodes)
        {
            if (node is null || node.Order is null)
                throw new InvalidDataException("Expected a node with an order array.");
            foundResult |= node.Id == result;
            switch (node.Op)
            {
                case "read":
                    if (node.Resource is null || !inputs.Remove(node.Resource, out var input))
                        throw new InvalidDataException($"Unknown or repeated input '{node.Resource}' at {node.Id}.");
                    if (input.Cancelable)
                    {
                        if (node.Order.Length != 0)
                            throw new InvalidDataException($"Cancelable read '{input.Name}' has an order predecessor.");
                        cancelable.Add(node.Id);
                    }
                    break;
                case "write":
                    if (node.Resource is null)
                        throw new InvalidDataException($"Missing output resource at {node.Id}.");
                    writes.Add(node.Resource);
                    break;
                case "const" or "copy" or "check" or "fail" or "select" or "less"
                    or "add" or "sub" or "mul" or "div" or "mod":
                    if (node.Resource is not null)
                        throw new InvalidDataException($"Unexpected resource at {node.Id}.");
                    break;
                default:
                    throw new InvalidDataException($"Unsupported console operation '{node.Op}' at {node.Id}.");
            }
        }
        if (!foundResult) throw new InvalidDataException("Missing producer for 'result'.");
        if (inputs.Count != 0)
            throw new InvalidDataException($"Declared input '{inputs.Keys.First()}' has no read.");
        foreach (string name in Outputs.Keys)
            if (!writes.Remove(name))
                throw new InvalidDataException($"Declared output '{name}' has no write.");
        if (writes.Count != 0)
            throw new InvalidDataException($"Write to undeclared output '{writes.First()}'.");

        // A later operation must never rely on settlement of a read that the host may abandon.
        if (cancelable.Count != 0 && graph.Nodes.Any(n => n.Order.Any(cancelable.Contains)))
            throw new InvalidDataException("An order edge depends on a cancelable read.");
    }

    internal Dictionary<string, Input> ValidateFields()
    {
        CheckText(Title, "title");
        CheckText(Description, "description");
        if (Inputs is null || Outputs is null)
            throw new InvalidDataException("A manifest requires inputs and outputs.");

        var inputs = new Dictionary<string, Input>(StringComparer.Ordinal);
        for (int i = 0; i < Inputs.Length; i++)
        {
            var input = Inputs[i];
            if (input is null || !SyntaxFacts.IsValidIdentifier(input.Name))
                throw new InvalidDataException($"Expected a resource name at inputs[{i}].");
            if (!inputs.TryAdd(input.Name, input))
                throw new InvalidDataException($"Duplicate input '{input.Name}'.");
            CheckText(input.Label, $"label for '{input.Name}'");
            if (input.Choices is { } choices)
            {
                if (input.Value < 1 || input.Value > choices.Length ||
                    choices.Distinct(StringComparer.Ordinal).Count() != choices.Length)
                    throw new InvalidDataException($"Expected unique choices and a valid default for '{input.Name}'.");
                foreach (var choice in choices)
                {
                    CheckText(choice, input.Name);
                    if (choice.Trim() != choice || choice.Equals("q", StringComparison.OrdinalIgnoreCase) ||
                        int.TryParse(choice, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _))
                        throw new InvalidDataException($"Ambiguous choice for '{input.Name}'.");
                }
            }
            if (input.Provider is not ("external" or "timer"))
                throw new InvalidDataException($"Input '{input.Name}' requires provider 'external' or 'timer'.");
            if (input.DelayMs is < 0 or > 10_000)
                throw new InvalidDataException($"Input '{input.Name}' requires a delay of 0..10000 ms.");
            if (input.DelayMs == 0 && (input.Provider == "timer" || input.Cancelable))
                throw new InvalidDataException($"Timer or cancelable input '{input.Name}' requires a positive delay.");
        }
        foreach (var (name, label) in Outputs)
        {
            if (!SyntaxFacts.IsValidIdentifier(name))
                throw new InvalidDataException("Expected an output resource name.");
            if (inputs.ContainsKey(name))
                throw new InvalidDataException($"Resource '{name}' cannot be both an input and an output.");
            CheckText(label, $"label for '{name}'");
        }
        return inputs;
    }

    private static void CheckText(string text, string field)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new InvalidDataException($"Missing {field}.");
        for (int i = 0; i < text.Length;)
        {
            if (!Rune.TryGetRuneAt(text, i, out var rune) ||
                Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format
                    or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
                throw new InvalidDataException($"Expected printable single-line text for {field}.");
            i += rune.Utf16SequenceLength;
        }
    }
}

public static class ConsoleLibrary
{
    /// <summary>Collect inputs in manifest order. Cancellation discards all answers.</summary>
    public static Dictionary<string, int>? Prompt(Manifest manifest, TextReader reader, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(writer);
        manifest.ValidateFields();
        var answers = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var input in manifest.Inputs)
        {
            if (input.Choices != null)
                writer.WriteLine(string.Join("   ", input.Choices.Select((v, i) => $"{i + 1}  {v}")));
            while (true)
            {
                writer.Write(FormattableString.Invariant($"{input.Label} [{input.Value}] (Enter for default, q to cancel) > "));
                writer.Flush();
                string? line = reader.ReadLine()?.Trim();
                if (line is null || line.Equals("q", StringComparison.OrdinalIgnoreCase)) return null;
                int value = input.Value;
                int choice = input.Choices == null ? -1 : Array.IndexOf(input.Choices, line);
                if (choice >= 0) value = choice + 1;
                else if (line.Length != 0 && (line.Contains('\0') ||
                    !int.TryParse(line, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value)))
                {
                    writer.WriteLine("Enter an integer from -2147483648 to 2147483647.");
                    continue;
                }
                if (input.Choices != null && (value < 1 || value > input.Choices.Length))
                {
                    writer.WriteLine("Choose a listed operation or its number.");
                    continue;
                }
                answers.Add(input.Name, value);
                break;
            }
        }
        return answers;
    }

    public static string? Failure(string op, int a, int b) => op switch
    {
        "check" when a == 0 => "validation",
        "fail" => "explicit",
        "div" or "mod" when b == 0 => "division by zero",
        _ => null
    };
}
